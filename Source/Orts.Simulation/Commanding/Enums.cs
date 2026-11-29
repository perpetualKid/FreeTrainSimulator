using System;
using System.Collections.Generic;
using System.Text;

namespace Orts.Simulation.Commanding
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

}
