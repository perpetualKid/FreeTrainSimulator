namespace Orts.Simulation.Commanding.Logging
{
    /// <summary>How recorded wall-clock pauses are handled without advancing simulated time.</summary>
    public enum ReplayWaitMode
    {
        RealTime,
        Accelerated,
    }

    /// <summary>The current scheduler state, independent of native activity pause ownership.</summary>
    public enum ReplayPlaybackState
    {
        Inactive,
        Running,
        Waiting,
        Suspended,
        Cutoff,
        Complete,
        Failed,
        Blocked,
    }

    internal enum CommandJournalStopReason
    {
        Clean,
        UnsupportedCommand,
        ReplayStarted,
        TargetChanged,
        ClockDiscontinuity,
        UnsupportedSimulationState,
        Overflow,
        InvalidInput,
        WriteFailure,
        RetentionLimitReached,
    }

    /// <summary>
    /// User may specify an automatic pause in the replay at a time measured from the end of the replay.
    /// </summary>
    public enum ReplayPauseState
    {
        Before,
        Due,        // Set by CommandLog.Replay(), tested by Viewer.Update()
        During,
        Done
    };

    internal enum JournalBrakeInputKind
    {
        StartIncrease = 1,
        StartDecrease = 2,
        StopIncrease = 3,
        StopDecrease = 4,
        SetValue = 5,
    }

    // The journal frame stores the input kind as a one-byte payload marker.
    internal enum JournalInputKind : byte
    {
        BrakeInput = 1,
        ThrottlePercent = 2,
        ThrottleKey = 3,
        ThrottleToZero = 4,
        ReverserStep = 5,
        EngineBrakeKey = 6,
        DynamicBrakeKey = 7,
    }
}
