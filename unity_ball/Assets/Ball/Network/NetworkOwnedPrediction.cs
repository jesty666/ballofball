using System;
using System.Collections.Generic;
using Ball.Domain;
using Ball.Network.V1;

namespace Ball.Network
{
    // Rewinds only the controlled player's motion from a verified post-tick
    // state. Same-owner merges run through the native-derived shared physics.
    // Negotiated action receipts additionally identify provisional split/feed
    // births; enemy collisions and respawns still require authority. The result
    // is a display hypothesis, never a mutation of ReplicatedScene.
    public sealed partial class NetworkOwnedPrediction
    {
        // 140ms burst delay plus tick/fragment scheduling exceeded the old
        // 160ms cap in an actual capture. Six shared-physics steps cover that
        // measured gap; stale authority still disables sampling at 320ms.
        public const double MaxLeadSeconds = .24;
        public const double MaxStateSilenceSeconds = .32;
        private struct ControlSample { public uint Sequence, FeedStream; public double Time; public PlayerCommand Command; }
        private readonly List<ControlSample> controls = new List<ControlSample>(128);
        private readonly OwnedPredictionSimulation simulation = new OwnedPredictionSimulation();
        private readonly Body[] samples = new Body[16];
        private readonly V2[] corrections = new V2[16], displayed = new V2[16], velocities = new V2[16];
        private readonly int[] generations = new int[16];
        private readonly int[] observedGenerations = new int[16];
        private readonly double[] birthTimes = new double[16];
        private OwnedSimulationState authority;
        private string room;
        private uint roomGeneration, sessionGeneration, controlWatermark;
        private double arrival, lastAdvance, renderTime, clockSampleLocal, clockSampleServer, desiredLead, serverRate = 1;
        private bool initialized, sampling, reconcile;
        public bool Enabled { get; set; } = true;
        public bool HeldFeed80 {get;set;}
        public bool Active { get { return Enabled && sampling; } }
        public double LeadSeconds { get { return authority == null ? 0 : Math.Max(0, renderTime - authority.Tick * .04); } }
        public double RenderServerTimeSeconds { get { return renderTime; } }
        public int PendingControlCount { get { return controls.Count; } }
        public uint PresentationEpoch { get { return 0x80000000u | sessionGeneration; } }
        public long Reconciliations { get; private set; }
        public double EstimatedClockRate { get { return serverRate; } }

        public void Reset()
        {
            authority = null; room = null; initialized = sampling = reconcile = false;
            arrival = lastAdvance = renderTime = 0; controlWatermark = 0; controls.Clear();
            clockSampleLocal = clockSampleServer = desiredLead = 0; serverRate = 1;
            Array.Clear(samples, 0, 16); Array.Clear(corrections, 0, 16);
            Array.Clear(displayed, 0, 16); Array.Clear(velocities, 0, 16); Array.Clear(generations, 0, 16);
            Array.Clear(observedGenerations, 0, 16); Array.Clear(birthTimes, 0, 16);
            ResetActions();
        }

        public void Submit(ControlFrame frame, double localSeconds)
        {
            if (frame == null || frame.ControlSeq == 0 || !Finite(localSeconds) || frame.ControlSeq <= controlWatermark) return;
            if (controls.Count != 0 && frame.ControlSeq <= controls[controls.Count - 1].Sequence) return;
            if(!NativeInputCodec.TryDecodeControl(frame,out PlayerCommand command)) return;
            if(!command.HasNativeSteering&&command.Direction.LengthSquared>1)command.Direction=command.Direction.Normalized;
            command.FastHeldFeed=frame.FeedHeld&&HeldFeed80;
            // A queued latest-value control is an intent, not evidence that
            // the server ran one simulation step for every Submit callback.
            controls.Add(new ControlSample { Sequence = frame.ControlSeq, FeedStream = frame.FeedStreamSeq, Time = localSeconds,
                Command = command });
            if (controls.Count > 128) controls.RemoveAt(0);
        }

