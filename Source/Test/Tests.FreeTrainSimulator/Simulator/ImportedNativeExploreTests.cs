using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Imported.ImportHandler;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Simulation;
using FreeTrainSimulator.Simulation.Commanding.Operations;
using FreeTrainSimulator.Simulation.Explore;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Simulator
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class ImportedNativeExploreTests
    {
        internal const string FixtureEnvironmentVariable = "FTS_NATIVE_EXPLORE_FIXTURE";
        internal const string EvidencePrefix = "FTS_NATIVE_EXPLORE ";
        private static readonly JsonSerializerOptions fixtureJson = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            Converters = { new JsonStringEnumConverter<TrackDirection>(allowIntegerValues: false) },
        };

        public TestContext TestContext { get; set; }

        [TestMethod]
        public async Task DrivesImportedPathWithoutLegacySourceAsync()
        {
            string fixtureFile = Environment.GetEnvironmentVariable(FixtureEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(fixtureFile))
                Assert.Inconclusive($"Set {FixtureEnvironmentVariable} to opt in to the imported Explore acceptance test.");

            Fixture fixture;
            string source;
            try
            {
                FileStream input = File.OpenRead(fixtureFile);
                await using (input.ConfigureAwait(false))
                {
                    fixture = await JsonSerializer.DeserializeAsync<Fixture>(input, fixtureJson, TestContext.CancellationToken).ConfigureAwait(false);
                }
                ValidateFixture(fixture);
                source = Path.GetFullPath(fixture.LegacySourceDirectory, Path.GetDirectoryName(Path.GetFullPath(fixtureFile)));
                Require(Directory.Exists(source), "legacySourceDirectory must identify an existing directory");
            }
            catch (Exception error) when (error is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
            {
                Assert.Fail(EvidencePrefix + JsonSerializer.Serialize(new { status = "failed", phase = "fixture", message = error.Message }, fixtureJson));
                return;
            }

            _ = await NativeTestIsolation.InvokeSequenceAsync(typeof(ImportedNativeExploreTests),
                [(nameof(ImportAsync), [source, fixture.FolderId, fixture.Formation]),
                    (nameof(DriveAsync), [fixture with { LegacySourceDirectory = string.Empty, Formation = null }, fixture.Formation != null])],
                TestContext).ConfigureAwait(false);
        }

        private static string CopiedSourcePath => Path.Combine(Path.GetDirectoryName(ModelStore.ContentRoot), "LegacySource");
        private static string ImportedFormationIdPath => Path.Combine(Path.GetDirectoryName(ModelStore.ContentRoot), "formation-id.txt");

        internal async Task ImportAsync(string source, string folderId, FormationSelection formationSelection)
        {
            CancellationToken token = TestContext.CancellationToken;
            string copy = CopiedSourcePath;
            string relativeCopy = Path.GetRelativePath(source, copy);
            Require(Path.IsPathRooted(relativeCopy) || relativeCopy.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal), "the source must not contain the worker directory");
            await CopySnapshotAsync(new DirectoryInfo(source), copy, token).ConfigureAwait(false);
            ContentModel content = await ((ContentModel)null).Setup([(folderId, copy)], token).ConfigureAwait(false);
            FolderModel folder = content.ContentFolders.Single();
            await ContentModelConverter.ConvertConfiguredFolder(folder, true, token).ConfigureAwait(false);
            if (formationSelection != null)
            {
                FormationModel formation = await ContentModelConverter.ConvertFormation(folder, formationSelection.ConsistId, token).ConfigureAwait(false);
                await SupplyFixtureBrakesAsync(formation, formationSelection.ServiceBrakeForces, token).ConfigureAwait(false);
                await File.WriteAllTextAsync(ImportedFormationIdPath, formation.Id, token).ConfigureAwait(false);
            }
            Directory.Delete(copy, recursive: true);
            TestContext.WriteLine(EvidencePrefix + "{\"status\":\"passed\",\"phase\":\"import\"}");
        }

        // Temporary fixture input until native brake dynamics can determine effective service braking.
        internal static async Task SupplyFixtureBrakesAsync(FormationModel formation, ImmutableDictionary<string, double> forces, CancellationToken token)
        {
            forces = forces.WithComparers(StringComparer.OrdinalIgnoreCase);
            foreach (string id in formation.Vehicles.Select(entry => entry.VehicleId).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                VehicleModel vehicle = await formation.Parent.GetVehicle(id, token).ConfigureAwait(false);
                Assert.IsTrue(forces.TryGetValue(id, out double force), $"Missing fixture brake force for '{id}'.");
                await ContentHandlerBase<VehicleModel>.Create(vehicle with { ServiceBrakeForce = force }, formation.Parent, token).ConfigureAwait(false);
            }
        }

        internal async Task DriveAsync(Fixture fixture, bool useImportedFormation)
        {
            CancellationToken token = TestContext.CancellationToken;
            ContentModel content = await ((ContentModel)null).Get(token).ConfigureAwait(false);
            FolderModel folder = content.ContentFolders.GetById(fixture.FolderId);
            Require(folder != null && string.Equals(folder.ContentPath, CopiedSourcePath, StringComparison.OrdinalIgnoreCase) && !Path.Exists(CopiedSourcePath), "the persisted registration must point to the removed source copy");
            RouteModel route = await folder.RouteModel(fixture.RouteId, token).ConfigureAwait(false);
            Require(route != null, "the selected native route was not persisted");
            SimulationRoute runtime = await SimulationRoute.StartAsync(route, token).ConfigureAwait(false);
            ExploreSession session = useImportedFormation
                ? await runtime.StartExploreAsync(fixture.PathId, await File.ReadAllTextAsync(ImportedFormationIdPath, token).ConfigureAwait(false), token).ConfigureAwait(false)
                : await runtime.StartExploreAsync(fixture.PathId, fixture.TractionAcceleration, fixture.BrakeDeceleration, token).ConfigureAwait(false);

            Checkpoint(0, fixture.Start, default);
            for (int index = 0; index < fixture.Steps.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                DriveStep step = fixture.Steps[index];
                DrivingControls controls = new DrivingControls { Traction = step.Traction, Brake = step.Brake };
                session.ApplyControls(controls);
                session.Step(TimeSpan.FromSeconds(step.DurationSeconds));
                Checkpoint(index + 1, step.Expected, controls);
            }

            void Checkpoint(int index, Position expected, DrivingControls controls)
            {
                ExploreState state = session.Observe();
                Position actual = new Position
                {
                    NodeIndex = state.NodeIndex, SectionIndex = state.SectionIndex, SectionOffsetMeters = state.SectionOffset,
                    Direction = state.Direction, ClockSeconds = state.Clock.TotalSeconds, SpeedMetersPerSecond = state.Speed,
                };
                bool matches = actual.NodeIndex == expected.NodeIndex && actual.SectionIndex == expected.SectionIndex && actual.Direction == expected.Direction &&
                    Math.Abs(actual.SectionOffsetMeters - expected.SectionOffsetMeters) <= fixture.OffsetToleranceMeters &&
                    Math.Abs(actual.ClockSeconds - expected.ClockSeconds) <= fixture.ClockToleranceSeconds &&
                    Math.Abs(actual.SpeedMetersPerSecond - expected.SpeedMetersPerSecond) <= fixture.SpeedToleranceMetersPerSecond &&
                    state.Controls == controls && !state.AtTrackLimit;
                string evidence = EvidencePrefix + JsonSerializer.Serialize(new
                {
                    status = matches ? "passed" : "failed", phase = "checkpoint", index, expected, actual,
                    fixture.OffsetToleranceMeters, fixture.ClockToleranceSeconds, fixture.SpeedToleranceMetersPerSecond,
                    expectedControls = controls, actualControls = state.Controls, state.AtTrackLimit,
                }, fixtureJson);
                TestContext.WriteLine(evidence);
                Assert.IsTrue(matches, evidence);
            }
        }

        private static void ValidateFixture(Fixture fixture)
        {
            Require(fixture != null, "fixture JSON must contain an object");
            Require(!string.IsNullOrWhiteSpace(fixture.LegacySourceDirectory), "legacySourceDirectory is required");
            Require(ValidId(fixture.FolderId) && ValidId(fixture.RouteId) && ValidId(fixture.PathId), "folderId, routeId and pathId must be nonempty model IDs, not paths");
            if (fixture.Formation == null)
                Require(fixture.TractionAcceleration.IsFinitePositive() && fixture.BrakeDeceleration.IsFinitePositive(), "traction and braking rates must be finite and positive");
            else
            {
                Require(fixture.TractionAcceleration == 0 && fixture.BrakeDeceleration == 0, "formation fixtures must not supply motion rates");
                Require(ValidId(fixture.Formation.ConsistId) && fixture.Formation.ServiceBrakeForces?.Count > 0 &&
                    fixture.Formation.ServiceBrakeForces.Values.All(FloatingPointExtensions.IsFinitePositive), "formation requires a consist ID and positive service brake forces in newtons");
            }
            Require(fixture.OffsetToleranceMeters.IsFiniteNonNegative() && fixture.ClockToleranceSeconds.IsFiniteNonNegative() && fixture.SpeedToleranceMetersPerSecond.IsFiniteNonNegative(),
                "tolerances must be finite and nonnegative");
            Require(ValidPosition(fixture.Start) && fixture.Start.Direction == TrackDirection.Reverse && fixture.Start.ClockSeconds == 0 && fixture.Start.SpeedMetersPerSecond == 0,
                "start must pin valid coordinates, non-default Reverse facing, zero clock and zero speed");
            Require(!fixture.Steps.IsDefaultOrEmpty, "steps must be nonempty");

            TimeSpan clock = TimeSpan.Zero;
            Position previous = fixture.Start;
            bool moved = false;
            bool brakedToStop = false;
            foreach (DriveStep step in fixture.Steps)
            {
                Require(step != null && step.Traction >= 0 && step.Traction <= 1 && step.Brake >= 0 && step.Brake <= 1 &&
                    step.DurationSeconds.IsFinitePositive() && ValidPosition(step.Expected), "each step must pin valid controls, duration and checkpoint");
                TimeSpan duration = TimeSpan.FromSeconds(step.DurationSeconds);
                clock += duration;
                Require(duration > TimeSpan.Zero && duration.TotalSeconds > fixture.ClockToleranceSeconds &&
                    Math.Abs(clock.TotalSeconds - step.Expected.ClockSeconds) <= fixture.ClockToleranceSeconds, "expected clock must match the cumulative steps within a tolerance smaller than each step");
                if (step.Traction > 0 && step.Brake == 0 && step.Expected.SpeedMetersPerSecond > fixture.SpeedToleranceMetersPerSecond &&
                    (step.Expected.NodeIndex != fixture.Start.NodeIndex || step.Expected.SectionIndex != fixture.Start.SectionIndex ||
                        Math.Abs(step.Expected.SectionOffsetMeters - fixture.Start.SectionOffsetMeters) > fixture.OffsetToleranceMeters))
                    moved = true;
                if (moved && step.Brake > 0 && previous.SpeedMetersPerSecond > fixture.SpeedToleranceMetersPerSecond && step.Expected.SpeedMetersPerSecond == 0)
                    brakedToStop = true;
                previous = step.Expected;
            }
            Require(moved && brakedToStop, "pin a moving traction checkpoint and a subsequent braking step from motion to zero speed");
        }

        private static bool ValidId(string value) => !string.IsNullOrWhiteSpace(value) && value != "." && value != ".." && value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        private static bool ValidPosition(Position position) => position != null && position.NodeIndex > 0 && position.SectionIndex >= 0 &&
            Enum.IsDefined(position.Direction) && position.SectionOffsetMeters.IsFiniteNonNegative() && position.ClockSeconds.IsFiniteNonNegative() && position.SpeedMetersPerSecond.IsFiniteNonNegative();

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidDataException(message);
        }

        private static async Task CopySnapshotAsync(DirectoryInfo source, string destination, CancellationToken token)
        {
            Require((source.Attributes & FileAttributes.ReparsePoint) == 0, "legacy source may not contain links or junctions");
            _ = Directory.CreateDirectory(destination);
            foreach (FileSystemInfo item in source.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                Require((item.Attributes & FileAttributes.ReparsePoint) == 0, "legacy source may not contain links or junctions");
                string target = Path.Combine(destination, item.Name);
                if (item is DirectoryInfo directory)
                {
                    await CopySnapshotAsync(directory, target, token).ConfigureAwait(false);
                }
                else
                {
                    FileStream input = File.OpenRead(item.FullName);
                    await using (input.ConfigureAwait(false))
                    {
                        FileStream output = File.Create(target);
                        await using (output.ConfigureAwait(false))
                        {
                            await input.CopyToAsync(output, token).ConfigureAwait(false);
                        }
                    }
                }
            }
        }

