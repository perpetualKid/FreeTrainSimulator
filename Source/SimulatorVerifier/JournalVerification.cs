using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

using Orts.Simulation;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal static class JournalVerification
    {
        private const double clockToleranceSeconds = 0.000001;
        private const double brakeTolerance = 0.001;

        public static Task<int> VerifyAsync(string pathText, double margin, double expectedClock, double expectedBrake, bool expectedTornTail, string profileName, bool json, CancellationToken cancellationToken)
        {
            JournalExpected expected = new JournalExpected(expectedClock, expectedBrake, expectedTornTail, clockToleranceSeconds, brakeTolerance);
            return RecoverAndReportAsync(VerificationCommand.VerifyJournal, pathText, margin, expected, profileName, json, cancellationToken);
        }

        public static Task<int> InspectAsync(string pathText, double margin, string profileName, bool json, CancellationToken cancellationToken)
        {
            return RecoverAndReportAsync(VerificationCommand.InspectJournal, pathText, margin, null, profileName, json, cancellationToken);
        }

        private static async Task<int> RecoverAndReportAsync(VerificationCommand command, string pathText, double margin, JournalExpected expected, string profileName, bool json, CancellationToken cancellationToken)
        {
            try
            {
                bool sessionIdProvided = Guid.TryParseExact(pathText, "N", out Guid sessionId);
                string path = sessionIdProvided ? Path.Combine(RuntimeInfo.RecoveryFolder, sessionId.ToString("N")) : Path.GetFullPath(pathText);
                bool sessionFolder = sessionIdProvided || Directory.Exists(path);
                if (!sessionFolder && Path.GetFileName(pathText) == pathText && !Path.HasExtension(pathText) && !File.Exists(path))
                    throw new FileNotFoundException($"No journal file or session folder found at '{path}'. If you meant a recovery session ID, copy the full 32 hexadecimal characters from the Recovery folder. Otherwise, check the path.", path);

                ImmutableArray<(string JournalPath, string BaselinePath)> pairs = sessionFolder
                    ? RecoveryCatalog.DiscoverSessionPairs(path)
                    : [RecoveryCatalog.ResolvePair(path)];
                StaticRandom.MakeDeterministic();
                (Simulator simulator, bool tornTail) = await CommandLog.RecoverCommandJournalAsync(pairs, margin, (selections, token) => InitializeExploreAsync(selections, profileName, token), cancellationToken).ConfigureAwait(false);
                CommandJournalRecovery.AdvanceToCutoff(simulator, cancellationToken);

                double clock = simulator.ClockTime;
                float brake = simulator.PlayerLocomotive.TrainBrakeController.CurrentValue;
                if (!double.IsFinite(clock) || !float.IsFinite(brake))
                    throw new InvalidDataException("Recovered clock or train brake is not finite.");

                JournalActual actual = new JournalActual(clock, brake, tornTail);
                if (expected == null)
                    return WriteResult(VerificationOutcome.Inspected, actual, null, FormattableString.Invariant($"Journal recovered: cutoff_clock={clock:R}, brake={brake:R}, torn_tail={tornTail} (margin={margin:R} s; no comparison)."));

                ImmutableArray<JournalMismatchField>.Builder mismatchedFields = ImmutableArray.CreateBuilder<JournalMismatchField>();
                if (!(Math.Abs(clock - expected.CutoffClock) <= expected.ClockTolerance))
                    mismatchedFields.Add(JournalMismatchField.CutoffClock);
                if (!(Math.Abs(brake - expected.Brake) <= expected.BrakeTolerance))
                    mismatchedFields.Add(JournalMismatchField.Brake);
                if (tornTail != expected.TornTail)
                    mismatchedFields.Add(JournalMismatchField.TornTail);

                ImmutableArray<JournalMismatchField> mismatches = mismatchedFields.ToImmutable();
                bool passed = mismatches.IsEmpty;
                return WriteResult(passed ? VerificationOutcome.Passed : VerificationOutcome.Mismatch, actual, mismatches,
                    passed
                        ? FormattableString.Invariant($"Journal matched: cutoff_clock={clock:R}, brake={brake:R}, torn_tail={tornTail}.")
                        : FormattableString.Invariant($"Journal mismatch: expected cutoff_clock={expected.CutoffClock:R}, brake={expected.Brake:R}, torn_tail={expected.TornTail} but recovered cutoff_clock={clock:R}, brake={brake:R}, torn_tail={tornTail}."));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException or TypeInitializationException or KeyNotFoundException)
            {
                return WriteResult(VerificationOutcome.Error, null, null, $"Journal recovery failed: {error.GetBaseException().Message}");
            }

            int WriteResult(VerificationOutcome outcome, JournalActual actual, ImmutableArray<JournalMismatchField>? mismatchedFields, string message)
            {
                JournalDiagnostics diagnostics = new JournalDiagnostics(margin, mismatchedFields);
                JournalResult verificationResult = new JournalResult(command, outcome, actual, expected, message, diagnostics);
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