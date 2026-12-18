// COPYRIGHT 2010, 2011, 2012, 2013 by the Open Rails project.
// 
// This file is part of Open Rails.
// 
// Open Rails is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// 
// Open Rails is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
// 
// You should have received a copy of the GNU General Public License
// along with Open Rails.  If not, see <http://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Api;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Common.Xna;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime;
using FreeTrainSimulator.Runtime.Track;

using Microsoft.Xna.Framework;

using Orts.Formats.Msts.Files;
using Orts.Formats.Msts.Models;
using Orts.Simulation.AIs;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Physics;

using ActivityEvent = Orts.Formats.Msts.Models.ActivityEvent;

namespace Orts.Simulation.Activities
{
    public class ActivityEventArgs : EventArgs
    {
        public EventWrapper TriggeredEvent { get; }

        internal ActivityEventArgs(EventWrapper triggeredEvent)
        {
            TriggeredEvent = triggeredEvent;
        }
    }

    public class Activity : ISaveStateApi<ActivitySaveState>
    {
        private readonly Simulator simulator;
        private bool reloadedActivityEvent;
        private EventWrapper triggeredEvent;
        private EventWrapper completionEvent;
        private EventHandler<ActivityEventArgs> onActivityEventTriggered;

        /// <summary>Whether a native activity event still owns the simulator pause.</summary>
        public bool PendingEvent => triggeredEvent != null;

        // Generated wrappers are not reconstructed by the native Activity snapshot.
        internal bool AuthoredJournalStateRestorable => !EventList.Exists(static item => item is EventCategorySystemWrapper);

        /// <summary>Tests the identity of the actual pending event without acknowledging it.</summary>
        public bool IsPendingEvent(EventWrapper activityEvent) => activityEvent != null && ReferenceEquals(triggeredEvent, activityEvent);

        internal ActivityAcknowledgementRequest CaptureAcknowledgement(EventWrapper activityEvent, double pauseDurationSeconds)
        {
            // Runtime-generated system messages do not have a stable authored event identity.
            if (!IsPendingEvent(activityEvent) || activityEvent is EventCategorySystemWrapper)
                return null;

            return new ActivityAcknowledgementRequest
            {
                EventIndex = EventList.IndexOf(activityEvent),
                EventId = activityEvent.ActivityEvent.ID,
                TriggerCount = activityEvent.TimesTriggered,
                PauseDurationSeconds = pauseDurationSeconds,
            };
        }

        internal bool MatchesPendingAcknowledgement(ActivityAcknowledgementRequest request) =>
            request?.PayloadValid() == true
            && request.EventIndex.Value < EventList.Count
            && triggeredEvent != null && triggeredEvent is not EventCategorySystemWrapper
            && ReferenceEquals(triggeredEvent, EventList[request.EventIndex.Value])
            && triggeredEvent.ActivityEvent.ID == request.EventId
            && triggeredEvent.TimesTriggered == request.TriggerCount;

        internal bool AcknowledgeReplayEvent(ActivityAcknowledgementRequest request) =>
            MatchesPendingAcknowledgement(request) && AcknowledgeEvent(triggeredEvent);

        // station stop logging flags - these are saved to resume correct logging after save
        private string stationStopLogFile;   // logfile name
        private bool stationStopLogActive;   // logging is active

        // Passenger tasks
        private double prevTrainSpeed = 1;  // set a start value above stop-limit (0.2) so if the train speed at activity start is below, this will trigger a Station-Stop
        internal int StartTime { get; private set; }    // Clock time in seconds when activity was launched.

#pragma warning disable CA1002 // Do not expose generic lists
        public List<ActivityTask> Tasks { get; } = new List<ActivityTask>();
#pragma warning restore CA1002 // Do not expose generic lists
        public ActivityTask ActivityTask { get; private set; }

        // Freight events
#pragma warning disable CA1002 // Do not expose generic lists
        public List<EventWrapper> EventList { get; } = new List<EventWrapper>();
#pragma warning restore CA1002 // Do not expose generic lists
        public bool Completed { get; private set; }          // true once activity is completed.
        public bool Succeeded { get; internal set; }        // status of completed activity

        public EventWrapper TriggeredActivityEvent { get; set; }        // used for exchange with Sound.cs to trigger activity sounds;

#pragma warning disable CA1002 // Do not expose generic lists
        public List<TempSpeedPostItem> TempSpeedPostItems { get; private set; }
#pragma warning restore CA1002 // Do not expose generic lists

