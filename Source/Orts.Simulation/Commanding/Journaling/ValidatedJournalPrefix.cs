using System;
using System.Collections.Immutable;

namespace Orts.Simulation.Commanding.Journaling
{
    internal sealed class ValidatedJournalPrefix : IDisposable
    {
        public JournalPlaybackSpool Spool { get; set; }
        public required JournalSegmentBaseline Baseline { get; init; }
        public required JournalPlaybackWindow Playback { get; init; }
        public JournalPlaybackWindow LeadIn { get; init; }
        public required bool RecordsSteps { get; init; }
        public required bool IncompleteTail { get; init; }
        public bool HistoryRequiresFullReplay { get; init; }
        public bool AllowActivityTraffic { get; init; }
        public required ImmutableArray<JournalFileExtent> PortableFiles { get; init; }
        public ReadOnlyMemory<byte> TerminalFrame { get; init; }
        public long JournalFrameBytes { get; init; }
        public required ImmutableArray<InterimReplayStart> InterimStarts { get; init; }

        public void Dispose() => Spool?.Dispose();
    }
}
