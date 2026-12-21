using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private static Task<Simulator> RestoreJournalSegmentBaselineAsync(JournalSegmentBaseline baseline, SimulatorSaveState snapshot,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken) =>
            RestoreJournalSegmentBaselineAsync(baseline, snapshot, initializeSimulator, false, cancellationToken);

        private static async Task<Simulator> RestoreJournalSegmentBaselineAsync(JournalSegmentBaseline baseline, SimulatorSaveState snapshot,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, bool allowActivityTraffic, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Simulator simulator = await initializeSimulator(JournalSegmentBaseline.DetachSelections(baseline.ProfileSelections), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            bool authoredActivity = baseline.ProfileSelections.ActivityType == ActivityType.Activity;
            bool activityRunExpected = baseline.ProfileSelections.ActivityType is ActivityType.Activity or ActivityType.ExploreActivity;
            if (simulator == null || simulator.PlayerLocomotive != null || MultiPlayerManager.IsMultiPlayer() || simulator.TimetableMode || (simulator.ActivityRun != null) != activityRunExpected)
                throw new InvalidOperationException("Startup recovery requires a fresh single-player simulator in the recorded mode.");

            if (!(authoredActivity ? JournalSegmentBaseline.MatchesActivitySelections(simulator, baseline.ProfileSelections) && baseline.AuthoredActivityDigest.AsSpan().SequenceEqual(simulator.AuthoredActivityDigest.AsSpan())
                    && (allowActivityTraffic || simulator.ActivityFile.Activity.Traffic == null) && simulator.ActivityRun.Tasks.Count == 0
                    && JournalSegmentBaseline.ValidAuthoredActivitySnapshot(snapshot.Activity, simulator.ActivityRun.EventList.Count)
                    : JournalSegmentBaseline.MatchesExploreSelections(simulator, baseline.ProfileSelections))
                || !string.Equals(simulator.RouteModel.Hierarchy(), baseline.RouteHierarchy, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The initialized route, path, or authored Activity definition does not match the startup baseline.");
            if (baseline.ExternalVigilance.HasValue && baseline.ExternalVigilance.Value != simulator.Log.CameraAffectsAlerter)
                throw new InvalidDataException("The replay profile's external-vigilance setting does not match the recording.");
            if (activityRunExpected && (simulator.UserSettings.ActivityRandomizationLevel != 0 || simulator.UserSettings.WeatherRandomizationLevel != 0
                || simulator.ActivityRun.WeatherChangesPresent || simulator.ActivityRun.TempSpeedPostItems?.Count > 0))
                throw new InvalidDataException("The replay profile must disable nondeterministic Activity and weather state for journal recovery.");

            simulator.BeforeRestore(baseline.PathName, baseline.InitialLocation);
            await simulator.Restore(snapshot, baseline.GameTime, baseline.OccupationDirections,
                baseline.SignalCheckpoint).ConfigureAwait(false);
            if (baseline.ExploreWeather.HasValue)
            {
                baseline.ExploreWeather.Value.Apply(simulator);
                simulator.Log.journalWeatherBaselineRestored = true;
            }
            cancellationToken.ThrowIfCancellationRequested();
            MSTSLocomotive locomotive = simulator.OriginalPlayerTrain?.LeadLocomotive;
            ScriptedBrakeController controller = locomotive?.TrainBrakeController;

            if (controller == null || !controller.TrainBrakeCaptureSupported || controller.TrainBrakeInteractionActive)
                throw new InvalidDataException("The startup baseline does not contain an idle built-in train brake.");
            if (!MovingTablesReadyForJournalBaseline(simulator))
                throw new InvalidDataException("The startup baseline contains moving-table state that requires the viewer.");
            if (locomotive is MSTSSteamLocomotive && SteamHandleCheckpointIncomplete(locomotive))
                throw new InvalidDataException("The startup baseline does not contain settled steam handles.");
            if (baseline.GameTime.HasValue && !EndOfTrainReadyForJournalBaseline(locomotive.Train))
                throw new InvalidDataException("The startup baseline does not contain a settled, supported end-of-train layout.");
            if (baseline.ExternalVigilance == true && (!locomotive.TrainControlSystem.BuiltInVigilance || locomotive.TrainControlSystem.VigilanceRestoreRejected))
                throw new InvalidDataException("The startup baseline does not match the built-in vigilance monitor.");

            if (baseline.LeadDieselPendingFuelConsumption.HasValue)
            {
                float pending = baseline.LeadDieselPendingFuelConsumption.Value;
                if (locomotive is not MSTSDieselLocomotive diesel || !IsValidJournalPendingFuel(pending))
                    throw new InvalidDataException("The startup baseline does not match a valid pending diesel fuel debit.");
                diesel.RestorePendingFuelConsumption(pending);
            }

            JournalDieselCompanionState companionState = baseline.DieselCompanion;
            MSTSDieselLocomotive companion = companionState == null ? null : FindJournalTransferCompanion(locomotive) ?? FindJournalDistributedPowerRemote(locomotive);
            if (companionState != null)
            {
                if (companion == null || companion.CarID != companionState.CarId || !IsValidJournalPendingFuel(companionState.PendingFuelConsumption)
                    || !IsValidJournalFuelFraction(companion, companionState.FuelFraction)
                    || !baseline.LeadDieselPendingFuelConsumption.HasValue || !baseline.LeadDieselFuelFraction.HasValue
                    || !baseline.LeadDieselRelayPreviousState.HasValue || baseline.LeadDieselRelayClosingTimeRemaining.HasValue)
                    throw new InvalidDataException("The startup baseline does not match the recorded companion diesel.");
                companion.RestorePendingFuelConsumption(companionState.PendingFuelConsumption);
                companion.FuelController.SetValue(companionState.FuelFraction);
                GetJournalTransferRelay(companion).RestoreJournalTiming(companionState.PreviousRelayState, null);
            }

            if (baseline.LeadDieselRelayPreviousState.HasValue || baseline.LeadDieselRelayClosingTimeRemaining.HasValue)
            {
                ScriptedTractionCutOffRelay relay = companion == null ? GetJournalDieselRelay(locomotive) : GetJournalTransferRelay((MSTSDieselLocomotive)locomotive);
                if (relay == null || !baseline.LeadDieselRelayPreviousState.HasValue || !baseline.GameTime.HasValue)
                    throw new InvalidDataException("The startup baseline does not match the built-in diesel relay.");
                relay.RestoreJournalTiming(baseline.LeadDieselRelayPreviousState.Value, baseline.LeadDieselRelayClosingTimeRemaining);
            }

            if (baseline.LeadDieselFuelFraction.HasValue)
            {
                float fraction = baseline.LeadDieselFuelFraction.Value;
                if (locomotive is not MSTSDieselLocomotive diesel || !IsValidJournalFuelFraction(diesel, fraction))
                    throw new InvalidDataException("The startup baseline does not contain a valid normalized diesel fuel value.");
                diesel.FuelController.SetValue(fraction);
            }

            if (companion != null && FindJournalDistributedPowerRemote(locomotive) != null
                && !DistributedPowerReadyForJournalBaseline((MSTSDieselLocomotive)locomotive, companion))
                throw new InvalidDataException("The startup baseline does not contain settled distributed-power equipment.");

            if (baseline.EngineBrakeMotion != null)
            {
                ScriptedBrakeController engineBrake = locomotive.EngineBrakeController;
                if (engineBrake?.BuiltInEngineBrake != true || baseline.EngineBrakeMotion.Direction != 0)
                    throw new InvalidDataException("The startup baseline does not match an idle built-in independent brake.");
                try
                {
                    engineBrake.RestoreJournalEngineBrakeMotion(baseline.EngineBrakeMotion);
                }
                catch (ArgumentException error)
                {
                    throw new InvalidDataException("The startup baseline independent brake motion does not match the restored controller.", error);
                }
            }

            simulator.PlayerLocomotive = locomotive;
            simulator.Log.MarkReplayHistoryUnavailable();
            simulator.InitializeDrivingSession(baseline.ProfileSelections, baseline.DrivingSession);
            return simulator;
        }
    }
}