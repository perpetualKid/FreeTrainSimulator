using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Online.Operations;

using GetText;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.RollingStock;
using Orts.Simulation.Activities;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Logging;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;

using Tests.FreeTrainSimulator.Simulator;

using PickupObject = Orts.Formats.Msts.Models.PickupObject;
using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    [TestClass]
    [DoNotParallelize]
    [OSCondition(OperatingSystems.Windows)]
    public sealed partial class NativeReplaySchedulerTests
    {
        public TestContext TestContext { get; set; }

        [TestMethod]
        public async Task SyntheticFixtureAdvancesTractionMotionBrakesAndDieselIntegratorAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SyntheticFixtureAdvancesTractionMotionBrakesAndDieselIntegratorAsync),
                Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSDieselLocomotive locomotive = (MSTSDieselLocomotive)simulator.PlayerLocomotive;
            BindControls(simulator);
            double idleRpm = locomotive.DieselEngines[0].RealRPM;
            _ = new ReverserCommand(simulator.Log, true);
            TrainBrakeHandler.ApplyAdjustment(locomotive, new TrainBrakeAdjustment(false, 0));
            locomotive.StartThrottleIncrease(0.8f);

            for (int index = 0; index < 100; index++)
                simulator.Update(0.1);
            
            TestContext.WriteLine("Native traction: speed={0}, distance={1}, force={2}, rpm={3}, idle={4}, brake={5}, throttle={6}", locomotive.SpeedMpS, locomotive.DistanceTravelled, 
                locomotive.MotiveForceN, locomotive.DieselEngines[0].RealRPM, idleRpm, locomotive.BrakeForceN, locomotive.ThrottlePercent);
            Assert.IsGreaterThan(0, locomotive.MotiveForceN, "The startup fixture must develop actual native traction.");
            Assert.IsGreaterThan(0.05, locomotive.SpeedMpS, "The generated train must move under native traction.");
            Assert.IsGreaterThan(0.1, locomotive.DistanceTravelled, "Native position integration must advance.");
            Assert.IsGreaterThan(idleRpm, locomotive.DieselEngines[0].RealRPM, "Native diesel integration must evolve.");
            float movingSpeed = locomotive.SpeedMpS;
            locomotive.StartThrottleDecrease(0);
            TrainBrakeHandler.ApplyAdjustment(locomotive, new TrainBrakeAdjustment(true, 1));
            for (int index = 0; index < 100; index++)
                simulator.Update(0.1);
            TestContext.WriteLine("Native braking: speed={0}, force={1}, pipe={2}, controller={3}", locomotive.SpeedMpS,locomotive.BrakeForceN, locomotive.BrakeSystem.BrakeLine1PressurePSI, locomotive.TrainBrakeController.CurrentValue);
            Assert.IsGreaterThan(0, locomotive.BrakeForceN, "The fixture must develop native braking force.");
            Assert.IsLessThan(movingSpeed, locomotive.SpeedMpS, "Native braking must reduce speed.");
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(true, false)]
        [DataRow(false, true)]
        public async Task NativeAcknowledgmentValidatesIdentityAndPreservesIndependentPauseOwnersAsync(bool manual, bool cutoff)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(NativeAcknowledgmentValidatesIdentityAndPreservesIndependentPauseOwnersAsync), new object[] { manual, cutoff }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Activity activity = AttachNativeEvent(simulator, "expected");
            Assert.IsFalse(activity.PendingEvent);
            activity.Update();
            Assert.IsTrue(activity.PendingEvent);
            Assert.IsTrue(activity.IsPendingEvent("expected"));
            Assert.IsFalse(activity.IsPendingEvent("Expected"));
            Assert.IsFalse(activity.IsPendingEvent(null));
            if (manual || cutoff)
            {
                simulator.ReplayCommandList.Add(new NativeActivityResumeCommand(simulator.Log, "expected", 0) { ClockTime = simulator.ClockTime });
                simulator.Log.CommandList.Clear();
                simulator.Log.BeginReplay(cutoff, 0);
                if (cutoff)
                    Assert.AreEqual(ReplayPlaybackState.Cutoff, simulator.Update(0, ReplayWaitMode.Accelerated).Status);
                if (manual)
                    simulator.Log.SuspendReplay();
            }

            Assert.IsFalse(activity.AcknowledgeTriggeredEvent("wrong"));
            Assert.IsTrue(activity.PendingEvent);
            Assert.IsTrue(simulator.GamePaused);
            activity.AcknowledgeEvent(new EventCategorySystemWrapper("expected", "not the actual event"));
            Assert.IsTrue(simulator.GamePaused);
            Assert.IsTrue(activity.PendingEvent);
            activity.AcknowledgeEvent(null);
            Assert.IsTrue(simulator.GamePaused);
            Assert.IsTrue(activity.AcknowledgeTriggeredEvent("expected"));
            Assert.IsFalse(activity.PendingEvent);
            Assert.AreEqual(manual || cutoff, simulator.GamePaused);
            Assert.IsFalse(activity.AcknowledgeTriggeredEvent("expected"));
            Assert.AreEqual(manual || cutoff, simulator.GamePaused);
        }

        [TestMethod]
        [DataRow(0.1)]
        [DataRow(0.5)]
        [DataRow(3.1)]
        public async Task ReplayPhysicsMatchesItsOwnEventAlignedNativeReferenceAsync(double updateRate)
        {
            // InvokeAsync copies each worker's measurements back into its empty dictionary.
            Dictionary<string, double> reference = new Dictionary<string, double>();
            Dictionary<string, double> replay = new Dictionary<string, double>();
            await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RunPhysicsScenarioAsync), new object[] { updateRate, false, reference }, TestContext).ConfigureAwait(false);
            await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RunPhysicsScenarioAsync), new object[] { updateRate, true, replay }, TestContext).ConfigureAwait(false);

            foreach (KeyValuePair<string, double> value in reference)
                Assert.AreEqual(value.Value, replay[value.Key], 1e-5, $"Native replay diverged from its own {updateRate}s event-aligned reference for {value.Key}.");
            Assert.IsGreaterThan(0.1, replay["Distance"]);
            Assert.IsGreaterThan(1000, replay["MaximumMotiveForce"]);
            Assert.IsGreaterThan(100, replay["MaximumBrakeForce"]);
            Assert.IsGreaterThan(150, replay["MaximumRPM"]);
        }

        public async Task RunPhysicsScenarioAsync(double updateRate, bool scheduled, Dictionary<string, double> result)
        {
            ArgumentNullException.ThrowIfNull(result, nameof(result));
            Assert.IsTrue(NativeTestIsolation.IsWorkerProcess);
            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSDieselLocomotive locomotive = (MSTSDieselLocomotive)simulator.PlayerLocomotive;
            BindControls(simulator);
            typeof(Simulation).GetProperty(nameof(Simulation.OriginalPlayerTrain)).SetValue(simulator, null);
            double start = simulator.ClockTime;
            Collection<IReplayEntry> commands = new Collection<IReplayEntry>
            {
                new ReverserCommand(simulator.Log, true) { ClockTime = start },
                new ReplayEntry<ThrottleReplayRequest>(start + 0.35, new ThrottleReplayRequest { Action = ThrottleReplayAction.IncreasePressed }),
                new ReplayEntry<ThrottleReplayRequest>(start + 7.25, new ThrottleReplayRequest { Action = ThrottleReplayAction.DecreasePressed }),
                new ReplayEntry<TrainBrakeAdjustment>(start + 10.4, new TrainBrakeAdjustment(true, 1)),
                new ReplaySaveMarker(start + 12.35, "terminal"),
            };
            locomotive.StopThrottleIncrease();
            locomotive.StopThrottleDecrease();
            locomotive.StopTrainBrakeIncrease();
            locomotive.StopTrainBrakeDecrease();
            locomotive.SetThrottlePercent(0);
            locomotive.SetTrainBrakePercent(0);
            locomotive.SetDirection(MidpointDirection.Forward);
            simulator.Log.RequestBrakeInitialization();
            simulator.Log.CommandList.Clear();
            if (scheduled)
            {
                foreach (IReplayEntry command in commands)
                    simulator.ReplayCommandList.Add(command);
                simulator.Log.BeginReplay(false, 0);
            }

            double end = start + 16.05;
            double maximumMotiveForce = 0;
            double maximumBrakeForce = 0;
            double maximumRpm = locomotive.DieselEngines[0].RealRPM;
            for (int frame = 1; simulator.ClockTime < end; frame++)
            {
                double target = Math.Min(end, start + frame * updateRate);
                if (scheduled)
                {
                    ReplayUpdateResult update = simulator.Update(target - simulator.ClockTime, ReplayWaitMode.Accelerated);
                    Assert.AreNotEqual(ReplayPlaybackState.Blocked, update.Status);
                    Assert.AreNotEqual(ReplayPlaybackState.Failed, update.Status);
                    Assert.AreEqual(0d, update.PendingClockSeconds);
                    Assert.IsFalse(update.WorkBudgetPending);
                }
                else
                {
                    while (commands.Count > 0 && commands[0].ClockTime <= target)
                    {
                        if (commands[0].ClockTime > simulator.ClockTime)
                            simulator.Update(commands[0].ClockTime - simulator.ClockTime);
                        if (commands[0] is ReplayEntry<TrainBrakeAdjustment> brake)
                            TrainBrakeHandler.ApplyAdjustment(locomotive, brake.Payload);
                        else if (commands[0] is ReplayEntry<ThrottleReplayRequest> throttle)
                        {
                            if (throttle.Payload.Action == ThrottleReplayAction.IncreasePressed)
                                locomotive.StartThrottleIncrease();
                            else
                                locomotive.StartThrottleDecrease();
                        }
                        else if (commands[0] is ICommand legacy)
                            legacy.Redo();
                        commands.RemoveAt(0);
                    }
                    if (target > simulator.ClockTime)
                        simulator.Update(target - simulator.ClockTime);
                }
                maximumMotiveForce = Math.Max(maximumMotiveForce, locomotive.MotiveForceN);
                maximumBrakeForce = Math.Max(maximumBrakeForce, locomotive.BrakeForceN);
                maximumRpm = Math.Max(maximumRpm, locomotive.DieselEngines[0].RealRPM);
                Assert.IsLessThan(1000, frame, "Native scheduling must make bounded progress.");
            }
            if (scheduled)
            {
                Assert.IsTrue(simulator.Log.ReplayComplete);
                Assert.IsFalse(simulator.Log.ReplayActive);
                Assert.IsEmpty(simulator.ReplayCommandList);
            }
            result.Add("GameTime", simulator.GameTime);
            result.Add("ClockTime", simulator.ClockTime);
            result.Add("Speed", locomotive.SpeedMpS);
            result.Add("Distance", locomotive.DistanceTravelled);
            result.Add("RPM", locomotive.DieselEngines[0].RealRPM);
            result.Add("Throttle", locomotive.ThrottleController.CurrentValue);
            result.Add("BrakeController", locomotive.TrainBrakeController.CurrentValue);
            result.Add("BrakePressure", locomotive.BrakeSystem.BrakeLine1PressurePSI);
            result.Add("BrakeForce", locomotive.BrakeForceN);
            result.Add("MotiveForce", locomotive.MotiveForceN);
            result.Add("MaximumMotiveForce", maximumMotiveForce);
            result.Add("MaximumBrakeForce", maximumBrakeForce);
            result.Add("MaximumRPM", maximumRpm);
            TestContext.WriteLine("{0}s {1}: speed={2}, distance={3}, RPM={4}, brake={5}", updateRate, scheduled ? "replay" : "native reference", locomotive.SpeedMpS, locomotive.DistanceTravelled,
                locomotive.DieselEngines[0].RealRPM, locomotive.BrakeForceN);
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(true, false)]
        [DataRow(false, true)]
        public async Task ActualHeadlessAcknowledgmentHonorsToleranceSuspensionAndCutoffAsync(bool manual, bool cutoff)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ActualHeadlessAcknowledgmentHonorsToleranceSuspensionAndCutoffAsync),
                new object[] { manual, cutoff }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Activity activity = AttachNativeEvent(simulator, "expected");
            activity.Update();
            Assert.ThrowsExactly<InvalidOperationException>(() => new CloseAndResumeActivityCommand(simulator.Log, "wrong", 0));
            Assert.IsTrue(activity.PendingEvent);
            CloseAndResumeActivityCommand command = new CloseAndResumeActivityCommand(simulator.Log, "expected", 60) { ClockTime = simulator.ClockTime + 0.25 };
            Assert.IsFalse(activity.PendingEvent);
            activity.SendActivityMessage("expected", "A new actual pending event");
            activity.Update();
            simulator.Log.CommandList.Clear();
            simulator.ReplayCommandList.Add(command);
            simulator.Log.BeginReplay(cutoff, 0);
            if (manual)
                simulator.Log.SuspendReplay();

            ReplayUpdateResult update = simulator.Update(5, ReplayWaitMode.Accelerated);

            Assert.AreEqual(0d, update.ConsumedClockSeconds);
            Assert.AreEqual(0d, update.PendingClockSeconds);
            if (manual || cutoff)
            {
                Assert.IsTrue(activity.PendingEvent);
                Assert.HasCount(1, simulator.ReplayCommandList);
                Assert.AreEqual(manual ? ReplayPlaybackState.Suspended : ReplayPlaybackState.Blocked, update.Status);
                if (manual)
                    simulator.Log.ResumeReplay();
                if (cutoff)
                    simulator.Log.ContinueReplay();
                update = simulator.Update(0, ReplayWaitMode.Accelerated);
            }
            Assert.AreEqual(ReplayPlaybackState.Complete, update.Status);
            Assert.IsFalse(activity.PendingEvent);
            Assert.IsFalse(simulator.GamePaused);
            Assert.AreEqual(0d, simulator.GameTime);
            Assert.AreEqual(43200d, simulator.ClockTime);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task DesktopAcknowledgmentRejectsMissingOrMismatchedNativeEventsAsync(bool pendingEvent)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(DesktopAcknowledgmentRejectsMissingOrMismatchedNativeEventsAsync), new object[] { pendingEvent }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Activity activity = AttachNativeEvent(simulator, "expected");
            if (pendingEvent)
                activity.Update();
            PropertyInfo receiver = typeof(ActivityCommand).GetProperty("Receiver", BindingFlags.Static | BindingFlags.NonPublic);
            object previousReceiver = receiver.GetValue(null);
            try
            {
                receiver.SetValue(null, RuntimeHelpers.GetUninitializedObject(receiver.PropertyType));

                Assert.ThrowsExactly<InvalidOperationException>(() => new CloseAndResumeActivityCommand(simulator.Log, "wrong", 0));

                Assert.AreEqual(pendingEvent, activity.PendingEvent);
                Assert.AreEqual(pendingEvent, simulator.GamePaused);
            }
            finally
            {
                receiver.SetValue(null, previousReceiver);
            }
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(true, false)]
        [DataRow(false, true)]
        [DataRow(true, true)]
        public async Task RegisteredContinuousNativeInputsTakeOverBeforeThrottleOrBrakeMutationAsync(bool brake, bool analog)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RegisteredContinuousNativeInputsTakeOverBeforeThrottleOrBrakeMutationAsync), new object[] { brake, analog }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            BindControls(simulator);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            Viewer viewer = CreateDrivingViewer(simulator);
            UserCommand command = brake ? UserCommand.ControlTrainBrakeIncrease : UserCommand.ControlThrottleIncrease;
            AnalogUserCommand analogCommand = brake ? AnalogUserCommand.TrainBrake : AnalogUserCommand.Throttle;
            BeginQueuedReplay(simulator);
            simulator.GamePaused = true;
            simulator.Log.SuspendReplay();

            if (analog)
                TriggerAnalog(viewer, analogCommand, Percentage(60));
            else
                TriggerKey(viewer, command, KeyEventType.KeyPressed);

            Assert.IsTrue(simulator.GamePaused);
            Assert.IsFalse(simulator.Log.ReplayActive);
            Assert.IsEmpty(simulator.ReplayCommandList);
            simulator.GamePaused = false;
            simulator.Update(0.5);
            float value = brake ? locomotive.TrainBrakeController.CurrentValue : locomotive.ThrottleController.CurrentValue;
            if (analog)
                Assert.AreEqual(0.6f, value, 1e-6f);
            else
                Assert.IsGreaterThan(0f, value);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task RejectedThrottleKeyAndIdleReleasePreserveQueuedReplayAsync(bool increase)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RejectedThrottleKeyAndIdleReleasePreserveQueuedReplayAsync), [increase], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            BindControls(simulator);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            Viewer viewer = CreateDrivingViewer(simulator);
            UserCommand command = increase ? UserCommand.ControlThrottleIncrease : UserCommand.ControlThrottleDecrease;
            float limit = increase ? locomotive.ThrottleController.MaximumValue : locomotive.ThrottleController.MinimumValue;
            locomotive.ThrottleController.SetValue(limit);
            BeginQueuedReplay(simulator);
            int queued = simulator.ReplayCommandList.Count;

            TriggerKey(viewer, command, KeyEventType.KeyPressed);
            Assert.IsTrue(simulator.Log.ReplayActive, "A press at the throttle limit must not take over.");
            TriggerKey(viewer, command, KeyEventType.KeyReleased);
            Assert.IsTrue(simulator.Log.ReplayActive, "An idle release must not take over.");
            Assert.HasCount(queued, simulator.ReplayCommandList);
            Assert.AreEqual(limit, locomotive.ThrottleController.CurrentValue);
            Assert.AreEqual(0f, locomotive.ThrottleController.UpdateValue);
        }

        [TestMethod]
        public async Task ThrottleZeroKeyTakesOverOnlyWhenItCanStartMovementAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ThrottleZeroKeyTakesOverOnlyWhenItCanStartMovementAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            BindControls(simulator);
            Viewer viewer = CreateDrivingViewer(simulator);
            BeginQueuedReplay(simulator);

            TriggerKey(viewer, UserCommand.ControlThrottleZero, KeyEventType.KeyPressed);
            Assert.IsTrue(simulator.Log.ReplayActive);
            Assert.IsNotEmpty(simulator.ReplayCommandList);
            Assert.IsEmpty(simulator.Log.CommandList);

            simulator.PlayerLocomotive.SetThrottlePercent(80);
            TriggerKey(viewer, UserCommand.ControlThrottleZero, KeyEventType.KeyPressed);
            Assert.IsFalse(simulator.Log.ReplayActive);
            Assert.IsEmpty(simulator.ReplayCommandList);
            Assert.HasCount(1, simulator.Log.CommandList);
            Assert.AreEqual(-1f, simulator.PlayerLocomotive.ThrottleController.UpdateValue);
            Assert.IsTrue(simulator.PlayerLocomotive.ThrottleController.ToZero);
        }

        [TestMethod]
        public async Task OnlyAcceptedReverserStepsTakeOverQueuedReplayAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(OnlyAcceptedReverserStepsTakeOverQueuedReplayAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Viewer viewer = CreateDrivingViewer(simulator);
            simulator.PlayerLocomotive.SetDirection(MidpointDirection.Forward);
            BeginQueuedReplay(simulator);

            TriggerKey(viewer, UserCommand.ControlReverserForward, KeyEventType.KeyPressed);
            Assert.IsTrue(simulator.Log.ReplayActive, "A press at the end position must leave replay in control.");
            simulator.PlayerLocomotive.ThrottlePercent = 30;
            Assert.IsGreaterThanOrEqualTo(1f, simulator.PlayerLocomotive.ThrottlePercent);
            TriggerKey(viewer, UserCommand.ControlReverserBackward, KeyEventType.KeyPressed);
            Assert.IsTrue(simulator.Log.ReplayActive);
            Assert.IsNotEmpty(simulator.ReplayCommandList);
            Assert.IsEmpty(simulator.Log.CommandList);
            Assert.AreEqual(MidpointDirection.Forward, simulator.PlayerLocomotive.Direction);

            simulator.PlayerLocomotive.ThrottlePercent = 0;
            TriggerKey(viewer, UserCommand.ControlReverserBackward, KeyEventType.KeyPressed);
            Assert.IsFalse(simulator.Log.ReplayActive);
            Assert.IsEmpty(simulator.ReplayCommandList);
            Assert.HasCount(1, simulator.Log.CommandList);
            Assert.AreEqual(MidpointDirection.N, simulator.PlayerLocomotive.Direction);
        }

        [TestMethod]
        public async Task BrakeKeyReleaseTakesOverQueuedReplayAndStopsTheLiveHandleAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(BrakeKeyReleaseTakesOverQueuedReplayAndStopsTheLiveHandleAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            BindControls(simulator);
            Viewer viewer = CreateDrivingViewer(simulator);
            TriggerKey(viewer, UserCommand.ControlTrainBrakeIncrease, KeyEventType.KeyPressed);
            simulator.Update(0.05);
            Assert.AreEqual(1f, simulator.PlayerLocomotive.TrainBrakeController.UpdateValue);
            BeginQueuedReplay(simulator);
            simulator.Log.BeginReplay(true, 1);
            simulator.Log.Update(simulator.ReplayCommandList);
            Assert.IsTrue(simulator.Log.ReplayCutoff);
            simulator.GamePaused = true;

            TriggerKey(viewer, UserCommand.ControlTrainBrakeIncrease, KeyEventType.KeyReleased);

            Assert.IsFalse(simulator.GamePaused, "The release handler must relinquish the recovery pause before recording the brake command.");
            Assert.IsEmpty(simulator.ReplayCommandList);
            Assert.IsFalse(simulator.Log.ReplayActive);
            Assert.AreEqual(0f, simulator.PlayerLocomotive.TrainBrakeController.UpdateValue);
            Assert.IsInstanceOfType<ReplayEntry<TrainBrakeAdjustment>>(simulator.Log.CommandList[^1]);
        }

        [TestMethod]
        public async Task CabDisplayAndWrongAnalogPayloadPreserveTheQueuedSuffixAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CabDisplayAndWrongAnalogPayloadPreserveTheQueuedSuffixAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Viewer viewer = CreateDrivingViewer(simulator);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            bool cabVisible = locomotive.ShowCab;
            float brake = locomotive.TrainBrakeController.CurrentValue;
            IReplayEntry suffix = BeginQueuedReplay(simulator);

            TriggerKey(viewer, UserCommand.CameraToggleShowCab, KeyEventType.KeyPressed);
            TriggerAnalog(viewer, AnalogUserCommand.TrainBrake, UserCommandArgs.Empty);

            Assert.AreEqual(!cabVisible, locomotive.ShowCab);
            Assert.AreEqual(brake, locomotive.TrainBrakeController.CurrentValue);
            Assert.IsTrue(simulator.Log.ReplayActive);
            Assert.HasCount(1, simulator.ReplayCommandList);
            Assert.AreSame(suffix, simulator.ReplayCommandList[0]);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task HigherInputLayerBlocksRegisteredDrivingCommandsAsync(bool markHandled)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(HigherInputLayerBlocksRegisteredDrivingCommandsAsync), new object[] { markHandled }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Viewer viewer = CreateDrivingViewer(simulator);
            UserCommandController<UserCommand> overlay = viewer.UserCommandController.AddTopLayerController();
            overlay.SuppressDownLevelEventHandling = !markHandled;
            overlay.AddEvent(UserCommand.ControlTrainBrakeIncrease, KeyEventType.KeyPressed, (UserCommandArgs args, GameTime time) => args.Handled = markHandled);
            overlay.AddEvent(AnalogUserCommand.TrainBrake, (args, time) => args.Handled = markHandled);
            float brake = simulator.PlayerLocomotive.TrainBrakeController.CurrentValue;
            IReplayEntry suffix = BeginQueuedReplay(simulator);

            TriggerKey(viewer, UserCommand.ControlTrainBrakeIncrease, KeyEventType.KeyPressed);
            TriggerAnalog(viewer, AnalogUserCommand.TrainBrake, Percentage(65));

            Assert.AreEqual(brake, simulator.PlayerLocomotive.TrainBrakeController.CurrentValue);
            Assert.AreEqual(0f, simulator.PlayerLocomotive.TrainBrakeController.UpdateValue);
            Assert.IsTrue(simulator.Log.ReplayActive);
            Assert.HasCount(1, simulator.ReplayCommandList);
            Assert.AreSame(suffix, simulator.ReplayCommandList[0]);
        }

        [TestMethod]
        public async Task LocomotiveSwapMovesDrivingInputAndDeselectingRemovesItAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(LocomotiveSwapMovesDrivingInputAndDeselectingRemovesItAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Viewer viewer = CreateDrivingViewer(simulator);
            MSTSLocomotive original = simulator.PlayerLocomotive;
            TriggerAnalog(viewer, AnalogUserCommand.TrainBrake, Percentage(35));
            Train replacementTrain = new Train(original.Train.Number);
            await replacementTrain.Restore(await original.Train.Snapshot().ConfigureAwait(false)).ConfigureAwait(false);
            MSTSLocomotive replacement = (MSTSLocomotive)replacementTrain.Cars[0];
            viewer.PlayerLocomotive = replacement;
            SelectLocomotiveViewer(viewer, CreateLocomotiveViewer(replacement));
            BeginQueuedReplay(simulator);

            TriggerAnalog(viewer, AnalogUserCommand.TrainBrake, Percentage(65));

            Assert.IsFalse(simulator.Log.ReplayActive);
            Assert.AreEqual(0.35f, original.TrainBrakeController.CurrentValue, 1e-6f);
            Assert.AreEqual(0.65f, replacement.TrainBrakeController.CurrentValue, 1e-6f);
            SelectLocomotiveViewer(viewer, null);
            IReplayEntry suffix = BeginQueuedReplay(simulator);
            TriggerKey(viewer, UserCommand.ControlTrainBrakeIncrease, KeyEventType.KeyPressed);
            TriggerAnalog(viewer, AnalogUserCommand.TrainBrake, Percentage(85));

            Assert.AreEqual(0f, replacement.TrainBrakeController.UpdateValue);
            Assert.AreEqual(0.65f, replacement.TrainBrakeController.CurrentValue, 1e-6f);
            Assert.IsTrue(simulator.Log.ReplayActive);
            Assert.HasCount(1, simulator.ReplayCommandList);
            Assert.AreSame(suffix, simulator.ReplayCommandList[0]);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task CompletedBrakeRecordIsInertAndReplayStartsTheNativeTargetRampAsync(bool increase)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CompletedBrakeRecordIsInertAndReplayStartsTheNativeTargetRampAsync), new object[] { increase }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.SetCommandReceivers();
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            float initial = increase ? 0.2f : 0.8f;
            float target = increase ? 0.8f : 0.2f;
            locomotive.TrainBrakeController.SetValue(initial);
            double start = simulator.ClockTime - 3;
            simulator.Log.RecordCompletedTrainBrakeAdjustment(increase, target, start);
            ReplayEntry<TrainBrakeAdjustment> command = Assert.IsInstanceOfType<ReplayEntry<TrainBrakeAdjustment>>(simulator.Log.CommandList[0]);

            Assert.AreEqual(initial, locomotive.TrainBrakeController.CurrentValue);
            Assert.AreEqual(0f, locomotive.TrainBrakeController.UpdateValue);
            Assert.AreEqual(start, command.ClockTime);
            Assert.HasCount(1, simulator.Log.CommandList);
            ReplayEntry<TrainBrakeAdjustment> decoded = MemoryPackSerializer.Deserialize<ReplayEntry<TrainBrakeAdjustment>>(MemoryPackSerializer.Serialize(command));
            Assert.AreEqual(initial, locomotive.TrainBrakeController.CurrentValue, "Capturing and decoding must be inert.");
            Assert.AreEqual(target, decoded.Payload.Target);
            Assert.AreEqual(start, decoded.ClockTime);
            Assert.HasCount(1, simulator.Log.CommandList);

            simulator.Log.CommandList.Clear();
            simulator.ReplayCommandList.Add(decoded);
            simulator.Log.BeginReplay(false, 0);
            simulator.Update(0, ReplayWaitMode.Accelerated);
            Assert.AreEqual(increase ? 1f : -1f, locomotive.TrainBrakeController.UpdateValue);
            simulator.Update(0.5);
            Assert.IsTrue(increase ? locomotive.TrainBrakeController.CurrentValue > initial : locomotive.TrainBrakeController.CurrentValue < initial);
            Assert.HasCount(1, simulator.Log.CommandList, "Replay application must not register another command.");
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task SameFrameBrakeTapCapturesTheEffectiveStoppedNotchAsync(bool increase)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SameFrameBrakeTapCapturesTheEffectiveStoppedNotchAsync), new object[] { increase }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.SetCommandReceivers();
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.TrainBrakeController.SetValue(increase ? 0 : 0.9f);
            if (increase)
                locomotive.StartTrainBrakeIncrease(null);
            else
                locomotive.StartTrainBrakeDecrease(null);
            float effectiveValue = locomotive.TrainBrakeController.CurrentValue;
            Assert.AreEqual(increase ? 0.1f : 0.9f, effectiveValue, 1e-6f);
            Assert.AreEqual(increase ? 1f : -1f, locomotive.TrainBrakeController.UpdateValue);
            if (increase)
                locomotive.StopTrainBrakeIncrease();
            else
                locomotive.StopTrainBrakeDecrease();

            Assert.AreEqual(effectiveValue, locomotive.TrainBrakeController.CurrentValue);
            Assert.AreEqual(0f, locomotive.TrainBrakeController.UpdateValue);
            Assert.HasCount(1, simulator.Log.CommandList);
            TrainBrakeAdjustment payload = Assert.IsInstanceOfType<ReplayEntry<TrainBrakeAdjustment>>(simulator.Log.CommandList[0]).Payload;
            Assert.AreEqual(effectiveValue, payload.Target);
            simulator.Update(0.5);
            Assert.AreEqual(effectiveValue, locomotive.TrainBrakeController.CurrentValue, "Recording must not restart a stopped tap.");
        }

        [TestMethod]
        [DataRow(0.15f)]
        [DataRow(0.35f)]
        [DataRow(1.2f)]
        [DataRow(-0.1f)]
        public async Task DirectBrakeInputRecordsRawValueAndReplaysImmediatelyWithoutARampAsync(float value)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(DirectBrakeInputRecordsRawValueAndReplaysImmediatelyWithoutARampAsync), new object[] { value }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.SetCommandReceivers();
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.TrainBrakeController.SetValue(0.1f);
            locomotive.SetTrainBrakeValue(value);
            float appliedValue = locomotive.TrainBrakeController.CurrentValue;
            float appliedIntermediate = locomotive.TrainBrakeController.IntermediateValue;
            Assert.AreEqual(Math.Clamp(value, 0, 1), appliedIntermediate, 1e-6f);
            Assert.HasCount(1, simulator.Log.CommandList, "Even a changed input below the feedback threshold must be recorded.");
            ReplayEntry<TrainBrakeValue> command = Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(simulator.Log.CommandList[0]);
            Assert.AreEqual(simulator.ClockTime, command.ClockTime);
            TrainBrakeValue payload = command.Payload;
            Assert.AreEqual(value, payload.Value);
            locomotive.SetTrainBrakeValue(value);
            Assert.HasCount(1, simulator.Log.CommandList, "Unchanged direct inputs do not manufacture another operation.");

            locomotive.TrainBrakeController.SetValue(0.1f);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-native-replay-");
            try
            {
                string path = Path.Combine(directory.FullName, "brake.replay");
                await simulator.Log.CaptureReplaySave(path, simulator.ClockTime).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                await simulator.Log.LoadLogAsync(path, simulator.ClockTime, TestContext.CancellationToken).ConfigureAwait(false);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
            ReplayEntry<TrainBrakeValue> decoded = Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(simulator.Log.CommandList[0]);
            Assert.AreEqual(command.ClockTime, decoded.ClockTime);
            Assert.AreEqual(value, decoded.Payload.Value);
            Assert.AreEqual(0.1f, locomotive.TrainBrakeController.IntermediateValue, 1e-6f, "Loading must not apply the entry.");
            foreach (IReplayEntry entry in simulator.Log.CommandList)
                simulator.ReplayCommandList.Add(entry);
            simulator.Log.CommandList.Clear();
            simulator.Log.BeginReplay(false, 0);
            ReplayUpdateResult result = simulator.Update(0, ReplayWaitMode.Accelerated);
            Assert.AreEqual(ReplayPlaybackState.Complete, result.Status);
            Assert.AreEqual(appliedValue, locomotive.TrainBrakeController.CurrentValue);
            Assert.AreEqual(appliedIntermediate, locomotive.TrainBrakeController.IntermediateValue);
            Assert.AreEqual(0f, locomotive.TrainBrakeController.UpdateValue);
            Assert.HasCount(2, simulator.Log.CommandList, "Only the consumed entry and terminal marker enter replay history.");
            Assert.AreSame(decoded, simulator.Log.CommandList[0]);
            Assert.IsInstanceOfType<ReplaySaveMarker>(simulator.Log.CommandList[1]);
        }

        [TestMethod]
        public async Task CompletedLongBrakeHoldRetainsItsBackdatedStartAndDoesNotRestartAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CompletedLongBrakeHoldRetainsItsBackdatedStartAndDoesNotRestartAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.SetCommandReceivers();
            double start = simulator.ClockTime;
            simulator.PlayerLocomotive.StartTrainBrakeIncrease(null);
            for (int index = 0; index < 250; index++)
                simulator.Update(0.1);
            ReplaySaveMarker marker = new ReplaySaveMarker(simulator.ClockTime, "intervening-checkpoint");
            simulator.Log.CommandList.Add(marker);
            simulator.PlayerLocomotive.StopTrainBrakeIncrease();
            ReplayEntry<TrainBrakeAdjustment> command = Assert.IsInstanceOfType<ReplayEntry<TrainBrakeAdjustment>>(simulator.Log.CommandList[^1]);
            Assert.AreEqual(start, command.ClockTime);
            Assert.IsGreaterThan(command.ClockTime + 10, marker.ClockTime);
            Assert.AreEqual(0f, simulator.PlayerLocomotive.TrainBrakeController.UpdateValue);
            float stopped = simulator.PlayerLocomotive.TrainBrakeController.CurrentValue;
            simulator.Update(0.5);
            Assert.AreEqual(stopped, simulator.PlayerLocomotive.TrainBrakeController.CurrentValue);
        }

        [TestMethod]
        public async Task ImmediateRefillPressAppliesOnceAndReleaseAndRedoDoNotRecordAgainAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ImmediateRefillPressAppliesOnceAndReleaseAndRedoDoNotRecordAgainAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out Viewer viewer);
            MSTSDieselLocomotive locomotive = (MSTSDieselLocomotive)simulator.PlayerLocomotive;
            CountingRefillLocomotive counter = (CountingRefillLocomotive)RuntimeHelpers.GetUninitializedObject(typeof(CountingRefillLocomotive));
            simulator.PlayerLocomotive.Train.Cars.Add(counter);
            locomotiveViewer.RegisterUserCommandHandling();
            locomotive.FuelController.SetValue(0.2f);
            TriggerKey(viewer, UserCommand.ControlImmediateRefill, KeyEventType.KeyPressed);
            Assert.AreEqual(1f, locomotive.FuelController.CurrentValue);
            Assert.AreEqual(1, counter.Applications);
            Assert.HasCount(1, simulator.Log.CommandList);
            Assert.AreEqual(simulator.ClockTime, simulator.Log.CommandList[0].ClockTime);

            locomotive.FuelController.SetValue(0.4f);
            TriggerKey(viewer, UserCommand.ControlImmediateRefill, KeyEventType.KeyReleased);
            Assert.AreEqual(0.4f, locomotive.FuelController.CurrentValue);
            Assert.AreEqual(1, counter.Applications);
            Assert.HasCount(1, simulator.Log.CommandList);
            ImmediateRefillCommand.Receiver = locomotiveViewer;
            Assert.IsInstanceOfType<ImmediateRefillCommand>(simulator.Log.CommandList[0]).Redo();
            Assert.AreEqual(1f, locomotive.FuelController.CurrentValue);
            Assert.AreEqual(2, counter.Applications);
            Assert.HasCount(1, simulator.Log.CommandList);
            locomotiveViewer.UnregisterUserCommandHandling();
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ContinuousRefillStopsBeforeRecordingAndRepeatedReleaseIsInertAsync(bool container)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ContinuousRefillStopsBeforeRecordingAndRepeatedReleaseIsInertAsync), new object[] { container }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out _);
            MSTSDieselLocomotive locomotive = (MSTSDieselLocomotive)simulator.PlayerLocomotive;
            locomotive.FuelController.SetValue(0.4f);
            locomotive.FuelController.CommandStartTime = simulator.ClockTime - 5;
            locomotive.FuelController.StartIncrease(1);
            PickupObject pickup = (PickupObject)RuntimeHelpers.GetUninitializedObject(typeof(PickupObject));
            typeof(PickupObject).GetProperty(nameof(PickupObject.PickupType)).SetValue(pickup, container ? PickupType.Container : PickupType.FuelDiesel);
            MSTSLocomotiveViewer.WagonAndMatchingPickup match = new MSTSLocomotiveViewer.WagonAndMatchingPickup { Wagon = locomotive, Pickup = pickup };
            typeof(MSTSLocomotiveViewer).GetField("MatchedWagonAndPickup", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(locomotiveViewer, match);
            locomotiveViewer.StopRefillingOrUnloading();
            locomotiveViewer.StopRefillingOrUnloading();
            Assert.AreEqual(container ? 1f : 0f, locomotive.FuelController.UpdateValue);
            Assert.HasCount(container ? 0 : 1, simulator.Log.CommandList);
            if (!container)
            {
                Assert.IsNull(typeof(MSTSLocomotiveViewer).GetField("MatchedWagonAndPickup", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(locomotiveViewer));
                Assert.AreEqual(simulator.ClockTime - 5, simulator.Log.CommandList[0].ClockTime);
                locomotive.FuelController.Update(2);
                Assert.AreEqual(0.4f, locomotive.FuelController.CurrentValue);
            }
        }

        [TestMethod]
        public async Task RefillRejectsAnIncompatibleControllerAndCancelsDelayedFreightUnloadAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RefillRejectsAnIncompatibleControllerAndCancelsDelayedFreightUnloadAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out _);
            PickupObject pickup = (PickupObject)RuntimeHelpers.GetUninitializedObject(typeof(PickupObject));
            typeof(PickupObject).GetProperty(nameof(PickupObject.PickupType)).SetValue(pickup, PickupType.FreightCoal);
            Assert.IsFalse(locomotiveViewer.StartRefilling(pickup, 0.4f, simulator.PlayerLocomotive));
            locomotiveViewer.StopRefillingOrUnloading();
            Assert.IsEmpty(simulator.Log.CommandList);

            MSTSWagon wagon = simulator.PlayerLocomotive;
            MSTSNotchController controller = new MSTSNotchController(0, 1, 0.1f);
            controller.SetValue(0.5f);
            typeof(MSTSWagon).GetProperty(nameof(MSTSWagon.WeightLoadController)).SetValue(wagon, controller);
            typeof(MSTSWagon).GetField("waitForAnimationReady", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(wagon, true);
            wagon.UnloadingPartsOpen = true;
            wagon.StopRefillingOrUnloading();
            Assert.IsFalse((bool)typeof(MSTSWagon).GetField("waitForAnimationReady", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(wagon));
            Assert.IsFalse(wagon.UnloadingPartsOpen);
            controller.Update(20);
            Assert.AreEqual(0.5f, controller.CurrentValue);
            Assert.AreEqual(0f, controller.UpdateValue);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task UnsupportedRefillReplayLatchesFailureInsteadOfCompletingSilentlyAsync(bool immediate)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(UnsupportedRefillReplayLatchesFailureInsteadOfCompletingSilentlyAsync), new object[] { immediate }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            ICommand command = immediate ? ImmediateRefillCommand.RecordAppliedRefill(simulator.Log) : new RefillCommand(simulator.Log, 0.8f, simulator.ClockTime);
            simulator.Log.CommandList.Clear();
            simulator.ReplayCommandList.Add(command);
            simulator.Log.BeginReplay(false, 0);
            Assert.ThrowsExactly<NotSupportedException>(() => simulator.Update(0, ReplayWaitMode.Accelerated));
            Assert.AreEqual(ReplayPlaybackState.Failed, simulator.Log.Status);
            Assert.HasCount(1, simulator.ReplayCommandList);
            Assert.IsEmpty(simulator.Log.CommandList);
            Assert.AreEqual(ReplayPlaybackState.Failed, simulator.Update(1, ReplayWaitMode.Accelerated).Status);
        }

        private static Viewer CreateDrivingViewer(Simulation simulator)
        {
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out Viewer viewer);
            SelectLocomotiveViewer(viewer, locomotiveViewer);
            return viewer;
        }

        private static void SelectLocomotiveViewer(Viewer viewer, MSTSLocomotiveViewer locomotiveViewer)
        {
            typeof(Viewer).GetProperty(nameof(Viewer.PlayerLocomotiveViewer)).SetValue(viewer, locomotiveViewer);
        }

        private static MSTSLocomotiveViewer CreateRefillViewer(Simulation simulator, out Viewer viewer)
        {
            viewer = (Viewer)RuntimeHelpers.GetUninitializedObject(typeof(Viewer));
            typeof(Viewer).GetProperty(nameof(Viewer.Simulator)).SetValue(viewer, simulator);
            typeof(Viewer).GetField("<UserCommandController>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(viewer, new UserCommandController<UserCommand>());
            typeof(Viewer).GetProperty(nameof(Viewer.Catalog)).SetValue(null, CatalogManager.Catalog);
            typeof(TrainCarViewer).GetField("Viewer", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, viewer);
            return CreateLocomotiveViewer(simulator.PlayerLocomotive);
        }

        private static MSTSLocomotiveViewer CreateLocomotiveViewer(MSTSLocomotive locomotive)
        {
            MSTSLocomotiveViewer locomotiveViewer = (MSTSLocomotiveViewer)RuntimeHelpers.GetUninitializedObject(typeof(MSTSLocomotiveViewer));
            typeof(MSTSLocomotiveViewer).GetField("locomotive", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(locomotiveViewer, locomotive);
            typeof(TrainCarViewer).GetField("<Car>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(locomotiveViewer, locomotive);
            return locomotiveViewer;
        }

        private static ReplaySaveMarker BeginQueuedReplay(Simulation simulator)
        {
            ReplaySaveMarker suffix = new ReplaySaveMarker(simulator.ClockTime + 1, "unapplied");
            simulator.ReplayCommandList.Add(suffix);
            simulator.Log.BeginReplay(false, 0);
            return suffix;
        }

        private static void TriggerKey(Viewer viewer, UserCommand command, KeyEventType keyEvent)
        {
            typeof(UserCommandController<UserCommand>).GetMethod("Trigger", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(UserCommand), typeof(KeyEventType), typeof(UserCommandArgs), typeof(GameTime) }, null)
                .Invoke(viewer.UserCommandController, new object[] { command, keyEvent, UserCommandArgs.Empty, new GameTime() });
        }

        private static void TriggerAnalog(Viewer viewer, AnalogUserCommand command, UserCommandArgs args)
        {
            typeof(UserCommandController<UserCommand>).GetMethod("Trigger", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(AnalogUserCommand), typeof(UserCommandArgs), typeof(GameTime) }, null)
                .Invoke(viewer.UserCommandController, new object[] { command, args, new GameTime() });
        }

        private static UserCommandArgs<float> Percentage(float percent)
        {
            UserCommandArgs<float> args = new UserCommandArgs<float>();
            typeof(UserCommandArgs<float>).GetProperty(nameof(args.Value)).SetValue(args, percent);
            return args;
        }

        [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes",
            Justification = "The test uses RuntimeHelpers.GetUninitializedObject to bypass the base constructor, which would call RefillImmediately before the test begins.")]
        private sealed class CountingRefillLocomotive : MSTSDieselLocomotive
        {
            public int Applications { get; private set; }

            public CountingRefillLocomotive(string wagonFile)
                : base(wagonFile)
            {
            }

            public override void RefillImmediately()
            {
                Applications++;
            }
        }

        private Task<Simulation> CreateExploreAsync() => CreateExploreAsync(false);

        private Task<Simulation> CreateExploreAsync(bool fitEngineBrake) =>
            CreateExploreAsync(fitEngineBrake, false, false, Path.Combine(Environment.CurrentDirectory, "TestResults", "NativeContent"));

        private Task<Simulation> CreateExploreAsync(bool fitEngineBrake, bool manualMasterKey, bool fitVacuumExhauster, string contentBaseRoot) =>
            CreateExploreAsync(fitEngineBrake, manualMasterKey, fitVacuumExhauster, contentBaseRoot, TractionSwitchDevice.None);

        private Task<Simulation> CreateExploreAsync(bool fitEngineBrake, bool manualMasterKey, bool fitVacuumExhauster, string contentBaseRoot, TractionSwitchDevice tractionDevice) =>
            CreateExploreAsync(fitEngineBrake, manualMasterKey, fitVacuumExhauster, contentBaseRoot, tractionDevice, false);

        private async Task<Simulation> CreateExploreAsync(bool fitEngineBrake, bool manualMasterKey, bool fitVacuumExhauster, string contentBaseRoot, TractionSwitchDevice tractionDevice, bool fitPlayerPowerControls)
        {
            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext, contentBaseRoot);
            string engineFile = Path.Combine(fixture.ContentRoot, "Trains", "Trainset", "BridgeEngine", "BridgeEngine.eng");
            string engineText = await File.ReadAllTextAsync(engineFile, TestContext.CancellationToken).ConfigureAwait(false);
            if (tractionDevice == TractionSwitchDevice.CircuitBreaker)
                engineText = engineText.Replace("Type ( Diesel )", "Type ( Electric )", StringComparison.Ordinal);
            string tractionSwitch = tractionDevice switch
            {
                TractionSwitchDevice.CircuitBreaker => "ORTSCircuitBreaker ( Manual ) ORTSCircuitBreakerClosingDelay ( 2s )",
                TractionSwitchDevice.TractionCutOffRelay => "ORTSTractionCutOffRelay ( Manual ) ORTSTractionCutOffRelayClosingDelay ( 2s )",
                _ => string.Empty,
            };
            string engineBrake = fitEngineBrake ? """
                Brake_Engine ( 0 1 0.1 0 NumNotches ( 2
                    Notch ( 0 1 EngineBrakesControllerReleaseStart )
                    Notch ( 1 0 EngineBrakesControllerApplyStart )
                ) )
                """ : string.Empty;
            string masterKey = manualMasterKey ? "ORTSMasterKey ( Mode ( Manual ) )" : string.Empty;
            string powerControls = fitPlayerPowerControls ? """
                ORTSBattery ( Mode ( PushButtons ) Delay ( 2s ) )
                ORTSElectricTrainSupply ( Mode ( Switch ) )
                ORTSAuxPowerOnDelay ( 3s )
                """ : string.Empty;
            string vacuumExhauster = fitVacuumExhauster ? "ORTSFastVacuumExhauster ( )" : string.Empty;
            await File.WriteAllTextAsync(engineFile, engineText.Replace("MaxDieselLevel ( 100l )", $$"""
                MaxDieselLevel ( 100l )
                {{tractionSwitch}}
                {{masterKey}}
                {{powerControls}}
                DieselEngineIdleRPM ( 150 )
                DieselEngineMaxRPM ( 1000 )
                DieselEngineMaxRPMChangeRate ( 100 )
                TrainBrakesControllerMaxSystemPressure ( 90psi )
                TrainBrakesControllerFullServicePressureDrop ( 26psi )
                TrainBrakesControllerMaxApplicationRate ( 10psi/s )
                TrainBrakesControllerMaxReleaseRate ( 10psi/s )
                EngineControllers (
                    {{vacuumExhauster}}
                    Throttle ( 0 1 0.1 0 NumNotches ( 1 Notch ( 0 1 Dummy ) ) )
                    {{engineBrake}}
                    Brake_Train ( 0 1 0.1 0 NumNotches ( 3
                        Notch ( 0 0 TrainBrakesControllerReleaseStart )
                        Notch ( 0.1 1 TrainBrakesControllerApplyStart )
                        Notch ( 1 0 TrainBrakesControllerEmergencyStart )
                    ) )
                )
                """, StringComparison.Ordinal), TestContext.CancellationToken).ConfigureAwait(false);
            Simulation simulator = await fixture.CreateSimulator(false, TestContext.CancellationToken).ConfigureAwait(false);
            PathModel path = await fixture.GenerateSelectedPath(4, TestContext.CancellationToken).ConfigureAwait(false);
            simulator.SetExplore(path, fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(TestContext.CancellationToken);
            simulator.GamePaused = false;
            return simulator;
        }

        private static void BindControls(Simulation simulator)
        {
            ReverserCommand.Receiver = simulator.PlayerLocomotive;
        }

        private static Activity AttachNativeEvent(Simulation simulator, string name)
        {
            Activity activity = (Activity)RuntimeHelpers.GetUninitializedObject(typeof(Activity));
            typeof(Activity).GetField("simulator", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(activity, simulator);
            typeof(Activity).GetField("<EventList>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(activity, new List<EventWrapper>());
            typeof(Simulation).GetProperty(nameof(Simulation.ActivityRun)).SetValue(simulator, activity);
            activity.SendActivityMessage(name, "Native scheduler test event");
            return activity;
        }

        private sealed class NativeActivityResumeCommand : PausedCommand
        {
            private readonly Simulation simulator;
            private readonly string eventName;

            public NativeActivityResumeCommand(CommandLog log, string eventName, double pauseDuration) : base(log, pauseDuration)
            {
                simulator = log.Simulator;
                this.eventName = eventName;
            }

            public override bool CanResumeActivity(Activity activity) => activity?.IsPendingEvent(eventName) == true;

            public override void Redo()
            {
                Assert.IsTrue(simulator.ActivityRun.AcknowledgeTriggeredEvent(eventName));
            }
        }
    }
}