using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record JournalSaveMarker : IJournalInput
    {
        /// <summary>Gets the simulation clock at which the marker was recorded.</summary>
        public double ClockTime { get; }
        public Guid CheckpointId { get; }

        public JournalSaveMarker(double clockTime, Guid checkpointId)
        {
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));
            if (checkpointId == Guid.Empty)
                throw new ArgumentException("A save marker requires a checkpoint ID.", nameof(checkpointId));

            ClockTime = clockTime;
            CheckpointId = checkpointId;
        }

        public bool PayloadValid() => true;
    }
}