        public void Capture(ReplicatedScene scene, double localArrivalSeconds, double roundTripSeconds)
        {
            if (scene == null || scene.OwnedState == null || !Finite(localArrivalSeconds))
            { sampling = false; authority = null; return; }
            HeldFeed80=scene.HeldFeed80Enabled;
            bool newSession = authority == null || scene.RoomId != room || scene.RoomGeneration != roomGeneration ||
                scene.SessionGeneration != sessionGeneration || scene.ControlledSlot != authority.Owner;
            if (newSession)
            {
                Reset(); room = scene.RoomId; roomGeneration = scene.RoomGeneration; sessionGeneration = scene.SessionGeneration;
            }
            if (authority != null && scene.OwnedState.Tick < authority.Tick) return;
            authority = scene.OwnedState; arrival = localArrivalSeconds;
            controlWatermark = scene.ProcessedOwnedControlSequence;
            CaptureActions(scene);
            controls.RemoveAll(sample => sample.Sequence <= controlWatermark);
            double serverTime = authority.Tick * .04;
            for (int slot = 0; slot < 16; slot++)
            {
                Body body = authority.GetBody(slot);
                if (body.Active && body.Generation != observedGenerations[slot]) birthTimes[slot] = serverTime;
                observedGenerations[slot] = body.Active ? body.Generation : 0;
            }
            if (!initialized)
            {
                double lead = Finite(roundTripSeconds) ? Math.Max(0, Math.Min(.08, roundTripSeconds * .5)) : 0;
                desiredLead = lead; clockSampleLocal = localArrivalSeconds; clockSampleServer = serverTime;
                renderTime = serverTime + lead; lastAdvance = localArrivalSeconds; initialized = true;
            }
            else
            {
                double measuredLead = Finite(roundTripSeconds) ? Clamp(roundTripSeconds * .5, 0, .08) : desiredLead;
                desiredLead += .1 * (measuredLead - desiredLead);
                // Estimate frequency over several snapshots, so a 44ms host
                // advancing 40ms of physics does not accumulate wall-clock
                // drift forever. A single late packet cannot set the rate.
                double window = localArrivalSeconds - clockSampleLocal;
                if (window >= .4 && serverTime > clockSampleServer)
                {
                    double observed = Clamp((serverTime - clockSampleServer) / window, .75, 1.1);
                    serverRate += .35 * (observed - serverRate);
                    clockSampleLocal = localArrivalSeconds; clockSampleServer = serverTime;
                }
                // Keep a running clock across jittery arrivals. A snapshot
                // refresh never resets motion interpolation back to zero.
                renderTime = Math.Max(serverTime, Math.Min(serverTime + MaxLeadSeconds, renderTime));
                reconcile = true;
            }
        }

        public void Advance(double localSeconds)
        {
            if (!Enabled || authority == null || !initialized || !Finite(localSeconds)) { sampling = false; return; }
            double elapsed = Math.Max(0, Math.Min(.1, localSeconds - lastAdvance));
            lastAdvance = localSeconds;
            if (localSeconds - arrival > MaxStateSilenceSeconds || authority.Phase != MatchPhase.Playing)
            { sampling = false; return; }
            double baseTime = authority.Tick * .04;
            double targetTime = baseTime + desiredLead + Math.Max(0, localSeconds - arrival) * serverRate;
            double phaseError = targetTime - (renderTime + elapsed * serverRate);
            double clockRate = Clamp(serverRate + Clamp(phaseError * 3, -.2, .2), .5, 1.2);
            renderTime = Clamp(renderTime + elapsed * clockRate, baseTime, baseTime + MaxLeadSeconds);
            simulation.Install(authority);
            BeginActionReplay();
            double lead = Math.Max(0, renderTime - baseTime);
            int steps = (int)Math.Ceiling(lead / .04 - 1e-8);
            float alpha = steps == 0 ? 1 : (float)Math.Max(0, Math.Min(1, (lead - (steps - 1) * .04) / .04));
            // A confirmed projectile keeps its own flight after the owner has
            // no bodies. Body replay can stop early, but must not stop that
            // projectile's already bounded presentation clock with it.
            int confirmedFeedSteps = steps;
            float confirmedFeedAlpha = alpha;
            PlayerCommand command = InitialReplayCommand();
            // Replay pending wire intent on complete 40ms steps. All controls
            // queued before this base are eligible on its first future step;
            // controls queued later retain their relative timing.
            int controlIndex = 0;
            int completedSteps = 0;
            for (int step = 1; step <= steps; step++)
            {
                // At the bounded tail retain responsiveness to the newest
                // intent, including one submitted after its nominal tick.
                // This updates only the last hypothesis step, never the ACK.
                double commandTime = step == steps ? Math.Max(arrival + step * .04, localSeconds) : arrival + step * .04;
                while (controlIndex < controls.Count && controls[controlIndex].Time <= commandTime)
                {
                    ControlSample control = controls[controlIndex++]; command = control.Command;
                    SelectReplayFeedStream(control.FeedStream);
                }
                PlayerCommand stepCommand = command;
                SimulationActionSource source = PrepareReplayAction(ref stepCommand, commandTime);
                if(!actionsEnabled)
                {
                    stepCommand.Feed=false;stepCommand.FastHeldFeed=false;stepCommand.Split=false;
                    stepCommand.FeedClick=false;stepCommand.HasSplitDirection=false;
                }
                if (!(actionsEnabled ? simulation.Step(stepCommand, authority.Tick + step, source) :
                    simulation.Step(stepCommand, authority.Tick + step)))
                { steps = completedSteps; alpha = 1; break; }
                if (actionsEnabled) CaptureReplayBirths();
                completedSteps = step;
            }
            bool wasSampling = sampling; sampling = true;
            for (int slot = 0; slot < 16; slot++)
            {
                Body authoritativeBody = authority.GetBody(slot), predicted = simulation.GetBody(slot);
                // Original Move calls EatSelfBall, removes the sibling and
                // changes receiver score before its remaining integration.
                // Continue that trajectory instead of freezing all cells at
                // the last pre-merge step. The separate action path supplies
                // scoped identities for explicitly negotiated local births.
                bool sameLife = actionsEnabled ? ReplayBodyVisible(slot, predicted) :
                    authoritativeBody.Active && predicted.Generation == authoritativeBody.Generation;
                Body body = sameLife ? predicted : authoritativeBody;
                if (!sameLife) body.Active = false;
                V2 position = sameLife ? predicted.Previous + (predicted.Position - predicted.Previous) * alpha : authoritativeBody.Position;
                if (steps == 0) position = authoritativeBody.Position;
                V2 velocity = sameLife ? predicted.Velocity : authoritativeBody.Velocity;
                if (actionsEnabled)
                {
                    body = SampleActionBody(slot, body, position, velocity, elapsed, wasSampling);
                    displayed[slot] = body.Position; velocities[slot] = body.Velocity;
                    generations[slot] = body.Active ? body.Generation : 0; samples[slot] = body;
                    continue;
                }
                bool continuous = wasSampling && generations[slot] == body.Generation && body.Active;
                if (reconcile && continuous)
                {
                    V2 continuation = displayed[slot] + velocities[slot] * (float)elapsed;
                    V2 error = continuation - position;
                    corrections[slot] = error.LengthSquared <= 16 ? error : new V2();
                }
                else if (!continuous) corrections[slot] = new V2();
                {
                    float distance = corrections[slot].Length;
                    float settle = (float)(elapsed * Math.Max(.5, velocity.Length * .25));
                    corrections[slot] = settle >= distance ? new V2() : corrections[slot] * ((distance - settle) / distance);
                }
                body.Position = position + corrections[slot]; body.Previous = body.Position; body.Velocity = velocity;
                displayed[slot] = body.Position; velocities[slot] = velocity; generations[slot] = body.Active ? body.Generation : 0; samples[slot] = body;
            }
            if (actionsEnabled) SampleActionFeeds(steps, alpha, confirmedFeedSteps, confirmedFeedAlpha, elapsed, wasSampling);
            if (reconcile) Reconciliations++;
            reconcile = false;
        }

