using System.Collections.Immutable;

namespace FreeTrainSimulator.Common.Launch
{
    public static class ActivityRunnerLaunchArguments
    {
        public const string ExportSavePackCommand = "export-save-pack";
        public const string ReplayPortableCheckpointOption = "--replay-portable-checkpoint";
        public const string ProfileOption = "--profile";
        public const string RecoveryOption = "--recover";
        public const string ContinueOption = "--continue";
        public const string ReplayCheckpointOption = "--replay-checkpoint";
        public const string ReplayPreviousCheckpointOption = "--replay-previous-checkpoint";
        public const string PlayFromOriginOption = "--play-from-origin";

        // Inline values allow leading hyphens; pass each token unquoted to ArgumentList.
        public static ImmutableArray<string> CreateRecoveryArguments(string profileName, string sessionFolder) => [$"{ProfileOption}={profileName}", $"{RecoveryOption}={sessionFolder}"];

        public static ImmutableArray<string> CreateContinueArguments(string profileName, string sessionFolder) => [$"{ProfileOption}={profileName}", $"{ContinueOption}={sessionFolder}"];

        public static ImmutableArray<string> CreateCheckpointReplayArguments(string profileName, string savePath) => [$"{ProfileOption}={profileName}", $"{ReplayCheckpointOption}={savePath}"];

        public static ImmutableArray<string> CreateOriginReplayArguments(string profileName, string savePath) => profileName == null
            ? [$"{ReplayPortableCheckpointOption}={savePath}", PlayFromOriginOption]
            : [.. CreateCheckpointReplayArguments(profileName, savePath), PlayFromOriginOption];

        public static ImmutableArray<string> CreatePreviousCheckpointReplayArguments(string profileName, string savePath) => [$"{ProfileOption}={profileName}", $"{ReplayPreviousCheckpointOption}={savePath}"];

        public static ImmutableArray<string> CreateResumeArguments(string profileName, string savePath) => [$"{ProfileOption}={profileName}", $"-{GamePlayAction.SingleplayerResume}", savePath];
    }
}