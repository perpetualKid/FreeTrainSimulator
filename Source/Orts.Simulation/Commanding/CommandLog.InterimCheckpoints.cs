using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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

        /// <summary>Validates the entire required prefix, then skips simulation up to the latest usable interim checkpoint.</summary>
        public static async Task<(Simulator Simulator, int? Segment, long? Batch, long JournalFrameBytes, long SpoolBytes)> ReplayJournalUsingInterimCheckpointAsync(
            ImmutableArray<(string JournalPath, string BaselinePath)> pairs, Guid checkpointId, Guid? expectedSessionId,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(initializeSimulator);
            if (checkpointId == Guid.Empty)
                throw new ArgumentException("Exact journal replay requires a checkpoint ID.", nameof(checkpointId));

            List<InterimReplayStart> candidates = [];
            using (ValidatedJournalPrefix prefix = await JournalPrefixScanner.ReadValidatedJournalPrefixAsync(pairs, ResolveCommandJournalPair,
                recoveryMarginSeconds: 0, checkpointId, expectedSessionId, startSegment: 1, startMarker: null, previousSaves: null,
                encodePortableTerminal: false, requirePortableEnd: false, trustedHandoff: false, interimStarts: candidates, cancellationToken).ConfigureAwait(false))
            {
                long spoolBytes = prefix.Spool.Position;
                (Simulator simulator, InterimReplayStart anchor) = await TryStageInterimAsync(prefix, candidates, exact: true, initializeSimulator, cancellationToken).ConfigureAwait(false);
                simulator ??= await StageValidatedJournalAsync(prefix, exact: true, initializeSimulator, cancellationToken).ConfigureAwait(false);
                return (simulator, anchor?.Segment, anchor?.Batch, prefix.JournalFrameBytes, spoolBytes);
            }
        }

        private static async Task<(Simulator Simulator, InterimReplayStart Anchor)> TryStageInterimAsync(ValidatedJournalPrefix prefix, List<InterimReplayStart> candidates, bool exact, 
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            // Interim anchors do not preserve the full adhesion state or prior fidelity limitations.
            if (prefix.HistoryRequiresFullReplay)
                return (null, null);
            for (int index = candidates.Count - 1; index >= 0; index--)
            {
                InterimReplayStart anchor = candidates[index];
                // At the exclusive cutoff a snapshot can already contain inputs that must not be applied.
                double anchorTime = prefix.InterimJournalTimes?[anchor.Offset] ?? anchor.Clock;
                double endTime = prefix.Playback.EndJournalTime ?? prefix.Playback.EndClock;
                if (!exact && (anchorTime >= endTime || anchor.Offset <= prefix.Playback.Start.Offset))
                    continue;

                try
                {
                    JournalInterimCheckpoint checkpoint = await JournalInterimCheckpoint.ReadBoundAsync(anchor.FilePath, anchor.Batch, anchor.Digest, cancellationToken).ConfigureAwait(false);
                    JournalSegmentBaseline baseline = checkpoint.ReadBaseline();
                    if (checkpoint.Batch != anchor.Batch || !anchor.Digest.AsSpan().SequenceEqual(checkpoint.PrefixDigest.AsSpan())
                        || baseline.SessionId != anchor.Session || baseline.BaselineId != anchor.SegmentBaseline || baseline.ClockTime != anchor.Clock
                        || !anchor.GameTime.HasValue || baseline.GameTime != anchor.GameTime || baseline.ExternalVigilance != anchor.ExternalVigilance
                        || (anchor.SignalCheckpointRequired && baseline.SignalCheckpoint == null)
                        || baseline.CapturesSlipperyTrackDraws != anchor.CapturesSlipperyTrackDraws
                        || !string.Equals(baseline.RouteHierarchy, anchor.Route, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(baseline.ProfileSelections.PathId, anchor.PathId, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Interim snapshot does not match its validated journal boundary.");

                    Simulator restored = await RestoreJournalSegmentBaselineAsync(baseline, baseline.Snapshot, initializeSimulator, cancellationToken).ConfigureAwait(false);
                    if (!restored.Log.InterimSimulationSupported())
                        throw new InvalidDataException("Interim replay does not support the restored simulation configuration.");

                    Simulator simulator = await StageValidatedJournalAsync(prefix, exact, initializeSimulator, baseline.Snapshot, baseline, anchor.Offset,
                        restored, cancellationToken).ConfigureAwait(false);
                    if (!exact)
                        Trace.TraceInformation(FormattableString.Invariant($"Recovery used interim journal checkpoint from segment {anchor.Segment}, batch {anchor.Batch}, at simulation clock {anchor.Clock:R}."));
                    return (simulator, anchor);
                }
                catch (Exception error) when (JournalPrefixScanner.IsInterimCheckpointError(error))
                {
                    Trace.TraceWarning($"Skipping interim checkpoint '{anchor.FilePath}': {error.Message}");
                }
            }
            return (null, null);
        }

        private bool InterimSimulationSupported() => !Simulator.SignalEnvironment.UsesScriptedSignals
            && Simulator.WeatherType == WeatherType.Clear && !Simulator.AdvancedAdhesionEnabled
            && !adhesionInputApplied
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
                MSTSLocomotive locomotive = GetIdleBrakeJournalTarget(allowPaused: false, allowPeriodicRecording: true);
                if (locomotive.CruiseControl != null && (!locomotive.CruiseCabThrottleEquipmentAvailable || !locomotive.CruiseCabThrottleReadyForBaseline))
                    return default;
                RequireSnapshotReadyJournalCabControls(locomotive);
                long start = Stopwatch.GetTimestamp();
                JournalSegmentBaseline snapshot = CaptureJournalBaselineAsync(periodicCommandJournal.SessionId, periodicCommandJournal.BaselineId,
                    commandJournalSelections, successor: true, interim: true, recoveredBranch: false).AsTask().GetAwaiter().GetResult().Baseline;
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