using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding.Logging
{
    public partial class CommandLog
    {
        private bool resumedFromSnapshot;

        /// <summary>Prevents extending histories that require uninterrupted playback across an ordinary Resume.</summary>
        public void NoteSnapshotResume()
        {
            resumedFromSnapshot = true;
            if (CommandList.Any(entry => entry is ReplayEntry<OutOfControlResetRequest> or ReplayEntry<ReverserRequest> or ReplayEntry<JunctionSwitchRequest>
                or ReplayEntry<DistributedPowerRequest> or ReplayEntry<CarOperationRequest> or ReplayEntry<EndOfTrainControlRequest>))
                MarkReplayHistoryUnavailable();
        }

        public void ChangeDistributedPower(DistributedPowerAction action)
        {
            Train train = ResolveCabSwitchTarget().Train ?? throw new InvalidOperationException("Distributed power requires a player train.");
            PrepareManualOnlyInput();
            DistributedPowerRequest request = new()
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
        {
            HashSet<string> ids = new(StringComparer.Ordinal);
            using (MemoryStream stream = new())
            {
                using (BinaryWriter writer = new(stream))
                {
                    foreach (TrainCar car in train.Cars)
                    {
                        if (string.IsNullOrWhiteSpace(car.CarID) || !ids.Add(car.CarID) || string.IsNullOrWhiteSpace(car.WagFilePath))
                            return null;

                        writer.Write(car.CarID);
                        writer.Write(GetReplayStockPath(car));
                        writer.Write(car.Flipped);
                        writer.Write((int)car.RemoteControlGroup);
                        writer.Write(car is MSTSLocomotive);
                        if (car is MSTSLocomotive locomotive)
                            writer.Write(locomotive.DistributedPowerUnitId);
                    }

                    return Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0, (int)stream.Length)));
                }
            }
        }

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