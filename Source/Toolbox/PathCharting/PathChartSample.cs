using FreeTrainSimulator.Common.Position;

namespace FreeTrainSimulator.Toolbox.PathCharting
{
    /// <summary>A point on placed track geometry in the direction of the main traversal.</summary>
    public readonly record struct PathChartSample
    {
        /// <summary>Cumulative travel distance in metres.</summary>
        public required double Distance { get; init; }

        /// <summary>Placed track elevation in metres.</summary>
        public required double Elevation { get; init; }

        /// <summary>Local rise divided by horizontal run, in percent; positive uphill.</summary>
        public required double GradePercent { get; init; }

        /// <summary>Signed reciprocal curve radius per kilometre; positive right in travel direction.</summary>
        public required double CurvaturePerKilometre { get; init; }

        /// <summary>Exact location on the placed section geometry.</summary>
        public required WorldLocation Location { get; init; }
    }
}