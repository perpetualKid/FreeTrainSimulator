using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A driver request for brake equipment on the player train.</summary>
    [MemoryPackable]
    public sealed partial record TrainBrakeEquipmentRequest
    {
        /// <summary>The requested action, not the resulting equipment state.</summary>
        public required TrainBrakeEquipmentAction Action { get; init; }

        internal bool PayloadValid() => Action != TrainBrakeEquipmentAction.None && Enum.IsDefined(Action);
    }
}