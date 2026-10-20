using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using Ball.Network;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static partial class MatchVoiceChecks
{
    private static void Check(bool condition,string code){if(!condition)throw new InvalidOperationException("Match voice: "+code);}
    private static void Invalid(Action action){try{action();}catch(InvalidDataException){return;}throw new InvalidOperationException("Invalid voice accepted");}
    private static float[] Tone(int frequency,int channels,double seconds)
    {
        var input=new float[(int)(frequency*seconds)*channels];
        for(int n=0;n<input.Length/channels;n++)for(int c=0;c<channels;c++)
            input[n*channels+c]=.35f*(float)Math.Sin(2*Math.PI*500*n/frequency);
        return input;
    }
    private static void Codec()
    {
        // Actual speech preprocessing and gain: keep speech, reject rumble,
        // attenuate quiet noise, preserve duration and bound clipping.
        double Rms(float[] x)=>Math.Sqrt(x.Skip(1600).Select(v=>(double)v*v).Average());
        var speech=Tone(16000,1,1);
        var clean=VoiceSignal.PrepareInput(speech,1,16000,1);
        Check(clean.Length==speech.Length&&Rms(clean)>.9*Rms(speech),"speech cleanup damaged voice");
        var rumble=Enumerable.Range(0,16000).Select(i=>(float)(.3*Math.Sin(2*Math.PI*20*i/16000))).ToArray();
        Check(Rms(VoiceSignal.PrepareInput(rumble,1,16000,1))<Rms(rumble)*.3,"rumble not attenuated");
        var quiet=speech.Select(v=>v*.001f).ToArray();
        Check(Rms(VoiceSignal.PrepareInput(quiet,1,16000,1))<Rms(quiet)*.3,"quiet noise not attenuated");
        Check(VoiceSignal.PrepareInput(speech,1,16000,0).All(v=>v==0),"input mute");
        Check(VoiceSignal.Playback(speech,0).All(v=>v==0),"output mute");
        Check(Rms(VoiceSignal.Playback(speech,1.5f))>Rms(speech)*1.49,"output gain ineffective");
        Check(VoiceSignal.Playback(Enumerable.Repeat(1f,16000).ToArray(),2).All(v=>v>=0&&v<=1),"gain clipping");
        using(var stopped=new CancellationTokenSource())
        {stopped.Cancel();try{VoiceSignal.PrepareInput(speech,1,16000,1,stopped.Token);throw new Exception("cleanup ignored cancellation");}catch(OperationCanceledException){}}
        Invalid(()=>VoiceSignal.PrepareInput(new[]{float.NaN},1,16000,1));
        Console.WriteLine("VOICE_SIGNAL PASS speech rumble quiet_noise input_output_gain silence bounded cancellation");
        int largest=0;
        foreach(int frequency in new[]{8000,16000,44100,48000,96000})foreach(int channels in new[]{1,2})
        {
            var encoded=VoiceCodec.Encode(Tone(frequency,channels,5),channels,frequency);largest=Math.Max(largest,encoded.Length);
            var info=VoiceClipFormat.Validate(encoded);var decoded=VoiceCodec.Decode(encoded);
            Check(info.Samples==80000&&decoded.Length==80000&&encoded.Length<12000,"duration/compression/resampling");
            // Test the actual decoded waveform rather than merely its header.
            double energy=0,sine=0,cosine=0;int count=0;
            for(int i=8000;i<72000;i++){double v=decoded[i];Check(float.IsFinite(decoded[i]),"nonfinite audio");energy+=v*v;
                sine+=v*Math.Sin(2*Math.PI*500*i/16000);cosine+=v*Math.Cos(2*Math.PI*500*i/16000);count++;}
            Check(energy/count>.005&&2*(sine*sine+cosine*cosine)/(count*energy)>.8,"tone lost/distorted");
        }
        var silence=VoiceCodec.Encode(new float[3200],1,16000);
        Check(VoiceCodec.Decode(silence).All(v=>Math.Abs(v)<.001),"silence noisy");
        var random=new Random(283);var noise=Enumerable.Range(0,80000).Select(_=>(float)(random.NextDouble()*.8-.4)).ToArray();
        Check(VoiceCodec.Encode(noise,1,16000).Length<=VoiceClipFormat.MaxBytes,"noise exceeded budget");
        Invalid(()=>VoiceCodec.Encode(new float[80001],1,16000));Invalid(()=>VoiceCodec.Encode(new float[3000],1,16000));
        var nan=new float[4000];nan[2000]=float.NaN;Invalid(()=>VoiceCodec.Encode(nan,1,16000));
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        try{VoiceCodec.Encode(noise,1,16000,cancel.Token);throw new Exception("codec ignored cancellation");}catch(OperationCanceledException){}
        foreach(var mutation in new Action<byte[]>[]{b=>b[0]=0,b=>VoiceClipFormat.Write32(b,4,80001),b=>VoiceClipFormat.Write16(b,8,1601),
            b=>VoiceClipFormat.Write16(b,10,255),b=>VoiceClipFormat.Write16(b,12,121),b=>b[14]=0x18})
        {var bad=(byte[])silence.Clone();mutation(bad);Invalid(()=>VoiceClipFormat.Validate(bad));}
        Invalid(()=>VoiceClipFormat.Validate(silence[..^1]));Invalid(()=>VoiceClipFormat.Validate(silence.Concat(new byte[]{0}).ToArray()));
        Console.WriteLine($"MATCH_VOICE_CODEC PASS 8k_16k_44k_48k_96k mono_stereo 500hz_waveform silence_noise lookahead_exact5s maxBytes={largest} malformed_duration bounded_decode cancellation");
    }
    private static void ClientState()
    {
        var state=new RoomVoiceState();var session=new VoiceSession{AccessToken=new string('a',64),CanSpeak=true,MaxDurationMillis=5000,MaxBytes=VoiceClipFormat.MaxBytes};
        state.Configure(session);state.Configure(session.Clone());
        var invalid=session.Clone();invalid.AccessToken=new string('b',64);Invalid(()=>state.Configure(invalid));
        for(int n=0;n<7;n++)state.Enqueue(new VoiceNotice{ClipId=n.ToString("x32"),SpeakerSlot=1,SpeakerName="好友",Samples=3200,Sha256=ByteString.CopyFrom(new byte[32])},10,2,123);
        Check(state.PendingCount==4&&state.DroppedNotices==3,"unbounded voice queue");
        Check(state.TryDequeue(out var value)&&value.Value.ClipId==3.ToString("x32")&&value.ArrivedAt==123,"oldest queue not dropped");
        state.Enqueue(value.Value,10,2,123);Check(state.PendingCount==3,"duplicate replayed");
        var forged=value.Value.Clone();forged.SpeakerName="changed";Invalid(()=>state.Enqueue(forged,10,2,123));
        state.DiscardNotices();Check(state.PendingCount==0,"background/mute replay");state.Reset();Check(!state.Ready&&state.AccessToken==null,"token survived reset");
        Console.WriteLine("MATCH_VOICE_CLIENT_STATE PASS strict_capability bounded_queue duplicate_integrity background_drop reset_token");
    }
    private sealed class Clock:TimeProvider
    {
        private long milliseconds=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.FromUnixTimeMilliseconds(Interlocked.Read(ref milliseconds));
        public void Advance(int ms)=>Interlocked.Add(ref milliseconds,ms);
    }
    private sealed class Peer(bool voice=true,bool ack=true,bool floor=false):IRoomPeer,IDisposable
    {
        public Guid Id{get;}=Guid.NewGuid();public CancellationTokenSource Lifetime{get;}=new();public string? CloseReason{get;private set;}
        public int MaxPayloadBytes=>IRoomPeer.MaxEnvelopeBytes;public int MaxLatestPayloadBytes=>MaxPayloadBytes;
        public bool SupportsLatestState=>false;public bool SupportsCompactDeltas=>false;public bool SupportsRoomVoice=>voice;
        public bool SupportsVoiceFloor=>voice&&floor;
        public readonly ConcurrentQueue<Envelope> Messages=new();public RoomActor Actor=null!;private readonly ReplicatedScene scene=new();
        public bool Send(byte[] bytes)
        {
            var message=Envelope.Parser.ParseFrom(bytes);Messages.Enqueue(message);
            if(ack&&(message.Baseline!=null||message.Delta!=null)){scene.Apply(message);Actor.Receive(Id,scene.CreateAcknowledgment(message));}return true;
        }
        public bool SendLatest(byte[] bytes)=>Send(bytes);
        public void Stop(string reason){CloseReason=reason;try{Lifetime.Cancel();}catch(ObjectDisposedException){}}
        public void Dispose()=>Lifetime.Dispose();
        public string Token=>Messages.First(m=>m.VoiceSession!=null).VoiceSession.AccessToken;
    }
    private static async Task Until(Func<bool> condition)
    {using var timeout=new CancellationTokenSource(5000);while(!condition())await Task.Delay(5,timeout.Token);}
    private static async Task Error(Func<Task> action,int status,string code)
    {try{await action();}catch(VoiceRequestException error){Check(error.Status==status&&error.Message==code,"wrong authorization failure "+error.Message);return;}throw new Exception("Voice request incorrectly accepted: "+code);}
    private static AdmissionClaims Claims(RoomSpec spec,string account,int slot,string role="player",string? target=null)=>
        new(spec.RoomId,1,account,slot,role,DateTimeOffset.UtcNow.ToUnixTimeSeconds()+3600,Guid.NewGuid().ToString("N"),target);
    public static async Task Run()
    {
        Codec();ClientState();await Floor();await TeamChannels();
        using var logs=LoggerFactory.Create(b=>b.SetMinimumLevel(LogLevel.Error));var clock=new Clock();
        await using var registry=new RoomRegistry(logs,timeProvider:clock);
        var spec=new RoomSpec("voice-request","VOICE-ROOM",1,"free",3,0,300,[new("a",0,"苹果"),new("b",1,"草莓"),new("c",2,"伞")],DurationSeconds:720);
        var actor=registry.Provision(spec);
        using var sender=new Peer();using var receiver=new Peer();using var legacy=new Peer(false);using var watcher=new Peer();using var unready=new Peer(ack:false);
        foreach(var (peer,account,slot,role,target) in new[]{(sender,"a",0,"player",(string?)null),(receiver,"b",1,"player",null),(legacy,"c",2,"player",null),(watcher,"watch",-1,"watch","b"),(unready,"unready",-1,"watch","a")})
        {peer.Actor=actor;Check(await actor.AttachAsync(peer,Claims(spec,account,slot,role,target),CancellationToken.None),"attach");}
        await Until(()=>sender.Messages.Any(m=>m.VoiceSession!=null)&&receiver.Messages.Any(m=>m.VoiceSession!=null)&&watcher.Messages.Any(m=>m.VoiceSession!=null));
        Check(!legacy.Messages.Any(m=>m.VoiceSession!=null)&&!watcher.Messages.First(m=>m.VoiceSession!=null).VoiceSession.CanSpeak,"legacy/spectator negotiation");
        var clip=VoiceCodec.Encode(Tone(16000,1,1),1,16000);string requestId=Guid.NewGuid().ToString("N");
        await Error(()=>actor.AuthorizeVoiceAsync(new string('f',64),true,default),401,"voice_session_expired");
        await Error(()=>actor.AuthorizeVoiceAsync(unready.Token,false,default),409,"voice_not_ready");
        await Error(()=>actor.UploadVoiceAsync(watcher.Token,requestId,clip,default),403,"voice_spectator_read_only");
        var receipt=await actor.UploadVoiceAsync(sender.Token,requestId,clip,default);
        await Until(()=>receiver.Messages.Any(m=>m.VoiceNotice!=null)&&watcher.Messages.Any(m=>m.VoiceNotice!=null));
        Check(sender.Messages.All(m=>m.VoiceNotice==null)&&legacy.Messages.All(m=>m.VoiceNotice==null)&&unready.Messages.All(m=>m.VoiceNotice==null),"incorrect voice audience");
        var announcement=receiver.Messages.Single(m=>m.VoiceNotice!=null).VoiceNotice;
        Check(announcement.SpeakerName=="苹果"&&announcement.SpeakerSlot==0&&announcement.Sha256.Span.SequenceEqual(SHA256.HashData(clip))&&announcement.CalculateSize()<160,"tiny authoritative notice");
        Check((await actor.ReadVoiceAsync(receiver.Token,receipt.ClipId,default)).Bytes.SequenceEqual(clip),"receiver payload");
        Check((await actor.ReadVoiceAsync(watcher.Token,receipt.ClipId,default)).Bytes.SequenceEqual(clip),"spectator playback");
        await Error(()=>actor.ReadVoiceAsync(sender.Token,receipt.ClipId,default),403,"voice_not_in_audience");
        var retry=await actor.UploadVoiceAsync(sender.Token,requestId,clip,default);
        Check(retry==receipt&&receiver.Messages.Count(m=>m.VoiceNotice!=null)==1,"retry duplicate fanout");
        await Error(()=>actor.UploadVoiceAsync(sender.Token,requestId,VoiceCodec.Encode(Tone(16000,1,.5),1,16000),default),409,"voice_request_conflict");
        await Error(()=>actor.UploadVoiceAsync(sender.Token,Guid.NewGuid().ToString("N"),clip,default),429,"voice_cooldown");
        using var resumed=new Peer{Actor=actor};Check(await actor.AttachAsync(resumed,Claims(spec,"b",1),default),"reconnect");
        await Until(()=>resumed.Messages.Any(m=>m.VoiceSession!=null));
        await Error(()=>actor.ReadVoiceAsync(receiver.Token,receipt.ClipId,default),401,"voice_session_expired");
        await Error(()=>actor.ReadVoiceAsync(resumed.Token,receipt.ClipId,default),403,"voice_not_in_audience");
        Check(resumed.Token!=receiver.Token,"reused connection token");
        await Http(registry,actor,sender,resumed,watcher,clip,clock);
        clock.Advance(RoomActor.VoiceClipTtlMillis+1);
        await Error(()=>actor.ReadVoiceAsync(watcher.Token,receipt.ClipId,default),404,"voice_clip_expired");
        Console.WriteLine("MATCH_VOICE_ACTOR_HTTP PASS negotiated_legacy_omission current_audience spectators_readonly sender_no_echo authoritative_identity dedupe5s cooldown immutable_payload reconnect_token_revoke stale_replay_drop ttl30s HTTP_auth_413_chunked_400_no_store");
    }
    private static async Task Http(RoomRegistry registry,RoomActor actor,Peer sender,Peer receiver,Peer watcher,byte[] clip,Clock clock)
    {
        var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();builder.WebHost.UseUrls("http://127.0.0.1:0");builder.Services.AddSingleton(registry);
        await using var app=builder.Build();app.MapRoomVoice();await app.StartAsync();
        using var client=new HttpClient{BaseAddress=new Uri(app.Urls.Single()),Timeout=TimeSpan.FromSeconds(5)};
        async Task<HttpResponseMessage> Upload(byte[] bytes,string? token,bool chunked=false)
        {
            var request=new HttpRequestMessage(HttpMethod.Post,"/rooms/VOICE-ROOM/voice");
            if(token!=null)request.Headers.Authorization=new("Bearer",token);
            request.Headers.Add("X-Ball-Voice-Id",Guid.NewGuid().ToString("N"));
            request.Content=chunked?new StreamContent(new UnknownLengthStream(bytes)):new ByteArrayContent(bytes);
            return await client.SendAsync(request);
        }
        using(var r=await Upload(clip,null))Check(r.StatusCode==HttpStatusCode.Unauthorized,"HTTP missing auth");
        using(var r=await Upload(clip,watcher.Token))Check(r.StatusCode==HttpStatusCode.Forbidden,"HTTP spectator upload");
        using(var r=await Upload(new byte[VoiceClipFormat.MaxBytes+1],sender.Token))Check((int)r.StatusCode==413,"HTTP declared oversize");
        using(var r=await Upload(new byte[VoiceClipFormat.MaxBytes+1],sender.Token,true))Check((int)r.StatusCode==413,"HTTP chunked oversize");
        using(var r=await Upload(new byte[20],sender.Token))Check((int)r.StatusCode==400,"HTTP invalid media");
        clock.Advance(5001);
        using(var r=await Upload(clip,sender.Token))Check(r.IsSuccessStatusCode&&r.Headers.CacheControl?.NoStore==true,"HTTP valid upload/no-store");
        await Until(()=>receiver.Messages.Any(m=>m.VoiceNotice!=null));var id=receiver.Messages.Last(m=>m.VoiceNotice!=null).VoiceNotice.ClipId;
        using var get=new HttpRequestMessage(HttpMethod.Get,"/rooms/VOICE-ROOM/voice/"+id);get.Headers.Authorization=new("Bearer",receiver.Token);
        using(var r=await client.SendAsync(get))Check(r.IsSuccessStatusCode&&r.Headers.CacheControl?.NoStore==true&&(await r.Content.ReadAsByteArrayAsync()).SequenceEqual(clip),"HTTP media integrity");
        int tick=actor.CurrentTick;await Task.Delay(170);Check(actor.CurrentTick>tick&&receiver.CloseReason==null,"voice blocked simulation");
        await app.StopAsync();
    }
    private sealed class UnknownLengthStream(byte[] bytes):MemoryStream(bytes)
    {public override bool CanSeek=>false;}
}
