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
        private bool selectedExactContinue;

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

        internal (RecoveryCandidate Candidate, string ProfileName, bool ExactContinue) TakeRecoverySelection()
        {
            RecoveryCandidate candidate = selectedRecoveryCandidate;
            string profileName = selectedRecoveryProfile;
            bool exactContinue = selectedExactContinue;
            selectedRecoveryCandidate = null;
            selectedRecoveryProfile = null;
            selectedExactContinue = false;
            return (candidate, profileName, exactContinue);
        }

        internal string TakeLinkedSaveSelection()
        {
            string savePath = selectedLinkedSavePath;
            selectedLinkedSavePath = null;
            return savePath;
        }
    }
}