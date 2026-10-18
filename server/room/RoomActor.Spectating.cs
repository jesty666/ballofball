using Ball.Domain;

namespace Ball.RoomServer;

public sealed record RoomSpectatingPlayer(string AccountId, int PlayerSlot, string Nickname, int SpectatorCount);
public sealed record RoomSpectatingSnapshot(string RoomId, uint RoomGeneration, string RequestId, string Mode,
    RoomSpectatingPlayer[] Players);

public sealed partial class RoomActor
{
    private RoomSpectatingSnapshot? spectatingSnapshot;
    private int nextSpectatingTick;
    public RoomSpectatingSnapshot? Spectating => Volatile.Read(ref spectatingSnapshot);

    // Publish a detached cosmetic snapshot on the actor thread. HTTP browsing
    // never traverses mutable sessions or puts one mailbox request per card.
    private void PublishSpectating()
    {
        if(!Spec.AllowSpectators || simulation.Phase==MatchPhase.Finished)
        { Volatile.Write(ref spectatingSnapshot,null); return; }
        if(simulation.Tick<nextSpectatingTick)return;
        nextSpectatingTick=simulation.Tick+25;
        var counts=sessions.Values.Where(s=>s.Claims.Role=="watch" && s.HasCommittedBaseline &&
            !s.Peer.Lifetime.IsCancellationRequested && WatchTarget(s.Claims,out _))
            .GroupBy(s=>s.Claims.WatchAccountId!).ToDictionary(g=>g.Key,g=>g.Count(),StringComparer.Ordinal);
        var players=sessions.Values.Where(s=>s.Claims.Role=="player" && s.HasCommittedBaseline &&
            !s.Peer.Lifetime.IsCancellationRequested && ActiveMember(s.Claims.AccountId)?.PlayerSlot==s.Claims.PlayerSlot)
            .Select(s=>new RoomSpectatingPlayer(s.Claims.AccountId,s.Claims.PlayerSlot,FeedbackName(s.Claims.PlayerSlot),
                counts.GetValueOrDefault(s.Claims.AccountId))).OrderBy(p=>p.PlayerSlot).ToArray();
        Volatile.Write(ref spectatingSnapshot,new(Spec.RoomId,Spec.RoomGeneration,Spec.RequestId,Spec.Mode,players));
    }
}
