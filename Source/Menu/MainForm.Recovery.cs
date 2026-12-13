using FreeTrainSimulator.Models.Recovery;

namespace FreeTrainSimulator.Menu
{
    public partial class MainForm
    {
        private RecoveryCandidate selectedRecoveryCandidate;
        private string selectedRecoveryProfile;
        private string selectedLinkedSavePath;
        private string selectedReplayCheckpointPath;

        internal (string SavePath, string ProfileName) TakeCheckpointReplaySelection()
        {
            (string, string) selection = (selectedReplayCheckpointPath, selectedRecoveryProfile);
            if (selectedReplayCheckpointPath != null)
            {
                selectedReplayCheckpointPath = null;
                selectedRecoveryProfile = null;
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