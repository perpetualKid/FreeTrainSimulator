using System;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record AdhesionInput : IJournalInput
    {
        public required double ClockTime { get; init; }
        public required AdhesionAction Action { get; init; }
        public required bool AdvancedAdhesionBefore { get; init; }
        public required bool SimplifiedControls { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime) && Action is AdhesionAction.ResetWheelSlip or AdhesionAction.ToggleAdvancedAdhesion;
    }
}