using System.Collections.Immutable;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>The ordered circuit elements of a route or subpath.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TrackCircuitPartialPathRouteSaveState
    {
        public ImmutableArray<TrackCircuitRouteElementSaveState> RouteElements { get; init; }
    }
}
