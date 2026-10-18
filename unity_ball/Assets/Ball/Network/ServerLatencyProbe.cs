using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Ball.Network
{
    public static class ServerLatencyProbe
    {
        public static Task<double> MeasureAsync(string endpoint, CancellationToken cancellation)
        {
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme!="udp" || uri.Port<=0)
                throw new ArgumentException("Invalid UDP probe endpoint", nameof(endpoint));
            // Socket completion and the receive timestamp never depend on Unity's
            // main-thread frame rate. DNS/discovery are outside the RTT measurement.
            return Task.Run(async () =>
            {
                using (var stop=CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    stop.CancelAfter(TimeSpan.FromSeconds(3));
                    var pending=new List<Task<double>>();
                    try
                    {
                        IPAddress[] addresses;
                        if (IPAddress.TryParse(uri.DnsSafeHost, out var literal)) addresses=new[] { literal };
                        else
                        {
                            var lookup=Dns.GetHostAddressesAsync(uri.DnsSafeHost);
                            var deadline=Task.Delay(Timeout.Infinite, stop.Token);
                            if (await Task.WhenAny(lookup, deadline).ConfigureAwait(false)!=lookup)
                            { stop.Token.ThrowIfCancellationRequested(); throw new TimeoutException("UDP DNS timeout"); }
                            addresses=await lookup.ConfigureAwait(false);
                        }
                        var unique=new HashSet<IPAddress>();
                        foreach (var resolved in addresses)
                        {
                            var address=resolved.IsIPv4MappedToIPv6?resolved.MapToIPv4():resolved;
                            if ((address.AddressFamily!=AddressFamily.InterNetwork && address.AddressFamily!=AddressFamily.InterNetworkV6) ||
                                !unique.Add(address)) continue;
                            pending.Add(MeasureAddress(address, uri.Port, (pending.Count)*150, stop.Token));
                            if (pending.Count==4) break;
                        }
                        while (pending.Count>0)
                        {
                            var completed=await Task.WhenAny(pending).ConfigureAwait(false);
                            pending.Remove(completed);
                            try { return await completed.ConfigureAwait(false); }
                            catch (Exception error) when (error is SocketException || error is ObjectDisposedException || error is OperationCanceledException)
                            { stop.Token.ThrowIfCancellationRequested(); }
                        }
                        throw new SocketException((int)SocketError.HostUnreachable);
                    }
                    catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                    { throw new TimeoutException("UDP probe timeout"); }
                    finally
                    {
                        stop.Cancel();
                        // Observe/finish every parallel family attempt, including losers.
                        foreach (var attempt in pending) try { await attempt.ConfigureAwait(false); } catch { }
                    }
                }
            }, cancellation);
        }

        private static async Task<double> MeasureAddress(IPAddress address, int port, int delay, CancellationToken cancellation)
        {
            if (delay>0) await Task.Delay(delay, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            using (var socket=new UdpClient(address.AddressFamily))
            using (cancellation.Register(() => socket.Dispose()))
            {
                socket.Connect(address, port); // Connected UDP also filters other source endpoints.
                var request=ServerProbeProtocol.CreateRequest();
                long sent=Stopwatch.GetTimestamp();
                await socket.SendAsync(request, request.Length).ConfigureAwait(false);
                while (true)
                {
                    var response=await socket.ReceiveAsync().ConfigureAwait(false);
                    long received=Stopwatch.GetTimestamp();
                    cancellation.ThrowIfCancellationRequested();
                    if (ServerProbeProtocol.MatchesReply(response.Buffer, request))
                        return (received-sent)*1000.0/Stopwatch.Frequency;
                }
            }
        }
    }
}
