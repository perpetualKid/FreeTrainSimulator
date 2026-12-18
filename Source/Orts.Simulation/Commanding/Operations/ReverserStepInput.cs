using System;

using FreeTrainSimulator.Common;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ReverserStepInput : JournalInput
    {
        /// <summary>Gets the direction selected by the step.</summary>
        public MidpointDirection Direction { get; }

        public override bool PayloadValid() => true;

        public ReverserStepInput(double clockTime, MidpointDirection direction) : base(clockTime)
        {
            if (direction is not (MidpointDirection.Reverse or MidpointDirection.N or MidpointDirection.Forward))
                throw new ArgumentOutOfRangeException(nameof(direction));

            Direction = direction;
        }
    }
}