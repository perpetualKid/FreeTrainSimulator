using System;

using MemoryPack;

namespace FreeTrainSimulator.Models.Imported.State
{
    /// <summary>Lifecycle phase of a passive continuous-control observation.</summary>
    public enum ContinuousInteractionPhase
    {
        Inactive = 0,
        Started = 1,
        Progress = 2,
        Completed = 3,
    }

    /// <summary>Why a captured interaction ended; replacement need not mean native movement stopped.</summary>
    public enum ContinuousInteractionEndReason
    {
        None = 0,
        Stopped = 1,
        TargetReached = 2,
        Replaced = 3,
        ReplayTakeover = 4,
    }

    /// <summary>Observation metadata, separate from concrete controller state and future journal framing.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class ContinuousInteractionHeader
    {
        /// <summary>Gets the interaction identity; empty only for an inactive observation.</summary>
        public Guid InteractionId { get; init; }
        /// <summary>Gets the original start clock, independently of later native command timestamps.</summary>
        public double StartClock { get; init; }
        /// <summary>Gets the clock at which this observation was captured.</summary>
        public double CaptureClock { get; init; }
        /// <summary>Gets the observed lifecycle phase.</summary>
        public ContinuousInteractionPhase Phase { get; init; }
        /// <summary>Gets whether the interaction started under replay or its restored hold was adopted for replay.</summary>
        public bool ReplayOrigin { get; init; }
        /// <summary>Gets the completion reason, or None for non-terminal observations.</summary>
        public ContinuousInteractionEndReason EndReason { get; init; }

        /// <summary>Creates passive metadata; clocks are observations and may change under live clock controls.</summary>
        public ContinuousInteractionHeader(Guid interactionId, double startClock, double captureClock, ContinuousInteractionPhase phase, bool replayOrigin, ContinuousInteractionEndReason endReason)
        {
            if (!double.IsFinite(startClock) || !double.IsFinite(captureClock))
                throw new ArgumentOutOfRangeException(nameof(captureClock));
            
            if (!Enum.IsDefined(phase) || !Enum.IsDefined(endReason))
                throw new ArgumentOutOfRangeException(nameof(phase));
            
            if ((phase == ContinuousInteractionPhase.Inactive) != (interactionId == Guid.Empty))
                throw new ArgumentException("Interaction identity and phase do not match.", nameof(interactionId));
            
            if ((phase == ContinuousInteractionPhase.Completed) != (endReason != ContinuousInteractionEndReason.None))
                throw new ArgumentException("Completion phase and reason do not match.", nameof(endReason));
            
            InteractionId = interactionId;
            StartClock = startClock;
            CaptureClock = captureClock;
            Phase = phase;
            ReplayOrigin = replayOrigin;
            EndReason = endReason;
        }
    }

    /// <summary>Concrete built-in brake-handle state, not a command or a complete brake-physics snapshot.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class TrainBrakeMotionState
    {
        /// <summary>Gets the effective notch/controller value.</summary>
        public float CurrentValue { get; init; }
        /// <summary>Gets the intermediate value, which can differ from the effective notch.</summary>
        public float IntermediateValue { get; init; }
        /// <summary>Gets the native notch index, or -1 when there are no notches.</summary>
        public int NotchIndex { get; init; }
        /// <summary>Gets native movement: -1 decreasing, 0 stopped, or 1 increasing.</summary>
        public float Direction { get; init; }
        /// <summary>Gets the native target; finite out-of-range targets retain their existing semantics.</summary>
        public float? Target { get; init; }
        /// <summary>Gets whether the movement uses the special decrease-to-zero behavior.</summary>
        public bool ToZero { get; init; }

        /// <summary>Creates passive handle-state data without moving or updating a controller.</summary>
        public TrainBrakeMotionState(float currentValue, float intermediateValue, int notchIndex, float direction, float? target, bool toZero)
        {
            if (!float.IsFinite(currentValue) || !float.IsFinite(intermediateValue)
                || (target.HasValue && !float.IsFinite(target.Value)))
                throw new ArgumentOutOfRangeException(nameof(currentValue));
            if (direction is not -1 and not 0 and not 1 || notchIndex < -1)
                throw new ArgumentOutOfRangeException(nameof(direction));
            CurrentValue = currentValue;
            IntermediateValue = intermediateValue;
            NotchIndex = notchIndex;
            Direction = direction;
            Target = target;
            ToZero = toZero;
        }
    }

    /// <summary>A passive observation combining metadata and a concrete handle-state payload.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class TrainBrakeInteractionObservation
    {
        /// <summary>Gets the observation metadata.</summary>
        public ContinuousInteractionHeader Header { get; init; }
        /// <summary>Gets the concrete controller state.</summary>
        public TrainBrakeMotionState Motion { get; init; }

        /// <summary>Creates an observation without executing, recording, or publishing an input.</summary>
        public TrainBrakeInteractionObservation(ContinuousInteractionHeader header, TrainBrakeMotionState motion)
        {
            ArgumentNullException.ThrowIfNull(header);
            ArgumentNullException.ThrowIfNull(motion);
            Header = header;
            Motion = motion;
        }
    }

    /// <summary>Bounded checkpoint capture: one start, one current observation, and one latest completion.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class TrainBrakeCaptureState
    {
        /// <summary>Gets the active interaction's immutable start, or null when inactive.</summary>
        public TrainBrakeInteractionObservation Started { get; init; }
        /// <summary>Gets the checkpoint's current progress or inactive state.</summary>
        public TrainBrakeInteractionObservation Current { get; init; }
        /// <summary>Gets the latest terminal observation, not an accumulated history.</summary>
        public TrainBrakeInteractionObservation Completed { get; init; }

        /// <summary>Creates a bounded capture with no executable projection.</summary>
        public TrainBrakeCaptureState(TrainBrakeInteractionObservation started, TrainBrakeInteractionObservation current, TrainBrakeInteractionObservation completed)
        {
            Validate(started, current, completed);
            Started = started;
            Current = current;
            Completed = completed;
        }

        /// <summary>Checks checkpoint consistency independently of the locomotive receiving it.</summary>
        public void Validate() => Validate(Started, Current, Completed);

        private static void Validate(TrainBrakeInteractionObservation started, TrainBrakeInteractionObservation current, TrainBrakeInteractionObservation completed)
        {
            ArgumentNullException.ThrowIfNull(current);
            if (started != null && (started.Header.Phase != ContinuousInteractionPhase.Started
                || current.Header.Phase != ContinuousInteractionPhase.Progress
                || started.Header.InteractionId != current.Header.InteractionId
                || started.Header.StartClock != current.Header.StartClock
                || started.Header.ReplayOrigin != current.Header.ReplayOrigin))
                throw new ArgumentException("Start and progress observations do not match.", nameof(started));
            if (started == null && current.Header.Phase != ContinuousInteractionPhase.Inactive)
                throw new ArgumentException("An active observation requires its start.", nameof(current));
            if (started == null && current.Motion.Direction != 0)
                throw new ArgumentException("Inactive capture cannot contain active motion.", nameof(current));
            if (completed != null && completed.Header.Phase != ContinuousInteractionPhase.Completed)
                throw new ArgumentException("The terminal observation is not completed.", nameof(completed));
        }
    }
}