using System;
using System.IO;

using FreeTrainSimulator.Common;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Multiplayer;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private bool journalWeatherBaselineRestored;

        /// <summary>Whether the viewer must present recorded weather without running a live weather producer.</summary>
        public bool JournalWeatherPlaybackActive => journalWeatherBaselineRestored && journalPlayback != null;

        /// <summary>The first unrecorded weather observation encountered in this reconstruction, if any.</summary>
        public double? JournalWeatherLimitationClock { get; private set; }

        private bool ExploreWeatherSupported => Simulator.ActivityType == ActivityType.Explorer && Simulator.ActivityRun == null
            && !Simulator.TimetableMode && string.IsNullOrEmpty(Simulator.UserWeatherFile) && !MultiPlayerManager.IsMultiPlayer();

        /// <summary>Records the effective change accepted by the Explore weather producer, not its request.</summary>
        /// <remarks>Call on the updater, outside a native physics step. Live controls must take over replay first.</remarks>
        public void ApplyExploreWeatherChange(string command, Action applyAcceptedWeather)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(applyAcceptedWeather);
            if (ReplayOwnsInput)
                throw new InvalidOperationException("Live weather changes require replay takeover first.");
            if (!ExploreWeatherSupported)
            {
                MarkReplayHistoryUnavailable(command);
                applyAcceptedWeather();
                return;
            }

            ExploreWeatherState before = ExploreWeatherState.Capture(Simulator);
            try
            {
                applyAcceptedWeather();
            }
            catch
            {
                MarkReplayHistoryUnavailable(command);
                throw;
            }

            RecordExploreWeatherChange(before, command);
        }

        /// <summary>Observes the weather producer after the native update; native replay owns weather instead.</summary>
        public void UpdateLiveExploreWeather(in ElapsedTime elapsedTime, Action<ElapsedTime> updateWeather)
        {
            ArgumentNullException.ThrowIfNull(updateWeather);
            if (JournalWeatherPlaybackActive)
                return;
            if (!ExploreWeatherSupported || ReplayOwnsInput)
            {
                updateWeather(elapsedTime);
                return;
            }

            ExploreWeatherState before = ExploreWeatherState.Capture(Simulator);
            try
            {
                updateWeather(elapsedTime);
            }
            catch
            {
                MarkReplayHistoryUnavailable(nameof(UpdateLiveExploreWeather));
                throw;
            }

            RecordExploreWeatherChange(before, null);
        }

        // World.Update runs after physics. Stage its final accepted values at the current clock so they
        // become visible to the next native step and to any marker captured before that step.
        private void RecordExploreWeatherChange(ExploreWeatherState before, string command)
        {
            if (!ExploreWeatherSupported || ReplayOwnsInput)
                return;

            before = before.NormalizePresentation();
            ExploreWeatherState accepted = ExploreWeatherState.Capture(Simulator).NormalizePresentation();
            if (before == accepted)
                return;

            if (command != null || !accepted.Valid())
                MarkManualHistoryIncomplete();
            brakeJournalRecording?.Invalidate("The brake-only recorder cannot capture weather changes.");
            if (!PeriodicCommandJournalAcceptingInputs)
                return;

            ObservePeriodicJournalInputBoundary();
            if (!PeriodicCommandJournalAcceptingInputs)
                return;

            if (commandJournalSelections?.ActivityType != ActivityType.Explorer || !accepted.ObservedValuesAreFinite())
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.InvalidInput, command ?? nameof(ExploreWeatherInput));
            else if (accepted.Valid())
                RecordPeriodicJournalInput(new ExploreWeatherInput { ClockTime = Simulator.ClockTime, Weather = accepted });
            else if (command != null)
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.InvalidInput, command);
            else if (before.Valid())
                RecordPeriodicJournalInput(new JournalWeatherLimitation { ClockTime = Simulator.ClockTime });
        }

        private void ApplyRecordedExploreWeather(ExploreWeatherInput weather)
        {
            if (!JournalWeatherPlaybackActive || recordedJournalPlayback == null || !ExploreWeatherSupported || !weather.PayloadValid())
                throw new InvalidDataException("Recorded weather requires a valid plain Explore weather baseline and observation.");

            _ = journalPlayback.ResolveController(Simulator);
            weather.Weather.Apply(Simulator);
        }

        private void ApplyRecordedWeatherLimitation(JournalWeatherLimitation limitation)
        {
            if (!JournalWeatherPlaybackActive || recordedJournalPlayback == null || !ExploreWeatherSupported || !limitation.PayloadValid())
                throw new InvalidDataException("A recorded weather limitation requires a valid plain Explore weather baseline.");

            _ = journalPlayback.ResolveController(Simulator);
            JournalWeatherLimitationClock ??= limitation.ClockTime;
        }
    }
}