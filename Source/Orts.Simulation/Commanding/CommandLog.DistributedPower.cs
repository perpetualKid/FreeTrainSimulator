using System;
using System.IO;
using System.Linq;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private bool resumedFromSnapshot;

        /// <summary>Prevents extending histories that require uninterrupted playback across an ordinary Resume.</summary>
        public void NoteSnapshotResume()
        {
            resumedFromSnapshot = true;
            if (ReplayHistory.Any(entry => entry is ReplayEntry<OutOfControlResetRequest> or ReplayEntry<ReverserRequest> or ReplayEntry<JunctionSwitchRequest>
                or ReplayEntry<MovingTableReplayRequest> or ReplayEntry<RefillRequest>
                or ReplayEntry<ActivityAcknowledgementRequest> or ReplayEntry<CabChangeRequest> or ReplayEntry<UncoupleRequest> or ReplayEntry<EndOfTrainMountRequest>
                or ReplayEntry<DistributedPowerRequest> or ReplayEntry<CarOperationRequest> or ReplayEntry<EndOfTrainControlRequest>))
                MarkReplayHistoryUnavailable();
        }

        public void ChangeDistributedPower(DistributedPowerAction action)
        {
            Train train = ResolveCabSwitchTarget().Train ?? throw new InvalidOperationException("Distributed power requires a player train.");
            PrepareManualOnlyInput(nameof(ChangeDistributedPower));
            DistributedPowerRequest request = new DistributedPowerRequest()
            {
                Action = action,
                TrainNumber = train.Number,
                LeadIndex = train.LeadLocomotiveIndex,
                ConsistFingerprint = GetDistributedPowerConsistFingerprint(train),
            };
            if (resumedFromSnapshot || !request.IsValid() || !ReferenceEquals(train.LeadLocomotive, Simulator.PlayerLocomotive))
                MarkReplayHistoryUnavailable();
            else
                RecordAppliedReplayEntry(new ReplayEntry<DistributedPowerRequest>(Simulator.ClockTime, request));
            ApplyDistributedPower(train, action);
        }

        private void ApplyReplayDistributedPower(DistributedPowerRequest request)
        {
            MSTSLocomotive player = Simulator.PlayerLocomotive;
            Train train = player?.Train;
            if (request?.IsValid() != true || train == null || !ReferenceEquals(train.LeadLocomotive, player)
                || train.Number != request.TrainNumber || train.LeadLocomotiveIndex != request.LeadIndex
                || !string.Equals(request.ConsistFingerprint, GetDistributedPowerConsistFingerprint(train), StringComparison.Ordinal))
                throw new InvalidDataException("Distributed-power replay does not match the recorded player consist and lead locomotive.");

            ApplyDistributedPower(train, request.Action);
        }

        // TODO: Revisit this fingerprint when reviewing the trainset/consist format and model.
        // If the model provides stable vehicle identities, use them for targeting while still
        // checking the pre-action distributed-power group layout for relative commands.
        private string GetDistributedPowerConsistFingerprint(Train train)
            => train.GetConsistFingerprint(GetReplayStockPath, requireCarOwnership: false, static (writer, car) =>
            {
                writer.Write((int)car.RemoteControlGroup);
                writer.Write(car is MSTSLocomotive);
                if (car is MSTSLocomotive locomotive)
                    writer.Write(locomotive.DistributedPowerUnitId);
            });

        private static void ApplyDistributedPower(Train train, DistributedPowerAction action)
        {
            switch (action)
            {
                case DistributedPowerAction.MoveToFront: train.DistributedPowerMoveToFront(); break;
                case DistributedPowerAction.MoveToBack: train.DistributedPowerMoveToBack(); break;
                case DistributedPowerAction.Idle: train.DistributedPowerIdle(); break;
                case DistributedPowerAction.Traction: train.DistributedPowerTraction(); break;
                case DistributedPowerAction.DynamicBrake: train.DistributedPowerDynamicBrake(); break;
                case DistributedPowerAction.Increase: train.DistributedPowerIncrease(); break;
                case DistributedPowerAction.Decrease: train.DistributedPowerDecrease(); break;
                default: throw new ArgumentOutOfRangeException(nameof(action));
            }
        }
    }
}