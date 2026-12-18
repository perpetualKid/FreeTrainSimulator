using System.IO;

using FreeTrainSimulator.Common;

using Orts.Simulation.Activities;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        /// <summary>Acknowledges the exact live popup event, recording the elapsed wall time for manual replay.</summary>
        public bool AcknowledgeActivity(EventWrapper activityEvent, double pauseDurationSeconds)
        {
            Activity activity = Simulator.ActivityRun;
            if (activityEvent == null || activity?.IsPendingEvent(activityEvent) != true)
                return false;

            ActivityAcknowledgementRequest request = activity.CaptureAcknowledgement(activityEvent, pauseDurationSeconds);
            if (PeriodicCommandJournalAcceptingInputs && commandJournalSelections?.ActivityType == ActivityType.Activity && request?.PayloadValid() == true)
            {
                ObservePeriodicJournalInputBoundary();
                if (PeriodicCommandJournalAcceptingInputs)
                    RecordPeriodicJournalInput(new ActivityAcknowledgementInput { ClockTime = Simulator.ClockTime, Request = request });
            }
            else
            {
                PrepareManualOnlyInput(nameof(AcknowledgeActivity));
            }
            if (!activity.AcknowledgeEvent(activityEvent))
                return false;

            // At the origin clock the viewer may have evaluated a zero-time native step before this input.
            if (!resumedFromSnapshot && Simulator.GameTime > 0 && request?.PayloadValid() == true)
                RecordAppliedReplayEntry(new ReplayEntry<ActivityAcknowledgementRequest>(Simulator.ClockTime, request));
            else
                MarkReplayHistoryUnavailable();
            return true;
        }

        private bool CanReplayJournalActivityAcknowledgement(ActivityAcknowledgementRequest request) => Simulator.ActivityType == ActivityType.Activity && Simulator.ActivityRun?.MatchesPendingAcknowledgement(request) == true;

        private void ApplyJournalActivityAcknowledgement(ActivityAcknowledgementInput input)
        {
            if (!CanReplayJournalActivityAcknowledgement(input.Request) || Simulator.ActivityRun?.AcknowledgeReplayEvent(input.Request) != true)
                throw new InvalidDataException("Journal acknowledgement does not match the pending authored event occurrence.");
        }

        private bool CanReplayAcknowledgeActivity(ActivityAcknowledgementRequest request) =>
            !resumedFromSnapshot && Simulator.ActivityRun?.MatchesPendingAcknowledgement(request) == true;

        private void ApplyReplayActivityAcknowledgement(ActivityAcknowledgementRequest request)
        {
            if (resumedFromSnapshot || Simulator.ActivityRun?.AcknowledgeReplayEvent(request) != true)
                throw new InvalidDataException("Activity acknowledgement replay does not match the pending event occurrence.");
        }
    }
}
