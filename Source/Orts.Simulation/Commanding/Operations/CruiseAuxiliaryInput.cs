using System;

using FreeTrainSimulator.Common;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record CruiseAuxiliaryInput : IJournalInput
    {
        public required double ClockTime { get; init; }
        public required CruiseAuxiliaryAction Action { get; init; }
        public required bool Pressed { get; init; }
        public required float Delta { get; init; }
        public required SpeedRegulatorMode Mode { get; init; }
        public required TrainCategory TrainType { get; init; }
        public required int TrainLength { get; init; }
        public required float SelectedSpeed { get; init; }
        public required float EffectiveSpeed { get; init; }
        public required float ResultSpeed { get; init; }
        public required bool ZoneActive { get; init; }
        public required bool ButtonPressed { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime) && Enum.IsDefined(Action) && Enum.IsDefined(TrainType)
            && Mode is SpeedRegulatorMode.Manual or SpeedRegulatorMode.Auto && TrainLength >= 0
            && float.IsFinite(SelectedSpeed) && float.IsFinite(EffectiveSpeed) && float.IsFinite(ResultSpeed)
            && float.IsFinite(Delta) && (Action == CruiseAuxiliaryAction.DeltaSpeed || Delta == 0)
            && (Action is CruiseAuxiliaryAction.ZeroSpeed or CruiseAuxiliaryAction.DeltaSpeed || !Pressed && !ButtonPressed);
    }
}
