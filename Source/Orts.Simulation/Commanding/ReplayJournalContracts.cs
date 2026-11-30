using System;
using System.Collections.Generic;

using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;

namespace Orts.Simulation.Commanding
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

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ReplayJournalHeader
    {
        /// <summary>Gets the earliest application version allowed to read this journal.</summary>
        public string Version { get; }
        /// <summary>Gets the identity of this recording branch.</summary>
        public Guid SessionId { get; }
        /// <summary>Gets the identity of the starting snapshot or initialization context.</summary>
        public Guid BaselineId { get; }
        /// <summary>Gets the simulation clock at the baseline.</summary>
        public double ClockTime { get; }

        public ReplayJournalHeader(string version, Guid sessionId, Guid baselineId, double clockTime)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(version);
            if (sessionId == Guid.Empty || baselineId == Guid.Empty)
                throw new ArgumentException("Journal session and baseline identities must be set.");
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));
            Version = version;
            SessionId = sessionId;
            BaselineId = baselineId;
            ClockTime = clockTime;
        }
    }

    internal enum JournalBrakeInputKind : byte
    {
        StartIncrease = 1,
        StartDecrease = 2,
        StopIncrease = 3,
        StopDecrease = 4,
        SetValue = 5,
    }

    /// <summary>Passive applied input for the built-in train brake identified by the baseline.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalBrakeInput : IReplayEntry
    {
        /// <summary>Gets the simulation clock at which the input was applied.</summary>
        public double ClockTime { get; }
        /// <summary>Gets the original native input, not a completed-hold projection.</summary>
        public JournalBrakeInputKind Kind { get; }
        /// <summary>Gets the optional start target or the required direct value, depending on kind.</summary>
        public float? Value { get; }
        /// <summary>Gets whether a decrease start requested the native decrease-to-zero mode.</summary>
        public bool ToZero { get; }

        public JournalBrakeInput(double clockTime, JournalBrakeInputKind kind, float? value, bool toZero)
        {
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));
            if (!Enum.IsDefined(kind))
                throw new ArgumentOutOfRangeException(nameof(kind));
            if ((value.HasValue && !float.IsFinite(value.Value)) || (kind == JournalBrakeInputKind.SetValue && !value.HasValue)
                || (kind is JournalBrakeInputKind.StopIncrease or JournalBrakeInputKind.StopDecrease && value.HasValue))
                throw new ArgumentException("The journal brake input has an invalid value for its kind.", nameof(value));
            if (toZero && kind != JournalBrakeInputKind.StartDecrease)
                throw new ArgumentException("Decrease-to-zero requires a decrease start.", nameof(toZero));
            ClockTime = clockTime;
            Kind = kind;
            Value = value;
            ToZero = toZero;
        }
    }

    internal sealed class ReplayJournalBatch
    {
        /// <summary>Gets the one-based commit identity within the session.</summary>
        public long Number { get; }
        /// <summary>Gets the one-based sequence of the first input, or of the next input for an empty batch.</summary>
        public long FirstSequence { get; }
        /// <summary>Gets the simulation clock at the end of the committed boundary.</summary>
        public double ClockTime { get; }
        /// <summary>Gets the passive inputs; their sequences are FirstSequence plus their indices.</summary>
        public IReadOnlyList<JournalBrakeInput> Inputs { get; }

        internal ReplayJournalBatch(long number, long firstSequence, double clockTime, JournalBrakeInput[] inputs)
        {
            Number = number;
            FirstSequence = firstSequence;
            ClockTime = clockTime;
            Inputs = Array.AsReadOnly(inputs);
        }
    }

    internal sealed class ReplayJournalScan
    {
        /// <summary>Gets the validated session header.</summary>
        public ReplayJournalHeader Header { get; }
        /// <summary>Gets the byte offset immediately after the validated prefix.</summary>
        public long ValidLength { get; }
        /// <summary>Gets whether the file ended within a final batch.</summary>
        public bool IncompleteTail { get; }

        internal ReplayJournalScan(ReplayJournalHeader header, long validLength, bool incompleteTail)
        {
            Header = header;
            ValidLength = validLength;
            IncompleteTail = incompleteTail;
        }
    }
}