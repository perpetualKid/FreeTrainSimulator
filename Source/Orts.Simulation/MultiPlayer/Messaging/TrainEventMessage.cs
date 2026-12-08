using System.Diagnostics;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Online.Operations;

using MemoryPack;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Physics;

namespace Orts.Simulation.Multiplayer.Messaging
{
    [MemoryPackable]
    public sealed partial class TrainEventMessage : MultiPlayerMessageContent
    {
        public TrainEvent TrainEvent { get; set; }
        public int CarIndex { get; set; }

        public override void HandleMessage()
        {
            Train train = MultiPlayerManager.FindPlayerTrain(User);
            if (train == null)
                return;

            WiperState wiperState = TrainEvent switch
            {
                TrainEvent.WiperOn => new WiperState(true),
                TrainEvent.WiperOff => new WiperState(false),
                _ => null,
            };

            if (CarIndex > -1)
            {
                if (CarIndex < train.Cars.Count)
                {
                    if (wiperState != null)
                        WiperStateHandler.ApplyWiperState(train.Cars[CarIndex], wiperState);
                    else
                        train.Cars[CarIndex].SignalEvent(TrainEvent);
                }
                else
                    Trace.TraceError($"Invalid TrainCar Index {CarIndex}");
            }
            else
            {
                if (wiperState != null)
                    WiperStateHandler.ApplyWiperState(train, wiperState);
                else
                    train.SignalEvent(TrainEvent);
            }
        }
    }
}
