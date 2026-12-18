using FreeTrainSimulator.Common;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class DieselRefillInput : JournalInput
    {
        public DieselRefillInput(double clockTime) : base(clockTime) { }

        public required RefillRequest Request { get; init; }

        public override bool PayloadValid() => Request?.PayloadValid() == true && Request.Pressed.HasValue
            && Request.Pickup.Type == PickupType.FuelDiesel && Request.PlayerIndex == 0
            && Request.Pickup.IntakeCarIndex == 0 && Request.Pickup.ControllerCarIndex == 0;
    }
}