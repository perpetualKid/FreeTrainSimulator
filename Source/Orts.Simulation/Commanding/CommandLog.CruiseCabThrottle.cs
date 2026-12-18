using System;
using System.IO;

using FreeTrainSimulator.Common;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public sealed partial class CommandLog
    {
        private bool cruiseCabThrottleBaselineReady;

        public void SetCruiseCabThrottle(MSTSLocomotive locomotive, float value, bool combinedHandle, Action beforeApply)
        {
            ArgumentNullException.ThrowIfNull(locomotive);
            ArgumentNullException.ThrowIfNull(beforeApply);
            if (!float.IsFinite(value) || locomotive.CabThrottleLockedByCruise)
                return;

            float normalized = Math.Clamp(value, 0, 1);
            bool requestThrottle = value != locomotive.GetCabThrottleInputPosition(combinedHandle);
            if (requestThrottle && !combinedHandle && locomotive.CruiseControl.SpeedRegulatorMode == SpeedRegulatorMode.Manual)
                requestThrottle = locomotive.ThrottleController.ValueWouldChange(value);
            if (!requestThrottle && !locomotive.CabThrottlePreparationWouldChange)
                return;

            float? handleValue = requestThrottle ? normalized : null;
            bool resolved = locomotive.TryResolveCruiseCabThrottle(handleValue, combinedHandle, out float? throttleValue, out float? autoSpeed);
            if (resolved && !autoSpeed.HasValue && !locomotive.ThrottleController.ValueWouldChange(throttleValue.Value))
                return;

            beforeApply();
            if (ReplayOwnsInput || locomotive.CabThrottleLockedByCruise)
                return;
            const string command = nameof(SetCruiseCabThrottle);
            resolved = locomotive.TryResolveCruiseCabThrottle(handleValue, combinedHandle, out throttleValue, out autoSpeed);
            bool supported = cruiseCabThrottleBaselineReady && IsOriginalExploreLocomotive(locomotive) && locomotive.Train.Cars.Count == 1;
            if (!resolved && !combinedHandle && requestThrottle && supported && locomotive.CanReplayCabThrottleForceSelection(value))
            {
                MarkManualHistoryIncomplete();
                CruiseCabThrottleInput selector = PeriodicCommandJournalAcceptingInputs ? new CruiseCabThrottleInput
                {
                    ClockTime = Simulator.ClockTime,
                    Value = value,
                    CombinedHandle = false,
                    AutoSelectedSpeedMpS = null,
                    ThrottleValue = null,
                    ClearSelectedSpeed = false,
                    SelectorForceBeforePercent = locomotive.CruiseControl.SelectedMaxAccelerationPercent,
                    SelectorHandleBefore = locomotive.GetCabThrottleInputPosition(false),
                    SelectorMovesThrottle = !locomotive.CruiseControl.UseThrottleInCombinedControl,
                } : null;
                CapturePeriodicCabInput(locomotive, true, selector?.PayloadValid() == true, selector, command);
                locomotive.ApplyCabThrottleForceSelection(value);
                return;
            }
            if (!resolved && !combinedHandle && requestThrottle && supported && locomotive.TryResolveCabThrottleSpeedSelection(value, out float selectedSpeed))
            {
                MarkManualHistoryIncomplete();
                CruiseCabThrottleInput selector = PeriodicCommandJournalAcceptingInputs ? new CruiseCabThrottleInput
                {
                    ClockTime = Simulator.ClockTime,
                    Value = value,
                    CombinedHandle = false,
                    AutoSelectedSpeedMpS = null,
                    ThrottleValue = null,
                    ClearSelectedSpeed = false,
                    SelectorSpeedBeforeMpS = locomotive.CruiseControl.SelectedSpeedMpS,
                    SelectorSpeedAfterMpS = selectedSpeed,
                } : null;
                CapturePeriodicCabInput(locomotive, true, selector?.PayloadValid() == true, selector, command);
                locomotive.ApplyCabThrottleSpeedSelection(value);
                return;
            }
            if (!resolved)
            {
                if (locomotive.CabThrottlePreparationWouldChange)
                    MarkReplayHistoryUnavailable(command);
                locomotive.PrepareCruiseForCabThrottle();
                if (requestThrottle)
                {
                    if (combinedHandle)
                        locomotive.SetCombinedHandleValue(value);
                    else
                        locomotive.SetThrottleValue(value);
                }
                return;
            }

            if (!autoSpeed.HasValue && !locomotive.ThrottleController.ValueWouldChange(throttleValue.Value))
                return;
            MarkManualHistoryIncomplete();
            CruiseCabThrottleInput input = supported && PeriodicCommandJournalAcceptingInputs ? new CruiseCabThrottleInput
            {
                ClockTime = Simulator.ClockTime,
                Value = handleValue,
                CombinedHandle = combinedHandle,
                AutoSelectedSpeedMpS = autoSpeed,
                ThrottleValue = throttleValue,
                ClearSelectedSpeed = autoSpeed.HasValue && locomotive.CruiseControl.ZeroSelectedSpeedWhenPassingToThrottleMode,
            } : null;
            CapturePeriodicCabInput(locomotive, supported, input?.PayloadValid() == true, input, command);
            ApplyCruiseCabThrottle(locomotive, throttleValue);
        }

        private void ApplyJournalCruiseCabThrottle(CruiseCabThrottleInput input)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            if (input.SelectorForceBeforePercent.HasValue)
            {
                if (!IsOriginalExploreLocomotive(locomotive) || locomotive.Train.Cars.Count != 1
                    || !locomotive.CanReplayCabThrottleForceSelection(input.Value.Value)
                    || locomotive.CruiseControl.SelectedMaxAccelerationPercent != input.SelectorForceBeforePercent
                    || locomotive.GetCabThrottleInputPosition(false) != input.SelectorHandleBefore
                    || !locomotive.CruiseControl.UseThrottleInCombinedControl != input.SelectorMovesThrottle)
                    throw new InvalidDataException("Journal cab throttle does not match the recorded cruise or handle state.");

                locomotive.ApplyCabThrottleForceSelection(input.Value.Value);
                return;
            }
            if (input.SelectorSpeedBeforeMpS.HasValue)
            {
                if (!IsOriginalExploreLocomotive(locomotive) || locomotive.Train.Cars.Count != 1
                    || !locomotive.TryResolveCabThrottleSpeedSelection(input.Value.Value, out float selectedSpeed)
                    || locomotive.CruiseControl.SelectedSpeedMpS != input.SelectorSpeedBeforeMpS || selectedSpeed != input.SelectorSpeedAfterMpS)
                    throw new InvalidDataException("Journal cab throttle does not match the recorded cruise or handle state.");

                locomotive.ApplyCabThrottleSpeedSelection(input.Value.Value);
                return;
            }
            if (!IsOriginalExploreLocomotive(locomotive) || locomotive.Train.Cars.Count != 1
                || !locomotive.TryResolveCruiseCabThrottle(input.Value, input.CombinedHandle, out float? throttleValue, out float? autoSpeed)
                || autoSpeed != input.AutoSelectedSpeedMpS || throttleValue != input.ThrottleValue
                || input.ClearSelectedSpeed != (autoSpeed.HasValue && locomotive.CruiseControl.ZeroSelectedSpeedWhenPassingToThrottleMode)
                || !autoSpeed.HasValue && !locomotive.ThrottleController.ValueWouldChange(throttleValue.Value))
                throw new InvalidDataException("Journal cab throttle does not match the recorded cruise or handle state.");

            ApplyCruiseCabThrottle(locomotive, throttleValue);
        }

        private static void ApplyCruiseCabThrottle(MSTSLocomotive locomotive, float? throttleValue)
        {
            locomotive.PrepareCruiseForCabThrottle();
            if (throttleValue.HasValue)
                locomotive.ApplyThrottleValue(throttleValue.Value, false);
        }
    }
}