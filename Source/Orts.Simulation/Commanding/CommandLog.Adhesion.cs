using System;
using System.IO;

using FreeTrainSimulator.Common;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public sealed partial class CommandLog
    {
        private bool adhesionInputApplied;
        public double? JournalAdhesionLimitationClock { get; private set; }

        private void RequireAdhesionJournalCutReady()
        {
            if (adhesionInputApplied)
                throw new InvalidOperationException(Simulator.Catalog.GetString("A journal checkpoint cannot skip wheel-slip reset or adhesion changes. A standalone save is still available."));
        }

        public void ApplyAdhesionInput(MSTSLocomotive locomotive, AdhesionAction action, Action beforeApply)
        {
            ArgumentNullException.ThrowIfNull(locomotive);
            ArgumentNullException.ThrowIfNull(beforeApply);
            if (!Enum.IsDefined(action))
                throw new ArgumentOutOfRangeException(nameof(action));
            if (locomotive.Train == null)
                return;

            beforeApply();
            if (ReplayOwnsInput || locomotive.Train == null)
                return;

            bool supported = CanJournalAdhesion(locomotive);
            AdhesionInput input = supported && PeriodicCommandJournalAcceptingInputs ? new AdhesionInput
            {
                ClockTime = Simulator.ClockTime,
                Action = action,
                AdvancedAdhesionBefore = Simulator.AdvancedAdhesionEnabled,
                SimplifiedControls = Simulator.UserSettings.SimplifiedControls,
            } : null;
            MarkManualHistoryIncomplete();
            CapturePeriodicCabInput(locomotive, supported, input?.PayloadValid() == true, input, action.ToString());
            ApplyAdhesion(locomotive, action);
        }

        private bool CanJournalAdhesion(MSTSLocomotive locomotive) => IsOriginalExploreLocomotive(locomotive)
            && locomotive is MSTSDieselLocomotive && locomotive.Train.Cars.Count == 1
            && locomotive.TrainControlSystem.BuiltInVigilance && locomotive.StandaloneJournalThrottleAvailable
            && locomotive.MultiPositionControllers.Count == 0 && locomotive.ThrottleController.UpdateValue == 0;

        private void ApplyJournalAdhesion(AdhesionInput input)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            if (!input.PayloadValid() || !CanJournalAdhesion(locomotive) || input.AdvancedAdhesionBefore != Simulator.AdvancedAdhesionEnabled
                || input.SimplifiedControls != Simulator.UserSettings.SimplifiedControls)
                throw new InvalidDataException(Simulator.Catalog.GetString("Journal adhesion input does not match the recorded control state."));

            ApplyAdhesion(locomotive, input.Action);
            if (input.Action == AdhesionAction.ToggleAdvancedAdhesion && !input.AdvancedAdhesionBefore && !input.SimplifiedControls)
                JournalAdhesionLimitationClock ??= input.ClockTime;
        }

        private void ApplyAdhesion(MSTSLocomotive locomotive, AdhesionAction action)
        {
            locomotive.Train.SignalEvent(TrainEvent.ResetWheelSlip);
            adhesionInputApplied = true;
            if (action == AdhesionAction.ToggleAdvancedAdhesion)
                Simulator.AdvancedAdhesionEnabled = !Simulator.AdvancedAdhesionEnabled;
        }
    }
}