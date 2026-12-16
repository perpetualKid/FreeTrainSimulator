using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Common;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private double nextInterimCheckpoint;

        private sealed record InterimReplayStart
        {
            public required string FilePath { get; init; }
            public required int Segment { get; init; }
            public required long Batch { get; init; }
            public required ImmutableArray<byte> Digest { get; init; }
            public long Offset { get; init; }
            public Guid SegmentBaseline { get; init; }
            public Guid Session { get; init; }
            public double Clock { get; init; }
            public double? GameTime { get; init; }
            public bool? ExternalVigilance { get; init; }
            public string Route { get; init; }
            public string PathId { get; init; }
            public bool SignalCheckpointRequired { get; init; }
        }

        /// <summary>Validates the entire required prefix, then skips simulation up to the latest usable interim checkpoint.</summary>
        public static async Task<(Simulator Simulator, int? Segment, long? Batch, long JournalFrameBytes, long SpoolBytes)> ReplayJournalUsingInterimCheckpointAsync(
            ImmutableArray<(string JournalPath, string BaselinePath)> pairs, Guid checkpointId, Guid? expectedSessionId,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(initializeSimulator);
            if (checkpointId == Guid.Empty)
                throw new ArgumentException("Exact journal replay requires a checkpoint ID.", nameof(checkpointId));

            List<InterimReplayStart> candidates = [];
            using (ValidatedJournalPrefix prefix = await ReadValidatedJournalPrefixAsync(pairs, 0, checkpointId, expectedSessionId, 1, null, null, false, false,
                cancellationToken, trustedHandoff: false, interimStarts: candidates).ConfigureAwait(false))
            {
                long spoolBytes = prefix.Spool.Position;
                for (int index = candidates.Count - 1; index >= 0; index--)
                {
                    InterimReplayStart anchor = candidates[index];
                    JournalSegmentBaseline baseline;
                    Simulator restored;
                    try
                    {
                        JournalInterimCheckpoint checkpoint = await JournalInterimCheckpoint.ReadAsync(anchor.FilePath, cancellationToken).ConfigureAwait(false);
                        baseline = checkpoint.ReadBaseline();
                        if (checkpoint.Batch != anchor.Batch || !anchor.Digest.AsSpan().SequenceEqual(checkpoint.PrefixDigest.AsSpan())
                            || baseline.SessionId != anchor.Session || baseline.BaselineId != anchor.SegmentBaseline || baseline.ClockTime != anchor.Clock
                            || !anchor.GameTime.HasValue || baseline.GameTime != anchor.GameTime || baseline.ExternalVigilance != anchor.ExternalVigilance
                            || (anchor.SignalCheckpointRequired && baseline.SignalCheckpoint == null)
                            || !string.Equals(baseline.RouteHierarchy, anchor.Route, StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(baseline.ProfileSelections.PathId, anchor.PathId, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Interim snapshot does not match its validated journal boundary.");

                        restored = await RestoreJournalSegmentBaselineAsync(baseline, baseline.Snapshot, initializeSimulator, cancellationToken).ConfigureAwait(false);
                        if (!restored.Log.InterimSimulationSupported())
                            throw new InvalidDataException("Interim replay does not support the restored simulation configuration.");

                        Simulator simulator = await StageValidatedJournalAsync(prefix, true, initializeSimulator, baseline.Snapshot, baseline, anchor.Offset,
                            restored, cancellationToken).ConfigureAwait(false);
                        return (simulator, anchor.Segment, anchor.Batch, prefix.JournalFrameBytes, spoolBytes);
                    }
                    catch (Exception error) when (IsInterimCheckpointError(error))
                    {
                        Trace.TraceWarning($"Skipping interim checkpoint '{anchor.FilePath}': {error.Message}");
                        continue;
                    }

                }

                Simulator origin = await StageValidatedJournalAsync(prefix, true, initializeSimulator, cancellationToken).ConfigureAwait(false);
                return (origin, null, null, prefix.JournalFrameBytes, spoolBytes);
            }
        }

        private static async Task<List<InterimReplayStart>> ReadInterimAnchorsAsync(string journalPath, int segment, CancellationToken token)
        {
            List<InterimReplayStart> anchors = [];
            for (int slot = 0; slot < JournalInterimCheckpoint.SlotCount; slot++)
            {
                string path = JournalInterimCheckpoint.SlotPath(journalPath, slot);
                try
                {
                    JournalInterimCheckpoint checkpoint = await JournalInterimCheckpoint.ReadAsync(path, token).ConfigureAwait(false);
                    if (checkpoint.Batch <= 0 || checkpoint.PrefixDigest.IsDefault || checkpoint.PrefixDigest.Length != SHA256.HashSizeInBytes)
                        throw new InvalidDataException("Invalid interim checkpoint anchor.");
                    anchors.Add(new InterimReplayStart { FilePath = path, Segment = segment, Batch = checkpoint.Batch, Digest = checkpoint.PrefixDigest });
                }
                catch (FileNotFoundException)
                {
                    // Checkpoint slots are optional.
                }
                catch (Exception error) when (IsInterimCheckpointError(error))
                {
                    Trace.TraceWarning($"Skipping interim checkpoint '{path}': {error.Message}");
                }
            }
            return anchors;
        }

        private static bool IsInterimCheckpointError(Exception error) =>
            error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException or MemoryPackSerializationException;

        private bool InterimSimulationSupported() => !Simulator.SignalEnvironment.UsesScriptedSignals
            && Simulator.WeatherType == WeatherType.Clear && !Simulator.UserSettings.AdvancedAdhesion
            && Simulator.UserSettings.ActivityRandomizationLevel == 0
            && Simulator.Trains.Count == 1 && Simulator.Trains[0] == Simulator.PlayerLocomotive?.Train
            && Simulator.PlayerLocomotive is MSTSDieselLocomotive
            && Simulator.PlayerLocomotive.Train.Cars.Count == 1
            && Simulator.AI.AITrains.Count == 0 && Simulator.AI.StartList.Count == 0 && Simulator.AI.AutoGenTrains.Count == 0;

        private ImmutableArray<byte> CaptureInterimCheckpoint()
        {
            // SaveTrains can reorder the train list. Do not let an optional checkpoint mutate the live run.
            if (!InterimSimulationSupported() || Simulator.AI.TrainsToAdd.Count != 0 || Simulator.AI.TrainsToRemove.Count != 0
                || Simulator.AI.TrainsToRemoveFromAI.Count != 0 || Simulator.Trains.Any(train => train.AuxActionsContainer.SpecAuxActions.Count != 0))
                return default;

            double gameTime = Simulator.GameTime;
            try
            {
                MSTSLocomotive locomotive = GetIdleBrakeJournalTarget(false, true);
                RequireSnapshotReadyJournalCabControls(locomotive);
                long start = Stopwatch.GetTimestamp();
                JournalSegmentBaseline snapshot = CaptureJournalBaselineAsync(periodicCommandJournal.SessionId, periodicCommandJournal.BaselineId,
                    commandJournalSelections, true, interim: true).AsTask().GetAwaiter().GetResult().Baseline;
                byte[] bytes = JournalSnapshotFile.Freeze(snapshot);
                nextInterimCheckpoint = gameTime + Simulator.InterimCheckpointIntervalSeconds;
                Trace.TraceInformation(FormattableString.Invariant($"Interim journal checkpoint captured: {bytes.Length} bytes in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms."));
                return ImmutableCollectionsMarshal.AsImmutableArray(bytes);
            }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException or MemoryPackSerializationException)
            {
                nextInterimCheckpoint = gameTime + Math.Min(1, Simulator.InterimCheckpointIntervalSeconds);
                Trace.TraceInformation($"Interim journal checkpoint deferred: {error.Message}");
                return default;
            }
        }
    }
}