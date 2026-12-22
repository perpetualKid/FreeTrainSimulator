using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

using Orts.Simulation;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.RollingStocks;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal static class JournalVerification
    {
        private const double clockToleranceSeconds = 0.000001;
        private const double brakeTolerance = 0.001;

        internal static bool IsSavePath(string path) => string.Equals(Path.GetExtension(path), FileNameExtensions.SaveFile, StringComparison.OrdinalIgnoreCase);

        public static Task<int> VerifyAsync(string pathText, double margin, double expectedClock, double expectedBrake, bool expectedTornTail, string profileName, bool json, CancellationToken cancellationToken)
        {
            JournalExpected expected = new JournalExpected(expectedClock, expectedBrake, expectedTornTail, clockToleranceSeconds, brakeTolerance);
            return RecoverAndReportAsync(VerificationCommand.VerifyJournal, pathText, margin, expected, profileName, json, cancellationToken);
        }

        public static Task<int> InspectAsync(string pathText, double margin, string profileName, bool json, CancellationToken cancellationToken)
        {
            return RecoverAndReportAsync(VerificationCommand.InspectJournal, pathText, margin, null, profileName, json, cancellationToken);
        }

        public static async Task<int> InspectMarkerAsync(string pathText, Guid checkpointId, int startSegment, string startSave, int? trustedSegment,
            bool interimCheckpointsEnabled, string profileName, bool json, CancellationToken cancellationToken)
        {
            MarkerResult.ReplayDiagnostics diagnostics = null;
            bool activityTrafficBestEffort = false;
            double? weatherLimitationClock = null;
            double? adhesionLimitationClock = null;
            double? slipperyTrackLimitationClock = null;
            double? commandLimitationClock = null;
            try
            {
                Guid? expectedSession = null;
                double? savedClock = null;
                if (IsSavePath(pathText))
                {
                    (Guid sessionId, Guid boundMarker, GameSaveState snapshot) = await GameSaveStateExtensions.ReadMarkerCheckpointAsync(pathText, cancellationToken).ConfigureAwait(false);
                    if (checkpointId != Guid.Empty && checkpointId != boundMarker)
                        throw new InvalidDataException("The requested marker does not match the save binding.");
                    expectedSession = sessionId;
                    checkpointId = boundMarker;
                    savedClock = snapshot.Simulator.ClockTime;
                    pathText = sessionId.ToString("N");
                }
                StaticRandom.MakeDeterministic();
                Simulator simulator;
                string scope = string.Empty;
                if (trustedSegment.HasValue)
                {
                    if (Guid.TryParseExact(pathText, "N", out Guid sessionId))
                    {
                        expectedSession ??= sessionId;
                        pathText = RecoverySessionStorage.ResolveSessionFolder(RuntimeInfo.SessionsFolder, sessionId);
                    }
                    if (!Directory.Exists(pathText))
                        throw new DirectoryNotFoundException("Trusted handoff replay requires a recovery session folder, session ID, or bound destination save.");
                    ImmutableArray<(string JournalPath, string BaselinePath)> suffix = RecoveryCatalog.DiscoverSessionPrefixPairs(pathText, trustedSegment.Value);
                    long journalFrameBytes;
                    long spoolBytes;
                    (simulator, journalFrameBytes, spoolBytes) = await CommandLog.ReplayJournalFromTrustedHandoffAsync(suffix, checkpointId, expectedSession, InitializeAsync, cancellationToken).ConfigureAwait(false);
                    diagnostics = new MarkerResult.TrustedHandoffDiagnostics
                    {
                        TrustedSegment = trustedSegment.Value,
                        JournalFrameBytes = journalFrameBytes,
                        SpoolBytes = spoolBytes,
                    };
                    scope = FormattableString.Invariant($" Trusted handoff {trustedSegment.Value}; earlier history not verified. Validated journal frame bytes: {journalFrameBytes}; playback spool bytes: {spoolBytes}.");
                }
                else
                {
                    ImmutableArray<(string JournalPath, string BaselinePath)> pairs = ResolveJournalPairs(pathText, exactMarker: true);
                    if (interimCheckpointsEnabled)
                    {
                        if (Guid.TryParseExact(pathText, "N", out Guid sessionId))
                            expectedSession ??= sessionId;

                        (Simulator stagedSimulator, int? segment, long? batch, long journalFrameBytes, long spoolBytes) =
                            await CommandLog.ReplayJournalUsingInterimCheckpointAsync(pairs, checkpointId, expectedSession, InitializeAsync, cancellationToken).ConfigureAwait(false);
                        simulator = stagedSimulator;
                        diagnostics = new MarkerResult.InterimCheckpointDiagnostics
                        {
                            InterimCheckpointSegment = segment,
                            InterimCheckpointBatch = batch,
                            JournalFrameBytes = journalFrameBytes,
                            SpoolBytes = spoolBytes,
                        };
                        scope = (segment.HasValue
                            ? FormattableString.Invariant($" Used local interim checkpoint in segment {segment.Value}, batch {batch}.")
                            : " No usable local interim checkpoint; fell back to origin replay.")
                            + FormattableString.Invariant($" Full journal prefix verified. Validated journal frame bytes: {journalFrameBytes}; playback spool bytes: {spoolBytes}.");
                    }
                    else
                    {
                        simulator = startSave == null
                            ? await CommandLog.ReplayCommandJournalToMarkerAsync(pairs, checkpointId, expectedSession, startSegment, InitializeAsync, cancellationToken).ConfigureAwait(false)
                            : await CommandLog.ReplayJournalFromBoundSaveAsync(pairs, startSave, checkpointId, expectedSession, InitializeAsync, cancellationToken).ConfigureAwait(false);
                    }
                }
                await CommandJournalRecovery.AdvanceToMarkerAsync(simulator, cancellationToken).ConfigureAwait(false);
                activityTrafficBestEffort = simulator.ActivityType == ActivityType.Activity && simulator.ActivityFile.Activity.Traffic != null;
                if (activityTrafficBestEffort)
                    scope += " Best-effort replay: AI traffic and signals may differ from the original run.";
                weatherLimitationClock = simulator.Log.JournalWeatherLimitationClock;
                adhesionLimitationClock = simulator.Log.JournalAdhesionLimitationClock;
                slipperyTrackLimitationClock = simulator.Log.JournalSlipperyTrackLimitationClock;
                commandLimitationClock = simulator.Log.JournalCommandLimitationClock;

                double clock = simulator.ClockTime;
                if (savedClock.HasValue && savedClock.Value != clock)
                    throw new InvalidDataException("The committed marker clock does not match the bound save.");
                MSTSLocomotive locomotive = simulator.PlayerLocomotive;
                float brake = locomotive.TrainBrakeController.CurrentValue;
                if (!double.IsFinite(clock) || !float.IsFinite(brake))
                    throw new InvalidDataException("Replayed clock or train brake is not finite.");

                BuiltInVigilanceSaveState vigilance = locomotive.TrainControlSystem.CaptureBuiltInVigilance();
                MarkerActual actual = new MarkerActual(checkpointId, clock, simulator.GameTime, brake, locomotive.Train.SpeedMpS, locomotive.Train.FrontLocation,
                    locomotive.BrakeSystem.BrakeLine1PressurePSI, locomotive.TrainBrakeController.TCSEmergencyBraking, vigilance);
                return WriteResult(VerificationOutcome.Inspected, actual,
                    FormattableString.Invariant($"Marker {checkpointId:D} replayed: clock={clock:R}, brake={brake:R}.") + scope);
            }
            catch (Exception error) when (IsJournalError(error))
            {
                return WriteResult(VerificationOutcome.Error, null, $"Journal marker replay failed: {error.GetBaseException().Message}");
            }

            Task<Simulator> InitializeAsync(ProfileSelectionsModel selections, CancellationToken token) => InitializeExploreAsync(selections, profileName, token);

            int WriteResult(VerificationOutcome outcome, MarkerActual actual, string message)
            {
                MarkerResult result = new MarkerResult(outcome, actual, message + WeatherLimitationMessage(weatherLimitationClock)
                    + AdhesionLimitationMessage(adhesionLimitationClock) + SlipperyTrackLimitationMessage(slipperyTrackLimitationClock)
                    + CommandLimitationMessage(commandLimitationClock), diagnostics)
                {
                    ActivityTrafficBestEffort = outcome == VerificationOutcome.Inspected && activityTrafficBestEffort,
                    WeatherLimitationClock = weatherLimitationClock,
                    AdhesionLimitationClock = adhesionLimitationClock,
                    SlipperyTrackLimitationClock = slipperyTrackLimitationClock,
                    CommandLimitationClock = commandLimitationClock,
                };
                VerificationResultWriter.Write(result, json);
                return result.ExitCode;
            }
        }

        private static async Task<int> RecoverAndReportAsync(VerificationCommand command, string pathText, double margin, JournalExpected expected, string profileName, bool json, CancellationToken cancellationToken)
        {
            double? weatherLimitationClock = null;
            double? adhesionLimitationClock = null;
            double? slipperyTrackLimitationClock = null;
            double? commandLimitationClock = null;
            try
            {
                ImmutableArray<(string JournalPath, string BaselinePath)> pairs = ResolveJournalPairs(pathText, exactMarker: false);
                StaticRandom.MakeDeterministic();
                (Simulator simulator, bool tornTail) = await CommandLog.RecoverCommandJournalAsync(pairs, margin, (selections, token) => InitializeExploreAsync(selections, profileName, token), cancellationToken).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToCutoffAsync(simulator, cancellationToken).ConfigureAwait(false);
                weatherLimitationClock = simulator.Log.JournalWeatherLimitationClock;
                adhesionLimitationClock = simulator.Log.JournalAdhesionLimitationClock;
                slipperyTrackLimitationClock = simulator.Log.JournalSlipperyTrackLimitationClock;
                commandLimitationClock = simulator.Log.JournalCommandLimitationClock;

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
                bool measurementsMatched = mismatchedFields.Count == 0;
                if (weatherLimitationClock.HasValue)
                    mismatchedFields.Add(JournalMismatchField.WeatherFidelity);
                if (adhesionLimitationClock.HasValue)
                    mismatchedFields.Add(JournalMismatchField.AdhesionFidelity);
                if (slipperyTrackLimitationClock.HasValue)
                    mismatchedFields.Add(JournalMismatchField.SlipperyTrackFidelity);
                if (commandLimitationClock.HasValue)
                    mismatchedFields.Add(JournalMismatchField.CommandFidelity);

                ImmutableArray<JournalMismatchField> mismatches = mismatchedFields.ToImmutable();
                bool passed = mismatches.IsEmpty;
                string message = passed
                    ? FormattableString.Invariant($"Journal matched: cutoff_clock={clock:R}, brake={brake:R}, torn_tail={tornTail}.")
                    : measurementsMatched
                        ? "The requested measurements matched, but reconstruction had a known fidelity limitation."
                        : FormattableString.Invariant($"Journal mismatch: expected cutoff_clock={expected.CutoffClock:R}, brake={expected.Brake:R}, torn_tail={expected.TornTail} but recovered cutoff_clock={clock:R}, brake={brake:R}, torn_tail={tornTail}.");
                return WriteResult(passed ? VerificationOutcome.Passed : VerificationOutcome.Mismatch, actual, mismatches, message);
            }
            catch (Exception error) when (IsJournalError(error))
            {
                return WriteResult(VerificationOutcome.Error, null, null, $"Journal recovery failed: {error.GetBaseException().Message}");
            }

            int WriteResult(VerificationOutcome outcome, JournalActual actual, ImmutableArray<JournalMismatchField>? mismatchedFields, string message)
            {
                JournalDiagnostics diagnostics = new JournalDiagnostics(margin, mismatchedFields);
                JournalResult verificationResult = new JournalResult(command, outcome, actual, expected, message + WeatherLimitationMessage(weatherLimitationClock)
                    + AdhesionLimitationMessage(adhesionLimitationClock) + SlipperyTrackLimitationMessage(slipperyTrackLimitationClock)
                    + CommandLimitationMessage(commandLimitationClock), diagnostics)
                {
                    WeatherLimitationClock = weatherLimitationClock,
                    AdhesionLimitationClock = adhesionLimitationClock,
                    SlipperyTrackLimitationClock = slipperyTrackLimitationClock,
                    CommandLimitationClock = commandLimitationClock,
                };
                VerificationResultWriter.Write(verificationResult, json);
                return verificationResult.ExitCode;
            }
        }

        private static string CommandLimitationMessage(double? clock) => clock.HasValue
            ? FormattableString.Invariant($" Unsupported commands were omitted starting at simulation clock {clock.Value:R}; replay may differ.") : string.Empty;

        private static string WeatherLimitationMessage(double? clock) => clock.HasValue
            ? FormattableString.Invariant($" Weather was not fully reconstructed from simulation clock {clock.Value:R}; train motion may differ.") : string.Empty;

        private static string AdhesionLimitationMessage(double? clock) => clock.HasValue
            ? FormattableString.Invariant($" Advanced adhesion was enabled at simulation clock {clock.Value:R}; wheel slip and train motion may differ.") : string.Empty;

        private static string SlipperyTrackLimitationMessage(double? clock) => clock.HasValue
            ? FormattableString.Invariant($" A slippery track spot was generated without a recorded outcome at simulation clock {clock.Value:R}; train motion may differ.") : string.Empty;

        private static ImmutableArray<(string JournalPath, string BaselinePath)> ResolveJournalPairs(string pathText, bool exactMarker)
        {
            bool sessionIdProvided = Guid.TryParseExact(pathText, "N", out Guid sessionId);
            string path = sessionIdProvided ? RecoverySessionStorage.ResolveSessionFolder(RuntimeInfo.SessionsFolder, sessionId) : Path.GetFullPath(pathText);
            bool sessionFolder = sessionIdProvided || Directory.Exists(path);
            if (!sessionFolder && Path.GetFileName(pathText) == pathText && !Path.HasExtension(pathText) && !File.Exists(path))
                throw new FileNotFoundException($"No journal file or session folder found at '{path}'. If you meant a recovery session ID, copy the full 32 hexadecimal characters from the Recovery folder. Otherwise, check the path.", path);

            if (!sessionFolder)
                return [RecoveryCatalog.ResolvePair(path)];
            return exactMarker ? RecoveryCatalog.DiscoverSessionPrefixPairs(path) : RecoveryCatalog.DiscoverSessionPairs(path);
        }

        private static bool IsJournalError(Exception error) =>
            error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException or TypeInitializationException or KeyNotFoundException;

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