using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ManualIndependentAndBrakemanReplayAsync(bool brakeman)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ManualIndependentAndBrakemanReplayAsync), [brakeman], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-brake-handles-");
            try
            {
                string path = Path.Combine(directory.FullName, "manual" + FileNameExtensions.ReplayFile);
                Simulation live = await CreateBrakeJournalExploreAsync(false, brakeman, false, token).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                ScriptedBrakeController controller = SelectController(locomotive);
                double start = live.ClockTime;
                if (brakeman)
                    locomotive.StartBrakemanBrakeIncrease();
                else
                    locomotive.StartEngineBrakeIncrease();
                live.Update(0.25);
                Assert.IsGreaterThan(0, controller.IntermediateValue);
                Assert.ThrowsExactly<NotSupportedException>(() => live.Log.CaptureReplaySave(path, live.ClockTime));

                if (brakeman)
                    locomotive.StopBrakemanBrakeIncrease();
                else
                    locomotive.StopEngineBrakeIncrease();
                live.Update(0.25);
                Assert.AreEqual(0f, controller.UpdateValue);
                if (brakeman)
                    locomotive.SetBrakemanBrakeValue(0.15f);
                else
                    locomotive.SetEngineBrakeValue(0.15f);
                live.Update(0.25);
                ReplayEntry<BrakeHandleRequest>[] entries = live.Log.ReplayHistory.OfType<ReplayEntry<BrakeHandleRequest>>().ToArray();
                Assert.HasCount(3, entries);
                Assert.IsTrue(entries.All(entry => entry.Payload.Handle == (brakeman ? BrakeHandle.Brakeman : BrakeHandle.Independent)));
                Assert.AreSequenceEqual(new[] { BrakeHandleAction.StartIncrease, BrakeHandleAction.StopIncrease, BrakeHandleAction.SetValue }, entries.Select(entry => entry.Payload.Action).ToArray());
                Assert.AreSequenceEqual(new[] { start, start + 0.25, start + 0.5 }, entries.Select(entry => entry.ClockTime).ToArray());
                await live.Log.CaptureReplaySave(path, live.ClockTime).PublishAsync(token).ConfigureAwait(false);

                Simulation replay = await CreateBrakeJournalExploreAsync(false, brakeman, false, token).ConfigureAwait(false);
                await replay.Log.LoadReplayHistoryAsync(path, live.ClockTime, token).ConfigureAwait(false);
                Assert.AreEqual(-1, replay.Log.FindReplayCheckpoint(_ => true));
                Assert.ThrowsExactly<InvalidDataException>(() => replay.Log.PrepareManualReplay(1));
                replay.Log.PrepareManualReplay(0);
                replay.Log.BeginReplay(false, 0);
                Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(1).Status);
                ScriptedBrakeController replayed = SelectController(replay.PlayerLocomotive);
                Assert.AreEqual(controller.IntermediateValue, replayed.IntermediateValue, 0.001f);
                Assert.AreEqual(controller.CurrentValue, replayed.CurrentValue, 0.001f);
                Assert.AreEqual(0f, replayed.UpdateValue);
                Assert.HasCount(4, replay.Log.ReplayHistory);

                replay.PendingReplayEntries.Add(new ReplayEntry<BrakeHandleRequest>(replay.ClockTime, entries[0].Payload));
                replay.PendingReplayEntries.Add(new ReplaySaveMarker(replay.ClockTime + 0.125, "unfinished"));
                replay.Log.BeginReplay(false, 0);
                Assert.ThrowsExactly<InvalidDataException>(() => replay.Update(0.25));
                Assert.AreEqual(0f, replayed.UpdateValue);

                replay.PendingReplayEntries.Clear();
                replay.PendingReplayEntries.Add(new ReplayEntry<BrakeHandleRequest>(replay.ClockTime, entries[0].Payload));
                replay.PendingReplayEntries.Add(new ReplayEntry<BrakeHandleRequest>(replay.ClockTime + 1, entries[1].Payload));
                replay.Log.BeginReplay(false, 0);
                Assert.AreEqual(ReplayPlaybackState.Running, replay.Update(0.125).Status);
                Assert.AreEqual(1f, replayed.UpdateValue);
                replay.Log.TakeOverReplay();
                Assert.AreEqual(0f, replayed.UpdateValue);
            }
            finally
            {
                directory.Delete(recursive: true);
            }

            ScriptedBrakeController SelectController(MSTSLocomotive locomotive) => brakeman ? locomotive.BrakemanBrakeController : locomotive.EngineBrakeController;
        }

        [TestMethod]
        public async Task ManualNotchedDynamicBrakeReplaysSingleStepAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ManualNotchedDynamicBrakeReplaysSingleStepAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation live = await CreateBrakeJournalExploreAsync(true, false, true, token).ConfigureAwait(false);
            MSTSLocomotive locomotive = live.PlayerLocomotive;
            locomotive.HandleLiveDynamicBrakeKey(true, true, () => { });
            live.Update(0.5);
            Assert.IsTrue(locomotive.DynamicBrake);
            locomotive.HandleLiveDynamicBrakeKey(true, true, () => { });
            Assert.AreEqual(0.25f, locomotive.DynamicBrakeController.CurrentValue);
            Assert.AreEqual(0f, locomotive.DynamicBrakeController.UpdateValue);
            locomotive.HandleLiveDynamicBrakeKey(true, false, () => { });
            live.Update(0.25);

            ReplayEntry<BrakeHandleRequest>[] entries = live.Log.ReplayHistory.OfType<ReplayEntry<BrakeHandleRequest>>().ToArray();
            Assert.AreSequenceEqual(new[] { BrakeHandleAction.StartIncrease, BrakeHandleAction.StartIncrease, BrakeHandleAction.StopIncrease }, entries.Select(entry => entry.Payload.Action).ToArray());
            Simulation replay = await CreateBrakeJournalExploreAsync(true, false, true, token).ConfigureAwait(false);
            foreach (ReplayEntry<BrakeHandleRequest> entry in entries)
                replay.PendingReplayEntries.Add(entry);
            replay.PendingReplayEntries.Add(new ReplaySaveMarker(live.ClockTime, "notched"));
            replay.Log.BeginReplay(false, 0);
            Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(1).Status);
            Assert.AreEqual(0.25f, replay.PlayerLocomotive.DynamicBrakeController.CurrentValue);
            Assert.AreEqual(0f, replay.PlayerLocomotive.DynamicBrakeController.UpdateValue);
        }

        [TestMethod]
        public async Task ManualDynamicBrakeCabReplaysArmDelayAndOffAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ManualDynamicBrakeCabReplaysArmDelayAndOffAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-dynamic-handle-");
            try
            {
                string path = Path.Combine(directory.FullName, "manual" + FileNameExtensions.ReplayFile);
                Simulation live = await CreateBrakeJournalExploreAsync(true, token).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                double start = live.ClockTime;
                locomotive.SetDynamicBrakeValue(0.5f);
                Assert.AreEqual(0f, locomotive.DynamicBrakePercent);
                Assert.IsFalse(locomotive.DynamicBrake);
                live.Update(0.25);
                Assert.IsFalse(locomotive.DynamicBrake);
                live.Update(0.125);
                Assert.IsTrue(locomotive.DynamicBrake);
                locomotive.SetDynamicBrakeValue(0.05f);
                live.Update(0.125);
                Assert.AreEqual(0.05f, locomotive.DynamicBrakeController.IntermediateValue);
                locomotive.SetDynamicBrakeValue(0f);
                locomotive.SetDynamicBrakeValue(-0.1f);
                live.Update(0.25);
                Assert.AreEqual(-1f, locomotive.DynamicBrakePercent);
                ReplayEntry<BrakeHandleRequest>[] entries = live.Log.ReplayHistory.OfType<ReplayEntry<BrakeHandleRequest>>().ToArray();
                Assert.HasCount(4, entries);
                Assert.IsTrue(entries.All(entry => entry.Payload.Handle == BrakeHandle.Dynamic && entry.Payload.Action == BrakeHandleAction.SetValue));
                Assert.AreSequenceEqual(new[] { start, start + 0.375, start + 0.5, start + 0.5 }, entries.Select(entry => entry.ClockTime).ToArray());
                await live.Log.CaptureReplaySave(path, live.ClockTime).PublishAsync(token).ConfigureAwait(false);

                Simulation replay = await CreateBrakeJournalExploreAsync(true, token).ConfigureAwait(false);
                await replay.Log.LoadReplayHistoryAsync(path, live.ClockTime, token).ConfigureAwait(false);
                replay.Log.PrepareManualReplay(0);
                replay.Log.BeginReplay(false, 0);
                replay.Update(0.25);
                Assert.AreEqual(0f, replay.PlayerLocomotive.DynamicBrakePercent);
                Assert.IsFalse(replay.PlayerLocomotive.DynamicBrake);
                replay.Update(0.125);
                Assert.IsTrue(replay.PlayerLocomotive.DynamicBrake);
                Assert.AreEqual(0.05f, replay.PlayerLocomotive.DynamicBrakeController.IntermediateValue);
                Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(0.375).Status);
                Assert.AreEqual(-1f, replay.PlayerLocomotive.DynamicBrakePercent);
                Assert.IsFalse(replay.PlayerLocomotive.DynamicBrake);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }
    }
}