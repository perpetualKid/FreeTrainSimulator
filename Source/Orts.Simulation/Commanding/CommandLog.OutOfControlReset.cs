using System;
using System.IO;

using FreeTrainSimulator.Common;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        public void RequestOutOfControlReset(Action beforeChange)
        {
            ArgumentNullException.ThrowIfNull(beforeChange);
            MSTSLocomotive player = Simulator.PlayerLocomotive;
            Train train = player?.Train;
            if (train?.ValidateOutOfControlReset() != true)
                return;

            beforeChange();
            if (!ReferenceEquals(Simulator.PlayerLocomotive, player) || !ReferenceEquals(player.Train, train)
                || !train.ValidateOutOfControlReset())
                return;

            PrepareManualOnlyInput(nameof(RequestOutOfControlReset));
            OutOfControlResetRequest request = new OutOfControlResetRequest()
            {
                TrainNumber = train.Number,
                LeadIndex = train.LeadLocomotiveIndex,
                LeadCarId = player.CarID,
                LeadStockPath = GetReplayStockPath(player),
                Reason = train.OutOfControlReason,
                ModeBeforeIncident = train.ModeBeforeOutOfControl,
                IncidentAssetIndex = train.OutOfControlAssetIndex,
            };

            double clockTime = Simulator.ClockTime;
            bool canRecord = !resumedFromSnapshot && ReferenceEquals(train, Simulator.OriginalPlayerTrain)
                && ReferenceEquals(train.LeadLocomotive, player) && request.IsValid();
            ApplyOutOfControlReset(train);
            if (!canRecord)
                MarkReplayHistoryUnavailable();
            else
                RecordAppliedReplayEntry(new ReplayEntry<OutOfControlResetRequest>(clockTime, request));
        }

        private void ApplyReplayOutOfControlReset(OutOfControlResetRequest request)
        {
            MSTSLocomotive player = Simulator.PlayerLocomotive;
            Train train = player?.Train;
            if (request?.IsValid() != true || train == null || !ReferenceEquals(train, Simulator.OriginalPlayerTrain)
                || !ReferenceEquals(train.LeadLocomotive, player)
                || train.Number != request.TrainNumber || train.LeadLocomotiveIndex != request.LeadIndex
                || !string.Equals(player.CarID, request.LeadCarId, StringComparison.Ordinal)
                || !string.Equals(GetReplayStockPath(player), request.LeadStockPath, StringComparison.Ordinal)
                || train.OutOfControlReason != request.Reason || train.ModeBeforeOutOfControl != request.ModeBeforeIncident
                || train.OutOfControlAssetIndex != request.IncidentAssetIndex
                || !train.ValidateOutOfControlReset())
                throw new InvalidDataException("Out-of-control reset replay does not match the recorded player train and incident.");

            ApplyOutOfControlReset(train);
        }

        private static void ApplyOutOfControlReset(Train train)
        {
            train.ResetOutOfControlMode();
            train.SignalEvent(TCSEvent.ManualResetOutOfControlMode);
        }
    }
}