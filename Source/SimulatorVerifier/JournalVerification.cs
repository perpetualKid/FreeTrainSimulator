using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

using Orts.Simulation;
using Orts.Simulation.Commanding;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal static class JournalVerification
    {
        private const double clockToleranceSeconds = 0.000001;
        private const double brakeTolerance = 0.001;

        public static async Task<int> VerifyAsync(string pathText, double margin, double expectedClock, double expectedBrake,bool expectedTornTail, string profileName, bool json, CancellationToken cancellationToken)
        {
            JournalExpected expected = new JournalExpected(expectedClock, expectedBrake, expectedTornTail, clockToleranceSeconds, brakeTolerance);
            try
            {
                string path = Path.GetFullPath(pathText);
                IReadOnlyList<(string JournalPath, string BaselinePath)> pairs = Directory.Exists(path)
                    ? CommandJournalRecovery.DiscoverSessionPairs(path)
                    : new[] { CommandJournalRecovery.ResolvePair(path) };
                StaticRandom.MakeDeterministic();
                (Simulator simulator, bool tornTail) = await CommandLog.RecoverCommandJournalAsync(pairs, margin, (selections, token) => InitializeExploreAsync(selections, profileName, token), cancellationToken).ConfigureAwait(false);
                CommandJournalRecovery.AdvanceToCutoff(simulator, cancellationToken);

                double clock = simulator.ClockTime;
                float brake = simulator.PlayerLocomotive.TrainBrakeController.CurrentValue;
                if (!double.IsFinite(clock) || !float.IsFinite(brake))
                    throw new InvalidDataException("Recovered clock or train brake is not finite.");

                JournalActual actual = new JournalActual(clock, brake, tornTail);
                bool passed = Math.Abs(clock - expectedClock) <= clockToleranceSeconds && Math.Abs(brake - expectedBrake) <= brakeTolerance && tornTail == expectedTornTail;
                VerificationOutcome outcome = passed ? VerificationOutcome.Passed : VerificationOutcome.Mismatch;
                VerificationResult<JournalActual, JournalExpected> verificationResult =
                    new VerificationResult<JournalActual, JournalExpected>(VerificationSchemas.JournalV1,
                        VerificationCommand.VerifyJournal, outcome, actual, expected,
                        passed
                            ? FormattableString.Invariant($"Journal matched: cutoff_clock={clock:R}, brake={brake:R}, torn_tail={tornTail}.")
                            : FormattableString.Invariant($"Journal mismatch: expected cutoff_clock={expectedClock:R}, brake={expectedBrake:R}, torn_tail={expectedTornTail} but recovered cutoff_clock={clock:R}, brake={brake:R}, torn_tail={tornTail.ToString().ToLowerInvariant()}."));
                VerificationResultWriter.Write(verificationResult, json);
                return verificationResult.ExitCode;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException or TypeInitializationException or KeyNotFoundException)
            {
                string message = $"Journal recovery failed: {error.GetBaseException().Message}";
                VerificationResult<JournalActual, JournalExpected> verificationResult =
                    new VerificationResult<JournalActual, JournalExpected>(VerificationSchemas.JournalV1,
                        VerificationCommand.VerifyJournal, VerificationOutcome.Error, null, expected, message);
                VerificationResultWriter.Write(verificationResult, json);
                return verificationResult.ExitCode;
            }
        }

        private static async Task<Simulator> InitializeExploreAsync(ProfileSelectionsModel selections, string profileName, CancellationToken cancellationToken)
        {
            ProfileModel profile = await VerifierProfile.ResolveAsync(profileName, cancellationToken).ConfigureAwait(false);
            ProfileUserSettingsModel settings = await profile.LoadSettingsModel<ProfileUserSettingsModel>(cancellationToken).ConfigureAwait(false);
            Simulator simulator = await ScenarioSimulatorFactory.CreateAsync(settings, selections, cancellationToken).ConfigureAwait(false);
            simulator.GamePaused = false;
            return simulator;
        }
    }
}