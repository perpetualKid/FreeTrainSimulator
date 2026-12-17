using System;
using System.IO;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public sealed partial class CommandLog
    {
        /// <summary>Applies a cab combined-handle request, journaling the supported throttle/air-brake variant.</summary>
        public void SetCabCombinedAirBrake(MSTSLocomotive locomotive, float value, Action beforeApply)
        {
            ArgumentNullException.ThrowIfNull(locomotive);
            ArgumentNullException.ThrowIfNull(beforeApply);
            if (!float.IsFinite(value))
                return;

            float normalized = Math.Clamp(value, 0, 1);
            bool manualCruise = locomotive.CruiseControl != null;
            if (!IsCombinedAirBrakeJournalTarget(locomotive) || brakeJournalRecording != null
                || !locomotive.TryResolveCombinedAirBrake(normalized, out bool trainBrake, out float controlValue))
            {
                // Keep the existing cruise preparation/selector and legacy combined-handle paths.
                if (manualCruise)
                    SetCruiseCabThrottle(locomotive, value, true, beforeApply);
                else if (value != locomotive.GetCabThrottleInputPosition(true))
                {
                    beforeApply();
                    locomotive.SetCombinedHandleValue(value);
                }
                return;
            }

            if (normalized == locomotive.GetCabThrottleInputPosition(true) || !CombinedAirBrakeWouldChange(locomotive, trainBrake, controlValue))
                return;

            beforeApply();
            bool supported = !manualCruise || cruiseCabThrottleBaselineReady;
            CombinedAirBrakeInput input = supported && PeriodicCommandJournalAcceptingInputs ? new CombinedAirBrakeInput
            {
                ClockTime = Simulator.ClockTime,
                Value = normalized,
                SplitPosition = locomotive.CombinedControlSplitPosition,
                ControlValue = controlValue,
                TrainBrake = trainBrake,
                ManualCruise = manualCruise,
            } : null;
            CapturePeriodicCabInput(locomotive, supported, input?.PayloadValid() == true, input, nameof(SetCabCombinedAirBrake));
            if (trainBrake)
            {
                float oldIntermediate = locomotive.TrainBrakeController.IntermediateValue;
                float oldCurrent = locomotive.TrainBrakeController.CurrentValue;
                locomotive.ApplyTrainBrakeValue(controlValue);
                if (oldIntermediate != locomotive.TrainBrakeController.IntermediateValue || oldCurrent != locomotive.TrainBrakeController.CurrentValue)
                    RecordAppliedTrainBrakeValue(controlValue);
            }
            else
            {
                MarkManualHistoryIncomplete();
                locomotive.ApplyThrottleValue(controlValue, false);
            }
        }

        private bool IsCombinedAirBrakeJournalTarget(MSTSLocomotive locomotive) => IsOriginalExploreLocomotive(locomotive)
            && locomotive.Train.Cars.Count == 1;

        private static bool CombinedAirBrakeWouldChange(MSTSLocomotive locomotive, bool trainBrake, float controlValue) => trainBrake
            ? locomotive.TrainBrakeController.ValueWouldChange(controlValue)
            : locomotive.ThrottleController.ValueWouldChange(controlValue);

        private void ApplyJournalCombinedAirBrake(CombinedAirBrakeInput input)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            if (!input.PayloadValid() || !IsCombinedAirBrakeJournalTarget(locomotive)
                || input.ManualCruise != (locomotive.CruiseControl != null) || input.SplitPosition != locomotive.CombinedControlSplitPosition
                || !locomotive.TryResolveCombinedAirBrake(input.Value, out bool trainBrake, out float controlValue)
                || trainBrake != input.TrainBrake || controlValue != input.ControlValue
                || input.Value == locomotive.GetCabThrottleInputPosition(true) || !CombinedAirBrakeWouldChange(locomotive, trainBrake, controlValue))
                throw new InvalidDataException("Journal combined throttle/air-brake input does not match the recorded handle mapping.");

            if (trainBrake)
                locomotive.ApplyTrainBrakeValue(controlValue);
            else
                locomotive.ApplyThrottleValue(controlValue, false);
        }
    }
}