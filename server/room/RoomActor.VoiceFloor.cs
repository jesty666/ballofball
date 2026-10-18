using Ball.Network.V1;

namespace Ball.RoomServer;

public sealed partial class RoomActor
{
    private sealed record VoiceFloorLease(Guid Peer,string Id,uint Slot,string Name,long ExpiresAt,bool Playback);
    private sealed record VoiceFloorChange(string Token,string Id,bool Release,TaskCompletionSource<RoomVoiceFloorReceipt> Result):Work;
    private readonly Dictionary<int,VoiceFloorLease> voiceFloors=new();
    private readonly Dictionary<int,ulong> voiceFloorRevisions=new();
    private readonly Dictionary<(Guid Peer,string Id),long> cancelledVoiceFloors=new();
    public const int VoiceFloorMaxMillis=15_000;
    public async Task<RoomVoiceFloorReceipt> ChangeVoiceFloorAsync(string token,string id,bool release,CancellationToken cancellation)
    {
        var result=new TaskCompletionSource<RoomVoiceFloorReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
        await mailbox.Writer.WriteAsync(new VoiceFloorChange(token,id,release,result),cancellation);return await result.Task.WaitAsync(cancellation);
    }
    private void VoiceFloorNow(VoiceFloorChange request)
    {
        try
        {
            var session=VoiceAuthority(request.Token,true);
            if(!session.Peer.SupportsVoiceFloor)throw new VoiceRequestException(400,"voice_floor_not_negotiated");
            if(!Guid.TryParseExact(request.Id,"N",out _))throw new VoiceRequestException(400,"invalid_voice_request");
            long now=timeProvider.GetUtcNow().ToUnixTimeMilliseconds();PruneVoiceFloor(now);
            int channel=VoiceChannel(session);voiceFloors.TryGetValue(channel,out var voiceFloor);
            var key=(session.Peer.Id,request.Id);
            if(request.Release)
            {
                if(cancelledVoiceFloors.Count>=256)cancelledVoiceFloors.Remove(cancelledVoiceFloors.MinBy(pair=>pair.Value).Key);
                cancelledVoiceFloors[key]=now+VoiceFloorMaxMillis;
                if(voiceFloor?.Peer==session.Peer.Id&&voiceFloor.Id==request.Id&&!voiceFloor.Playback)ChangeVoiceFloor(channel,null);
                request.Result.TrySetResult(new(request.Id,0));return;
            }
            if(cancelledVoiceFloors.ContainsKey(key))throw new VoiceRequestException(409,"voice_floor_cancelled");
            if(voiceFloor is not null)
            {
                if(voiceFloor.Peer!=session.Peer.Id||voiceFloor.Id!=request.Id||voiceFloor.Playback)throw new VoiceRequestException(409,"voice_busy");
                request.Result.TrySetResult(new(request.Id,(int)(voiceFloor.ExpiresAt-now)));return; // Retry never renews a lease.
            }
            if(voiceLastSent.TryGetValue(session.Claims.AccountId,out long last)&&now-last<5000)throw new VoiceRequestException(429,"voice_cooldown");
            ChangeVoiceFloor(channel,new(session.Peer.Id,request.Id,(uint)session.Claims.PlayerSlot,FeedbackName(session.Claims.PlayerSlot),now+VoiceFloorMaxMillis,false));
            request.Result.TrySetResult(new(request.Id,VoiceFloorMaxMillis));
        }
        catch(VoiceRequestException error){request.Result.TrySetException(error);}
    }
    private void PruneVoiceFloor(long now)
    {
        foreach(var pair in voiceFloors.ToArray())
        {
            var floor=pair.Value;
            if(floor.ExpiresAt<=now||!floor.Playback&&(!sessions.TryGetValue(floor.Peer,out var session)||
                session.Peer.Lifetime.IsCancellationRequested||VoiceChannel(session)!=pair.Key))ChangeVoiceFloor(pair.Key,null);
        }
        foreach(var key in cancelledVoiceFloors.Where(pair=>pair.Value<=now).Select(pair=>pair.Key).ToArray())cancelledVoiceFloors.Remove(key);
    }
    private void ChangeVoiceFloor(int channel,VoiceFloorLease? value)
    {
        if(value is null)voiceFloors.Remove(channel);else voiceFloors[channel]=value;
        voiceFloorRevisions[channel]=voiceFloorRevisions.GetValueOrDefault(channel,1UL)+1;
        foreach(var session in sessions.Values)if(VoiceChannel(session)==channel)SendVoiceFloor(session);
    }
    private void SendVoiceFloor(Session session)
    {
        if(!session.Peer.SupportsRoomVoice||!session.Peer.SupportsVoiceFloor||string.IsNullOrEmpty(session.VoiceToken))return;
        int channel=VoiceChannel(session);
        long now=timeProvider.GetUtcNow().ToUnixTimeMilliseconds();var state=new VoiceFloor{Revision=voiceFloorRevisions.GetValueOrDefault(channel,1UL)};
        if(voiceFloors.TryGetValue(channel,out var voiceFloor)&&voiceFloor.ExpiresAt>now)
        {
            state.Busy=true;state.SpeakerSlot=voiceFloor.Slot;state.SpeakerName=voiceFloor.Name;
            state.RemainingMillis=(uint)Math.Min(VoiceFloorMaxMillis,voiceFloor.ExpiresAt-now);state.Playback=voiceFloor.Playback;
        }
        Send(session,Make(session,e=>e.VoiceFloor=state));
    }
}
