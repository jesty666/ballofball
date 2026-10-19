using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Ball.Network;
using UnityEngine;
using UnityEngine.Networking;
namespace Ball.Runtime
{
    public sealed class MatchChat:IDisposable
    {
        [Serializable] private sealed class Entry {public long id;public string name,text;}
        [Serializable] private sealed class Reply {public long cursor;public Entry[] messages;}
        [Serializable] private sealed class Body {public string text,requestId;}
        private readonly ScreenUI ui;
        private RoomConnection connection;
        private string access,endpoint;
        private long? cursor;
        private bool busy,sending,active,disposed;
        private double nextPoll,nextSend;
        private int generation;
        private CancellationTokenSource lifetime=new CancellationTokenSource();
        public MatchChat(ScreenUI ui){this.ui=ui;}
        public void Tick(RoomConnection current,bool foreground)
        {
            if(disposed)return;
            if(!foreground){Suspend();return;}
            if(!ReferenceEquals(connection,current)||access!=current?.Voice.AccessToken)
            {Reset();connection=current;access=current?.Voice.AccessToken;
                if(current!=null&&!string.IsNullOrEmpty(current.VoiceHttpEndpoint))
                {var url=new UriBuilder(current.VoiceHttpEndpoint);url.Scheme=url.Scheme=="wss"?"https":"http";url.Path=url.Path.TrimEnd('/')+"/chat";url.Query="";url.Fragment="";endpoint=url.Uri.AbsoluteUri;}}
            active=true;
            bool ready=current!=null&&current.IsConnected&&current.Failure==null&&current.Scene.Ready&&current.Voice.Ready&&!string.IsNullOrEmpty(endpoint);
            bool watch=ready&&current.Scene.ControlledSlot<0;
            ui.SpectatorChatState(watch&&!sending&&Time.realtimeSinceStartupAsDouble>=nextSend);
            if(ready&&!watch&&!busy&&Time.realtimeSinceStartupAsDouble>=nextPoll)Poll();
        }
        private bool Current(int stamp)=>!disposed&&active&&generation==stamp&&connection!=null&&connection.IsConnected&&connection.Failure==null;
        private async void Poll()
        {
            int stamp=generation;busy=true;nextPoll=Time.realtimeSinceStartupAsDouble+1;
            try{var reply=await Request("GET",endpoint+(cursor.HasValue?"?after="+cursor.Value:""),null,lifetime.Token);
                if(!Current(stamp))return;cursor=reply.cursor;
                foreach(var entry in reply.messages??new Entry[0])ui.ShowSpectatorMessage(entry.name,entry.text);}
            catch(Exception error){if(Current(stamp))nextPoll=error.Message=="chat_http_404"?double.PositiveInfinity:Time.realtimeSinceStartupAsDouble+3;}
            finally{if(stamp==generation)busy=false;}
        }
        public async void Send(string text)
        {
            if(disposed||!active||connection==null||connection.Scene.ControlledSlot>=0||!connection.Voice.Ready||sending||Time.realtimeSinceStartupAsDouble<nextSend)return;
            int stamp=generation;sending=true;nextSend=Time.realtimeSinceStartupAsDouble+5;
            try{await Request("POST",endpoint,JsonUtility.ToJson(new Body{text=text,requestId=Guid.NewGuid().ToString("N")}),lifetime.Token);
                if(Current(stamp))ui.NetworkHudMessage("已发送给被观战玩家");}
            catch(Exception error){if(Current(stamp))ui.NetworkHudMessage(error.Message=="chat_http_429"?"发送间隔为5秒，请稍后再发":"消息发送失败，请稍后重试");}
            finally{if(stamp==generation)sending=false;}
        }
        private async Task<Reply> Request(string method,string url,string body,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using(var request=new UnityWebRequest(url,method))
            {
                request.timeout=5;request.downloadHandler=new DownloadHandlerBuffer();request.SetRequestHeader("Authorization","Bearer "+access);
                if(body!=null){request.uploadHandler=new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));request.SetRequestHeader("Content-Type","application/json");}
                var done=new TaskCompletionSource<bool>();var operation=request.SendWebRequest();operation.completed+=_=>done.TrySetResult(true);
                using(token.Register(()=>{request.Abort();done.TrySetCanceled();}))await done.Task;
                token.ThrowIfCancellationRequested();if(request.result!=UnityWebRequest.Result.Success)throw new Exception("chat_http_"+request.responseCode);
                return JsonUtility.FromJson<Reply>(request.downloadHandler.text);
            }
        }
        public void Suspend(){if(!active)return;Reset();}
        public void Reset(){generation++;lifetime.Cancel();lifetime.Dispose();lifetime=new CancellationTokenSource();connection=null;access=endpoint=null;cursor=null;busy=sending=active=false;nextPoll=nextSend=0;}
        public void Dispose(){if(disposed)return;Reset();disposed=true;lifetime.Dispose();}
    }
}
