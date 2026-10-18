using System;

namespace Ball.Domain
{
    // Transport-independent identity supplied by the authoritative selector.
    // A feed ordinal is consumed by its caller only when the real gate opens.
    public readonly struct SimulationActionSource
    {
        public readonly uint SessionGeneration, SplitActionSequence, FeedStreamSequence, FeedEmissionOrdinal;
        public SimulationActionSource(uint sessionGeneration, uint splitActionSequence, uint feedStreamSequence, uint feedEmissionOrdinal)
        { SessionGeneration = sessionGeneration; SplitActionSequence = splitActionSequence; FeedStreamSequence = feedStreamSequence; FeedEmissionOrdinal = feedEmissionOrdinal; }
    }

    public enum SimulationBirthKind { Split = 1, Feed = 2, FeedClick = 3 }

    public readonly struct SimulationActionAttempt
    {
        public readonly SimulationBirthKind Kind;
        public readonly int Owner, SpawnVersion, AppliedTick, FirstBirthIndex, BirthCount;
        public readonly long ActionClockMilliseconds;
        public readonly SimulationActionSource Source;
        public readonly bool FeedPulseOpened;
        public bool SplitAttempted { get { return Kind == SimulationBirthKind.Split; } }
        internal SimulationActionAttempt(SimulationBirthKind kind, int owner, int spawn, int tick, long clock,
            SimulationActionSource source, int first, int count, bool opened)
        { Kind = kind; Owner = owner; SpawnVersion = spawn; AppliedTick = tick; ActionClockMilliseconds = clock;
            Source = source; FirstBirthIndex = first; BirthCount = count; FeedPulseOpened = opened; }
    }

    public readonly struct SimulationBirth
    {
        public readonly SimulationBirthKind Kind;
        public readonly int Owner, SpawnVersion, AppliedTick, AttemptIndex, ParentAbsoluteSlot, ParentLifeGeneration, ChildAbsoluteSlot, ChildLifeGeneration;
        public readonly long ActionClockMilliseconds;
        public readonly SimulationActionSource Source;
        public readonly bool PostStepAlive;
        internal SimulationBirth(SimulationBirthKind kind, int owner, int spawn, int tick, long clock, SimulationActionSource source,
            int attempt, int parent, int parentLife, int child, int childLife, bool alive)
        { Kind = kind; Owner = owner; SpawnVersion = spawn; AppliedTick = tick; ActionClockMilliseconds = clock; Source = source;
            AttemptIndex = attempt; ParentAbsoluteSlot = parent; ParentLifeGeneration = parentLife;
            ChildAbsoluteSlot = child; ChildLifeGeneration = childLife; PostStepAlive = alive; }
        internal SimulationBirth WithAlive(bool alive)
        { return new SimulationBirth(Kind, Owner, SpawnVersion, AppliedTick, ActionClockMilliseconds, Source,
            AttemptIndex, ParentAbsoluteSlot, ParentLifeGeneration, ChildAbsoluteSlot, ChildLifeGeneration, alive); }
    }

    // Arrays never escape. An already captured frame stays unchanged after the
    // next step, slot reuse, checkpoint restore, or caller-owned array mutation.
    public sealed class SimulationActionTrace
    {
        public const int MaxAttempts = 2, MaxBirths = 32;
        public readonly int Tick, Owner;
        private readonly SimulationActionAttempt[] attempts;
        private readonly SimulationBirth[] births;
        public int AttemptCount { get { return attempts.Length; } }
        public int BirthCount { get { return births.Length; } }
        public bool SplitAttempted
        { get { for (int i = 0; i < attempts.Length; i++) if (attempts[i].SplitAttempted) return true; return false; } }
        public bool FeedPulseOpened
        { get { for (int i = 0; i < attempts.Length; i++) if (attempts[i].FeedPulseOpened) return true; return false; } }
        internal SimulationActionTrace(int tick, int owner, SimulationActionAttempt[] sourceAttempts, int attemptCount, SimulationBirth[] sourceBirths, int birthCount)
        {
            Tick = tick; Owner = owner;
            attempts = new SimulationActionAttempt[attemptCount]; births = new SimulationBirth[birthCount];
            if (attemptCount != 0) Array.Copy(sourceAttempts, attempts, attemptCount);
            if (birthCount != 0) Array.Copy(sourceBirths, births, birthCount);
        }
        public SimulationActionAttempt Attempt(int index) { return attempts[index]; }
        public SimulationBirth Birth(int index) { return births[index]; }
        public SimulationActionAttempt[] CopyAttempts() { return (SimulationActionAttempt[])attempts.Clone(); }
        public SimulationBirth[] CopyBirths() { return (SimulationBirth[])births.Clone(); }
    }

