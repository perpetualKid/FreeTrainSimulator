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
        private readonly Option<bool> journal;
        private readonly Option<bool> multiplayer;

        internal ParseResult Result { get; }
        internal string ProfileName => Result.GetValue(profile);
        internal string RecoveryFolder => Result.GetValue(recovery);
        internal bool RecordCommandJournal => Result.GetValue(journal);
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
            recovery = new Option<string>(ActivityRunnerLaunchArguments.RecoveryOption)
            {
                Description = catalog.GetString("Recover a closed command journal session from the specified folder."),
                HelpName = "folder",
                Arity = ArgumentArity.ExactlyOne,
            };
            journal = new Option<bool>("--command-journal")
            {
                Description = catalog.GetString("Record a command journal for a new single-player Explore session."),
                Arity = ArgumentArity.Zero,
            };
            multiplayer = new Option<bool>("--multiplayer-client", "-MultiplayerClient", "/MultiplayerClient")
            {
                Description = catalog.GetString("Enable the multiplayer client."),
            };
            Option[] startupOptions = [profile, recovery, journal, multiplayer];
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

                if (ReferenceEquals(option, profile) || ReferenceEquals(option, recovery))
                {
                    bool inline = separator >= 0;
                    string value = inline ? argument[(separator + 1)..] : index + 1 < args.Length ? args[index + 1] : null;
                    if (string.IsNullOrWhiteSpace(value) || (!inline && LooksLikeSwitch(value)))
                    {
                        ValidationError = ReferenceEquals(option, profile)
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

            if (Result.GetResult(recovery)?.Implicit == false && (Result.UnmatchedTokens.Count != 0
                || Result.GetResult(journal)?.Implicit == false || Result.GetResult(multiplayer)?.Implicit == false))
            {
                ValidationError = catalog.GetString("Specify one recovery session folder with {0}. Do not combine recovery with other launch options except the profile.", $"{recovery.Name} <folder>");
            }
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