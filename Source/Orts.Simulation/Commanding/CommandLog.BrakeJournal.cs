using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Orts.Simulation.Multiplayer;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private BrakeJournalRecording brakeJournalRecording;
        private BrakeJournalPlayback brakeJournalPlayback;

        // Start/load at an idle simulation boundary; the caller owns the stream and serializes lifecycle calls.
        internal async Task StartBrakeJournalAsync(FileStream stream, Guid sessionId, Guid baselineId, CancellationToken cancellationToken)
        {
            MSTSLocomotive locomotive = GetBrakeJournalBaseline();
            double clock = Simulator.ClockTime;
            ReplayJournalFile writer = await ReplayJournalFile.CreateAsync(stream, sessionId, baselineId, clock, cancellationToken).ConfigureAwait(false);
            if (clock != Simulator.ClockTime || !ReferenceEquals(locomotive, GetBrakeJournalBaseline()))
                throw new InvalidOperationException("The simulation moved while the brake journal baseline was being initialized.");
            brakeJournalRecording = new BrakeJournalRecording(writer, locomotive, clock);
        }

        internal Task CommitBrakeJournalAsync(CancellationToken cancellationToken)
        {
            return (brakeJournalRecording ?? throw new InvalidOperationException("No brake journal is recording.")).CommitAsync(Simulator, cancellationToken);
        }

        internal void StopBrakeJournal()
        {
            if (brakeJournalRecording?.CommitInProgress == true)
                throw new InvalidOperationException("Wait for the in-flight brake journal commit before stopping.");
            brakeJournalRecording = null;
        }

        internal void RecordJournalBrakeInput(MSTSLocomotive locomotive, JournalBrakeInputKind kind, float? value, bool toZero)
        {
            if (!executingReplay && brakeJournalRecording != null)
                brakeJournalRecording.Record(Simulator, locomotive, kind, value, toZero);
        }

        internal async Task<bool> LoadBrakeJournalAsync(string path, Guid baselineId, CancellationToken cancellationToken)
        {
            const int maxBatches = 1024;
            const int maxInputs = 16_384;
            MSTSLocomotive locomotive = GetBrakeJournalBaseline();
            Queue<ReplayJournalBatch> batches = new Queue<ReplayJournalBatch>();
            int count = 0;
            ReplayJournalScan scan = await ReplayJournalFile.ScanAsync(path, batch =>
            {
                count += batch.Inputs.Count;
                if (batches.Count == maxBatches || count > maxInputs)
                    throw new InvalidDataException("Brake journal exceeds the supported playback window.");
                batches.Enqueue(batch);
            }, cancellationToken).ConfigureAwait(false);
            if (scan.Header.BaselineId != baselineId || scan.Header.ClockTime != Simulator.ClockTime || !ReferenceEquals(locomotive, GetBrakeJournalBaseline()))
                throw new InvalidDataException("Brake journal does not match the loaded baseline.");
            cancellationToken.ThrowIfCancellationRequested();
            if (batches.Count > 0)
            {
                MarkReplayHistoryUnavailable();
                brakeJournalPlayback = new BrakeJournalPlayback(locomotive, batches);
            }
            return scan.IncompleteTail;
        }

        internal bool BeginNextBrakeJournalBatch()
        {
            BrakeJournalPlayback playback = brakeJournalPlayback ?? throw new InvalidOperationException("No brake journal is loaded.");
            if (ReplayActive || Simulator.GamePaused)
                throw new InvalidOperationException("The previous batch must be complete and simulation unpaused.");
            _ = playback.ResolveController(Simulator);
            if (!playback.Batches.TryDequeue(out ReplayJournalBatch batch))
                return false;
            Collection<IReplayEntry> entries = new Collection<IReplayEntry>();
            foreach (JournalBrakeInput input in batch.Inputs)
                entries.Add(input);
            entries.Add(new ReplayJournalBoundary(batch.ClockTime));
            BeginReplay(entries, false, 0);
            return true;
        }

        private MSTSLocomotive GetBrakeJournalBaseline()
        {
            MSTSLocomotive locomotive = Simulator.PlayerLocomotive;
            if (brakeJournalRecording != null || ReplayOwnsInput || Simulator.GamePaused || MultiPlayerManager.IsMultiPlayer() || !double.IsFinite(Simulator.ClockTime)
                || locomotive?.TrainBrakeController is not { TrainBrakeCaptureSupported: true, TrainBrakeInteractionActive: false })
                throw new InvalidOperationException("Brake journaling requires an idle baseline and a built-in player train brake.");
            return locomotive;
        }

        private sealed class ReplayJournalBoundary : IReplayEntry
        {
            public double ClockTime { get; }

            internal ReplayJournalBoundary(double clockTime)
            {
                ClockTime = clockTime;
            }
        }

        private sealed class BrakeJournalPlayback
        {
            private readonly MSTSLocomotive locomotive;
            private readonly ScriptedBrakeController controller;

            internal Queue<ReplayJournalBatch> Batches { get; }

            internal BrakeJournalPlayback(MSTSLocomotive locomotive, Queue<ReplayJournalBatch> batches)
            {
                this.locomotive = locomotive;
                controller = locomotive.TrainBrakeController;
                Batches = batches;
            }

            internal MSTSLocomotive ResolveController(Simulator simulator)
            {
                if (MultiPlayerManager.IsMultiPlayer() || !ReferenceEquals(locomotive, simulator.PlayerLocomotive) || !ReferenceEquals(controller, locomotive.TrainBrakeController)
                    || !controller.TrainBrakeCaptureSupported)
                    throw new InvalidDataException("The brake journal playback target changed.");
                return locomotive;
            }
        }

        private sealed class BrakeJournalRecording
        {
            private readonly ReplayJournalFile writer;
            private readonly MSTSLocomotive locomotive;
            private readonly ScriptedBrakeController controller;
            private List<JournalBrakeInput> inputs = new List<JournalBrakeInput>();
            private double lastObservedClock;
            private double frozenClock;
            private List<JournalBrakeInput> frozenInputs;
            private Task commit;
            private string invalidReason;

            internal bool CommitInProgress => commit is { IsCompleted: false };

            internal BrakeJournalRecording(ReplayJournalFile writer, MSTSLocomotive locomotive, double clock)
            {
                this.writer = writer;
                this.locomotive = locomotive;
                controller = locomotive.TrainBrakeController;
                lastObservedClock = clock;
            }

            internal void ObserveBoundary(Simulator simulator)
            {
                if (invalidReason != null)
                    return;
                if (MultiPlayerManager.IsMultiPlayer() || simulator.GamePaused)
                    Invalidate("Multiplayer and native pauses are outside this brake journal slice.");
                if (!ReferenceEquals(locomotive, simulator.PlayerLocomotive) || !ReferenceEquals(controller, locomotive.TrainBrakeController)
                    || !controller.TrainBrakeCaptureSupported)
                    Invalidate("The player brake target changed.");
                if (!double.IsFinite(simulator.ClockTime) || simulator.ClockTime < lastObservedClock)
                    Invalidate("The simulation clock moved backward or became invalid.");
                lastObservedClock = simulator.ClockTime;
            }

            internal void Record(Simulator simulator, MSTSLocomotive source, JournalBrakeInputKind kind, float? value, bool toZero)
            {
                ObserveBoundary(simulator);
                if (invalidReason != null || !ReferenceEquals(source, locomotive))
                    return;
                if (inputs.Count == ReplayJournalFile.MaxInputsPerBatch || (value.HasValue && !float.IsFinite(value.Value)))
                {
                    Invalidate("The pending brake journal batch overflowed or contained an invalid value.");
                    return;
                }
                inputs.Add(new JournalBrakeInput(lastObservedClock, kind, value, toZero));
            }

            internal Task CommitAsync(Simulator simulator, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (CommitInProgress)
                    throw new InvalidOperationException("A brake journal commit is already in progress.");
                if (commit is { IsCompletedSuccessfully: false })
                {
                    // Retry the same boundary, including when cancellation preceded the writer freezing the frame.
                    commit = writer.HasPendingBatch ? writer.RetryPendingAsync(cancellationToken)
                        : writer.AppendAsync(frozenClock, frozenInputs, cancellationToken);
                    return commit;
                }
                ObserveBoundary(simulator);
                if (invalidReason != null)
                    throw new InvalidOperationException(invalidReason);
                frozenClock = lastObservedClock;
                frozenInputs = inputs;
                inputs = new List<JournalBrakeInput>();
                commit = writer.AppendAsync(frozenClock, frozenInputs, cancellationToken);
                return commit;
            }

            internal void Invalidate(string reason)
            {
                if (invalidReason != null)
                    return;
                invalidReason = reason;
                inputs.Clear();
                Trace.TraceWarning($"Brake journal recording stopped: {reason}");
            }
        }
    }
}