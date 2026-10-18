using System;
using System.Threading;
using System.Threading.Tasks;
using Ball.Network;
using UnityEngine;
using UnityEngine.Networking;

namespace Ball.Runtime
{
    public sealed partial class BallApplication
    {
        [Serializable] private sealed class ServerNetworkDto { public string udpEndpoint; public int probeVersion; }
        private CancellationTokenSource homeProbeLifetime;
        private string homeProbeActiveEndpoint, homeProbeConfigEndpoint, homeProbeUdpEndpoint;
        private float homeProbeConfigUntil;

        private void CancelHomeServerProbe()
        { homeProbeLifetime?.Cancel(); nextHomeProbe=0; }

        private async Task<string> HomeUdpEndpoint(string endpoint, CancellationToken cancellation)
        {
            if(homeProbeConfigEndpoint==endpoint&&Time.realtimeSinceStartup<homeProbeConfigUntil)
                return homeProbeUdpEndpoint;
            using(var request=UnityWebRequest.Get(endpoint.TrimEnd('/')+"/v1/network"))
            {
                request.timeout=3;
                var operation=request.SendWebRequest();
                while(!operation.isDone) { cancellation.ThrowIfCancellationRequested(); await Task.Yield(); }
                cancellation.ThrowIfCancellationRequested();
                if(request.result!=UnityWebRequest.Result.Success||request.downloadedBytes>4096)
                    throw new InvalidOperationException("UDP discovery unavailable");
                var config=JsonUtility.FromJson<ServerNetworkDto>(request.downloadHandler.text);
                if(config==null||config.probeVersion!=1||!Uri.TryCreate(config.udpEndpoint,UriKind.Absolute,out var uri)||
                    uri.Scheme!="udp"||uri.Port<=0)
                    throw new InvalidOperationException("UDP probe unavailable");
                homeProbeConfigEndpoint=endpoint; homeProbeUdpEndpoint=config.udpEndpoint;
                homeProbeConfigUntil=Time.realtimeSinceStartup+60;
                return config.udpEndpoint;
            }
        }

        private async void ProbeHomeServer()
        {
            homeProbeRunning=true;
            string endpoint=homeProbeActiveEndpoint=businessEndpoint;
            int generation=networkPageGeneration;
            var stop=new CancellationTokenSource(); homeProbeLifetime=stop;
            if(ui.HomeVisible)ui.HomeServerProbe(0,false,checking:true);
            try
            {
                string udp=await HomeUdpEndpoint(endpoint,stop.Token);
                double milliseconds=await ServerLatencyProbe.MeasureAsync(udp,stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                if(NetworkCurrent(generation)&&ui.HomeVisible&&endpoint==businessEndpoint)
                    ui.HomeServerProbe(milliseconds,true);
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
            catch(Exception error)
            {
                homeProbeConfigUntil=0; // Re-discover after endpoint changes/outages.
                if(!stop.IsCancellationRequested&&NetworkCurrent(generation)&&ui.HomeVisible&&endpoint==businessEndpoint)
                    ui.HomeServerProbe(0,false,timedOut:error is TimeoutException);
            }
            finally
            {
                if(homeProbeLifetime==stop)homeProbeLifetime=null;
                stop.Dispose(); homeProbeRunning=false;
            }
        }
    }
}
