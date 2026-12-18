using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks.SubSystems;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(12)]
        [DataRow(150)]
        public async Task EndOfTrainMountJournalReplaysTheExactTailAndDisplayIdAsync(int stockNameLength)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(EndOfTrainMountJournalReplaysTheExactTailAndDisplayIdAsync), [stockNameLength], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = CreateEndOfTrainReplayDirectory();
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateEndOfTrainExploreAsync(directory.FullName, new string('E', stockNameLength), token).ConfigureAwait(false);
                Train train = live.OriginalPlayerTrain;
                string stockPath = train.EndOfTrainDevice.WagFilePath;
                double startClock = live.ClockTime;
                Guid sessionId = Guid.NewGuid();
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
                (string JournalPath, string BaselinePath) tip = RetainedPair(directory.FullName, "tip");
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                Assert.IsFalse(live.Log.RequestEndOfTrainMount(true, stockPath));
                Assert.IsTrue(live.Log.RequestEndOfTrainMount(false, stockPath));
                Guid removed = CaptureMarker();
                Assert.IsTrue(live.Log.RequestEndOfTrainMount(true, stockPath));
                int deviceId = train.EndOfTrainDevice.ID;
                Guid mounted = CaptureMarker();
                Assert.AreEqual(startClock, live.ClockTime);
                (WorldLocation Front, WorldLocation Rear, float Length) mountedGeometry = (train.FrontLocation, train.RearLocation, train.Length);
                float mountedSlack = train.Cars[0].CouplerSlackM;
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, tip.JournalPath, tip.BaselinePath, token).ConfigureAwait(false);

                live.Log.RequestEndOfTrainControl(EndOfTrainControl.CommTest, static () => { });
                live.Update(0.125);
                Guid later = CaptureMarker();
                double laterClock = live.ClockTime;
                float pipePressure = train.EndOfTrainDevice.BrakeSystem.BrakeLine1PressurePSI;
                (WorldLocation Front, WorldLocation Rear, float Length) laterGeometry = (train.FrontLocation, train.RearLocation, train.Length);
                float laterSlack = train.Cars[0].CouplerSlackM;
                float leadSpeed = train.Cars[0].SpeedMpS;
                float tailSpeed = train.Cars[1].SpeedMpS;
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Simulation removedReplay = await StageAsync(removed, 1).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(removedReplay, token).ConfigureAwait(false);
                Assert.AreEqual(startClock, removedReplay.ClockTime);
                Assert.HasCount(1, removedReplay.OriginalPlayerTrain.Cars);
                Assert.IsNull(removedReplay.OriginalPlayerTrain.EndOfTrainDevice);

                Simulation mountedReplay = await StageAsync(mounted, 1).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(mountedReplay, token).ConfigureAwait(false);
                Assert.AreEqual(startClock, mountedReplay.ClockTime);
                AssertDevice(mountedReplay.OriginalPlayerTrain, EndOfTrainState.Disarmed);
                AssertGeometry(mountedReplay.OriginalPlayerTrain, mountedGeometry);

                foreach (int start in new[] { 1, 2 })
                {
                    Simulation laterReplay = await StageAsync(later, start).ConfigureAwait(false);
                    Train restored = laterReplay.OriginalPlayerTrain;
                    if (start == 2)
                    {
                        AssertDevice(restored, EndOfTrainState.Disarmed);
                        AssertGeometry(restored, mountedGeometry);
                        Assert.AreEqual(mountedSlack, restored.Cars[0].CouplerSlackM, 0.0001f);
                    }
                    await CommandJournalRecovery.AdvanceToMarkerAsync(laterReplay, token).ConfigureAwait(false);
                    Assert.AreEqual(laterClock, laterReplay.ClockTime);
                    AssertDevice(restored, EndOfTrainState.CommTestOn);
                    AssertGeometry(restored, laterGeometry);
                    Assert.AreEqual(laterSlack, restored.Cars[0].CouplerSlackM, 0.0001f);
                    Assert.AreEqual(pipePressure, restored.EndOfTrainDevice.BrakeSystem.BrakeLine1PressurePSI, 0.001f);
                    Assert.AreEqual(leadSpeed, restored.Cars[0].SpeedMpS, 0.0001f);
                    Assert.AreEqual(tailSpeed, restored.Cars[1].SpeedMpS, 0.0001f);
                }

                Simulation changedStockReplay = await StageAsync(mounted, 1).ConfigureAwait(false);
                await File.AppendAllTextAsync(stockPath, Environment.NewLine, token).ConfigureAwait(false);
                InvalidDataException changedStock = await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await CommandJournalRecovery.AdvanceToMarkerAsync(changedStockReplay, token).ConfigureAwait(false)).ConfigureAwait(false);
                Assert.Contains("stock definition has changed", changedStock.Message);
                Assert.IsNull(changedStockReplay.OriginalPlayerTrain.EndOfTrainDevice);

                Simulation missingStockReplay = await StageAsync(mounted, 1).ConfigureAwait(false);
                File.Move(stockPath, Path.ChangeExtension(stockPath, ".missing"));
                InvalidDataException missingStock = await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await CommandJournalRecovery.AdvanceToMarkerAsync(missingStockReplay, token).ConfigureAwait(false)).ConfigureAwait(false);
                Assert.Contains("stock recorded by the journal is missing", missingStock.Message);
                Assert.HasCount(1, missingStockReplay.OriginalPlayerTrain.Cars);
                Assert.IsNull(missingStockReplay.OriginalPlayerTrain.EndOfTrainDevice);

                Guid CaptureMarker()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                Task<Simulation> StageAsync(Guid marker, int start) => CommandLog.ReplayCommandJournalToMarkerAsync([root, tip], marker, sessionId, start,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token);

                void AssertDevice(Train candidate, EndOfTrainState state)
                {
                    Assert.HasCount(2, candidate.Cars);
                    EndOfTrainDevice device = candidate.EndOfTrainDevice;
                    Assert.AreSame(device, candidate.Cars[^1]);
                    Assert.AreSame(candidate, device.Train);
                    Assert.AreEqual(deviceId, device.ID);
                    Assert.AreEqual(state, device.State);
                    Assert.AreEqual(stockPath, device.WagFilePath, ignoreCase: true);
                    Assert.IsFalse(device.Flipped);
                }

                static void AssertGeometry(Train candidate, (WorldLocation Front, WorldLocation Rear, float Length) expected)
                {
                    Assert.AreEqual(0f, WorldLocation.GetDistanceVector(expected.Front, candidate.FrontLocation).Length(), 0.001f, "Lead position");
                    Assert.AreEqual(0f, WorldLocation.GetDistanceVector(expected.Rear, candidate.RearLocation).Length(), 0.001f, "Rear position");
                    Assert.AreEqual(expected.Length, candidate.Length, 0.001f, "Consist length");
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }
    }
}