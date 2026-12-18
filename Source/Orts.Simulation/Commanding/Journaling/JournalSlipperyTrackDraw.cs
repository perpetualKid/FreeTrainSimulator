using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record JournalSlipperyTrackDraw : IJournalInput
    {
        /// <summary>Route clock immediately before the recorded native step.</summary>
        public required double ClockTime { get; init; }
        public required SlipperyTrackDrawSite Site { get; init; }
        public required float LengthM { get; init; }
        public required float DistanceM { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime)
            && Site is SlipperyTrackDrawSite.SimpleAdhesion or SlipperyTrackDrawSite.AdvancedAdhesion
            && LengthM is >= 10 and <= 50 && DistanceM >= LengthM && DistanceM <= LengthM + 2000;
    }
}