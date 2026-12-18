using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;

using Orts.ActivityRunner.Viewer3D;
using Orts.Simulation;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding;

namespace Orts.ActivityRunner.Processes
{
    internal sealed class CommandJournalSession
    {
        private readonly string sessionFolder;
        private readonly Confirmer confirmer;
        private readonly CommandJournalRecording recording;
        private bool warningShown;
        private bool retentionHeadroomWarningShown;

        internal CommandJournalSession(CommandJournalRecording recording, Confirmer confirmer, Guid sessionId, string sessionFolder)
        {
            this.recording = recording;
            this.confirmer = confirmer;
            SessionId = sessionId;
            this.sessionFolder = sessionFolder;
        }

        internal Guid SessionId { get; }

        internal bool RecordingActive => recording.RecordingActive;

        internal static bool IsPublicationFailure(Exception error) => error is IOException or UnauthorizedAccessException or InvalidDataException 
            or InvalidOperationException or ArgumentException or MemoryPackSerializationException;

        internal void NotifyRecordingStatus(double clock)
        {
            if (!warningShown && recording.RecordingFailed)
            {
                warningShown = true;
                confirmer.Message(ConfirmLevel.Warning, recording.RetentionLimitReached ? GetRetentionLimitWarning()
                    : Viewer.Catalog.GetString("Recovery recording stopped. Earlier recorded progress is still available. You can still save and resume. See the log for details."));
            }
            else if (!retentionHeadroomWarningShown && recording.HasLowRetentionHeadroom(clock))
            {
                retentionHeadroomWarningShown = true;
                confirmer.Message(ConfirmLevel.Warning,
                    Viewer.Catalog.GetString("Recovery recording is nearing its history limit. You can still save manually."));
            }
        }

        internal void DrainOnShutdown(bool explicitQuit, CommandLog log, Func<ValueTask<ViewerSaveState>> captureViewer)
        {
            // Quitting waits for the final durable write after the simulation workers have stopped.
            bool active = recording.RecordingActive;
            if (explicitQuit && active)
            {
                try
                {
                    log.PublishCleanJournalCloseAsync(recording, sessionFolder, captureViewer).GetAwaiter().GetResult();
                }
                catch (Exception error) when (IsPublicationFailure(error))
                {
                    Trace.TraceWarning($"Could not publish Exact Continue for '{sessionFolder}': {error}");
                }
            }

            CommandJournalDrainResult result = recording.StopAsync().GetAwaiter().GetResult();
            if (active || !result.CompletedCleanly)
            {
                Trace.TraceInformation($"Command journal shutdown: session={SessionId:N}; clean={result.CompletedCleanly}; final batch inputs={result.FinalBatchInputCount}; unacknowledged inputs={result.UnacknowledgedInputCount}; explicit quit={explicitQuit}.");
            }

            if (!result.CompletedCleanly && !warningShown)
            {
                string warning = recording.RetentionLimitReached ? GetRetentionLimitWarning()
                    : Viewer.Catalog.GetString("Command journal recording did not finish normally. See the log for details.");
                MessageBox.Show(warning, RuntimeInfo.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static string GetRetentionLimitWarning() => Viewer.Catalog.GetString("Recovery recording stopped at the history limit. Only the baseline and previously committed progress are available for recovery. You can still save manually.");
    }
}