using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Ball.Network.V1;
using Ball.RoomServer;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

internal static class InputSchedulingChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }

    private static ReceivedInput Sample(uint sequence, SteeringIntent steering, uint split = 0, bool feed = false)
        => new(new InputFrame { InputSeq = sequence, Steering = steering, SplitActionSeq = split,
            DirectionX = steering == SteeringIntent.SetDirection ? 16384 : 0, FeedHeld = feed }, Stopwatch.GetTimestamp());

    public static async Task Run()
    {
        var skipped = new List<ReceivedInput>();
        var pending = new Queue<ReceivedInput>();
        Check(!InputTickScheduler.Take(pending, 0, skipped, out _), "Empty queue selected input");
        pending.Enqueue(Sample(1, SteeringIntent.SetDirection, feed: true));
        pending.Enqueue(Sample(2, SteeringIntent.Stop));
        Check(InputTickScheduler.Take(pending, 0, skipped, out var selected) && selected.Frame.InputSeq == 2 &&
            selected.Frame.Steering == SteeringIntent.Stop && !selected.Frame.FeedHeld && skipped.Single().Frame.InputSeq == 1,
            "Latest Stop/feed release was not selected");
        pending.Enqueue(Sample(3, SteeringIntent.SetDirection));
        pending.Enqueue(Sample(4, SteeringIntent.KeepDirection));
        pending.Enqueue(Sample(5, SteeringIntent.KeepDirection, split: 1));
        pending.Enqueue(Sample(6, SteeringIntent.Stop, split: 1));
        pending.Enqueue(Sample(7, SteeringIntent.KeepDirection, split: 2));
        pending.Enqueue(Sample(8, SteeringIntent.Stop, split: 2));
        Check(InputTickScheduler.Take(pending, 0, skipped, out selected) && selected.Frame.InputSeq == 5 &&
            selected.Frame.Steering == SteeringIntent.SetDirection && selected.Frame.DirectionX == 16384 &&
            skipped.Select(item => item.Frame.InputSeq).SequenceEqual(new uint[] { 3, 4 }),
            "KeepDirection lost inherited direction or first split was skipped");
        Check(InputTickScheduler.Take(pending, 1, skipped, out selected) && selected.Frame.InputSeq == 7 &&
            selected.Frame.Steering == SteeringIntent.Stop && selected.Frame.DirectionX == 0 &&
            skipped.Single().Frame.InputSeq == 6, "Second split lost Stop inheritance or ordering");
        Check(InputTickScheduler.Take(pending, 2, skipped, out selected) && selected.Frame.InputSeq == 8 && skipped.Count == 0,
            "Cumulative split sample replayed or skipped final Stop");
        Check(!InputTickScheduler.Take(pending, 2, skipped, out _), "Drained input replayed");
        var future = new ReceivedInput(new InputFrame(), long.MaxValue);
        Check(InputTickScheduler.QueueMicros(future, Stopwatch.GetTimestamp()) == 0, "Negative queue time exposed");
        Check(InputTickScheduler.ElapsedMicros(0, Stopwatch.Frequency) == 1000000, "Host interval unit is incorrect");
        Check(InputTickScheduler.ElapsedMicros(long.MinValue, long.MaxValue) == uint.MaxValue, "Host interval overflowed instead of saturating");
        var timed = new ReceivedInput(new InputFrame { InputSeq = 9, Steering = SteeringIntent.SetDirection }, 100, 45000);
        pending.Enqueue(timed);
        pending.Enqueue(new ReceivedInput(new InputFrame { InputSeq = 10, Steering = SteeringIntent.KeepDirection }, 200, 55000));
        Check(InputTickScheduler.Take(pending, 0, skipped, out selected) && selected.MailboxMicros == 55000 &&
            selected.EnqueuedAt == 200 && skipped.Single().MailboxMicros == 45000,
            "Coalescing confused mailbox timing between inputs");
        var timingWire = new InputResult { QueueMicros = 1000, MailboxMicros = 45000, SimulationMicros = 700 };
        Check(InputResult.Parser.ParseFrom(timingWire.ToByteArray()).Equals(timingWire), "Input timing fields did not round trip");
        Check(InputResult.Parser.ParseFrom(new byte[] { 8, 1 }).MailboxMicros == 0, "Legacy result timing defaults changed");

        using var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning));
        using var peer = new TestPeer();
        await using var actor = new RoomActor(new RoomSpec("INPUT", "INPUT", 1, "free", 1, 0, 1000,
            [new MemberSpec("player", 0, "Input")]), logs.CreateLogger("input-test"));
        Check(await actor.AttachAsync(peer, new AdmissionClaims("INPUT", 1, "player", 0, "player",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30, "input-ticket"), CancellationToken.None), "Input peer attach failed");
        var baseline = await peer.WaitFor(message => message.Baseline != null);
        Envelope Wrap() => new() { ProtocolVersion = 1, RoomId = "INPUT", RoomGeneration = 1,
            SessionGeneration = baseline.SessionGeneration, SubscriptionGeneration = baseline.SubscriptionGeneration,
            BaselineId = baseline.BaselineId };
        var committed = Wrap();
        committed.Committed = new StateCommitted { StateId = baseline.Baseline.StateId, StateSha256 = baseline.Baseline.StateSha256 };
        Check(actor.Receive(peer.Id, committed), "Commit mailbox full");
        var burst = new[] { Sample(1, SteeringIntent.SetDirection, feed: true), Sample(2, SteeringIntent.KeepDirection),
            Sample(3, SteeringIntent.KeepDirection, 1), Sample(4, SteeringIntent.KeepDirection, 1),
            Sample(5, SteeringIntent.KeepDirection, 2), Sample(6, SteeringIntent.Stop, 2) };
        foreach (var sample in burst) { var input = Wrap(); input.Input = sample.Frame; Check(actor.Receive(peer.Id, input), "Input mailbox full"); }
        var results = new List<InputResult>();
        for (int i = 0; i < burst.Length; i++) results.Add((await peer.WaitFor(message => message.InputResult != null)).InputResult);
        Check(results.Select(result => result.InputSeq).SequenceEqual(new uint[] { 1, 2, 3, 4, 5, 6 }), "Actor results arrived out of order");
        Check(results.Select(result => result.Result).SequenceEqual(new[] { "superseded", "superseded", "processed", "superseded", "processed", "processed" }),
            "Actor split boundaries not preserved");
        Check(results.Where(result => result.Result == "superseded").All(result => result.AppliedTick == 0), "Skipped sample claimed execution");
        Check(results.All(result => result.SimulationMicros <= result.QueueMicros), "Simulation timing is not contained in actor queue time");
        Check(results[2].AppliedTick + 1 == results[4].AppliedTick && results[4].AppliedTick + 1 == results[5].AppliedTick,
            "Split actions did not execute on separate consecutive ticks");
        var duplicate = Wrap(); duplicate.Input = burst[2].Frame;
        Check(actor.Receive(peer.Id, duplicate), "Duplicate mailbox full");
        var repeated = (await peer.WaitFor(message => message.InputResult != null)).InputResult;
        Check(repeated.Equals(results[2]), "Duplicate input was executed again instead of replaying original result");
        var status = JsonSerializer.SerializeToElement(actor.Status);
        Check(status.GetProperty("SplitActions").GetInt64() == 2,
            "Cumulative split sequence or duplicate input was counted as another split action");
        Check(peer.CloseReason == null, "Scheduling closed valid peer");
        Console.WriteLine("INPUT_SCHEDULING_CHECKS PASS stop feed_release keep_direction split_fifo cumulative_sequence ordered_results duplicate_result");
    }

    private sealed class TestPeer : IRoomPeer, IDisposable
    {
        private readonly ConcurrentQueue<Envelope> outgoing = new();
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationTokenSource Lifetime { get; } = new();
        public string? CloseReason { get; private set; }
        public int MaxPayloadBytes => IRoomPeer.MaxEnvelopeBytes;
        public bool SupportsLatestState => false;
        public bool SupportsCompactDeltas => false;
        public int MaxLatestPayloadBytes => MaxPayloadBytes;
        public bool Send(byte[] bytes) { outgoing.Enqueue(Envelope.Parser.ParseFrom(bytes)); return true; }
        public bool SendLatest(byte[] bytes) => Send(bytes);
        public void Stop(string reason) { CloseReason ??= reason; Lifetime.Cancel(); }
        public async Task<Envelope> WaitFor(Func<Envelope, bool> predicate)
        {
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed.TotalSeconds < 2)
            {
                while (outgoing.TryDequeue(out var message)) if (predicate(message)) return message;
                await Task.Delay(2);
            }
            throw new TimeoutException("Input scheduling peer response missing");
        }
        public void Dispose() => Lifetime.Dispose();
    }
}
