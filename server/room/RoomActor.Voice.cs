using System.Security.Cryptography;
using Ball.Domain;
using Ball.Network;
using Ball.Network.V1;
using Google.Protobuf;

namespace Ball.RoomServer;

public sealed class VoiceRequestException(int status,string code):Exception(code)
{public int Status{get;}=status;}
public sealed record RoomVoiceReceipt(string ClipId);
public sealed record RoomVoiceMedia(byte[] Bytes);
public sealed record RoomVoiceFloorReceipt(string LeaseId,int RemainingMillis);

public sealed partial class RoomActor
{
    private sealed record VoiceAuthorize(string Token,bool Upload,TaskCompletionSource<bool> Result):Work;
    private sealed record VoiceUpload(string Token,string RequestId,byte[] Bytes,string LeaseId,TaskCompletionSource<RoomVoiceReceipt> Result):Work;
    private sealed record VoiceRead(string Token,string ClipId,TaskCompletionSource<RoomVoiceMedia> Result):Work;
    private sealed record VoiceClip(byte[] Bytes,HashSet<Guid> Audience,long ExpiresAt,int Channel);
    private sealed record VoiceReceipt(string ClipId,byte[] Hash,long ExpiresAt,int Channel);
    private readonly Dictionary<string,Session> voiceSessions=new(StringComparer.Ordinal);
    private readonly Dictionary<string,VoiceClip> voiceClips=new(StringComparer.Ordinal);
    private readonly Dictionary<(Guid Peer,string Id),VoiceReceipt> voiceReceipts=new();
    private readonly Dictionary<string,long> voiceLastSent=new(StringComparer.Ordinal);
    private readonly Dictionary<int,Queue<long>> voiceChannelRates=new();
    private long nextVoicePrune;
    public const int VoiceClipTtlMillis=30_000,MaxVoiceClips=8;

    // Channels come only from the authoritative roster. A spectator listens
    // to the pinned target's team, while upload authorization remains player-only.
    private int VoiceChannel(Session session)
    {
        if(simulation.Config.Mode!=GameMode.Teams)return 0;
        int slot=session.Claims.PlayerSlot;
        if(session.Claims.Role=="watch")
        {if(!WatchTarget(session.Claims,out slot))return -1;}
        else if(session.Claims.Role!="player"||slot<0||slot>=simulation.Config.Players||
            ActiveMember(session.Claims.AccountId)?.PlayerSlot!=slot||session.Claims.AdmissionEpoch!=AdmissionEpoch(session.Claims.AccountId))return -1;
        int team=simulation.Config.ExternalTeamId(slot);return team>0?team:-1;
    }

