using System;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ReverserStepInput : IReplayJournalInput
    {
        /// <summary>Gets the simulation clock of the accepted step.</summary>
        public double ClockTime { get; }

        /// <summary>Gets the direction selected by the step.</summary>
        public MidpointDirection Direction { get; }

        public ReverserStepInput(double clockTime, MidpointDirection direction)
        {
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));
            if (direction is not (MidpointDirection.Reverse or MidpointDirection.N or MidpointDirection.Forward))
                throw new ArgumentOutOfRangeException(nameof(direction));

            ClockTime = clockTime;
            Direction = direction;
        }
    }
}