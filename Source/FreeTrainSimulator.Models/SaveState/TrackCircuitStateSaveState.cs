using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
#pragma warning disable CA1815 // Override equals and operator equals on value types
    public readonly struct TrainReservationItemSaveState
#pragma warning restore CA1815 // Override equals and operator equals on value types
    {
        public readonly int TrainNumber;
        public readonly Direction Direction;

        public TrainReservationItemSaveState(int trainNumber, Direction direction)
        {
            Direction = direction;
            TrainNumber = trainNumber;
        }
    }

    /// <summary>Ordered occupation and reservation state for one track circuit.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TrackCircuitStateSaveState
    {
        public ImmutableArray<TrainReservationItemSaveState> OccupationStates { get; init; }
        public TrainReservationItemSaveState? TrainReservation { get; init; }
        public int SignalReserved { get; init; }
        public ImmutableArray<TrainReservationItemSaveState> TrainPreReserved { get; init; }
        public ImmutableArray<TrainReservationItemSaveState> TrainClaimed { get; init; }
        public bool Forced { get; init; }
    }
}
