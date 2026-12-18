using System;
using System.IO;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public sealed partial class CommandLog
    {
        /// <summary>Routes the native cab handle according to the installed combined-control equipment.</summary>
        public void SetCabCombinedHandle(MSTSLocomotive locomotive, float value, Action beforeApply)
        {
            ArgumentNullException.ThrowIfNull(locomotive);
            ArgumentNullException.ThrowIfNull(beforeApply);
            if (!float.IsFinite(value))
                return;
            if (!CanJournalCombinedDynamicBrake(locomotive))
            {
                SetCabCombinedAirBrake(locomotive, value, beforeApply);
                return;
            }

            if (value == locomotive.GetCabThrottleInputPosition(true))
                return;
            float normalized = Math.Clamp(value, 0, 1);
            CombinedDynamicBrakeAction action = locomotive.ResolveCombinedDynamicBrake(normalized, out float mappedValue);
            if (action == CombinedDynamicBrakeAction.None)
                return;

            beforeApply();
            CombinedDynamicBrakeInput input = PeriodicCommandJournalAcceptingInputs ? new CombinedDynamicBrakeInput
            {
                ClockTime = Simulator.ClockTime,
                Value = normalized,
                SplitPosition = locomotive.CombinedControlSplitPosition,
                Delay = locomotive.DynamicBrakeDelayS,
                MappedValue = mappedValue,
                Action = action,
                PriorBrakeValue = locomotive.DynamicBrakeController.CurrentValue,
                PriorBrakeIntermediateValue = locomotive.DynamicBrakeController.IntermediateValue,
                PriorBrakePercent = locomotive.DynamicBrakePercent,
                PriorThrottle = locomotive.ThrottleController.CurrentValue,
            } : null;
            CapturePeriodicCabInput(locomotive, true, input?.PayloadValid() == true, input, nameof(SetCabCombinedHandle));
            MarkManualHistoryIncomplete();
            locomotive.ApplyCombinedDynamicBrake(action, mappedValue);
        }

        private bool CanJournalCombinedDynamicBrake(MSTSLocomotive locomotive) => IsOriginalExploreLocomotive(locomotive)
            && locomotive.Train.Cars.Count == 1 && locomotive.CombinedDynamicBrakeJournalEquipment && locomotive.CombinedDynamicBrakeJournalStateReady;

        private void ApplyJournalCombinedDynamicBrake(CombinedDynamicBrakeInput input)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            if (!input.PayloadValid() || !CanJournalCombinedDynamicBrake(locomotive)
                || input.SplitPosition != locomotive.CombinedControlSplitPosition || input.Delay != locomotive.DynamicBrakeDelayS
                || input.PriorBrakeValue != locomotive.DynamicBrakeController.CurrentValue
                || input.PriorBrakeIntermediateValue != locomotive.DynamicBrakeController.IntermediateValue || input.PriorBrakePercent != locomotive.DynamicBrakePercent
                || input.PriorThrottle != locomotive.ThrottleController.CurrentValue
                || input.Action != locomotive.ResolveCombinedDynamicBrake(input.Value, out float mappedValue) || input.MappedValue != mappedValue)
                throw new InvalidDataException("Journal combined throttle/dynamic-brake input does not match the recorded handle state.");

            locomotive.ApplyCombinedDynamicBrake(input.Action, mappedValue);
        }
    }
}
