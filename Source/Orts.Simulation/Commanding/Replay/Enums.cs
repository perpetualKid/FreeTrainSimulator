namespace Orts.Simulation.Commanding.Replay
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
}