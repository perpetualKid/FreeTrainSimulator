using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private ProfileSelectionsModel recoveryBranchSelections;

        /// <summary>Stages an explicitly ordered root-to-tip Explore journal chain for replay to an exclusive recovery cutoff.</summary>
        /// <remarks>
        /// Supply inactive, unchanged files and an initializer for a fresh, unstarted simulator. Advance the returned simulator
        /// with normal updates until the log reports <see cref="ReplayPlaybackState.Cutoff"/>. The recovery margin is in simulation seconds.
        /// An incomplete tail is allowed only on the last segment and does not contribute to the committed horizon.
        /// </remarks>
        public static async Task<(Simulator Simulator, bool IncompleteTail)> RecoverCommandJournalAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs, double recoveryMarginSeconds,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(retainedPairs);
            ArgumentNullException.ThrowIfNull(initializeSimulator);
            if (!double.IsFinite(recoveryMarginSeconds) || recoveryMarginSeconds < 0)
                throw new ArgumentOutOfRangeException(nameof(recoveryMarginSeconds));
            cancellationToken.ThrowIfCancellationRequested();

            int pairCount = retainedPairs.Count;
            if (pairCount is <= 0 or > RecoveryCatalog.MaxRetainedPairs)
                throw new ArgumentException($"Supply between 1 and {RecoveryCatalog.MaxRetainedPairs} retained journal pairs.", nameof(retainedPairs));

            (string JournalPath, string BaselinePath)[] paths = new (string, string)[pairCount];
            for (int index = 0; index < paths.Length; index++)
                paths[index] = ResolveCommandJournalPair(retainedPairs[index].JournalPath, retainedPairs[index].BaselinePath);

            List<IReplayJournalInput> inputs = new List<IReplayJournalInput>();
            (ReplayJournalHeader Header, int FirstInput)[] segments = new (ReplayJournalHeader, int)[pairCount];
            HashSet<Guid> baselineIds = new HashSet<Guid>();
            int batchCount = 0;
            long lastBatch = 0;
            long lastSequence = 0;
            double horizon = 0;
            bool incompleteTail = false;
            for (int index = 0; index < paths.Length; index++)
            {
                int firstInput = inputs.Count;
                ReplayJournalBatch finalBatch = null;
                ReplayJournalScan scan = await ReplayJournalFile.ScanAsync(paths[index].JournalPath, batch =>
                {
                    if (++batchCount > CommandJournalRecovery.MaxRetainedBatches || inputs.Count + batch.Inputs.Count > CommandJournalRecovery.MaxRetainedInputs)
                        throw new InvalidDataException("Retained command journals exceed the supported playback window.");
                    inputs.AddRange(batch.Inputs);
                    finalBatch = batch;
                }, cancellationToken).ConfigureAwait(false);

                ReplayJournalHeader header = scan.Header;
                ReplayJournalPredecessor predecessor = header.Predecessor;
                if (index == 0 ? predecessor != null : predecessor == null || header.SessionId != segments[0].Header.SessionId
                    || predecessor.BaselineId != segments[index - 1].Header.BaselineId || predecessor.BatchNumber != lastBatch
                    || predecessor.InputSequence != lastSequence || header.ClockTime != horizon)
                    throw new InvalidDataException("Retained command journals do not form a contiguous root-to-tip chain.");
                if (!baselineIds.Add(header.BaselineId) || (scan.IncompleteTail && index < paths.Length - 1))
                    throw new InvalidDataException("A retained journal is duplicated or has an incomplete tail before a successor.");

                segments[index] = (header, firstInput);
                lastBatch = finalBatch?.Number ?? 0;
                lastSequence = finalBatch == null ? 0 : finalBatch.FirstSequence + finalBatch.Inputs.Count - 1;
                horizon = finalBatch?.ClockTime ?? header.ClockTime;
                incompleteTail = scan.IncompleteTail;
            }

            double cutoff = Math.Max(segments[0].Header.ClockTime, horizon - recoveryMarginSeconds);
            CommandJournalStartupBaseline selected = null;
            int firstSelectedInput = 0;
            for (int index = 0; index < paths.Length; index++)
            {
                CommandJournalStartupBaseline baseline = await CommandJournalStartupBaseline.ReadAsync(paths[index].BaselinePath, cancellationToken).ConfigureAwait(false);
                (ReplayJournalHeader header, int firstInput) = segments[index];
                if (header.SessionId != baseline.SessionId || header.BaselineId != baseline.BaselineId || header.ClockTime != baseline.ClockTime)
                    throw new InvalidDataException("A retained journal header does not match its startup baseline.");
                if (selected != null && (!string.Equals(baseline.RouteHierarchy, selected.RouteHierarchy, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(baseline.ProfileSelections.PathId, selected.ProfileSelections.PathId, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Retained command journal baselines do not use the same Explore route and path.");

                // A successor snapshot can contain predecessor inputs at its own clock. At equality replay from before it.
                if (index == 0 || baseline.ClockTime < cutoff)
                {
                    selected = baseline;
                    firstSelectedInput = firstInput;
                }
            }

            Simulator simulator = await RestoreJournalStartupBaselineAsync(selected, initializeSimulator, cancellationToken).ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            ReplayCommandBuffer entries = new ReplayCommandBuffer();
            for (int index = firstSelectedInput; index < inputs.Count && inputs[index].ClockTime < cutoff; index++)
                entries.Add(inputs[index]);

            // Keep the scheduler alive through an input-free tail without dispatching anything at the cutoff.
            entries.Add(new ReplayJournalBoundary(cutoff));
            simulator.Log.brakeJournalPlayback = new BrakeJournalPlayback(locomotive, new Queue<ReplayJournalBatch>());
            simulator.Log.BeginReplay(entries, true, 0);
            if (simulator.ClockTime == cutoff)
                simulator.Update(0);
            simulator.Log.recoveryBranchSelections = CommandJournalStartupBaseline.DetachSelections(selected.ProfileSelections);
            return (simulator, incompleteTail);
        }
    }
}