        public bool WeatherChangesPresent { get; private set; } // tested in case of randomized activities to state wheter weather should be randomized

        public event EventHandler<ActivityEventArgs> OnEventTriggered
        {
#pragma warning disable CA1030 // Use events where appropriate
            add
            {
                onActivityEventTriggered += value;
                if (null != triggeredEvent)
                    value?.Invoke(this, new ActivityEventArgs(triggeredEvent));
            }
            remove
            {
                onActivityEventTriggered -= value;
            }
#pragma warning restore CA1030 // Use events where appropriate
        }

        public Activity(ActivityFile activityFile, ActivityModel activityModel, Simulator simulator)
        {
            ArgumentNullException.ThrowIfNull(activityFile);
            ArgumentNullException.ThrowIfNull(activityModel, nameof(activityModel));

            this.simulator = simulator;  // Save for future use.
            StartTime = (int)activityModel.StartTime.ToTimeSpan().TotalSeconds;
            PlayerServices sd;
            sd = activityFile.Activity.PlayerServices;
            if (sd != null)
            {
                if (sd.PlayerTraffics.Count > 0)
                {
                    ActivityTask task = null;

                    foreach (ServiceTrafficItem i in sd.PlayerTraffics)
                    {
                        PlatformTrackItem Platform;
                        if (i.PlatformStartID < RuntimeDataResolver.Instance.TrackWorld.TrackDatabase.TrackItems.Length && i.PlatformStartID >= 0 &&
                            RuntimeDataResolver.Instance.TrackWorld.TrackDatabase.TrackItems[i.PlatformStartID] is PlatformTrackItem)
                            Platform = RuntimeDataResolver.Instance.TrackWorld.TrackDatabase.TrackItems[i.PlatformStartID] as PlatformTrackItem;
                        else
                        {
                            Trace.TraceWarning("PlatformStartID {0} is not present in TDB file", i.PlatformStartID);
                            continue;
                        }
                        if (Platform != null)
                        {
                            if (RuntimeDataResolver.Instance.TrackWorld.TrackDatabase.TrackItems[Platform.LinkedPlatformItem] is PlatformTrackItem)
                            {
                                PlatformTrackItem Platform2 = RuntimeDataResolver.Instance.TrackWorld.TrackDatabase.TrackItems[Platform.LinkedPlatformItem] as PlatformTrackItem;
                                Tasks.Add(task = new ActivityTaskPassengerStopAt(task, i.ArrivalTime, i.DepartTime, Platform, Platform2));
                            }
                        }
                    }
                    ActivityTask = Tasks[0];
                }
            }

            // Compile list of freight events, if any, from the parsed ACT file.
            foreach (ActivityEvent activityEvent in activityFile.Activity?.Events ?? Enumerable.Empty<ActivityEvent>())
            {
                if (activityEvent is ActionActivityEvent)
                    EventList.Add(new EventCategoryActionWrapper(activityEvent));
                if (activityEvent is LocationActivityEvent)
                    EventList.Add(new EventCategoryLocationWrapper(activityEvent));
                if (activityEvent is TimeActivityEvent)
                    EventList.Add(new EventCategoryTimeWrapper(activityEvent));
                EventWrapper eventAdded = EventList.Last();
                eventAdded.OriginalActivationLevel = activityEvent.ActivationLevel;
                if (activityEvent.WeatherChange != null || activityEvent.Outcomes.WeatherChange != null)
                    WeatherChangesPresent = true;
            }

            stationStopLogActive = false;
            stationStopLogFile = null;
        }

        public ActivityTask Last => Tasks.Count == 0 ? null : Tasks[^1];

        public bool IsFinished => Tasks.Count != 0 && Last.IsCompleted != null;

