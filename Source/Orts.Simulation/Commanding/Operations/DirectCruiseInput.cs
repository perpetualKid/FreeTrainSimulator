using FreeTrainSimulator.Common;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record DirectCruiseInput : IJournalInput
    {
        public required double ClockTime { get; init; }
        public required DirectCruiseAction Action { get; init; }
        /// <summary>Requested speed in the locomotive's configured cruise units.</summary>
        public required float? Speed { get; init; }
        public required SpeedRegulatorMode Mode { get; init; }
        public required float SelectedSpeedMpS { get; init; }
        public required float ResultSpeedMpS { get; init; }
        public required int SelectedAxles { get; init; }
        public required bool PresetPressed { get; init; }

        internal static bool ValidRequest(DirectCruiseAction action, float? speed) => action switch
        {
            DirectCruiseAction.SetSpeed or DirectCruiseAction.PressSpeedPreset => speed.HasValue && float.IsFinite(speed.Value),
            DirectCruiseAction.ReleaseSpeedPreset or DirectCruiseAction.IncreaseAxles or DirectCruiseAction.DecreaseAxles => !speed.HasValue,
            _ => false,
        };

        public bool PayloadValid() => double.IsFinite(ClockTime) && ValidRequest(Action, Speed) && (!Speed.HasValue || Speed.Value >= 0)
            && Mode is SpeedRegulatorMode.Manual or SpeedRegulatorMode.Auto && float.IsFinite(SelectedSpeedMpS) && SelectedSpeedMpS >= 0
            && float.IsFinite(ResultSpeedMpS) && ResultSpeedMpS >= 0 && SelectedAxles is >= 0 and < 1_000_000;
    }
}