    public sealed partial class MatchSimulation
    {
        private sealed class BirthOwnerBuffer
        {
            public readonly SimulationActionAttempt[] Attempts = new SimulationActionAttempt[SimulationActionTrace.MaxAttempts];
            public readonly SimulationBirth[] Births = new SimulationBirth[SimulationActionTrace.MaxBirths];
            public SimulationActionSource Source;
            public int AttemptCount, BirthCount;
        }
        private BirthOwnerBuffer[] birthOwners;
        private SimulationActionSource[] birthSources;
        private bool birthSourcesPrepared, birthStepComplete;
        private int birthCompletedTick;
        private object birthCompletedRandom;

        public void Step(PlayerCommand[] commands, SimulationActionSource[] sources)
        {
            if (commands == null || commands.Length != Config.Players || sources == null || sources.Length != Config.Players)
                throw new ArgumentException("One command and action source per player is required");
            // Validate the entire command batch before changing visible trace.
            for (int owner = 0; owner < commands.Length; owner++) SimulationStateCodec.ValidateCommand(commands[owner]);
            if (birthSources == null) birthSources = new SimulationActionSource[Config.Players];
            Array.Copy(sources, birthSources, sources.Length);
            for (int owner = 0; owner < commands.Length; owner++)
            {
                SimulationActionSource source = birthSources[owner];
                bool empty = source.SessionGeneration == 0;
                if ((empty && (source.SplitActionSequence != 0 || source.FeedStreamSequence != 0 || source.FeedEmissionOrdinal != 0)) ||
                    (!empty && (!humanControlled[owner] || source.SessionGeneration == uint.MaxValue ||
                        source.SplitActionSequence == uint.MaxValue || source.FeedStreamSequence == uint.MaxValue || source.FeedEmissionOrdinal == uint.MaxValue ||
                        (commands[owner].Split ? source.SplitActionSequence == 0 : source.SplitActionSequence != 0) ||
                        (commands[owner].Feed && (source.FeedStreamSequence == 0 || source.FeedEmissionOrdinal == 0)) ||
                        (source.FeedStreamSequence == 0 && source.FeedEmissionOrdinal != 0))))
                    throw new ArgumentException("Invalid scoped action source", "sources");
            }
            birthSourcesPrepared = true;
            try { Step(commands); }
            finally { birthSourcesPrepared = false; }
        }

        public SimulationActionTrace CaptureActionTrace(int owner)
        {
            if (owner < 0 || owner >= Config.Players) throw new ArgumentOutOfRangeException("owner");
            // RestoreRandomOperations replaces Random even for a same-tick
            // restore. Bind trace to that identity without changing a single
            // physics checkpoint/hash field or adding a restore hook.
            BirthOwnerBuffer buffer = birthOwners == null ? null : birthOwners[owner];
            if (!birthStepComplete || birthCompletedTick != Tick || !ReferenceEquals(birthCompletedRandom, random) || buffer == null)
                return new SimulationActionTrace(Tick, owner, null, 0, null, 0);
            return new SimulationActionTrace(Tick, owner, buffer.Attempts, buffer.AttemptCount, buffer.Births, buffer.BirthCount);
        }

        // Rewind callers consume this step immediately using their own fixed
        // buffers. No live Domain arrays or mutable trace references escape.
        // Only the returned counts are valid; unused destination cells remain
        // untouched. CaptureActionTrace still returns an immutable snapshot.
        public void CopyActionTrace(int owner, SimulationActionAttempt[] attempts, SimulationBirth[] births,
            out int attemptCount, out int birthCount)
        {
            if (owner < 0 || owner >= Config.Players) throw new ArgumentOutOfRangeException("owner");
            if (attempts == null || attempts.Length < SimulationActionTrace.MaxAttempts)
                throw new ArgumentException("A complete fixed attempt buffer is required", "attempts");
            if (births == null || births.Length < SimulationActionTrace.MaxBirths)
                throw new ArgumentException("A complete fixed birth buffer is required", "births");
            BirthOwnerBuffer buffer = birthOwners == null ? null : birthOwners[owner];
            if (!birthStepComplete || birthCompletedTick != Tick || !ReferenceEquals(birthCompletedRandom, random) || buffer == null)
            { attemptCount = birthCount = 0; return; }
            attemptCount = buffer.AttemptCount; birthCount = buffer.BirthCount;
            if (attemptCount != 0) Array.Copy(buffer.Attempts, attempts, attemptCount);
            if (birthCount != 0) Array.Copy(buffer.Births, births, birthCount);
        }

