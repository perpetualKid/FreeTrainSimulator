using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Imported.ImportHandler;
using FreeTrainSimulator.Models.Recovery;
using global::FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Online.Operations;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Processes;
using Orts.ActivityRunner.Viewer3D;
using Orts.Simulation;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task ExploreJournalReplaysHeldBrakeButtonsAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreJournalReplaysHeldBrakeButtonsAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-brake-buttons-journal-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) next = RetainedPair(directory.FullName, "next");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(true, false, false, Path.Combine(directory.FullName, "Content")).ConfigureAwait(false);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Log.SetCabButton(CabButton.BailOff, true, CabButtonSource.DrivingCommand, static () => { });
                live.Log.SetCabButton(CabButton.BailOff, true, CabButtonSource.RailDriver, static () => { });
                live.Log.SetCabButton(CabButton.BailOff, false, CabButtonSource.DrivingCommand, static () => { });
                live.Log.SetCabButton(CabButton.QuickRelease, true, CabButtonSource.Cab, static () => { });
                live.Log.SetCabButton(CabButton.Overcharge, true, CabButtonSource.Cab, static () => { });
                live.Update(0.125);
                AssertButtons(live.PlayerLocomotive, true);
                Guid held = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(held));
                float heldPipePressure = live.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI;
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(
                    recording, next.JournalPath, next.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);

                live.Log.SetCabButton(CabButton.BailOff, false, CabButtonSource.RailDriver, static () => { });
                live.Log.SetCabButton(CabButton.QuickRelease, false, CabButtonSource.Cab, static () => { });
                live.Log.SetCabButton(CabButton.Overcharge, false, CabButtonSource.Cab, static () => { });
                Guid released = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(released));
                AssertButtons(live.PlayerLocomotive, false);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Simulation heldReplay = await ReplayAsync(held).ConfigureAwait(false);
                AssertButtons(heldReplay.PlayerLocomotive, true);
                Assert.AreEqual(heldPipePressure, heldReplay.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI, 0.001f);
                heldReplay.Log.TakeOverReplay();
                AssertButtons(heldReplay.PlayerLocomotive, false);
                Simulation releasedReplay = await ReplayAsync(released).ConfigureAwait(false);
                Assert.AreEqual(heldReplay.ClockTime, releasedReplay.ClockTime);
                AssertButtons(releasedReplay.PlayerLocomotive, false);

                async Task<Simulation> ReplayAsync(Guid marker)
                {
                    Simulation replayed = await CommandLog.ReplayCommandJournalToMarkerAsync([root], marker,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replayed, token).ConfigureAwait(false);
                    return replayed;
                }

                static void AssertButtons(MSTSLocomotive locomotive, bool held)
                {
                    Assert.AreEqual(held, locomotive.BailOff);
                    Assert.AreEqual(held, locomotive.TrainBrakeController.QuickReleaseButtonPressed);
                    Assert.AreEqual(held, locomotive.TrainBrakeController.OverchargeButtonPressed);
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
        public async Task ExploreJournalReplaysDelayedBatteryAndElectricTrainSupplyAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreJournalReplaysDelayedBatteryAndElectricTrainSupplyAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-power-journal-");
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "power");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            Dictionary<Guid, (bool BatteryOn, bool CloseHeld, bool EtsRequested, bool EtsOn, bool AuxOn, PowerSupplyState Delivered)> measurements = [];
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, Path.Combine(directory.FullName, "Content"),
                    TractionSwitchDevice.None, true, false, 0).ConfigureAwait(false);
                ILocomotivePowerSupply supply = live.PlayerLocomotive.LocomotivePowerSupply;
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);

                live.Log.SetCabPlayerPower(PlayerPowerAction.SwitchOnElectricTrainSupply, static () => { });
                Assert.IsTrue(supply.ElectricTrainSupplySwitch.CommandSwitch);
                Assert.IsFalse(supply.ElectricTrainSupplySwitch.On);
                Guid requested = Capture();
                live.Log.SetCabPlayerPower(PlayerPowerAction.PressBatteryClose, static () => { });
                live.Update(0);
                live.Update(0.5);
                live.Log.SetCabPlayerPower(PlayerPowerAction.ReleaseBatteryClose, static () => { });
                live.Update(0);
                live.Update(2);
                Assert.IsFalse(supply.BatterySwitch.On);
                Assert.IsTrue(supply.AuxiliaryPowerSupplyOn);
                Assert.IsTrue(supply.ElectricTrainSupplySwitch.On);
                Assert.AreEqual(PowerSupplyState.PowerOn, supply.ElectricTrainSupplyState);
                Guid cancelled = Capture();

                live.Log.SetKeyboardPlayerPower(PlayerPowerAction.PressBatteryClose, static () => { });
                live.Update(0);
                live.Update(0.75);
                Assert.IsTrue(supply.BatterySwitch.CommandButtonOn);
                Assert.IsFalse(supply.BatterySwitch.On);
                Guid waiting = Capture();
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(
                    recording, successor.JournalPath, successor.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                live.Update(1.25);
                Assert.IsTrue(supply.BatterySwitch.On);
                double releaseClock = live.ClockTime;
                Guid energized = Capture();
                live.Log.SetKeyboardPlayerPower(PlayerPowerAction.ReleaseBatteryClose, static () => { });
                Assert.IsFalse(supply.BatterySwitch.CommandButtonOn);
                live.Log.SetCabPlayerPower(PlayerPowerAction.SwitchOffElectricTrainSupply, static () => { });
                Guid offRequested = Capture();
                live.Update(0);
                Assert.IsFalse(supply.ElectricTrainSupplySwitch.On);
                Assert.AreEqual(PowerSupplyState.PowerOff, supply.ElectricTrainSupplyState);
                for (int step = 0; step < 32; step++)
                    live.Update(0.25);
                Guid released = Capture();
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                live.Log.SetCabPlayerPower(PlayerPowerAction.SwitchOnElectricTrainSupply, static () => { });
                live.Update(0);
                Guid successorMarker = Capture();
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                await AssertMarkerAsync(requested, false).ConfigureAwait(false);
                await AssertMarkerAsync(cancelled, false).ConfigureAwait(false);
                await AssertMarkerAsync(waiting, true).ConfigureAwait(false);
                await AssertMarkerAsync(energized, false).ConfigureAwait(false);
                await AssertMarkerAsync(offRequested, false).ConfigureAwait(false);
                await AssertMarkerAsync(released, false).ConfigureAwait(false);

                (Simulation recovered, _) = await CommandLog.RecoverCommandJournalAsync([pair], 8,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToCutoffAsync(recovered, token).ConfigureAwait(false);
                Assert.AreEqual(releaseClock, recovered.ClockTime);
                ILocomotivePowerSupply recoveredSupply = recovered.PlayerLocomotive.LocomotivePowerSupply;
                Assert.AreEqual(measurements[energized], Read(recoveredSupply));
                recovered.Log.TakeOverReplay();
                Assert.IsFalse(recoveredSupply.BatterySwitch.CommandButtonOn);

                Simulation fromCheckpoint = await CommandLog.ReplayCommandJournalToMarkerAsync([pair, successor], successorMarker, null, 2,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(fromCheckpoint, token).ConfigureAwait(false);
                Assert.AreEqual(measurements[successorMarker], Read(fromCheckpoint.PlayerLocomotive.LocomotivePowerSupply));

                Guid Capture()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    measurements.Add(marker, Read(supply));
                    return marker;
                }

                async Task AssertMarkerAsync(Guid marker, bool takeOver)
                {
                    Simulation replayed = await CommandLog.ReplayCommandJournalToMarkerAsync([pair], marker,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replayed, token).ConfigureAwait(false);
                    ILocomotivePowerSupply actual = replayed.PlayerLocomotive.LocomotivePowerSupply;
                    Assert.AreEqual(measurements[marker], Read(actual));
                    if (takeOver)
                    {
                        replayed.Log.TakeOverReplay();
                        Assert.IsFalse(actual.BatterySwitch.CommandButtonOn);
                    }
                }

                static (bool BatteryOn, bool CloseHeld, bool EtsRequested, bool EtsOn, bool AuxOn, PowerSupplyState Delivered) Read(ILocomotivePowerSupply power) =>
                    (power.BatterySwitch.On, power.BatterySwitch.CommandButtonOn, power.ElectricTrainSupplySwitch.CommandSwitch,
                        power.ElectricTrainSupplySwitch.On, power.AuxiliaryPowerSupplyOn, power.ElectricTrainSupplyState);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow(PlayerPowerAction.PressBatteryClose)]
        [DataRow(PlayerPowerAction.SwitchOnElectricTrainSupply)]
        public async Task ExploreJournalReplaysBrakesAcrossSkippedPowerRequestAsync(PlayerPowerAction action)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreJournalReplaysBrakesAcrossSkippedPowerRequestAsync), [action], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-power-delay-journal-");
            CommandJournalRecording recording = null;
            try
            {
                (string journalPath, string baselinePath) = RetainedPair(directory.FullName, "power");
                string dataRoot = Path.GetDirectoryName(ModelFileResolver<ContentModel>.FolderPath(null));
                string profileName = "CommandGap" + Guid.NewGuid().ToString("N");
                Simulation live = await CreateExploreAsync(false, false, false, Path.Combine(dataRoot, "NativeContent"),
                    TractionSwitchDevice.None, true, false, 3, profileName).ConfigureAwait(false);
                await PersistVerifierProfileAsync(live, dataRoot, token).ConfigureAwait(false);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                Guid before = Guid.NewGuid();
                Guid after = Guid.NewGuid();
                live.PlayerLocomotive.SetTrainBrakeValue(0.35f);
                double clock = live.ClockTime;
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(before));
                live.Log.SetCabPlayerPower(action, static () => { });

                ILocomotivePowerSupply supply = live.PlayerLocomotive.LocomotivePowerSupply;
                Assert.IsTrue(action == PlayerPowerAction.PressBatteryClose ? supply.BatterySwitch.CommandButtonOn : supply.ElectricTrainSupplySwitch.CommandSwitch);
                Assert.IsTrue(recording.RecordingActive);
                live.PlayerLocomotive.SetTrainBrakeValue(0.65f);
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(after));
                live.Update(0.125);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                await AssertMarkerAsync(before, 0.35f, null).ConfigureAwait(false);
                await AssertMarkerAsync(after, 0.65f, clock).ConfigureAwait(false);

                VerifierProcessResult strict = await RunVerifierAsync(ResolveVerifierExecutable(), dataRoot, directory.FullName,
                    journalPath, 0, clock + 0.125, 0.65, false, profileName, token).ConfigureAwait(false);
                AssertVerifierResult(strict, 1, clock + 0.125, 0.65, false, 0, ["commandFidelity"]);
                using (JsonDocument report = JsonDocument.Parse(strict.StandardOutput))
                {
                    Assert.AreEqual(clock, report.RootElement.GetProperty("commandLimitationClock").GetDouble());
                }

                async Task AssertMarkerAsync(Guid marker, float brake, double? limitation)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([(journalPath, baselinePath)], marker,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.AreEqual(clock, replay.ClockTime);
                    Assert.AreEqual(limitation, replay.Log.JournalCommandLimitationClock);
                    Assert.AreEqual(brake, replay.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                    ILocomotivePowerSupply replaySupply = replay.PlayerLocomotive.LocomotivePowerSupply;
                    Assert.IsFalse(action == PlayerPowerAction.PressBatteryClose ? replaySupply.BatterySwitch.CommandButtonOn : replaySupply.ElectricTrainSupplySwitch.CommandSwitch);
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
        public async Task ExploreJournalReplaysMasterKeyRequestsAndEffectiveStateAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreJournalReplaysMasterKeyRequestsAndEffectiveStateAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-master-key-journal-");
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "master-key");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, true, false, Path.Combine(directory.FullName, "Content")).ConfigureAwait(false);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);

                live.Log.SetMasterKey(true);
                Guid requested = CaptureMarker(true, false);
                live.Update(0.125);
                Guid enabled = CaptureMarker(true, true);
                live.Log.SetMasterKey(false);
                Guid release = CaptureMarker(false, true);
                live.Update(0.25);
                Guid disabled = CaptureMarker(false, false);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                await AssertReplayAsync(requested, true, false).ConfigureAwait(false);
                await AssertReplayAsync(enabled, true, true).ConfigureAwait(false);
                await AssertReplayAsync(release, false, true).ConfigureAwait(false);
                await AssertReplayAsync(disabled, false, false).ConfigureAwait(false);

                Guid CaptureMarker(bool command, bool on)
                {
                    Assert.AreEqual(command, live.PlayerLocomotive.LocomotivePowerSupply.MasterKey.CommandSwitch);
                    Assert.AreEqual(on, live.PlayerLocomotive.LocomotivePowerSupply.MasterKey.On);
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                async Task AssertReplayAsync(Guid marker, bool command, bool on)
                {
                    Simulation replayed = await CommandLog.ReplayCommandJournalToMarkerAsync([pair], marker,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replayed, token).ConfigureAwait(false);
                    Assert.AreEqual(command, replayed.PlayerLocomotive.LocomotivePowerSupply.MasterKey.CommandSwitch);
                    Assert.AreEqual(on, replayed.PlayerLocomotive.LocomotivePowerSupply.MasterKey.On);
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
        public async Task ExploreRetainedCheckpointPreservesRunningDieselRpmAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreRetainedCheckpointPreservesRunningDieselRpmAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-diesel-checkpoint-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            Guid sessionId = Guid.NewGuid();
            Guid marker = Guid.NewGuid();
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, Path.Combine(directory.FullName, "Content")).ConfigureAwait(false);
                MSTSDieselLocomotive diesel = Assert.IsInstanceOfType<MSTSDieselLocomotive>(live.PlayerLocomotive);
                float idleRpm = diesel.DieselEngines[0].IdleRPM;
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                Assert.IsTrue(diesel.TryHandleRecordedReverserKey(true, static () => { }));
                diesel.SetTrainBrakeValue(0);
                diesel.SetThrottlePercentWithSound(80);
                for (int step = 0; step < 60; step++)
                    live.Update(0.125);
                float expectedRpm = diesel.DieselEngines[0].RealRPM;
                Assert.IsGreaterThan(idleRpm, expectedRpm);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Simulation replayed = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, sessionId, 2,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(replayed, token).ConfigureAwait(false);
                MSTSDieselLocomotive restored = Assert.IsInstanceOfType<MSTSDieselLocomotive>(replayed.PlayerLocomotive);
                Assert.AreEqual(expectedRpm, restored.DieselEngines[0].RealRPM);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task MappedImportsCannotParticipateInJournalCheckpointReplayAsync()
        {
            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-mapped-journal-");
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, Path.Combine(directory.FullName, "Content"),
                    TractionSwitchDevice.None, false, false, 0, "Mapped journal fixture").ConfigureAwait(false);
                ProfileSelectionsModel selections = StartupSelections(live);
                string profile = live.UserSettings.Name;
                live.InitializeDrivingSession(selections, null);
                Guid sessionId = Guid.NewGuid();
                Guid earlierMarker = Guid.NewGuid();
                Guid targetMarker = Guid.NewGuid();
                string recoveryRoot = Path.Combine(directory.FullName, "Sessions");
                string sessionFolder = Directory.CreateDirectory(Path.Combine(recoveryRoot, sessionId.ToString("N"))).FullName;
                (string JournalPath, string BaselinePath) pair = RetainedPair(sessionFolder, "0001");
                string earlier = Path.Combine(directory.FullName, "Earlier.save");
                string target = Path.Combine(directory.FullName, "Target.save");
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    sessionId, Guid.NewGuid(), selections, token).ConfigureAwait(false);
                try
                {
                    live.Update(0.125);
                    await PublishAsync(earlier, earlierMarker).ConfigureAwait(false);
                    live.Update(0.125);
                    await PublishAsync(target, targetMarker).ConfigureAwait(false);
                }
                finally
                {
                    Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                }

                string pack = Path.Combine(directory.FullName, "Target.savepack");
                Assert.AreEqual(profile, (await RecoveryCatalog.ReadOriginSummaryAsync(sessionFolder, token).ConfigureAwait(false))?.ProfileName);
                await CommandLog.ExportCheckpointSavePackAsync(target, pack, recoveryRoot, token).ConfigureAwait(false);
                string imported = directory.CreateSubdirectory("Imported").FullName;
                await SavePackFile.ImportAsync(pack, imported, "Other registration", selections.RouteId, token).ConfigureAwait(false);
                string mappedTarget = SaveFileResolver.EnumerateMappedSaveFiles(imported).Single();
                await AssertMappedRejectedAsync(() => CommandLog.ReplayBoundJournalMarkerAsync(mappedTarget, recoveryRoot, profile, RejectRestore, token)).ConfigureAwait(false);
                await AssertMappedRejectedAsync(() => CommandLog.ReplayBoundJournalMarkerAsync(mappedTarget, recoveryRoot, profile, true, RejectRestore, token)).ConfigureAwait(false);
                await AssertMappedRejectedAsync(() => CommandLog.ReplayFromPreviousBoundJournalMarkerAsync(mappedTarget, directory.FullName, recoveryRoot, profile, RejectRestore, token)).ConfigureAwait(false);

                string repack = Path.Combine(directory.FullName, "Repacked.savepack");
                await CommandLog.ExportCheckpointSavePackAsync(mappedTarget, repack, recoveryRoot, token).ConfigureAwait(false);
                string unpacked = directory.CreateSubdirectory("Repacked").FullName;
                await SavePackFile.ImportAsync(repack, unpacked, token).ConfigureAwait(false);
                Assert.AreSequenceEqual(await File.ReadAllBytesAsync(target, token).ConfigureAwait(false),
                    await File.ReadAllBytesAsync(Path.Combine(unpacked, Path.GetFileName(mappedTarget)), token).ConfigureAwait(false));

                await File.WriteAllTextAsync(Path.ChangeExtension(earlier, ".importfolder"), selections.RouteId + "\nOther registration", token).ConfigureAwait(false);
                InvalidDataException noEarlierSave = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayFromPreviousBoundJournalMarkerAsync(
                    target, directory.FullName, recoveryRoot, profile, RejectRestore, token)).ConfigureAwait(false);
                Assert.Contains("No earlier linked save", noEarlierSave.Message);
                await AssertMappedRejectedAsync(() => CommandLog.ReplayJournalFromBoundSaveAsync([pair], earlier, targetMarker, sessionId, RejectRestore, token)).ConfigureAwait(false);

                async Task PublishAsync(string path, Guid marker)
                {
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    GameSaveState save = new GameSaveState
                    {
                        Metadata = new GameSaveHeader { Route = selections.RouteId },
                        Payload = new GameSavePayload
                        {
                            ProfileSelections = selections,
                            Simulator = await live.Snapshot().ConfigureAwait(false),
                            Viewer = new ViewerSaveState(),
                        },
                    };
                    byte[] digest = await GameSaveFile.PublishNewWithDigestAsync(path, save, token).ConfigureAwait(false);
                    await GameSaveFile.PublishMarkerTimelineLinkAsync(path, sessionId, marker, digest, token).ConfigureAwait(false);
                }

                static Task<Simulation> RejectRestore(ProfileSelectionsModel selections, CancellationToken cancellationToken) =>
                    throw new AssertFailedException("Mapped checkpoint replay reached simulator initialization.");

                static async Task AssertMappedRejectedAsync(Func<Task<Simulation>> replay)
                {
                    InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(replay).ConfigureAwait(false);
                    Assert.Contains("mapped save import", error.Message);
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ExploreJournalReplaysThroughExactSaveMarkersAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreJournalReplaysThroughExactSaveMarkersAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"marker-journal-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory, "root");
            Guid first = Guid.NewGuid();
            Guid second = Guid.NewGuid();
            Guid third = Guid.NewGuid();
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, true, Path.Combine(directory, "Content")).ConfigureAwait(false);
                double start = live.ClockTime;
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                (string JournalPath, string BaselinePath) successor = RetainedPair(directory, "successor");
                live.Log.SetOdometerResetButton(true);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(
                    recording, successor.JournalPath, successor.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                live.Log.SetOdometerResetButton(false);
                live.Log.SetWiperState(true);
                live.Log.ChangeHeadlight(HeadlightAction.Increase);
                live.Log.SetSander(true);
                live.Log.SetVacuumExhauster(true);
                live.Log.ToggleTrainDoors(DoorSide.Right);
                Assert.AreEqual(DoorState.Opening, live.PlayerLocomotive.Doors[DoorSide.Right].State);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(
                    recording, successor.JournalPath, successor.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(successor.JournalPath));
                Assert.IsFalse(File.Exists(successor.BaselinePath));
                live.Log.ToggleCabLight();
                live.Log.SetManualBell(true);
                Assert.IsTrue(live.PlayerLocomotive.FastVacuumExhausterFitted);
                live.Log.SetVacuumExhauster(true);
                Assert.IsTrue(live.PlayerLocomotive.Wiper);
                Assert.IsTrue(live.PlayerLocomotive.Sander);
                Assert.IsTrue(live.PlayerLocomotive.VacuumExhausterPressed);
                int firstHeadlight = (int)live.PlayerLocomotive.Headlight;
                live.PlayerLocomotive.SetTrainBrakeValue(0.25f);
                live.Log.ToggleEmergencyPushButton();
                live.Log.ToggleWaterScoop();
                live.Log.ToggleGenericCabItem(GenericCabItem.Item1);
                live.Log.ToggleOdometerDirection();
                live.Log.SetOdometerResetButton(true);
                LocomotiveSaveState firstControls = (await live.PlayerLocomotive.Snapshot().ConfigureAwait(false)).LocomotiveSaveState;
                live.Log.CaptureJournalSaveMarker(first);
                live.Log.ToggleEmergencyPushButton();
                live.Log.ToggleWaterScoop();
                live.Log.ToggleGenericCabItem(GenericCabItem.Item1);
                live.Log.ToggleGenericCabItem(GenericCabItem.Item2);
                live.Log.ToggleOdometerDirection();
                live.Log.SetOdometerResetButton(false);
                LocomotiveSaveState laterControls = (await live.PlayerLocomotive.Snapshot().ConfigureAwait(false)).LocomotiveSaveState;
                live.Log.SetWiperState(false);
                live.Log.ChangeHeadlight(HeadlightAction.Decrease);
                live.Log.SetSander(false);
                live.Log.SetVacuumExhauster(false);
                live.Log.ToggleCabLight();
                live.Log.SetManualBell(false);
                live.Log.SetVacuumExhauster(false);
                int secondHeadlight = (int)live.PlayerLocomotive.Headlight;
                Assert.AreNotEqual(firstHeadlight, secondHeadlight);
                Assert.IsTrue(recording.RecordingActive);
                live.PlayerLocomotive.SetTrainBrakeValue(0.50f);
                live.Log.CaptureJournalSaveMarker(second);
                live.Update(0.25);
                Assert.AreEqual(DoorState.Open, live.PlayerLocomotive.Doors[DoorSide.Right].State);
                live.Log.ToggleTrainDoors(DoorSide.Right);
                Assert.AreEqual(DoorState.Closing, live.PlayerLocomotive.Doors[DoorSide.Right].State);
                live.Log.CaptureJournalSaveMarker(third);
                live.PlayerLocomotive.SetTrainBrakeValue(0.75f);
                live.Update(0.25);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                using (FileStream tail = File.Open(pair.JournalPath, FileMode.Append))
                {
                    tail.WriteByte(1);
                }

                await AssertReplayAsync(first, start, 0.25f).ConfigureAwait(false);
                await AssertReplayAsync(second, start, 0.50f).ConfigureAwait(false);
                await AssertReplayAsync(third, start + 0.25, 0.50f).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayCommandJournalToMarkerAsync([pair], Guid.NewGuid(),
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token)).ConfigureAwait(false);

                byte[] damagedPrefix = await File.ReadAllBytesAsync(pair.JournalPath, token).ConfigureAwait(false);
                const int framePrefixSize = 2 * sizeof(int);
                int firstBatchOffset = FirstExploreJournalBatchOffset(damagedPrefix);
                int firstBatchPayloadSize = BinaryPrimitives.ReadInt32LittleEndian(damagedPrefix.AsSpan(firstBatchOffset));
                damagedPrefix[firstBatchOffset + framePrefixSize + firstBatchPayloadSize] ^= 1;
                await File.WriteAllBytesAsync(pair.JournalPath, damagedPrefix, token).ConfigureAwait(false);
                InvalidDataException invalidBatch = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayCommandJournalToMarkerAsync([pair], third,
                    (_, _) => throw new AssertFailedException("Exact replay initialized from a damaged prefix."), token)).ConfigureAwait(false);
                Assert.Contains("checksum", invalidBatch.Message);

                async Task AssertReplayAsync(Guid checkpoint, double expectedClock, float expectedBrake)
                {
                    Simulation replayed = await CommandLog.ReplayCommandJournalToMarkerAsync([pair], checkpoint,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                    if (checkpoint == third)
                    {
                        ReplayUpdateResult partial = replayed.Update(0.125);
                        Assert.AreEqual(0, partial.ConsumedClockSeconds);
                        Assert.AreEqual(0.125, partial.PendingClockSeconds);
                        Assert.IsFalse(partial.WorkBudgetPending);
                    }
                    Assert.AreEqual(ReplayPlaybackState.Complete, replayed.Update(2).Status);
                    Assert.AreEqual(expectedClock, replayed.ClockTime);
                    Assert.AreEqual(expectedBrake, replayed.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                    Assert.AreEqual(checkpoint == first, replayed.PlayerLocomotive.Wiper);
                    Assert.AreEqual(checkpoint == first, replayed.PlayerLocomotive.EmergencyButtonPressed);
                    Assert.AreEqual(checkpoint == first, replayed.PlayerLocomotive.TrainBrakeController.EmergencyBrakingPushButton);
                    Assert.AreEqual(checkpoint == first, replayed.PlayerLocomotive.WaterScoopDown);
                    Assert.AreEqual(checkpoint == first, replayed.PlayerLocomotive.IsWaterScoopDown);
                    Assert.AreEqual(checkpoint == first, replayed.PlayerLocomotive.OdometerResetButtonPressed);
                    LocomotiveSaveState expectedControls = checkpoint == first ? firstControls : laterControls;
                    LocomotiveSaveState actualControls = (await replayed.PlayerLocomotive.Snapshot().ConfigureAwait(false)).LocomotiveSaveState;
                    Assert.AreEqual(expectedControls.GenericItem1, actualControls.GenericItem1);
                    Assert.AreEqual(expectedControls.GenericItem2, actualControls.GenericItem2);
                    Assert.AreEqual(expectedControls.OdometerCountingUp, actualControls.OdometerCountingUp);
                    Assert.AreEqual(expectedControls.OdometerResetPosition, actualControls.OdometerResetPosition);
                    Assert.AreEqual(checkpoint == first, replayed.PlayerLocomotive.Sander);
                    Assert.AreEqual(checkpoint == first, replayed.PlayerLocomotive.VacuumExhausterPressed);
                    Assert.AreEqual(DoorState.Closed, replayed.PlayerLocomotive.Doors[DoorSide.Left].State);
                    Assert.AreEqual(checkpoint == third ? DoorState.Closing : DoorState.Opening, replayed.PlayerLocomotive.Doors[DoorSide.Right].State);
                    Assert.AreEqual(checkpoint == first, replayed.PlayerLocomotive.CabLightOn);
                    Assert.AreEqual(checkpoint == first, replayed.PlayerLocomotive.ManualBell);
                    Assert.AreEqual(checkpoint == first, replayed.PlayerLocomotive.VacuumExhausterPressed);
                    Assert.AreEqual(checkpoint == first ? firstHeadlight : secondHeadlight, (int)replayed.PlayerLocomotive.Headlight);
                    Assert.AreEqual(ReplayPlaybackState.Complete, replayed.Update(2).Status);
                    Assert.AreEqual(expectedClock, replayed.ClockTime, "An exact replay must not accept time beyond its marker.");
                    if (checkpoint == first)
                    {
                        replayed.Log.TakeOverReplay();
                        Assert.IsFalse(replayed.PlayerLocomotive.OdometerResetButtonPressed);
                    }
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, recursive: true);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ExploreJournalRecoversAlerterAndHornEdgesAsync(bool horn)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreJournalRecoversAlerterAndHornEdgesAsync), [horn], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"safety-journal-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory, "root");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                live.Log.SetLiveCabOccupancy(true);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Log.SetLiveCabOccupancy(false);
                ApplyInput(true);
                Assert.IsTrue(recording.RecordingActive, "Pressing the button must not stop Explore recording.");
                live.Update(0.25);
                ApplyInput(false);
                live.Log.SetLiveCabOccupancy(true);
                Assert.IsTrue(recording.RecordingActive, "Releasing the button must not stop Explore recording.");
                live.Update(0.25);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                await AssertRecoveredButtonAsync(0.375, true).ConfigureAwait(false);
                await AssertRecoveredButtonAsync(0, false).ConfigureAwait(false);

                void ApplyInput(bool pressed)
                {
                    if (horn)
                        live.Log.SetCabButton(CabButton.Horn, pressed, CabButtonSource.DrivingCommand, static () => { });
                    else
                        live.Log.SetAlerterButton(pressed);
                }

                async Task AssertRecoveredButtonAsync(double margin, bool pressed)
                {
                    (Simulation recovered, _) = await CommandLog.RecoverCommandJournalAsync([pair], margin,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                    Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Update(1).Status);
                    Assert.AreEqual(pressed, ButtonPressed());
                    Assert.AreEqual(!pressed, recovered.PlayerIsInCab, "Replay must apply logical occupancy without a viewer.");
                    recovered.Log.TakeOverReplay();
                    Assert.IsFalse(ButtonPressed(), "The recovered hold must not stick after takeover.");

                    bool ButtonPressed() => horn ? recovered.PlayerLocomotive.ManualHorn : recovered.PlayerLocomotive.TrainControlSystem.AlerterButtonPressed;
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, recursive: true);
            }
        }

        [TestMethod]
        [DataRow(2.0, 0.0, 0.0, 0.2f, 0.10f, false)]
        [DataRow(0.0, 0.0, 0.0, 0.2f, 0.10f, false)]
        [DataRow(0.875, 0.0, 0.125, 0.35f, 0.25f, false)]
        [DataRow(0.75, 0.0, 0.25, 0.35f, 0.25f, false)]
        [DataRow(0.625, 0.25, 0.375, 0.75f, 0.65f, false)]
        [DataRow(0.125, 0.25, 0.875, 0.85f, 0.80f, true)]
        [DataRow(0.0, 0.25, 1.0, 0.85f, 0.80f, false)]
        public async Task RetainedCommandJournalRecoveryStopsAtAnExclusiveCutoffAsync(double margin, double restoredOffset, double cutoffOffset, float expectedBrake, float expectedThrottle, bool tornTail)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RetainedCommandJournalRecoveryStopsAtAnExclusiveCutoffAsync), [margin, restoredOffset, cutoffOffset, expectedBrake, expectedThrottle, tornTail], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"brake-retained-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            (string JournalPath, string BaselinePath) root = RetainedPair(directory, "root");
            (string JournalPath, string BaselinePath) next = RetainedPair(directory, "successor");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                double start = live.ClockTime;
                bool entirelySameClock = margin == 0 && cutoffOffset == 0;
                live.PlayerLocomotive.SetTrainBrakeValue(0.2f);
                live.PlayerLocomotive.SetThrottlePercent(10);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.PlayerLocomotive.SetTrainBrakeValue(0.3f);
                live.PlayerLocomotive.SetThrottlePercentWithSound(20);
                live.PlayerLocomotive.SetTrainBrakeValue(0.35f);
                live.PlayerLocomotive.SetThrottlePercentWithSound(25);
                Assert.AreEqual(0.25f, live.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                if (!entirelySameClock)
                    live.Update(0.25);
                live.PlayerLocomotive.SetTrainBrakeValue(0.55f);
                live.PlayerLocomotive.SetThrottlePercentWithSound(55);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);
                live.PlayerLocomotive.SetTrainBrakeValue(0.65f);
                live.PlayerLocomotive.SetThrottlePercentWithSound(60);
                live.PlayerLocomotive.SetTrainBrakeValue(0.75f);
                live.PlayerLocomotive.SetThrottlePercentWithSound(65);
                if (!entirelySameClock)
                    live.Update(0.5);
                live.PlayerLocomotive.SetTrainBrakeValue(0.85f);
                live.PlayerLocomotive.SetThrottlePercentWithSound(80);
                if (!entirelySameClock)
                    live.Update(0.25);
                if (margin == 0)
                {
                    live.PlayerLocomotive.SetTrainBrakeValue(0.95f);
                    live.PlayerLocomotive.SetThrottlePercentWithSound(95);
                }
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                if (tornTail)
                {
                    using (FileStream stream = File.Open(next.JournalPath, FileMode.Append))
                    {
                        stream.WriteByte(1);
                    }
                }

                (Simulation recovered, bool incomplete) = await CommandLog.RecoverCommandJournalAsync([root, next], margin, (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(tornTail, incomplete);
                Assert.AreEqual(start + restoredOffset, recovered.ClockTime);
                Assert.AreEqual(restoredOffset == 0 ? 0.10f : 0.55f, recovered.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                Assert.AreEqual(cutoffOffset == 0, recovered.Log.ReplayCutoff);
                await CommandJournalRecovery.AdvanceToCutoffAsync(recovered, token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Log.Status);
                Assert.IsTrue(recovered.Log.ReplayOwnsInput);
                Assert.AreEqual(start + cutoffOffset, recovered.ClockTime);
                Assert.AreEqual(expectedBrake, recovered.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(expectedThrottle, recovered.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                double pausedGameTime = recovered.GameTime;
                Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Update(5).Status);
                Assert.AreEqual(pausedGameTime, recovered.GameTime);
                Assert.AreEqual(expectedBrake, recovered.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(expectedThrottle, recovered.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, true);
            }
        }

        [TestMethod]
        [DataRow(true, true, false, false)]
        [DataRow(false, true, false, false)]
        [DataRow(true, false, false, false)]
        [DataRow(true, true, true, false)]
        [DataRow(false, false, true, false)]
        [DataRow(true, true, true, true)]
        public async Task KeyboardThrottleRecoveryStopsAtExclusiveReleaseAndTakesOverAsync(bool increase, bool recordingEnabled, bool exact, bool blockPublication)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(KeyboardThrottleRecoveryStopsAtExclusiveReleaseAndTakesOverAsync), [increase, recordingEnabled, exact, blockPublication], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Assert.AreEqual(Environment.GetEnvironmentVariable(RuntimeInfo.UserDataFolderEnvironmentVariable), RuntimeInfo.UserDataFolder);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-throttle-hold-");
            (string JournalPath, string BaselinePath) source = RetainedPair(directory.FullName, "source");
            (string JournalPath, string BaselinePath) branch = RetainedPair(directory.FullName, "branch");
            CommandJournalRecording recording = null;
            CommandJournalRecording continuation = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                double start = live.ClockTime;
                live.PlayerLocomotive.SetThrottlePercent(50);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(source.JournalPath, source.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                if (increase)
                {
                    live.PlayerLocomotive.StartThrottleDecrease();
                    live.PlayerLocomotive.StartThrottleIncrease();
                }
                else
                {
                    live.PlayerLocomotive.StartThrottleIncrease();
                    live.PlayerLocomotive.StartThrottleDecrease();
                }
                live.PlayerLocomotive.SetTrainBrakeValue(0.45f);
                live.Update(0.25);
                float held = live.PlayerLocomotive.ThrottleController.CurrentValue;
                Assert.IsTrue(increase ? held > 0.5f : held < 0.5f);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, branch.JournalPath, branch.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);

                Guid marker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                if (increase)
                    live.PlayerLocomotive.StopThrottleIncrease();
                else
                    live.PlayerLocomotive.StopThrottleDecrease();
                live.Update(0.25);
                Assert.AreEqual(held, live.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                (Simulation completed, _) = await CommandLog.RecoverCommandJournalAsync([source], 0,
                    (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, completed.Update(1).Status);
                Assert.AreEqual(held, completed.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                Assert.AreEqual(0f, completed.PlayerLocomotive.ThrottleController.UpdateValue);

                Simulation recovered;
                if (exact)
                {
                    recovered = await CommandLog.ReplayCommandJournalToMarkerAsync([source], marker,
                        (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(recovered, token).ConfigureAwait(false);
                    Assert.AreEqual(ReplayPlaybackState.Complete, recovered.Log.Status);
                }
                else
                {
                    (recovered, _) = await CommandLog.RecoverCommandJournalAsync([source], 0.25,
                        (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                    Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Update(1).Status);
                }
                Assert.AreEqual(start + 0.25, recovered.ClockTime);
                Assert.AreEqual(held, recovered.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                Assert.AreEqual(increase ? 1f : -1f, recovered.PlayerLocomotive.ThrottleController.UpdateValue);
                Assert.AreEqual(0.45f, recovered.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.IsEmpty(recovered.Log.ReplayHistory);

                byte[] originalJournal = await File.ReadAllBytesAsync(source.JournalPath, token).ConfigureAwait(false);
                byte[] originalBaseline = await File.ReadAllBytesAsync(source.BaselinePath, token).ConfigureAwait(false);
                Viewer viewer = CreateDrivingViewer(recovered);
                typeof(Viewer).GetField("<UserSettings>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(viewer, recovered.UserSettings with { RecoveryRecording = recordingEnabled });
                GameHost game = (GameHost)RuntimeHelpers.GetUninitializedObject(typeof(GameHost));
                // The native fixture did not construct any resources for the framework finalizer to release.
#pragma warning disable CA1816 // Dispose methods should call SuppressFinalize
                GC.SuppressFinalize(game);
#pragma warning restore CA1816 // Dispose methods should call SuppressFinalize
                typeof(Viewer).GetProperty(nameof(Viewer.Game)).SetValue(viewer, game);
                typeof(Viewer).GetMethod("PrepareCommandJournalTakeover", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(viewer, null);
                Assert.IsTrue(recovered.GamePaused);
                viewer.ResumeReplaying();
                Assert.IsTrue(recovered.GamePaused, "Closing the pause menu must not release the recovery cutoff.");
                PropertyInfo shutdown = typeof(GameHost).GetProperty("FinishSessionShutdown", BindingFlags.Instance | BindingFlags.NonPublic);
                UserCommand key = increase ? UserCommand.ControlThrottleIncrease : UserCommand.ControlThrottleDecrease;

                TriggerKey(viewer, key, KeyEventType.KeyReleased);
                Assert.IsTrue(recovered.Log.JournalTakeoverReady);
                Assert.IsTrue(recovered.GamePaused);
                Assert.IsNull(shutdown.GetValue(game));
                Assert.AreEqual(increase ? 1f : -1f, recovered.PlayerLocomotive.ThrottleController.UpdateValue);

                using ApplicationSession applicationSession = ApplicationSession.Start();
                Assert.AreEqual(applicationSession.Folder, Path.GetDirectoryName(applicationSession.LogPath));
                Assert.IsTrue(File.Exists(applicationSession.LogPath));
                using (FileStream blockingLease = blockPublication ? RecoverySessionLease.AcquireSessionLease(applicationSession.Folder, applicationSession.RecoveryRunId) : null)
                    TriggerKey(viewer, key, KeyEventType.KeyPressed);
                string branchJournal = Path.Combine(applicationSession.Folder, applicationSession.RecoveryRunId.ToString("N"), "0001.journal");
                Assert.IsFalse(recovered.Log.ReplayOwnsInput);
                Assert.IsFalse(recovered.GamePaused);
                if (recordingEnabled && !blockPublication)
                {
                    Assert.IsTrue(recovered.Log.JournalOnlyReplay);
                    Assert.IsEmpty(recovered.Log.ReplayHistory);
                    Assert.IsInstanceOfType<Action<bool>>(shutdown.GetValue(game));
                    continuation = Assert.IsInstanceOfType<CommandJournalRecording>(typeof(CommandLog).GetField("commandJournalRecording", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(recovered.Log));
                    Assert.IsTrue(File.Exists(branchJournal));
                    Assert.IsTrue(File.Exists(Path.ChangeExtension(branchJournal, ".baseline")));
                }
                else
                {
                    Assert.IsFalse(recovered.Log.JournalOnlyReplay);
                    Assert.HasCount(1, recovered.Log.ReplayHistory);
                    Assert.IsNull(shutdown.GetValue(game));
                    Assert.IsFalse(File.Exists(branchJournal));
                    Assert.IsTrue(File.Exists(applicationSession.LogPath));
                }
                recovered.Update(0.25);
                Assert.AreEqual(start + 0.5, recovered.ClockTime);
                Assert.IsTrue(increase ? recovered.PlayerLocomotive.ThrottleController.CurrentValue > held : recovered.PlayerLocomotive.ThrottleController.CurrentValue < held);
                if (continuation != null)
                {
                    CommandJournalDrainResult branchDrain = await continuation.StopAsync().ConfigureAwait(false);
                    Assert.IsTrue(branchDrain.CompletedCleanly);
                    Assert.AreEqual(1, branchDrain.FinalBatchInputCount);
                    ((Action<bool>)shutdown.GetValue(game))(false);
                }
                TriggerKey(viewer, key, KeyEventType.KeyReleased);
                Assert.ThrowsExactly<NotSupportedException>(() => recovered.Log.CaptureReplaySave(Path.Combine(directory.FullName, "takeover.replay"), recovered.ClockTime));
                Assert.AreSequenceEqual(originalJournal, await File.ReadAllBytesAsync(source.JournalPath, token).ConfigureAwait(false));
                Assert.AreSequenceEqual(originalBaseline, await File.ReadAllBytesAsync(source.BaselinePath, token).ConfigureAwait(false));
            }
            finally
            {
                if (continuation != null)
                    await continuation.StopAsync().ConfigureAwait(false);
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ThrottleToZeroRecoveryPreservesTheNativeMovementUntilTakeoverAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ThrottleToZeroRecoveryPreservesTheNativeMovementUntilTakeoverAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-throttle-zero-");
            (string JournalPath, string BaselinePath) source = RetainedPair(directory.FullName, "source");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                live.PlayerLocomotive.SetThrottlePercent(80);
                Viewer viewer = CreateDrivingViewer(live);
                double start = live.ClockTime;
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(source.JournalPath, source.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                TriggerKey(viewer, UserCommand.ControlThrottleZero, KeyEventType.KeyPressed);
                Assert.AreEqual(0.8f, live.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f, "The key starts movement rather than jumping to zero.");
                live.Update(0.125);
                float moving = live.PlayerLocomotive.ThrottleController.CurrentValue;
                Assert.AreEqual(0.55f, moving, 0.001f);
                live.Update(0.125);
                live.PlayerLocomotive.SetTrainBrakeValue(0.45f);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                (Simulation recovered, _) = await CommandLog.RecoverCommandJournalAsync([source], 0.125,
                    (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Update(1).Status);
                Assert.AreEqual(start + 0.125, recovered.ClockTime);
                Assert.AreEqual(moving, recovered.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                Assert.IsTrue(recovered.PlayerLocomotive.ThrottleController.ToZero);
                Assert.AreEqual(-1f, recovered.PlayerLocomotive.ThrottleController.UpdateValue);

                recovered.Log.TakeOverReplay();
                recovered.Update(0.5);
                Assert.AreEqual(moving, recovered.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                Assert.AreEqual(0f, recovered.PlayerLocomotive.ThrottleController.UpdateValue);
                Assert.IsEmpty(recovered.Log.ReplayHistory, "Recovery and takeover must not add live replay records.");
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task EngineBrakeJournalRecoversBeforeAndAfterReleaseAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(EngineBrakeJournalRecoversBeforeAndAfterReleaseAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-engine-brake-");
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "engine-brake");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(true).ConfigureAwait(false);
                Viewer viewer = CreateDrivingViewer(live);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                float initial = live.PlayerLocomotive.EngineBrakeController.CurrentValue;
                TriggerKey(viewer, UserCommand.ControlEngineBrakeIncrease, KeyEventType.KeyPressed);
                live.Update(0.25);
                float held = live.PlayerLocomotive.EngineBrakeController.CurrentValue;
                Assert.IsGreaterThan(initial, held);
                double releaseClock = live.ClockTime;
                string replayPath = Path.Combine(directory.FullName, "engine-brake" + FileNameExtensions.ReplayFile);
                Assert.ThrowsExactly<NotSupportedException>(() => live.Log.CaptureReplaySave(replayPath, releaseClock));
                (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                TriggerKey(viewer, UserCommand.ControlEngineBrakeIncrease, KeyEventType.KeyReleased);
                live.PlayerLocomotive.SetTrainBrakeValue(0.45f);
                live.Update(0.25);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                (Simulation heldRecovery, _) = await CommandLog.RecoverCommandJournalAsync([pair], 0.25,
                    (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, heldRecovery.Update(1).Status);
                Assert.AreEqual(releaseClock, heldRecovery.ClockTime);
                Assert.AreEqual(held, heldRecovery.PlayerLocomotive.EngineBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(1f, heldRecovery.PlayerLocomotive.EngineBrakeController.UpdateValue);
                heldRecovery.Log.TakeOverReplay();
                heldRecovery.Update(0.25);
                Assert.AreEqual(held, heldRecovery.PlayerLocomotive.EngineBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(0f, heldRecovery.PlayerLocomotive.EngineBrakeController.UpdateValue);
                Assert.IsEmpty(heldRecovery.Log.ReplayHistory);

                (Simulation releasedRecovery, _) = await CommandLog.RecoverCommandJournalAsync([pair], 0, (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, releasedRecovery.Update(1).Status);
                Assert.AreEqual(held, releasedRecovery.PlayerLocomotive.EngineBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(0f, releasedRecovery.PlayerLocomotive.EngineBrakeController.UpdateValue);
                Assert.AreEqual(0.45f, releasedRecovery.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);

                double snapshotClock = live.ClockTime;
                await live.Log.CaptureReplaySave(replayPath, snapshotClock).PublishAsync(token).ConfigureAwait(false);
                Simulation manual = await CreateExploreAsync(true).ConfigureAwait(false);
                await manual.Log.LoadReplayHistoryAsync(replayPath, snapshotClock, token).ConfigureAwait(false);
                foreach (IReplayEntry entry in manual.Log.ReplayHistory)
                    manual.PendingReplayEntries.Add(entry);
                manual.Log.ReplayHistory.Clear();
                manual.Log.BeginReplay(false, 0);
                Assert.AreEqual(ReplayPlaybackState.Complete, manual.Update(0.5, ReplayWaitMode.Accelerated).Status);
                Assert.AreEqual(held, manual.PlayerLocomotive.EngineBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(0f, manual.PlayerLocomotive.EngineBrakeController.UpdateValue);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task MixedReverserRecordingRecoversOnBothSidesOfTheSecondStepAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(MixedReverserRecordingRecoversOnBothSidesOfTheSecondStepAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-reverser-steps-");
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "reverser");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                Viewer viewer = CreateDrivingViewer(live);
                live.PlayerLocomotive.SetDirection(MidpointDirection.Forward);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);

                TriggerKey(viewer, UserCommand.ControlReverserForward, KeyEventType.KeyPressed);
                Assert.IsEmpty(live.Log.ReplayHistory, "An end-position press is not a recorded step.");
                TriggerKey(viewer, UserCommand.ControlReverserBackward, KeyEventType.KeyPressed);
                Assert.AreEqual(MidpointDirection.N, live.PlayerLocomotive.Direction);
                live.Update(0.125);
                double secondStepClock = live.ClockTime;
                TriggerKey(viewer, UserCommand.ControlReverserBackward, KeyEventType.KeyPressed);
                Assert.AreEqual(MidpointDirection.Reverse, live.PlayerLocomotive.Direction);
                live.PlayerLocomotive.SetThrottlePercentWithSound(40);
                live.PlayerLocomotive.SetTrainBrakeValue(0.45f);
                live.Update(0.125);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                (Simulation before, _) = await CommandLog.RecoverCommandJournalAsync([pair], 0.125,
                    (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, before.Update(1).Status);
                Assert.AreEqual(secondStepClock, before.ClockTime);
                Assert.AreEqual(MidpointDirection.N, before.PlayerLocomotive.Direction);
                Assert.AreEqual(0f, before.PlayerLocomotive.ThrottleController.CurrentValue);

                (Simulation after, _) = await CommandLog.RecoverCommandJournalAsync([pair], 0,
                    (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, after.Update(1).Status);
                Assert.AreEqual(MidpointDirection.Reverse, after.PlayerLocomotive.Direction);
                Assert.AreEqual(0.4f, after.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                Assert.AreEqual(0.45f, after.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.IsEmpty(after.Log.ReplayHistory);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ManualReplayRoundTripsMixedAnalogThrottleAndBrakeAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ManualReplayRoundTripsMixedAnalogThrottleAndBrakeAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-mixed-manual-replay-");
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                double clock = live.ClockTime;
                MidpointDirection initialDirection = live.PlayerLocomotive.Direction;
                bool forward = initialDirection != MidpointDirection.Forward;
                MidpointDirection expectedDirection = initialDirection == MidpointDirection.N ? MidpointDirection.Forward : MidpointDirection.N;
                Assert.IsTrue(live.PlayerLocomotive.TryHandleRecordedReverserKey(forward, () => { }));
                Assert.AreEqual(expectedDirection, live.PlayerLocomotive.Direction);
                live.PlayerLocomotive.SetThrottlePercentWithSound(30);
                live.PlayerLocomotive.SetTrainBrakeValue(0.45f);
                live.PlayerLocomotive.StartThrottleIncrease();
                live.PlayerLocomotive.StopThrottleIncrease();
                live.PlayerLocomotive.SetThrottlePercentWithSound(60);
                string path = Path.Combine(directory.FullName, "mixed" + FileNameExtensions.ReplayFile);
                live.PlayerLocomotive.ThrottleToZero();
                Assert.ThrowsExactly<NotSupportedException>(() => live.Log.CaptureReplaySave(path, clock));
                live.Update(0.5);
                live.Update(0.125);
                Assert.AreEqual(0f, live.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.AreEqual(0f, live.PlayerLocomotive.ThrottleController.UpdateValue);
                double snapshotClock = live.ClockTime;
                PendingReplaySave pending = live.Log.CaptureReplaySave(path, snapshotClock);
                live.PlayerLocomotive.SetThrottlePercentWithSound(80);
                await pending.PublishAsync(token).ConfigureAwait(false);

                Simulation replay = await CreateExploreAsync().ConfigureAwait(false);
                await replay.Log.LoadReplayHistoryAsync(path, snapshotClock, token).ConfigureAwait(false);
                Assert.AreEqual(0f, replay.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.HasCount(8, replay.Log.ReplayHistory);
                Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(replay.Log.ReplayHistory[2]);
                foreach (IReplayEntry entry in replay.Log.ReplayHistory)
                    replay.PendingReplayEntries.Add(entry);
                replay.Log.ReplayHistory.Clear();
                replay.Log.BeginReplay(false, 0);
                replay.Update(0.5, ReplayWaitMode.Accelerated);
                Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(0.125, ReplayWaitMode.Accelerated).Status);
                Assert.AreEqual(0f, replay.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.AreEqual(0f, replay.PlayerLocomotive.ThrottleController.UpdateValue);
                Assert.AreEqual(0.45f, replay.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(expectedDirection, replay.PlayerLocomotive.Direction);
                Assert.HasCount(8, replay.Log.ReplayHistory, "Playback must not capture duplicate live inputs.");
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ScenarioSimulatorFactoryPreparesUnstartedExploreAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ScenarioSimulatorFactoryPreparesUnstartedExploreAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation live = await CreateExploreAsync().ConfigureAwait(false);
            ProfileSelectionsModel selections = StartupSelections(live);
            ContentModel content = await ((ContentModel)null).Setup([(live.RouteModel.Parent.Name, live.RouteModel.Parent.ContentPath)], TestContext.CancellationToken).ConfigureAwait(false);
            await ContentModelConverter.ConvertContent(content, true, TestContext.CancellationToken).ConfigureAwait(false);
            Simulation prepared = await ScenarioSimulatorFactory.CreateAsync(live.UserSettings, selections, TestContext.CancellationToken).ConfigureAwait(false);

            Assert.AreEqual(live.RouteModel.Id, prepared.RouteModel.Id);
            Assert.AreEqual(live.PlayerPath.Id, prepared.PlayerPath.Id);
            Assert.AreEqual(0, prepared.GameTime);
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(true, true)]
        [CICondition(ConditionMode.Exclude, IgnoreMessage = "The fresh-process verifier smoke test runs only in local development.")]
        [Timeout(120000, CooperativeCancellation = true)]
        public async Task SimulatorVerifierRecoversDisposableJournalInFreshProcessesAsync(bool includeThrottle, bool sharedLayout)
        {
            string executable = ResolveVerifierExecutable();

            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SimulatorVerifierRecoversDisposableJournalInFreshProcessesAsync), [includeThrottle, sharedLayout], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string dataRoot = Path.GetDirectoryName(ModelFileResolver<ContentModel>.FolderPath(null));
            Guid sessionId = Guid.NewGuid();
            string sessionsRoot = Path.Combine(dataRoot, "Sessions");
            string sessionParent = sharedLayout ? Path.Combine(sessionsRoot, $"2026-12-21_06-11-42Z_{Guid.NewGuid():N}") : sessionsRoot;
            string sessionRoot = Path.Combine(sessionParent, sessionId.ToString("N"));
            string tornSession = Path.Combine(sessionRoot, "torn");
            Directory.CreateDirectory(sessionRoot);
            try
            {
                global::FreeTrainSimulator.Common.Calc.StaticRandom.MakeDeterministic();
                string profileName = "VerifierSmoke" + Guid.NewGuid().ToString("N");
                Simulation live = await CreateExploreAsync(false, false, false, Path.Combine(dataRoot, "NativeContent"),
                    TractionSwitchDevice.None, false, false, 3, profileName).ConfigureAwait(false);
                ProfileSelectionsModel selections = StartupSelections(live);
                ProfileUserSettingsModel settings = await PersistVerifierProfileAsync(live, dataRoot, token).ConfigureAwait(false);

                (string JournalPath, string BaselinePath) root = RetainedPair(sessionRoot, "0001");
                (string JournalPath, string BaselinePath) tip = RetainedPair(sessionRoot, "0002");
                double start = live.ClockTime;
                live.PlayerLocomotive.SetTrainBrakeValue(0.2f);
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, sessionId, Guid.NewGuid(), selections, token).ConfigureAwait(false);
                string checkpointPath = Path.Combine(dataRoot, $"Pinned {sessionId:N}{FileNameExtensions.SaveFile}");
                string handoffSave = Path.Combine(sessionRoot, "Handoff.save");
                string sameClockSave = Path.Combine(dataRoot, "SameClock.save");
                live.InitializeDrivingSession(selections, null);
                string laterSaveFolder = sharedLayout ? SaveFileResolver.GetSessionSaveFolder(dataRoot, live.DrivingSession.SessionId) : Path.Combine(dataRoot, "Saves");
                string laterSave = Path.Combine(Directory.CreateDirectory(laterSaveFolder).FullName, "Later.save");
                string earlierSave = Path.Combine(dataRoot, "Earlier.save");
                string differentSnapshot = Path.Combine(sessionRoot, "DifferentSnapshot.save");
                Guid handoffMarker = Guid.NewGuid();
                Guid restoredMarker = Guid.NewGuid();
                Guid firstStepMarker = Guid.NewGuid();
                Guid beforeLaterInput = Guid.NewGuid();
                Guid afterLaterInput = Guid.NewGuid();
                Guid afterUpdates = Guid.NewGuid();
                double handoffClock;
                (double Clock, double GameTime, float Speed, global::FreeTrainSimulator.Common.Position.WorldLocation Front, float Brake, float BrakePipePsi, bool Emergency)
                    handoffState, firstStepState, beforeState, afterState, afterUpdatesState;
                CommandJournalDrainResult drainResult;
                try
                {
                    global::FreeTrainSimulator.Common.Position.WorldLocation initialFront = live.PlayerLocomotive.Train.FrontLocation;
                    if (includeThrottle)
                    {
                        Assert.IsTrue(live.PlayerLocomotive.TryHandleRecordedReverserKey(true, () => { }));
                        live.PlayerLocomotive.SetTrainBrakeValue(0);
                        live.PlayerLocomotive.SetThrottlePercentWithSound(80);
                        for (int step = 0; step < 20; step++)
                        {
                            live.Update(0.125);
                            live.Update(0.25);
                        }
                        Assert.IsGreaterThan(0.05, live.PlayerLocomotive.Train.SpeedMpS, "Handoff must retain a moving train.");
                    }
                    live.PlayerLocomotive.SetTrainBrakeValue(0.3f);
                    live.PlayerLocomotive.SetTrainBrakeValue(0.35f);
                    if (includeThrottle)
                        live.PlayerLocomotive.SetThrottlePercentWithSound(25);
                    live.Update(0.25);
                    handoffClock = live.ClockTime;
                    live.PlayerLocomotive.SetTrainBrakeValue(0.55f);
                    if (includeThrottle)
                        live.PlayerLocomotive.SetThrottlePercentWithSound(55);
                    await PublishCheckpointAsync(handoffSave, handoffMarker, true).ConfigureAwait(false);
                    File.Copy(handoffSave, earlierSave);
                    File.Copy(Path.ChangeExtension(handoffSave, ".timeline"), Path.ChangeExtension(earlierSave, ".timeline"));
                    handoffState = ReadLiveMarkerState();
                    recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, tip.JournalPath, tip.BaselinePath, token).ConfigureAwait(false);
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(restoredMarker));
                    live.PlayerLocomotive.SetTrainBrakeValue(0.65f);
                    await PublishCheckpointAsync(differentSnapshot, handoffMarker, false).ConfigureAwait(false);
                    live.PlayerLocomotive.SetTrainBrakeValue(0.75f);
                    live.Update(0.5);
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(firstStepMarker));
                    firstStepState = ReadLiveMarkerState();
                    // The marker order, not the clock alone, must decide whether the later brake input is replayed.
                    await PublishCheckpointAsync(checkpointPath, beforeLaterInput, true).ConfigureAwait(false);
                    beforeState = ReadLiveMarkerState();
                    if (includeThrottle)
                    {
                        Assert.IsGreaterThan(0.05, beforeState.Speed, "The uninterrupted train must still be moving at the marker.");
                        Assert.IsGreaterThan(0.1, global::FreeTrainSimulator.Common.Position.WorldLocation.GetDistanceVector(initialFront, beforeState.Front).Length(),
                            "The train front must move from its starting position.");
                    }
                    live.PlayerLocomotive.SetTrainBrakeValue(0.85f);
                    await PublishCheckpointAsync(sameClockSave, afterLaterInput, true).ConfigureAwait(false);
                    afterState = ReadLiveMarkerState();
                    if (includeThrottle)
                        live.PlayerLocomotive.SetThrottlePercentWithSound(80);
                    live.Update(0.0625);
                    live.Update(0.1875);
                    await PublishCheckpointAsync(laterSave, afterUpdates, true).ConfigureAwait(false);
                    afterUpdatesState = ReadLiveMarkerState();
                }
                finally
                {
                    drainResult = await recording.StopAsync().ConfigureAwait(false);
                }
                Assert.IsTrue(drainResult.CompletedCleanly);
                Assert.AreEqual(0.75f, beforeState.Brake, 0.001f);
                Assert.AreEqual(0.85f, afterState.Brake, 0.001f);
                ILookup<Guid, SaveTimelineCheckpoint> checkpoints = await SaveTimelineCatalog.DiscoverAsync(dataRoot,
                    RecoveryCatalog.DiscoverCandidates(Path.Combine(dataRoot, "Sessions")), token).ConfigureAwait(false);
                SaveTimelineCheckpoint listedCheckpoint = checkpoints[sessionId].Single(candidate => candidate.SavePath == checkpointPath);
                Assert.AreEqual(checkpointPath, listedCheckpoint.SavePath);
                Assert.IsTrue(listedCheckpoint.HasMarkerLink);
                string recoveryRoot = Path.Combine(dataRoot, "Sessions");
                File.SetLastWriteTimeUtc(earlierSave, DateTime.UtcNow.AddMinutes(1)); // File time cannot decide marker order.
                await AssertSaveRangeAsync(sameClockSave, beforeState, afterState).ConfigureAwait(false);
                await AssertSaveRangeAsync(checkpointPath, handoffState, beforeState).ConfigureAwait(false);
                await AssertSaveRangeAsync(laterSave, afterState, afterUpdatesState).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayFromPreviousBoundJournalMarkerAsync(earlierSave, dataRoot, recoveryRoot, profileName,
                    (_, _) => throw new AssertFailedException("A later save cannot be used as the range start."), token)).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayBoundJournalMarkerAsync(checkpointPath, recoveryRoot, "Other profile",
                    (_, _) => throw new AssertFailedException("A mismatched profile must not initialize a simulator."), token)).ConfigureAwait(false);

                string interruptedRoot = Path.Combine(dataRoot, "InterruptedRecovery");
                string interruptedSession = Path.Combine(interruptedRoot, sessionId.ToString("N"));
                Directory.CreateDirectory(interruptedSession);
                foreach (string source in Directory.EnumerateFiles(sessionRoot))
                    File.Copy(source, Path.Combine(interruptedSession, Path.GetFileName(source)));
                using (FileStream interruptedTip = File.Open(Path.Combine(interruptedSession, Path.GetFileName(tip.JournalPath)), FileMode.Open, FileAccess.Write))
                    interruptedTip.SetLength(interruptedTip.Length - 1);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayBoundJournalMarkerAsync(checkpointPath, interruptedRoot, profileName,
                    (_, _) => throw new AssertFailedException("A torn marker batch must not initialize a simulator."), token)).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayFromPreviousBoundJournalMarkerAsync(laterSave, dataRoot, interruptedRoot, profileName,
                    (_, _) => throw new AssertFailedException("A torn range must not initialize a simulator."), token)).ConfigureAwait(false);

                Directory.CreateDirectory(tornSession);

                foreach (string source in Directory.EnumerateFiles(sessionRoot))
                    File.Copy(source, Path.Combine(tornSession, Path.GetFileName(source)));

                await File.AppendAllTextAsync(Path.Combine(tornSession, "0002.journal"), "x", token).ConfigureAwait(false);

                string damagedSession = Path.Combine(sessionRoot, "damaged");
                Directory.CreateDirectory(damagedSession);
                foreach (string source in Directory.EnumerateFiles(tornSession))
                    File.Copy(source, Path.Combine(damagedSession, Path.GetFileName(source)));
                using (FileStream suffix = File.Open(Path.Combine(damagedSession, "0002.journal"), FileMode.Append))
                    suffix.Write(new byte[7]); // Complete the invalid frame prefix, rather than leaving a torn tail.

                string missingBaselineSession = Path.Combine(sessionRoot, "missing-baseline");
                Directory.CreateDirectory(missingBaselineSession);
                foreach (string source in Directory.EnumerateFiles(damagedSession))
                    File.Copy(source, Path.Combine(missingBaselineSession, Path.GetFileName(source)));
                File.WriteAllBytes(Path.Combine(missingBaselineSession, "0003.journal"), []);
                string damagedRecoveryRoot = Path.Combine(dataRoot, "DamagedRecovery");
                string missingBaselineCandidate = Path.Combine(damagedRecoveryRoot, sessionId.ToString("N"));
                Directory.CreateDirectory(missingBaselineCandidate);
                foreach (string source in Directory.EnumerateFiles(missingBaselineSession))
                    File.Copy(source, Path.Combine(missingBaselineCandidate, Path.GetFileName(source)));
                Assert.IsEmpty(RecoveryCatalog.DiscoverCandidates(damagedRecoveryRoot));
                Assert.IsFalse(RecoveryCatalog.DiscoverTimelineCandidates(damagedRecoveryRoot).Single().RecoverAvailable);
                InvalidOperationException reachedInitializer = new InvalidOperationException("The intact marker reached simulator initialization.");
                InvalidOperationException failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => CommandLog.ReplayBoundJournalMarkerAsync(
                    checkpointPath, damagedRecoveryRoot, profileName, (_, _) => throw reachedInitializer, token)).ConfigureAwait(false);
                Assert.AreSame(reachedInitializer, failure);

                string[] inputs = Directory.EnumerateFiles(sessionRoot, "*", SearchOption.AllDirectories)
                    .Concat(Directory.EnumerateFiles(interruptedSession)).Concat(Directory.EnumerateFiles(missingBaselineCandidate))
                    .Append(checkpointPath).Append(Path.ChangeExtension(checkpointPath, ".timeline")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                Dictionary<string, byte[]> hashes = new Dictionary<string, byte[]>(inputs.Length);
                foreach (string file in inputs)
                    hashes.Add(file, SHA256.HashData(await File.ReadAllBytesAsync(file, token).ConfigureAwait(false)));

                VerifierProcessResult exactHandoff = await RunVerifierAsync(executable, dataRoot, sessionRoot, sessionId.ToString("N"), 0.75, handoffClock, 0.35, false, profileName, token).ConfigureAwait(false);
                AssertVerifierResult(exactHandoff, 0, handoffClock, 0.35, false, 0.75, []);

                double expectedClock = beforeState.Clock + 0.125;
                VerifierProcessResult match = await RunVerifierAsync(executable, dataRoot, sessionRoot, sessionId.ToString("N"), 0.125, expectedClock, 0.85, false, profileName, token).ConfigureAwait(false);
                AssertVerifierResult(match, 0, expectedClock, 0.85, false, 0.125, []);

                VerifierProcessResult mismatch = await RunVerifierAsync(executable, dataRoot, sessionRoot, ".", 0.125, expectedClock, 0.75, false, profileName, token).ConfigureAwait(false);
                AssertVerifierResult(mismatch, 1, expectedClock, 0.85, false, 0.125, ["brake"]);

                VerifierProcessResult multipleMismatches = await RunVerifierAsync(executable, dataRoot, sessionRoot, ".", 0.125, expectedClock + 1, 0.75, true, profileName, token).ConfigureAwait(false);
                AssertVerifierResult(multipleMismatches, 1, expectedClock, 0.85, false, 0.125, ["cutoffClock", "brake", "tornTail"]);

                VerifierProcessResult torn = await RunVerifierAsync(executable, dataRoot, sessionRoot, Path.GetRelativePath(sessionRoot, tornSession), 0.125, expectedClock, 0.85, true, profileName, token).ConfigureAwait(false);
                AssertVerifierResult(torn, 0, expectedClock, 0.85, true, 0.125, []);

                VerifierProcessResult interrupted = await RunVerifierAsync(executable, dataRoot, sessionRoot, interruptedSession, 0, handoffClock, 0.35, true, profileName, token).ConfigureAwait(false);
                AssertVerifierResult(interrupted, 0, handoffClock, 0.35, true, 0, []);

                string relativeDataRoot = Path.GetRelativePath(sessionRoot, dataRoot);
                VerifierProcessResult inspected = await RunVerifierProcessAsync(executable, sessionRoot,
                    ["inspect-journal", sessionId.ToString("N"), "--profile", profileName, "--data-root", relativeDataRoot, "--json"], token).ConfigureAwait(false);
                AssertVerifierResult(inspected, 0, start, 0.2, false, 10, null);

                AssertMarker(await InspectMarkerAsync(beforeLaterInput, []).ConfigureAwait(false), beforeLaterInput, beforeState);
                AssertMarker(await InspectMarkerAsync(afterLaterInput, []).ConfigureAwait(false), afterLaterInput, afterState);
                AssertMarker(await InspectMarkerAsync(beforeLaterInput, ["--from-segment", "2"]).ConfigureAwait(false), beforeLaterInput, beforeState);
                AssertMarker(await InspectMarkerAsync(afterUpdates, []).ConfigureAwait(false), afterUpdates, afterUpdatesState);
                AssertMarker(await InspectMarkerAsync(afterUpdates, ["--from-segment", "2"]).ConfigureAwait(false), afterUpdates, afterUpdatesState);
                VerifierProcessResult interim = await InspectMarkerAsync(afterUpdates, ["--use-interim-checkpoints"]).ConfigureAwait(false);
                AssertMarker(interim, afterUpdates, afterUpdatesState);
                using (JsonDocument document = JsonDocument.Parse(interim.StandardOutput))
                {
                    JsonElement diagnostics = document.RootElement.GetProperty("diagnostics");
                    Assert.IsTrue(diagnostics.GetProperty("earlierHistoryVerified").GetBoolean());
                    Assert.IsTrue(diagnostics.GetProperty("fellBackToOrigin").GetBoolean());
                    Assert.AreEqual(JsonValueKind.Null, diagnostics.GetProperty("interimCheckpointBatch").ValueKind);
                }
                string[] trustedStart = ["--from-trusted-segment", "2"];
                VerifierProcessResult trustedMarker = await InspectMarkerAsync(beforeLaterInput, trustedStart).ConfigureAwait(false);
                AssertMarker(trustedMarker, beforeLaterInput, beforeState);
                using (JsonDocument document = JsonDocument.Parse(trustedMarker.StandardOutput))
                {
                    JsonElement diagnostics = document.RootElement.GetProperty("diagnostics");
                    Assert.AreEqual(2, diagnostics.GetProperty("trustedSegment").GetInt32());
                    Assert.IsFalse(diagnostics.GetProperty("earlierHistoryVerified").GetBoolean());
                    long frameBytes = diagnostics.GetProperty("journalFrameBytes").GetInt64();
                    Assert.IsTrue(frameBytes > 0);
                    Assert.IsTrue(diagnostics.GetProperty("spoolBytes").GetInt64() > frameBytes);
                }
                AssertMarker(await InspectMarkerAsync(firstStepMarker, trustedStart).ConfigureAwait(false), firstStepMarker, firstStepState);
                Assert.AreNotEqual(0, (await InspectMarkerAsync(afterUpdates, [.. trustedStart, "--from-segment", "2"]).ConfigureAwait(false)).ExitCode);
                Assert.AreNotEqual(0, (await InspectMarkerAsync(afterUpdates, ["--from-trusted-segment", "1"]).ConfigureAwait(false)).ExitCode);
                Assert.AreEqual(3, (await InspectMarkerAsync(afterUpdates, ["--from-trusted-segment", "3"]).ConfigureAwait(false)).ExitCode);
                string[] pinnedStart = ["--from-save", handoffSave];
                AssertMarker(await InspectMarkerAsync(restoredMarker, []).ConfigureAwait(false), restoredMarker, handoffState);
                AssertMarker(await InspectMarkerAsync(restoredMarker, pinnedStart).ConfigureAwait(false), restoredMarker, handoffState);
                AssertMarker(await InspectMarkerAsync(firstStepMarker, []).ConfigureAwait(false), firstStepMarker, firstStepState);
                AssertMarker(await InspectMarkerAsync(firstStepMarker, pinnedStart).ConfigureAwait(false), firstStepMarker, firstStepState);
                AssertMarker(await InspectMarkerAsync(afterLaterInput, pinnedStart).ConfigureAwait(false), afterLaterInput, afterState);
                AssertMarker(await InspectMarkerAsync(afterUpdates, pinnedStart).ConfigureAwait(false), afterUpdates, afterUpdatesState);

                VerifierProcessResult nonBoundaryStart = await InspectMarkerAsync(afterLaterInput, ["--from-save", checkpointPath]).ConfigureAwait(false);
                Assert.AreEqual(3, nonBoundaryStart.ExitCode, nonBoundaryStart.StandardOutput);
                Assert.Contains("not at an exact recorded handoff", nonBoundaryStart.StandardOutput);
                VerifierProcessResult wrongSnapshot = await InspectMarkerAsync(afterLaterInput, ["--from-save", differentSnapshot]).ConfigureAwait(false);
                Assert.AreEqual(3, wrongSnapshot.ExitCode, wrongSnapshot.StandardOutput);
                Assert.Contains("does not match the retained handoff snapshot", wrongSnapshot.StandardOutput);
                VerifierProcessResult tornPinnedReplay = await RunVerifierProcessAsync(executable, sessionRoot,
                    ["inspect-marker", interruptedSession, "--checkpoint", afterUpdates.ToString("D"), .. pinnedStart,
                        "--profile", profileName, "--data-root", relativeDataRoot, "--json"], token).ConfigureAwait(false);
                Assert.AreEqual(3, tornPinnedReplay.ExitCode, tornPinnedReplay.StandardOutput);
                Assert.Contains("unique committed save marker", tornPinnedReplay.StandardOutput);
                VerifierProcessResult boundMarker = await InspectBoundSaveAsync(checkpointPath).ConfigureAwait(false);
                Assert.AreEqual(0, boundMarker.ExitCode, boundMarker.StandardOutput);
                using (JsonDocument document = JsonDocument.Parse(boundMarker.StandardOutput))
                    Assert.AreEqual(beforeLaterInput, document.RootElement.GetProperty("actual").GetProperty("checkpointId").GetGuid());

                string replacedSave = Path.Combine(sessionRoot, "replaced.save");
                byte[] originalSave = await File.ReadAllBytesAsync(checkpointPath, token).ConfigureAwait(false);
                originalSave[0] ^= 1;
                await File.WriteAllBytesAsync(replacedSave, originalSave, token).ConfigureAwait(false);
                File.Copy(Path.ChangeExtension(checkpointPath, FileNameExtensions.TimelineFile), Path.ChangeExtension(replacedSave, FileNameExtensions.TimelineFile));
                VerifierProcessResult replacedMarker = await InspectBoundSaveAsync(replacedSave).ConfigureAwait(false);
                Assert.AreEqual(3, replacedMarker.ExitCode, replacedMarker.StandardOutput);
                Assert.Contains("save bytes do not match", replacedMarker.StandardOutput);
                VerifierProcessResult replacedStart = await InspectMarkerAsync(afterUpdates, ["--from-save", replacedSave]).ConfigureAwait(false);
                Assert.AreEqual(3, replacedStart.ExitCode, replacedStart.StandardOutput);
                Assert.Contains("save bytes do not match", replacedStart.StandardOutput);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayBoundJournalMarkerAsync(replacedSave, recoveryRoot, profileName,
                    (_, _) => throw new AssertFailedException("A mismatched save must not initialize a simulator."), token)).ConfigureAwait(false);
                string undecodableSave = Path.Combine(dataRoot, "undecodable.save");
                byte[] malformed = [0x01];
                await File.WriteAllBytesAsync(undecodableSave, malformed, token).ConfigureAwait(false);
                await GameSaveFile.PublishMarkerTimelineLinkAsync(undecodableSave, sessionId, beforeLaterInput, SHA256.HashData(malformed), token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayBoundJournalMarkerAsync(undecodableSave, recoveryRoot, profileName,
                    (_, _) => throw new AssertFailedException("An unreadable checkpoint must not initialize a simulator."), token)).ConfigureAwait(false);

                Task<VerifierProcessResult> InspectBoundSaveAsync(string save) => RunVerifierProcessAsync(executable, sessionRoot,
                    ["inspect-marker", save, "--profile", profileName, "--data-root", relativeDataRoot, "--json"], token);

                VerifierProcessResult missingMarker = await InspectMarkerAsync(Guid.NewGuid(), []).ConfigureAwait(false);
                Assert.AreEqual(3, missingMarker.ExitCode, missingMarker.StandardOutput);
                Assert.AreEqual(string.Empty, missingMarker.StandardError);
                using (JsonDocument document = JsonDocument.Parse(missingMarker.StandardOutput))
                {
                    JsonElement result = document.RootElement;
                    Assert.AreEqual("fts-verify/marker-v1", result.GetProperty("schema").GetString());
                    Assert.AreEqual("inspect-marker", result.GetProperty("command").GetString());
                    Assert.AreEqual("error", result.GetProperty("outcome").GetString());
                    Assert.AreEqual(3, result.GetProperty("exitCode").GetInt32());
                    Assert.AreEqual(JsonValueKind.Null, result.GetProperty("actual").ValueKind);
                    Assert.Contains("unique committed save marker", result.GetProperty("message").GetString());
                }

                Task<VerifierProcessResult> InspectMarkerAsync(Guid checkpointId, string[] segmentOption) => RunVerifierProcessAsync(executable, sessionRoot,
                    ["inspect-marker", sessionId.ToString("N"), "--checkpoint", checkpointId.ToString("D"), .. segmentOption,
                        "--profile", profileName, "--data-root", relativeDataRoot, "--json"], token);

                async Task PublishCheckpointAsync(string path, Guid marker, bool captureMarker)
                {
                    GameSaveState checkpoint = new GameSaveState
                    {
                        Metadata = new GameSaveHeader { Path = live.PathName, InitialLocation = live.InitialLocation, GameTime = live.GameTime },
                        Payload = new GameSavePayload
                        {
                            ProfileSelections = selections,
                            Simulator = await live.Snapshot().ConfigureAwait(false),
                            Viewer = new ViewerSaveState
                            {
                                PlayerTrainIndex = live.Trains.IndexOf(live.OriginalPlayerTrain),
                                PlayerLocomotiveIndex = live.OriginalPlayerTrain.Cars.IndexOf(live.PlayerLocomotive),
                            },
                        },
                    };
                    byte[] digest = await GameSaveFile.PublishNewWithDigestAsync(path, checkpoint, token).ConfigureAwait(false);
                    await GameSaveFile.PublishMarkerTimelineLinkAsync(path, sessionId, marker, digest, token).ConfigureAwait(false);
                    if (captureMarker)
                        Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                }

                (double Clock, double GameTime, float Speed, global::FreeTrainSimulator.Common.Position.WorldLocation Front, float Brake, float BrakePipePsi, bool Emergency) ReadLiveMarkerState() =>
                    (live.ClockTime, live.GameTime, live.PlayerLocomotive.Train.SpeedMpS, live.PlayerLocomotive.Train.FrontLocation,
                        live.PlayerLocomotive.TrainBrakeController.CurrentValue, live.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI,
                        live.PlayerLocomotive.TrainBrakeController.TCSEmergencyBraking);

                async Task AssertSaveRangeAsync(string destination,
                    (double Clock, double GameTime, float Speed, global::FreeTrainSimulator.Common.Position.WorldLocation Front, float Brake, float BrakePipePsi, bool Emergency) startState,
                    (double Clock, double GameTime, float Speed, global::FreeTrainSimulator.Common.Position.WorldLocation Front, float Brake, float BrakePipePsi, bool Emergency) endState)
                {
                    Simulation replay = await CommandLog.ReplayFromPreviousBoundJournalMarkerAsync(destination, dataRoot, recoveryRoot, profileName,
                        (origin, cancellationToken) => InitializeRetainedRecoveryAsync(live, origin, cancellationToken), token).ConfigureAwait(false);
                    Assert.AreEqual(ReplayPlaybackState.Running, replay.Log.Status);
                    Assert.IsFalse(replay.Log.JournalTakeoverReady);
                    AssertState(startState);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.IsTrue(replay.Log.JournalTakeoverReady);
                    AssertState(endState);

                    void AssertState((double Clock, double GameTime, float Speed, global::FreeTrainSimulator.Common.Position.WorldLocation Front, float Brake, float BrakePipePsi, bool Emergency) expected)
                    {
                        Assert.AreEqual(expected.Clock, replay.ClockTime);
                        Assert.AreEqual(expected.GameTime, replay.GameTime);
                        Assert.AreEqual(expected.Speed, replay.PlayerLocomotive.Train.SpeedMpS, 0.001f);
                        Assert.AreEqual(expected.Front, replay.PlayerLocomotive.Train.FrontLocation);
                        Assert.AreEqual(expected.Brake, replay.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                        Assert.AreEqual(expected.BrakePipePsi, replay.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI, 0.001f);
                        Assert.AreEqual(expected.Emergency, replay.PlayerLocomotive.TrainBrakeController.TCSEmergencyBraking);
                    }
                }

                static void AssertMarker(VerifierProcessResult marker, Guid checkpointId,
                    (double Clock, double GameTime, float Speed, global::FreeTrainSimulator.Common.Position.WorldLocation Front, float Brake, float BrakePipePsi, bool Emergency) expected)
                {
                    Assert.AreEqual(0, marker.ExitCode, marker.StandardOutput);
                    Assert.AreEqual(string.Empty, marker.StandardError);
                    using (JsonDocument document = JsonDocument.Parse(marker.StandardOutput))
                    {
                        JsonElement result = document.RootElement;
                        Assert.AreEqual("fts-verify/marker-v1", result.GetProperty("schema").GetString());
                        Assert.AreEqual("inspect-marker", result.GetProperty("command").GetString());
                        Assert.AreEqual("inspected", result.GetProperty("outcome").GetString());
                        Assert.AreEqual(0, result.GetProperty("exitCode").GetInt32());
                        Assert.AreEqual(JsonValueKind.Null, result.GetProperty("expected").ValueKind);
                        JsonElement actual = result.GetProperty("actual");
                        Assert.AreEqual(checkpointId, actual.GetProperty("checkpointId").GetGuid());
                        Assert.AreEqual(expected.Clock, actual.GetProperty("clock").GetDouble(), 0);
                        Assert.AreEqual(expected.GameTime, actual.GetProperty("gameTime").GetDouble(), 0);
                        Assert.AreEqual(expected.Emergency, actual.GetProperty("tcsEmergencyBraking").GetBoolean());
                        Assert.AreEqual(expected.Speed, actual.GetProperty("speedMetersPerSecond").GetSingle(), 0.0001f, $"Speed: {actual}");
                        Assert.AreEqual(expected.Front.TileX, actual.GetProperty("tileX").GetInt32());
                        Assert.AreEqual(expected.Front.TileZ, actual.GetProperty("tileZ").GetInt32());
                        Assert.AreEqual(expected.Front.Location.X, actual.GetProperty("x").GetSingle(), 0.001f, $"Front X: {actual}");
                        Assert.AreEqual(expected.Front.Location.Y, actual.GetProperty("y").GetSingle(), 0.001f, $"Front Y: {actual}");
                        Assert.AreEqual(expected.Front.Location.Z, actual.GetProperty("z").GetSingle(), 0.001f, $"Front Z: {actual}");
                        Assert.AreEqual(expected.Brake, actual.GetProperty("brake").GetSingle(), 0.001f, $"Brake controller: {actual}");
                        Assert.AreEqual(expected.BrakePipePsi, actual.GetProperty("brakePipePsi").GetSingle(), 0.001f, $"Brake pipe: {actual}");
                    }
                }

                GameSaveState pinned = await GameSaveFile.ReadAsync(listedCheckpoint.SavePath, token).ConfigureAwait(false);
                Simulation resumed = await RestoreExploreSaveAsync(settings, pinned, token).ConfigureAwait(false);
                Assert.AreEqual(beforeState.Clock, resumed.ClockTime, 1e-6, "Pinned Resume must not apply the journal rewind.");
                Assert.AreEqual(0.75f, resumed.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f, "Pinned Resume must not apply the later journal input.");

                resumed.Log.NoteStandaloneExploreResume(pinned.Payload.ProfileSelections.StartTime.ToTimeSpan().TotalSeconds);
                Assert.IsTrue(resumed.Log.JournalOnlyReplay);
                string resumedReplayPath = Path.ChangeExtension(listedCheckpoint.SavePath, FileNameExtensions.ReplayFile);
                Assert.IsFalse(await resumed.Log.CaptureDurableJournalSaveMarkerAsync(Guid.NewGuid()).ConfigureAwait(false));
                Assert.ThrowsExactly<NotSupportedException>(() => resumed.Log.CaptureReplaySave(resumedReplayPath, resumed.ClockTime));

                (string JournalPath, string BaselinePath) resumedPair = RetainedPair(sessionRoot, "resumed");
                CommandJournalRecording resumedRecording = await resumed.Log.StartRecoverableCommandJournalRecordingAsync(resumedPair.JournalPath,
                    resumedPair.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), pinned.Payload.ProfileSelections, token).ConfigureAwait(false);
                try
                {
                    resumed.PlayerLocomotive.SetTrainBrakeValue(0.6f);
                    resumed.Update(0.1);
                    Assert.IsEmpty(resumed.Log.ReplayHistory, "Resume without a prefix must not accumulate a legacy replay suffix.");
                    Guid resumedMarker = Guid.NewGuid();
                    Assert.IsTrue(resumed.Log.CaptureJournalSaveMarker(resumedMarker));
                    Assert.IsTrue((await resumedRecording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                    Simulation resumedReplay = await CommandLog.ReplayCommandJournalToMarkerAsync([resumedPair], resumedMarker,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(resumed, selections, cancellation), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(resumedReplay, token).ConfigureAwait(false);
                    Assert.AreEqual(resumed.ClockTime, resumedReplay.ClockTime);
                    Assert.AreEqual(0.6f, resumedReplay.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                }
                finally
                {
                    await resumedRecording.StopAsync().ConfigureAwait(false);
                }

                Simulation desktopReplay = await CommandLog.ReplayBoundJournalMarkerAsync(checkpointPath, recoveryRoot, profileName,
                    (launch, cancellation) => InitializeRetainedRecoveryAsync(live, launch, cancellation), token).ConfigureAwait(false);
                Assert.IsTrue(desktopReplay.Log.ReplayOwnsInput);
                Assert.IsLessThan(beforeState.Clock, desktopReplay.ClockTime);
                string duringReplayPath = Path.Combine(dataRoot, "during-replay.save");
                string replaySidecar = Path.ChangeExtension(duringReplayPath, FileNameExtensions.ReplayFile);
                GameSaveState duringReplay = new GameSaveState
                {
                    Metadata = new GameSaveHeader { Path = desktopReplay.PathName, InitialLocation = desktopReplay.InitialLocation },
                    Payload = new GameSavePayload
                    {
                        ProfileSelections = pinned.Payload.ProfileSelections,
                        Simulator = await desktopReplay.Snapshot().ConfigureAwait(false),
                        Viewer = new ViewerSaveState
                        {
                            PlayerTrainIndex = desktopReplay.Trains.IndexOf(desktopReplay.OriginalPlayerTrain),
                            PlayerLocomotiveIndex = desktopReplay.OriginalPlayerTrain.Cars.IndexOf(desktopReplay.PlayerLocomotive),
                        },
                    },
                };
                Assert.IsFalse(desktopReplay.Log.CaptureJournalSaveMarker(Guid.NewGuid()));
                Assert.ThrowsExactly<NotSupportedException>(() => desktopReplay.Log.CaptureReplaySave(replaySidecar, duringReplay.Payload.Simulator.ClockTime));
                await GameSaveFile.PublishNewAsync(duringReplayPath, duringReplay, token).ConfigureAwait(false);
                Assert.IsFalse(File.Exists(replaySidecar));
                Assert.IsFalse(File.Exists(Path.ChangeExtension(duringReplayPath, FileNameExtensions.TimelineFile)));
                await CommandJournalRecovery.AdvanceToMarkerAsync(desktopReplay, token).ConfigureAwait(false);
                Assert.IsTrue(desktopReplay.Log.JournalTakeoverReady);
                Assert.AreEqual(beforeState.Clock, desktopReplay.ClockTime);
                Assert.AreEqual(beforeState.Brake, desktopReplay.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                string packPath = Path.Combine(sessionRoot, "portable.savepack");
                string importedRoot = Directory.CreateDirectory(Path.Combine(sessionRoot, "imported")).FullName;
                await CommandLog.ExportCheckpointSavePackAsync(checkpointPath, packPath, recoveryRoot, token).ConfigureAwait(false);
                await SavePackFile.ImportAsync(packPath, importedRoot, token).ConfigureAwait(false);
                string importedSave = Path.Combine(importedRoot, Path.GetFileName(checkpointPath));
                string importedReplay = Path.ChangeExtension(importedSave, FileNameExtensions.JournalReplayFile);
                Assert.IsTrue(File.Exists(importedReplay));
                string absentRecovery = Path.Combine(importedRoot, "Sessions");
                string repack = Path.Combine(sessionRoot, "repacked.savepack");
                await CommandLog.ExportCheckpointSavePackAsync(importedSave, repack, absentRecovery, token).ConfigureAwait(false);
                string reimportRoot = Directory.CreateDirectory(Path.Combine(sessionRoot, "reimported")).FullName;
                await SavePackFile.ImportAsync(repack, reimportRoot, token).ConfigureAwait(false);
                string reimportedSave = Path.Combine(reimportRoot, Path.GetFileName(checkpointPath));
                Assert.AreEqual(profileName, await CommandLog.ReadPortableCheckpointProfileAsync(reimportedSave, token).ConfigureAwait(false));
                Simulation imported = await CommandLog.ReplayBoundJournalMarkerAsync(reimportedSave, absentRecovery, profileName, true, (launch, cancellation) => InitializeRetainedRecoveryAsync(live, launch, cancellation), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(imported, token).ConfigureAwait(false);
                Assert.AreEqual(beforeState.Clock, imported.ClockTime);
                Assert.AreEqual(beforeState.Brake, imported.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.IsFalse(Directory.Exists(absentRecovery));

                string extracted = Directory.CreateDirectory(Path.Combine(importedRoot, "extracted")).FullName;
                await ZipFile.ExtractToDirectoryAsync(Path.ChangeExtension(reimportedSave, FileNameExtensions.JournalReplayFile), extracted, TestContext.CancellationToken).ConfigureAwait(false);
                (string JournalPath, string BaselinePath)[] packedPairs = [RetainedPair(extracted, "0001"), RetainedPair(extracted, "0002")];
                Assert.IsLessThan(new FileInfo(tip.JournalPath).Length, new FileInfo(packedPairs[1].JournalPath).Length);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayCommandJournalToMarkerAsync(packedPairs, afterLaterInput, (_, _) => throw new AssertFailedException("The later marker must not be exported."), token)).ConfigureAwait(false);
                byte[] originalRepack = await File.ReadAllBytesAsync(repack, token).ConfigureAwait(false);
                ZipArchive archive;
                await using (archive = await ZipFile.OpenAsync(importedReplay, ZipArchiveMode.Update, TestContext.CancellationToken).ConfigureAwait(false))
                {
                    using (Stream journal = await archive.GetEntry("0002.journal").OpenAsync(TestContext.CancellationToken).ConfigureAwait(false))
                    {
                        journal.Position = journal.Length;
                        journal.WriteByte(0);
                    }
                }
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ExportCheckpointSavePackAsync(importedSave, repack, recoveryRoot, token)).ConfigureAwait(false);
                Assert.AreSequenceEqual(originalRepack, await File.ReadAllBytesAsync(repack, token).ConfigureAwait(false));
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayBoundJournalMarkerAsync(importedSave, recoveryRoot, profileName, true,
                    (_, _) => throw new AssertFailedException("A portable tail after the marker must not start playback."), token)).ConfigureAwait(false);

                await File.WriteAllBytesAsync(importedReplay, [0], token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ExportCheckpointSavePackAsync(importedSave, repack, recoveryRoot, token)).ConfigureAwait(false);
                Assert.AreSequenceEqual(originalRepack, await File.ReadAllBytesAsync(repack, token).ConfigureAwait(false));
                string withoutReplay = Path.Combine(sessionRoot, "without-replay.savepack");
                string legacyReplay = Path.ChangeExtension(importedSave, FileNameExtensions.ReplayFile);
                CommandLog legacyLog = new CommandLog(desktopReplay);
                await legacyLog.CaptureReplaySave(legacyReplay, beforeState.Clock).PublishAsync(token).ConfigureAwait(false);
                await SavePackFile.ExportAsync(withoutReplay, importedSave, token).ConfigureAwait(false);

                await using (archive = await ZipFile.OpenReadAsync(withoutReplay, TestContext.CancellationToken).ConfigureAwait(false))
                {
                    Assert.IsNotNull(archive.GetEntry(Path.GetFileName(importedSave)));
                    Assert.IsNotNull(archive.GetEntry(Path.GetFileName(legacyReplay)));
                    Assert.IsNull(archive.GetEntry(Path.GetFileName(importedReplay)));
                }
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayBoundJournalMarkerAsync(importedSave, recoveryRoot, profileName, true,
                    (_, _) => throw new AssertFailedException("Invalid portable data must not start playback."), token)).ConfigureAwait(false);
                Simulation local = await CommandLog.ReplayBoundJournalMarkerAsync(importedSave, recoveryRoot, profileName,
                    (launch, cancellation) => InitializeRetainedRecoveryAsync(live, launch, cancellation), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(local, token).ConfigureAwait(false);
                Assert.AreEqual(beforeState.Clock, local.ClockTime);
                File.Delete(importedReplay);
                GameSaveState importedSnapshot = await GameSaveFile.ReadAsync(importedSave, token).ConfigureAwait(false);
                Simulation importedResume = await RestoreExploreSaveAsync(settings, importedSnapshot, token).ConfigureAwait(false);
                Assert.AreEqual(beforeState.Clock, importedResume.ClockTime);
                Assert.IsFalse(importedResume.Log.ReplayOwnsInput);

                (string branchJournal, string branchBaseline) = RetainedPair(dataRoot, "marker-takeover");
                CommandJournalRecording markerBranch = await desktopReplay.Log.BranchRecoveredCommandJournalAsync(branchJournal, branchBaseline,
                    Guid.NewGuid(), token).ConfigureAwait(false);
                try
                {
                    Assert.IsFalse(desktopReplay.Log.ReplayOwnsInput);
                    desktopReplay.PlayerLocomotive.SetTrainBrakeValue(0.7f);
                    Assert.IsTrue(markerBranch.RecordingActive);
                    Assert.IsTrue((await markerBranch.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                }
                finally
                {
                    await markerBranch.StopAsync().ConfigureAwait(false);
                }

                GameSaveState savedPrefix = await GameSaveFile.ReadAsync(duringReplayPath, token).ConfigureAwait(false);
                Simulation resumedPrefix = await RestoreExploreSaveAsync(settings, savedPrefix, token).ConfigureAwait(false);
                Assert.AreEqual(start, resumedPrefix.ClockTime);
                Assert.IsFalse(resumedPrefix.Log.ReplayOwnsInput);
                Assert.AreEqual(0.2f, resumedPrefix.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                resumedPrefix.Update(0.25);
                Assert.AreEqual(0.2f, resumedPrefix.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);

                VerifierProcessResult inspectedTorn = await RunVerifierProcessAsync(executable, sessionRoot,
                    ["inspect-journal", "torn", "--margin", "0.125", "--profile", profileName, "--data-root", relativeDataRoot, "--json"], token).ConfigureAwait(false);
                AssertVerifierResult(inspectedTorn, 0, expectedClock, 0.85, true, 0.125, null);

                VerifierProcessResult damagedRecovery = await RunVerifierProcessAsync(executable, sessionRoot,
                    ["inspect-journal", "damaged", "--profile", profileName, "--data-root", relativeDataRoot, "--json"], token).ConfigureAwait(false);
                Assert.AreEqual(3, damagedRecovery.ExitCode, damagedRecovery.StandardOutput);
                VerifierProcessResult intactMarker = await RunVerifierProcessAsync(executable, sessionRoot,
                    ["inspect-marker", "missing-baseline", "--checkpoint", beforeLaterInput.ToString("D"), "--profile", profileName, "--data-root", relativeDataRoot, "--json"], token).ConfigureAwait(false);
                Assert.AreEqual(0, intactMarker.ExitCode, intactMarker.StandardOutput);
                using (JsonDocument document = JsonDocument.Parse(intactMarker.StandardOutput))
                {
                    JsonElement actual = document.RootElement.GetProperty("actual");
                    Assert.AreEqual(beforeLaterInput, actual.GetProperty("checkpointId").GetGuid());
                    Assert.AreEqual(beforeState.Clock, actual.GetProperty("clock").GetDouble(), 1e-6);
                    Assert.AreEqual(0.75, actual.GetProperty("brake").GetDouble(), 0.001);
                }

                VerifierProcessResult shortenedId = await RunVerifierProcessAsync(executable, sessionRoot,
                    ["inspect-journal", sessionId.ToString("N")[..30], "--data-root", relativeDataRoot, "--json"], token).ConfigureAwait(false);
                Assert.AreEqual(3, shortenedId.ExitCode, shortenedId.StandardOutput);
                using (JsonDocument document = JsonDocument.Parse(shortenedId.StandardOutput))
                {
                    JsonElement result = document.RootElement;
                    Assert.AreEqual("fts-verify/journal-v1", result.GetProperty("schema").GetString());
                    Assert.AreEqual("error", result.GetProperty("outcome").GetString());
                    Assert.AreEqual(3, result.GetProperty("exitCode").GetInt32());
                    Assert.Contains("full 32 hexadecimal characters", result.GetProperty("message").GetString());
                    AssertDiagnostics(result, 10, null);
                }

                VerifierProcessResult invalidArguments = await RunVerifierProcessAsync(executable, sessionRoot, ["verify-journal", ".", "--expect-clock", "0", "--expect-brake", "0", "--expect-torn-tail", "false", "--json"], token).ConfigureAwait(false);
                Assert.AreEqual(2, invalidArguments.ExitCode, invalidArguments.StandardOutput);
                Assert.AreEqual(string.Empty, invalidArguments.StandardError);
                using (JsonDocument document = JsonDocument.Parse(invalidArguments.StandardOutput))
                {
                    JsonElement result = document.RootElement;
                    Assert.AreEqual("fts-verify/cli-v1", result.GetProperty("schema").GetString());
                    Assert.AreEqual("invalid-arguments", result.GetProperty("outcome").GetString());
                    Assert.AreEqual(2, result.GetProperty("exitCode").GetInt32());
                    Assert.IsFalse(result.TryGetProperty("diagnostics", out _));
                }

                foreach (string file in inputs)
                    Assert.AreSequenceEqual(hashes[file], SHA256.HashData(await File.ReadAllBytesAsync(file, token).ConfigureAwait(false)), $"Verifier changed '{file}'.");

                await VerifySaveComparisonAsync(executable, dataRoot, sessionRoot, profileName, live, selections, token).ConfigureAwait(false);
            }
            finally
            {
                if (Directory.Exists(sessionRoot))
                    Directory.Delete(sessionRoot, true);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task PinnedJournalReplayRejectsSameClockHandoffGapAsync(bool zeroDurationStep)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(PinnedJournalReplayRejectsSameClockHandoffGapAsync), [zeroDurationStep], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"pinned-handoff-gap-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            (string JournalPath, string BaselinePath) root = RetainedPair(directory, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory, "0002");
            string savePath = Path.Combine(directory, "Start.save");
            Guid sessionId = Guid.NewGuid();
            Guid startMarker = Guid.NewGuid();
            Guid destination = Guid.NewGuid();
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                ProfileSelectionsModel selections = StartupSelections(live);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), selections, token).ConfigureAwait(false);
                double clock = live.ClockTime;
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(startMarker));
                if (zeroDurationStep)
                    live.Update(0);
                else
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(Guid.NewGuid()));
                Assert.AreEqual(clock, live.ClockTime);

                // Bind the handoff snapshot to the earlier marker so only the record or step gap can reject it.
                GameSaveState save = new GameSaveState
                {
                    Metadata = new GameSaveHeader { Path = live.PathName, InitialLocation = live.InitialLocation, GameTime = live.GameTime },
                    Payload = new GameSavePayload
                    {
                        ProfileSelections = selections,
                        Simulator = await live.Snapshot().ConfigureAwait(false),
                        Viewer = new ViewerSaveState(),
                    },
                };
                byte[] digest = await GameSaveFile.PublishNewWithDigestAsync(savePath, save, token).ConfigureAwait(false);
                await GameSaveFile.PublishMarkerTimelineLinkAsync(savePath, sessionId, startMarker, digest, token).ConfigureAwait(false);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(destination));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayJournalFromBoundSaveAsync(
                    [root, successor], savePath, destination, sessionId,
                    (_, _) => throw new AssertFailedException("An inexact handoff must not initialize a simulator."), token)).ConfigureAwait(false);
                Assert.Contains("not at an exact recorded handoff", error.Message);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, true);
            }
        }

        [TestMethod]
        public async Task RetainedCommandJournalRecoveryRejectsInvalidChainBeforeInitializationAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RetainedCommandJournalRecoveryRejectsInvalidChainBeforeInitializationAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"brake-retained-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            (string JournalPath, string BaselinePath) root = RetainedPair(directory, "root");
            (string JournalPath, string BaselinePath) middle = RetainedPair(directory, "middle");
            (string JournalPath, string BaselinePath) tip = RetainedPair(directory, "tip");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.PlayerLocomotive.SetTrainBrakeValue(0.3f);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, middle.JournalPath, middle.BaselinePath, token).ConfigureAwait(false);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, tip.JournalPath, tip.BaselinePath, token).ConfigureAwait(false);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                await AssertInvalidAsync([middle, tip]).ConfigureAwait(false);
                await AssertInvalidAsync([root, tip]).ConfigureAwait(false);
                await AssertInvalidAsync([root, (middle.JournalPath, tip.BaselinePath), tip]).ConfigureAwait(false);

                int firstBatchOffset = FirstExploreJournalBatchOffset(await File.ReadAllBytesAsync(root.JournalPath, token).ConfigureAwait(false));
                using (FileStream stream = File.Open(root.JournalPath, FileMode.Append))
                {
                    stream.WriteByte(1);
                }
                await AssertInvalidAsync([root, middle, tip]).ConfigureAwait(false);

                // Keep the root header and clock valid, but remove the committed batch referenced by the middle segment.
                using (FileStream stream = File.Open(root.JournalPath, FileMode.Open, FileAccess.Write))
                {
                    stream.SetLength(firstBatchOffset);
                }
                await AssertInvalidAsync([root, middle]).ConfigureAwait(false);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, true);
            }

            Task AssertInvalidAsync((string JournalPath, string BaselinePath)[] pairs) => Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                CommandLog.RecoverCommandJournalAsync(pairs, 0, (_, _) => throw new AssertFailedException("Invalid chains must not initialize a simulator."), token));
        }

        [TestMethod]
        public async Task RetainedCommandJournalRejectsUnknownTagsAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RetainedCommandJournalRejectsUnknownTagsAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            (string JournalPath, string BaselinePath) pair = ($"brake-kind-{Guid.NewGuid():N}.journal", null);
            pair.BaselinePath = Path.ChangeExtension(pair.JournalPath, ".baseline");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                live.PlayerLocomotive.SetTrainBrakeValue(0.2f);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.PlayerLocomotive.SetTrainBrakeValue(0.35f);
                live.Update(0.25);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                byte[] tagged = await File.ReadAllBytesAsync(pair.JournalPath, token).ConfigureAwait(false);
                const int prefixBytes = 2 * sizeof(int);
                const int batchHeaderBytes = 2 * sizeof(long) + sizeof(double) + sizeof(int);
                int batch = FirstExploreJournalBatchOffset(tagged);
                int payload = batch + prefixBytes;
                int stepBlock = payload + batchHeaderBytes;
                int stepCount = BinaryPrimitives.ReadInt32LittleEndian(tagged.AsSpan(stepBlock));
                int stepBlockLength = sizeof(int) + stepCount * sizeof(double) + sizeof(int);
                int inputLength = stepBlock + stepBlockLength;
                int tag = inputLength + sizeof(int);
                int batchLength = BinaryPrimitives.ReadInt32LittleEndian(tagged.AsSpan(batch));
                int taggedLength = -BinaryPrimitives.ReadInt32LittleEndian(tagged.AsSpan(inputLength));
                Assert.IsGreaterThan(1, taggedLength);
                Assert.AreEqual((byte)1, tagged[tag]);

                tagged[tag] = byte.MaxValue;
                SealBatch(tagged, batchLength);
                await File.WriteAllBytesAsync(pair.JournalPath, tagged, token).ConfigureAwait(false);
                InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                    CommandLog.RecoverCommandJournalAsync([pair], 10, (_, _) => throw new AssertFailedException("Unknown tags must fail before simulator initialization."), token)).ConfigureAwait(false);
                Assert.Contains("Unknown journal input type", error.Message);

                void SealBatch(byte[] bytes, int length)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(batch), length);
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(batch + sizeof(int)), ~length);
                    _ = SHA256.HashData(bytes.AsSpan(payload, length), bytes.AsSpan(payload + length, SHA256.HashSizeInBytes));
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                File.Delete(pair.JournalPath);
                File.Delete(pair.BaselinePath);
            }
        }

        private static int FirstExploreJournalBatchOffset(ReadOnlySpan<byte> root)
        {
            ReadOnlySpan<byte> rolloverSignature = "FTSJROT1"u8;
            int prefixOffset = root.StartsWith(rolloverSignature) ? rolloverSignature.Length : 0;
            int taggedLength = ~BinaryPrimitives.ReadInt32LittleEndian(root[prefixOffset..]);
            const int splitClockDiscriminator = 4096;
            return prefixOffset + 2 * sizeof(int) + taggedLength - splitClockDiscriminator + SHA256.HashSizeInBytes;
        }

        private static string ResolveVerifierExecutable()
        {
            string configuredExecutable = Environment.GetEnvironmentVariable("FTS_VERIFIER_EXECUTABLE");
            DirectoryInfo testOutput = new FileInfo(typeof(NativeReplaySchedulerTests).Assembly.Location).Directory;
            string executable = string.IsNullOrWhiteSpace(configuredExecutable)
                ? Path.GetFullPath(Path.Combine(testOutput.FullName, @"..\..\..\..\..\SimulatorVerifier\bin", testOutput.Parent.Name, testOutput.Name, "SimulatorVerifier.exe"))
                : Path.GetFullPath(configuredExecutable);
            Assert.IsTrue(File.Exists(executable), $"SimulatorVerifier was not found at '{executable}'. Build FreeTrainSimulator.slnx in the test configuration or set FTS_VERIFIER_EXECUTABLE to a compatible build.");
            return executable;
        }

        private static async Task<ProfileUserSettingsModel> PersistVerifierProfileAsync(Simulation live, string dataRoot, CancellationToken token)
        {
            ContentModel content = await ((ContentModel)null).Setup([(live.RouteModel.Parent.Name, live.RouteModel.Parent.ContentPath)], token).ConfigureAwait(false);
            await ContentModelConverter.ConvertContent(content, true, token).ConfigureAwait(false);
            string profileName = live.UserSettings.Name;
            ProfileModel profile = new ProfileModel(profileName);
            await profile.CreateWithoutActivating(token).ConfigureAwait(false);
            ProfileUserSettingsModel settings = live.UserSettings with
            {
                Id = profileName,
                LogFilePath = Path.Combine(dataRoot, "Logs"),
            };
            await profile.UpdateSettingsModel(settings, token).ConfigureAwait(false);
            string profileFolder = Path.Combine(ModelFileResolver<ProfileModel>.FolderPath(null), profileName);
            Assert.IsTrue(Directory.Exists(profileFolder), $"Profile was not persisted at '{profileFolder}'.");
            return settings;
        }

        private static async Task<VerifierProcessResult> RunVerifierAsync(string executable, string dataRoot, string workingDirectory, string journalPathOrSessionId, double margin, double expectedClock, double expectedBrake, bool expectedTornTail, string profileName, CancellationToken cancellationToken)
        {
            return await RunVerifierProcessAsync(executable, workingDirectory,
                ["verify-journal", journalPathOrSessionId,
                "--margin", margin.ToString("R", CultureInfo.InvariantCulture),
                "--expect-clock", expectedClock.ToString("R", CultureInfo.InvariantCulture),
                "--expect-brake", expectedBrake.ToString("R", CultureInfo.InvariantCulture),
                "--expect-torn-tail", expectedTornTail.ToString(), "--profile", profileName,
                "--data-root", Path.GetRelativePath(workingDirectory, dataRoot), "--json"], cancellationToken).ConfigureAwait(false);
        }

        private static async Task VerifySaveComparisonAsync(string executable, string dataRoot, string directory, string profileName,
            Simulation live, ProfileSelectionsModel selections, CancellationToken cancellationToken)
        {
            string savePath = Path.Combine(directory, "snapshot" + FileNameExtensions.SaveFile);
            GameSaveState state = new GameSaveState
            {
                Metadata = new GameSaveHeader { PlayerLocation = live.Trains[0].FrontLocation, GameTime = live.GameTime },
                Payload = new GameSavePayload
                {
                    ProfileSelections = selections,
                    Simulator = new SimulatorSaveState { ClockTime = live.ClockTime },
                },
            };
            await live.Log.CaptureReplaySave(Path.ChangeExtension(savePath, FileNameExtensions.ReplayFile), live.ClockTime).PublishAsync(cancellationToken).ConfigureAwait(false);
            await GameSaveFile.PublishNewAsync(savePath, state, cancellationToken).ConfigureAwait(false);
            await AssertSaveResultAsync(0, "passed", "Save/replay matched").ConfigureAwait(false);

            File.Delete(savePath);
            await GameSaveFile.PublishNewAsync(savePath, state with { Metadata = state.Metadata with { GameTime = 0 } }, cancellationToken).ConfigureAwait(false);
            await AssertSaveResultAsync(3, "error", "does not match the replay save marker").ConfigureAwait(false);

            await File.WriteAllBytesAsync(savePath, [127, 1, 2], cancellationToken).ConfigureAwait(false);
            await AssertSaveResultAsync(3, "error", "Save comparison failed").ConfigureAwait(false);

            async Task AssertSaveResultAsync(int exitCode, string outcome, string message)
            {
                VerifierProcessResult result = await RunVerifierProcessAsync(executable, directory,
                    ["compare-save", Path.GetFileName(savePath), "--max-distance-m", "1", "--profile", profileName,
                    "--data-root", Path.GetRelativePath(directory, dataRoot), "--json"], cancellationToken).ConfigureAwait(false);
                using (JsonDocument document = JsonDocument.Parse(result.StandardOutput))
                {
                    JsonElement root = document.RootElement;
                    Assert.AreEqual(exitCode, result.ExitCode, result.StandardOutput);
                    Assert.AreEqual(string.Empty, result.StandardError);
                    Assert.AreEqual("fts-verify/save-v1", root.GetProperty("schema").GetString());
                    Assert.IsFalse(root.TryGetProperty("diagnostics", out _));
                    Assert.AreEqual(exitCode, root.GetProperty("exitCode").GetInt32());
                    Assert.AreEqual(outcome, root.GetProperty("outcome").GetString());
                    Assert.Contains(message, root.GetProperty("message").GetString());
                }
            }
        }

        private static async Task<VerifierProcessResult> RunVerifierProcessAsync(string executable, string workingDirectory, string[] arguments, CancellationToken cancellationToken)
        {
            ProcessStartInfo startInfo = new ProcessStartInfo(executable)
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (string argument in arguments)
                startInfo.ArgumentList.Add(argument);
            ApplicationSession.ConfigureChildProcess(startInfo);

            using (Process process = Process.Start(startInfo))
            {
                Assert.IsNotNull(process);
                Task<string> outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                Task<string> errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
                try
                {
                    await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                    return new VerifierProcessResult(process.ExitCode,
                        await outputTask.ConfigureAwait(false), await errorTask.ConfigureAwait(false));
                }
                finally
                {
                    if (!process.HasExited)
                    {
                        try
                        {
                            process.Kill(entireProcessTree: true);
                        }
                        catch (InvalidOperationException) when (process.HasExited)
                        {
                        }
                        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                }
            }
        }

        private static void AssertDiagnostics(JsonElement root, double margin, string[] mismatchedFields)
        {
            JsonElement diagnostics = root.GetProperty("diagnostics");
            Assert.AreEqual(margin, diagnostics.GetProperty("marginSeconds").GetDouble());
            JsonElement fields = diagnostics.GetProperty("mismatchedFields");
            if (mismatchedFields == null)
                Assert.AreEqual(JsonValueKind.Null, fields.ValueKind);
            else
                Assert.AreSequenceEqual(mismatchedFields, fields.EnumerateArray().Select(field => field.GetString()).ToArray());
        }

        private static void AssertVerifierResult(VerifierProcessResult result, int exitCode, double expectedClock,
            double expectedBrake, bool expectedTornTail, double margin, string[] mismatchedFields)
        {
            Assert.AreEqual(exitCode, result.ExitCode, $"stdout: {result.StandardOutput}{Environment.NewLine}stderr: {result.StandardError}");
            Assert.AreEqual(string.Empty, result.StandardError);
            using (JsonDocument document = JsonDocument.Parse(result.StandardOutput))
            {
                JsonElement root = document.RootElement;
                Assert.AreEqual("fts-verify/journal-v1", root.GetProperty("schema").GetString());
                Assert.AreEqual(exitCode, root.GetProperty("exitCode").GetInt32());
                if (mismatchedFields == null)
                {
                    Assert.AreEqual("inspect-journal", root.GetProperty("command").GetString());
                    Assert.AreEqual("inspected", root.GetProperty("outcome").GetString());
                    Assert.AreEqual(JsonValueKind.Null, root.GetProperty("expected").ValueKind);
                }
                else
                {
                    Assert.AreEqual("verify-journal", root.GetProperty("command").GetString());
                    Assert.AreEqual(exitCode == 0 ? "passed" : "mismatch", root.GetProperty("outcome").GetString());
                }
                AssertDiagnostics(root, margin, mismatchedFields);
                JsonElement actual = root.GetProperty("actual");
                Assert.AreEqual(expectedClock, actual.GetProperty("cutoffClock").GetDouble(), 0.000001);
                Assert.AreEqual(expectedBrake, actual.GetProperty("brake").GetDouble(), 0.001);
                Assert.AreEqual(expectedTornTail, actual.GetProperty("tornTail").GetBoolean());
            }
        }

        private static (string JournalPath, string BaselinePath) RetainedPair(string directory, string name) =>
            (Path.Combine(directory, name + ".journal"), Path.Combine(directory, name + ".baseline"));

        private static async Task<Simulation> InitializeRetainedRecoveryAsync(Simulation live, ProfileSelectionsModel selections, CancellationToken cancellationToken)
        {
            Simulation fresh = await Simulation.CreateAsync(live.UserSettings, live.RouteModel, cancellationToken).ConfigureAwait(false);
            fresh.SetExplore(live.PlayerPath, fresh.RouteFolder.ContentFolder.ConsistFile(selections.WagonSetId), selections.StartTime.ToTimeSpan(), selections.Season, selections.Weather);
            fresh.GamePaused = false;
            return fresh;
        }

        private sealed class VerifierProcessResult
        {
            public int ExitCode { get; }
            public string StandardOutput { get; }
            public string StandardError { get; }

            public VerifierProcessResult(int exitCode, string standardOutput, string standardError)
            {
                ExitCode = exitCode;
                StandardOutput = standardOutput;
                StandardError = standardError;
            }
        }
    }
}