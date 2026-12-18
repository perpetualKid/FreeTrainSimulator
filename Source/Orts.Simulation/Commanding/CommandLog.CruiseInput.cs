using System;
using System.IO;

using FreeTrainSimulator.Common;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems;

namespace Orts.Simulation.Commanding
{
    public sealed partial class CommandLog
    {
        private CruiseControl replayCruiseInput;
        private bool replayCruiseSelectorStart;

        internal bool TryApplyCabThrottleSelectorKey(MSTSLocomotive locomotive, bool increase, bool pressed, Action beforeApply)
        {
            if (!locomotive.CabThrottleSpeedKeyEquipment)
                return TryApplyCabThrottleForceKey(locomotive, increase, pressed, beforeApply);
            if (pressed && !increase && CanReplayCabThrottleSpeedKey(locomotive, increase, false)
                && locomotive.CruiseControl.SelectedSpeedMpS == 0 && locomotive.ThrottleController.CurrentValue == locomotive.ThrottleController.MinimumValue)
                return true;
            if (!pressed && ReplayOwnsInput && (ReferenceEquals(replayCruiseInput, locomotive.CruiseControl)
                || CanReplayCabThrottleSpeedKey(locomotive, increase, pressed)))
                return true;
            if (!CanReplayCabThrottleSpeedKey(locomotive, increase, pressed))
                return false;

            beforeApply?.Invoke();
            if (ReplayOwnsInput)
                return true;
            if (!CanReplayCabThrottleSpeedKey(locomotive, increase, pressed))
                return false;

            CruiseControl cruise = locomotive.CruiseControl;
            bool supported = cruiseCabThrottleBaselineReady;
            CruiseControlInput input = supported && PeriodicCommandJournalAcceptingInputs ? new CruiseControlInput
            {
                ClockTime = Simulator.ClockTime,
                Action = increase
                    ? (pressed ? CruiseControlAction.IncreaseSpeedPressed : CruiseControlAction.IncreaseSpeedReleased)
                    : (pressed ? CruiseControlAction.DecreaseSpeedPressed : CruiseControlAction.DecreaseSpeedReleased),
                RegulatorMode = cruise.SpeedRegulatorMode,
                SelectorMode = cruise.SpeedSelectorMode,
                SelectedSpeedMpS = cruise.SelectedSpeedMpS,
                SelectedForcePercent = cruise.SelectedMaxAccelerationPercent,
                ResultRegulatorMode = cruise.SpeedRegulatorMode,
                ResultSelectorMode = cruise.SpeedSelectorMode,
                ThrottleSpeedHandleBefore = locomotive.ThrottleController.CurrentValue,
                ThrottleSpeedHeldBefore = cruise.CabThrottleSpeedKeyHeld(increase),
            } : null;
            MarkManualHistoryIncomplete();
            CapturePeriodicCabInput(locomotive, supported, input?.PayloadValid() == true, input, nameof(TryApplyCabThrottleSelectorKey));
            locomotive.ApplyCabThrottleSpeedKey(increase, pressed);
            return true;
        }

        private bool CanReplayCabThrottleSpeedKey(MSTSLocomotive locomotive, bool increase, bool pressed) => IsOriginalExploreLocomotive(locomotive)
            && locomotive.Train.Cars.Count == 1 && locomotive.CanJournalCabThrottleSpeedKey(increase, pressed);

        private bool TryApplyCabThrottleForceKey(MSTSLocomotive locomotive, bool increase, bool pressed, Action beforeApply)
        {
            if (locomotive.CabThrottleForceJournalEquipment && (pressed ? locomotive.CabThrottleLockedByCruise : locomotive.CabThrottleForceReleaseIsNoOp(increase)))
                return true;
            if (!pressed && ReplayOwnsInput && locomotive.CruiseControl != null && ReferenceEquals(replayCruiseInput, locomotive.CruiseControl))
                return true;
            if (!CanReplayCabThrottleForceKey(locomotive, increase, pressed))
                return false;
            if (!pressed && ReplayOwnsInput)
                return true;

            beforeApply?.Invoke();
            if (ReplayOwnsInput)
                return true;
            if (!CanReplayCabThrottleForceKey(locomotive, increase, pressed))
                return false;

            CruiseControl cruise = locomotive.CruiseControl;
            bool supported = cruiseCabThrottleBaselineReady;
            CruiseControlInput input = supported && PeriodicCommandJournalAcceptingInputs ? new CruiseControlInput
            {
                ClockTime = Simulator.ClockTime,
                Action = increase
                    ? (pressed ? CruiseControlAction.IncreaseForcePressed : CruiseControlAction.IncreaseForceReleased)
                    : (pressed ? CruiseControlAction.DecreaseForcePressed : CruiseControlAction.DecreaseForceReleased),
                RegulatorMode = cruise.SpeedRegulatorMode,
                SelectorMode = cruise.SpeedSelectorMode,
                SelectedSpeedMpS = cruise.SelectedSpeedMpS,
                SelectedForcePercent = cruise.SelectedMaxAccelerationPercent,
                ResultRegulatorMode = cruise.SpeedRegulatorMode,
                ResultSelectorMode = cruise.SpeedSelectorMode,
                ThrottleForceHeldBefore = cruise.CabThrottleForceKeyHeld(increase),
            } : null;
            MarkManualHistoryIncomplete();
            CapturePeriodicCabInput(locomotive, supported, input?.PayloadValid() == true, input, nameof(TryApplyCabThrottleForceKey));
            locomotive.ApplyCabThrottleForceKey(increase, pressed);
            return true;
        }