        private void BeginBirthStep()
        {
            birthStepComplete = false;
            if (birthOwners == null && !birthSourcesPrepared) return;
            if (birthOwners == null) birthOwners = new BirthOwnerBuffer[Config.Players];
            for (int owner = 0; owner < birthOwners.Length; owner++)
            {
                SimulationActionSource source = birthSourcesPrepared ? birthSources[owner] : new SimulationActionSource();
                BirthOwnerBuffer buffer = birthOwners[owner];
                if (buffer == null && source.SessionGeneration != 0) buffer = birthOwners[owner] = new BirthOwnerBuffer();
                if (buffer == null) continue;
                buffer.AttemptCount = buffer.BirthCount = 0; buffer.Source = source;
            }
        }
        private int BeginBirthAttempt(int owner, SimulationBirthKind kind, long actionClock)
        {
            BirthOwnerBuffer buffer = birthOwners == null ? null : birthOwners[owner];
            if (buffer == null || buffer.Source.SessionGeneration == 0 || !humanControlled[owner]) return -1;
            if (buffer.AttemptCount >= SimulationActionTrace.MaxAttempts) throw new InvalidOperationException("Action trace attempt bound exceeded");
            int index = buffer.AttemptCount++;
            buffer.Attempts[index] = new SimulationActionAttempt(kind, owner, SpawnVersions[owner], Tick, actionClock,
                buffer.Source, buffer.BirthCount, 0, false);
            return index;
        }
        private void OpenBirthFeedPulse(int owner, int index)
        {
            if (index < 0) return;
            BirthOwnerBuffer buffer = birthOwners[owner]; SimulationActionAttempt a = buffer.Attempts[index];
            buffer.Attempts[index] = new SimulationActionAttempt(a.Kind, a.Owner, a.SpawnVersion, a.AppliedTick,
                a.ActionClockMilliseconds, a.Source, a.FirstBirthIndex, a.BirthCount, true);
        }
        private void RecordBirth(int owner, int index, int parent, int parentLife, int child, int childLife)
        {
            if (index < 0) return;
            BirthOwnerBuffer buffer = birthOwners[owner]; SimulationActionAttempt a = buffer.Attempts[index];
            if (buffer.BirthCount >= SimulationActionTrace.MaxBirths) throw new InvalidOperationException("Action trace birth bound exceeded");
            buffer.Births[buffer.BirthCount++] = new SimulationBirth(a.Kind, owner, a.SpawnVersion, a.AppliedTick, a.ActionClockMilliseconds,
                a.Source, index, parent, parentLife, child, childLife, false);
            buffer.Attempts[index] = new SimulationActionAttempt(a.Kind, a.Owner, a.SpawnVersion, a.AppliedTick,
                a.ActionClockMilliseconds, a.Source, a.FirstBirthIndex, a.BirthCount + 1, a.FeedPulseOpened);
        }
        private void CompleteBirthStep()
        {
            if (birthOwners != null)
                for (int owner = 0; owner < birthOwners.Length; owner++)
                {
                    BirthOwnerBuffer buffer = birthOwners[owner]; if (buffer == null) continue;
                    for (int i = 0; i < buffer.BirthCount; i++)
                    {
                        SimulationBirth birth = buffer.Births[i];
                        bool alive = birth.Kind == SimulationBirthKind.Split
                            ? Bodies[birth.ChildAbsoluteSlot].Active && Bodies[birth.ChildAbsoluteSlot].Generation == birth.ChildLifeGeneration
                            : Pellets[birth.ChildAbsoluteSlot].Active && Pellets[birth.ChildAbsoluteSlot].LifeGeneration == birth.ChildLifeGeneration;
                        buffer.Births[i] = birth.WithAlive(alive);
                    }
                }
            birthCompletedTick = Tick; birthCompletedRandom = random; birthStepComplete = true;
        }
    }
}
