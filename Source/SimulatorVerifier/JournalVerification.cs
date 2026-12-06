using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.Shim;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

using Orts.Simulation;
using Orts.Simulation.Commanding;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal static class JournalVerification
    {
        public const string Option = "--verify-journal";

        private const double clockToleranceSeconds = 0.000001;
        private const double brakeTolerance = 0.001;

        public static void WriteUsage(TextWriter output)
        {
            output.WriteLine("  SimulatorVerifier --verify-journal <session-folder-or-.journal> --margin <seconds> --expect-clock <seconds> --expect-brake <value> --expect-torn-tail <true|false> [--profile <name>]");
            output.WriteLine("    Use inactive journal/baseline pairs. A session folder starts at 0001.journal with no numbering gaps.");
            output.WriteLine("    Use the recording's profile and settings. If omitted, the current profile is used.");
            output.WriteLine(FormattableString.Invariant($"    Verification is limited to {CommandJournalRecovery.MaximumUpdates:N0} updates of at most {CommandJournalRecovery.StepSeconds:G} simulation seconds."));
            output.WriteLine(FormattableString.Invariant($"    Absolute tolerances: {clockToleranceSeconds:G} seconds for clock, {brakeTolerance:G} for brake."));
            output.WriteLine("    Journal exit codes: 0 match, 1 expectation mismatch, 2 invalid arguments, 3 reported recovery error.");
            output.WriteLine("    Treat any other process exit code as an unexpected failure.");
        }

        public static async Task<int> VerifyAsync(string[] args)
        {
            Dictionary<string, string> options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (args.Length == 2 && string.Equals(args[1], "--help", StringComparison.OrdinalIgnoreCase))
            {
                WriteUsage(Console.Out);
                return 0;
            }
            if (args.Length is 10 or 12)
            {
                for (int index = 2; index < args.Length; index += 2)
                    options.TryAdd(args[index], args[index + 1]);
            }

            bool namedProfile = options.Remove("--profile", out string profileName);
            if (args.Length != (namedProfile ? 12 : 10) || options.Count != 4
                || (namedProfile && string.IsNullOrWhiteSpace(profileName)) || string.IsNullOrWhiteSpace(args[1])
                || !TryReadFinite(options, "--margin", out double margin) || margin < 0
                || !TryReadFinite(options, "--expect-clock", out double expectedClock)
                || !TryReadFinite(options, "--expect-brake", out double expectedBrake)
                || !options.TryGetValue("--expect-torn-tail", out string tail) || !bool.TryParse(tail, out bool expectedTail))
            {
                Console.Error.WriteLine("Journal verification requires a path, a finite nonnegative margin, finite clock and brake expectations, and a true/false torn-tail expectation. Use '.' as the decimal separator.");
                WriteUsage(Console.Error);
                return 2;
            }

            try
            {
                string path = Path.GetFullPath(args[1]);
                IReadOnlyList<(string JournalPath, string BaselinePath)> pairs = Directory.Exists(path)
                    ? CommandJournalRecovery.DiscoverSessionPairs(path)
                    : new[] { CommandJournalRecovery.ResolvePair(path) };
                // ScriptManager resolves compiler references from the working directory; resolve user paths first.
                Directory.SetCurrentDirectory(AppContext.BaseDirectory);
                StaticRandom.MakeDeterministic();
                (Simulator simulator, bool tornTail) = await CommandLog.RecoverCommandJournalAsync(pairs, margin,
                    (selections, token) => InitializeExploreAsync(selections, profileName, token), CancellationToken.None).ConfigureAwait(false);
                CommandJournalRecovery.AdvanceToCutoff(simulator, CancellationToken.None);

                double clock = simulator.ClockTime;
                float brake = simulator.PlayerLocomotive.TrainBrakeController.CurrentValue;
                if (!double.IsFinite(clock) || !float.IsFinite(brake))
                    throw new InvalidDataException("Recovered clock or train brake is not finite.");

                Console.WriteLine(FormattableString.Invariant($"cutoff_clock={clock:R} brake={brake:R} torn_tail={tornTail.ToString().ToLowerInvariant()}"));
                if (Math.Abs(clock - expectedClock) <= clockToleranceSeconds && Math.Abs(brake - expectedBrake) <= brakeTolerance && tornTail == expectedTail)
                    return 0;

                Console.Error.WriteLine(FormattableString.Invariant($"Journal verification mismatch; expected cutoff_clock={expectedClock:R} brake={expectedBrake:R} torn_tail={expectedTail.ToString().ToLowerInvariant()}."));
                return 1;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
                or ArgumentException or NotSupportedException or TypeInitializationException or KeyNotFoundException)
            {
                Console.Error.WriteLine($"Journal recovery failed: {error.GetBaseException().Message}");
                return 3;
            }
        }

        private static bool TryReadFinite(Dictionary<string, string> options, string name, out double value)
        {
            options.TryGetValue(name, out string text);
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
        }

        private static async Task<Simulator> InitializeExploreAsync(ProfileSelectionsModel selections, string profileName, CancellationToken cancellationToken)
        {
            ProfileModel profile = profileName == null
                ? await ((ProfileModel)null).Current(cancellationToken).ConfigureAwait(false)
                : (await ((ProfileModel)null).RefreshProfiles(cancellationToken).ConfigureAwait(false))
                    .FirstOrDefault(candidate => string.Equals(candidate.Name, profileName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"Profile '{profileName}' was not found.");
            ProfileUserSettingsModel settings = await profile.LoadSettingsModel<ProfileUserSettingsModel>(cancellationToken).ConfigureAwait(false);
            FolderModel folder = await selections.SelectedFolder(cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException($"Explore content folder '{selections.FolderName}' is not registered locally.");
            RouteModel route = await folder.RouteModel(selections.RouteId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException($"Explore route '{selections.RouteId}' was not found in '{selections.FolderName}'.");
            PathModel path = await route.PathModel(selections.PathId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException($"Explore path '{selections.PathId}' was not found in route '{selections.RouteId}'.");
            WagonSetModel wagonSet = await folder.WagonSetModel(selections.WagonSetId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException($"Explore wagon set '{selections.WagonSetId}' was not found in '{selections.FolderName}'.");

            Simulator simulator = await Simulator.CreateAsync(settings, route, cancellationToken).ConfigureAwait(false);
            simulator.SetExplore(path, wagonSet.SourceFile(), selections.StartTime.ToTimeSpan(), selections.Season, selections.Weather);
            // PauseAtStart is a desktop preference, not a replay boundary.
            simulator.GamePaused = false;
            return simulator;
        }
    }
}