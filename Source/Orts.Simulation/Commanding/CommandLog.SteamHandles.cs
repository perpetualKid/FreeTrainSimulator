using System;
using System.Collections.Generic;
using System.IO;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private static readonly SteamHandleControl[] steamHandleControls = Enum.GetValues<SteamHandleControl>();
        private readonly HashSet<MSTSNotchController> replaySteamHandles = new HashSet<MSTSNotchController>();

        public bool CanReleaseLiveSteamHandle(SteamHandleControl control)
        {
            MSTSNotchController controller = Simulator.PlayerLocomotive?.ResolveSteamHandle(control);
            return controller != null && controller.UpdateValue != 0 && !replaySteamHandles.Contains(controller);
        }

        private bool ReplaySteamHandleActive
        {
            get
            {
                foreach (MSTSNotchController controller in replaySteamHandles)
                {
                    if (controller.UpdateValue != 0)
                        return true;
                }
                return false;
            }
        }

        internal void RecordSteamHandleInput(MSTSLocomotive locomotive, SteamHandleControl control, SteamHandleAction action, float? value)
        {
            if (executingReplay || locomotive != Simulator.PlayerLocomotive)
                return;

            MSTSNotchController controller = locomotive.ResolveSteamHandle(control);
            bool journalHandle = IsJournalSteamHandle(control);
            if (journalHandle)
            {
                if (ReplayOwnsInput)
                    TakeOverReplay();
                if (action == SteamHandleAction.Stop && controller?.UpdateValue == 0)
                    return;
            }
            if (controller != null && controller.UpdateValue == 0)
                replaySteamHandles.Remove(controller);

            SteamHandleRequest request = new SteamHandleRequest { Control = control, Action = action, Value = value };
            if (!request.PayloadValid())
            {
                MarkReplayHistoryUnavailable();
                return;
            }

            if (journalHandle)
            {
                bool supported = controller != null && SupportsJournalStationarySteamControls(locomotive);
                bool valid = double.IsFinite(Simulator.ClockTime);
                IJournalInput input = null;
                if (supported && valid && PeriodicCommandJournalAcceptingInputs)
                {
                    input = control switch
                    {
                        SteamHandleControl.Blower => new JournalSteamBlowerInput(Simulator.ClockTime) { Request = request },
                        SteamHandleControl.FiringRate => new JournalSteamFiringRateInput(Simulator.ClockTime) { Request = request },
                        SteamHandleControl.Injector1 or SteamHandleControl.Injector2 => new JournalSteamInjectorFlowInput(Simulator.ClockTime) { Request = request },
                        _ => new JournalSteamCabHandleInput { ClockTime = Simulator.ClockTime, Request = request },
                    };
                }
                CapturePeriodicCabInput(locomotive, supported, valid, input, nameof(RecordSteamHandleInput));
            }
            else
            {
                PrepareManualOnlyInput(nameof(RecordSteamHandleInput));
            }
            RecordAppliedReplayEntry(new ReplayEntry<SteamHandleRequest>(Simulator.ClockTime, request));
        }

        private static bool IsJournalSteamHandle(SteamHandleControl control) =>
            control is SteamHandleControl.Blower or SteamHandleControl.Injector1 or SteamHandleControl.Injector2 or SteamHandleControl.FiringRate
            || JournalSteamCabHandleInput.SupportsControl(control);

        private void ApplyJournalSteamHandle(SteamHandleRequest request)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            MSTSNotchController controller = locomotive.ResolveSteamHandle(request.Control);
            if (controller == null || !SupportsJournalStationarySteamControls(locomotive)
                || (request.Action == SteamHandleAction.Stop && controller.UpdateValue == 0))
                throw new InvalidDataException("Journal steam handle input does not match the recorded locomotive or motion.");
            ApplySteamHandle(locomotive, request);
        }

        private void ApplySteamHandle(SteamHandleRequest request) => ApplySteamHandle(ResolveCabSwitchTarget(), request);

        private void ApplySteamHandle(MSTSLocomotive locomotive, SteamHandleRequest request)
        {
            MSTSNotchController controller = locomotive.ResolveSteamHandle(request.Control)
                ?? throw new InvalidDataException("Replay requires the recorded steam handle on the active locomotive.");
            locomotive.ApplySteamHandle(request.Control, request.Action, request.Value);
            if (controller.UpdateValue != 0)
                replaySteamHandles.Add(controller);
            else
                replaySteamHandles.Remove(controller);
        }

        private void InterruptReplaySteamHandles()
        {
            foreach (MSTSNotchController controller in replaySteamHandles)
            {
                if (controller.UpdateValue == 0)
                    continue;
                MarkManualHistoryIncomplete();
                controller.StopIncrease();
            }
            replaySteamHandles.Clear();
        }

        private static bool SteamHandleCheckpointIncomplete(MSTSLocomotive locomotive)
        {
            if (locomotive == null)
                return false;
            foreach (SteamHandleControl control in steamHandleControls)
            {
                if (control == SteamHandleControl.None)
                    continue;
                MSTSNotchController controller = locomotive.ResolveSteamHandle(control);
                if (controller != null && (controller.UpdateValue != 0
                    || (JournalSteamCabHandleInput.SupportsControl(control)
                        && (!float.IsFinite(controller.CurrentValue)
                            || controller.CurrentValue < controller.MinimumValue
                            || controller.CurrentValue > controller.MaximumValue))
                    || !float.IsFinite(controller.IntermediateValue)
                    || controller.IntermediateValue < controller.MinimumValue
                    || controller.IntermediateValue > controller.MaximumValue
                    || (!IsJournalSteamHandle(control) && controller.IntermediateValue != controller.CurrentValue)))
                    return true;
            }
            return false;
        }
    }
}