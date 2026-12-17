using System;
using System.IO;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems;

namespace Orts.Simulation.Commanding
{
    public sealed partial class CommandLog
    {
        private CruiseControl replaySpeedPreset;

        public bool SetDirectCruiseInput(MSTSLocomotive locomotive, DirectCruiseAction action, float? speed, Action beforeApply)
        {
            ArgumentNullException.ThrowIfNull(locomotive);
            ArgumentNullException.ThrowIfNull(beforeApply);
            if (!DirectCruiseInput.ValidRequest(action, speed))
                throw new ArgumentOutOfRangeException(nameof(action), "Invalid direct cruise request.");
            CruiseControl cruise = locomotive.CruiseControl;
            if (cruise == null || !DirectCruiseWouldChange(cruise, action, speed))
                return false;

            beforeApply();
            if (!DirectCruiseWouldChange(cruise, action, speed))
                return false;

            MarkManualHistoryIncomplete();
            bool supported = cruiseCabThrottleBaselineReady && CanReplayDirectCruise(locomotive, speed);
            DirectCruiseInput input = supported && PeriodicCommandJournalAcceptingInputs ? new DirectCruiseInput
            {
                ClockTime = Simulator.ClockTime,
                Action = action,
                Speed = speed,
                Mode = cruise.SpeedRegulatorMode,
                SelectedSpeedMpS = cruise.SelectedSpeedMpS,
                ResultSpeedMpS = speed.HasValue ? cruise.ResolveSelectedSpeedMpS(speed.Value) : cruise.SelectedSpeedMpS,
                SelectedAxles = cruise.SelectedNumberOfAxles,
                PresetPressed = cruise.SelectedSpeedPressed,
            } : null;
            CapturePeriodicCabInput(locomotive, supported, input?.PayloadValid() == true, input, action.ToString());
            ApplyDirectCruise(cruise, action, speed);
            return true;
        }

        private bool CanReplayDirectCruise(MSTSLocomotive locomotive, float? speed) => IsOriginalExploreLocomotive(locomotive)
            && locomotive.Train.Cars.Count == 1 && locomotive.CruiseCabThrottleEquipmentAvailable
            && locomotive.CruiseControl.CabThrottleJournalStateSettled
            && (!speed.HasValue || !locomotive.CruiseControl.SpeedSelectionEnablesAuto && speed.Value >= 0);

        private void ApplyJournalDirectCruise(DirectCruiseInput input)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            CruiseControl cruise = locomotive.CruiseControl;
            if (!CanReplayDirectCruise(locomotive, input.Speed) || cruise.SpeedRegulatorMode != input.Mode
                || cruise.SelectedSpeedMpS != input.SelectedSpeedMpS || cruise.SelectedNumberOfAxles != input.SelectedAxles
                || cruise.SelectedSpeedPressed != input.PresetPressed
                || (input.Speed.HasValue ? cruise.ResolveSelectedSpeedMpS(input.Speed.Value) : cruise.SelectedSpeedMpS) != input.ResultSpeedMpS
                || !DirectCruiseWouldChange(cruise, input.Action, input.Speed))
                throw new InvalidDataException("Journal direct cruise input does not match the recorded selector state.");

            ApplyDirectCruise(cruise, input.Action, input.Speed);
            if (input.Action == DirectCruiseAction.PressSpeedPreset)
                replaySpeedPreset = cruise;
            else if (input.Action == DirectCruiseAction.ReleaseSpeedPreset)
                replaySpeedPreset = null;
        }

        private void ReleaseReplaySpeedPreset()
        {
            replaySpeedPreset?.SelectedSpeedPressed = false;
            replaySpeedPreset = null;
        }

        private static bool DirectCruiseWouldChange(CruiseControl cruise, DirectCruiseAction action, float? speed) => action switch
        {
            DirectCruiseAction.SetSpeed => cruise.SpeedSelectionEnablesAuto || cruise.ResolveSelectedSpeedMpS(speed.Value) != cruise.SelectedSpeedMpS,
            DirectCruiseAction.PressSpeedPreset => !cruise.SelectedSpeedPressed || cruise.SpeedSelectionEnablesAuto || cruise.ResolveSelectedSpeedMpS(speed.Value) != cruise.SelectedSpeedMpS,
            DirectCruiseAction.ReleaseSpeedPreset => cruise.SelectedSpeedPressed,
            DirectCruiseAction.IncreaseAxles => true,
            DirectCruiseAction.DecreaseAxles => cruise.SelectedNumberOfAxles > 1,
            _ => false,
        };

        private static void ApplyDirectCruise(CruiseControl cruise, DirectCruiseAction action, float? speed)
        {
            switch (action)
            {
                case DirectCruiseAction.SetSpeed: cruise.SetSpeed(speed.Value); break;
                case DirectCruiseAction.PressSpeedPreset:
                    cruise.SetSpeed(speed.Value);
                    cruise.SelectedSpeedPressed = true;
                    break;
                case DirectCruiseAction.ReleaseSpeedPreset: cruise.SelectedSpeedPressed = false; break;
                case DirectCruiseAction.IncreaseAxles: cruise.NumerOfAxlesIncrease(); break;
                case DirectCruiseAction.DecreaseAxles: cruise.NumberOfAxlesDecrease(); break;
                default: throw new ArgumentOutOfRangeException(nameof(action));
            }
        }
    }
}