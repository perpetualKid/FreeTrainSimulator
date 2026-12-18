using System;
using System.IO;

using FreeTrainSimulator.Common;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;

namespace Orts.Simulation.Commanding
{
    public sealed partial class CommandLog
    {
        private bool cabMultiPositionApplied;
        private MultiPositionController replayCabMultiPosition;

        private void RequireCabMultiPositionCutReady(MSTSLocomotive locomotive)
        {
            if (cabMultiPositionApplied || (locomotive.MultiPositionControllers.Count == 1
                && CanJournalCabMultiPosition(locomotive, locomotive.MultiPositionControllers[0])
                && (!locomotive.MultiPositionControllers[0].InitialJournalDetent || !locomotive.CruiseControl.CruiseInputJournalCutReady
                    || locomotive.CruiseControl.DynamicBrakePriority)))
                throw new InvalidOperationException(Simulator.Catalog.GetString("A journal checkpoint cannot skip multi-position cab controller history. A standalone save is still available."));
        }

        public void ApplyCabMultiPosition(MSTSLocomotive locomotive, MultiPositionController controller, float step, bool dragging, bool released, Action beforeApply)
        {
            ArgumentNullException.ThrowIfNull(locomotive);
            ArgumentNullException.ThrowIfNull(controller);
            ArgumentNullException.ThrowIfNull(beforeApply);
            if (!locomotive.MultiPositionControllers.Contains(controller)
                || (ReplayOwnsInput && (released || (dragging && step == 0)))
                || (!ReplayOwnsInput && step == 0 && dragging && controller.StateChanged))
                return;

            if (step == 0 && !dragging && controller.InitialJournalDetent && controller.SupportsCabMultiPositionJournal)
            {
                if (!ReplayOwnsInput)
                    controller.ApplyCabMovement(step, dragging); // Native feedback, without a simulating input.
                return;
            }

            beforeApply();
            if (ReplayOwnsInput)
                return;

            bool supported = CanJournalCabMultiPosition(locomotive, controller) && step is -1 or 0 or 1
                && locomotive.CruiseControl.SpeedRegulatorMode is SpeedRegulatorMode.Manual or SpeedRegulatorMode.Auto;
            CruiseControl cruise = locomotive.CruiseControl;
            CabMultiPositionInput input = supported && PeriodicCommandJournalAcceptingInputs ? new CabMultiPositionInput
            {
                ClockTime = Simulator.ClockTime,
                ControllerId = controller.ControllerId,
                Step = step,
                Dragging = dragging,
                DetentBefore = controller.CabDetent,
                ArmedBefore = controller.StateChanged,
                RegulatorBefore = cruise.SpeedRegulatorMode,
                SelectorBefore = cruise.SpeedSelectorMode,
                ImmediateIncreaseReturn = controller.ImmediateIncreaseReturn,
                ImmediateDecreaseReturn = controller.ImmediateDecreaseReturn,
                SelectsOnAtIncrease = cruise.ForceRegulatorAutoWhenNonZeroSpeedSelected,
                ManualThrottleBefore = ManualCabThrottleBefore(locomotive, controller, step),
            } : null;
            MarkManualHistoryIncomplete();
            CapturePeriodicCabInput(locomotive, supported, input?.PayloadValid() == true, input, nameof(ApplyCabMultiPosition));
            cabMultiPositionApplied |= step != 0 || controller.CabDetent != CruiseControllerPosition.Neutral;
            controller.ApplyCabMovement(step, dragging);
        }

        private bool CanJournalCabMultiPosition(MSTSLocomotive locomotive, MultiPositionController controller) => IsOriginalExploreLocomotive(locomotive)
            && locomotive is MSTSDieselLocomotive && locomotive.Train.Cars.Count == 1 && locomotive.TrainControlSystem.BuiltInVigilance
            && locomotive.CombinedControlType == CombinedControl.None && locomotive.ThrottleController != null && locomotive.DynamicBrakeController != null
            && locomotive.CruiseControl?.CruiseControlLogic == CruiseControlLogic.SpeedOnly && locomotive.CruiseControl.CruiseInputJournalEquipment
            && locomotive.MultiPositionControllers.Count == 1 && ReferenceEquals(locomotive.MultiPositionControllers[0], controller)
            && controller.SupportsCabMultiPositionJournal && !controller.MouseInputActive;

        private static float? ManualCabThrottleBefore(MSTSLocomotive locomotive, MultiPositionController controller, float step) =>
            locomotive.CruiseControl.SpeedRegulatorMode == SpeedRegulatorMode.Manual
                && (step != 0 || controller.CabDetent != CruiseControllerPosition.Neutral)
                && !controller.CabMovementEnablesAuto(step) && !controller.CabMovementSelectsAutoOn(step)
                ? locomotive.ThrottleController.CurrentValue : null;

        private void ApplyJournalCabMultiPosition(CabMultiPositionInput input)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            MultiPositionController controller = locomotive.MultiPositionControllers.Count == 1 ? locomotive.MultiPositionControllers[0] : null;
            CruiseControl cruise = locomotive.CruiseControl;
            if (!input.PayloadValid() || controller == null || !CanJournalCabMultiPosition(locomotive, controller)
                || controller.ControllerId != input.ControllerId || controller.CabDetent != input.DetentBefore || controller.StateChanged != input.ArmedBefore
                || controller.ImmediateIncreaseReturn != input.ImmediateIncreaseReturn || controller.ImmediateDecreaseReturn != input.ImmediateDecreaseReturn
                || cruise.ForceRegulatorAutoWhenNonZeroSpeedSelected != input.SelectsOnAtIncrease
                || cruise.SpeedRegulatorMode != input.RegulatorBefore || cruise.SpeedSelectorMode != input.SelectorBefore
                || input.ManualThrottleBefore != ManualCabThrottleBefore(locomotive, controller, input.Step))
                throw new InvalidDataException(Simulator.Catalog.GetString("Journal multi-position input does not match the recorded cab controller state."));

            controller.ApplyCabMovement(input.Step, input.Dragging);
            replayCabMultiPosition = controller.StateChanged ? controller : null;
            cabMultiPositionApplied |= input.Step != 0 || input.DetentBefore != CruiseControllerPosition.Neutral;
        }

        private void InterruptReplayCabMultiPosition()
        {
            replayCabMultiPosition?.ApplyCabMovement(0, false);
            replayCabMultiPosition = null;
        }
    }
}