using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>Requested odometer counting direction.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class OdometerDirectionRequest
    {
        /// <summary>Gets whether the odometer should count up.</summary>
        public bool CountingUp { get; init; }
    }
}