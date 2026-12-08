using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

using MemoryPack;

using Orts.Simulation;
using Orts.Simulation.Commanding.Logging;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal static class SaveComparison
    {
        private const double snapshotTimeToleranceSeconds = 0.001;

        [SuppressMessage("Globalization", "CA1303:Do not pass literals as localized parameters", Justification = "Verbose output is an untranslated developer diagnostic.")]
        public static async Task<int> CompareAsync(string saveFile, double maximumDistanceMeters, string profileName, bool verbose, bool json, CancellationToken cancellationToken)
        {
            SaveExpected expected = null;
            try
            {
                GameSaveState saveState = await ReadSaveAsync(saveFile, cancellationToken).ConfigureAwait(false);
                ProfileModel profileModel = await VerifierProfile.ResolveAsync(profileName, cancellationToken).ConfigureAwait(false);
                ProfileUserSettingsModel userSettings = await profileModel.LoadSettingsModel<ProfileUserSettingsModel>(cancellationToken).ConfigureAwait(false);

                if (verbose && !json)
                    WriteEnvironment(userSettings);

                saveState.ProfileSelections.Log();
                expected = new SaveExpected(maximumDistanceMeters, saveState.PlayerLocation.TileX, saveState.PlayerLocation.TileZ);

                if (verbose && !json)
                {
                    Console.WriteLine("Initial Pos  = {0}, {1}", saveState.InitialLocation.TileX, saveState.InitialLocation.TileZ);
                    Console.WriteLine("Expected Pos = {0}, {1}", saveState.PlayerLocation.TileX, saveState.PlayerLocation.TileZ);
                }

                StaticRandom.MakeDeterministic();
                DateTimeOffset startTime = DateTimeOffset.Now;
                Simulator simulator = await ScenarioSimulatorFactory.CreateAsync(userSettings, saveState.ProfileSelections, cancellationToken).ConfigureAwait(false);
                simulator.Start(cancellationToken);
                simulator.SetCommandReceivers();
                await simulator.Log.LoadLogAsync(Path.ChangeExtension(saveFile, "replay"), saveState.SimulatorSaveState.ClockTime, cancellationToken).ConfigureAwait(false);

                foreach (IReplayEntry item in simulator.Log.CommandList.OrderBy(entry => entry.ClockTime))
                    simulator.ReplayCommandList.Add(item);

                simulator.Log.CommandList.Clear();
                simulator.GamePaused = simulator.ActivityRun?.PendingEvent == true;
                simulator.Log.BeginReplay(false, 0);
                simulator.Log.CameraReplaySuspended = true;

                DateTimeOffset loadTime = DateTimeOffset.Now;
                if (verbose && !json)
                    Console.WriteLine("Load Time    = {0:N1} seconds", (loadTime - startTime).TotalSeconds);

                const double step = 0.1;
                double snapshotClock = saveState.SimulatorSaveState.ClockTime;
                double savedDuration = saveState.GameTime - simulator.GameTime;
                double clockDuration = snapshotClock - simulator.ClockTime;
                if (!double.IsFinite(savedDuration) || savedDuration < 0 || !double.IsFinite(clockDuration) || clockDuration < 0)
                    throw new InvalidDataException("The saved simulation duration is invalid.");
                // The clocks use different scales and can accumulate different rounding errors.
                // Bound their disagreement, then use the replay clock to land on the exact marker.
                if (Math.Abs(savedDuration - clockDuration) > snapshotTimeToleranceSeconds)
                    throw new InvalidDataException("The saved simulation duration does not match the replay save marker.");

                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    double requestedTime = simulator.Log.PendingReplayWork ? 0 : Math.Min(step, snapshotClock - simulator.ClockTime);
                    ReplayUpdateResult result = simulator.Update(requestedTime, ReplayWaitMode.Accelerated);

                    if (result.Status is ReplayPlaybackState.Blocked or ReplayPlaybackState.Suspended or ReplayPlaybackState.Cutoff or ReplayPlaybackState.Waiting or ReplayPlaybackState.Failed)
                        throw new InvalidOperationException($"Headless replay stopped at {simulator.ClockTime}: {result.Status}.");

                    if (result.ConsumedClockSeconds == 0 && !result.WorkBudgetPending && simulator.ClockTime < snapshotClock)
                        throw new InvalidOperationException($"Headless replay made no progress at {simulator.ClockTime}.");
                }
                while (simulator.ClockTime < snapshotClock || simulator.Log.PendingReplayWork);

                if (simulator.ClockTime != snapshotClock || !simulator.Log.ReplayComplete)
                    throw new InvalidDataException("The saved simulation duration ended before replay reached the save marker.");

                WorldLocation actualLocation = simulator.Trains[0].FrontLocation;
                double distanceMeters = WorldLocation.GetDistanceVector(saveState.PlayerLocation, actualLocation).Length();
                SaveActual actual = new SaveActual(distanceMeters, actualLocation.TileX, actualLocation.TileZ);
                bool passed = distanceMeters <= maximumDistanceMeters;
                VerificationOutcome outcome = passed ? VerificationOutcome.Passed : VerificationOutcome.Mismatch;
                VerificationResult<SaveActual, SaveExpected> verificationResult =
                    new VerificationResult<SaveActual, SaveExpected>(VerificationSchemas.SaveV1, VerificationCommand.CompareSave, outcome, actual, expected,
                        FormattableString.Invariant($"Save/replay {(passed ? "matched" : "mismatch")}: distance={distanceMeters:N3} m, maximum={maximumDistanceMeters:N3} m."));
                VerificationResultWriter.Write(verificationResult, json);
                return verificationResult.ExitCode;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
                or ArgumentException or NotSupportedException or TypeInitializationException or KeyNotFoundException)
            {
                string message = $"Save comparison failed: {error.GetBaseException().Message}";
                VerificationResult<SaveActual, SaveExpected> verificationResult =
                    new VerificationResult<SaveActual, SaveExpected>(VerificationSchemas.SaveV1, VerificationCommand.CompareSave, VerificationOutcome.Error, null, expected, message);
                VerificationResultWriter.Write(verificationResult, json);
                return verificationResult.ExitCode;
            }
        }

        private static async Task<GameSaveState> ReadSaveAsync(string saveFile, CancellationToken cancellationToken)
        {
            GameSaveState saveState;
            try
            {
                saveState = await GameSaveState.FromFile<GameSaveState>(saveFile, cancellationToken).ConfigureAwait(false);
            }
            catch (MemoryPackSerializationException error)
            {
                throw new InvalidDataException("The save file could not be decoded.", error);
            }

            return saveState == null || saveState.Valid != true || saveState.ProfileSelections == null || saveState.SimulatorSaveState == null
                ? throw new InvalidDataException("The save file is missing its end marker or required state.")
                : saveState;
        }

        [SuppressMessage("Globalization", "CA1303:Do not pass literals as localized parameters", Justification = "Verbose output is an untranslated developer diagnostic.")]
        private static void WriteEnvironment(ProfileUserSettingsModel userSettings)
        {
            Console.WriteLine("This is a verification run for {0}.", RuntimeInfo.ProductName);
            Console.WriteLine(LoggingUtil.SeparatorLine);
            SystemInfo.WriteSystemDetails();
            Console.WriteLine(LoggingUtil.SeparatorLine);
            Console.WriteLine($"{"Version",-12}= {VersionInfo.Version}");
            Console.WriteLine($"{"Code Version",-12}= {VersionInfo.CodeVersion}");
            Console.WriteLine($"{"OS",-12}= {RuntimeInformation.OSDescription} {RuntimeInformation.RuntimeIdentifier}");
            Console.WriteLine($"{"Runtime",-12}= {RuntimeInformation.FrameworkDescription} ({(Environment.Is64BitProcess ? "64" : "32")}bit)");
            userSettings.Log();
            Console.WriteLine(LoggingUtil.SeparatorLine);
        }
    }
}
