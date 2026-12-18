using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

using FreeTrainSimulator.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Formats.Msts.Parsers;
using Orts.Simulation;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.World;

namespace Tests.Orts.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class NativeMovingTableReplayTests
    {
        [TestMethod]
        public void ReleaseAdvancesUnrenderedClockTimeBeforeCheckingTheRecordedPose()
        {
            CommandLog live = CreateMovingTableLog();
            TurnTable table = AddTable(live, "w+000000+000000.w");
            live.SetMovingTableReplayAnimator((target, _) => ReferenceEquals(target, table));
            live.HandleMovingTableInput(table, true, true, () => { });
            Assert.IsTrue(table.ContinuousMotion);
            Assert.ThrowsExactly<NotSupportedException>(() => live.CaptureReplaySave("table" + FileNameExtensions.ReplayFile, live.Simulator.ClockTime));
            table.Update();
            live.Simulator.ClockTime = 102;
            table.YAngle = -0.2f;
            live.HandleMovingTableInput(table, false, false, () => { });
            Assert.IsFalse(table.ContinuousMotion);
            ReplayEntry<MovingTableReplayRequest>[] entries = live.ReplayHistory.OfType<ReplayEntry<MovingTableReplayRequest>>().ToArray();
            Assert.HasCount(2, entries);
            Assert.AreEqual(100d, entries[0].ClockTime);
            Assert.AreEqual(102d, entries[1].ClockTime);
            Assert.IsFalse(entries[1].Payload.Clockwise.Value);

            CommandLog replay = CreateMovingTableLog();
            TurnTable otherTileSameUid = AddTable(replay, "w+000001+000000.w");
            replay.Simulator.ActiveMovingTable = otherTileSameUid;
            table = AddTable(replay, "w+000000+000000.w");
            double caughtUp = 0;
            replay.SetMovingTableReplayAnimator((target, seconds) =>
            {
                if (!ReferenceEquals(target, table))
                    return false;
                if (seconds.HasValue)
                {
                    caughtUp += seconds.Value;
                    table.YAngle -= (float)(0.1 * seconds.Value);
                }
                return true;
            });
            replay.Simulator.PendingReplayEntries.Add(entries[0]);
            replay.Simulator.PendingReplayEntries.Add(entries[1]);
            replay.BeginReplay(false, 0);
            replay.Update(replay.Simulator.PendingReplayEntries);
            Assert.AreSame(table, replay.Simulator.ActiveMovingTable);
            Assert.AreEqual(Rotation.Clockwise, table.RotationDirection);
            Assert.IsFalse(otherTileSameUid.ContinuousMotion);
            replay.HandleMovingTableInput(table, false, true, () => Assert.Fail("A stray live key-up must not take over replay."));
            Assert.IsTrue(table.ContinuousMotion);
            table.Update();
            replay.Simulator.ClockTime = 101;
            table.YAngle -= (float)(0.1 * replay.MovingTableAnimationSeconds(table, 1));
            replay.Simulator.ClockTime = 102;
            replay.Update(replay.Simulator.PendingReplayEntries);
            Assert.AreEqual(1d, caughtUp);
            Assert.AreEqual(-0.2f, table.YAngle, 0.00001f);
            Assert.IsFalse(table.ContinuousMotion);
            Assert.AreEqual(ReplayPlaybackState.Complete, replay.Status);
        }

        [TestMethod]
        public void HeadlessReplayRejectsBeforeStartingAndTakeoverStopsAnAppliedHold()
        {
            CommandLog live = CreateMovingTableLog();
            TurnTable table = AddTable(live, "w+000000+000000.w");
            live.SetMovingTableReplayAnimator((target, _) => ReferenceEquals(target, table));
            live.HandleMovingTableInput(table, true, true, () => { });
            IReplayEntry press = live.ReplayHistory.Single();

            CommandLog replay = CreateMovingTableLog();
            table = AddTable(replay, "w+000000+000000.w");
            replay.Simulator.PendingReplayEntries.Add(press);
            replay.BeginReplay(false, 0);
            Assert.ThrowsExactly<InvalidDataException>(() => replay.Update(replay.Simulator.PendingReplayEntries));
            Assert.IsFalse(table.ContinuousMotion);
            Assert.IsNull(replay.Simulator.ActiveMovingTable);

            replay.SetMovingTableReplayAnimator((target, _) => ReferenceEquals(target, table));
            replay.BeginReplay(false, 0);
            replay.Update(replay.Simulator.PendingReplayEntries);
            Assert.IsTrue(table.ContinuousMotion);
            replay.TakeOverReplay();
            Assert.IsFalse(table.ContinuousMotion);
            Assert.AreEqual(Rotation.None, table.RotationDirection);
            Assert.ThrowsExactly<NotSupportedException>(() => replay.CaptureReplaySave("table" + FileNameExtensions.ReplayFile, replay.Simulator.ClockTime));
        }

        [TestMethod]
        public void TransferTableUsesTheNativeDirectionAndRejectsAChangedReplayOffset()
        {
            CommandLog live = CreateMovingTableLog();
            TransferTable table = AddTable(live, "w+000000+000000.w", reader => new TransferTable(reader));
            typeof(TransferTable).GetProperty(nameof(TransferTable.Span)).SetValue(table, 10f);
            live.SetMovingTableReplayAnimator((target, _) => ReferenceEquals(target, table));
            live.HandleMovingTableInput(table, true, false, () => { });
            Assert.AreEqual(MidpointDirection.Reverse, table.MotionDirection);
            ReplayEntry<MovingTableReplayRequest> press = live.ReplayHistory.OfType<ReplayEntry<MovingTableReplayRequest>>().Single();
            Assert.AreEqual(MovingTableReplayKind.TransferTable, press.Payload.Kind);

            CommandLog replay = CreateMovingTableLog();
            TransferTable replayTable = AddTable(replay, "w+000000+000000.w", reader => new TransferTable(reader));
            typeof(TransferTable).GetProperty(nameof(TransferTable.Span)).SetValue(replayTable, 10f);
            replayTable.OffsetPos = 1f;
            replay.SetMovingTableReplayAnimator((target, _) => ReferenceEquals(target, replayTable));
            replay.Simulator.PendingReplayEntries.Add(press);
            replay.BeginReplay(false, 0);
            Assert.ThrowsExactly<InvalidDataException>(() => replay.Update(replay.Simulator.PendingReplayEntries));
            Assert.AreEqual(MidpointDirection.N, replayTable.MotionDirection);
            Assert.AreEqual(1f, replayTable.OffsetPos);
        }

        private static CommandLog CreateMovingTableLog()
        {
            Simulator simulator = (Simulator)RuntimeHelpers.GetUninitializedObject(typeof(Simulator));
            simulator.ClockTime = 100;
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(Simulator).GetField("<PendingReplayEntries>k__BackingField", fields).SetValue(simulator, new ReplayEntryBuffer());
            typeof(Simulator).GetField("<MovingTables>k__BackingField", fields).SetValue(simulator, new List<MovingTable>());
            simulator.Log = new CommandLog(simulator);
            return simulator.Log;
        }

        private static TurnTable AddTable(CommandLog log, string worldFile) => AddTable(log, worldFile, reader => new TurnTable(reader));

        private static T AddTable<T>(CommandLog log, string worldFile, Func<STFReader, T> createTable) where T : MovingTable
        {
            using (STFReader reader = new STFReader(new MemoryStream(Encoding.ASCII.GetBytes($"( wfile ( {worldFile} ) uid ( 42 ) )")),
                "ORTSTurntables.dat", Encoding.ASCII, false))
            {
                T table = createTable(reader);
                log.Simulator.MovingTables.Add(table);
                return table;
            }
        }
    }
}