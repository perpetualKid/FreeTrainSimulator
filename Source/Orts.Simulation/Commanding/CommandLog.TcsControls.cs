using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using FreeTrainSimulator.Common;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.RollingStocks.SubSystems.ControlSystems;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private ScriptedTrainControlSystem replayTcsTarget;
        private readonly HashSet<int> replayTcsButtons = new HashSet<int>();
        private bool replayTcsTargetChanged;
        private bool tcsPlayerChanged;
        private bool recordedTcsInput;

        public void SetTcsButton(int index, bool pressed, bool momentary) => SetTcsControl(index, momentary ? TcsControl.MomentaryButton : TcsControl.LatchedButton, pressed);

        public void SetTcsSwitch(int index, bool enabled) => SetTcsControl(index, TcsControl.Switch, enabled);

        private void SetTcsControl(int index, TcsControl control, bool enabled)
        {
            PrepareManualOnlyInput(nameof(SetTcsControl));
            ScriptedTrainControlSystem target = ResolveCabSwitchTarget().TrainControlSystem;
            if (tcsPlayerChanged || index < 0)
            {
                MarkReplayHistoryUnavailable();
            }
            else
            {
                recordedTcsInput = true;
                RecordAppliedReplayEntry(new ReplayEntry<TcsControlRequest>(Simulator.ClockTime, new TcsControlRequest
                {
                    Index = index,
                    Control = control,
                    Enabled = enabled,
                }));
            }
            ApplyTcsControl(target, index, control, enabled);
        }

        private void ApplyReplayTcsControl(TcsControlRequest request)
        {
            ScriptedTrainControlSystem target = Simulator.PlayerLocomotive?.TrainControlSystem;
            if (request?.PayloadValid() != true || target == null)
                throw new InvalidDataException("Indexed TCS replay requires a valid request and a player train control system.");
            if (replayTcsTargetChanged || !ReferenceEquals(replayTcsTarget, target))
            {
                InterruptReplayTcsButtons();
                throw new InvalidDataException("The player train control system changed during indexed TCS replay.");
            }
            if (request.Control != TcsControl.Switch)
            {
                if (request.Control == TcsControl.MomentaryButton && request.Enabled.Value)
                    replayTcsButtons.Add(request.Index.Value);
                else
                    replayTcsButtons.Remove(request.Index.Value);
            }
            ApplyTcsControl(target, request.Index.Value, request.Control, request.Enabled.Value);
        }

        private void InterruptReplayTcsButtons()
        {
            ReleaseReplayTcsButtons();
            replayTcsTarget = null;
            replayTcsTargetChanged = false;
        }

        private void ReleaseReplayTcsButtons()
        {
            if (replayTcsButtons.Count == 0)
                return;

            int[] held = replayTcsButtons.Order().ToArray();
            replayTcsButtons.Clear();
            MarkManualHistoryIncomplete();
            replayTcsTarget.ReleaseIndexedTcsButtons(held);
        }

        internal void OnPlayerTcsDeparted(ScriptedTrainControlSystem target)
        {
            tcsPlayerChanged = true;
            if (ReferenceEquals(target, replayTcsTarget))
            {
                replayTcsTargetChanged = true;
                ReleaseReplayTcsButtons();
            }
            if (target.IndexedTcsButtonHeld || recordedTcsInput || ReplayHistory.Any(entry => entry is ReplayEntry<TcsControlRequest>))
                MarkReplayHistoryUnavailable();
            target.ReleaseIndexedTcsButtons();
        }

        private static void ApplyTcsControl(ScriptedTrainControlSystem target, int index, TcsControl control, bool enabled)
        {
            if (control == TcsControl.Switch)
            {
                target.TCSCommandSwitchOn[index] = enabled;
                target.HandleEvent(enabled ? TCSEvent.GenericTCSSwitchOn : TCSEvent.GenericTCSSwitchOff, index);
            }
            else
            {
                target.SetIndexedTcsButton(index, enabled, control == TcsControl.MomentaryButton);
            }
        }
    }
}