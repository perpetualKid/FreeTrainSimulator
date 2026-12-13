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
        private ScriptedBrakeController replayBrakemanBrakeMotion;

        internal void RecordManualBrakeHandle(MSTSLocomotive locomotive, BrakeHandle handle, BrakeHandleAction action, float? value)
        {
            if (executingReplay)
                return;

            BrakeHandleRequest request = new BrakeHandleRequest() { Handle = handle, Action = action, Value = value };
            if (!ReferenceEquals(locomotive, Simulator.PlayerLocomotive) || !request.IsValid() || !SupportsManualBrakeHandle(locomotive, handle))
            {
                MarkReplayHistoryUnavailable();
                return;
            }

            PrepareManualOnlyInput(nameof(RecordManualBrakeHandle));
            RecordAppliedReplayEntry(new ReplayEntry<BrakeHandleRequest>(Simulator.ClockTime, request));
        }

        internal void InvalidateBrakeJournalsForAutomaticDynamicBrake()
        {
            if (executingReplay)
                return;
            brakeJournalRecording?.Invalidate("An automatic dynamic brake transition is not journaled.");
            InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedCommand, nameof(InvalidateBrakeJournalsForAutomaticDynamicBrake));
        }

        private static bool SupportsManualBrakeHandle(MSTSLocomotive locomotive, BrakeHandle handle) => locomotive != null && (handle switch
        {
            BrakeHandle.Independent => locomotive.CruiseControl == null && locomotive.EngineBrakeController?.BuiltInEngineBrake == true,
            BrakeHandle.Brakeman => locomotive.BrakemanBrakeController?.UsesBuiltInBrakeScript == true,
            BrakeHandle.Dynamic => locomotive.ManualDynamicBrakeAvailable && !locomotive.DynamicBrakeInterventionActive,
            _ => false,
        });

        private void ApplyManualBrakeHandle(BrakeHandleRequest request)
        {
            MSTSLocomotive target = Simulator.PlayerLocomotive;
            if (request?.IsValid() != true || !SupportsManualBrakeHandle(target, request.Handle))
                throw new InvalidDataException("Manual brake replay requires a valid request and an eligible player brake handle.");
            RequireReplayBrakeMotionTarget(target);

            switch ((request.Handle, request.Action))
            {
                case (BrakeHandle.Independent, BrakeHandleAction.StartIncrease): target.StartEngineBrakeIncrease(); break;
                case (BrakeHandle.Independent, BrakeHandleAction.StopIncrease): target.StopEngineBrakeIncrease(); break;
                case (BrakeHandle.Independent, BrakeHandleAction.StartDecrease): target.StartEngineBrakeDecrease(); break;
                case (BrakeHandle.Independent, BrakeHandleAction.StopDecrease): target.StopEngineBrakeDecrease(); break;
                case (BrakeHandle.Independent, BrakeHandleAction.SetValue): target.SetEngineBrakeValue(request.Value.Value); break;
                case (BrakeHandle.Brakeman, BrakeHandleAction.StartIncrease): target.StartBrakemanBrakeIncrease(); break;
                case (BrakeHandle.Brakeman, BrakeHandleAction.StopIncrease): target.StopBrakemanBrakeIncrease(); break;
                case (BrakeHandle.Brakeman, BrakeHandleAction.StartDecrease): target.StartBrakemanBrakeDecrease(); break;
                case (BrakeHandle.Brakeman, BrakeHandleAction.StopDecrease): target.StopBrakemanBrakeDecrease(); break;
                case (BrakeHandle.Brakeman, BrakeHandleAction.SetValue): target.SetBrakemanBrakeValue(request.Value.Value); break;
                case (BrakeHandle.Dynamic, BrakeHandleAction.StartIncrease): target.StartDynamicBrakeIncrease(); break;
                case (BrakeHandle.Dynamic, BrakeHandleAction.StopIncrease): target.StopDynamicBrakeIncrease(); break;
                case (BrakeHandle.Dynamic, BrakeHandleAction.StartDecrease): target.StartDynamicBrakeDecrease(); break;
                case (BrakeHandle.Dynamic, BrakeHandleAction.StopDecrease): target.StopDynamicBrakeDecrease(); break;
                case (BrakeHandle.Dynamic, BrakeHandleAction.SetValue): target.SetDynamicBrakeValue(request.Value.Value); break;
                default: throw new InvalidDataException("Unknown brake handle action.");
            }

            switch (request.Handle)
            {
                case BrakeHandle.Independent:
                    replayEngineBrakeMotion = target.EngineBrakeController.UpdateValue != 0 ? target.EngineBrakeController : null;
                    break;
                case BrakeHandle.Brakeman:
                    replayBrakemanBrakeMotion = target.BrakemanBrakeController.UpdateValue != 0 ? target.BrakemanBrakeController : null;
                    break;
                case BrakeHandle.Dynamic:
                    replayDynamicBrakeMotion = target.DynamicBrakeController.UpdateValue != 0 ? target.DynamicBrakeController : null;
                    break;
            }
        }

        private void RequireReplayBrakeMotionTarget(MSTSLocomotive target)
        {
            if ((replayEngineBrakeMotion != null && replayEngineBrakeMotion.UpdateValue != 0 && !ReferenceEquals(replayEngineBrakeMotion, target.EngineBrakeController))
                || (replayBrakemanBrakeMotion != null && replayBrakemanBrakeMotion.UpdateValue != 0 && !ReferenceEquals(replayBrakemanBrakeMotion, target.BrakemanBrakeController))
                || (replayDynamicBrakeMotion != null && replayDynamicBrakeMotion.UpdateValue != 0 && !ReferenceEquals(replayDynamicBrakeMotion, target.DynamicBrakeController)))
            {
                InterruptReplayEngineBrake();
                InterruptReplayBrakemanBrake();
                InterruptReplayDynamicBrake();
                throw new InvalidDataException("The player brake controller changed during replay-owned movement.");
            }
        }

        private void InterruptReplayBrakemanBrake()
        {
            if (replayBrakemanBrakeMotion != null && replayBrakemanBrakeMotion.UpdateValue != 0)
            {
                MarkManualHistoryIncomplete();
                replayBrakemanBrakeMotion.StopIncrease();
            }
            replayBrakemanBrakeMotion = null;
        }
    }
}