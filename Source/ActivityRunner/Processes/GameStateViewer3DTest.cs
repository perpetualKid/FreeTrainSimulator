using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Diagnostics;
using FreeTrainSimulator.Common.Logging;

using Orts.Simulation;

namespace Orts.ActivityRunner.Processes
{
    internal sealed class GameStateViewer3DTest : GameState
    {
        public bool Passed { get; set; }
        public double LoadTime { get; set; }

        public GameStateViewer3DTest()
        {
        }

        internal override Task Load()
        {
            Game.PopState();
            return base.Load();
        }

        protected override void Dispose(bool disposing)
        {
            ExportTestSummary(Passed, LoadTime);
            Environment.ExitCode = Passed ? 0 : 1;
            base.Dispose(disposing);
        }

        private static void ExportTestSummary(bool passed, double loadTime)
        {
            ApplicationSession session = ApplicationSession.Current;
            string summaryFileName = ActivityTestReports.SummaryPath(session);
            if (summaryFileName == null)
                return;

            try
            {
                using (StreamWriter writer = ActivityTestReports.OpenSummaryForAppend(summaryFileName))
                {
                    // Route, Activity, Passed, Errors, Warnings, Infos, Load ClockTime, Frame Rate
                    writer.WriteLine($"{Simulator.Instance.RouteModel?.Name?.Replace(",", ";", StringComparison.OrdinalIgnoreCase)},{Simulator.Instance.ActivityModel?.Name?.Replace(",", ";", StringComparison.OrdinalIgnoreCase)},{(passed ? "Yes" : "No")}," +
                        $"{(session?.DiagnosticEventCount(TraceEventType.Critical) ?? 0) + (session?.DiagnosticEventCount(TraceEventType.Error) ?? 0)}," +
                        $"{session?.DiagnosticEventCount(TraceEventType.Warning) ?? 0}," +
                        FormattableString.Invariant($"{session.DiagnosticEventCount(TraceEventType.Information)},{loadTime:F1},{MetricCollector.Instance.Metrics[SlidingMetric.FrameRate].SmoothedValue:F1}"));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Could not update the activity test summary: {error.Message}");
            }
        }
    }
}
