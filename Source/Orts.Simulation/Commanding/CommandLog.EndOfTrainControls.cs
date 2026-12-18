using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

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

            if (ReplayOwnsInput)
                TakeOverReplay();
            bool? emergencyEnabled = control == EndOfTrainControl.EmergencyBrake ? !device.EOTEmergencyBrakingOn : null;
            double clock = Simulator.ClockTime;
            EndOfTrainControlRequest request = new EndOfTrainControlRequest()
            {
                Control = control,
                EmergencyEnabled = emergencyEnabled,
                CarIndex = train.Cars.IndexOf(device),
                CarId = device.CarID,
                StockPath = GetEndOfTrainStockPath(device),
                Flipped = device.Flipped,
            };
            bool matches = ReferenceEquals(ResolveEndOfTrainDevice(request), device);
            bool validClock = double.IsFinite(clock);
            bool supported = matches && IsOriginalExploreLocomotive(Simulator.PlayerLocomotive) && HasJournalEndOfTrainLayout(train, device);
            EndOfTrainControlInput input = supported && validClock && PeriodicCommandJournalAcceptingInputs
                ? new EndOfTrainControlInput(clock)
                {
                    Control = control,
                    EmergencyEnabled = emergencyEnabled,
                    CarIndex = request.CarIndex.Value,
                    Flipped = device.Flipped,
                    ReceiverHash = HashEndOfTrainReceiver(request.CarId, request.StockPath).ToImmutableArray(),
                } : null;
            CapturePeriodicCabInput(Simulator.PlayerLocomotive, supported, validClock, input, $"End-of-train ({control})");
            device.ApplyControl(control, emergencyEnabled);

            // Standalone snapshots still do not preserve active EOT timers or the emergency latch.
            if (!resumedFromSnapshot && matches)
                RecordAppliedReplayEntry(new ReplayEntry<EndOfTrainControlRequest>(clock, request));
            else
                MarkManualHistoryIncomplete();
        }

        private static bool HasJournalEndOfTrainLayout(Train train, EndOfTrainDevice device) => device != null
            && train.Cars.Count > 1 && ReferenceEquals(train.Cars[^1], device)
            && train.Cars.Count(car => car is EndOfTrainDevice) == 1;

        private static bool EndOfTrainLayoutMatches(Train train) => train.EndOfTrainDevice == null
            ? !train.Cars.Any(car => car is EndOfTrainDevice)
            : HasJournalEndOfTrainLayout(train, train.EndOfTrainDevice);

        private static bool EndOfTrainReadyForJournalBaseline(Train train) => EndOfTrainLayoutMatches(train)
            && (train.EndOfTrainDevice == null || train.EndOfTrainDevice.JournalBaselineReady);

        private EndOfTrainDevice ResolveEndOfTrainDevice(EndOfTrainControlRequest request)
        {
            Train train = Simulator.PlayerLocomotive?.Train;
            EndOfTrainDevice device = train?.EndOfTrainDevice;
            if (request?.PayloadValid() != true || device == null || !ReferenceEquals(train, Simulator.OriginalPlayerTrain)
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

        private static byte[] HashEndOfTrainReceiver(string carId, string stockPath) =>
            SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(carId, "\0", stockPath)));

        private void ApplyJournalEndOfTrainControl(EndOfTrainControlInput input)
        {
            Train train = Simulator.PlayerLocomotive?.Train;
            EndOfTrainDevice device = train?.EndOfTrainDevice;
            if (!ReferenceEquals(train, Simulator.OriginalPlayerTrain) || !HasJournalEndOfTrainLayout(train, device) || !ReferenceEquals(train, device.Train)
                || input.CarIndex != train.Cars.Count - 1 || input.Flipped != device.Flipped || input.ReceiverHash.IsDefault || input.ReceiverHash.Length != SHA256.HashSizeInBytes
                || input.Control is < EndOfTrainControl.CommTest or > EndOfTrainControl.EmergencyBrake
                || input.EmergencyEnabled.HasValue != (input.Control == EndOfTrainControl.EmergencyBrake)
                || !input.ReceiverHash.AsSpan().SequenceEqual(HashEndOfTrainReceiver(device.CarID, GetEndOfTrainStockPath(device)))
                || !device.CanApplyControl(input.Control))
                throw new InvalidDataException("Journal input does not match the fitted end-of-train device or its required arming state.");
            device.ApplyControl(input.Control, input.EmergencyEnabled);
        }
    }
}