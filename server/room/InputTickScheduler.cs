using System.Diagnostics;
using Ball.Network.V1;

namespace Ball.RoomServer;

public readonly record struct ReceivedInput(InputFrame Frame, long EnqueuedAt, uint MailboxMicros = 0);

public static class InputTickScheduler
{
    // Continuous samples may be superseded, but stop at the first unapplied split.
    public static bool Take(Queue<ReceivedInput> pending, uint lastSplit,
        List<ReceivedInput> superseded, out ReceivedInput selected)
    {
        superseded.Clear();
        if (!pending.TryDequeue(out selected)) return false;
        while (selected.Frame.SplitActionSeq <= lastSplit && pending.TryDequeue(out var next))
        {
            superseded.Add(selected);
            // KeepDirection depends on the last explicit sample, even if it is skipped.
            if (next.Frame.Steering == SteeringIntent.KeepDirection && selected.Frame.Steering != SteeringIntent.KeepDirection)
            {
                var resolved = next.Frame.Clone();
                resolved.Steering = selected.Frame.Steering;
                resolved.DirectionX = selected.Frame.DirectionX;
                resolved.DirectionY = selected.Frame.DirectionY;
                next = next with { Frame = resolved };
            }
            selected = next;
        }
        return true;
    }

    public static uint QueueMicros(ReceivedInput input, long now)
        => ElapsedMicros(input.EnqueuedAt, now);

    public static uint ElapsedMicros(long started, long now)
    {
        double elapsed = Math.Max(0, (double)now - started) * 1000000.0 / Stopwatch.Frequency;
        return (uint)Math.Min(uint.MaxValue, elapsed);
    }
}