        private bool CanReplayCabThrottleForceKey(MSTSLocomotive locomotive, bool increase, bool pressed) => IsOriginalExploreLocomotive(locomotive)
            && locomotive.Train.Cars.Count == 1 && locomotive.CanJournalCabThrottleForceKey(increase, pressed);

        /// <summary>Applies a native cruise edge, claiming live input only for an accepted action or legacy fallback.</summary>
        public void SetCruiseControlInput(MSTSLocomotive locomotive, CruiseControlAction action, Action beforeApply)
        {
            ArgumentNullException.ThrowIfNull(locomotive);
            ArgumentNullException.ThrowIfNull(beforeApply);
            if (!Enum.IsDefined(action))
                throw new ArgumentOutOfRangeException(nameof(action));
            CruiseControl cruise = locomotive.CruiseControl;
            if (cruise == null)
                return;

            bool nativePath = HasCruiseInputJournalEquipment(locomotive);
            if (ReplayOwnsInput && action is (CruiseControlAction.IncreaseSpeedReleased or CruiseControlAction.DecreaseSpeedReleased
                or CruiseControlAction.IncreaseForceReleased or CruiseControlAction.DecreaseForceReleased or CruiseControlAction.IncreaseSelectorModeReleased))
                return; // A live release cannot release a replay-owned hold.

            bool replayHeldPress = ReferenceEquals(replayCruiseInput, cruise) && action is
                (CruiseControlAction.IncreaseSpeedPressed or CruiseControlAction.DecreaseSpeedPressed or CruiseControlAction.IncreaseForcePressed
                or CruiseControlAction.DecreaseForcePressed or CruiseControlAction.IncreaseSelectorModePressed);
            if (nativePath && cruise.TryResolveCruiseInput(action, out bool changes, out _, out _) && !changes && !replayHeldPress)
            {
                // The native mode handlers still give cab feedback without changing the state.
                if (!ReplayOwnsInput && action is (CruiseControlAction.IncreaseRegulatorMode or CruiseControlAction.DecreaseRegulatorMode
                    or CruiseControlAction.IncreaseSelectorModePressed or CruiseControlAction.DecreaseSelectorMode))
                    ApplyCruiseInput(cruise, action);
                return;
            }

            beforeApply();
            if (ReplayOwnsInput)
                return;

            if (!nativePath || !cruise.TryResolveCruiseInput(action, out changes, out SpeedRegulatorMode regulator, out SpeedSelectorMode selector))
            {
                MarkReplayHistoryUnavailable(action.ToString());
                ApplyCruiseInput(cruise, action);
                return;
            }
            if (!changes)
                return;

            bool supported = cruiseCabThrottleBaselineReady && CanReplayCruiseInput(locomotive);
            CruiseControlInput input = supported && PeriodicCommandJournalAcceptingInputs ? new CruiseControlInput
            {
                ClockTime = Simulator.ClockTime,
                Action = action,
                RegulatorMode = cruise.SpeedRegulatorMode,
                SelectorMode = cruise.SpeedSelectorMode,
                SelectedSpeedMpS = cruise.SelectedSpeedMpS,
                SelectedForcePercent = cruise.SelectedMaxAccelerationPercent,
                ResultRegulatorMode = regulator,
                ResultSelectorMode = selector,
            } : null;
            MarkManualHistoryIncomplete();
            CapturePeriodicCabInput(locomotive, supported, input?.PayloadValid() == true, input, action.ToString());
            ApplyCruiseInput(cruise, action);
        }

