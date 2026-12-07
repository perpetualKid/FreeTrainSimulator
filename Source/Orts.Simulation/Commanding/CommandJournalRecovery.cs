using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Orts.Simulation.Commanding
{
    public static class CommandJournalRecovery
    {
        public const int MaximumUpdates = 1_000_000;
        public const double StepSeconds = 0.125;
        public const double DefaultMarginSeconds = 10;

        internal const int MaxRetainedPairs = 16;
        internal const int MaxRetainedBatches = 1024;
        internal const int MaxRetainedInputs = 16_384;

        /// <summary>Resolves same-stem pairs in an explicitly chosen session folder, starting at 0001 without gaps.</summary>
        public static IReadOnlyList<(string JournalPath, string BaselinePath)> DiscoverSessionPairs(string sessionFolder)
        {
            string path = Path.GetFullPath(sessionFolder);
            string[] journals = Directory.EnumerateFiles(path, "*.journal").Order(StringComparer.Ordinal).ToArray();
            if (journals.Length == 0)
                throw new InvalidDataException($"Session folder '{path}' has no .journal files; expected 0001.journal.");

            (string JournalPath, string BaselinePath)[] pairs = new (string, string)[journals.Length];
            for (int index = 0; index < journals.Length; index++)
            {
                string expectedName = FormattableString.Invariant($"{index + 1:D4}.journal");
                string name = Path.GetFileName(journals[index]);
                if (!string.Equals(name, expectedName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Expected '{expectedName}' in session folder '{path}', but found '{name}'.");
                pairs[index] = ResolvePair(journals[index]);
            }
            return pairs;
        }

        /// <summary>Resolves the baseline accompanying an explicitly chosen journal file.</summary>
        public static (string JournalPath, string BaselinePath) ResolvePair(string journalFile)
        {
            string journalPath = Path.GetFullPath(journalFile);
            if (!string.Equals(Path.GetExtension(journalPath), ".journal", StringComparison.OrdinalIgnoreCase) || !File.Exists(journalPath))
                throw new FileNotFoundException($"Journal file not found: '{journalPath}'.", journalPath);

            string baselinePath = Path.ChangeExtension(journalPath, ".baseline");
            return !File.Exists(baselinePath)
                ? throw new FileNotFoundException($"Missing baseline '{baselinePath}' for journal '{journalPath}'.", baselinePath)
                : ((string JournalPath, string BaselinePath))(journalPath, baselinePath);
        }

        /// <summary>Advances a staged recovery through the simulator's bounded update path, stopping at the exclusive cutoff.</summary>
        public static void AdvanceToCutoff(Simulator simulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(simulator);
            cancellationToken.ThrowIfCancellationRequested();
            for (int update = 0; update < MaximumUpdates && !simulator.Log.ReplayCutoff; update++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                double step = simulator.Log.PendingReplayWork ? 0 : StepSeconds;
                ReplayUpdateResult result = simulator.Update(step, ReplayWaitMode.Accelerated);
                if (result.Status == ReplayPlaybackState.Cutoff)
                    return;
                if (result.Status != ReplayPlaybackState.Running)
                    throw new InvalidOperationException(FormattableString.Invariant($"Replay stopped before cutoff at clock {simulator.ClockTime:R}: {result.Status}."));
                if (result.ConsumedClockSeconds <= 0 && !result.WorkBudgetPending)
                    throw new InvalidOperationException(FormattableString.Invariant($"Replay made no progress at clock {simulator.ClockTime:R}."));
            }

            if (!simulator.Log.ReplayCutoff)
                throw new InvalidOperationException(FormattableString.Invariant($"Replay exceeded the update limit before cutoff at clock {simulator.ClockTime:R}."));
        }
    }
}