        public void Update()
        {
            if (!Completed && triggeredEvent == null)
            {
                foreach (EventWrapper item in EventList)
                {
                    if (item?.ActivityEvent.ActivationLevel > 0 && (item.TimesTriggered < 1 || item.ActivityEvent.Reversible))
                    {
                        if (item.Triggered(this))
                        {
                            if (item.Enabled)
                            {
                                item.TimesTriggered += 1;
                                if (item.CompletesActivity(this))
                                {
                                    Completed = true;
                                    completionEvent = item;
                                }
                                PresentEvent(item);
                                break;
                            }
                        }
                        else
                        {
                            if (item.ActivityEvent.Reversible)
                                // Reversible event is no longer triggered, so can re-enable it.
                                item.Enabled = true;
                        }
                    }
                }
            }
            else if (reloadedActivityEvent && triggeredEvent != null) //should happen first time only
            {
                reloadedActivityEvent = false;
                PresentEvent(triggeredEvent);
            }
            else if (completionEvent != null && triggeredEvent == null)
            {
                EventWrapper message = new EventCategorySystemWrapper(completionEvent.ActivityEvent.Name, Simulator.Catalog.GetString($"This activity has ended {(Succeeded ? Simulator.Catalog.GetString("successfully") : Simulator.Catalog.GetString("without success"))}.\nFor a detailed evaluation, see the Help Window (F1)."));
                completionEvent = null;
                EventList.Add(message);
                PresentEvent(message);
            }

            // Update passenger tasks
            if (ActivityTask == null)
                return;

            ActivityTask.NotifyEvent(ActivityEventType.Timer);
            if (ActivityTask.IsCompleted != null)    // Surely this doesn't test for: 
                ActivityTask = ActivityTask.NextTask;

            if (simulator.OriginalPlayerTrain.TrainType == TrainType.Player || simulator.OriginalPlayerTrain.TrainType == TrainType.AiPlayerDriven)
            {
                if (Math.Abs(simulator.OriginalPlayerTrain.SpeedMpS) < 0.2f)
                {
                    if (prevTrainSpeed >= 0.2f)
                    {
                        prevTrainSpeed = 0;
                        ActivityTask.NotifyEvent(ActivityEventType.TrainStop);
                        if (ActivityTask.IsCompleted != null)
                            ActivityTask = ActivityTask.NextTask;
                    }
                }
                else
                {
                    if (prevTrainSpeed < 0.2f && Math.Abs(simulator.OriginalPlayerTrain.SpeedMpS) >= 0.2f)
                    {
                        prevTrainSpeed = Math.Abs(simulator.OriginalPlayerTrain.SpeedMpS);
                        ActivityTask.NotifyEvent(ActivityEventType.TrainStart);
                        if (ActivityTask.IsCompleted != null)
                            ActivityTask = ActivityTask.NextTask;
                    }
                }
            }
            else
            {
                if (Math.Abs(simulator.OriginalPlayerTrain.SpeedMpS) <= Simulator.MaxStoppedMpS)
                {
                    if (prevTrainSpeed != 0)
                    {
                        prevTrainSpeed = 0;
                        ActivityTask.NotifyEvent(ActivityEventType.TrainStop);
                        if (ActivityTask.IsCompleted != null)
                            ActivityTask = ActivityTask.NextTask;
                    }
                }
                else
                {
                    if (Math.Abs(simulator.OriginalPlayerTrain.SpeedMpS) > 0.2f)
                    {
                        prevTrainSpeed = Math.Abs(simulator.OriginalPlayerTrain.SpeedMpS);
                        ActivityTask.NotifyEvent(ActivityEventType.TrainStart);
                        if (ActivityTask.IsCompleted != null)
                            ActivityTask = ActivityTask.NextTask;
                    }
                }
            }
        }

        private void PresentEvent(EventWrapper activityEvent)
        {
            if (!string.IsNullOrEmpty(activityEvent.ActivityEvent.Outcomes?.DisplayMessage))
            {
                triggeredEvent = activityEvent;
                simulator.GamePaused = true;
            }
            onActivityEventTriggered?.Invoke(this, new ActivityEventArgs(activityEvent));
        }

        public bool AcknowledgeEvent(EventWrapper activityEvent)
        {
            if (!IsPendingEvent(activityEvent))
                return false;

            triggeredEvent = null;
            simulator.GamePaused = simulator.Log?.ManuallySuspended == true || simulator.Log?.ReplayCutoff == true;
            return true;
        }

        public void SendActivityMessage(string header, string text)
        {
            EventList.Add(new EventCategorySystemWrapper(header, text));
        }

        public async ValueTask<ActivitySaveState> Snapshot()
        {
            return new ActivitySaveState()
            {
                Tasks = new Collection<ActivityTaskSaveState>(await Task.WhenAll(Tasks.Select(async task => await task.Snapshot().ConfigureAwait(false))).ConfigureAwait(false)),
                CurrentTask = Tasks.IndexOf(ActivityTask),
                PreviousTrainSpeed = prevTrainSpeed,
                // Save freight activity
                Completed = Completed,
                Succeeded = Succeeded,
                StartTime = StartTime,
                Events = new Collection<ActivityEventSaveState>(await Task.WhenAll(EventList.Select(async activityEvent => await activityEvent.Snapshot().ConfigureAwait(false))).ConfigureAwait(false)),
                TriggeredEvent = EventList.IndexOf(triggeredEvent),
                LogStationStops = stationStopLogActive,
                StationStopFile = stationStopLogFile,
                DeferredCompletionEvent = completionEvent == null ? null : EventList.IndexOf(completionEvent),
            };
        }

