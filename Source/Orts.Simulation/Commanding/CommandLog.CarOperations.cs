using System;
using System.IO;

using FreeTrainSimulator.Common;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks.SubSystems.Brakes.MSTS;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        public void SetCarOperation(MSTSWagon car, CarOperation operation, bool enabled)
        {
            ArgumentNullException.ThrowIfNull(car);
            if (!SupportsCarOperation(car, operation))
                throw new InvalidOperationException($"The selected car does not support {operation}.");

            if (CarOperationIsNativeNoOp(car, operation))
                return;

            if (ReplayOwnsInput)
                TakeOverReplay();

            MSTSLocomotive locomotive = Simulator.PlayerLocomotive;
            Train train = locomotive?.Train;
            bool journalSupported = PeriodicCommandJournalAcceptingInputs && IsOriginalExploreLocomotive(locomotive) && CanJournalCarOperation(car, operation, enabled);
            CarOperationRequest request = null;
            if ((!resumedFromSnapshot || journalSupported) && train != null && ReferenceEquals(car.Train, train))
            {
                request = new CarOperationRequest()
                {
                    Operation = operation,
                    Enabled = enabled,
                    CarIndex = train.Cars.IndexOf(car),
                    CarId = car.CarID,
                    StockPath = GetReplayStockPath(car),
                    Flipped = car.Flipped,
                };
                if (!ReferenceEquals(ResolveCarOperationTarget(request), car))
                    request = null;
            }

            double clock = Simulator.ClockTime;
            bool supported = journalSupported && request != null;
            bool valid = double.IsFinite(clock);
            CarOperationInput input = supported && valid ? new CarOperationInput(clock) { Request = request } : null;
            valid = valid && (input == null || MemoryPackSerializer.Serialize(input).Length < JournalFile.MaxInputBytes);
            CapturePeriodicCabInput(locomotive, supported, valid, valid ? input : null, operation.ToString());
            ApplyCarOperation(car, operation, enabled);
            if (!resumedFromSnapshot && request != null)
                RecordAppliedReplayEntry(new ReplayEntry<CarOperationRequest>(clock, request));
            else
                MarkManualHistoryIncomplete();
        }

        private MSTSWagon ResolveCarOperationTarget(CarOperationRequest request)
        {
            Train train = Simulator.PlayerLocomotive?.Train;
            if (request?.PayloadValid() != true || train?.Cars == null
                || request.CarIndex.Value >= train.Cars.Count || train.Cars[request.CarIndex.Value] is not MSTSWagon car
                || !ReferenceEquals(car.Train, train) || !MatchesCarOperationIdentity(car, request))
                return null;

            for (int index = 0; index < train.Cars.Count; index++)
            {
                if (index != request.CarIndex.Value && MatchesCarOperationIdentity(train.Cars[index], request))
                    return null;
            }
            return car;
        }

        private bool MatchesCarOperationIdentity(TrainCar car, CarOperationRequest request) => car.Flipped == request.Flipped
            && string.Equals(car.CarID, request.CarId, StringComparison.Ordinal)
            && string.Equals(GetReplayStockPath(car), request.StockPath, StringComparison.Ordinal);

        private string GetReplayStockPath(TrainCar car) => string.IsNullOrWhiteSpace(car.WagFilePath) ? null
            : Path.GetRelativePath(Simulator.RouteFolder.ContentFolder.TrainSetsFolder, car.WagFilePath).Replace('\\', '/').ToUpperInvariant();

        private void ApplyReplayCarOperation(CarOperationRequest request)
        {
            MSTSWagon car = ResolveCarOperationTarget(request);
            if (car == null || !SupportsCarOperation(car, request.Operation) || CarOperationIsNativeNoOp(car, request.Operation))
                throw new InvalidDataException("Per-car replay does not match the recorded player car and equipment.");

            ApplyCarOperation(car, request.Operation, request.Enabled.Value);
        }

        private void ApplyJournalCarOperation(CarOperationRequest request)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            MSTSWagon car = ResolveCarOperationTarget(request);
            if (!IsOriginalExploreLocomotive(locomotive) || car == null || !CanJournalCarOperation(car, request.Operation, request.Enabled.Value) || CarOperationIsNativeNoOp(car, request.Operation))
                throw new InvalidDataException("Journal car operation does not match the recorded player car and equipment.");

            ApplyCarOperation(car, request.Operation, request.Enabled.Value);
        }

        private bool CanJournalCarOperation(MSTSWagon car, CarOperation operation, bool enabled)
        {
            if (Simulator.UserSettings.ValidateBrakingParams
                || car.Train == null || car.BrakeSystem?.GetType() != typeof(AirSinglePipe)
                || !CarOperationInput.SupportsOperation(operation))
                return false;

            // Rate-sensitive emergency valves still need a native replay proof; the wheel-slide lockout is not saved.
            foreach (TrainCar vehicle in car.Train.Cars)
                if (vehicle.WheelBrakeSlideProtectionFitted || vehicle is MSTSWagon wagon && wagon.BrakeSystemConvertedForSimplifiedControls
                    || vehicle.BrakeSystem is AirSinglePipe airBrake && airBrake.UsesEmergencyBrakePipeDropRate)
                    return false;
            if (operation == CarOperation.MultipleUnitConnection)
                return car is MSTSDieselLocomotive diesel && ReferenceEquals(car, Simulator.PlayerLocomotive)
                    && car.Train.Cars.Count == 1 && car.Train.ControlMode == TrainControlMode.Explorer && car.Train.SpeedMpS == 0
                    && car.Train.MUDirection == MidpointDirection.N && diesel.DynamicBrakeController == null
                    && diesel.DieselTransmissionType == DieselTransmissionType.Legacy && diesel.DieselEngines.Count == 1
                    && !diesel.DieselEngines[0].HasGearBox && diesel.StandaloneJournalThrottleAvailable
                    && GetJournalTransferRelay(diesel)?.UsesBuiltInAutomaticRelay == true
                    && (enabled ? car.RemoteControlGroup == RemoteControlGroup.Unconnected
                        : car.RemoteControlGroup == RemoteControlGroup.FrontGroupSync && car.LocalThrottlePercent == 0 && car.Train.MUThrottlePercent == 0);
            return true;
        }

        private static bool SupportsCarOperation(MSTSWagon car, CarOperation operation) => operation switch
        {
            CarOperation.Handbrake or CarOperation.FrontBrakeHose or CarOperation.FrontAngleCock or CarOperation.RearAngleCock
                or CarOperation.BleedOffValve => car.BrakeSystem != null,
            CarOperation.FrontElectricTrainSupplyCable => car.PowerSupply != null,
            CarOperation.Battery => car.PowerSupply?.BatterySwitch != null,
            CarOperation.MultipleUnitConnection => car is MSTSLocomotive,
            CarOperation.MainPower => car is MSTSLocomotive locomotive && locomotive.LocomotivePowerSupply != null,
            _ => false,
        };

        private static bool CarOperationIsNativeNoOp(MSTSWagon car, CarOperation operation) => operation switch
        {
            CarOperation.Handbrake => !car.HandBrakePresent,
            CarOperation.FrontElectricTrainSupplyCable => car.PowerSupply is SteamPowerSupply,
            CarOperation.Battery => car.PowerSupply.BatterySwitch.Mode is not (BatterySwitch.ModeType.Switch or BatterySwitch.ModeType.PushButtons),
            _ => false,
        };

        private static void ApplyCarOperation(MSTSWagon car, CarOperation operation, bool enabled)
        {
            switch (operation)
            {
                case CarOperation.Handbrake: car.SetWagonHandbrake(enabled); break;
                case CarOperation.FrontBrakeHose: car.BrakeSystem.FrontBrakeHoseConnected = enabled; break;
                case CarOperation.FrontAngleCock: car.BrakeSystem.AngleCockAOpen = enabled; break;
                case CarOperation.RearAngleCock: car.BrakeSystem.AngleCockBOpen = enabled; break;
                case CarOperation.BleedOffValve: car.BrakeSystem.BleedOffValveOpen = enabled; break;
                case CarOperation.FrontElectricTrainSupplyCable: car.PowerSupply.FrontElectricTrainSupplyCableConnected = enabled; break;
                case CarOperation.Battery: ApplyCarBatterySwitch(car.PowerSupply.BatterySwitch, enabled); break;
                case CarOperation.MultipleUnitConnection: ((MSTSLocomotive)car).ToggleMUCommand(enabled); break;
                case CarOperation.MainPower: ((MSTSLocomotive)car).SetPower(enabled); break;
                default: throw new ArgumentOutOfRangeException(nameof(operation));
            }
        }

        private static void ApplyCarBatterySwitch(BatterySwitch battery, bool enabled)
        {
            if (battery.Mode == BatterySwitch.ModeType.Switch)
                battery.HandleEvent(enabled ? PowerSupplyEvent.CloseBatterySwitch : PowerSupplyEvent.OpenBatterySwitch);
            else if (battery.Mode == BatterySwitch.ModeType.PushButtons)
            {
                battery.HandleEvent(enabled ? PowerSupplyEvent.CloseBatterySwitchButtonPressed : PowerSupplyEvent.OpenBatterySwitchButtonPressed);
                battery.Update(0f);
                battery.HandleEvent(enabled ? PowerSupplyEvent.CloseBatterySwitchButtonReleased : PowerSupplyEvent.OpenBatterySwitchButtonReleased);
            }
        }
    }
}