    public async Task<bool> AuthorizeVoiceAsync(string token,bool upload,CancellationToken cancellation)
    {
        var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await mailbox.Writer.WriteAsync(new VoiceAuthorize(token,upload,result),cancellation);return await result.Task.WaitAsync(cancellation);
    }
    public async Task<RoomVoiceReceipt> UploadVoiceAsync(string token,string requestId,byte[] bytes,CancellationToken cancellation,string leaseId="")
    {
        var result=new TaskCompletionSource<RoomVoiceReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
        await mailbox.Writer.WriteAsync(new VoiceUpload(token,requestId,bytes,leaseId,result),cancellation);return await result.Task.WaitAsync(cancellation);
    }
    public async Task<RoomVoiceMedia> ReadVoiceAsync(string token,string clipId,CancellationToken cancellation)
    {
        var result=new TaskCompletionSource<RoomVoiceMedia>(TaskCreationOptions.RunContinuationsAsynchronously);
        await mailbox.Writer.WriteAsync(new VoiceRead(token,clipId,result),cancellation);return await result.Task.WaitAsync(cancellation);
    }
    private Session VoiceAuthority(string token,bool upload)
    {
        if(token is null||token.Length!=64||!voiceSessions.TryGetValue(token,out var session)||
            !sessions.TryGetValue(session.Peer.Id,out var current)||!ReferenceEquals(current,session)||session.Peer.Lifetime.IsCancellationRequested)
            throw new VoiceRequestException(401,"voice_session_expired");
        if(ended||simulation.Phase!=MatchPhase.Playing)throw new VoiceRequestException(409,"room_not_running");
        if(!session.HasCommittedBaseline)throw new VoiceRequestException(409,"voice_not_ready");
        if(upload&&(session.Claims.Role!="player"||ActiveMember(session.Claims.AccountId)?.PlayerSlot!=session.Claims.PlayerSlot||
            session.Claims.AdmissionEpoch!=AdmissionEpoch(session.Claims.AccountId)))throw new VoiceRequestException(403,"voice_spectator_read_only");
        if(upload&&VoiceChannel(session)<0)throw new VoiceRequestException(403,"voice_team_unavailable");
        if(session.Claims.Role=="watch"&&!WatchTarget(session.Claims,out _))throw new VoiceRequestException(403,"watch_target_unavailable");
        return session;
    }
    private void InitializeVoice(Session session)
    {
        if(!session.Peer.SupportsRoomVoice)return;
        string token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        session.VoiceToken=token;voiceSessions.Add(token,session);
        Send(session,Make(session,e=>e.VoiceSession=new VoiceSession {AccessToken=token,CanSpeak=session.Claims.Role=="player"&&VoiceChannel(session)>=0,
            MaxDurationMillis=VoiceClipFormat.MaxSeconds*1000,MaxBytes=VoiceClipFormat.MaxBytes,FloorControl=session.Peer.SupportsVoiceFloor}));
        SendVoiceFloor(session);
    }
    private void RevokeVoice(Session session)
    {
        if(session.VoiceToken.Length>0)voiceSessions.Remove(session.VoiceToken);
        foreach(var pair in voiceFloors.Where(pair=>pair.Value.Peer==session.Peer.Id&&!pair.Value.Playback).ToArray())ChangeVoiceFloor(pair.Key,null);
    }
    private void UploadVoiceNow(VoiceUpload upload)
    {
        try
        {
            var sender=VoiceAuthority(upload.Token,true);
            int channel=VoiceChannel(sender);
            if(!Guid.TryParseExact(upload.RequestId,"N",out _))throw new VoiceRequestException(400,"invalid_voice_request");
            VoiceClipFormat.Info info;
            try{info=VoiceClipFormat.Validate(upload.Bytes);}catch(InvalidDataException){throw new VoiceRequestException(400,"invalid_voice_clip");}
            long now=timeProvider.GetUtcNow().ToUnixTimeMilliseconds();PruneVoice(now);
            byte[] hash=SHA256.HashData(upload.Bytes);var requestKey=(sender.Peer.Id,upload.RequestId);
            if(voiceReceipts.TryGetValue(requestKey,out var prior))
            {
                if(!CryptographicOperations.FixedTimeEquals(prior.Hash,hash))throw new VoiceRequestException(409,"voice_request_conflict");
                upload.Result.TrySetResult(new(prior.ClipId));return;
            }
            if(voiceLastSent.TryGetValue(sender.Claims.AccountId,out long last)&&now-last<5000)
                throw new VoiceRequestException(429,"voice_cooldown");
            PruneVoiceFloor(now);
            voiceFloors.TryGetValue(channel,out var voiceFloor);
            if(sender.Peer.SupportsVoiceFloor)
            {
                if(voiceFloor is null||voiceFloor.Peer!=sender.Peer.Id||voiceFloor.Id!=upload.LeaseId||voiceFloor.Playback)
                    throw new VoiceRequestException(409,"voice_floor_lost");
            }
            else if(voiceFloor is not null)throw new VoiceRequestException(409,"voice_busy");
            if(!voiceChannelRates.TryGetValue(channel,out var rate))voiceChannelRates.Add(channel,rate=new Queue<long>());
            while(rate.Count>0&&now-rate.Peek()>=5000)rate.Dequeue();
            if(rate.Count>=5||voiceReceipts.Count(pair=>pair.Value.Channel==channel)>=128)throw new VoiceRequestException(429,"voice_channel_busy");
            string id=Guid.NewGuid().ToString("N");
            var audience=sessions.Values.Where(session=>session.Peer.SupportsRoomVoice&&session.Peer.Id!=sender.Peer.Id&&
                session.HasCommittedBaseline&&!session.Peer.Lifetime.IsCancellationRequested&&VoiceChannel(session)==channel).ToArray();
            if(voiceClips.Count(pair=>pair.Value.Channel==channel)>=MaxVoiceClips)
                voiceClips.Remove(voiceClips.Where(pair=>pair.Value.Channel==channel).MinBy(pair=>pair.Value.ExpiresAt).Key);
            // Only ephemeral bytes and current peer identities. No recording,
            // auth token, or clip body enters checkpoints, history, or logs.
            voiceClips.Add(id,new VoiceClip((byte[])upload.Bytes.Clone(),new HashSet<Guid>(audience.Select(s=>s.Peer.Id)),now+VoiceClipTtlMillis,channel));
            voiceReceipts.Add(requestKey,new VoiceReceipt(id,hash,now+VoiceClipTtlMillis,channel));
            voiceLastSent[sender.Claims.AccountId]=now;rate.Enqueue(now);
            var notice=new VoiceNotice {ClipId=id,SpeakerSlot=(uint)sender.Claims.PlayerSlot,SpeakerName=FeedbackName(sender.Claims.PlayerSlot),
                Samples=(uint)info.Samples,Sha256=ByteString.CopyFrom(hash)};
            foreach(var receiver in audience)Send(receiver,Make(receiver,e=>e.VoiceNotice=notice));
            ChangeVoiceFloor(channel,new VoiceFloorLease(sender.Peer.Id,upload.LeaseId,(uint)sender.Claims.PlayerSlot,notice.SpeakerName,
                now+info.Samples*1000L/VoiceClipFormat.SampleRate+1500,true));
            upload.Result.TrySetResult(new(id));
        }
        catch(Exception error) when(error is VoiceRequestException or InvalidDataException){upload.Result.TrySetException(error);}
    }
    private void ReadVoiceNow(VoiceRead read)
    {
        try
        {
            var session=VoiceAuthority(read.Token,false);long now=timeProvider.GetUtcNow().ToUnixTimeMilliseconds();PruneVoice(now);
            if(!Guid.TryParseExact(read.ClipId,"N",out _)||!voiceClips.TryGetValue(read.ClipId,out var clip)||clip.ExpiresAt<=now)throw new VoiceRequestException(404,"voice_clip_expired");
            if(!clip.Audience.Contains(session.Peer.Id)||VoiceChannel(session)!=clip.Channel)throw new VoiceRequestException(403,"voice_not_in_audience");
            read.Result.TrySetResult(new(clip.Bytes));
        }
        catch(VoiceRequestException error){read.Result.TrySetException(error);}
    }
    private void PruneVoice(long now)
    {
        PruneVoiceFloor(now);
        if(now<nextVoicePrune)return;nextVoicePrune=now+1000;
        foreach(var key in voiceClips.Where(pair=>pair.Value.ExpiresAt<=now).Select(pair=>pair.Key).ToArray())voiceClips.Remove(key);
        foreach(var key in voiceReceipts.Where(pair=>pair.Value.ExpiresAt<=now).Select(pair=>pair.Key).ToArray())voiceReceipts.Remove(key);
        foreach(var key in voiceLastSent.Where(pair=>now-pair.Value>=VoiceClipTtlMillis).Select(pair=>pair.Key).ToArray())voiceLastSent.Remove(key);
    }
    private void ClearVoice(){voiceClips.Clear();voiceReceipts.Clear();voiceSessions.Clear();voiceLastSent.Clear();voiceChannelRates.Clear();voiceFloors.Clear();voiceFloorRevisions.Clear();cancelledVoiceFloors.Clear();}
}