        public async ValueTask Restore(ActivitySaveState saveState)
        {
            ArgumentNullException.ThrowIfNull(saveState, nameof(saveState));

            Tasks.Clear();
            Tasks.AddRange(await Task.WhenAll(saveState.Tasks.Select(async task =>
            {
                ActivityTaskPassengerStopAt activityTask = new ActivityTaskPassengerStopAt();
                await activityTask.Restore(task).ConfigureAwait(false);
                return activityTask;
            })).ConfigureAwait(false));
            ActivityTask task = null;
            for (int i = 0; i < Tasks.Count; i++)
            {
                Tasks[i].PrevTask = task;
                if (task != null)
                    task.NextTask = Tasks[i];
                task = Tasks[i];
            }
            if (saveState.CurrentTask > -1 && saveState.CurrentTask < Tasks.Count)
                ActivityTask = Tasks[saveState.CurrentTask];
            prevTrainSpeed = saveState.PreviousTrainSpeed;
            // Restore freight activity
            Completed = saveState.Completed;
            Succeeded = saveState.Succeeded;
            StartTime = saveState.StartTime;

            await EventList.RestoreCollectionOnExistingInstances(saveState.Events).ConfigureAwait(false);
            triggeredEvent = saveState.TriggeredEvent >= 0 && saveState.TriggeredEvent < EventList.Count ? EventList[saveState.TriggeredEvent] : null;
            completionEvent = saveState.DeferredCompletionEvent >= 0 && saveState.DeferredCompletionEvent < EventList.Count
                ? EventList[saveState.DeferredCompletionEvent.Value] : null;
            if (triggeredEvent != null)
                simulator.GamePaused = true;
            // restore logging info
            stationStopLogActive = saveState.LogStationStops;
            if (stationStopLogActive)
            {
                stationStopLogFile = saveState.StationStopFile;

                foreach (ActivityTaskPassengerStopAt stopTask in Tasks.OfType<ActivityTaskPassengerStopAt>())
                    stopTask.SetLogStationStop(stationStopLogFile);
            }
            else
                stationStopLogFile = null;
        }

        public void StartStationLogging(string stationLogFile)
        {
            stationStopLogFile = stationLogFile;
            stationStopLogActive = true;

            StringBuilder stringBuild = new StringBuilder();

            char separator = (char)simulator.UserSettings.DataLogSeparator;

            stringBuild.Append("STATION");
            stringBuild.Append(separator);
            stringBuild.Append("BOOKED ARR");
            stringBuild.Append(separator);
            stringBuild.Append("BOOKED DEP");
            stringBuild.Append(separator);
            stringBuild.Append("ACTUAL ARR");
            stringBuild.Append(separator);
            stringBuild.Append("ACTUAL DEP");
            stringBuild.Append(separator);
            stringBuild.Append("DELAY");
            stringBuild.Append(separator);
            stringBuild.Append("STATE");
            stringBuild.Append('\n');
            File.AppendAllText(stationStopLogFile, stringBuild.ToString());

            foreach (ActivityTaskPassengerStopAt stopTask in Tasks.OfType<ActivityTaskPassengerStopAt>())
                stopTask.SetLogStationStop(stationStopLogFile);
        }

