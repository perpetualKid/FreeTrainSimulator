using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Imported.State;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Physics;
using Orts.Simulation.Signalling;
using Orts.Simulation.Track;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow("TrainBrake")]
        [DataRow("Throttle")]
        [DataRow("EngineBrake")]
        public async Task ManagedCommandJournalStartsPausedAndPreservesOnlyValidBoundariesAsync(string control)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ManagedCommandJournalStartsPausedAndPreservesOnlyValidBoundariesAsync), [control], TestContext).ConfigureAwait(false))
                return;

            bool unsupportedInput = control != "TrainBrake";
            string path = $"managed-brake-{Guid.NewGuid():N}.bin";
            try
            {
                Simulation live = await CreateExploreAsync(control == "EngineBrake").ConfigureAwait(false);
                Guid baseline = Guid.NewGuid();
                live.GamePaused = true;
                CommandJournalRecording recording = await live.Log.StartCommandJournalRecordingAsync(path, Guid.NewGuid(), baseline, TestContext.CancellationToken).ConfigureAwait(false);
                Task<CommandJournalDrainResult> stop;
                try
                {
                    live.Update(0);
                    live.GamePaused = false;
                    live.PlayerLocomotive.SetTrainBrakeValue(0.35f);
                    if (control == "Throttle")
                        live.PlayerLocomotive.SetThrottlePercentWithSound(25);
                    if (control == "EngineBrake")
                    {
                        Assert.IsNotNull(live.PlayerLocomotive.EngineBrakeController);
                        float before = live.PlayerLocomotive.EngineBrakeController.CurrentValue;
                        live.PlayerLocomotive.SetEngineBrakePercent(100);
                        Assert.IsGreaterThan(before, live.PlayerLocomotive.EngineBrakeController.CurrentValue);
                    }
                    live.Update(0.125);
                    Assert.AreEqual(unsupportedInput, recording.RecordingFailed);
                }
                finally
                {
                    stop = recording.StopAsync();
                    await stop.ConfigureAwait(false);
                }

                CommandJournalDrainResult result = await stop.ConfigureAwait(false);
                Assert.AreEqual(!unsupportedInput, result.CompletedCleanly);
                Assert.AreEqual(unsupportedInput ? 1 : 0, result.UnacknowledgedInputCount);
                Assert.IsFalse(File.Exists(Path.ChangeExtension(path, ".recovery")));

                if (unsupportedInput)
                {
                    string nextPath = Path.ChangeExtension(path, ".next");
                    try
                    {
                        CommandJournalRecording next = await live.Log.StartCommandJournalRecordingAsync(nextPath, Guid.NewGuid(), Guid.NewGuid(), TestContext.CancellationToken).ConfigureAwait(false);
                        try
                        {
                            Assert.AreSame(stop, recording.StopAsync());
                            Assert.IsTrue(recording.RecordingFailed);
                            Assert.IsFalse(next.RecordingFailed);
                            Assert.ThrowsExactly<IOException>(() => File.OpenRead(nextPath).Dispose(), "The newer recording still owns its file exclusively.");
                        }
                        finally
                        {
                            Assert.IsTrue((await next.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                        }
                    }
                    finally
                    {
                        File.Delete(nextPath);
                    }
                }

                Simulation replay = await CreateExploreAsync().ConfigureAwait(false);
                Assert.IsFalse(await JournalOperation<Func<string, Guid, CancellationToken, Task<bool>>>(replay.Log, "LoadBrakeJournalAsync")(path, baseline, TestContext.CancellationToken).ConfigureAwait(false));
                if (!unsupportedInput)
                {
                    Assert.IsTrue(JournalOperation<Func<bool>>(replay.Log, "BeginNextBrakeJournalBatch")());
                    replay.Update(0.125);
                    TrainBrakeCaptureState capture = await CaptureBrakeAsync(replay.PlayerLocomotive).ConfigureAwait(false);
                    Assert.AreEqual(0.35f, capture.Current.Motion.CurrentValue, 0.001f);
                    Assert.IsFalse(JournalOperation<Func<bool>>(replay.Log, "BeginNextBrakeJournalBatch")());
                }
                else
                {
                    using (FileStream stream = File.OpenRead(path))
                    {
                        Assert.IsGreaterThan(0L, stream.Length, "Invalidation preserves the prior durable journal header.");
                    }
                    Assert.ThrowsExactly<InvalidOperationException>(() => JournalOperation<Func<bool>>(replay.Log, "BeginNextBrakeJournalBatch")());
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ManagedCommandJournalInvalidatesOnlyAcceptedSignalRequestsAsync(bool reset)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ManagedCommandJournalInvalidatesOnlyAcceptedSignalRequestsAsync), [reset], TestContext).ConfigureAwait(false))
                return;

            string path = $"managed-brake-{Guid.NewGuid():N}.bin";
            try
            {
                Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
                Train train = simulator.PlayerLocomotive.Train;
                simulator.Update(0.05);
                CommandJournalRecording recording = await simulator.Log.StartCommandJournalRecordingAsync(path, Guid.NewGuid(), Guid.NewGuid(), TestContext.CancellationToken).ConfigureAwait(false);
                try
                {
                    train.RequestSignalPermission(Direction.Forward);
                    train.RequestResetSignal(Direction.Forward);
                    Assert.IsFalse(recording.RecordingFailed, "The synthetic route has no signal; neither request was accepted.");

                    TrackCircuitPartialPathRoute route = train.ValidRoutes[Direction.Forward];
                    int routeCount = route.Count;
                    SignalPermission initial = reset ? SignalPermission.Granted : SignalPermission.Denied;
                    Signal signal = new Signal(simulator.SignalEnvironment.Signals.Count, SignalCategory.Signal, train.FrontTrackTraveller) { OverridePermission = initial };
                    simulator.SignalEnvironment.Signals.Add(signal);
                    typeof(Signal).GetProperty(nameof(Signal.TrackCircuitNextIndex)).SetValue(signal, route[^1].TrackCircuitSection.Index);
                    EnumArray<Signal, Direction> signals = (EnumArray<Signal, Direction>)typeof(Train).GetProperty("NextSignalObjects", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(train);
                    signals[Direction.Forward] = signal;

                    void BeforeMutation()
                    {
                        Assert.IsTrue(recording.RecordingFailed);
                        Assert.AreEqual(initial, signal.OverridePermission);
                        Assert.HasCount(routeCount, route);
                    }

                    using (StringWriter trace = new StringWriter())
                    {
                        using (TextWriterTraceListener listener = new TextWriterTraceListener(trace))
                        {
                            Trace.Listeners.Add(listener);
                            try
                            {
                                if (reset)
                                    train.RequestResetSignal(Direction.Forward, BeforeMutation);
                                else
                                {
                                    SetRequestControlMode(train, TrainControlMode.AutoNode);
                                    train.RequestSignalPermission(Direction.Forward, BeforeMutation);
                                }
                                string command = reset ? nameof(Train.RequestResetSignal) : nameof(Train.RequestSignalPermission);
                                Assert.Contains($"reason=UnsupportedCommand; command={command} (Forward);", trace.ToString());
                            }
                            finally
                            {
                                Trace.Listeners.Remove(listener);
                            }
                        }

                        Assert.AreEqual(reset ? SignalPermission.Denied : SignalPermission.Requested, signal.OverridePermission);
                        Assert.HasCount(reset ? routeCount - 1 : routeCount, route);
                    }
                }
                finally
                {
                    await recording.StopAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

    }
}