using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public void CruiseSnapshotReadsLegacyActiveBrakeWithoutPressingPreset()
        {
            // Pre-preset snapshot: 14 sequential members, then their byte lengths and values.
            byte[] header = [14, 4, 1, 1, 1, 8, 4, 4, 4, 1, 4, 4, 4, 4, 1];
            byte[] legacy = new byte[60];
            header.CopyTo(legacy, 0);
            legacy[^1] = 1;

            CruiseControlSaveState restored = MemoryPackSerializer.Deserialize<CruiseControlSaveState>(legacy);
            Assert.IsTrue(restored.TrainBrakeActive);
            Assert.IsFalse(restored.SelectedSpeedPresetPressed);
            Assert.IsFalse(restored.ForceControlInitialized);
        }

        [TestMethod]
        public async Task DirectCruiseReplaysPresetEdgesAxlesAndSpeedResetAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(DirectCruiseReplaysPresetEdgesAxlesAndSpeedResetAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-direct-cruise-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(false, false, false, false, """

                    ORTSCruiseControl ( MaxForcePercentUnits ( 1 ) )
                    """, string.Empty, token).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                locomotive.CruiseControl.SpeedRegulatorMode = SpeedRegulatorMode.Auto;
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                int beforeApplies = 0;
                int originalAxles = (await locomotive.CruiseControl.Snapshot().ConfigureAwait(false)).AxleNumber;

                Apply(DirectCruiseAction.SetSpeed, 0);
                Apply(DirectCruiseAction.ReleaseSpeedPreset, null);
                Assert.AreEqual(0, beforeApplies);
                Apply(DirectCruiseAction.IncreaseAxles, null);
                Apply(DirectCruiseAction.PressSpeedPreset, 36);
                Assert.AreEqual(10f, locomotive.CruiseControl.SelectedSpeedMpS);
                Assert.IsTrue(locomotive.CruiseControl.SelectedSpeedPressed);
                Guid pressed = Mark();
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                Apply(DirectCruiseAction.ReleaseSpeedPreset, null);
                Guid released = Mark();
                Apply(DirectCruiseAction.SetSpeed, 0);
                Apply(DirectCruiseAction.DecreaseAxles, null);
                live.Update(0.125);
                Guid reset = Mark();
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Simulation pressedReplay = await Replay(pressed, 1).ConfigureAwait(false);
                Assert.IsTrue(pressedReplay.PlayerLocomotive.CruiseControl.SelectedSpeedPressed);
                Assert.AreEqual(originalAxles + 1, (await pressedReplay.PlayerLocomotive.CruiseControl.Snapshot().ConfigureAwait(false)).AxleNumber);
                Assert.AreEqual(10f, pressedReplay.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.IsFalse(pressedReplay.Log.SetDirectCruiseInput(pressedReplay.PlayerLocomotive, DirectCruiseAction.PressSpeedPreset, 36,
                    () => Assert.Fail("An identical live preset press must not claim replay input.")));
                pressedReplay.Log.TakeOverReplay();
                Assert.IsFalse(pressedReplay.PlayerLocomotive.CruiseControl.SelectedSpeedPressed);
                Assert.AreEqual(10f, pressedReplay.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);

                Simulation releasedReplay = await Replay(released, 2).ConfigureAwait(false);
                Assert.AreEqual(pressedReplay.ClockTime, releasedReplay.ClockTime);
                Assert.IsFalse(releasedReplay.PlayerLocomotive.CruiseControl.SelectedSpeedPressed);
                Assert.AreEqual(10f, releasedReplay.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Simulation resetReplay = await Replay(reset, 2).ConfigureAwait(false);
                Assert.AreEqual(0f, resetReplay.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.AreEqual(Math.Max(originalAxles, 1), (await resetReplay.PlayerLocomotive.CruiseControl.Snapshot().ConfigureAwait(false)).AxleNumber);
                Assert.AreEqual(locomotive.ThrottlePercent, resetReplay.PlayerLocomotive.ThrottlePercent);

                void Apply(DirectCruiseAction action, float? speed) => live.Log.SetDirectCruiseInput(locomotive, action, speed, () => beforeApplies++);

                Guid Mark()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                async Task<Simulation> Replay(Guid marker, int startSegment)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, sessionId, startSegment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    return replay;
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }
    }
}