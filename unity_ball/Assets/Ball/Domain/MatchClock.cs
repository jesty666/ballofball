namespace Ball.Domain
{
    /// <summary>
    /// Fixed-step accumulator shared by the application shell and replay tools.
    /// It deliberately knows nothing about Unity or the match model.
    /// </summary>
    public sealed class MatchClock
    {
        public const float Step = MatchConfig.Step;
        public const float MaxAccumulation = 0.24f;

        public float Accumulator { get; private set; }
        public float Alpha { get { return Accumulator / Step; } }

        public void Reset() { Accumulator = 0f; }

        public void Add(float unscaledDelta)
        {
            if (unscaledDelta <= 0f) return;
            Accumulator += unscaledDelta < MaxAccumulation ? unscaledDelta : MaxAccumulation;
            if (Accumulator > MaxAccumulation) Accumulator = MaxAccumulation;
        }

        public bool CanStep() { return Accumulator >= Step; }

        public void ConsumeStep()
        {
            Accumulator -= Step;
            if (Accumulator < 0f) Accumulator = 0f;
        }
    }
}
