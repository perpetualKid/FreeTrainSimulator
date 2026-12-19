using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        /// <summary>Reads and validates a manual replay without attaching it to a simulator.</summary>
        public static async Task<ReplayHistorySnapshot> ReadReplayHistoryAsync(string filePath, double snapshotClock, CancellationToken cancellationToken)
        {
            (Collection<IReplayEntry> entries, bool cameraOmitted) = await ReadValidatedReplayHistoryAsync(filePath, snapshotClock, cancellationToken).ConfigureAwait(false);
            ReplayHistorySnapshot history = new ReplayHistorySnapshot(entries.ToImmutableArray(), cameraOmitted);
            cancellationToken.ThrowIfCancellationRequested();
            return history;
        }

        /// <summary>Installs validated history without sharing the mutable log collection.</summary>
        public void InstallReplayHistory(ReplayHistorySnapshot history, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(history);
            cancellationToken.ThrowIfCancellationRequested();
            InstallReplayHistory(new Collection<IReplayEntry>(history.Entries.ToList()), history.CameraHistoryOmitted, cancellationToken);
        }

        private static async Task<(Collection<IReplayEntry> Entries, bool CameraOmitted)> ReadValidatedReplayHistoryAsync(
            string filePath, double snapshotClock, CancellationToken cancellationToken)
        {
            (Collection<IReplayEntry> entries, bool cameraOmitted) = await ReplayFile.ReadAsync(filePath, cancellationToken).ConfigureAwait(false);
            if (entries[^1].ClockTime != snapshotClock)
                throw new InvalidDataException("The replay endpoint does not match the saved snapshot clock.");
            cancellationToken.ThrowIfCancellationRequested();
            return (entries, cameraOmitted);
        }

        private void InstallReplayHistory(Collection<IReplayEntry> entries, bool cameraOmitted, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReplayHistory = entries;
            manualHistoryState = ManualHistoryState.Available;
            cameraHistoryOmitted = cameraOmitted;
            liveCameraActivity = false;
        }

        /// <summary>Finds an eligible checkpoint in history that has not yet been installed.</summary>
        public static int FindReplayCheckpoint(ReplayHistorySnapshot history, Predicate<ReplaySaveMarker> snapshotExists)
        {
            ArgumentNullException.ThrowIfNull(history);
            return FindReplayCheckpoint(history.Entries, snapshotExists);
        }

        /// <summary>Checks the restored simulator's traction state before installing the selected history.</summary>
        public bool CanReplayTractionSwitchCheckpoint(ReplayHistorySnapshot history)
        {
            ArgumentNullException.ThrowIfNull(history);
            return !history.Entries.Any(entry => entry is ReplayEntry<TractionSwitchRequest>) || !TractionSwitchCheckpointIncomplete();
        }

        private static int FindReplayCheckpoint(IReadOnlyList<IReplayEntry> entries, Predicate<ReplaySaveMarker> snapshotExists)
        {
            ArgumentNullException.ThrowIfNull(snapshotExists);
            if (RequiresOriginForManualReplay(entries))
                return -1;

            bool containsTractionInputs = entries.Any(entry => entry is ReplayEntry<TractionSwitchRequest>);
            double earliestSuffixTime = double.PositiveInfinity;
            for (int index = entries.Count - 1; index >= 0; index--)
            {
                IReplayEntry entry = entries[index];
                // The terminal marker describes the selected save, not an earlier replay starting point.
                if (index < entries.Count - 1 && entry is ReplaySaveMarker marker
                    && (!containsTractionInputs || marker.TractionSwitchCheckpointIncomplete == false)
                    && marker.ClockTime < earliestSuffixTime && snapshotExists(marker))
                    return index;
                earliestSuffixTime = Math.Min(earliestSuffixTime, entry.ClockTime);
            }
            return -1;
        }

        private static bool RequiresOriginForManualReplay(IEnumerable<IReplayEntry> entries) => entries.Any(entry => entry is ReplayEntry<PlayerPowerRequest>
            or ReplayEntry<OutOfControlResetRequest> or ReplayEntry<JunctionSwitchRequest>
            or ReplayEntry<MovingTableReplayRequest> or ReplayEntry<RefillRequest>
            or ReplayEntry<ActivityAcknowledgementRequest> or ReplayEntry<CabChangeRequest> or ReplayEntry<UncoupleRequest> or ReplayEntry<EndOfTrainMountRequest>
            or ReplayEntry<ReverserRequest>
            or ReplayEntry<CabButtonRequest> or ReplayEntry<ThrottleReplayRequest> or ReplayEntry<BrakeHandleRequest> or ReplayEntry<SafetyControlRequest>
            or ReplayEntry<TcsControlRequest> or ReplayEntry<DistributedPowerRequest> or ReplayEntry<CarOperationRequest>
            or ReplayEntry<EndOfTrainControlRequest>);
    }
}