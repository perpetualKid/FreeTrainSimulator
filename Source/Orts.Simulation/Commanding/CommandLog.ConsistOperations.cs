using System;
using System.IO;
using System.Linq;

using FreeTrainSimulator.Common;

using Orts.Formats.Msts;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;
using Orts.Simulation.Track;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private const float StationaryUncoupleSpeedMpS = 0.001f;
        private const float UncouplePositionToleranceM = 0.25f;

        private Action notifyCabChanged;
        private Action notifyReplayUncoupled;
        private bool journalLeadTransferAvailable;

        /// <summary>Sets the callback that refreshes cab presentation after the native handoff, or clears it with null.</summary>
        public void SetCabChangedNotifier(Action notifier) => notifyCabChanged = notifier;

        /// <summary>Sets the callback that refreshes the selected train and camera after a replayed split, or clears it with null.</summary>
        public void SetReplayUncoupledNotifier(Action notifier) => notifyReplayUncoupled = notifier;

        public void RequestCabChange(Action beforeChange)
        {
            ArgumentNullException.ThrowIfNull(beforeChange);
            MSTSLocomotive player = Simulator.PlayerLocomotive;
            Train train = player?.Train;
            if (train == null)
                return;
            if (!CanSwitchCabWithCurrentControls(player))
            {
                Simulator.Confirmer.Warning(CabControl.ChangeCab, CabSetting.Warn2);
                return;
            }
            if (!train.IsChangeCabAvailable() || !HasDifferentCabDestination(player, train))
                return;

            beforeChange();
            if (!ReferenceEquals(player, Simulator.PlayerLocomotive) || !ReferenceEquals(train, player.Train)
                || !ReferenceEquals(player, train.LeadLocomotive) || !CanSwitchCabWithCurrentControls(player) || !HasDifferentCabDestination(player, train))
                return;
            if (ReplayOwnsInput)
                TakeOverReplay();
            double clockTime = Simulator.ClockTime;
            MSTSLocomotive target = train.Cars[Math.Abs(train.GetNextCabIndex()) - 1] as MSTSLocomotive;
            bool supported = PeriodicCommandJournalAcceptingInputs && commandJournalSelections != null && SupportsJournalCabChange(player, target);
            CabChangeRequest request = supported || (!resumedFromSnapshot && !JournalOnlyReplay) ? DescribeCabChange(player) : null;
            bool valid = double.IsFinite(clockTime);
            supported &= request?.PayloadValid() == true && request.ControlMode == TrainControlMode.Explorer;
            CapturePeriodicCabInput(player, supported, valid,
                supported && valid ? new CabChangeInput(clockTime) { Request = request } : null, nameof(RequestCabChange));
            Simulator.PlayerLocomotive = train.GetNextCab();
            if (PeriodicCommandJournalAcceptingInputs && !ReferenceEquals(player, Simulator.PlayerLocomotive))
            {
                if (supported)
                    rebindCommandJournalController(Simulator.PlayerLocomotive);
                else
                    InvalidatePeriodicCommandJournal(CommandJournalStopReason.TargetChanged, nameof(RequestCabChange));
            }
            if (!resumedFromSnapshot && request?.PayloadValid() == true)
                RecordAppliedReplayEntry(new ReplayEntry<CabChangeRequest>(clockTime, request));
            else
                MarkManualHistoryIncomplete();
            notifyCabChanged?.Invoke();
            if (MultiPlayerManager.IsMultiPlayer())
                MultiPlayerManager.LocoChange(Simulator.PlayerLocomotive);
            Simulator.Confirmer.Confirm(CabControl.ChangeCab, CabSetting.On);
        }

        private void ApplyReplayCabChange(CabChangeRequest request)
        {
            if (resumedFromSnapshot)
                throw new InvalidDataException("Cab change replay requires its recorded origin.");
            ApplyRecordedCabChange(Simulator.PlayerLocomotive, request);
        }

        private bool SupportsJournalCabChange(MSTSLocomotive player, MSTSLocomotive target)
        {
            if (!IsOriginalExploreLocomotive(player) || player is not MSTSDieselLocomotive || !player.TrainControlSystem.BuiltInVigilance)
                return false;
            Train train = player.Train;
            return ReferenceEquals(player, target)
                ? train.Cars.Count == 1
                : journalLeadTransferAvailable && target != null && ReferenceEquals(target, FindJournalTransferCompanion(player))
                && train.SpeedMpS == 0 && !CameraAffectsAlerter && !RefillReplayInteractionActive
                && liveCabButtons.Count == 0 && livePowerButtons.Count == 0 && replayCabButtons.Count == 0 && replayPowerButtons.Count == 0
                && IsSettledTransferLocomotive((MSTSDieselLocomotive)player) && IsSettledTransferLocomotive((MSTSDieselLocomotive)target);
        }

        private static MSTSDieselLocomotive FindJournalTransferCompanion(MSTSLocomotive lead)
        {
            if (lead is not MSTSDieselLocomotive diesel || diesel.Train?.Cars.Count != 2 || diesel.Train.EndOfTrainDevice != null
                || GetJournalTransferRelay(diesel) == null)
                return null;

            MSTSDieselLocomotive companion = diesel.Train.Cars[ReferenceEquals(diesel.Train.Cars[0], lead) ? 1 : 0] as MSTSDieselLocomotive;
            return companion != null && !ReferenceEquals(companion, lead) && companion.Flipped == lead.Flipped && companion.CarID != lead.CarID
                && GetJournalTransferRelay(companion) != null ? companion : null;
        }

        private static ScriptedTractionCutOffRelay GetJournalTransferRelay(MSTSDieselLocomotive diesel) =>
            diesel.TrainControlSystem.BuiltInVigilance && !diesel.TrainControlSystem.HasOverspeedMonitor
            && diesel.LocomotivePowerSupply is ScriptedDieselPowerSupply supply && supply.JournalPowerRequestsSupported
            && (supply.TractionCutOffRelay?.UsesBuiltInAutomaticRelay == true || supply.TractionCutOffRelay?.UsesBuiltInManualRelay == true)
                ? supply.TractionCutOffRelay : null;

        private static bool IsValidJournalPendingFuel(float pending) => float.IsFinite(pending) && pending >= 0 && pending < 0.1;

        private static bool IsValidJournalFuelFraction(MSTSDieselLocomotive diesel, float fraction) =>
            float.IsFinite(fraction) && fraction >= diesel.FuelController.MinimumValue && fraction <= diesel.FuelController.MaximumValue;

        private static bool HasRestorableJournalDieselFuel(MSTSDieselLocomotive diesel) =>
            IsValidJournalPendingFuel(diesel.PendingFuelConsumption) && IsValidJournalFuelFraction(diesel, diesel.FuelController.CurrentValue);

        private static bool HasCheckpointReadyTransferEquipment(MSTSDieselLocomotive diesel) =>
            diesel.LocomotivePowerSupply is ScriptedDieselPowerSupply supply
            && supply.MasterKey?.ShutoffTimerRunning != true && supply.BatterySwitch?.JournalCheckpointIncomplete != true
            && supply.TractionCutOffRelay?.HasActiveBuiltInClosingTimer != true
            && !(supply.TractionCutOffRelay?.UsesBuiltInManualRelay == true && supply.TractionCutOffRelay.State == TractionCutOffRelayState.Closing)
            && (diesel.EngineBrakeController == null || diesel.EngineBrakeController.BuiltInEngineBrake && diesel.EngineBrakeController.UpdateValue == 0)
            && (diesel.BrakemanBrakeController == null || diesel.BrakemanBrakeController.UsesBuiltInBrakeScript && diesel.BrakemanBrakeController.UpdateValue == 0);

        private static bool IsSettledTransferLocomotive(MSTSDieselLocomotive diesel) => diesel.SpeedMpS == 0 && diesel.ThrottlePercent == 0
            && HasCheckpointReadyTransferEquipment(diesel)
            && diesel.TrainBrakeController.TrainBrakeCaptureSupported && !diesel.TrainBrakeController.TrainBrakeInteractionActive
            && diesel.StandaloneJournalThrottleAvailable && diesel.ThrottleController.UpdateValue == 0
            && (diesel.DynamicBrakeController == null || diesel.DynamicBrakeReadyForJournalBaseline)
            && !diesel.ManualHorn && !diesel.TrainControlSystem.AlerterButtonPressed && !diesel.OdometerResetButtonPressed
            && !diesel.BailOff && !diesel.TrainBrakeController.QuickReleaseButtonPressed && !diesel.TrainBrakeController.OverchargeButtonPressed
            && diesel.FuelController.UpdateValue == 0 && diesel.WaterController.UpdateValue == 0;

        private void ApplyJournalCabChange(CabChangeRequest request)
        {
            MSTSLocomotive player = journalPlayback.ResolveController(Simulator);
            int destination = player.Train.GetNextCabIndex();
            MSTSLocomotive target = destination == 0 ? null : player.Train.Cars[Math.Abs(destination) - 1] as MSTSLocomotive;
            if (!SupportsJournalCabChange(player, target) || request?.ControlMode != TrainControlMode.Explorer)
                throw new InvalidDataException("Journal cab change does not match an eligible locomotive transfer.");
            ApplyRecordedCabChange(player, request, journalPlayback.Rebind);
        }

        private void ApplyRecordedCabChange(MSTSLocomotive player, CabChangeRequest request) => ApplyRecordedCabChange(player, request, null);

        private void ApplyRecordedCabChange(MSTSLocomotive player, CabChangeRequest request, Action<MSTSLocomotive> rebind)
        {
            if (request?.PayloadValid() != true || player?.Train == null
                || !CanSwitchCabWithCurrentControls(player) || request != DescribeCabChange(player))
                throw new InvalidDataException("Cab change replay does not match the recorded source, target, or player authority.");

            Simulator.PlayerLocomotive = player.Train.GetNextCab();
            if (!ReferenceEquals(player, Simulator.PlayerLocomotive))
                rebind?.Invoke(Simulator.PlayerLocomotive);
            notifyCabChanged?.Invoke();
            Simulator.Confirmer?.Confirm(CabControl.ChangeCab, CabSetting.On);
        }

        private CabChangeRequest DescribeCabChange(MSTSLocomotive player)
        {
            Train train = player.Train;
            if (!CanReplayConsistOperation(player) || !CabChangeRequest.IsSupportedMode(train.ControlMode)
                || (train.TrainType is not (TrainType.Player or TrainType.AiPlayerDriven)))
                return null;

            // Use the native selection order (including its 3D cab preference and flipped-car ordering).
            int targetCab = train.GetNextCabIndex();
            if (targetCab == 0 || train.Cars[Math.Abs(targetCab) - 1] is not MSTSLocomotive target)
                return null;
            return new CabChangeRequest
            {
                TrainNumber = train.Number,
                ControlMode = train.ControlMode,
                ConsistFingerprint = train.GetConsistFingerprint(GetReplayStockPath, requireCarOwnership: true, static (writer, car) =>
                {
                    writer.Write(car.HasFrontCab);
                    writer.Write(car.HasRearCab);
                    writer.Write(car.HasFront3DCab);
                    writer.Write(car.HasRear3DCab);
                }),
                SourceCarId = player.CarID,
                SourceRearCab = player.UsingRearCab,
                TargetCarId = target.CarID,
                TargetRearCab = targetCab < 0,
            };
        }

        private static bool CanSwitchCabWithCurrentControls(MSTSLocomotive player) => player.ThrottlePercent < 1
            && player.AbsSpeedMpS <= 1 && (player.Direction == MidpointDirection.N || Math.Abs(player.Train.MUReverserPercent) <= 1);

        private static bool HasDifferentCabDestination(MSTSLocomotive player, Train train)
        {
            int destination = train.GetNextCabIndex();
            int current = (train.LeadLocomotiveIndex + 1) * (player.UsingRearCab ? -1 : 1);
            return destination != 0 && destination != current;
        }

        public bool RequestUncouple(TrainCar front, TrainCar rear, Action beforeChange)
        {
            ArgumentNullException.ThrowIfNull(beforeChange);
            if (front == null || rear == null)
                return false;

            MSTSLocomotive player = Simulator.PlayerLocomotive;
            Train train = player?.Train;
            if (!IsPlayerCouplerEdge(train, front, rear))
                return false;

            double clockTime = 0;
            UncoupleRequest request = null;
            UncoupleInput input = null;
            if (!Simulator.TryUncoupleBehind(front, true, () =>
            {
                beforeChange();
                if (!ReferenceEquals(player, Simulator.PlayerLocomotive) || !ReferenceEquals(train, player.Train) || !IsPlayerCouplerEdge(train, front, rear))
                    return (false, null);
                if (ReplayOwnsInput)
                    TakeOverReplay();
                clockTime = Simulator.ClockTime;
                bool supported = PeriodicCommandJournalAcceptingInputs && commandJournalSelections != null && SupportsJournalUncouple(player, front);
                request = supported || !resumedFromSnapshot ? DescribeUncouple(player, front, rear) : null;
                int detachedNumber = Train.TotalNumber;
                if (supported && double.IsFinite(clockTime) && request?.PayloadValid() == true && Simulator.DetachedTrainNumberAvailable(detachedNumber))
                    input = new UncoupleInput(clockTime) { Request = request, DetachedTrainNumber = detachedNumber };
                if (input == null)
                    PrepareManualOnlyInput(nameof(RequestUncouple));
                return (true, input?.DetachedTrainNumber);
            }))
                return false;
            if (input != null)
                CapturePeriodicCabInput(player, true, true, input, nameof(RequestUncouple));
            if (!resumedFromSnapshot && request?.PayloadValid() == true)
                RecordAppliedReplayEntry(new ReplayEntry<UncoupleRequest>(clockTime, request));
            else
                MarkManualHistoryIncomplete();
            return true;
        }

        private void ApplyReplayUncouple(UncoupleRequest request)
        {
            MSTSLocomotive player = Simulator.PlayerLocomotive;
            Train train = player?.Train;
            if (resumedFromSnapshot || request?.PayloadValid() != true || train == null)
                throw new InvalidDataException("Uncouple replay requires a valid origin request and player train.");

            TrainCar front = ValidateRecordedUncouple(player, request, UncouplePositionToleranceM);
            Simulator.UncoupleBehind(front, true);
            notifyReplayUncoupled?.Invoke();
        }

        private void ApplyJournalUncouple(UncoupleInput input)
        {
            MSTSLocomotive player = journalPlayback.ResolveController(Simulator);
            TrainCar front = ValidateRecordedUncouple(player, input.Request, 0);
            if (!SupportsJournalUncouple(player, front) || !Simulator.TryUncoupleBehind(front, true, () => (true, input.DetachedTrainNumber)))
                throw new InvalidDataException("Journal uncoupling requires the original controller and an unused detached train number.");
            notifyReplayUncoupled?.Invoke();
        }

        private TrainCar ValidateRecordedUncouple(MSTSLocomotive player, UncoupleRequest request, float positionTolerance)
        {
            Train train = player.Train;
            int frontIndex = train.Cars.FindIndex(car => car.CarID == request.FrontCarId);
            TrainCar front = frontIndex >= 0 ? train.Cars[frontIndex] : null;
            TrainCar rear = frontIndex >= 0 && frontIndex < train.Cars.Count - 1 ? train.Cars[frontIndex + 1] : null;
            UncoupleRequest actual = IsPlayerCouplerEdge(train, front, rear) ? DescribeUncouple(player, front, rear) : null;
            if (actual?.PayloadValid() != true || Math.Abs(actual.FrontOffset.Value - request.FrontOffset.Value) > positionTolerance
                || Math.Abs(actual.RearOffset.Value - request.RearOffset.Value) > positionTolerance
                || (actual with { FrontOffset = request.FrontOffset, RearOffset = request.RearOffset }) != request)
                throw new InvalidDataException("Uncouple replay does not match the recorded coupler edge, position, or player authority.");
            return front;
        }

        private bool SupportsJournalUncouple(MSTSLocomotive player, TrainCar front)
        {
            if (!IsOriginalExploreLocomotive(player) || player is not MSTSDieselLocomotive || !player.TrainControlSystem.BuiltInVigilance
                || Simulator.SignalEnvironment.UsesScriptedSignals || Simulator.TrainSwitcher.ClickedSelectedAsPlayer)
                return false;
            Train train = player.Train;
            int cut = train.Cars.IndexOf(front);
            if (train.ControlMode != TrainControlMode.Explorer || train.SpeedMpS != 0 || player.ThrottlePercent != 0
                || train.EndOfTrainDevice != null || train.LeadLocomotiveIndex < 0 || train.LeadLocomotiveIndex > cut
                || train.OccupiedTrack.Count != 1 || train.OccupiedTrack[0].Index != train.PresentPosition[Direction.Forward].TrackCircuitSectionIndex
                || !train.OccupiedTrack[0].CircuitState.OccupationState.Any(row => ReferenceEquals(row.Key.Train, train)))
                return false;
            for (int i = 0; i < train.Cars.Count; i++)
            {
                if (train.Cars[i] is not MSTSWagon wagon || wagon.SpeedMpS != 0 || wagon.BrakeSystemConvertedForSimplifiedControls
                    || (i > cut && (wagon is MSTSLocomotive || wagon.WagonType is WagonType.Tender or WagonType.Engine)))
                    return false;
            }
            return true;
        }

        private UncoupleRequest DescribeUncouple(MSTSLocomotive player, TrainCar front, TrainCar rear)
        {
            Train train = player.Train;
            if (!CanReplayConsistOperation(player) || !UncoupleRequest.IsSupportedMode(train.ControlMode)
                || train.TrainType != TrainType.Player || train.IncorporatedTrainNo != -1 || train.UncoupledFrom != null
                || Simulator.ActiveMovingTable != null || !float.IsFinite(train.SpeedMpS) || Math.Abs(train.SpeedMpS) >= StationaryUncoupleSpeedMpS)
                return null;

            TrackCircuitPosition frontPosition = train.PresentPosition[Direction.Forward];
            TrackCircuitPosition rearPosition = train.PresentPosition[Direction.Backward];
            int circuitIndex = frontPosition.TrackCircuitSectionIndex;
            if (circuitIndex <= 0 || circuitIndex >= TrackCircuitSection.TrackCircuitList.Count
                || circuitIndex != rearPosition.TrackCircuitSectionIndex)
                return null;
            TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[circuitIndex];
            TrackCircuitState state = section.CircuitState;
            if (section.CircuitType != TrackCircuitType.Normal || state.SignalReserved >= 0 || state.Forced
                || state.TrainClaimed.Count != 0 || state.TrainPreReserved.Count != 0
                || (state.TrainReserved != null && !ReferenceEquals(state.TrainReserved.Train, train))
                || state.OccupationState.Any(occupation => !ReferenceEquals(occupation.Key.Train, train)))
                return null;

            return new UncoupleRequest
            {
                TrainNumber = train.Number,
                ControlMode = train.ControlMode,
                ConsistFingerprint = train.GetConsistFingerprint(GetReplayStockPath, requireCarOwnership: true, static (writer, car) =>
                    writer.Write(car.BrakeSystem.FrontBrakeHoseConnected)),
                LeadCarId = player.CarID,
                LeadRearCab = player.UsingRearCab,
                FrontCarId = front.CarID,
                RearCarId = rear.CarID,
                CircuitIndex = circuitIndex,
                FrontDirection = frontPosition.Direction,
                RearDirection = rearPosition.Direction,
                FrontOffset = frontPosition.Offset,
                RearOffset = rearPosition.Offset,
            };
        }

        private bool CanReplayConsistOperation(MSTSLocomotive player) => ReferenceEquals(player.Train, Simulator.OriginalPlayerTrain)
            && ReferenceEquals(player, player.Train.LeadLocomotive) && !Simulator.TimetableMode && !Simulator.IsAutopilotMode
            && !MultiPlayerManager.IsMultiPlayer();

        private static bool IsPlayerCouplerEdge(Train train, TrainCar front, TrainCar rear)
        {
            if (train == null || front == null || rear == null || !ReferenceEquals(front.Train, train) || !ReferenceEquals(rear.Train, train))
                return false;
            int index = train.Cars.IndexOf(front);
            return index >= 0 && index < train.Cars.Count - 1 && ReferenceEquals(train.Cars[index + 1], rear);
        }
    }
}