        private static bool HasCruiseInputJournalEquipment(MSTSLocomotive locomotive) => locomotive.CruiseCabThrottleEquipmentAvailable
            && locomotive.CombinedControlType == CombinedControl.None && locomotive.CruiseControl.CruiseInputJournalEquipment
            && (locomotive.EngineBrakeController == null || locomotive.EngineBrakeController.BuiltInEngineBrake);

        private bool CanReplayCruiseInput(MSTSLocomotive locomotive) => IsOriginalExploreLocomotive(locomotive)
            && locomotive.Train.Cars.Count == 1 && HasCruiseInputJournalEquipment(locomotive)
            && !locomotive.CruiseControl.TrainBrakePriority && !locomotive.CruiseControl.DynamicBrakePriority
            && locomotive.ThrottleController.UpdateValue == 0 && (locomotive.EngineBrakeController == null || locomotive.EngineBrakeController.UpdateValue == 0);

        private void ApplyJournalCruiseControl(CruiseControlInput input)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            CruiseControl cruise = locomotive.CruiseControl;
            if (input.ThrottleSpeedHeldBefore.HasValue)
            {
                bool increase = input.Action is CruiseControlAction.IncreaseSpeedPressed or CruiseControlAction.IncreaseSpeedReleased;
                bool pressed = input.Action is CruiseControlAction.IncreaseSpeedPressed or CruiseControlAction.DecreaseSpeedPressed;
                if (!input.PayloadValid() || !CanReplayCabThrottleSpeedKey(locomotive, increase, pressed)
                    || cruise.SelectedSpeedMpS != input.SelectedSpeedMpS || locomotive.ThrottleController.CurrentValue != input.ThrottleSpeedHandleBefore
                    || cruise.CabThrottleSpeedKeyHeld(increase) != input.ThrottleSpeedHeldBefore)
                    throw new InvalidDataException("Journal cruise input does not match the recorded cruise state.");

                locomotive.ApplyCabThrottleSpeedKey(increase, pressed);
                replayCruiseInput = cruise;
                return;
            }
            if (input.ThrottleForceHeldBefore.HasValue)
            {
                bool increase = input.Action is CruiseControlAction.IncreaseForcePressed or CruiseControlAction.IncreaseForceReleased;
                bool pressed = input.Action is CruiseControlAction.IncreaseForcePressed or CruiseControlAction.DecreaseForcePressed;
                if (!input.PayloadValid() || !CanReplayCabThrottleForceKey(locomotive, increase, pressed)
                    || cruise.SelectedMaxAccelerationPercent != input.SelectedForcePercent || cruise.CabThrottleForceKeyHeld(increase) != input.ThrottleForceHeldBefore)
                    throw new InvalidDataException("Journal cruise input does not match the recorded cruise state.");

                locomotive.ApplyCabThrottleForceKey(increase, pressed);
                replayCruiseInput = cruise;
                return;
            }
            if (!input.PayloadValid() || !CanReplayCruiseInput(locomotive)
                || cruise.SpeedRegulatorMode != input.RegulatorMode || cruise.SpeedSelectorMode != input.SelectorMode
                || cruise.SelectedSpeedMpS != input.SelectedSpeedMpS || cruise.SelectedMaxAccelerationPercent != input.SelectedForcePercent
                || !cruise.TryResolveCruiseInput(input.Action, out bool changes, out SpeedRegulatorMode regulator, out SpeedSelectorMode selector)
                || !changes || regulator != input.ResultRegulatorMode || selector != input.ResultSelectorMode)
                throw new InvalidDataException("Journal cruise input does not match the recorded cruise state.");

            ApplyCruiseInput(cruise, input.Action);
            replayCruiseInput = cruise;
            if (cruise.SpeedSelectorMode != SpeedSelectorMode.Start)
                replayCruiseSelectorStart = false;
            else if (input.Action == CruiseControlAction.IncreaseSelectorModePressed)
                replayCruiseSelectorStart = true;
        }

        private void InterruptReplayCruiseControl()
        {
            replayCruiseInput?.InterruptCruiseInput(replayCruiseSelectorStart);
            replayCruiseInput = null;
            replayCruiseSelectorStart = false;
        }

