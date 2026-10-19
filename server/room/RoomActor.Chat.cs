namespace Ball.RoomServer;

public sealed record WatchChatMessage(long Id,string Name,string Text);
public sealed record WatchChatReply(long Cursor,WatchChatMessage[] Messages);
public sealed partial class RoomActor
{
    private sealed record WatchChatWork(string Token,string? Text,string? RequestId,long? After,TaskCompletionSource<WatchChatReply> Result):Work;
    private sealed record WatchChatEntry(WatchChatMessage Message,Guid Receiver,Guid Sender,string RequestId,long ExpiresAt);
    private readonly List<WatchChatEntry> watchChat=new();
    private readonly Dictionary<string,long> watchChatCooldown=new();
    private long watchChatSequence;
    public async Task<WatchChatReply> WatchChatAsync(string token,string? text,string? requestId,long? after,CancellationToken cancellation)
    {
        var result=new TaskCompletionSource<WatchChatReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        await mailbox.Writer.WriteAsync(new WatchChatWork(token,text,requestId,after,result),cancellation);
        return await result.Task.WaitAsync(cancellation);
    }
    private void WatchChatNow(WatchChatWork work)
    {
        try
        {
            var session=VoiceAuthority(work.Token,false);
            long now=timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
            watchChat.RemoveAll(entry=>entry.ExpiresAt<=now);
            foreach(var key in watchChatCooldown.Where(pair=>pair.Value<=now).Select(pair=>pair.Key).ToArray())watchChatCooldown.Remove(key);
            if(work.Text is null)
            {
                if(session.Claims.Role!="player")throw new VoiceRequestException(403,"chat_player_only");
                var messages=work.After.HasValue?watchChat.Where(entry=>entry.Receiver==session.Peer.Id&&entry.Message.Id>work.After.Value).Select(entry=>entry.Message).ToArray():[];
                work.Result.TrySetResult(new(watchChatSequence,messages));return;
            }
            if(session.Claims.Role!="watch"||!WatchTarget(session.Claims,out _))throw new VoiceRequestException(403,"chat_spectator_only");
            string text=work.Text.Trim();
            if(text.Length==0||text.Length>120||text.Any(char.IsControl)||!Guid.TryParseExact(work.RequestId,"N",out _))throw new VoiceRequestException(400,"invalid_message");
            var duplicate=watchChat.Find(entry=>entry.Sender==session.Peer.Id&&entry.RequestId==work.RequestId);
            if(duplicate is not null)
            {if(duplicate.Message.Text!=text)throw new VoiceRequestException(409,"message_conflict");work.Result.TrySetResult(new(duplicate.Message.Id,[]));return;}
            string senderKey="sender:"+session.Claims.AccountId,targetKey="target:"+session.Claims.WatchAccountId;
            if(watchChatCooldown.ContainsKey(senderKey)||watchChatCooldown.ContainsKey(targetKey))throw new VoiceRequestException(429,"message_cooldown");
            var receiver=sessions.Values.FirstOrDefault(candidate=>candidate.Claims.Role=="player"&&candidate.Claims.AccountId==session.Claims.WatchAccountId&&
                candidate.HasCommittedBaseline&&!candidate.Peer.Lifetime.IsCancellationRequested);
            if(receiver is null)throw new VoiceRequestException(409,"watch_target_unavailable");
            string name=session.Claims.DisplayName??"球友";
            var message=new WatchChatMessage(++watchChatSequence,name,text);
            if(watchChat.Count>=64)watchChat.RemoveAt(0);
            watchChat.Add(new(message,receiver.Peer.Id,session.Peer.Id,work.RequestId!,now+30_000));
            watchChatCooldown[senderKey]=now+5000;watchChatCooldown[targetKey]=now+1000;
            work.Result.TrySetResult(new(message.Id,[]));
        }
        catch(VoiceRequestException error){work.Result.TrySetException(error);}
    }
}
