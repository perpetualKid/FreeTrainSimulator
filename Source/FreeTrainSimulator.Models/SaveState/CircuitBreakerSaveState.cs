using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record CircuitBreakerSaveState
    {
        public string ScriptName { get; init; }
        public double DelayTimer { get; init; }
        public CircuitBreakerState CircuitBreakerState { get; init; }
        public TractionCutOffRelayState TractionCutOffRelayState { get; init; }
        public bool DriverClosingOrder { get; init; }
        public bool DriverOpeningOrder { get; init; }
        public bool DriverClosingAuthorization { get; init; }
        public bool ClosingAuthorization { get; init; }
    }
}
