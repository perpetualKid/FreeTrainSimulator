using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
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
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.RollingStocks;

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
            double idleRpm = locomotive.DieselEngines[0].RealRPM;
            simulator.Log.RequestReverserStep(true);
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
            typeof(Simulation).GetProperty(nameof(Simulation.OriginalPlayerTrain)).SetValue(simulator, null);
            double start = simulator.ClockTime;
            Collection<IReplayEntry> commands = new Collection<IReplayEntry>
            {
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
            simulator.Log.ReplayHistory.Clear();
            if (scheduled)
            {
                foreach (IReplayEntry command in commands)
                    simulator.PendingReplayEntries.Add(command);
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
                Assert.IsEmpty(simulator.PendingReplayEntries);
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
        [DataRow(true, true)]
        public async Task RegisteredContinuousNativeInputsTakeOverBeforeThrottleOrBrakeMutationAsync(bool brake, bool analog)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RegisteredContinuousNativeInputsTakeOverBeforeThrottleOrBrakeMutationAsync), new object[] { brake, analog }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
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
            Assert.IsEmpty(simulator.PendingReplayEntries);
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
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            Viewer viewer = CreateDrivingViewer(simulator);
            UserCommand command = increase ? UserCommand.ControlThrottleIncrease : UserCommand.ControlThrottleDecrease;
            float limit = increase ? locomotive.ThrottleController.MaximumValue : locomotive.ThrottleController.MinimumValue;
            locomotive.ThrottleController.SetValue(limit);
            BeginQueuedReplay(simulator);
            int queued = simulator.PendingReplayEntries.Count;

            TriggerKey(viewer, command, KeyEventType.KeyPressed);
            Assert.IsTrue(simulator.Log.ReplayActive, "A press at the throttle limit must not take over.");
            TriggerKey(viewer, command, KeyEventType.KeyReleased);
            Assert.IsTrue(simulator.Log.ReplayActive, "An idle release must not take over.");
            Assert.HasCount(queued, simulator.PendingReplayEntries);
            Assert.AreEqual(limit, locomotive.ThrottleController.CurrentValue);
            Assert.AreEqual(0f, locomotive.ThrottleController.UpdateValue);
        }

        [TestMethod]
        public async Task ThrottleZeroKeyTakesOverOnlyWhenItCanStartMovementAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ThrottleZeroKeyTakesOverOnlyWhenItCanStartMovementAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Viewer viewer = CreateDrivingViewer(simulator);
            BeginQueuedReplay(simulator);

            TriggerKey(viewer, UserCommand.ControlThrottleZero, KeyEventType.KeyPressed);
            Assert.IsTrue(simulator.Log.ReplayActive);
            Assert.IsNotEmpty(simulator.PendingReplayEntries);
            Assert.IsEmpty(simulator.Log.ReplayHistory);

            simulator.PlayerLocomotive.SetThrottlePercent(80);
            TriggerKey(viewer, UserCommand.ControlThrottleZero, KeyEventType.KeyPressed);
            Assert.IsFalse(simulator.Log.ReplayActive);
            Assert.IsEmpty(simulator.PendingReplayEntries);
            Assert.HasCount(1, simulator.Log.ReplayHistory);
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
            Assert.IsNotEmpty(simulator.PendingReplayEntries);
            Assert.IsEmpty(simulator.Log.ReplayHistory);
            Assert.AreEqual(MidpointDirection.Forward, simulator.PlayerLocomotive.Direction);

            simulator.PlayerLocomotive.ThrottlePercent = 0;
            TriggerKey(viewer, UserCommand.ControlReverserBackward, KeyEventType.KeyPressed);
            Assert.IsFalse(simulator.Log.ReplayActive);
            Assert.IsEmpty(simulator.PendingReplayEntries);
            Assert.HasCount(1, simulator.Log.ReplayHistory);
            Assert.IsFalse(simulator.Log.ReplayHistory[0] is ReplayEntry<ReverserRequest>, "An eligible keyboard step must not use the manual-only cab record.");
            Assert.AreEqual(MidpointDirection.N, simulator.PlayerLocomotive.Direction);
        }

        [TestMethod]
        public async Task BrakeKeyReleaseTakesOverQueuedReplayAndStopsTheLiveHandleAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(BrakeKeyReleaseTakesOverQueuedReplayAndStopsTheLiveHandleAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Viewer viewer = CreateDrivingViewer(simulator);
            TriggerKey(viewer, UserCommand.ControlTrainBrakeIncrease, KeyEventType.KeyPressed);
            simulator.Update(0.05);
            Assert.AreEqual(1f, simulator.PlayerLocomotive.TrainBrakeController.UpdateValue);
            BeginQueuedReplay(simulator);
            simulator.Log.BeginReplay(true, 1);
            simulator.Log.Update(simulator.PendingReplayEntries);
            Assert.IsTrue(simulator.Log.ReplayCutoff);
            simulator.GamePaused = true;

            TriggerKey(viewer, UserCommand.ControlTrainBrakeIncrease, KeyEventType.KeyReleased);

            Assert.IsFalse(simulator.GamePaused, "The release handler must relinquish the recovery pause before recording the brake command.");
            Assert.IsEmpty(simulator.PendingReplayEntries);
            Assert.IsFalse(simulator.Log.ReplayActive);
            Assert.AreEqual(0f, simulator.PlayerLocomotive.TrainBrakeController.UpdateValue);
            Assert.IsInstanceOfType<ReplayEntry<TrainBrakeAdjustment>>(simulator.Log.ReplayHistory[^1]);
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
            Assert.HasCount(1, simulator.PendingReplayEntries);
            Assert.AreSame(suffix, simulator.PendingReplayEntries[0]);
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
            Assert.HasCount(1, simulator.PendingReplayEntries);
            Assert.AreSame(suffix, simulator.PendingReplayEntries[0]);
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
            Assert.HasCount(1, simulator.PendingReplayEntries);
            Assert.AreSame(suffix, simulator.PendingReplayEntries[0]);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task CompletedBrakeRecordIsInertAndReplayStartsTheNativeTargetRampAsync(bool increase)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CompletedBrakeRecordIsInertAndReplayStartsTheNativeTargetRampAsync), new object[] { increase }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            float initial = increase ? 0.2f : 0.8f;
            float target = increase ? 0.8f : 0.2f;
            locomotive.TrainBrakeController.SetValue(initial);
            double start = simulator.ClockTime - 3;
            simulator.Log.RecordCompletedTrainBrakeAdjustment(increase, target, start);
            ReplayEntry<TrainBrakeAdjustment> command = Assert.IsInstanceOfType<ReplayEntry<TrainBrakeAdjustment>>(simulator.Log.ReplayHistory[0]);

            Assert.AreEqual(initial, locomotive.TrainBrakeController.CurrentValue);
            Assert.AreEqual(0f, locomotive.TrainBrakeController.UpdateValue);
            Assert.AreEqual(start, command.ClockTime);
            Assert.HasCount(1, simulator.Log.ReplayHistory);
            ReplayEntry<TrainBrakeAdjustment> decoded = MemoryPackSerializer.Deserialize<ReplayEntry<TrainBrakeAdjustment>>(MemoryPackSerializer.Serialize(command));
            Assert.AreEqual(initial, locomotive.TrainBrakeController.CurrentValue, "Capturing and decoding must be inert.");
            Assert.AreEqual(target, decoded.Payload.Target);
            Assert.AreEqual(start, decoded.ClockTime);
            Assert.HasCount(1, simulator.Log.ReplayHistory);

            simulator.Log.ReplayHistory.Clear();
            simulator.PendingReplayEntries.Add(decoded);
            simulator.Log.BeginReplay(false, 0);
            simulator.Update(0, ReplayWaitMode.Accelerated);
            Assert.AreEqual(increase ? 1f : -1f, locomotive.TrainBrakeController.UpdateValue);
            simulator.Update(0.5);
            Assert.IsTrue(increase ? locomotive.TrainBrakeController.CurrentValue > initial : locomotive.TrainBrakeController.CurrentValue < initial);
            Assert.HasCount(1, simulator.Log.ReplayHistory, "Replay application must not register another command.");
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task SameFrameBrakeTapCapturesTheEffectiveStoppedNotchAsync(bool increase)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SameFrameBrakeTapCapturesTheEffectiveStoppedNotchAsync), new object[] { increase }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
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
            Assert.HasCount(1, simulator.Log.ReplayHistory);
            TrainBrakeAdjustment payload = Assert.IsInstanceOfType<ReplayEntry<TrainBrakeAdjustment>>(simulator.Log.ReplayHistory[0]).Payload;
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
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.TrainBrakeController.SetValue(0.1f);
            locomotive.SetTrainBrakeValue(value);
            float appliedValue = locomotive.TrainBrakeController.CurrentValue;
            float appliedIntermediate = locomotive.TrainBrakeController.IntermediateValue;
            Assert.AreEqual(Math.Clamp(value, 0, 1), appliedIntermediate, 1e-6f);
            Assert.HasCount(1, simulator.Log.ReplayHistory, "Even a changed input below the feedback threshold must be recorded.");
            ReplayEntry<TrainBrakeValue> command = Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(simulator.Log.ReplayHistory[0]);
            Assert.AreEqual(simulator.ClockTime, command.ClockTime);
            TrainBrakeValue payload = command.Payload;
            Assert.AreEqual(value, payload.Value);
            locomotive.SetTrainBrakeValue(value);
            Assert.HasCount(1, simulator.Log.ReplayHistory, "Unchanged direct inputs do not manufacture another operation.");

            locomotive.TrainBrakeController.SetValue(0.1f);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-native-replay-");
            try
            {
                string path = Path.Combine(directory.FullName, "brake" + FileNameExtensions.ReplayFile);
                await simulator.Log.CaptureReplaySave(path, simulator.ClockTime).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                await simulator.Log.LoadReplayHistoryAsync(path, simulator.ClockTime, TestContext.CancellationToken).ConfigureAwait(false);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
            ReplayEntry<TrainBrakeValue> decoded = Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(simulator.Log.ReplayHistory[0]);
            Assert.AreEqual(command.ClockTime, decoded.ClockTime);
            Assert.AreEqual(value, decoded.Payload.Value);
            Assert.AreEqual(0.1f, locomotive.TrainBrakeController.IntermediateValue, 1e-6f, "Loading must not apply the entry.");
            foreach (IReplayEntry entry in simulator.Log.ReplayHistory)
                simulator.PendingReplayEntries.Add(entry);
            simulator.Log.ReplayHistory.Clear();
            simulator.Log.BeginReplay(false, 0);
            ReplayUpdateResult result = simulator.Update(0, ReplayWaitMode.Accelerated);
            Assert.AreEqual(ReplayPlaybackState.Complete, result.Status);
            Assert.AreEqual(appliedValue, locomotive.TrainBrakeController.CurrentValue);
            Assert.AreEqual(appliedIntermediate, locomotive.TrainBrakeController.IntermediateValue);
            Assert.AreEqual(0f, locomotive.TrainBrakeController.UpdateValue);
            Assert.HasCount(2, simulator.Log.ReplayHistory, "Only the consumed entry and terminal marker enter replay history.");
            Assert.AreSame(decoded, simulator.Log.ReplayHistory[0]);
            Assert.IsInstanceOfType<ReplaySaveMarker>(simulator.Log.ReplayHistory[1]);
        }

        [TestMethod]
        public async Task CompletedLongBrakeHoldRetainsItsBackdatedStartAndDoesNotRestartAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CompletedLongBrakeHoldRetainsItsBackdatedStartAndDoesNotRestartAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            double start = simulator.ClockTime;
            simulator.PlayerLocomotive.StartTrainBrakeIncrease(null);
            for (int index = 0; index < 250; index++)
                simulator.Update(0.1);
            ReplaySaveMarker marker = new ReplaySaveMarker(simulator.ClockTime, "intervening-checkpoint");
            simulator.Log.ReplayHistory.Add(marker);
            simulator.PlayerLocomotive.StopTrainBrakeIncrease();
            ReplayEntry<TrainBrakeAdjustment> command = Assert.IsInstanceOfType<ReplayEntry<TrainBrakeAdjustment>>(simulator.Log.ReplayHistory[^1]);
            Assert.AreEqual(start, command.ClockTime);
            Assert.IsGreaterThan(command.ClockTime + 10, marker.ClockTime);
            Assert.AreEqual(0f, simulator.PlayerLocomotive.TrainBrakeController.UpdateValue);
            float stopped = simulator.PlayerLocomotive.TrainBrakeController.CurrentValue;
            simulator.Update(0.5);
            Assert.AreEqual(stopped, simulator.PlayerLocomotive.TrainBrakeController.CurrentValue);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ImmediateRefillPressAndHeadlessReplayTargetTheRecordedConsistAsync(bool changedConsist)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ImmediateRefillPressAndHeadlessReplayTargetTheRecordedConsistAsync), new object[] { changedConsist }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out Viewer viewer);
            MSTSDieselLocomotive locomotive = (MSTSDieselLocomotive)simulator.PlayerLocomotive;
            MSTSDieselLocomotive trailingLocomotive = new(locomotive.WagFilePath);
            typeof(TrainCar).GetProperty(nameof(TrainCar.Train)).SetValue(trailingLocomotive, locomotive.Train);
            typeof(TrainCar).GetProperty(nameof(TrainCar.CarID)).SetValue(trailingLocomotive, "refill trailing unit");
            locomotive.Train.Cars.Add(trailingLocomotive);
            locomotiveViewer.RegisterUserCommandHandling();
            locomotive.FuelController.SetValue(0.2f);
            trailingLocomotive.FuelController.SetValue(0.3f);
            TriggerKey(viewer, UserCommand.ControlImmediateRefill, KeyEventType.KeyPressed);
            Assert.AreEqual(1f, locomotive.FuelController.CurrentValue);
            Assert.AreEqual(1f, trailingLocomotive.FuelController.CurrentValue);
            Assert.HasCount(1, simulator.Log.ReplayHistory);
            ReplayEntry<RefillRequest> refill = Assert.IsInstanceOfType<ReplayEntry<RefillRequest>>(simulator.Log.ReplayHistory[0]);
            Assert.AreEqual(simulator.ClockTime, refill.ClockTime);
            Assert.IsNull(refill.Payload.Pressed);

            locomotive.FuelController.SetValue(0.4f);
            trailingLocomotive.FuelController.SetValue(0.5f);
            TriggerKey(viewer, UserCommand.ControlImmediateRefill, KeyEventType.KeyReleased);
            Assert.AreEqual(0.4f, locomotive.FuelController.CurrentValue);
            Assert.AreEqual(0.5f, trailingLocomotive.FuelController.CurrentValue);
            Assert.HasCount(1, simulator.Log.ReplayHistory);
            locomotiveViewer.UnregisterUserCommandHandling();

            if (changedConsist)
                typeof(TrainCar).GetProperty(nameof(TrainCar.CarID)).SetValue(trailingLocomotive, "different");
            simulator.Log.ReplayHistory.Clear();
            simulator.PendingReplayEntries.Add(refill);
            simulator.Log.BeginReplay(false, 0);
            if (changedConsist)
            {
                Assert.ThrowsExactly<InvalidDataException>(() => simulator.Update(0, ReplayWaitMode.Accelerated));
                Assert.AreEqual(ReplayPlaybackState.Failed, simulator.Log.Status);
                Assert.AreEqual(0.4f, locomotive.FuelController.CurrentValue);
                Assert.AreEqual(0.5f, trailingLocomotive.FuelController.CurrentValue);
            }
            else
            {
                simulator.Update(0, ReplayWaitMode.Accelerated);
                Assert.AreEqual(ReplayPlaybackState.Complete, simulator.Log.Status);
                Assert.AreEqual(1f, locomotive.FuelController.CurrentValue);
                Assert.AreEqual(1f, trailingLocomotive.FuelController.CurrentValue);
            }
        }

        [TestMethod]
        public async Task ImmediateDieselRefillReplaysFromOriginAndSuccessorAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ImmediateDieselRefillReplaysFromOriginAndSuccessorAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-refill-journal-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, directory.FullName).ConfigureAwait(false);
                MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(live, out Viewer viewer);
                locomotiveViewer.RegisterUserCommandHandling();
                MSTSDieselLocomotive diesel = (MSTSDieselLocomotive)live.PlayerLocomotive;
                diesel.FuelController.SetValue(0.25f);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Update(0.125);
                FieldInfo pendingFuel = typeof(MSTSDieselLocomotive).GetField("partialFuelConsumption", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsGreaterThan(0f, (float)pendingFuel.GetValue(diesel));
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                Guid before = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(before));
                float partialFuel = diesel.FuelController.CurrentValue;
                Assert.IsLessThan(1f, partialFuel);
                TriggerKey(viewer, UserCommand.ControlImmediateRefill, KeyEventType.KeyPressed);
                Assert.AreEqual(1f, diesel.FuelController.CurrentValue);
                Assert.AreEqual(1f, diesel.WaterController.CurrentValue);
                Guid after = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(after));
                for (int step = 0; step < 400 && diesel.FuelController.CurrentValue == 1f; step++)
                    live.Update(1);
                float fuelAfterDebit = diesel.FuelController.CurrentValue;
                Assert.IsLessThan(1f, fuelAfterDebit);
                Guid afterDebit = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(afterDebit));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                for (int segment = 1; segment <= 2; segment++)
                {
                    Assert.AreEqual(partialFuel, (await ReplayAsync(before, segment).ConfigureAwait(false)).FuelController.CurrentValue, 0.00001f);
                    MSTSDieselLocomotive replay = await ReplayAsync(after, segment).ConfigureAwait(false);
                    Assert.AreEqual(1f, replay.FuelController.CurrentValue);
                    Assert.AreEqual(1f, replay.WaterController.CurrentValue);
                    Assert.AreEqual(fuelAfterDebit, (await ReplayAsync(afterDebit, segment).ConfigureAwait(false)).FuelController.CurrentValue);
                }

                async Task<MSTSDieselLocomotive> ReplayAsync(Guid marker, int segment)
                {
                    Simulation playback = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, null, segment, (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(playback, token).ConfigureAwait(false);
                    return (MSTSDieselLocomotive)playback.PlayerLocomotive;
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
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
            WagonAndMatchingPickup match = new WagonAndMatchingPickup { Wagon = locomotive, Pickup = pickup };
            typeof(MSTSLocomotiveViewer).GetField("MatchedWagonAndPickup", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(locomotiveViewer, match);
            locomotiveViewer.StopRefillingOrUnloading();
            locomotiveViewer.StopRefillingOrUnloading();
            Assert.AreEqual(container ? 1f : 0f, locomotive.FuelController.UpdateValue);
            Assert.IsEmpty(simulator.Log.ReplayHistory);
            if (!container)
            {
                Assert.IsNull(typeof(MSTSLocomotiveViewer).GetField("MatchedWagonAndPickup", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(locomotiveViewer));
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
            Assert.IsEmpty(simulator.Log.ReplayHistory);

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

            locomotiveViewer.StartRefilling(PickupType.FuelDiesel, 0.5f);
            Assert.ThrowsExactly<NotSupportedException>(() => simulator.Log.CaptureReplaySave("unidentified" + FileNameExtensions.ReplayFile, simulator.ClockTime));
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
            typeof(Viewer).GetField("<UserSettings>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(viewer, simulator.UserSettings);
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
            simulator.PendingReplayEntries.Add(suffix);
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

        private Task<Simulation> CreateExploreAsync() => CreateExploreAsync(false);

        private Task<Simulation> CreateExploreActivityAsync() =>
            CreateExploreAsync(false, false, false, Path.Combine(Environment.CurrentDirectory, "TestResults", "NativeContent"), TractionSwitchDevice.None, false, false, 3, null, string.Empty, string.Empty, true);

        private Task<Simulation> CreateExploreAsync(bool fitEngineBrake) => CreateExploreAsync(fitEngineBrake, false, false, Path.Combine(Environment.CurrentDirectory, "TestResults", "NativeContent"));

        private Task<Simulation> CreateExploreAsync(bool fitEngineBrake, bool manualMasterKey, bool fitVacuumExhauster, string contentBaseRoot) =>
            CreateExploreAsync(fitEngineBrake, manualMasterKey, fitVacuumExhauster, contentBaseRoot, TractionSwitchDevice.None);

        private Task<Simulation> CreateExploreAsync(bool fitEngineBrake, bool manualMasterKey, bool fitVacuumExhauster, string contentBaseRoot, TractionSwitchDevice tractionDevice) =>
            CreateExploreAsync(fitEngineBrake, manualMasterKey, fitVacuumExhauster, contentBaseRoot, tractionDevice, false);

        private Task<Simulation> CreateExploreAsync(bool fitEngineBrake, bool manualMasterKey, bool fitVacuumExhauster, string contentBaseRoot, TractionSwitchDevice tractionDevice, bool fitPlayerPowerControls) =>
            CreateExploreAsync(fitEngineBrake, manualMasterKey, fitVacuumExhauster, contentBaseRoot, tractionDevice, fitPlayerPowerControls, false);

        private Task<Simulation> CreateExploreAsync(bool fitEngineBrake, bool manualMasterKey, bool fitVacuumExhauster, string contentBaseRoot, TractionSwitchDevice tractionDevice, bool fitPlayerPowerControls, bool fitVigilance) =>
            CreateExploreAsync(fitEngineBrake, manualMasterKey, fitVacuumExhauster, contentBaseRoot, tractionDevice, fitPlayerPowerControls, fitVigilance, 3);

        private Task<Simulation> CreateExploreAsync(bool fitEngineBrake, bool manualMasterKey, bool fitVacuumExhauster, string contentBaseRoot, TractionSwitchDevice tractionDevice, bool fitPlayerPowerControls, bool fitVigilance, int auxiliaryPowerDelaySeconds) =>
            CreateExploreAsync(fitEngineBrake, manualMasterKey, fitVacuumExhauster, contentBaseRoot, tractionDevice, fitPlayerPowerControls, fitVigilance, auxiliaryPowerDelaySeconds, null);

        private Task<Simulation> CreateExploreAsync(bool fitEngineBrake, bool manualMasterKey, bool fitVacuumExhauster, string contentBaseRoot, TractionSwitchDevice tractionDevice, bool fitPlayerPowerControls, bool fitVigilance, int auxiliaryPowerDelaySeconds, string profileName) =>
            CreateExploreAsync(fitEngineBrake, manualMasterKey, fitVacuumExhauster, contentBaseRoot, tractionDevice, fitPlayerPowerControls, fitVigilance, auxiliaryPowerDelaySeconds, profileName, string.Empty);

        private Task<Simulation> CreateExploreAsync(bool fitEngineBrake, bool manualMasterKey, bool fitVacuumExhauster, string contentBaseRoot, TractionSwitchDevice tractionDevice, bool fitPlayerPowerControls, bool fitVigilance, int auxiliaryPowerDelaySeconds, string profileName, string wagonDefinition) =>
            CreateExploreAsync(fitEngineBrake, manualMasterKey, fitVacuumExhauster, contentBaseRoot, tractionDevice, fitPlayerPowerControls, fitVigilance, auxiliaryPowerDelaySeconds, profileName, wagonDefinition, string.Empty);

        private Task<Simulation> CreateExploreAsync(bool fitEngineBrake, bool manualMasterKey, bool fitVacuumExhauster, string contentBaseRoot, TractionSwitchDevice tractionDevice, bool fitPlayerPowerControls, bool fitVigilance, int auxiliaryPowerDelaySeconds, string profileName, string wagonDefinition, string engineDefinition) =>
            CreateExploreAsync(fitEngineBrake, manualMasterKey, fitVacuumExhauster, contentBaseRoot, tractionDevice, fitPlayerPowerControls, fitVigilance,
                auxiliaryPowerDelaySeconds, profileName, wagonDefinition, engineDefinition, false);

        private async Task<Simulation> CreateExploreAsync(bool fitEngineBrake, bool manualMasterKey, bool fitVacuumExhauster, string contentBaseRoot, TractionSwitchDevice tractionDevice, bool fitPlayerPowerControls, bool fitVigilance, int auxiliaryPowerDelaySeconds, string profileName, string wagonDefinition, string engineDefinition, bool exploreActivity)
        {
            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext, contentBaseRoot);
            string engineFile = Path.Combine(fixture.ContentRoot, "Trains", "Trainset", "BridgeEngine", "BridgeEngine.eng");
            string engineText = await File.ReadAllTextAsync(engineFile, TestContext.CancellationToken).ConfigureAwait(false);
            engineText = engineText.Replace("MaxBrakeForce ( 40kN )", $"MaxBrakeForce ( 40kN ) {wagonDefinition}", StringComparison.Ordinal);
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
            string powerControls = fitPlayerPowerControls ? FormattableString.Invariant($"""
                ORTSBattery ( Mode ( PushButtons ) Delay ( 2s ) )
                ORTSElectricTrainSupply ( Mode ( Switch ) )
                ORTSAuxPowerOnDelay ( {auxiliaryPowerDelaySeconds}s )
                """) : string.Empty;
            string vacuumExhauster = fitVacuumExhauster ? "ORTSFastVacuumExhauster ( )" : string.Empty;
            string vigilance = fitVigilance ? """
                VigilanceMonitor ( MonitoringDeviceAlarmTimeLimit ( 2s ) MonitoringDeviceMonitorTimeLimit ( 5s )
                    MonitoringDevicePenaltyTimeLimit ( 4s ) MonitoringDeviceAppliesEmergencyBrake ( 1 )
                    MonitoringDeviceResetOnZeroSpeed ( 0 ) MonitoringDeviceResetOnDirectionNeutral ( 0 )
                    MonitoringDeviceResetOnResetButton ( 1 ) )
                """ : string.Empty;
            await File.WriteAllTextAsync(engineFile, engineText.Replace("MaxDieselLevel ( 100l )", $$"""
                MaxDieselLevel ( 100l )
                {{tractionSwitch}}
                {{masterKey}}
                {{powerControls}}
                {{vigilance}}
                {{engineDefinition}}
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
            Simulation simulator = await fixture.CreateSimulator(fixture.Track, false, profileName, TestContext.CancellationToken).ConfigureAwait(false);
            PathModel path = await fixture.GenerateSelectedPath(4, TestContext.CancellationToken).ConfigureAwait(false);
            if (exploreActivity)
                simulator.SetExploreThroughActivity(path, fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            else
                simulator.SetExplore(path, fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(TestContext.CancellationToken);
            simulator.GamePaused = false;
            return simulator;
        }

    }
}