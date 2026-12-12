using System;

using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    /// <summary>Identity and brake observation of the journal boundary in a native recovery snapshot.</summary>
    [MemoryPackable]
    internal sealed partial class ReplayJournalCheckpoint
    {
        /// <summary>Gets the identity of the journal session.</summary>
        public Guid SessionId { get; }
        /// <summary>Gets the identity of the session's initial baseline.</summary>
        public Guid BaselineId { get; }
        /// <summary>Gets the committed batch number, including when several commits share a clock.</summary>
        public long BatchNumber { get; }
        /// <summary>Gets the clock at the committed boundary.</summary>
        public double ClockTime { get; }

        /// <summary>Gets the passive brake capture at the committed boundary.</summary>
        public TrainBrakeCaptureState Brake { get; }

        public ReplayJournalCheckpoint(Guid sessionId, Guid baselineId, long batchNumber, double clockTime, TrainBrakeCaptureState brake)
        {
            if (sessionId == Guid.Empty || baselineId == Guid.Empty || batchNumber <= 0 || !double.IsFinite(clockTime) || brake?.Started == null || brake.Current.Motion.Direction == 0 || brake.Current.Header.CaptureClock != clockTime)
                throw new ArgumentException("Invalid active journal checkpoint.");
            SessionId = sessionId;
            BaselineId = baselineId;
            BatchNumber = batchNumber;
            ClockTime = clockTime;
            Brake = brake;
        }

        internal bool MatchesBrake(TrainBrakeCaptureState capture) => capture != null && capture.Started != null && capture.Current.Motion.Direction != 0
            && MatchesObservation(Brake.Started, capture.Started) && MatchesObservation(Brake.Current, capture.Current);

        private static bool MatchesObservation(TrainBrakeInteractionObservation expected, TrainBrakeInteractionObservation actual)
        {
            ContinuousInteractionHeader expectedHeader = expected.Header;
            ContinuousInteractionHeader actualHeader = actual.Header;
            TrainBrakeMotionState expectedMotion = expected.Motion;
            TrainBrakeMotionState actualMotion = actual.Motion;
            return expectedHeader.InteractionId == actualHeader.InteractionId && expectedHeader.StartClock == actualHeader.StartClock
                && expectedHeader.CaptureClock == actualHeader.CaptureClock && expectedHeader.ReplayOrigin == actualHeader.ReplayOrigin
                && expectedMotion.CurrentValue == actualMotion.CurrentValue && expectedMotion.IntermediateValue == actualMotion.IntermediateValue
                && expectedMotion.NotchIndex == actualMotion.NotchIndex && expectedMotion.Direction == actualMotion.Direction
                && expectedMotion.Target == actualMotion.Target && expectedMotion.ToZero == actualMotion.ToZero;
        }
    }
}