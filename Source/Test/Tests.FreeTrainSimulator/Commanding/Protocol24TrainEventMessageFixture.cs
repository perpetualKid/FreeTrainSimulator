using FreeTrainSimulator.Common;

using MemoryPack;

namespace Tests.FreeTrainSimulator.Commanding
{
    [MemoryPackable]
    internal sealed partial class Protocol24TrainEventMessageFixture
    {
        /// <summary>Gets the base-message user member, serialized before derived members.</summary>
        public string User { get; init; }

        /// <summary>Gets the native train event.</summary>
        public TrainEvent TrainEvent { get; init; }

        /// <summary>Gets the car selector.</summary>
        public int CarIndex { get; init; }

        public Protocol24TrainEventMessageFixture(string user, TrainEvent trainEvent, int carIndex)
        {
            User = user;
            TrainEvent = trainEvent;
            CarIndex = carIndex;
        }
    }
}