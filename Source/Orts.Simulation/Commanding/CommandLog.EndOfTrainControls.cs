using System;
using System.IO;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks.SubSystems;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        public void RequestEndOfTrainControl(EndOfTrainControl control, Action beforeChange)
        {
            ArgumentNullException.ThrowIfNull(beforeChange);
            Train train = Simulator.PlayerLocomotive?.Train;
            EndOfTrainDevice device = train?.EndOfTrainDevice;
            if (device?.CanApplyControl(control) != true)
                return;

            beforeChange();
            if (!ReferenceEquals(Simulator.PlayerLocomotive?.Train, train) || !ReferenceEquals(train.EndOfTrainDevice, device)
                || !device.CanApplyControl(control))
                return;

            PrepareManualOnlyInput(nameof(RequestEndOfTrainControl));
            bool? emergencyEnabled = control == EndOfTrainControl.EmergencyBrake ? !device.EOTEmergencyBrakingOn : null;
            double clock = Simulator.ClockTime;
            device.ApplyControl(control, emergencyEnabled);

            // Restoring a snapshot restarts the EOT timers and does not restore its emergency latch.
            if (resumedFromSnapshot || !ReferenceEquals(train, Simulator.OriginalPlayerTrain))
            {
                MarkReplayHistoryUnavailable();
                return;
            }

            EndOfTrainControlRequest request = new EndOfTrainControlRequest()
            {
                Control = control,
                EmergencyEnabled = emergencyEnabled,
                CarIndex = train.Cars.IndexOf(device),
                CarId = device.CarID,
                StockPath = GetEndOfTrainStockPath(device),
                Flipped = device.Flipped,
            };
            if (ReferenceEquals(ResolveEndOfTrainDevice(request), device))
                RecordAppliedReplayEntry(new ReplayEntry<EndOfTrainControlRequest>(clock, request));
            else
                MarkReplayHistoryUnavailable();
        }

        private EndOfTrainDevice ResolveEndOfTrainDevice(EndOfTrainControlRequest request)
        {
            Train train = Simulator.PlayerLocomotive?.Train;
            EndOfTrainDevice device = train?.EndOfTrainDevice;
            if (request?.IsValid() != true || device == null || !ReferenceEquals(train, Simulator.OriginalPlayerTrain)
                || !ReferenceEquals(device.Train, train) || request.CarIndex.Value >= train.Cars.Count
                || !ReferenceEquals(train.Cars[request.CarIndex.Value], device) || device.Flipped != request.Flipped
                || !string.Equals(device.CarID, request.CarId, StringComparison.Ordinal)
                || !string.Equals(GetEndOfTrainStockPath(device), request.StockPath, StringComparison.Ordinal))
                return null;

            return device;
        }

        private string GetEndOfTrainStockPath(EndOfTrainDevice device) => string.IsNullOrWhiteSpace(device.WagFilePath) ? null
            : Path.GetRelativePath(Simulator.RouteFolder.ContentFolder.EndOfTrainDevicesFolder, device.WagFilePath).Replace('\\', '/').ToUpperInvariant();

        private void ApplyReplayEndOfTrainControl(EndOfTrainControlRequest request)
        {
            EndOfTrainDevice device = ResolveEndOfTrainDevice(request);
            if (device?.CanApplyControl(request.Control) != true)
                throw new InvalidDataException("EOT replay does not match the recorded fitted device or its required arming state.");

            device.ApplyControl(request.Control, request.EmergencyEnabled);
        }
    }
}