using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>Records a route clock change; the inherited clock is the value immediately before the change.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class RouteClockShiftInput : JournalInput
    {
        public RouteClockShiftInput(double clockTime) : base(clockTime) { }

        /// <summary>Gets the native route clock immediately after the change.</summary>
        public required double AfterClock { get; init; }

        public override bool PayloadValid() => double.IsFinite(AfterClock) && AfterClock != ClockTime;
    }
}