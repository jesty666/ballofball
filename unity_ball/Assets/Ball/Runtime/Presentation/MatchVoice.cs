using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Ball.Network;
using UnityEngine;
using UnityEngine.Networking;
using Debug=UnityEngine.Debug;

namespace Ball.Runtime
{
    public static class MatchVoiceSettings
    {
        public static int InputPercent{get=>Mathf.Clamp(PlayerPrefs.GetInt("audio.voice.input",150),0,200);set{PlayerPrefs.SetInt("audio.voice.input",Mathf.Clamp(value,0,200));PlayerPrefs.Save();}}
        public static int OutputPercent{get=>Mathf.Clamp(PlayerPrefs.GetInt("audio.voice.output",150),0,200);set{PlayerPrefs.SetInt("audio.voice.output",Mathf.Clamp(value,0,200));PlayerPrefs.Save();}}
        public static bool ReceiveEnabled{get{return PlayerPrefs.GetInt("audio.voice",1)!=0;}set{PlayerPrefs.SetInt("audio.voice",value?1:0);PlayerPrefs.Save();}}
    }
    // Microphone access only follows a button click. No audio is recorded to
    // disk. Codec work runs off the Unity thread; clip/HTTP APIs stay on it.
    public sealed class MatchVoice:IDisposable
    {
        private readonly ScreenUI ui;
        private readonly GameObject root;
        private readonly AudioSource source;
        private RoomConnection connection;
        private uint session;
        private string endpoint;
        private CancellationTokenSource context=new CancellationTokenSource();
        private int version,permissionVersion;
        private bool disposed,foreground,uploading,encoding,downloading,permissionPending,permissionGranted,claiming,playbackNotice;
        private string leaseId;
        private double permissionDeadline,recordBegan,messageUntil;
        private VoiceCapture microphone;
        private AudioClip playing;
        private float[] playingSamples;
        private int playbackPercent=-1;
        private readonly Queue<(float[] Samples,string Name,long Arrived)> playback=new Queue<(float[],string,long)>();
        private double receiveAfter;
        public int PlayedClips{get;private set;}
        public int SentClips{get;private set;}
        public bool Recording{get{return microphone!=null;}}
        private static double Now{get{return Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;}}
        public MatchVoice(ScreenUI ui)
        {
            this.ui=ui;root=new GameObject("MatchVoicePlayback");source=root.AddComponent<AudioSource>();source.playOnAwake=false;source.loop=false;
            source.spatialBlend=0;source.priority=64;source.volume=1f;source.ignoreListenerPause=false;source.ignoreListenerVolume=false;
        }
        private bool Current(int stamp)=>!disposed&&stamp==version&&foreground&&connection!=null&&connection.IsConnected&&connection.Failure==null;
        public void Tick(RoomConnection current,bool active)
        {
            if(disposed)return;
            ApplyPlaybackVolume();
            if(!active){if(foreground)Suspend();return;}
            if(!ReferenceEquals(current,connection)||current!=null&&current.Scene.SessionGeneration!=session)
            {
                ResetContext();connection=current;session=current?.Scene.SessionGeneration??0;
                if(current!=null&&!string.IsNullOrEmpty(current.VoiceHttpEndpoint))
                {
                    try
                    {
                        var url=new UriBuilder(current.VoiceHttpEndpoint);
                        if(url.Scheme!="ws"&&url.Scheme!="wss")throw new InvalidDataException("Invalid voice origin");
                        url.Scheme=url.Scheme=="wss"?"https":"http";url.Path=url.Path.TrimEnd('/')+"/voice";url.Query="";url.Fragment="";endpoint=url.Uri.AbsoluteUri;
                    }
                    catch(UriFormatException){endpoint=null;}
                    catch(InvalidDataException){endpoint=null;}
                }
            }
            if(!foreground){current?.Voice.DiscardNotices();foreground=true;receiveAfter=Now;}
            if(current==null||!current.Scene.Ready)return;
            // A floor lease only disables other microphones. The receiver
            // announces a speaker when decoded audio actually starts playing.
            if(permissionPending)
            {
                if(Now>permissionDeadline){permissionPending=false;Message("请再点麦克风开始发言");}
                else if(permissionGranted){permissionPending=false;permissionGranted=false;BeginRecording();}
            }
            if(microphone!=null&&Now-recordBegan>=5)FinishRecording();
            else if(microphone!=null&&Now-recordBegan>=.5&&Now-recordBegan<4.8&&!microphone.IsRunning)
            {StopMicrophone();ReleaseFloor();Message("录音中断，请再试一次");}
            if(!MatchVoiceSettings.ReceiveEnabled||microphone!=null)
            {receiveAfter=Now;current.Voice.DiscardNotices();StopPlayback();}
            else
            {
                if(playing!=null&&!source.isPlaying){UnityEngine.Object.Destroy(playing);playing=null;playingSamples=null;ClearPlaybackNotice();}
                if(playing==null&&playback.Count>0)
                {
                    var next=playback.Dequeue();
                    if((Stopwatch.GetTimestamp()-next.Arrived)/(double)Stopwatch.Frequency<20)
                    {
                        playing=AudioClip.Create("Room voice",next.Samples.Length,1,VoiceClipFormat.SampleRate,false);playingSamples=next.Samples;playbackPercent=-1;ApplyPlaybackVolume();
                        source.clip=playing;source.Play();PlayedClips++;
                        playbackNotice=true;messageUntil=0;ui.MatchVoicePlayback(next.Name);
                    }
                }
                if(!downloading&&playback.Count<3&&current.Voice.TryDequeue(out var notice))
                {
                    double age=(Stopwatch.GetTimestamp()-notice.ArrivedAt)/(double)Stopwatch.Frequency;
                    if(age<15&&notice.ArrivedAt/(double)Stopwatch.Frequency>=receiveAfter&&current.Scene.ServerTick<=notice.Tick+375)
                        Download(notice);
                }
            }
            if(messageUntil>0&&Now>=messageUntil){messageUntil=0;ui.MatchVoiceNotice(null);}
            UpdateUi();
        }
        private void UpdateUi()
        {
            bool available=connection!=null&&connection.IsConnected&&connection.Failure==null&&connection.Scene.Ready&&connection.Voice.Ready&&connection.Voice.CanSpeak&&connection.Voice.FloorControl&&connection.Voice.FloorRevision>0&&!string.IsNullOrEmpty(endpoint)&&foreground;
            var state=permissionPending?MatchVoiceButtonState.Permission:microphone!=null?MatchVoiceButtonState.Recording:encoding?MatchVoiceButtonState.Encoding:
                uploading?MatchVoiceButtonState.Sending:claiming?MatchVoiceButtonState.Claiming:available&&connection.Voice.FloorBusy?MatchVoiceButtonState.Busy:available?MatchVoiceButtonState.Ready:MatchVoiceButtonState.Unavailable;
            ui.UpdateMatchVoice(state,microphone!=null?(float)Math.Max(0,5-(Now-recordBegan)):0,connection?.Scene.ControlledSlot<0);
        }
        public void Click()
        {
            if(disposed||!foreground||connection==null||!connection.Voice.Ready||!connection.Voice.CanSpeak||!connection.Voice.FloorControl||uploading||encoding||permissionPending||claiming)return;
            if(microphone!=null){FinishRecording();return;}
            if(connection.Voice.FloorBusy){UpdateUi();return;}
#if UNITY_ANDROID && !UNITY_EDITOR
            if(!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone))
            {
                int stamp=permissionVersion;permissionPending=true;permissionDeadline=Now+20;
                var callbacks=new UnityEngine.Android.PermissionCallbacks();
                callbacks.PermissionGranted+=_=>{if(!disposed&&stamp==permissionVersion&&permissionPending){permissionGranted=true;}};
                callbacks.PermissionDenied+=_=>{if(!disposed&&stamp==permissionVersion){permissionPending=false;Message("麦克风未授权，可在系统权限中开启");UpdateUi();}};
                UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Microphone,callbacks);UpdateUi();return;
            }
#elif UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_IOS
            if(!Application.HasUserAuthorization(UserAuthorization.Microphone)){RequestDesktopPermission();return;}
#endif
            BeginRecording();
        }
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_IOS
        private async void RequestDesktopPermission()
        {
            int stamp=permissionVersion;permissionPending=true;permissionDeadline=Now+20;UpdateUi();
            var request=Application.RequestUserAuthorization(UserAuthorization.Microphone);
            while(!request.isDone&&!disposed&&stamp==permissionVersion)await Task.Delay(30);
            if(disposed||stamp!=permissionVersion)return;
            if(Application.HasUserAuthorization(UserAuthorization.Microphone))permissionGranted=true;
            else{permissionPending=false;Message("麦克风未授权");UpdateUi();}
        }
