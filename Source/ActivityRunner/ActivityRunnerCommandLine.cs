using System;
using System.Collections.Immutable;
using System.CommandLine;

using FreeTrainSimulator.Common;

using GetText;

namespace Orts.ActivityRunner
{
    internal sealed class ActivityRunnerCommandLine
    {
        private static readonly char[] optionSeparators = ['=', ':'];

        private readonly Option<string> profile;
        private readonly Option<string> recovery;
        private readonly Option<string> replayCheckpoint;
        private readonly Option<string> replayPreviousCheckpoint;
        private readonly Option<string> portableCheckpoint;
        private readonly Option<bool> multiplayer;

        internal ParseResult Result { get; }
        internal string ProfileName => Result.GetValue(profile);
        internal string RecoveryFolder => Result.GetValue(recovery);
        internal string ReplayCheckpointPath => Result.GetValue(replayCheckpoint) ?? Result.GetValue(replayPreviousCheckpoint) ?? Result.GetValue(portableCheckpoint);
        internal bool ReplayFromPreviousCheckpoint => Result.GetValue(replayPreviousCheckpoint) != null;
        internal bool PortableCheckpoint => Result.GetValue(portableCheckpoint) != null;
        internal bool MultiplayerClient => Result.GetValue(multiplayer);
        internal ImmutableArray<string> GameplayArguments => [.. Result.UnmatchedTokens];
        internal string ValidationError { get; }

        internal ActivityRunnerCommandLine(string[] args, Catalog catalog)
        {
            profile = new Option<string>(ActivityRunnerLaunchArguments.ProfileOption, "-Profile", "/Profile")
            {
                Description = catalog.GetString("Use the named simulator profile."),
                HelpName = "name",
                Arity = ArgumentArity.ExactlyOne,
            };
            replayPreviousCheckpoint = new Option<string>(ActivityRunnerLaunchArguments.ReplayPreviousCheckpointOption)
            {
                Description = catalog.GetString("Replay the local command journal from the previous save to the specified save."),
                HelpName = "save",
                Arity = ArgumentArity.ExactlyOne,
            };
            replayCheckpoint = new Option<string>(ActivityRunnerLaunchArguments.ReplayCheckpointOption)
            {
                Description = catalog.GetString("Replay the command journal to the exact marker bound to the specified save."),
                HelpName = "save",
                Arity = ArgumentArity.ExactlyOne,
            };
            recovery = new Option<string>(ActivityRunnerLaunchArguments.RecoveryOption)
            {
                Description = catalog.GetString("Recover a closed command journal session from the specified folder."),
                HelpName = "folder",
                Arity = ArgumentArity.ExactlyOne,
            };
            multiplayer = new Option<bool>("--multiplayer-client", "-MultiplayerClient", "/MultiplayerClient")
            {
                Description = catalog.GetString("Enable the multiplayer client."),
            };
            portableCheckpoint = new Option<string>(ActivityRunnerLaunchArguments.ReplayPortableCheckpointOption)
            {
                Description = catalog.GetString("Replay a checkpoint from its imported save-pack history."),
                HelpName = "save",
                Arity = ArgumentArity.ExactlyOne,
            };
            Option[] startupOptions = [profile, recovery, replayCheckpoint, replayPreviousCheckpoint, portableCheckpoint, multiplayer];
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

            if (PortableCheckpoint && (Result.UnmatchedTokens.Count != 0 || Result.GetResult(multiplayer)?.Implicit == false
                || RecoveryFolder != null || Result.GetValue(replayCheckpoint) != null || ReplayFromPreviousCheckpoint || ProfileName != null))
            {
                ValidationError = InvalidPortableOptions();
            }
            else if ((Result.GetValue(replayCheckpoint) != null || ReplayFromPreviousCheckpoint) && (Result.UnmatchedTokens.Count != 0
                || Result.GetResult(multiplayer)?.Implicit == false || Result.GetResult(recovery)?.Implicit == false
                || (Result.GetValue(replayCheckpoint) != null && ReplayFromPreviousCheckpoint)
                || string.IsNullOrWhiteSpace(ProfileName)))
            {
                ValidationError = InvalidCheckpointOptions(ReplayFromPreviousCheckpoint ? replayPreviousCheckpoint.Name : replayCheckpoint.Name);
            }
            else if (Result.GetResult(recovery)?.Implicit == false && (Result.UnmatchedTokens.Count != 0
                || Result.GetResult(multiplayer)?.Implicit == false))
            {
                ValidationError = catalog.GetString("Specify one recovery session folder with {0}. Do not combine recovery with other launch options except the profile.", $"{recovery.Name} <folder>");
            }

            string InvalidCheckpointOptions(string optionName) => catalog.GetString("Specify a saved checkpoint with {0} and its recording profile with {1}. Do not combine checkpoint replay with other launch options.", $"{optionName} <save>", $"{profile.Name} <name>");
            string InvalidPortableOptions() => catalog.GetString("Specify a saved checkpoint with {0}. Portable checkpoint replay uses the recording profile and cannot be combined with other launch options.", $"{portableCheckpoint.Name} <save>");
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