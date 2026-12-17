using System.Collections.Immutable;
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
            AssertJournalLaunch(commandLine, ActivityLaunchRequest.JournalMode.Recover, @"C:\Recovery Folder\session");
            Assert.AreEqual("Driver Profile", commandLine.ProfileName);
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
            AssertJournalLaunch(commandLine, ActivityLaunchRequest.JournalMode.Recover, sessionFolder);
            Assert.AreEqual(profileName, commandLine.ProfileName);
        }

        [TestMethod]
        public void ReadsRecoveryWithoutAnExplicitProfile()
        {
            ActivityRunnerCommandLine commandLine = Parse("--recover=session");

            AssertJournalLaunch(commandLine, ActivityLaunchRequest.JournalMode.Recover, "session");
            Assert.IsNull(commandLine.ProfileName);
        }

        [TestMethod]
        public void ReadsActivityRecoveryPilotWithGameplayArguments()
        {
            ActivityRunnerCommandLine commandLine = Parse("--activity-recovery", "-SingleplayerNewGame", "Authored scenario");
            Assert.IsNull(commandLine.ValidationError);
            Assert.IsInstanceOfType<ActivityLaunchRequest.Gameplay>(commandLine.LaunchRequest);
            ActivityLaunchRequest.Gameplay gameplay = (ActivityLaunchRequest.Gameplay)commandLine.LaunchRequest;
            Assert.IsTrue(gameplay.ActivityRecovery);
            Assert.AreSequenceEqual(expected, (string[])[.. gameplay.Arguments]);
        }

        [TestMethod]
        [DataRow("--recover=session")]
        [DataRow("--continue=session")]
        [DataRow("--journal-only-explore")]
        [DataRow("--interim-journal-checkpoints")]
        [DataRow("--multiplayer-client")]
        public void ActivityRecoveryPilotRejectsConflictingModes(string option)
        {
            ActivityRunnerCommandLine commandLine = Parse("--activity-recovery", option);
            Assert.IsNotNull(commandLine.ValidationError);
            Assert.IsNull(commandLine.LaunchRequest);
        }

        [TestMethod]
        public void ReadsExactContinueArgumentsProducedForMenu()
        {
            const string profile = "-Night Shift";
            const string folder = @"C:\Recovery Folder\session";
            ActivityRunnerCommandLine commandLine = Parse([.. ActivityRunnerLaunchArguments.CreateContinueArguments(profile, folder)]);
            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            AssertJournalLaunch(commandLine, ActivityLaunchRequest.JournalMode.Continue, folder);
            Assert.AreEqual(profile, commandLine.ProfileName);
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(false, true)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public void OriginPlaybackIsDistinctFromSeekingToLocalOrPortableMarker(bool portable, bool visible)
        {
            string[] arguments = portable ? ["--replay-portable-checkpoint=bound.save"] : ["--profile=Driver", "--replay-checkpoint=bound.save"];
            ActivityRunnerCommandLine commandLine = Parse(visible ? [.. ActivityRunnerLaunchArguments.CreateOriginReplayArguments(portable ? null : "Driver", "bound.save")] : arguments);
            Assert.IsNull(commandLine.ValidationError);
            AssertJournalLaunch(commandLine, portable ? ActivityLaunchRequest.JournalMode.ReplayPortableCheckpoint : ActivityLaunchRequest.JournalMode.ReplayLocalCheckpoint, "bound.save");
            Assert.AreEqual(visible, ((ActivityLaunchRequest.Journal)commandLine.LaunchRequest).PlayFromOrigin);
        }

        [TestMethod]
        [DataRow()]
        [DataRow("--recover=session")]
        [DataRow("--continue=session")]
        public void OriginPlaybackRequiresCheckpoint(params string[] options)
        {
            ActivityRunnerCommandLine commandLine = Parse([ActivityRunnerLaunchArguments.PlayFromOriginOption, .. options]);
            Assert.IsNotNull(commandLine.ValidationError);
            Assert.IsNull(commandLine.LaunchRequest);
        }

        [TestMethod]
        [DataRow("--recover=session")]
        [DataRow("--multiplayer-client=false")]
        [DataRow("--replay-checkpoint=local.save")]
        [DataRow("--journal-only-explore")]
        [DataRow("--short-journal-rollover")]
        [DataRow("-SingleplayerResume")]
        public void ExactContinueRejectsOtherLaunchModes(string conflictingArgument)
        {
            ActivityRunnerCommandLine commandLine = Parse("--continue=session", conflictingArgument);
            Assert.IsNotNull(commandLine.ValidationError);
            Assert.IsNull(commandLine.LaunchRequest);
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
            AssertJournalLaunch(commandLine, fromPrevious ? ActivityLaunchRequest.JournalMode.ReplayFromPreviousSave
                : ActivityLaunchRequest.JournalMode.ReplayLocalCheckpoint, savePath);
            Assert.AreEqual(profile, commandLine.ProfileName);
        }

        [TestMethod]
        [DataRow("--recover=session")]
        [DataRow("--multiplayer-client=false")]
        [DataRow("-SingleplayerResume")]
        public void CheckpointReplayRejectsOtherLaunchModes(string conflictingArgument)
        {
            ActivityRunnerCommandLine commandLine = Parse("--profile=Driver", "--replay-checkpoint=run.save", conflictingArgument);
            Assert.IsNotNull(commandLine.ValidationError);
            Assert.IsNull(commandLine.LaunchRequest);
        }

        [TestMethod]
        [DataRow("--recover=session")]
        [DataRow("--multiplayer-client=false")]
        [DataRow("--replay-checkpoint=local.save")]
        [DataRow("--replay-portable-checkpoint=portable.save")]
        [DataRow("--play-from-origin")]
        [DataRow("-SingleplayerResume")]
        public void PreviousCheckpointReplayRejectsOtherLaunchModes(string conflictingArgument)
        {
            ActivityRunnerCommandLine commandLine = Parse("--profile=Driver", "--replay-previous-checkpoint=run.save", conflictingArgument);
            Assert.IsNotNull(commandLine.ValidationError);
            Assert.IsNull(commandLine.LaunchRequest);
        }

        [TestMethod]
        public void ReadsPortableCheckpointWithoutSelectingAnExplicitProfile()
        {
            const string savePath = @"C:\Save Folder\Two Trains.save";
            ActivityRunnerCommandLine commandLine = Parse($"{ActivityRunnerLaunchArguments.ReplayPortableCheckpointOption}={savePath}");
            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            AssertJournalLaunch(commandLine, ActivityLaunchRequest.JournalMode.ReplayPortableCheckpoint, savePath);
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
            Assert.IsNull(commandLine.LaunchRequest);
        }

        [TestMethod]
        public void ReadsLinkedCheckpointResumeArgumentsProducedForMenu()
        {
            const string profile = "-Night Shift";
            const string savePath = @"C:\Save Folder\Two Trains" + FileNameExtensions.SaveFile;
            ActivityRunnerCommandLine commandLine = Parse([.. ActivityRunnerLaunchArguments.CreateResumeArguments(profile, savePath)]);

            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            Assert.AreEqual(profile, commandLine.ProfileName);
            Assert.AreSequenceEqual(new[] { "-SingleplayerResume", savePath }, GameplayArguments(commandLine));
        }

        private static readonly string[] expectedArraySinglePlayerResume = new[] { "-SingleplayerResume", "false" };
        private static readonly string[] expectedArraySingleplayerNewGame = new[] { "-SingleplayerNewGame", "/Explorer", @"Folder\Route\Path\Train", "12:01", "Summer", "Clear" };
        private static readonly string[] expectedArraySingleplayerResumeSave = new[] { "-SingleplayerResume", "@existing-save" };
        private static readonly string[] expected = new[] { "-SingleplayerNewGame", "Authored scenario" };

        [TestMethod]
        public void ShortJournalRolloverIsOptInAndPreservesLaunchMode()
        {
            Assert.IsFalse(Parse().ShortJournalRollover);
            ActivityRunnerCommandLine gameplay = Parse(["--profile=Driver", "--short-journal-rollover", .. expectedArraySingleplayerNewGame]);
            Assert.IsEmpty(gameplay.Result.Errors);
            Assert.IsNull(gameplay.ValidationError);
            Assert.IsTrue(gameplay.ShortJournalRollover);
            Assert.AreSequenceEqual(expectedArraySingleplayerNewGame, GameplayArguments(gameplay));
            Assert.IsFalse(Assert.IsInstanceOfType<ActivityLaunchRequest.Gameplay>(gameplay.LaunchRequest).JournalOnlyExplore);

            ActivityRunnerCommandLine recovery = Parse("--recover=session", "--short-journal-rollover");
            Assert.IsEmpty(recovery.Result.Errors);
            Assert.IsNull(recovery.ValidationError);
            Assert.IsTrue(recovery.ShortJournalRollover);
            AssertJournalLaunch(recovery, ActivityLaunchRequest.JournalMode.Recover, "session");
        }

        [TestMethod]
        public void JournalOnlyPilotPreservesGameplaySelection()
        {
            ActivityRunnerCommandLine commandLine = Parse(["--journal-only-explore", "--profile=Driver", .. expectedArraySingleplayerNewGame]);

            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            Assert.AreEqual("Driver", commandLine.ProfileName);
            Assert.AreSequenceEqual(expectedArraySingleplayerNewGame, GameplayArguments(commandLine));
            Assert.IsTrue(((ActivityLaunchRequest.Gameplay)commandLine.LaunchRequest).JournalOnlyExplore);
            Assert.IsFalse(Assert.IsInstanceOfType<ActivityLaunchRequest.Gameplay>(Parse().LaunchRequest).JournalOnlyExplore);
        }

        [TestMethod]
        [DataRow("--recover=session")]
        [DataRow("--replay-checkpoint=local.save")]
        [DataRow("--replay-previous-checkpoint=local.save")]
        [DataRow("--replay-portable-checkpoint=portable.save")]
        [DataRow("--multiplayer-client")]
        public void JournalOnlyPilotRejectsConflictingStartupOptions(string conflictingArgument)
        {
            ActivityRunnerCommandLine commandLine = Parse("--journal-only-explore", conflictingArgument);

            Assert.IsNotNull(commandLine.ValidationError);
            Assert.IsNull(commandLine.LaunchRequest);
        }

        [TestMethod]
        [DataRow("-MultiplayerClient", true)]
        [DataRow("/MultiplayerClient:", false)]
        public void LegacyMultiplayerDoesNotConsumeTheSaveName(string multiplayer, bool enabled)
        {
            ActivityRunnerCommandLine commandLine = Parse("-SingleplayerResume", multiplayer, "false");

            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            Assert.AreEqual(enabled, commandLine.MultiplayerClient);
            Assert.AreSequenceEqual(expectedArraySinglePlayerResume, GameplayArguments(commandLine));
        }

        [TestMethod]
        public void ReadsCaseInsensitiveStartupOptions()
        {
            ActivityRunnerCommandLine commandLine = Parse(@"--rEcOvEr:C:\Recovery Folder\session", "-pRoFiLe=Driver Profile");

            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            AssertJournalLaunch(commandLine, ActivityLaunchRequest.JournalMode.Recover, @"C:\Recovery Folder\session");
            Assert.AreEqual("Driver Profile", commandLine.ProfileName);
        }

        [TestMethod]
        public void PreservesGameplayTokensAndLegacyMultiplayerPresence()
        {
            ActivityRunnerCommandLine commandLine = Parse("-MultiplayerClient=false", "-SingleplayerNewGame", "/Explorer", @"Folder\Route\Path\Train", "12:01", "Summer", "Clear");

            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.IsNull(commandLine.ValidationError);
            Assert.IsTrue(commandLine.MultiplayerClient);
            Assert.AreSequenceEqual(expectedArraySingleplayerNewGame, GameplayArguments(commandLine));
        }

        [TestMethod]
        public void KeepsDefaultLaunchAndLiteralResponseFileToken()
        {
            ActivityRunnerCommandLine defaultLaunch = Parse();
            Assert.IsEmpty(defaultLaunch.Result.Errors);
            Assert.IsNull(defaultLaunch.ValidationError);
            Assert.IsNull(defaultLaunch.ProfileName);
            Assert.IsEmpty(GameplayArguments(defaultLaunch));
            Assert.IsFalse(defaultLaunch.MultiplayerClient);

            ActivityRunnerCommandLine commandLine = Parse("-SingleplayerResume", "@existing-save");
            Assert.IsEmpty(commandLine.Result.Errors);
            Assert.AreSequenceEqual(expectedArraySingleplayerResumeSave, GameplayArguments(commandLine));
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
        [DataRow("--replay-checkpoint=run.save")]
        [DataRow("--replay-previous-checkpoint=run.save")]
        public void RejectsInvalidStartupArguments(params string[] args)
        {
            ActivityRunnerCommandLine commandLine = Parse(args);

            Assert.IsTrue(commandLine.Result.Errors.Count != 0 || commandLine.ValidationError != null);
            Assert.IsNull(commandLine.LaunchRequest);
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

            Assert.AreSequenceEqual(new[] { option }, GameplayArguments(commandLine));
        }

        [TestMethod]
        public void HelpListsRecoveryAndPilotButNotObsoleteSwitches()
        {
            ActivityRunnerCommandLine commandLine = Parse("--help");
            using (StringWriter output = new StringWriter())
            {
                Assert.IsEmpty(commandLine.Result.Errors);
                Assert.IsNotNull(commandLine.Result.Action);
                Assert.IsNull(commandLine.LaunchRequest);
                Assert.AreEqual(0, commandLine.Result.Invoke(new InvocationConfiguration { Output = output }));
                string help = output.ToString();
                Assert.Contains("--recover <folder>", help);
                Assert.Contains("--journal-only-explore", help);
                Assert.Contains("--short-journal-rollover", help);
                Assert.Contains("--interim-journal-checkpoints", help);
                Assert.DoesNotContain("--journal ", help);
                Assert.DoesNotContain("--command-journal", help);
                Assert.DoesNotContain("-cj", help);
            }
        }

        private static void AssertJournalLaunch(ActivityRunnerCommandLine commandLine, ActivityLaunchRequest.JournalMode mode, string path)
        {
            Assert.IsInstanceOfType<ActivityLaunchRequest.Journal>(commandLine.LaunchRequest);
            ActivityLaunchRequest.Journal journal = (ActivityLaunchRequest.Journal)commandLine.LaunchRequest;
            Assert.AreEqual(mode, journal.Mode);
            Assert.AreEqual(path, journal.Path);
        }

        private static ImmutableArray<string> GameplayArguments(ActivityRunnerCommandLine commandLine)
        {
            Assert.IsInstanceOfType<ActivityLaunchRequest.Gameplay>(commandLine.LaunchRequest);
            return ((ActivityLaunchRequest.Gameplay)commandLine.LaunchRequest).Arguments;
        }

        private static ActivityRunnerCommandLine Parse(params string[] args) => new ActivityRunnerCommandLine(args, CatalogManager.Catalog);
    }
}