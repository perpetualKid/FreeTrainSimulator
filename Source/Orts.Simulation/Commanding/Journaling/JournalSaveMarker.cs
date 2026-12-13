using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalSaveMarker : JournalInput
    {
        public Guid CheckpointId { get; }

        public JournalSaveMarker(double clockTime, Guid checkpointId) : base(clockTime)
        {
            if (checkpointId == Guid.Empty)
                throw new ArgumentException("A save marker requires a checkpoint ID.", nameof(checkpointId));
            CheckpointId = checkpointId;
        }
    }
}