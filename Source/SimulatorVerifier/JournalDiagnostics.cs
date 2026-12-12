using System.Collections.Immutable;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal sealed class JournalDiagnostics
    {
        /// <summary>The effective recovery margin in simulation seconds.</summary>
        public double MarginSeconds { get; }

        /// <summary>An immutable snapshot of failed comparisons in measurement order, or null if no comparison ran.</summary>
        public ImmutableArray<JournalMismatchField>? MismatchedFields { get; }

        public JournalDiagnostics(double marginSeconds, ImmutableArray<JournalMismatchField>? mismatchedFields)
        {
            MarginSeconds = marginSeconds;
            MismatchedFields = mismatchedFields;
        }
    }
}