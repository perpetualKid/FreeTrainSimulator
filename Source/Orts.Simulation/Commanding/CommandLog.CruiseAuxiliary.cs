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
        private CruiseControl replayAuxiliaryCruiseButtons;

        public void ApplyCruiseAuxiliaryInput(MSTSLocomotive locomotive, CruiseAuxiliaryAction action, bool pressed, float delta, Action beforeApply)
        {
            ArgumentNullException.ThrowIfNull(locomotive);
            ArgumentNullException.ThrowIfNull(beforeApply);
            if (!Enum.IsDefined(action) || !float.IsFinite(delta) || (action != CruiseAuxiliaryAction.DeltaSpeed && delta != 0)
                || (pressed && !CruiseSpeedButton(action)))
                throw new ArgumentOutOfRangeException(nameof(action), "Invalid auxiliary cruise input.");
            CruiseControl cruise = locomotive.CruiseControl;
            bool speedButton = CruiseSpeedButton(action);
            if (cruise == null || ReplayOwnsInput && speedButton && !pressed)
                return;
            if (!CruiseAuxiliaryWouldChange(cruise, action, pressed, delta)
                && !(pressed && ReferenceEquals(cruise, replayAuxiliaryCruiseButtons)))
            {
                // Native sound and confirmation do not warrant a journal entry or takeover.
                if (!ReplayOwnsInput)
                    ApplyCruiseAuxiliary(locomotive, action, pressed, delta);
                return;
            }

            beforeApply();
            if (ReplayOwnsInput || !CruiseAuxiliaryWouldChange(cruise, action, pressed, delta))
                return;

            bool supported = cruiseCabThrottleBaselineReady && CanReplayCruiseAuxiliary(locomotive, action);
            CruiseAuxiliaryInput input = supported && PeriodicCommandJournalAcceptingInputs ? new CruiseAuxiliaryInput
            {
                ClockTime = Simulator.ClockTime,
                Action = action,
                Pressed = pressed,
                Delta = delta,
                Mode = cruise.SpeedRegulatorMode,
                TrainType = locomotive.SelectedTrainType,
                TrainLength = cruise.RestrictedSpeedZoneLength,
                SelectedSpeed = cruise.SelectedSpeedMpS,
                EffectiveSpeed = cruise.EffectiveCruiseSpeedMpS,
                ResultSpeed = CruiseAuxiliaryResultSpeed(cruise, action, delta),
                ZoneActive = cruise.RestrictedSpeedZoneActive,
                ButtonPressed = CruiseSpeedButton(action) && cruise.CruiseCabSpeedButtonPressed(action == CruiseAuxiliaryAction.ZeroSpeed),
            } : null;
            MarkManualHistoryIncomplete();
            CapturePeriodicCabInput(locomotive, supported, input?.PayloadValid() == true, input, action.ToString());
            ApplyCruiseAuxiliary(locomotive, action, pressed, delta);
        }

        private bool CanReplayCruiseAuxiliary(MSTSLocomotive locomotive, CruiseAuxiliaryAction action) => CanReplayCruiseInput(locomotive)
            && locomotive.CruiseControl.SpeedRegulatorMode is SpeedRegulatorMode.Manual or SpeedRegulatorMode.Auto
            && (!CruiseSpeedButton(action) || !locomotive.CruiseControl.SpeedSelectionEnablesAuto)
            && (action != CruiseAuxiliaryAction.RestrictedSpeedZone || double.IsFinite(locomotive.DistanceTravelled));

        private void ApplyJournalCruiseAuxiliary(CruiseAuxiliaryInput input)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            CruiseControl cruise = locomotive.CruiseControl;
            if (!input.PayloadValid() || !CanReplayCruiseAuxiliary(locomotive, input.Action) || input.Mode != cruise.SpeedRegulatorMode
                || input.TrainType != locomotive.SelectedTrainType || input.TrainLength != cruise.RestrictedSpeedZoneLength
                || input.SelectedSpeed != cruise.SelectedSpeedMpS || input.EffectiveSpeed != cruise.EffectiveCruiseSpeedMpS
                || input.ZoneActive != cruise.RestrictedSpeedZoneActive || input.ResultSpeed != CruiseAuxiliaryResultSpeed(cruise, input.Action, input.Delta)
                || (CruiseSpeedButton(input.Action) && input.ButtonPressed != cruise.CruiseCabSpeedButtonPressed(input.Action == CruiseAuxiliaryAction.ZeroSpeed))
                || !CruiseAuxiliaryWouldChange(cruise, input.Action, input.Pressed, input.Delta))
                throw new InvalidDataException("Journal auxiliary cruise input does not match the recorded control state.");

            ApplyCruiseAuxiliary(locomotive, input.Action, input.Pressed, input.Delta);
            if (CruiseSpeedButton(input.Action))
                replayAuxiliaryCruiseButtons = cruise.CruiseCabSpeedButtonsReleased ? null : cruise;
        }

        private void ReleaseReplayAuxiliaryCruiseButtons()
        {
            replayAuxiliaryCruiseButtons?.ReleaseCruiseCabSpeedButtons();
            replayAuxiliaryCruiseButtons = null;
        }

        private static bool CruiseSpeedButton(CruiseAuxiliaryAction action) => action is CruiseAuxiliaryAction.ZeroSpeed or CruiseAuxiliaryAction.DeltaSpeed;

        private static float CruiseAuxiliaryResultSpeed(CruiseControl cruise, CruiseAuxiliaryAction action, float delta) => CruiseSpeedButton(action)
            ? cruise.ResolveCruiseCabButtonSpeed(delta, action == CruiseAuxiliaryAction.ZeroSpeed) : cruise.SelectedSpeedMpS;

        private static bool CruiseAuxiliaryWouldChange(CruiseControl cruise, CruiseAuxiliaryAction action, bool pressed, float delta) => action switch
        {
            CruiseAuxiliaryAction.RestrictedSpeedZone => !cruise.RestrictedSpeedZoneActive,
            CruiseAuxiliaryAction.ToggleTrainType => true,
            _ => cruise.SpeedSelectionEnablesAuto || cruise.CruiseCabSpeedButtonPressed(action == CruiseAuxiliaryAction.ZeroSpeed) != pressed
                || CruiseAuxiliaryResultSpeed(cruise, action, delta) != cruise.SelectedSpeedMpS,
        };

        private static void ApplyCruiseAuxiliary(MSTSLocomotive locomotive, CruiseAuxiliaryAction action, bool pressed, float delta)
        {
            switch (action)
            {
                case CruiseAuxiliaryAction.RestrictedSpeedZone: locomotive.CruiseControl.ActivateRestrictedSpeedZone(); break;
                case CruiseAuxiliaryAction.ToggleTrainType: locomotive.ChangeTrainTypePaxCargo(); break;
                case CruiseAuxiliaryAction.ZeroSpeed: locomotive.CruiseControl.SetSpeed(0, pressed, true); break;
                case CruiseAuxiliaryAction.DeltaSpeed: locomotive.CruiseControl.SetSpeed(delta, pressed, false); break;
            }
        }
    }
}