#pragma warning disable CA1812 // This class is only instantiated via reflection by the native test isolation framework.
        internal sealed record Fixture
        {
            public required string LegacySourceDirectory { get; init; }
            public required string FolderId { get; init; }
            public required string RouteId { get; init; }
            public required string PathId { get; init; }
            public double TractionAcceleration { get; init; }
            public double BrakeDeceleration { get; init; }
            public FormationSelection Formation { get; init; }
            public required double OffsetToleranceMeters { get; init; }
            public required double ClockToleranceSeconds { get; init; }
            public required double SpeedToleranceMetersPerSecond { get; init; }
            public required Position Start { get; init; }
            public required ImmutableArray<DriveStep> Steps { get; init; }
        }

        internal sealed record FormationSelection
        {
            public required string ConsistId { get; init; }
            public required ImmutableDictionary<string, double> ServiceBrakeForces { get; init; }
        }

        internal sealed record DriveStep
        {
            public required double Traction { get; init; }
            public required double Brake { get; init; }
            public required double DurationSeconds { get; init; }
            public required Position Expected { get; init; }
        }
#pragma warning restore CA1812

        internal sealed record Position
        {
            public required int NodeIndex { get; init; }
            public required int SectionIndex { get; init; }
            public required double SectionOffsetMeters { get; init; }
            public required TrackDirection Direction { get; init; }
            public required double ClockSeconds { get; init; }
            public required double SpeedMetersPerSecond { get; init; }
        }
    }
}