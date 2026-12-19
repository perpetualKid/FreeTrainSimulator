using System;
using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        private static readonly int[] expectedArray = new int[] { 0 };
        [TestMethod]
        [DataRow("missing", "missing slippery-track draw")]
        [DataRow("extra", "unconsumed slippery-track draw")]
        [DataRow("wrong site", "does not match the recorded site")]
        public async Task SlipperyTrackDrawRejectsInvalidNativeOutcomesAsync(string defect, string diagnostic)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SlipperyTrackDrawRejectsInvalidNativeOutcomesAsync), [defect, diagnostic], TestContext).ConfigureAwait(false))
                return;

            await AssertSlipperyTrackOutcomeAsync(defect, diagnostic, null).ConfigureAwait(false);
        }

        [TestMethod]
        [CICondition(ConditionMode.Exclude, IgnoreMessage = "The fresh-process verifier smoke test runs only in local development.")]
        public async Task SimulatorVerifierReportsLegacySlipperyTrackLimitationAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SimulatorVerifierReportsLegacySlipperyTrackLimitationAsync), [], TestContext).ConfigureAwait(false))
                return;

            await AssertSlipperyTrackOutcomeAsync("missing", null, ResolveVerifierExecutable()).ConfigureAwait(false);
        }

        private async Task AssertSlipperyTrackOutcomeAsync(string defect, string diagnostic, string verifierExecutable)
        {
            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-invalid-slippery-draw-");
            string profile = "SlipperyTrackVerifier" + Guid.NewGuid().ToString("N");
            Simulation live = await CreateExploreAsync(false, false, false, directory.FullName,
                TractionSwitchDevice.None, false, false, 3, profile).ConfigureAwait(false);
            try
            {
                live.UserSettings.AdvancedAdhesion = false;
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                Assert.IsTrue(locomotive.TryHandleRecordedReverserKey(true, () => { }));
                locomotive.SetTrainBrakeValue(0);
                locomotive.SetThrottlePercentWithSound(80);
                const double step = 0.125;
                for (int index = 0; index < 100 && ReadSlipperyTrackState(locomotive.Train, "SlipperySpotDistanceM") >= 0; index++)
                    live.Update(step);
                Assert.IsLessThan(0f, ReadSlipperyTrackState(locomotive.Train, "SlipperySpotDistanceM"));
                double start = live.ClockTime;
                Guid session = Guid.NewGuid();
                Guid baseline = Guid.NewGuid();
                Guid before = Guid.NewGuid();
                Guid after = Guid.NewGuid();
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
                (string JournalPath, string BaselinePath) snapshot = RetainedPair(directory.FullName, "checkpoint");
                CommandJournalRecording first = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, session, baseline, StartupSelections(live), token).ConfigureAwait(false);
                Assert.IsTrue((await first.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                double brake = locomotive.TrainBrakeController.CurrentValue;
                if (verifierExecutable == null)
                {
                    live.Update(step);
                    CommandJournalRecording second = await live.Log.StartRecoverableCommandJournalRecordingAsync(snapshot.JournalPath, snapshot.BaselinePath,
                        session, baseline, StartupSelections(live), token).ConfigureAwait(false);
                    Assert.IsTrue((await second.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                }

                const BindingFlags privateStatic = BindingFlags.Static | BindingFlags.NonPublic;
                const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
                Assembly assembly = typeof(CommandLog).Assembly;
                Type codec = assembly.GetType("Orts.Simulation.Commanding.Journaling.JournalFile", true);
                Type markerType = assembly.GetType("Orts.Simulation.Commanding.Journaling.JournalSaveMarker", true);
                Type drawType = assembly.GetType("Orts.Simulation.Commanding.Journaling.JournalSlipperyTrackDraw", true);
                object beforeMarker = Activator.CreateInstance(markerType, start, before);
                object afterMarker = Activator.CreateInstance(markerType, start + step, after);
                object draw = Activator.CreateInstance(drawType);
                drawType.GetProperty("ClockTime").SetValue(draw, start);
                PropertyInfo site = drawType.GetProperty("Site");
                site.SetValue(draw, Enum.Parse(site.PropertyType, defect == "wrong site" ? "SimpleAdhesion" : "AdvancedAdhesion"));
                drawType.GetProperty("LengthM").SetValue(draw, 20f);
                drawType.GetProperty("DistanceM").SetValue(draw, 500f);
                MethodInfo encode = codec.GetMethod("EncodeBatch", privateStatic);
                Type inputType = encode.GetParameters()[6].ParameterType.GetGenericArguments()[0];
                Array inputs = MakeInputs(defect switch { "missing" => [beforeMarker], "extra" => [beforeMarker, draw, draw], _ => [beforeMarker, draw] });
                ReadOnlyMemory<byte> frame = (ReadOnlyMemory<byte>)encode.Invoke(null, [1L, 1L, start, start, start + step,
                    true, inputs, new double[] { step }, new int[inputs.Length], null]);
                ReadOnlyMemory<byte> markerFrame = (ReadOnlyMemory<byte>)encode.Invoke(null, [2L, 1L + inputs.Length, start + step, start + step, start + step,
                    true, MakeInputs([afterMarker]), Array.Empty<double>(), expectedArray, null]);

                Array MakeInputs(object[] values)
                {
                    Array result = Array.CreateInstance(inputType, values.Length);
                    Array.Copy(values, result, values.Length);
                    return result;
                }
                if (verifierExecutable != null)
                {
                    (string JournalPath, string BaselinePath) legacy = RetainedPair(directory.CreateSubdirectory("legacy").FullName, "0001");
                    await PublishNonCapturingBaselineAsync(root.BaselinePath, legacy.BaselinePath, token).ConfigureAwait(false);
                    File.Copy(root.JournalPath, legacy.JournalPath);
                    root = legacy;
                }
                using (FileStream journal = new FileStream(root.JournalPath, FileMode.Append, FileAccess.Write))
                {
                    await journal.WriteAsync(frame, token).ConfigureAwait(false);
                    await journal.WriteAsync(markerFrame, token).ConfigureAwait(false);
                }

                if (verifierExecutable != null)
                {
                    string dataRoot = Path.GetDirectoryName(ModelFileResolver<ContentModel>.FolderPath(null));
                    await PersistVerifierProfileAsync(live, dataRoot, token).ConfigureAwait(false);
                    double cutoff = start + step;
                    VerifierProcessResult inspection = await RunVerifierProcessAsync(verifierExecutable, directory.FullName,
                        ["inspect-journal", root.JournalPath, "--margin", "0", "--profile", profile, "--data-root", dataRoot, "--json"], token).ConfigureAwait(false);
                    AssertVerifierResult(inspection, 0, cutoff, brake, false, 0, null);
                    VerifierProcessResult strict = await RunVerifierAsync(verifierExecutable, dataRoot, directory.FullName,
                        root.JournalPath, 0, cutoff, brake, false, profile, token).ConfigureAwait(false);
                    AssertVerifierResult(strict, 1, cutoff, brake, false, 0, ["slipperyTrackFidelity"]);
                    using (JsonDocument report = JsonDocument.Parse(inspection.StandardOutput))
                    {
                        Assert.AreEqual(cutoff, report.RootElement.GetProperty("slipperyTrackLimitationClock").GetDouble());
                    }
                    using (JsonDocument report = JsonDocument.Parse(strict.StandardOutput))
                    {
                        Assert.AreEqual(cutoff, report.RootElement.GetProperty("slipperyTrackLimitationClock").GetDouble());
                    }
                    return;
                }

                byte[] baselineBytes = await File.ReadAllBytesAsync(root.BaselinePath, token).ConfigureAwait(false);
                byte[] digestInput = new byte[2 * SHA256.HashSizeInBytes];
                SHA256.HashData(baselineBytes).CopyTo(digestInput, 0);
                frame.Span[^SHA256.HashSizeInBytes..].CopyTo(digestInput.AsSpan(SHA256.HashSizeInBytes));
                Type sidecarType = assembly.GetType("Orts.Simulation.Commanding.Journaling.JournalInterimCheckpoint", true);
                object sidecar = Activator.CreateInstance(sidecarType);
                sidecarType.GetProperty("Batch").SetValue(sidecar, 1L);
                sidecarType.GetProperty("PrefixDigest").SetValue(sidecar, ImmutableArray.CreateRange(SHA256.HashData(digestInput)));
                using (FileStream payload = File.OpenRead(snapshot.BaselinePath))
                {
                    await RecoveryBaselineHeaderCodec.SkipAsync(payload, token).ConfigureAwait(false);
                    byte[] bytes = new byte[checked((int)(payload.Length - payload.Position - SHA256.HashSizeInBytes))];
                    await payload.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                    sidecarType.GetProperty("Snapshot").SetValue(sidecar, ImmutableArray.CreateRange(bytes));
                }
                await ((Task)sidecarType.GetMethod("PublishAsync", privateInstance).Invoke(sidecar, [root.JournalPath, 0])).ConfigureAwait(false);

                Simulation early = await CommandLog.ReplayCommandJournalToMarkerAsync([root], before, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(early, token).ConfigureAwait(false);
                Assert.AreEqual(start, early.ClockTime);
                early.Stop();

                (Simulation replay, int? segment, _, _, _) = await CommandLog.ReplayJournalUsingInterimCheckpointAsync([root], after, session, InitializeAsync, token).ConfigureAwait(false);
                try
                {
                    Assert.IsNull(segment, "A digest-bound interim snapshot cannot certify native draw consumption.");
                    InvalidDataException failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(replay, token)).ConfigureAwait(false);
                    Assert.Contains(diagnostic, failure.Message);
                    Assert.IsNull(replay.Log.JournalSlipperyTrackLimitationClock);
                }
                finally { replay.Stop(); }

                Task<Simulation> InitializeAsync(ProfileSelectionsModel selections, CancellationToken ct) =>
                    InitializeRetainedRecoveryAsync(live, selections, ct);
            }
            finally
            {
                live.Stop();
                directory.Delete(true);
            }
        }

        private static async Task PublishNonCapturingBaselineAsync(string source, string destination, CancellationToken token)
        {
            const BindingFlags staticMethod = BindingFlags.Static | BindingFlags.NonPublic;
            const BindingFlags instanceMethod = BindingFlags.Instance | BindingFlags.NonPublic;
            Type baselineType = typeof(CommandLog).Assembly.GetType("Orts.Simulation.Commanding.Journaling.JournalSegmentBaseline", true);
            Task read = (Task)baselineType.GetMethod("ReadAsync", staticMethod).Invoke(null, [source, token]);
            await read.ConfigureAwait(false);
            object baseline = read.GetType().GetProperty("Result").GetValue(read);
            PropertyInfo capturesDraws = baselineType.GetProperty("CapturesSlipperyTrackDraws");
            Assert.IsTrue((bool)capturesDraws.GetValue(baseline));
            capturesDraws.SetValue(baseline, false);

            using (FileStream stream = File.OpenRead(source))
            {
                await RecoveryBaselineHeaderCodec.SkipAsync(stream, token).ConfigureAwait(false);
                byte[] header = new byte[checked((int)stream.Position)];
                stream.Position = 0;
                await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
                await ((Task)baselineType.GetMethod("PublishAsync", instanceMethod).Invoke(baseline,
                    [destination, (ReadOnlyMemory<byte>)header, token])).ConfigureAwait(false);
            }
        }

        private static float ReadSlipperyTrackState(Train train, string property) =>
            (float)typeof(Train).GetProperty(property, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(train);

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public async Task SlipperyTrackDrawReplaysAtItsNativeStepAsync(bool handoff, bool wet)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SlipperyTrackDrawReplaysAtItsNativeStepAsync), [handoff, wet], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-slippery-track-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) tip = RetainedPair(directory.FullName, "0002");
            Simulation live = await CreateExploreAsync().ConfigureAwait(false);
            CommandJournalRecording first = null;
            CommandJournalRecording second = null;
            try
            {
                Train train = live.PlayerLocomotive.Train;
                Assert.AreEqual(0f, ReadSlipperyTrackState(train, "SlipperySpotLengthM"));
                first = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                if (handoff)
                {
                    live.Update(0.125);
                    second = await live.Log.HandoffCommandJournalRecordingAsync(first, tip.JournalPath, tip.BaselinePath, token).ConfigureAwait(false);
                }

                if (wet)
                {
                    live.Log.ApplyExploreWeatherChange("DebugWeatherChange", () =>
                    {
                        live.WeatherType = WeatherType.Rain;
                        live.Weather.PrecipitationIntensity = 0.005f;
                        live.Weather.FogVisibilityDistance = 20000;
                    });
                }
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                Assert.IsTrue(locomotive.TryHandleRecordedReverserKey(true, () => { }));
                locomotive.SetTrainBrakeValue(0);
                locomotive.SetThrottlePercentWithSound(80);
                for (int step = 0; ReadSlipperyTrackState(train, "SlipperySpotDistanceM") >= 0 && step < 100; step++)
                    live.Update(0.125);

                Assert.IsLessThan(0f, ReadSlipperyTrackState(train, "SlipperySpotDistanceM"));
                Assert.AreEqual(0f, ReadSlipperyTrackState(train, "SlipperySpotLengthM"));
                Guid beforeDraw = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(beforeDraw));
                float pendingDistance = ReadSlipperyTrackState(train, "SlipperySpotDistanceM");

                live.Update(0.125);
                Assert.IsGreaterThanOrEqualTo(10f, ReadSlipperyTrackState(train, "SlipperySpotLengthM"));
                Assert.IsGreaterThan(0f, train.SpeedMpS);
                Guid afterDraw = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(afterDraw));
                Assert.IsTrue((await (second ?? first).StopAsync().ConfigureAwait(false)).CompletedCleanly);
                if (wet)
                {
                    // The original simulator remains alive but must not supply weather to replay.
                    Assert.IsLessThan(0.21f, ReadSlipperyTrackState(train, "WagonCoefficientFriction"));
                    live.WeatherType = WeatherType.Clear;
                    live.Weather.PrecipitationIntensity = 0;
                }

                (string JournalPath, string BaselinePath)[] pairs = handoff ? [root, tip] : [root];
                foreach (double margin in new[] { 0.125, 0.0625 })
                {
                    (Simulation recovered, _) = await CommandLog.RecoverCommandJournalAsync(pairs, margin,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    try
                    {
                        await CommandJournalRecovery.AdvanceToCutoffAsync(recovered, token).ConfigureAwait(false);
                        Assert.AreEqual(live.ClockTime - margin, recovered.ClockTime);
                        Assert.AreEqual(margin == 0.125 ? 0f : ReadSlipperyTrackState(train, "SlipperySpotLengthM"),
                            ReadSlipperyTrackState(recovered.PlayerLocomotive.Train, "SlipperySpotLengthM"));
                        Assert.IsNull(recovered.Log.JournalSlipperyTrackLimitationClock);
                    }
                    finally { recovered.Stop(); }
                }

                for (int startSegment = 1; startSegment <= pairs.Length; startSegment++)
                {
                    Simulation before = await ReplayAsync(beforeDraw, startSegment).ConfigureAwait(false);
                    try
                    {
                        Assert.AreEqual(0f, ReadSlipperyTrackState(before.PlayerLocomotive.Train, "SlipperySpotLengthM"));
                        Assert.AreEqual(pendingDistance, ReadSlipperyTrackState(before.PlayerLocomotive.Train, "SlipperySpotDistanceM"));
                        Assert.IsNull(before.Log.JournalSlipperyTrackLimitationClock);
                    }
                    finally { before.Stop(); }

                    Simulation after = await ReplayAsync(afterDraw, startSegment).ConfigureAwait(false);
                    try
                    {
                        Train replayed = after.PlayerLocomotive.Train;
                        Assert.AreEqual(wet ? WeatherType.Rain : WeatherType.Clear, after.WeatherType);
                        Assert.AreEqual(ReadSlipperyTrackState(train, "SlipperySpotLengthM"), ReadSlipperyTrackState(replayed, "SlipperySpotLengthM"));
                        Assert.AreEqual(ReadSlipperyTrackState(train, "SlipperySpotDistanceM"), ReadSlipperyTrackState(replayed, "SlipperySpotDistanceM"));
                        Assert.AreEqual(ReadSlipperyTrackState(train, "WagonCoefficientFriction"), ReadSlipperyTrackState(replayed, "WagonCoefficientFriction"));
                        Assert.AreEqual(train.SpeedMpS, replayed.SpeedMpS);
                        Assert.AreEqual(train.DistanceTravelledM, replayed.DistanceTravelledM);
                        Assert.IsNull(after.Log.JournalSlipperyTrackLimitationClock);
                    }
                    finally { after.Stop(); }
                }

                async Task<Simulation> ReplayAsync(Guid marker, int startSegment)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync(pairs, marker, null, startSegment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    try
                    {
                        await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                        return replay;
                    }
                    catch
                    {
                        replay.Stop();
                        throw;
                    }
                }
            }
            finally
            {
                if (second != null)
                    await second.StopAsync().ConfigureAwait(false);
                if (first != null)
                    await first.StopAsync().ConfigureAwait(false);
                live.Stop();
                directory.Delete(true);
            }
        }
    }
}