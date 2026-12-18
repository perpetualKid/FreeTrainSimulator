using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Settings;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ExploreWeatherReplaysAtNativeBoundariesWithoutLiveProducerAsync(bool weatherLimited)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreWeatherReplaysAtNativeBoundariesWithoutLiveProducerAsync), [weatherLimited], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string journalPath = $"explore-weather-{Guid.NewGuid():N}.journal";
            string baselinePath = Path.ChangeExtension(journalPath, ".baseline");
            Guid beforeWeather = Guid.NewGuid();
            Guid afterWeather = Guid.NewGuid();
            Guid afterPresentation = Guid.NewGuid();
            Guid afterBrake = Guid.NewGuid();
            try
            {
                string dataRoot = Path.GetDirectoryName(ModelFileResolver<ContentModel>.FolderPath(null));
                string profileName = "WeatherVerifier" + Guid.NewGuid().ToString("N");
                Simulation live = weatherLimited
                    ? await CreateExploreAsync(false, false, false, Path.Combine(dataRoot, "NativeContent"), TractionSwitchDevice.None, false, false, 3, profileName).ConfigureAwait(false)
                    : await CreateExploreAsync().ConfigureAwait(false);
                if (weatherLimited)
                    await PersistVerifierExploreProfileAsync(live, dataRoot, token).ConfigureAwait(false);
                live.Weather.FogVisibilityDistance = 20000;
                (WeatherType Type, float Intensity, float Fog, Vector2 Wind, float WindDirection) baselineWeather = ReadWeather(live);
                double? limitationClock = null;
                (WeatherType Type, float Intensity, float Fog, Vector2 Wind, float WindDirection) destinationWeather;
                float destinationBrake;
                float destinationPipe;
                WorldLocation destinationPosition;
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                try
                {
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(beforeWeather));
                    live.Log.ApplyExploreWeatherChange("DebugWeatherChange", () =>
                    {
                        live.WeatherType = WeatherType.Rain;
                        live.Weather.PrecipitationIntensity = 0.02f;
                        live.Weather.FogVisibilityDistance = 850;
                    });
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(afterWeather));
                    live.Log.ApplyExploreWeatherChange("DebugOvercastIncrease", () => live.Weather.OvercastFactor = 0.75f);
                    live.Log.ApplyExploreWeatherChange("DebugPrecipitationLiquidityDecrease", () => live.Weather.PrecipitationLiquidity = 0.8f);
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(afterPresentation));
                    live.Update(0.125);
                    live.Log.UpdateLiveExploreWeather(new ElapsedTime(0.125, 0.125), _ =>
                    {
                        live.Weather.WindSpeed = new Vector2(3, 4);
                        live.Weather.WindDirection = 0.5f;
                        live.Weather.OvercastFactor = 1.1f;
                    });
                    if (weatherLimited)
                    {
                        limitationClock = live.ClockTime;
                        live.Log.UpdateLiveExploreWeather(new ElapsedTime(0, 0), _ => live.Weather.FogVisibilityDistance = -5);
                    }
                    live.PlayerLocomotive.SetTrainBrakeValue(0.65f);
                    live.Update(0.25);
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(afterBrake));
                    destinationWeather = ReadWeather(live);
                    destinationBrake = live.PlayerLocomotive.TrainBrakeController.CurrentValue;
                    destinationPipe = live.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI;
                    destinationPosition = live.PlayerLocomotive.Train.FrontLocation;
                    live.Log.ApplyExploreWeatherChange("DebugFogIncrease", () => live.Weather.FogVisibilityDistance = 10);
                    live.Update(0.125);
                }
                finally
                {
                    Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                }

                Simulation earlier = await ReplayAsync(beforeWeather).ConfigureAwait(false);
                Assert.AreEqual(baselineWeather, ReadWeather(earlier));

                Simulation sameClock = await ReplayAsync(afterWeather).ConfigureAwait(false);
                Assert.AreEqual(earlier.ClockTime, sameClock.ClockTime);
                Assert.AreEqual(WeatherType.Rain, sameClock.WeatherType);
                Assert.AreEqual(0.02f, sameClock.Weather.PrecipitationIntensity);
                Assert.AreEqual(850f, sameClock.Weather.FogVisibilityDistance);
                Assert.AreEqual(Vector2.Zero, sameClock.Weather.WindSpeed);

                Simulation presentation = await ReplayAsync(afterPresentation).ConfigureAwait(false);
                Assert.AreEqual(sameClock.ClockTime, presentation.ClockTime);
                Assert.AreNotEqual(0.75f, sameClock.Weather.OvercastFactor);
                Assert.AreEqual(0.75f, presentation.Weather.OvercastFactor);
                Assert.AreEqual(0.8f, presentation.Weather.PrecipitationLiquidity);
                Assert.IsNull(presentation.Log.JournalWeatherLimitationClock);

                Simulation replay = await ReplayAsync(afterBrake).ConfigureAwait(false);
                replay.Log.UpdateLiveExploreWeather(new ElapsedTime(0.25, 0.25), _ => Assert.Fail("Live weather ran during journal playback."));
                Assert.AreEqual(live.ClockTime - 0.125, replay.ClockTime);
                Assert.AreEqual(limitationClock, replay.Log.JournalWeatherLimitationClock);
                Assert.AreEqual(1f, replay.Weather.OvercastFactor, "Out-of-range presentation must not discard an otherwise valid wind observation.");
                if (weatherLimited)
                {
                    Assert.AreEqual(-5f, destinationWeather.Fog);
                    destinationWeather.Fog = 850f; // Playback retains the last valid observation.
                }
                Assert.AreEqual(destinationWeather, ReadWeather(replay));
                Assert.AreEqual(5f, replay.PlayerLocomotive.Train.PhysicsWindSpeedMpS, 0.001f);
                Assert.AreEqual(destinationBrake, replay.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(destinationPipe, replay.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI, 0.001f);
                Assert.AreEqual(destinationPosition, replay.PlayerLocomotive.Train.FrontLocation);

                (Simulation recovered, bool incompleteTail) = await CommandLog.RecoverCommandJournalAsync([(journalPath, baselinePath)], 0.125,
                    InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToCutoffAsync(recovered, token).ConfigureAwait(false);
                Assert.IsFalse(incompleteTail);
                Assert.AreEqual(replay.ClockTime, recovered.ClockTime);
                Assert.AreEqual(destinationWeather, ReadWeather(recovered), "The fog change at the exclusive cutoff must not be applied.");
                Assert.AreEqual(destinationBrake, recovered.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(limitationClock, recovered.Log.JournalWeatherLimitationClock);

                if (limitationClock.HasValue)
                {
                    (Simulation beforeLimitation, _) = await CommandLog.RecoverCommandJournalAsync([(journalPath, baselinePath)], live.ClockTime - limitationClock.Value,
                        InitializeAsync, token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToCutoffAsync(beforeLimitation, token).ConfigureAwait(false);
                    Assert.AreEqual(limitationClock.Value, beforeLimitation.ClockTime);
                    Assert.IsNull(beforeLimitation.Log.JournalWeatherLimitationClock);

                    VerifierProcessResult strict = await RunVerifierAsync(ResolveVerifierExecutable(), dataRoot, Environment.CurrentDirectory, journalPath,
                        0.125, recovered.ClockTime, destinationBrake, false, profileName, token).ConfigureAwait(false);
                    Assert.AreEqual(1, strict.ExitCode, strict.StandardOutput);
                    using (JsonDocument result = JsonDocument.Parse(strict.StandardOutput))
                    {
                        JsonElement root = result.RootElement;
                        Assert.AreEqual("mismatch", root.GetProperty("outcome").GetString());
                        Assert.AreEqual(limitationClock.Value, root.GetProperty("weatherLimitationClock").GetDouble());
                        JsonElement mismatches = root.GetProperty("diagnostics").GetProperty("mismatchedFields");
                        Assert.AreEqual(1, mismatches.GetArrayLength());
                        Assert.AreEqual("weatherFidelity", mismatches[0].GetString());
                    }
                }

                async Task<Simulation> ReplayAsync(Guid marker)
                {
                    Simulation simulator = await CommandLog.ReplayCommandJournalToMarkerAsync([(journalPath, baselinePath)], marker,
                        InitializeAsync, token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(simulator, token).ConfigureAwait(false);
                    return simulator;
                }

                async Task<Simulation> InitializeAsync(ProfileSelectionsModel selections, CancellationToken cancellationToken)
                {
                    Simulation fresh = await Simulation.CreateAsync(live.UserSettings, live.RouteModel, cancellationToken).ConfigureAwait(false);
                    fresh.SetExplore(live.PlayerPath, fresh.RouteFolder.ContentFolder.ConsistFile(selections.WagonSetId),
                        selections.StartTime.ToTimeSpan(), selections.Season, selections.Weather);
                    fresh.GamePaused = false;
                    return fresh;
                }

                static (WeatherType Type, float Intensity, float Fog, Vector2 Wind, float WindDirection) ReadWeather(Simulation simulator) =>
                    (simulator.WeatherType, simulator.Weather.PrecipitationIntensity, simulator.Weather.FogVisibilityDistance,
                        simulator.Weather.WindSpeed, simulator.Weather.WindDirection);
            }
            finally
            {
                File.Delete(journalPath);
                File.Delete(baselinePath);
            }
        }
    }
}