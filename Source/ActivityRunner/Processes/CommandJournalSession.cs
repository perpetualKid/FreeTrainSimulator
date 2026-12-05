using System.Windows.Forms;
using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;

using Orts.ActivityRunner.Viewer3D;
using Orts.Simulation;
using Orts.Simulation.Commanding;

namespace Orts.ActivityRunner.Processes
{
    internal sealed class CommandJournalSession
    {
        private readonly CommandJournalRecording recording;
        private readonly Confirmer confirmer;
        private bool warningShown;

        internal CommandJournalSession(CommandJournalRecording recording, Confirmer confirmer)
        {
            this.recording = recording;
            this.confirmer = confirmer;
        }

        internal void NotifyFailure()
        {
            if (!warningShown && recording.RecordingFailed)
            {
                warningShown = true;
                confirmer.Message(ConfirmLevel.Warning,
                    Viewer.Catalog.GetString("Command journal recording stopped. You can still save the game manually."));
            }
        }

        internal void DrainOnShutdown()
        {
            // Quitting waits for the final durable write after the simulation workers have stopped.
            CommandJournalDrainResult result = recording.StopAsync().GetAwaiter().GetResult();
            if (!result.CompletedCleanly && !warningShown)
            {
                string warning = Viewer.Catalog.GetString("Command journal recording did not finish normally. See the log for details.");
                MessageBox.Show(warning, RuntimeInfo.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}