        public bool TryBodySample(int absoluteSlot, out Body body)
        {
            body = new Body();
            if (!Active || authority == null || absoluteSlot < authority.Owner * 16 || absoluteSlot >= (authority.Owner + 1) * 16) return false;
            body = samples[absoluteSlot - authority.Owner * 16];
            return body.Active;
        }
        public bool ControlsSlot(int absoluteSlot)
        { return Active && authority != null && absoluteSlot >= authority.Owner * 16 && absoluteSlot < (authority.Owner + 1) * 16; }
        public bool BridgeFromRendered(int absoluteSlot, int lifeGeneration, V2 renderedPosition)
        {
            if (!ControlsSlot(absoluteSlot) || !Finite(renderedPosition.X) || !Finite(renderedPosition.Y)) return false;
            int slot = absoluteSlot - authority.Owner * 16;
            Body body = samples[slot], canonical = authority.GetBody(slot);
            if (!body.Active || !canonical.Active || canonical.Generation != lifeGeneration || body.Generation != lifeGeneration) return false;
            V2 error = renderedPosition - body.Position;
            if(actionsEnabled)
            {
                if(sampleBodyIdentities[slot]==0 || !actionVisuals.TryGetValue(sampleBodyIdentities[slot],out var visual) ||
                    error.LengthSquared>16 || (visual.Correction+error).LengthSquared>16) return false;
                visual.Correction+=error; visual.Position=renderedPosition; displayed[slot]=renderedPosition;
                body.Position=body.Previous=renderedPosition; samples[slot]=body; return true;
            }
            V2 correction = corrections[slot] + error;
            if (error.LengthSquared > 16 || correction.LengthSquared > 16) return false;
            corrections[slot] = correction; displayed[slot] = renderedPosition;
            body.Position = body.Previous = renderedPosition; samples[slot] = body;
            return true;
        }
        public double BodyBirthTime(int absoluteSlot)
        { return ControlsSlot(absoluteSlot) ? (actionsEnabled ? ActionBodyBirthTime(absoluteSlot-authority.Owner*16) : birthTimes[absoluteSlot - authority.Owner * 16]) : -1; }
        private static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
        private static double Clamp(double value, double minimum, double maximum) { return Math.Max(minimum, Math.Min(maximum, value)); }
    }
}
