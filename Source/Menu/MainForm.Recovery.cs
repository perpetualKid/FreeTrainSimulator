using FreeTrainSimulator.Models.Recovery;

namespace FreeTrainSimulator.Menu
{
    public partial class MainForm
    {
        private RecoveryCandidate selectedRecoveryCandidate;
        private string selectedRecoveryProfile;
        private string selectedLinkedSavePath;
        private string selectedReplayCheckpointPath;
        private ResumeForm.CheckpointPlayback selectedCheckpointPlayback;
        private bool selectedExactContinue;

        internal (string SavePath, string ProfileName, ResumeForm.CheckpointPlayback Playback) TakeCheckpointReplaySelection()
        {
            (string, string, ResumeForm.CheckpointPlayback) selection = (selectedReplayCheckpointPath, selectedRecoveryProfile, selectedCheckpointPlayback);
            if (selectedReplayCheckpointPath != null)
            {
                selectedReplayCheckpointPath = null;
                selectedRecoveryProfile = null;
                selectedCheckpointPlayback = ResumeForm.CheckpointPlayback.Seek;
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