        /// <summary>
        /// Create speedpost items for each Temporary Speed Restriction zone.
        /// Items are stored in <see cref="TempSpeedPostItems"/> for later registration
        /// into the signal system via <see cref="SignalEnvironment.AddRuntimeSpeedPosts"/>.
        /// </summary>
        /// <param name="zones">List of speed restriction zones</param>
        internal void AddRestrictZones(RestrictedSpeedZones zones)
        {
            ArgumentNullException.ThrowIfNull(zones);

            if (zones.Count < 1)
                return;

            TempSpeedPostItems = new List<TempSpeedPostItem>();

            const float MaxDistanceOfWarningPost = 2000;

            foreach (RestrictedSpeedZone restrictionZone in zones)
            {
                TempSpeedPostItem startPost = new TempSpeedPostItem(simulator.RouteModel.SpeedRestrictions[SpeedRestrictionType.Temporary], simulator.RouteModel.MetricUnits, restrictionZone.StartPosition, true, WorldPosition.None, false);
                TempSpeedPostItem endPost = new TempSpeedPostItem(simulator.RouteModel.SpeedRestrictions[SpeedRestrictionType.Temporary], simulator.RouteModel.MetricUnits, restrictionZone.EndPosition, false, WorldPosition.None, false);

                // Compute positions on track for start and end posts
                float? endOffset = ComputeSpeedPostPosition(restrictionZone.EndPosition, endPost, out _);
                float? startOffset = ComputeSpeedPostPosition(restrictionZone.StartPosition, startPost, out TrackTraveller traveller);
                float distanceOfWarningPost = 0;

                if (startOffset != null && endOffset != null && startOffset > endOffset)
                {
                    startPost.Flip();
                    endPost.Flip();
                    distanceOfWarningPost = (float)Math.Min(MaxDistanceOfWarningPost, traveller.VectorNodeLength - (double)startOffset);
                }
                else if (startOffset != null && endOffset != null && startOffset <= endOffset)
                    distanceOfWarningPost = (float)Math.Max(-MaxDistanceOfWarningPost, -(double)startOffset);
                TempSpeedPostItem speedWarningPostItem = new TempSpeedPostItem(simulator.RouteModel.SpeedRestrictions[SpeedRestrictionType.Temporary], simulator.RouteModel.MetricUnits, restrictionZone.StartPosition, false, WorldPosition.None, true);
                if (traveller.OnTrack)
                {
                    traveller = traveller.Move(distanceOfWarningPost);
                    SpeedPostPosition(speedWarningPostItem, traveller);
                }
                if (startOffset != null && endOffset != null && startOffset > endOffset)
                    speedWarningPostItem.Flip();
                startPost.ComputeTablePosition();
                TempSpeedPostItems.Add(startPost);
                endPost.ComputeTablePosition();
                TempSpeedPostItems.Add(endPost);
                speedWarningPostItem.ComputeTablePosition();
                TempSpeedPostItems.Add(speedWarningPostItem);
            }
        }

        /// <summary>
        /// Compute position parameters of a speed post item from its world location.
        /// </summary>
        /// <param name="location">World location of the speed post</param>
        /// <param name="speedPost">The speed post item to position</param>
        /// <param name="traveller">The computed traveller at the speed post position</param>
        /// <returns>The offset along the vector node, or null if the location is not on track</returns>
        private static float? ComputeSpeedPostPosition(in WorldLocation location, TempSpeedPostItem speedPost, out TrackTraveller traveller)
        {
            traveller = TrackTraveller.InitializeTraveller(location) ?? default;
            if (traveller.OnTrack)
            {
                float offset = (float)traveller.VectorNodeOffset;
                SpeedPostPosition(speedPost, traveller);
                return offset;
            }
            return null;
        }

        /// <summary>
        /// Determine position parameters of restricted speed Post
        /// </summary>
        /// <param name="restrSpeedPost">The Id of the new restricted speed post to position</param>
        /// <param name="traveller">The traveller to the speedPost position</param>
        /// 
        private static void SpeedPostPosition(TempSpeedPostItem restrSpeedPost, in TrackTraveller traveller)
        {
            restrSpeedPost.Update(traveller.Location.Location.Y, -traveller.Heading + (float)Math.PI / 2, new WorldPosition(traveller.Location.Tile, MatrixExtension.SetTranslation(Matrix.CreateFromYawPitchRoll(-traveller.Heading, 0, 0), traveller.Location.Location.X, traveller.Location.Location.Y, -traveller.Location.Location.Z)));
        }

        internal void AssociateEvents(Train train)
        {
            foreach (EventWrapper eventWrapper in EventList)
                if (eventWrapper is EventCategoryLocationWrapper && !string.IsNullOrEmpty(eventWrapper.ActivityEvent.TrainService) &&
                    eventWrapper.ActivityEvent.TrainService.Equals(train.Name, StringComparison.OrdinalIgnoreCase))
                    if (eventWrapper.ActivityEvent.TrainStartingTime == -1 || (train as AITrain).ServiceDefinition.Time == eventWrapper.ActivityEvent.TrainStartingTime)
                        eventWrapper.Train = train;
        }
    }
}
