using System;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Owned rectangular pins indexed by direction and then by signal location.</summary>
    public sealed class TrackCircuitPinMatrix
    {
        private readonly TrackCircuitPinSaveState[,] pins;

        public TrackCircuitPinMatrix(TrackCircuitPinSaveState[,] pins)
        {
            ArgumentNullException.ThrowIfNull(pins);
            this.pins = (TrackCircuitPinSaveState[,])pins.Clone();
        }

        public int DirectionCount => pins.GetLength(0);
        public int LocationCount => pins.GetLength(1);
        public TrackCircuitPinSaveState this[int direction, int location] => pins[direction, location];

        internal TrackCircuitPinSaveState[,] ToArray() => (TrackCircuitPinSaveState[,])pins.Clone();
    }
}