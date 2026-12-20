using System;
using System.CommandLine;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Recovery;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal static class VerifierCommandLine
    {
        public static async Task<int> InvokeAsync(string[] args)
        {
            RootCommand root = CreateRootCommand();
            ParseResult parseResult = root.Parse(args);
            bool jsonOutput = args.Any(argument => string.Equals(argument, "--json", StringComparison.Ordinal) || argument.StartsWith("--json=", StringComparison.Ordinal));
            
            if (parseResult.Errors.Count > 0)
            {
                string message = string.Join(Environment.NewLine, parseResult.Errors.Select(error => error.Message));
                return WriteInvalidValue(VerificationCommand.CommandLine, message, jsonOutput);
            }

            string dataRoot = parseResult.GetValue<string>("--data-root");
            if (parseResult.GetResult("--data-root") != null && string.IsNullOrWhiteSpace(dataRoot))
                return WriteInvalidValue(VerificationCommand.CommandLine, "--data-root cannot be empty.", jsonOutput);

            if (!string.IsNullOrWhiteSpace(dataRoot))
            {
                try
                {
                    string fullPath = System.IO.Path.GetFullPath(dataRoot);
                    System.IO.Directory.CreateDirectory(fullPath);
                    Environment.SetEnvironmentVariable(Common.Info.RuntimeInfo.UserDataFolderEnvironmentVariable, fullPath);
                }
                catch (Exception error) when (error is ArgumentException or System.IO.IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    return WriteInvalidValue(VerificationCommand.CommandLine, $"--data-root is invalid: {error.Message}", jsonOutput);
                }
            }

            InvocationConfiguration configuration = new InvocationConfiguration
            {
                EnableDefaultExceptionHandler = false,
            };
            return await Common.Logging.ApplicationSession.RunAsync(() => parseResult.InvokeAsync(configuration, CancellationToken.None)).ConfigureAwait(false);
        }

        private static RootCommand CreateRootCommand()
        {
            Option<bool> json = CreateJsonOption();
            json.Recursive = true;
            Option<string> dataRoot = new Option<string>("--data-root")
            {
                Description = "Override the FTS user-data root for this verification process.",
                Recursive = true,
            };
            RootCommand root = new RootCommand("Headless simulator artifact and recovery verification.")
            {
                json,
                dataRoot,
            };
            root.Subcommands.Add(CreateSaveCommand(json));
            root.Subcommands.Add(CreateJournalCommand(json, true));
            root.Subcommands.Add(CreateJournalCommand(json, false));
            root.Subcommands.Add(CreateMarkerCommand(json));
            return root;
        }

        private static Command CreateSaveCommand(Option<bool> json)
        {
            Argument<string> saveFile = new Argument<string>("save-file")
            {
                Description = "Game save file whose same-stem replay will be compared.",
            };
            Option<double> maximumDistance = new Option<double>("--max-distance-m")
            {
                Description = "Maximum accepted final train-front distance in meters.",
                Required = true,
            };
            Option<string> profile = new Option<string>("--profile")
            {
                Description = "Profile containing local content and verifier settings. Defaults to the current profile.",
            };
            Option<bool> verbose = new Option<bool>("--verbose")
            {
                Description = "Write environment and replay timing details.",
            };
            Command command = new Command("compare-save", "Replay a save and verify the final train-front position.")
            {
                saveFile,
                maximumDistance,
                profile,
                verbose,
            };

            command.SetAction((parseResult, cancellationToken) =>
            {
                string path = parseResult.GetRequiredValue(saveFile);
                string profileName = parseResult.GetValue(profile);
                double distance = parseResult.GetValue(maximumDistance);
                bool jsonOutput = parseResult.GetValue(json);

                if (string.IsNullOrWhiteSpace(path))
                    return Task.FromResult(WriteInvalidValue(VerificationCommand.CompareSave, "save-file cannot be empty.", jsonOutput));
                if (profileName != null && (string.IsNullOrWhiteSpace(profileName) || profileName.StartsWith('-')))
                    return Task.FromResult(WriteInvalidValue(VerificationCommand.CompareSave, "--profile requires a non-option profile name.", jsonOutput));
                if (!double.IsFinite(distance) || distance < 0)
                    return Task.FromResult(WriteInvalidValue(VerificationCommand.CompareSave, "--max-distance-m must be a finite nonnegative number.", jsonOutput));
                return SaveComparison.CompareAsync(path, distance, profileName,
                    parseResult.GetValue(verbose), jsonOutput, cancellationToken);
            });
            return command;
        }

        private static Command CreateJournalCommand(Option<bool> json, bool verify)
        {
            VerificationCommand commandKind = verify ? VerificationCommand.VerifyJournal : VerificationCommand.InspectJournal;
            Argument<string> journalPath = new Argument<string>("journal-path-or-session-id")
            {
                Description = "Inactive journal file, session folder, or 32-digit recovery session ID.",
            };
            Option<double> margin = new Option<double>("--margin")
            {
                Description = "Simulation seconds before the committed journal horizon.",
                Required = verify,
            };
            if (!verify)
                margin.DefaultValueFactory = _ => Orts.Simulation.Commanding.Journaling.CommandJournalRecovery.DefaultMarginSeconds;
            Option<double> expectedClock = CreateRequiredDoubleOption("--expect-clock", "Expected simulation clock at the exclusive cutoff.");
            Option<double> expectedBrake = CreateRequiredDoubleOption("--expect-brake", "Expected train-brake controller value.");
            Option<bool> expectedTornTail = new Option<bool>("--expect-torn-tail")
            {
                Description = "Expect an incomplete final journal write.",
                Required = true,
            };
            Option<string> profile = new Option<string>("--profile")
            {
                Description = "Profile containing local content and verifier settings. Defaults to the current profile.",
            };
            Command command = verify
                ? new Command("verify-journal", "Recover a retained command journal and verify its cutoff state.")
                : new Command("inspect-journal", "Recover a retained command journal and report its cutoff state without comparing expectations.");
            command.Options.Add(profile);
            command.Options.Add(margin);
            command.Arguments.Add(journalPath);
            if (verify)
            {
                command.Options.Add(expectedClock);
                command.Options.Add(expectedBrake);
                command.Options.Add(expectedTornTail);
            }
            command.SetAction((parseResult, cancellationToken) =>
            {
                string path = parseResult.GetRequiredValue(journalPath);
                string profileName = parseResult.GetValue(profile);
                double recoveryMargin = parseResult.GetValue(margin);
                bool jsonOutput = parseResult.GetValue(json);

                if (string.IsNullOrWhiteSpace(path))
                    return Task.FromResult(WriteInvalidValue(commandKind, "A journal path or recovery session ID is required.", jsonOutput));
                if (profileName != null && (string.IsNullOrWhiteSpace(profileName) || profileName.StartsWith('-')))
                    return Task.FromResult(WriteInvalidValue(commandKind, "--profile requires a non-option profile name.", jsonOutput));
                if (!double.IsFinite(recoveryMargin) || recoveryMargin < 0)
                    return Task.FromResult(WriteInvalidValue(commandKind, "--margin must be a finite nonnegative number.", jsonOutput));
                if (!verify)
                    return JournalVerification.InspectAsync(path, recoveryMargin, profileName, jsonOutput, cancellationToken);

                double clock = parseResult.GetValue(expectedClock);
                double brake = parseResult.GetValue(expectedBrake);
                if (!double.IsFinite(clock))
                    return Task.FromResult(WriteInvalidValue(VerificationCommand.VerifyJournal, "--expect-clock must be finite.", jsonOutput));
                if (!double.IsFinite(brake))
                    return Task.FromResult(WriteInvalidValue(VerificationCommand.VerifyJournal, "--expect-brake must be finite.", jsonOutput));
                return JournalVerification.VerifyAsync(path, recoveryMargin, clock, brake,
                    parseResult.GetValue(expectedTornTail), profileName, jsonOutput, cancellationToken);
            });
            return command;
        }

        private static Command CreateMarkerCommand(Option<bool> json)
        {
            Argument<string> journalPath = new Argument<string>("journal-path-or-session-id")
            {
                Description = "Inactive journal file, session folder, 32-digit recovery session ID, or bound .save file.",
            };
            Option<Guid> checkpoint = new Option<Guid>("--checkpoint")
            {
                Description = "Checkpoint ID of the committed save marker.",
            };
            Option<int> startSegment = new Option<int>("--from-segment")
            {
                Description = "Start at a retained baseline, numbered from one. Defaults to the origin.",
            };
            Option<int?> trustedSegment = new Option<int?>("--from-trusted-segment")
            {
                Description = "Trust this local handoff (segment 2 or later) and validate only the journal from there to the marker batch.",
            };
            Option<string> startSave = new Option<string>("--from-save")
            {
                Description = "Restore a marker-bound .save at an exact retained handoff before the destination marker.",
            };
            Option<bool> useInterimCheckpoints = new Option<bool>("--use-interim-checkpoints")
            {
                Description = "Verify the full journal prefix and start from a usable local interim checkpoint, or replay from the origin if none is usable.",
            };
            Option<string> profile = new Option<string>("--profile")
            {
                Description = "Profile containing local content and verifier settings. Defaults to the current profile.",
            };
            Command command = new Command("inspect-marker", "Replay an inactive journal to a committed save marker and report its state.")
            {
                journalPath,
                checkpoint,
                startSegment,
                trustedSegment,
                startSave,
                useInterimCheckpoints,
                profile,
            };
            command.SetAction((parseResult, cancellationToken) =>
            {
                string path = parseResult.GetRequiredValue(journalPath);
                Guid checkpointId = parseResult.GetValue(checkpoint);
                bool segmentSpecified = parseResult.GetResult("--from-segment") != null;
                int segment = segmentSpecified ? parseResult.GetValue(startSegment) : 1;
                int? trusted = parseResult.GetValue(trustedSegment);
                string save = parseResult.GetValue(startSave);
                bool interimCheckpointsEnabled = parseResult.GetValue(useInterimCheckpoints);
                string profileName = parseResult.GetValue(profile);
                bool jsonOutput = parseResult.GetValue(json);

                if (string.IsNullOrWhiteSpace(path))
                    return Task.FromResult(WriteInvalidValue(VerificationCommand.InspectMarker, "A journal path or recovery session ID is required.", jsonOutput));
                if (checkpointId == Guid.Empty && !JournalVerification.IsSavePath(path))
                    return Task.FromResult(WriteInvalidValue(VerificationCommand.InspectMarker, "--checkpoint requires a nonempty checkpoint ID.", jsonOutput));
                if (profileName != null && (string.IsNullOrWhiteSpace(profileName) || profileName.StartsWith('-')))
                    return Task.FromResult(WriteInvalidValue(VerificationCommand.InspectMarker, "--profile requires a non-option profile name.", jsonOutput));
                if (segment < 1)
                    return Task.FromResult(WriteInvalidValue(VerificationCommand.InspectMarker, "--from-segment requires a positive segment number.", jsonOutput));
                if (save != null && (string.IsNullOrWhiteSpace(save) || !JournalVerification.IsSavePath(save)))
                    return Task.FromResult(WriteInvalidValue(VerificationCommand.InspectMarker, "--from-save requires a .save path.", jsonOutput));
                if (save != null && segmentSpecified)
                    return Task.FromResult(WriteInvalidValue(VerificationCommand.InspectMarker, "--from-save and --from-segment cannot be combined.", jsonOutput));
                if (trusted is < 2 or > RecoveryCatalog.MaxRetainedPairs)
                    return Task.FromResult(WriteInvalidValue(VerificationCommand.InspectMarker, "--from-trusted-segment requires a retained handoff number, starting at 2.", jsonOutput));
                if (trusted.HasValue && (segmentSpecified || save != null))
                    return Task.FromResult(WriteInvalidValue(VerificationCommand.InspectMarker, "--from-trusted-segment cannot be combined with --from-segment or --from-save.", jsonOutput));
                if (interimCheckpointsEnabled && (segmentSpecified || save != null || trusted.HasValue))
                    return Task.FromResult(WriteInvalidValue(VerificationCommand.InspectMarker, "--use-interim-checkpoints cannot be combined with --from-segment, --from-save, or --from-trusted-segment.", jsonOutput));
                return JournalVerification.InspectMarkerAsync(path, checkpointId, segment, save, trusted, interimCheckpointsEnabled, profileName, jsonOutput, cancellationToken);
            });
            return command;
        }

        private static Option<double> CreateRequiredDoubleOption(string name, string description)
        {
            return new Option<double>(name)
            {
                Description = description,
                Required = true,
            };
        }

        private static Option<bool> CreateJsonOption()
        {
            return new Option<bool>("--json")
            {
                Description = "Write one versioned JSON result to standard output.",
            };
        }

        private static int WriteInvalidValue(VerificationCommand command, string message, bool json)
        {
            VerificationResult<NoVerificationValue?, NoVerificationValue?> result = InvalidArguments(command, message);
            VerificationResultWriter.Write(result, json);
            return result.ExitCode;
        }

        private static VerificationResult<NoVerificationValue?, NoVerificationValue?> InvalidArguments(VerificationCommand command, string message)
        {
            return new VerificationResult<NoVerificationValue?, NoVerificationValue?>(VerificationSchemas.CommandLineV1, command,
                VerificationOutcome.InvalidArguments, null, null, message);
        }

        private readonly struct NoVerificationValue
        {
        }
    }
}
