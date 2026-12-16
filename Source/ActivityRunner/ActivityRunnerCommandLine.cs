using System;
using System.CommandLine;

using FreeTrainSimulator.Common;

using GetText;

namespace Orts.ActivityRunner
{
    internal sealed class ActivityRunnerCommandLine
    {
        private static readonly char[] optionSeparators = ['=', ':'];

        private readonly Option<string> profile;
        private readonly Option<bool> multiplayer;
        private readonly Option<bool> shortJournalRollover;
        private readonly Option<bool> interimJournalCheckpoints;

        internal ParseResult Result { get; }
        internal string ProfileName => Result.GetValue(profile);
        internal bool MultiplayerClient => Result.GetValue(multiplayer);
        internal bool ShortJournalRollover => Result.GetValue(shortJournalRollover);
        internal bool InterimJournalCheckpoints => Result.GetValue(interimJournalCheckpoints);
        internal ActivityLaunchRequest LaunchRequest { get; }
        internal string ValidationError { get; }

        internal ActivityRunnerCommandLine(string[] args, Catalog catalog)
        {
            profile = new Option<string>(ActivityRunnerLaunchArguments.ProfileOption, "-Profile", "/Profile")
            {
                Description = catalog.GetString("Use the named simulator profile."),
                HelpName = "name",
                Arity = ArgumentArity.ExactlyOne,
            };
            Option<string> replayPreviousCheckpoint = new Option<string>(ActivityRunnerLaunchArguments.ReplayPreviousCheckpointOption)
            {
                Description = catalog.GetString("Replay the local command journal from the previous save to the specified save."),
                HelpName = "save",
                Arity = ArgumentArity.ExactlyOne,
            };
            Option<string> replayCheckpoint = new Option<string>(ActivityRunnerLaunchArguments.ReplayCheckpointOption)
            {
                Description = catalog.GetString("Replay the command journal to the exact marker bound to the specified save."),
                HelpName = "save",
                Arity = ArgumentArity.ExactlyOne,
            };
            Option<string> recovery = new Option<string>(ActivityRunnerLaunchArguments.RecoveryOption)
            {
                Description = catalog.GetString("Recover a closed command journal session from the specified folder."),
                HelpName = "folder",
                Arity = ArgumentArity.ExactlyOne,
            };
            Option<string> continueSession = new Option<string>(ActivityRunnerLaunchArguments.ContinueOption)
            {
                Description = catalog.GetString("Continue an explicitly closed Explore run from its exact final snapshot."),
                HelpName = "folder",
                Arity = ArgumentArity.ExactlyOne,
            };
            multiplayer = new Option<bool>("--multiplayer-client", "-MultiplayerClient", "/MultiplayerClient")
            {
                Description = catalog.GetString("Enable the multiplayer client."),
            };
            Option<string> portableCheckpoint = new Option<string>(ActivityRunnerLaunchArguments.ReplayPortableCheckpointOption)
            {
                Description = catalog.GetString("Replay a checkpoint from its imported save-pack history."),
                HelpName = "save",
                Arity = ArgumentArity.ExactlyOne,
            };
            Option<bool> journalOnlyExplore = new Option<bool>("--journal-only-explore")
            {
                Description = catalog.GetString("Try journal-only replay recording for a new single-player Explore run."),
            };
            shortJournalRollover = new Option<bool>("--short-journal-rollover")
            {
                Description = catalog.GetString("Use shorter recovery journal rollover thresholds for testing on Windows."),
            };
            interimJournalCheckpoints = new Option<bool>("--interim-journal-checkpoints")
            {
                Description = catalog.GetString("Try periodic recovery journal snapshots for a new single-player Explore run."),
            };
            Option<bool> activityRecovery = new Option<bool>("--activity-recovery")
            {
                Description = catalog.GetString("Try recovery recording for a supported new single-player Activity."),
            };
            Option<bool> playFromOrigin = new Option<bool>(ActivityRunnerLaunchArguments.PlayFromOriginOption)
            {
                Description = catalog.GetString("Show journal playback from the start instead of opening at the saved checkpoint."),
            };
            Option[] startupOptions = [profile, recovery, continueSession, replayCheckpoint, replayPreviousCheckpoint, portableCheckpoint, multiplayer, journalOnlyExplore, shortJournalRollover, interimJournalCheckpoints, activityRecovery, playFromOrigin];
            RootCommand root = new RootCommand(catalog.GetString("Free Train Simulator Activity Runner."))
            {
                TreatUnmatchedTokensAsErrors = false,
            };
            foreach (Option option in startupOptions)
                root.Options.Add(option);
            root.Directives.Clear();

            // Only startup switches are normalized. Gameplay arguments still go to the existing parser.
            string[] normalized = (string[])args.Clone();
            for (int index = 0; index < args.Length && args[index] != "--"; index++)
            {
                string argument = args[index];
                int separator = argument.IndexOfAny(optionSeparators);
                string name = separator < 0 ? argument : argument[..separator];
                Option option = FindStartupOption(startupOptions, name);
                if (option == null)
                    continue;

                if (option is Option<string>)
                {
                    bool inline = separator >= 0;
                    string value = inline ? argument[(separator + 1)..] : index + 1 < args.Length ? args[index + 1] : null;
                    if (string.IsNullOrWhiteSpace(value) || (!inline && LooksLikeSwitch(value)))
                    {
                        ValidationError = ReferenceEquals(option, portableCheckpoint) ? InvalidPortableOptions()
                            : ReferenceEquals(option, continueSession) ? InvalidContinueOptions()
                            : ReferenceEquals(option, replayCheckpoint) || ReferenceEquals(option, replayPreviousCheckpoint) ? InvalidCheckpointOptions(option.Name) : ReferenceEquals(option, profile)
                            ? catalog.GetString("Specify a profile name with {0}.", $"{profile.Name} <name>")
                            : catalog.GetString("Specify one recovery session folder with {0}. Do not combine recovery with other launch options except the profile.", $"{recovery.Name} <folder>");
                        break;
                    }

                    normalized[index] = inline ? option.Name + argument[separator..] : option.Name;
                    if (!inline)
                        index++;
                }
                else if (ReferenceEquals(option, multiplayer) && !string.Equals(name, option.Name, StringComparison.OrdinalIgnoreCase))
                {
                    normalized[index] = separator + 1 == argument.Length ? "--multiplayer-client=false" : "--multiplayer-client=true";
                }
                else
                {
                    normalized[index] = separator < 0 ? option.Name : option.Name + argument[separator..];
                }
            }

            Result = root.Parse(normalized, new ParserConfiguration { EnablePosixBundling = false, ResponseFileTokenReplacer = null });
            if (ValidationError != null || Result.Errors.Count != 0)
                return;

            string recoveryFolder = Result.GetValue(recovery);
            string continueFolder = Result.GetValue(continueSession);
            string localSave = Result.GetValue(replayCheckpoint);
            string previousSave = Result.GetValue(replayPreviousCheckpoint);
            string portableSave = Result.GetValue(portableCheckpoint);
            bool hasOtherLaunchOptions = Result.UnmatchedTokens.Count != 0 || Result.GetResult(multiplayer)?.Implicit == false;
            bool pilot = Result.GetValue(journalOnlyExplore);
            bool activityPilot = Result.GetValue(activityRecovery);
            bool visibleOrigin = Result.GetValue(playFromOrigin);
            if (visibleOrigin && localSave == null && portableSave == null)
                ValidationError = catalog.GetString("Playback from the start requires a local or portable checkpoint.");
            else if (activityPilot && (continueFolder != null || recoveryFolder != null || localSave != null || previousSave != null || portableSave != null
                || Result.GetResult(multiplayer)?.Implicit == false || pilot || Result.GetValue(interimJournalCheckpoints)))
            {
                ValidationError = catalog.GetString("The Activity recovery pilot cannot be combined with multiplayer, journal-only Explore, interim checkpoints, or playback options.");
            }
            else if (continueFolder != null && (hasOtherLaunchOptions || recoveryFolder != null || localSave != null || previousSave != null || portableSave != null
                || Result.GetResult(journalOnlyExplore)?.Implicit == false || Result.GetResult(shortJournalRollover)?.Implicit == false
                || Result.GetResult(interimJournalCheckpoints)?.Implicit == false))
            {
                ValidationError = InvalidContinueOptions();
            }
            else if (pilot && (recoveryFolder != null || localSave != null || previousSave != null || portableSave != null
                || Result.GetResult(multiplayer)?.Implicit == false))
            {
                ValidationError = catalog.GetString("The journal-only pilot cannot be combined with multiplayer, recovery, or checkpoint replay.");
            }
            else if (portableSave != null && (hasOtherLaunchOptions || recoveryFolder != null || localSave != null || previousSave != null || ProfileName != null))
            {
                ValidationError = InvalidPortableOptions();
            }
            else if ((localSave != null || previousSave != null) && (hasOtherLaunchOptions || Result.GetResult(recovery)?.Implicit == false
                || (localSave != null && previousSave != null)
                || string.IsNullOrWhiteSpace(ProfileName)))
            {
                ValidationError = InvalidCheckpointOptions(previousSave != null ? replayPreviousCheckpoint.Name : replayCheckpoint.Name);
            }
            else if (Result.GetResult(recovery)?.Implicit == false && hasOtherLaunchOptions)
            {
                ValidationError = catalog.GetString("Specify one recovery session folder with {0}. Do not combine recovery with other launch options except the profile.", $"{recovery.Name} <folder>");
            }

            if (ValidationError == null && Result.Action == null)
            {
                LaunchRequest = continueFolder != null ? new ActivityLaunchRequest.Journal(ActivityLaunchRequest.JournalMode.Continue, continueFolder)
                    : (recoveryFolder, localSave, previousSave, portableSave) switch
                {
                    (not null, _, _, _) => new ActivityLaunchRequest.Journal(ActivityLaunchRequest.JournalMode.Recover, recoveryFolder),
                    (_, not null, _, _) => new ActivityLaunchRequest.Journal(ActivityLaunchRequest.JournalMode.ReplayLocalCheckpoint, localSave) { PlayFromOrigin = visibleOrigin },
                    (_, _, not null, _) => new ActivityLaunchRequest.Journal(ActivityLaunchRequest.JournalMode.ReplayFromPreviousSave, previousSave),
                    (_, _, _, not null) => new ActivityLaunchRequest.Journal(ActivityLaunchRequest.JournalMode.ReplayPortableCheckpoint, portableSave) { PlayFromOrigin = visibleOrigin },
                    _ => new ActivityLaunchRequest.Gameplay([.. Result.UnmatchedTokens], pilot, activityPilot),
                };
            }

            string InvalidCheckpointOptions(string optionName) => catalog.GetString("Specify a saved checkpoint with {0} and its recording profile with {1}. Do not combine checkpoint replay with other launch options.", $"{optionName} <save>", $"{profile.Name} <name>");
            string InvalidPortableOptions() => catalog.GetString("Specify a saved checkpoint with {0}. Portable checkpoint replay uses the recording profile and cannot be combined with other launch options.", $"{portableCheckpoint.Name} <save>");
            string InvalidContinueOptions() => catalog.GetString("Specify one closed session folder with {0}. Do not combine Exact Continue with other launch options except the original profile.", $"{continueSession.Name} <folder>");
        }

        // Inline values are unambiguous; separated values must not consume a legacy gameplay switch.
        private static bool LooksLikeSwitch(string value) => value.StartsWith('-') || (value.StartsWith('/')&& (Enum.TryParse(value.AsSpan(1), ignoreCase: true, out GamePlayAction _)
                || Enum.TryParse(value.AsSpan(1), ignoreCase: true, out ActivityType _)));

        private static Option FindStartupOption(Option[] startupOptions, string name)
        {
            foreach (Option option in startupOptions)
            {
                if (string.Equals(name, option.Name, StringComparison.OrdinalIgnoreCase))
                    return option;
                foreach (string alias in option.Aliases)
                {
                    if (string.Equals(name, alias, StringComparison.OrdinalIgnoreCase))
                        return option;
                }
            }
            return null;
        }
    }
}