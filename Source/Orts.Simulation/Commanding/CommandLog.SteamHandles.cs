using System;
using System.Collections.Generic;
using System.IO;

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
            if (controller != null && controller.UpdateValue == 0)
                replaySteamHandles.Remove(controller);

            SteamHandleRequest request = new SteamHandleRequest { Control = control, Action = action, Value = value };
            if (!request.IsValid())
            {
                MarkReplayHistoryUnavailable();
                return;
            }

            PrepareManualOnlyInput(nameof(RecordSteamHandleInput));
            RecordAppliedReplayEntry(new ReplayEntry<SteamHandleRequest>(Simulator.ClockTime, request));
        }

        private void ApplySteamHandle(SteamHandleRequest request)
        {
            MSTSLocomotive locomotive = ResolveCabSwitchTarget();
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

        private bool SteamHandleCheckpointIncomplete()
        {
            MSTSLocomotive locomotive = Simulator.PlayerLocomotive;
            if (locomotive == null)
                return false;
            foreach (SteamHandleControl control in steamHandleControls)
            {
                if (control == SteamHandleControl.None)
                    continue;
                MSTSNotchController controller = locomotive.ResolveSteamHandle(control);
                if (controller != null && (controller.UpdateValue != 0 || controller.IntermediateValue != controller.CurrentValue))
                    return true;
            }
            return false;
        }
    }
}