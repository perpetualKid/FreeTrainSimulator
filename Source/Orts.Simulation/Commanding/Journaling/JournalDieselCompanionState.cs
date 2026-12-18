using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record JournalDieselCompanionState
    {
        public required string CarId { get; init; }
        public required float PendingFuelConsumption { get; init; }
        public required float FuelFraction { get; init; }
        public required TractionCutOffRelayState PreviousRelayState { get; init; }
    }
}