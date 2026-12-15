using System.CommandLine;
using System.IO;

using FreeTrainSimulator.Common;

using GetText;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner;

namespace Tests.FreeTrainSimulator.ActivityRunner
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class ActivityRunnerCommandLineTests
    {
        [TestMethod]
        [DataRow("--recover", @"C:\Recovery Folder\session", "--profile", "Driver Profile")]
        [DataRow("--profile=Driver Profile", @"--recover=C:\Recovery Folder\session")]
        public void ReadsRecoveryOptionsWithSpaces(params string[] args)
        {
            ActivityRunnerCommandLine commandLine = Parse(args);

            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            Assert.AreEqual(@"C:\Recovery Folder\session", commandLine.RecoveryFolder);
            Assert.AreEqual("Driver Profile", commandLine.ProfileName);
            Assert.IsEmpty(commandLine.GameplayArguments);
            Assert.IsNull(commandLine.Result.Action);
        }

        [TestMethod]
        [DataRow("Driver Profile", @"C:\Recovery Folder\session")]
        [DataRow("-Night Shift", "-session folder")]
        public void ReadsRecoveryArgumentsProducedForMenu(string profileName, string sessionFolder)
        {
            ActivityRunnerCommandLine commandLine = Parse([.. ActivityRunnerLaunchArguments.CreateRecoveryArguments(profileName, sessionFolder)]);

            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            Assert.AreEqual(sessionFolder, commandLine.RecoveryFolder);
            Assert.AreEqual(profileName, commandLine.ProfileName);
            Assert.IsEmpty(commandLine.GameplayArguments);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void ReadsCheckpointReplayArgumentsProducedForMenu(bool fromPrevious)
        {
            const string profile = "-Night Shift";
            const string savePath = @"C:\Save Folder\Two Trains.save";
            ActivityRunnerCommandLine commandLine = Parse(fromPrevious
                ? [.. ActivityRunnerLaunchArguments.CreatePreviousCheckpointReplayArguments(profile, savePath)]
                : [.. ActivityRunnerLaunchArguments.CreateCheckpointReplayArguments(profile, savePath)]);
            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            Assert.IsNull(commandLine.RecoveryFolder);
            Assert.AreEqual(savePath, commandLine.ReplayCheckpointPath);
            Assert.AreEqual(fromPrevious, commandLine.ReplayFromPreviousCheckpoint);
            Assert.AreEqual(profile, commandLine.ProfileName);
            Assert.IsEmpty(commandLine.GameplayArguments);
        }

        [TestMethod]
        [DataRow("--recover=session")]
        [DataRow("--multiplayer-client=false")]
        [DataRow("-SingleplayerResume")]
        public void CheckpointReplayRejectsOtherLaunchModes(string conflictingArgument)
        {
            ActivityRunnerCommandLine commandLine = Parse("--profile=Driver", "--replay-checkpoint=run.save", conflictingArgument);
            Assert.IsNotNull(commandLine.ValidationError);
        }

        [TestMethod]
        [DataRow("--recover=session")]
        [DataRow("--multiplayer-client=false")]
        [DataRow("--replay-checkpoint=local.save")]
        [DataRow("--replay-portable-checkpoint=portable.save")]
        [DataRow("-SingleplayerResume")]
        public void PreviousCheckpointReplayRejectsOtherLaunchModes(string conflictingArgument)
        {
            ActivityRunnerCommandLine commandLine = Parse("--profile=Driver", "--replay-previous-checkpoint=run.save", conflictingArgument);
            Assert.IsNotNull(commandLine.ValidationError);
        }

        [TestMethod]
        public void ReadsPortableCheckpointWithoutSelectingAnExplicitProfile()
        {
            const string savePath = @"C:\Save Folder\Two Trains.save";
            ActivityRunnerCommandLine commandLine = Parse($"{ActivityRunnerLaunchArguments.ReplayPortableCheckpointOption}={savePath}");
            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            Assert.IsTrue(commandLine.PortableCheckpoint);
            Assert.AreEqual(savePath, commandLine.ReplayCheckpointPath);
            Assert.IsNull(commandLine.ProfileName);
        }

        [TestMethod]
        [DataRow("--recover=session")]
        [DataRow("--multiplayer-client=false")]
        [DataRow("--replay-checkpoint=local.save")]
        [DataRow("--profile=Other")]
        [DataRow("-SingleplayerResume")]
        public void PortableCheckpointRejectsOtherLaunchModes(string conflictingArgument)
        {
            ActivityRunnerCommandLine commandLine = Parse("--replay-portable-checkpoint=run.save", conflictingArgument);
            Assert.IsNotNull(commandLine.ValidationError);
        }

        [TestMethod]
        public void ReadsLinkedCheckpointResumeArgumentsProducedForMenu()
        {
            const string profile = "-Night Shift";
            const string savePath = @"C:\Save Folder\Two Trains" + FileNameExtensions.SaveFile;
            ActivityRunnerCommandLine commandLine = Parse([.. ActivityRunnerLaunchArguments.CreateResumeArguments(profile, savePath)]);

            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            Assert.IsNull(commandLine.RecoveryFolder);
            Assert.AreEqual(profile, commandLine.ProfileName);
            Assert.AreSequenceEqual(new[] { "-SingleplayerResume", savePath }, commandLine.GameplayArguments);
        }

        private static readonly string[] expectedArraySinglePlayerResume = new[] { "-SingleplayerResume", "false" };
        private static readonly string[] expectedArraySingleplayerNewGame = new[] { "-SingleplayerNewGame", "/Explorer", @"Folder\Route\Path\Train", "12:01", "Summer", "Clear" };
        private static readonly string[] expectedArraySingleplayerResumeSave = new[] { "-SingleplayerResume", "@existing-save" };

        [TestMethod]
        [DataRow("-MultiplayerClient", true)]
        [DataRow("/MultiplayerClient:", false)]
        public void LegacyMultiplayerDoesNotConsumeTheSaveName(string multiplayer, bool enabled)
        {
            ActivityRunnerCommandLine commandLine = Parse("-SingleplayerResume", multiplayer, "false");

            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            Assert.AreEqual(enabled, commandLine.MultiplayerClient);
            Assert.AreSequenceEqual(expectedArraySinglePlayerResume, commandLine.GameplayArguments);
        }

        [TestMethod]
        public void ReadsCaseInsensitiveStartupOptions()
        {
            ActivityRunnerCommandLine commandLine = Parse(@"--rEcOvEr:C:\Recovery Folder\session", "-pRoFiLe=Driver Profile");

            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            Assert.AreEqual(@"C:\Recovery Folder\session", commandLine.RecoveryFolder);
            Assert.AreEqual("Driver Profile", commandLine.ProfileName);
        }

        [TestMethod]
        public void PreservesGameplayTokensAndLegacyMultiplayerPresence()
        {
            ActivityRunnerCommandLine commandLine = Parse("-MultiplayerClient=false", "-SingleplayerNewGame", "/Explorer", @"Folder\Route\Path\Train", "12:01", "Summer", "Clear");

            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            Assert.IsTrue(commandLine.MultiplayerClient);
            Assert.AreSequenceEqual(expectedArraySingleplayerNewGame, commandLine.GameplayArguments);
        }

        [TestMethod]
        public void KeepsDefaultLaunchAndLiteralResponseFileToken()
        {
            ActivityRunnerCommandLine defaultLaunch = Parse();
            Assert.IsEmpty(defaultLaunch.Result.Errors);
            Assert.IsNull(defaultLaunch.ValidationError);
            Assert.IsNull(defaultLaunch.ProfileName);
            Assert.IsNull(defaultLaunch.RecoveryFolder);
            Assert.IsEmpty(defaultLaunch.GameplayArguments);
            Assert.IsFalse(defaultLaunch.MultiplayerClient);

            ActivityRunnerCommandLine commandLine = Parse("-SingleplayerResume", "@existing-save");
            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.AreSequenceEqual(expectedArraySingleplayerResumeSave, commandLine.GameplayArguments);
        }

        [TestMethod]
        [DataRow("--recover")]
        [DataRow("--recover=")]
        [DataRow("--recover=", "session")]
        [DataRow("--recover", " ")]
        [DataRow("--recover", "-Explorer")]
        [DataRow("--recover", "/Explorer")]
        [DataRow("--recover=session", "--recover=other")]
        [DataRow("--recover=session", "-SingleplayerResume")]
        [DataRow("--recover=session", "--journal")]
        [DataRow("--recover=session", "--multiplayer-client=false")]
        [DataRow("--recover=session", "--", "-SingleplayerResume")]
        [DataRow("--profile", "-SingleplayerResume")]
        public void RejectsInvalidStartupArguments(params string[] args)
        {
            ActivityRunnerCommandLine commandLine = Parse(args);

            Assert.IsTrue(commandLine.Result.Errors.Count != 0 || commandLine.ValidationError != null);
        }

        [TestMethod]
        [DataRow("--recover-command-journal=session")]
        [DataRow("-RecoverCommandJournal=session")]
        [DataRow("/RecoverCommandJournal=session")]
        [DataRow("-rcj=session")]
        [DataRow("--command-journal")]
        [DataRow("--journal")]
        [DataRow("-CommandJournal")]
        [DataRow("/CommandJournal")]
        [DataRow("-cj")]
        public void DoesNotRecognizeObsoleteJournalSwitches(string option)
        {
            ActivityRunnerCommandLine commandLine = Parse(option);

            Assert.IsNull(commandLine.RecoveryFolder);
            Assert.AreSequenceEqual(new[] { option }, commandLine.GameplayArguments);
        }

        [TestMethod]
        public void HelpListsRecoveryWithoutRecordingSwitch()
        {
            ActivityRunnerCommandLine commandLine = Parse("--help");
            using (StringWriter output = new StringWriter())
            {
                Assert.IsEmpty(commandLine.Result.Errors);
                Assert.IsNotNull(commandLine.Result.Action);
                Assert.AreEqual(0, commandLine.Result.Invoke(new InvocationConfiguration { Output = output }));
                string help = output.ToString();
                Assert.Contains("--recover <folder>", help);
                Assert.DoesNotContain("--journal", help);
                Assert.DoesNotContain("--command-journal", help);
                Assert.DoesNotContain("-cj", help);
            }
        }

        private static ActivityRunnerCommandLine Parse(params string[] args) => new ActivityRunnerCommandLine(args, CatalogManager.Catalog);
    }
}