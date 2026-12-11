using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A requested button or switch state for a script-defined TCS control.</summary>
    [MemoryPackable(GenerateType.VersionTolerant)]
    public sealed partial record TcsControlRequest
    {
        /// <summary>The zero-based index passed to the train control script.</summary>
        [MemoryPackOrder(0)]
        public required int? Index { get; init; }

        /// <summary>The button or switch behavior for this request.</summary>
        [MemoryPackOrder(1)]
        public required TcsControl Control { get; init; }

        /// <summary>The requested pressed or switched-on state.</summary>
        [MemoryPackOrder(2)]
        public required bool? Enabled { get; init; }

        internal bool IsValid() => Index >= 0 && Control is TcsControl.MomentaryButton or TcsControl.LatchedButton or TcsControl.Switch && Enabled.HasValue;
    }
}