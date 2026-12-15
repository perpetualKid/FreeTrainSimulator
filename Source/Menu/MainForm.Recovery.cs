using FreeTrainSimulator.Models.Recovery;

namespace FreeTrainSimulator.Menu
{
    public partial class MainForm
    {
        private RecoveryCandidate selectedRecoveryCandidate;
        private string selectedRecoveryProfile;
        private string selectedLinkedSavePath;
        private string selectedReplayCheckpointPath;
        private bool selectedReplayFromPreviousCheckpoint;

        internal (string SavePath, string ProfileName, bool FromPrevious) TakeCheckpointReplaySelection()
        {
            (string, string, bool) selection = (selectedReplayCheckpointPath, selectedRecoveryProfile, selectedReplayFromPreviousCheckpoint);
            if (selectedReplayCheckpointPath != null)
            {
                selectedReplayCheckpointPath = null;
                selectedRecoveryProfile = null;
                selectedReplayFromPreviousCheckpoint = false;
            }
            return selection;
        }

        internal (RecoveryCandidate Candidate, string ProfileName) TakeRecoverySelection()
        {
            RecoveryCandidate candidate = selectedRecoveryCandidate;
            string profileName = selectedRecoveryProfile;
            selectedRecoveryCandidate = null;
            selectedRecoveryProfile = null;
            return (candidate, profileName);
        }

        internal string TakeLinkedSaveSelection()
        {
            string savePath = selectedLinkedSavePath;
            selectedLinkedSavePath = null;
            return savePath;
        }
    }
}