#endif
        private async void BeginRecording()
        {
            if(!Current(version)||!connection.Voice.CanSpeak||claiming||connection.Voice.FloorBusy)return;
            int stamp=version;var token=context.Token;claiming=true;leaseId=Guid.NewGuid().ToString("N");UpdateUi();
            try
            {
                await Request("POST",endpoint+"/floor",Array.Empty<byte>(),leaseId,token);
                if(!Current(stamp))return;
                StopPlayback();receiveAfter=Now;connection.Voice.DiscardNotices();
                microphone=VoiceCapture.Start();
                if(microphone==null){Message("麦克风暂时无法使用");return;}
                recordBegan=Now;Message("你正在说话（5）",5,true);UpdateUi();
            }
            catch(OperationCanceledException){}
            catch(Exception){if(Current(stamp)){StopMicrophone();Message("暂时无法发言，请稍候再试");}}
            finally{if(stamp==version){claiming=false;if(microphone==null)ReleaseFloor();UpdateUi();}}
        }
        private void FinishRecording()
        {
            if(microphone==null)return;
            VoiceCapture capture=microphone;microphone=null;
            try
            {
                var samples=capture.Read(Now-recordBegan>=4.8);
                if(samples.Length<capture.Frequency*capture.Channels/5){Message("录音太短，请再试一次");return;}
                Send(samples,capture.Channels,capture.Frequency);
            }
            catch(Exception){Message("录音未发送，请再试一次");}
            finally{capture.Dispose();receiveAfter=Now;connection?.Voice.DiscardNotices();if(!encoding&&!uploading)ReleaseFloor();UpdateUi();}
        }
        private async void Send(float[] samples,int channels,int frequency)
        {
            int stamp=version;var token=context.Token;float gain=MatchVoiceSettings.InputPercent/100f;encoding=true;UpdateUi();
            try
            {
                byte[] encoded=await Task.Run(()=>VoiceCodec.Encode(VoiceSignal.PrepareInput(samples,channels,frequency,gain,token),channels,frequency,token),token);
                if(!Current(stamp))return;encoding=false;uploading=true;UpdateUi();
                await Request("POST",endpoint,encoded,Guid.NewGuid().ToString("N"),token);
                if(Current(stamp))
                {
                    SentClips++;leaseId=null;
                    messageUntil=0;playbackNotice=false;ui.MatchVoiceNotice(null);
                }
            }
            catch(OperationCanceledException){}
            catch(Exception){if(Current(stamp))Message("语音发送失败，请稍后再试");}
            finally{if(stamp==version){encoding=false;uploading=false;ReleaseFloor();UpdateUi();}}
        }
        private async void Download(RoomVoiceNotice notice)
        {
            int stamp=version;var token=context.Token;downloading=true;
            try
            {
                byte[] data=await Request("GET",endpoint+"/"+notice.Value.ClipId,null,null,token);
                if(!Current(stamp)||!MatchVoiceSettings.ReceiveEnabled||Recording||notice.ArrivedAt/(double)Stopwatch.Frequency<receiveAfter)return;
                byte[] hash;using(var sha=SHA256.Create())hash=sha.ComputeHash(data);
                if(!Google.Protobuf.ByteString.CopyFrom(hash).Equals(notice.Value.Sha256)||VoiceClipFormat.Validate(data).Samples!=notice.Value.Samples)
                    throw new InvalidDataException("voice_integrity");
                var samples=await Task.Run(()=>VoiceCodec.Decode(data,token),token);
                if(Current(stamp)&&MatchVoiceSettings.ReceiveEnabled&&!Recording&&playback.Count<3&&notice.ArrivedAt/(double)Stopwatch.Frequency>=receiveAfter)
                    playback.Enqueue((samples,notice.Value.SpeakerName,notice.ArrivedAt));
            }
            catch(OperationCanceledException){}
            catch(Exception){/* Expired/stale/muted voice is dropped without interrupting gameplay. */}
            finally{if(stamp==version)downloading=false;}
        }
        private sealed class BoundedDownload:DownloadHandlerScript
        {
            private readonly byte[] bytes=new byte[VoiceClipFormat.MaxBytes];private int count;
            public BoundedDownload():base(new byte[4096]){}
            protected override bool ReceiveData(byte[] data,int length)
            {if(length<0||data==null||count+length>bytes.Length)return false;Buffer.BlockCopy(data,0,bytes,count,length);count+=length;return true;}
            public byte[] Copy(){var result=new byte[count];Buffer.BlockCopy(bytes,0,result,0,count);return result;}
        }
        private async Task<byte[]> Request(string method,string url,byte[] bytes,string requestId,CancellationToken token,string accessToken=null)
        {
            token.ThrowIfCancellationRequested();
            using(var download=new BoundedDownload())
            using(var request=new UnityWebRequest(url,method))
            {
                request.disposeDownloadHandlerOnDispose=false;request.downloadHandler=download;request.timeout=8;
                request.SetRequestHeader("Authorization","Bearer "+(accessToken??connection.Voice.AccessToken));
                if(requestId!=null)request.SetRequestHeader("X-Ball-Voice-Id",requestId);
                if(bytes!=null){request.uploadHandler=new UploadHandlerRaw(bytes);request.SetRequestHeader("Content-Type","application/octet-stream");}
                if(method=="POST"&&url==endpoint&&!string.IsNullOrEmpty(leaseId))request.SetRequestHeader("X-Ball-Voice-Lease",leaseId);
                var done=new TaskCompletionSource<bool>();var operation=request.SendWebRequest();operation.completed+=_=>done.TrySetResult(true);
                using(token.Register(()=>{request.Abort();done.TrySetCanceled();}))await done.Task;
                token.ThrowIfCancellationRequested();
                if(request.result!=UnityWebRequest.Result.Success)throw new IOException("voice_http_"+request.responseCode);
                return download.Copy();
            }
        }
        private void Message(string text,float seconds=3,bool speaking=false){playbackNotice=false;ui.MatchVoiceNotice(text,speaking);messageUntil=Now+seconds;}
        private async void ReleaseFloor()
        {
            string id=leaseId;leaseId=null;if(string.IsNullOrEmpty(id)||connection==null||string.IsNullOrEmpty(endpoint))return;
            string url=endpoint+"/floor",access=connection.Voice.AccessToken;
            try{using(var timeout=new CancellationTokenSource(3000))await Request("DELETE",url,null,id,timeout.Token,access);}
            catch(Exception){/* Bounded server lease/disconnect cleanup is the fallback. */}
        }
        private void StopMicrophone(){if(microphone!=null){try{microphone.Dispose();}finally{microphone=null;}}}
        private void ApplyPlaybackVolume()
        {
            int percent=MatchVoiceSettings.OutputPercent;
            if(playing==null||playingSamples==null||playbackPercent==percent)return;
            playing.SetData(VoiceSignal.Playback(playingSamples,percent/100f),0);playbackPercent=percent;
        }
        private void ClearPlaybackNotice(){if(!playbackNotice)return;playbackNotice=false;ui.MatchVoiceNotice(null);}
        private void StopPlayback(){if(source!=null){source.Stop();source.clip=null;}if(playing!=null)UnityEngine.Object.Destroy(playing);playing=null;playingSamples=null;playback.Clear();ClearPlaybackNotice();}
        public void Suspend()
        {
            if(disposed)return;
            foreground=false;StopMicrophone();StopPlayback();ReleaseFloor();context.Cancel();context.Dispose();context=new CancellationTokenSource();
            version++;encoding=false;uploading=false;downloading=false;claiming=false;receiveAfter=Now;messageUntil=0;playbackNotice=false;ui.MatchVoiceNotice(null);
            // A permission sheet may itself take focus. Do not record until
            // the same current match is focused again; the request also expires.
            if(!permissionPending){permissionGranted=false;}
            UpdateUi();
        }
        private void ResetContext(){Suspend();permissionVersion++;permissionPending=false;permissionGranted=false;connection=null;session=0;endpoint=null;}
        public void Reset(){if(!disposed)ResetContext();}
        public void Dispose(){if(disposed)return;ResetContext();disposed=true;context.Cancel();context.Dispose();UnityEngine.Object.Destroy(root);}
    }
}
