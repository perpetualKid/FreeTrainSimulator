using GetText;

namespace FreeTrainSimulator.Toolbox.ToolWindows
{
    /// <summary>Immutable whole-path orientation choice and its session-owned request witness.</summary>
    internal sealed record TrainPathCombinationRow
    {
        /// <summary>Monotonic preparation request; never reused after cancellation or source replacement.</summary>
        public required long RequestVersion { get; init; }
        /// <summary>Index within this request's immutable safe orientations.</summary>
        public required int CandidateIndex { get; init; }
        /// <summary>Name of the first independently saved input.</summary>
        public required string FirstName { get; init; }
        /// <summary>Name of the second independently saved input.</summary>
        public required string SecondName { get; init; }
        /// <summary>Whether the first input is reversed.</summary>
        public required bool FirstReversed { get; init; }
        /// <summary>Whether the second input is reversed.</summary>
        public required bool SecondReversed { get; init; }
        /// <summary>Starting endpoint label after orientation.</summary>
        public required string Start { get; init; }
        /// <summary>Ending endpoint label after orientation.</summary>
        public required string End { get; init; }

        /// <summary>Localized direction and endpoint summary, evaluated at the presentation boundary.</summary>
        public string Description => CatalogManager.Catalog.GetString("{0} ({1}); then {2} ({3}). Start: {4}. End: {5}.",
            FirstName, Direction(FirstReversed), SecondName, Direction(SecondReversed), Start, End);

        private static string Direction(bool reversed) => reversed
            ? CatalogManager.Catalog.GetString("reversed") : CatalogManager.Catalog.GetString("original direction");
    }
}