        public void AdjustCruiseFromCab(MSTSLocomotive locomotive, bool force, bool metric, float movement, float scale, Action beforeApply)
        {
            ArgumentNullException.ThrowIfNull(locomotive);
            ArgumentNullException.ThrowIfNull(beforeApply);
            CruiseControl cruise = locomotive.CruiseControl;
            if (cruise == null || movement == 0 || !float.IsFinite(movement * scale) || scale < 0)
                return;

            bool supported = HasCruiseInputJournalEquipment(locomotive) && cruise.CanResolveCruiseCabAdjustment(force);
            if (supported && CabAdjustmentValue(cruise, force) == ResolveCabAdjustment(cruise, force, metric, movement, scale))
                return;
            beforeApply();
            if (ReplayOwnsInput)
                return;

            supported = cruiseCabThrottleBaselineReady && CanReplayCruiseInput(locomotive) && cruise.CanResolveCruiseCabAdjustment(force);
            CruiseCabAdjustmentInput input = supported && PeriodicCommandJournalAcceptingInputs ? new CruiseCabAdjustmentInput
            {
                ClockTime = Simulator.ClockTime,
                Force = force,
                Metric = metric,
                Movement = movement,
                Scale = scale,
                RegulatorMode = cruise.SpeedRegulatorMode,
                PreviousValue = CabAdjustmentValue(cruise, force),
                ResultValue = ResolveCabAdjustment(cruise, force, metric, movement, scale),
            } : null;
            MarkManualHistoryIncomplete();
            CapturePeriodicCabInput(locomotive, supported, input?.PayloadValid() == true, input, nameof(AdjustCruiseFromCab));
            ApplyCabAdjustment(cruise, force, metric, movement, scale);
        }

        private void ApplyJournalCruiseCabAdjustment(CruiseCabAdjustmentInput input)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            CruiseControl cruise = locomotive.CruiseControl;
            if (!input.PayloadValid() || !CanReplayCruiseInput(locomotive) || !cruise.CanResolveCruiseCabAdjustment(input.Force)
                || input.RegulatorMode != cruise.SpeedRegulatorMode || input.PreviousValue != CabAdjustmentValue(cruise, input.Force)
                || input.ResultValue != ResolveCabAdjustment(cruise, input.Force, input.Metric, input.Movement, input.Scale))
                throw new InvalidDataException("Journal cab cruise adjustment does not match the recorded selector state.");

            ApplyCabAdjustment(cruise, input.Force, input.Metric, input.Movement, input.Scale);
        }

        private static float CabAdjustmentValue(CruiseControl cruise, bool force) => force ? cruise.CabForceSelectorValue : cruise.SelectedSpeedMpS;

        private static float ResolveCabAdjustment(CruiseControl cruise, bool force, bool metric, float movement, float scale) =>
            force ? cruise.ResolveCabForceSelectorValue(movement, scale) : cruise.ResolveCabSelectedSpeed(movement, metric, scale);

        private static void ApplyCabAdjustment(CruiseControl cruise, bool force, bool metric, float movement, float scale)
        {
            if (force)
                cruise.SpeedRegulatorMaxForceChangeByMouse(movement, scale);
            else
                cruise.SpeedRegulatorSelectedSpeedChangeByMouse(movement, metric, scale);
        }

        private static void ApplyCruiseInput(CruiseControl cruise, CruiseControlAction action)
        {
            switch (action)
            {
                case CruiseControlAction.IncreaseSpeedPressed: cruise.SpeedRegulatorSelectedSpeedStartIncrease(); break;
                case CruiseControlAction.IncreaseSpeedReleased: cruise.SpeedRegulatorSelectedSpeedStopIncrease(); break;
                case CruiseControlAction.DecreaseSpeedPressed: cruise.SpeedRegulatorSelectedSpeedStartDecrease(); break;
                case CruiseControlAction.DecreaseSpeedReleased: cruise.SpeedRegulatorSelectedSpeedStopDecrease(); break;
                case CruiseControlAction.IncreaseForcePressed: cruise.SpeedRegulatorMaxForceStartIncrease(); break;
                case CruiseControlAction.IncreaseForceReleased: cruise.SpeedRegulatorMaxForceStopIncrease(); break;
                case CruiseControlAction.DecreaseForcePressed: cruise.SpeedRegulatorMaxForceStartDecrease(); break;
                case CruiseControlAction.DecreaseForceReleased: cruise.SpeedRegulatorMaxForceStopDecrease(); break;
                case CruiseControlAction.IncreaseRegulatorMode: cruise.SpeedRegulatorModeIncrease(); break;
                case CruiseControlAction.DecreaseRegulatorMode: cruise.SpeedRegulatorModeDecrease(); break;
                case CruiseControlAction.IncreaseSelectorModePressed: cruise.SpeedSelectorModeStartIncrease(); break;
                case CruiseControlAction.IncreaseSelectorModeReleased: cruise.SpeedSelectorModeStopIncrease(); break;
                case CruiseControlAction.DecreaseSelectorMode: cruise.SpeedSelectorModeDecrease(); break;
                default: throw new ArgumentOutOfRangeException(nameof(action));
            }
        }
    }
}