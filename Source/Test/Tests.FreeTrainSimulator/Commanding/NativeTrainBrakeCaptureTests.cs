using System;
using System.Reflection;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Online.Operations;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Viewer3D;
using Orts.Scripting.Api;
using Orts.Simulation.Commanding;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task HeldBrakeCaptureSamplesOnlyAtCheckpointsAndKeepsBoundedSlotsAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(HeldBrakeCaptureSamplesOnlyAtCheckpointsAndKeepsBoundedSlotsAsync), Array.Empty<object>(), TestContext, true).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.StartTrainBrakeIncrease(2);
            TrainBrakeCaptureState first = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.AreEqual(ContinuousInteractionPhase.Started, first.Started.Header.Phase);
            Assert.AreEqual(ContinuousInteractionPhase.Progress, first.Current.Header.Phase);
            Assert.IsNull(first.Completed);
            double startClock = first.Started.Header.StartClock;
            for (int index = 0; index < 1000; index++)
                simulator.Update(0.001);
            TrainBrakeCaptureState later = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.AreSame(first.Started, later.Started);
            Assert.AreEqual(startClock, later.Current.Header.StartClock);
            Assert.IsGreaterThan(first.Current.Header.CaptureClock, later.Current.Header.CaptureClock);
            Assert.IsNull(later.Completed, "A held controller at its limit is not automatically stopped.");
            Assert.IsEmpty(simulator.Log.CommandList, "Passive capture is not an executable projection.");
            FieldInfo active = typeof(ScriptedBrakeController).GetField("trainBrakeStarted", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.AreSame(first.Started, active.GetValue(locomotive.TrainBrakeController));
            Assert.IsFalse(typeof(ICommand).IsAssignableFrom(typeof(TrainBrakeCaptureState)));
            locomotive.StopTrainBrakeIncrease();
            TrainBrakeCaptureState ended = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsNull(ended.Started);
            Assert.AreEqual(first.Started.Header.InteractionId, ended.Completed.Header.InteractionId);
            Assert.AreEqual(ContinuousInteractionEndReason.Stopped, ended.Completed.Header.EndReason);
            Assert.AreEqual(0f, ended.Completed.Motion.Direction);
            TrainBrakeInteractionObservation terminal = ended.Completed;
            locomotive.StopTrainBrakeDecrease();
            Assert.AreSame(terminal, (await CaptureBrakeAsync(locomotive).ConfigureAwait(false)).Completed);
        }

        [TestMethod]
        public async Task RepeatedEffectiveStartsKeepIdentityButReplacementClosesTheOriginalAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RepeatedEffectiveStartsKeepIdentityButReplacementClosesTheOriginalAsync), Array.Empty<object>(), TestContext, true).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.StartTrainBrakeIncrease(2);
            TrainBrakeCaptureState original = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            simulator.Update(0.01);
            locomotive.StartTrainBrakeIncrease(2);
            locomotive.TrainBrakeController.StartIncrease();
            TrainBrakeCaptureState repeated = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.AreSame(original.Started, repeated.Started);
            Assert.AreEqual(2f, repeated.Current.Motion.Target);
            Assert.AreNotEqual(original.Started.Header.StartClock, locomotive.TrainBrakeController.CommandStartTime);
            Assert.IsNull(repeated.Completed);

            locomotive.StartTrainBrakeDecrease(0, true);
            TrainBrakeCaptureState replacement = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.AreNotEqual(original.Started.Header.InteractionId, replacement.Started.Header.InteractionId);
            Assert.AreEqual(original.Started.Header.InteractionId, replacement.Completed.Header.InteractionId);
            Assert.AreEqual(ContinuousInteractionEndReason.Replaced, replacement.Completed.Header.EndReason);
            Assert.AreEqual(1f, replacement.Completed.Motion.Direction, "Replacement is not proof of physical stop.");
            Assert.IsTrue(replacement.Current.Motion.ToZero);
            locomotive.TrainBrakeController.StartDecrease();
            Assert.AreSame(replacement.Started, (await CaptureBrakeAsync(locomotive).ConfigureAwait(false)).Started);
            locomotive.StartTrainBrakeDecrease(0, false);
            TrainBrakeCaptureState changedMode = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.AreNotEqual(replacement.Started.Header.InteractionId, changedMode.Started.Header.InteractionId);
            Assert.IsFalse(changedMode.Current.Motion.ToZero);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task AutomaticAndExplicitBrakeCompletionAreCapturedOnceAsync(bool automatic)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AutomaticAndExplicitBrakeCompletionAreCapturedOnceAsync), new object[] { automatic }, TestContext, true).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.StartTrainBrakeIncrease(automatic ? 0.2f : 2);
            TrainBrakeCaptureState started = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            if (automatic)
            {
                for (int index = 0; index < 100; index++)
                    simulator.Update(0.01);
            }
            else
            {
                locomotive.StopTrainBrakeDecrease();
            }
            TrainBrakeCaptureState ended = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsNull(ended.Started);
            Assert.AreEqual(started.Started.Header.InteractionId, ended.Completed.Header.InteractionId);
            Assert.AreEqual(automatic ? ContinuousInteractionEndReason.TargetReached : ContinuousInteractionEndReason.Stopped, ended.Completed.Header.EndReason);
            Assert.AreEqual(0f, ended.Current.Motion.Direction);
            locomotive.StopTrainBrakeIncrease();
            Assert.AreSame(ended.Completed, (await CaptureBrakeAsync(locomotive).ConfigureAwait(false)).Completed);
        }

        [TestMethod]
        public async Task DirectInputWithinALocalHoldPreservesNativeMovementAndIdentityAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(DirectInputWithinALocalHoldPreservesNativeMovementAndIdentityAsync), Array.Empty<object>(), TestContext, true).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.StartTrainBrakeIncrease(2);
            TrainBrakeCaptureState started = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            locomotive.SetTrainBrakeValue(0.35f);
            simulator.Log.TakeOverReplay();
            TrainBrakeCaptureState overwritten = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.AreSame(started.Started, overwritten.Started);
            Assert.AreEqual(1f, overwritten.Current.Motion.Direction);
            Assert.AreEqual(0.35f, overwritten.Current.Motion.IntermediateValue, 1e-6f);
            Assert.HasCount(1, simulator.Log.CommandList);
            Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(simulator.Log.CommandList[0]);
            simulator.Update(0.01);
            Assert.IsGreaterThan(overwritten.Current.Motion.IntermediateValue,
                (await CaptureBrakeAsync(locomotive).ConfigureAwait(false)).Current.Motion.IntermediateValue);
        }

        [TestMethod]
        [DataRow(true, 0.8f, false)]
        [DataRow(false, 0.2f, false)]
        [DataRow(false, 0f, true)]
        [DataRow(true, 2f, false)]
        public async Task SerializedNativeTrainRestoreResumesBrakeHandleWithoutRepeatingStartAsync(bool increase, float target, bool toZero)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SerializedNativeTrainRestoreResumesBrakeHandleWithoutRepeatingStartAsync), new object[] { increase, target, toZero }, TestContext, true).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.SetCommandReceivers();
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.SetTrainBrakeValue(increase ? 0.35f : 0.8f);
            if (increase)
                locomotive.StartTrainBrakeIncrease(target);
            else
                locomotive.StartTrainBrakeDecrease(target, toZero);
            simulator.Update(0.007);
            simulator.Log.CommandList.Clear();
            TrainBrakeCaptureState atSave = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Train train = locomotive.Train;
            TrainSaveState snapshot = await train.Snapshot().ConfigureAwait(false);
            TrainSaveState decoded = MemoryPackSerializer.Deserialize<TrainSaveState>(MemoryPackSerializer.Serialize(snapshot));
            for (int index = 0; index < 5; index++)
                simulator.Update(0.01);
            TrainBrakeCaptureState expected = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);

            Train restoredTrain = new Train(train.Number);
            await restoredTrain.Restore(decoded).ConfigureAwait(false);
            Assert.HasCount(1, restoredTrain.Cars);
            simulator.Trains.Remove(train);
            simulator.Trains.Add(restoredTrain);
            typeof(Simulation).GetProperty(nameof(Simulation.OriginalPlayerTrain)).SetValue(simulator, restoredTrain);
            simulator.PlayerLocomotive = (MSTSLocomotive)restoredTrain.Cars[0];
            simulator.SetCommandReceivers();
            TrainBrakeCaptureState restored = await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false);
            AssertBrakeMotion(atSave.Current.Motion, restored.Current.Motion);
            Assert.AreEqual(atSave.Started.Header.InteractionId, restored.Started.Header.InteractionId);
            Assert.AreEqual(atSave.Started.Header.StartClock, restored.Started.Header.StartClock);
            Assert.IsNull(typeof(ScriptedBrakeController).GetField("pendingTrainBrakeCapture", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(simulator.PlayerLocomotive.TrainBrakeController));
            Assert.IsEmpty(simulator.Log.CommandList, "Native restoration must not execute or record another Start.");
            for (int index = 0; index < 5; index++)
                simulator.Update(0.01);
            AssertBrakeMotion(expected.Current.Motion, (await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false)).Current.Motion);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ReplayBrakeOriginSurvivesCutoffAndContinuationButTakeoverStopsOnlyThatMotionAsync(bool continueReplay)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ReplayBrakeOriginSurvivesCutoffAndContinuationButTakeoverStopsOnlyThatMotionAsync), new object[] { continueReplay }, TestContext, true).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.SetCommandReceivers();
            double clock = simulator.ClockTime;
            simulator.ReplayCommandList.Add(new ReplayEntry<TrainBrakeAdjustment>(clock, new TrainBrakeAdjustment(true, 2)));
            simulator.ReplayCommandList.Add(new SaveCommand(simulator.Log, "terminal") { Time = clock + 10 });
            simulator.Log.CommandList.Clear();
            simulator.Log.BeginReplay(true, 5);
            Assert.AreEqual(ReplayPlaybackState.Cutoff, simulator.Update(6, ReplayWaitMode.Accelerated).Status);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            TrainBrakeCaptureState atCutoff = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsTrue(atCutoff.Started.Header.ReplayOrigin);
            Assert.AreEqual(1f, atCutoff.Current.Motion.Direction);
            if (continueReplay)
            {
                simulator.Log.ContinueReplay();
                simulator.Update(0, ReplayWaitMode.Accelerated);
                Assert.AreSame(atCutoff.Started, (await CaptureBrakeAsync(locomotive).ConfigureAwait(false)).Started);
            }
            simulator.PlayerLocomotive = null;
            int applied = simulator.Log.CommandList.Count;
            simulator.Log.TakeOverReplay();
            TrainBrakeCaptureState ended = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsNull(ended.Started, "Takeover must reach the old controller after selection changes.");
            Assert.AreEqual(0f, ended.Current.Motion.Direction);
            Assert.AreEqual(ContinuousInteractionEndReason.ReplayTakeover, ended.Completed.Header.EndReason);
            Assert.IsTrue(ended.Completed.Header.ReplayOrigin);
            Assert.AreEqual(applied, simulator.Log.CommandList.Count);
            Assert.IsEmpty(simulator.ReplayCommandList);
        }

        [TestMethod]
        public async Task OldControllerSnapshotsClearPreviouslyActiveMovementAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(OldControllerSnapshotsClearPreviouslyActiveMovementAsync), Array.Empty<object>(), TestContext, true).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.StartTrainBrakeDecrease(0, true);
            await locomotive.TrainBrakeController.Restore(new ControllerSaveState { CurrentValue = 0.5f }).ConfigureAwait(false);
            TrainBrakeCaptureState restored = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsNull(restored.Started);
            Assert.IsNull(restored.Completed);
            Assert.AreEqual(ContinuousInteractionPhase.Inactive, restored.Current.Header.Phase);
            Assert.AreEqual(0f, restored.Current.Motion.Direction);
            Assert.IsNull(restored.Current.Motion.Target);
            Assert.IsFalse(restored.Current.Motion.ToZero);
            simulator.Update(0.1);
            Assert.AreEqual(0.5f, locomotive.TrainBrakeController.CurrentValue, 1e-6f);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task IncompatibleCaptureFailsBeforeMutatingTheControllerAsync(bool unsupportedScript)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(IncompatibleCaptureFailsBeforeMutatingTheControllerAsync), new object[] { unsupportedScript }, TestContext, true).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.TrainBrakeController.SetValue(0.5f);
            TrainBrakeCaptureState original = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            TrainBrakeMotionState invalidMotion = new TrainBrakeMotionState(0.2f, 0.2f, 999, 0, 2, false);
            ControllerSaveState invalid = new ControllerSaveState
            {
                CurrentValue = 0.2f,
                TrainBrakeCapture = new TrainBrakeCaptureState(null,
                    new TrainBrakeInteractionObservation(original.Current.Header, invalidMotion), null),
            };
            if (unsupportedScript)
            {
                typeof(ScriptedBrakeController).GetField("script", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(locomotive.TrainBrakeController, new PBL2BrakeController());
                await Assert.ThrowsExactlyAsync<NotSupportedException>(async () => await locomotive.TrainBrakeController.Restore(invalid).ConfigureAwait(false)).ConfigureAwait(false);
            }
            else
            {
                await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await locomotive.TrainBrakeController.Restore(invalid).ConfigureAwait(false)).ConfigureAwait(false);
            }
            Assert.AreEqual(0.5f, locomotive.TrainBrakeController.CurrentValue);
            Assert.IsEmpty(simulator.Log.CommandList);
        }

        [TestMethod]
        public async Task BrakeTargetCompletionAfterReplayEndsRetainsItsOriginalReplayOwnershipAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(BrakeTargetCompletionAfterReplayEndsRetainsItsOriginalReplayOwnershipAsync), Array.Empty<object>(), TestContext, true).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.SetCommandReceivers();
            simulator.ReplayCommandList.Add(new ReplayEntry<TrainBrakeAdjustment>(simulator.ClockTime, new TrainBrakeAdjustment(true, 0.2f)));
            simulator.Log.CommandList.Clear();
            simulator.Log.BeginReplay(false, 0);
            Assert.AreEqual(ReplayPlaybackState.Complete, simulator.Update(0, ReplayWaitMode.Accelerated).Status);
            TrainBrakeCaptureState started = await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false);
            Assert.IsTrue(started.Started.Header.ReplayOrigin);
            simulator.Update(1);
            simulator.Update(0.01);
            TrainBrakeCaptureState completed = await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false);
            Assert.IsNull(completed.Started);
            Assert.AreEqual(started.Started.Header.InteractionId, completed.Completed.Header.InteractionId);
            Assert.AreEqual(ContinuousInteractionEndReason.TargetReached, completed.Completed.Header.EndReason);
            Assert.IsTrue(completed.Completed.Header.ReplayOrigin);
            Assert.HasCount(1, simulator.Log.CommandList);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task CancelledRestoredBrakeCannotBeResurrectedByLaterInitializationAsync(bool takeover)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CancelledRestoredBrakeCannotBeResurrectedByLaterInitializationAsync), new object[] { takeover }, TestContext, true).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.SetCommandReceivers();
            simulator.ReplayCommandList.Add(new ReplayEntry<TrainBrakeAdjustment>(simulator.ClockTime, new TrainBrakeAdjustment(true, 2)));
            simulator.Log.CommandList.Clear();
            simulator.Log.BeginReplay(false, 0);
            simulator.Update(0, ReplayWaitMode.Accelerated);
            ScriptedBrakeController controller = simulator.PlayerLocomotive.TrainBrakeController;
            ControllerSaveState checkpoint = MemoryPackSerializer.Deserialize<ControllerSaveState>(MemoryPackSerializer.Serialize(await controller.Snapshot().ConfigureAwait(false)));
            await controller.Restore(checkpoint).ConfigureAwait(false);
            if (takeover)
                simulator.Log.TakeOverReplay();
            else
                controller.StopIncrease();
            TrainBrakeCaptureState stopped = await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false);
            controller.Initialize();
            TrainBrakeCaptureState initialized = await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false);
            Assert.IsNull(initialized.Started);
            Assert.AreSame(stopped.Completed, initialized.Completed);
            Assert.AreEqual(takeover ? ContinuousInteractionEndReason.ReplayTakeover : ContinuousInteractionEndReason.Stopped, initialized.Completed.Header.EndReason);
            Assert.AreEqual(0f, initialized.Current.Motion.Direction);
        }

        [TestMethod]
        public async Task EquivalentLocalStartReplacesReplayOwnershipWithoutSuppressingNativeStartAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(EquivalentLocalStartReplacesReplayOwnershipWithoutSuppressingNativeStartAsync), Array.Empty<object>(), TestContext, true).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.SetCommandReceivers();
            simulator.ReplayCommandList.Add(new ReplayEntry<TrainBrakeAdjustment>(simulator.ClockTime, new TrainBrakeAdjustment(true, 2)));
            simulator.Log.CommandList.Clear();
            simulator.Log.BeginReplay(false, 0);
            simulator.Update(0, ReplayWaitMode.Accelerated);
            TrainBrakeCaptureState replay = await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false);
            simulator.PlayerLocomotive.StartTrainBrakeIncrease(2);
            TrainBrakeCaptureState local = await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false);
            Assert.AreNotEqual(replay.Started.Header.InteractionId, local.Started.Header.InteractionId);
            Assert.IsFalse(local.Started.Header.ReplayOrigin);
            Assert.AreEqual(replay.Started.Header.InteractionId, local.Completed.Header.InteractionId);
            Assert.AreEqual(ContinuousInteractionEndReason.Replaced, local.Completed.Header.EndReason);
            Assert.IsTrue(local.Completed.Header.ReplayOrigin);
            Assert.AreEqual(1f, local.Current.Motion.Direction);
            Assert.AreEqual(2f, local.Current.Motion.Target);
            simulator.Log.TakeOverReplay();
            Assert.AreSame(local.Started, (await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false)).Started);
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(true, false)]
        [DataRow(false, true)]
        [DataRow(true, true)]
        public async Task RegisteredLiveInputStopsDeferredReplayBrakeBeforeMutationAsync(bool restoredLog, bool analog)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RegisteredLiveInputStopsDeferredReplayBrakeBeforeMutationAsync), new object[] { restoredLog, analog }, TestContext, true).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.SetCommandReceivers();
            simulator.ReplayCommandList.Add(new ReplayEntry<TrainBrakeAdjustment>(simulator.ClockTime, new TrainBrakeAdjustment(true, 2)));
            simulator.Log.CommandList.Clear();
            simulator.Log.BeginReplay(false, 0);
            simulator.Update(0, ReplayWaitMode.Accelerated);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            if (restoredLog)
            {
                ControllerSaveState checkpoint = MemoryPackSerializer.Deserialize<ControllerSaveState>(MemoryPackSerializer.Serialize(await locomotive.TrainBrakeController.Snapshot().ConfigureAwait(false)));
                typeof(Simulation).GetProperty(nameof(Simulation.Log)).SetValue(simulator, new CommandLog(simulator));
                await locomotive.TrainBrakeController.Restore(checkpoint).ConfigureAwait(false);
            }
            Assert.IsFalse(simulator.Log.ReplayActive);
            Assert.IsTrue(simulator.Log.ReplayOwnsInput);
            simulator.GamePaused = true;
            Viewer viewer = CreateDrivingViewer(simulator);
            TrainBrakeCaptureState beforeInput = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsTrue(beforeInput.Started.Header.ReplayOrigin);
            if (analog)
                TriggerAnalog(viewer, AnalogUserCommand.TrainBrake, Percentage(60));
            else
                TriggerKey(viewer, UserCommand.ControlThrottleIncrease, KeyEventType.KeyPressed);
            Assert.IsFalse(simulator.Log.ReplayOwnsInput);
            Assert.IsTrue(simulator.GamePaused, "Taking control must retain the independent manual pause.");
            TrainBrakeCaptureState stopped = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsNull(stopped.Started);
            Assert.AreEqual(ContinuousInteractionEndReason.ReplayTakeover, stopped.Completed.Header.EndReason);
            Assert.AreEqual(beforeInput.Started.Header.InteractionId, stopped.Completed.Header.InteractionId);
            Assert.AreEqual(beforeInput.Current.Motion.CurrentValue, stopped.Completed.Motion.CurrentValue, "The old brake interaction must end before the new handle position is applied.");
            Assert.AreEqual(0f, stopped.Current.Motion.Direction);
            if (analog)
                Assert.AreEqual(0.6f, stopped.Current.Motion.CurrentValue, 1e-6f);
            simulator.GamePaused = false;
            simulator.Update(0.1);
            Assert.AreEqual(stopped.Current.Motion.CurrentValue, locomotive.TrainBrakeController.CurrentValue);
            if (!analog)
                Assert.IsGreaterThan(0f, locomotive.ThrottleController.CurrentValue);
        }

        private static async ValueTask<TrainBrakeCaptureState> CaptureBrakeAsync(MSTSLocomotive locomotive)
        {
            return (await locomotive.TrainBrakeController.Snapshot().ConfigureAwait(false)).TrainBrakeCapture;
        }

        private static void AssertBrakeMotion(TrainBrakeMotionState expected, TrainBrakeMotionState actual)
        {
            Assert.AreEqual(expected.CurrentValue, actual.CurrentValue, 1e-6f);
            Assert.AreEqual(expected.IntermediateValue, actual.IntermediateValue, 1e-6f);
            Assert.AreEqual(expected.NotchIndex, actual.NotchIndex);
            Assert.AreEqual(expected.Direction, actual.Direction);
            Assert.AreEqual(expected.Target, actual.Target);
            Assert.AreEqual(expected.ToZero, actual.ToZero);
        }
    }
}