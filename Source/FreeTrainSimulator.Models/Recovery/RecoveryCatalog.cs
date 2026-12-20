using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace FreeTrainSimulator.Models.Recovery
{
    /// <summary>Locates recovery artifacts without reading journal entries or simulator snapshots.</summary>
    public static class RecoveryCatalog
    {
        /// <summary>The maximum number of baseline and journal pairs in a retained chain.</summary>
        public const int MaxRetainedPairs = 16;

        public const string ContinueSnapshotName = "continue.snapshot";
        public const string CleanCloseName = "continue.closed";
        public const int ContinueSnapshotPayloadLimit = 64 * 1024 * 1024;
        public static ReadOnlySpan<byte> CleanCloseSignature => "FTSCL1"u8;
        public static ReadOnlySpan<byte> ContinueSnapshotSignature => "FTSCS1"u8;

        public static bool ContinueAvailable(RecoveryCandidate candidate)
        {
            if (candidate?.RecoverAvailable != true)
                return false;
            try
            {
                _ = ReadCleanCloseDigest(candidate.FolderPath);
                string path = Path.Combine(candidate.FolderPath, ContinueSnapshotName);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    return false;
                using (FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Span<byte> signature = stackalloc byte[ContinueSnapshotSignature.Length];
                    long payloadLength = stream.Length - signature.Length - SHA256.HashSizeInBytes;
                    if (payloadLength is <= 0 or > ContinueSnapshotPayloadLimit)
                        return false;
                    stream.ReadExactly(signature);
                    return signature.SequenceEqual(ContinueSnapshotSignature);
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>Reads the fixed-size clean-close record, not the snapshot it identifies.</summary>
        public static byte[] ReadCleanCloseDigest(string folder)
        {
            const int digestSize = SHA256.HashSizeInBytes;
            string path = Path.Combine(folder, CleanCloseName);
            _ = ProbeRecoveryFile(path, false, false, out _);
            using (FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Span<byte> signature = stackalloc byte[CleanCloseSignature.Length];
                if (stream.Length != signature.Length + 2 * digestSize)
                    throw new InvalidDataException("Invalid clean-close record length.");
                stream.ReadExactly(signature);
                byte[] digest = new byte[digestSize];
                stream.ReadExactly(digest);
                Span<byte> checksum = stackalloc byte[digestSize];
                stream.ReadExactly(checksum);
                if (!signature.SequenceEqual(CleanCloseSignature) || !checksum.SequenceEqual(SHA256.HashData(digest)))
                    throw new InvalidDataException("Invalid clean-close record.");
                return digest;
            }
        }

        /// <summary>Lists readable sessions with supported baseline framing, without validating journal or snapshot contents.</summary>
        public static ImmutableArray<RecoveryCandidate> DiscoverCandidates(string recoveryFolder) => DiscoverCandidates(recoveryFolder, false);

        /// <summary>Also lists origins that may support exact replay even when a later pair is incomplete.</summary>
        public static ImmutableArray<RecoveryCandidate> DiscoverTimelineCandidates(string recoveryFolder) => DiscoverCandidates(recoveryFolder, true);

        private static ImmutableArray<RecoveryCandidate> DiscoverCandidates(string recoveryFolder, bool includePrefixCandidates)
        {
            ImmutableArray<RecoveryCandidate>.Builder candidates = ImmutableArray.CreateBuilder<RecoveryCandidate>();
            try
            {
                foreach (string folder in Directory.EnumerateDirectories(recoveryFolder))
                {
                    if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out _) || !File.Exists(Path.Combine(folder, "0001.journal")))
                        continue;

                    try
                    {
                        candidates.Add(ProbeSession(folder));
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        if (!includePrefixCandidates)
                            continue;
                        try
                        {
                            candidates.Add(ProbeSession(folder, prefixOnly: true));
                        }
                        catch (Exception prefixError) when (prefixError is IOException or InvalidDataException or UnauthorizedAccessException)
                        {
                            // Unreadable, incomplete, or disappearing origins do not prevent listing other candidates.
                        }
                    }
                }
            }
            catch (DirectoryNotFoundException)
            {
                return ImmutableArray<RecoveryCandidate>.Empty;
            }

            return candidates.ToImmutable();
        }

        /// <summary>Reads optional launch details without validating the recovery journal. Returns null when unavailable.</summary>
        public static Task<RecoverySummary> ReadSummaryAsync(RecoveryCandidate candidate, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            return RecoveryBaselineHeaderCodec.ReadAsync(candidate.FolderPath, cancellationToken);
        }

        /// <summary>Checks the selected session's files and reads its optional launch details.</summary>
        public static Task<RecoverySummary> ReadSessionSummaryAsync(string sessionFolder, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ReadSummaryAsync(ProbeSession(sessionFolder), cancellationToken);
        }

        /// <summary>Reads optional recording profile and launch details from the retained origin.</summary>
        public static Task<RecoverySummary> ReadOriginSummaryAsync(string sessionFolder, CancellationToken cancellationToken) =>
            RecoveryBaselineHeaderCodec.ReadAsync(sessionFolder, cancellationToken);

        private static RecoveryCandidate ProbeSession(string sessionFolder) => ProbeSession(sessionFolder, false);

        private static RecoveryCandidate ProbeSession(string sessionFolder, bool prefixOnly)
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sessionFolder));
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Unexpected reparse point at '{folder}'.");
            RecoverySessionLease.RequireUnleasedSession(folder);

            ImmutableArray<(string JournalPath, string BaselinePath)> pairs = prefixOnly ? DiscoverSessionPrefixPairs(folder) : DiscoverSessionPairs(folder);
            if (pairs.Length > MaxRetainedPairs)
                throw new InvalidDataException($"Too many recovery segments in '{folder}'.");

            DateTime lastWriteUtc = DateTime.MinValue;
            bool replayOnly = false;
            for (int index = 0; index < pairs.Length; index++)
            {
                (string journal, string baseline) = pairs[index];
                // The recorder holds FileShare.None. Do not list a session while it is active.
                DateTime journalWriteTime = ProbeRecoveryFile(journal, validateBaseline: false, allowEmpty: prefixOnly && index > 0, out _);
                if (!prefixOnly || index == 0)
                {
                    _ = ProbeRecoveryFile(baseline, validateBaseline: true, allowEmpty: false, out bool baselineReplayOnly);
                    replayOnly |= baselineReplayOnly;
                }
                journalWriteTime = GetLegacyContinuationWriteTime(journal, journalWriteTime);
                if (journalWriteTime > lastWriteUtc)
                    lastWriteUtc = journalWriteTime;
            }
            return new RecoveryCandidate { FolderPath = folder, LastWriteUtc = lastWriteUtc, RecoverAvailable = !prefixOnly && !replayOnly };
        }

        private static DateTime GetLegacyContinuationWriteTime(string journal, DateTime rootWriteTime)
        {
            // Older writers did not refresh the root; their 1,024-batch cap allowed at most 31 parts.
            string firstPart = FormattableString.Invariant($"{journal}.{1:D19}.part");
            if (!File.Exists(firstPart))
                return rootWriteTime;

            int low = 1;
            int high = 31;
            while (low < high)
            {
                int middle = (low + high + 1) / 2;
                if (File.Exists(FormattableString.Invariant($"{journal}.{middle:D19}.part")))
                    low = middle;
                else
                    high = middle - 1;
            }
            DateTime legacyWriteTime = File.GetLastWriteTimeUtc(FormattableString.Invariant($"{journal}.{low:D19}.part"));
            return legacyWriteTime > rootWriteTime ? legacyWriteTime : rootWriteTime;
        }

        private static DateTime ProbeRecoveryFile(string path, bool validateBaseline, bool allowEmpty, out bool replayOnly)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Unexpected reparse point at '{path}'.");

            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 0))
            {
                if (!allowEmpty && stream.Length == 0)
                    throw new InvalidDataException($"Empty recovery file '{path}'.");
                replayOnly = validateBaseline && RecoveryBaselineHeaderCodec.ReadReplayOnly(stream);
                return File.GetLastWriteTimeUtc(stream.SafeFileHandle);
            }
        }

        /// <summary>Resolves same-stem pairs in segment order, starting at 0001 without gaps.</summary>
        public static ImmutableArray<(string JournalPath, string BaselinePath)> DiscoverSessionPairs(string sessionFolder)
        {
            string path = Path.GetFullPath(sessionFolder);
            string[] journals = Directory.EnumerateFiles(path, "*.journal").Take(MaxRetainedPairs + 1).ToArray();
            if (journals.Length > MaxRetainedPairs)
                throw new InvalidDataException($"Too many recovery segments in '{path}'.");
            if (journals.Length == 0)
                throw new InvalidDataException($"Session folder '{path}' has no .journal files; expected 0001.journal.");

            Array.Sort(journals, StringComparer.Ordinal);
            ImmutableArray<(string JournalPath, string BaselinePath)>.Builder pairs = ImmutableArray.CreateBuilder<(string JournalPath, string BaselinePath)>(journals.Length);
            for (int index = 0; index < journals.Length; index++)
            {
                string expectedName = FormattableString.Invariant($"{index + 1:D4}.journal");
                string name = Path.GetFileName(journals[index]);
                if (!string.Equals(name, expectedName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Expected '{expectedName}' in session folder '{path}', but found '{name}'.");
                pairs.Add(ResolvePair(journals[index]));
            }
            return pairs.MoveToImmutable();
        }

        /// <summary>Finds candidate pairs for exact replay. The consumer validates only the pairs needed to reach its marker.</summary>
        public static ImmutableArray<(string JournalPath, string BaselinePath)> DiscoverSessionPrefixPairs(string sessionFolder) => DiscoverSessionPrefixPairs(sessionFolder, 1);

        /// <summary>Finds contiguous candidate pairs starting at the specified segment without looking for earlier pairs.</summary>
        public static ImmutableArray<(string JournalPath, string BaselinePath)> DiscoverSessionPrefixPairs(string sessionFolder, int firstSegment)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(firstSegment, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(firstSegment, MaxRetainedPairs);
            string path = Path.GetFullPath(sessionFolder);
            ImmutableArray<(string JournalPath, string BaselinePath)>.Builder pairs = ImmutableArray.CreateBuilder<(string JournalPath, string BaselinePath)>();
            for (int segment = firstSegment; segment <= MaxRetainedPairs; segment++)
            {
                string journal = Path.Combine(path, FormattableString.Invariant($"{segment:D4}.journal"));
                if (!File.Exists(journal))
                    break;
                pairs.Add((journal, Path.ChangeExtension(journal, ".baseline")));
            }
            return pairs.Count == 0
                ? firstSegment == 1
                    ? DiscoverSessionPairs(path)
                    : throw new FileNotFoundException($"Retained handoff {firstSegment} was not found in '{path}'.")
                : pairs.ToImmutable();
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
    }
}