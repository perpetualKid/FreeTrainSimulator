using FreeTrainSimulator.Common;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class UncoupleInput : JournalInput
    {
        public UncoupleInput(double clockTime) : base(clockTime) { }

        public required UncoupleRequest Request { get; init; }
        public required int DetachedTrainNumber { get; init; }

        public override bool PayloadValid() => Request?.PayloadValid() == true && Request.ControlMode == TrainControlMode.Explorer
            && IsValidDetachedTrainNumber(DetachedTrainNumber) && DetachedTrainNumber != Request.TrainNumber;

        // The next native allocation must also be able to advance the counter.
        internal static bool IsValidDetachedTrainNumber(int number) => number > 0 && number < int.MaxValue - 1;
    }
}