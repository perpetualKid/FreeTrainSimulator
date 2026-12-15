using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable]
    public sealed partial record TrainDoorRequest
    {
        /// <summary>The selected side in train coordinates.</summary>
        public required DoorSide? Side { get; init; }

        /// <summary>The requested position, subject to each door's lock.</summary>
        public required bool? Open { get; init; }

        internal bool PayloadValid() => Side is DoorSide.Left or DoorSide.Right && Open.HasValue;
    }
}