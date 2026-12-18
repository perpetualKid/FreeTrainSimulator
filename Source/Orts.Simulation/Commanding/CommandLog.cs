// COPYRIGHT 2012 by the Open Rails project.
// 
// This file is part of Open Rails.
// 
// Open Rails is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// 
// Open Rails is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
// 
// You should have received a copy of the GNU General Public License
// along with Open Rails.  If not, see <http://www.gnu.org/licenses/>.

// This file is the responsibility of the 3D & Environment Team.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Online.Operations;

using Orts.Formats.Msts;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks.SubSystems.ControlSystems;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;
using Orts.Simulation.RollingStocks.SubSystems;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{

    public partial class CommandLog
    {
        private enum ManualHistoryState
        {
            Available,
            Incomplete,
            Overflowed,
        }

        public Collection<IReplayEntry> ReplayHistory { get; private set; } = new Collection<IReplayEntry>();
        public Simulator Simulator { get; set; }
        public bool ReplayComplete { get; set; }
        public double ReplayEndsAt { get; set; }
        public ReplayPauseState PauseState { get; set; }
        public bool CameraReplaySuspended { get; set; }

        private const int commandBudget = 256;
        private const int nativeStepBudget = 256;
        private ReplayEntryBuffer replayCommands;
        private bool replayStarted;
        private bool manuallySuspended;
        private bool cutoffEnabled;
        private bool failed;
        private bool clockDiscontinuity;
        private bool completionReported;
        private double cutoffClock;
        private double pendingClockSeconds;
        private long? waitStarted;
        private IReplayEntry waitingCommand;
        private bool workBudgetPending;
        private bool executingReplay;
        private ManualHistoryState manualHistoryState;
        private bool cameraHistoryOmitted;
        private bool liveCameraActivity;

        private bool CameraAffectsAlerter => Simulator.UserSettings?.Alerter == true && Simulator.UserSettings.AlerterExternal;

        public bool CameraHistoryOmitted => cameraHistoryOmitted || liveCameraActivity;

        internal bool ExecutingReplay => executingReplay;

        /// <summary>True until the suffix and accepted elapsed debt have drained, or takeover ends replay.</summary>
        public bool ReplayActive => replayStarted && !completionReported;

        /// <summary>Whether playback or a captured replay-origin brake interaction still owns simulation input.</summary>
        public bool ReplayOwnsInput => ReplayActive || journalPlayback != null || (replayThrottleMotion != null && replayThrottleMotion.UpdateValue != 0)
            || (replayGearBoxMotion != null && replayGearBoxMotion.UpdateValue != 0)
            || (replayEngineBrakeMotion != null && replayEngineBrakeMotion.UpdateValue != 0)
            || (replayBrakemanBrakeMotion != null && replayBrakemanBrakeMotion.UpdateValue != 0)
            || (replayDynamicBrakeMotion != null && replayDynamicBrakeMotion.UpdateValue != 0)
            || replayOdometerResetTarget != null || replayAlerterTarget != null || replayPowerButtons.Count != 0 || replayCabButtons.Count != 0
            || replayTcsButtons.Count != 0 || ReplaySteamHandleActive || EnumerateTrainBrakeControllers().Any(controller => controller.ReplayTrainBrakeActive);

        private MSTSNotchController replayThrottleMotion;
        private ScriptedBrakeController replayEngineBrakeMotion;
        private MSTSNotchController replayDynamicBrakeMotion;
        private MSTSLocomotive replayOdometerResetTarget;

        /// <summary>Whether the exclusive frozen replay boundary has been reached.</summary>
        public bool ReplayCutoff { get; private set; }

        /// <summary>Whether replay's independent manual suspension still owns a pause.</summary>
        public bool ManuallySuspended => manuallySuspended;

        /// <summary>Whether accepted elapsed debt or bounded dispatch work needs drainage without resubmitting time.</summary>
        public bool PendingReplayWork => ReplayActive && (pendingClockSeconds > 0 || workBudgetPending);

        /// <summary>Current replay scheduling state, separate from the simulator's native pause.</summary>
        public ReplayPlaybackState Status { get; private set; }

        /// <summary>
        /// Preferred constructor.
        /// </summary>
        public CommandLog(Simulator simulator)
        {
            Simulator = simulator;
        }

        /// <summary>Notes a live camera operation that the manual replay format does not record.</summary>
        public void RecordCameraActivity() => liveCameraActivity = true;

        public void RecordCameraOperation(double clockTime, CameraReplayRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (JournalOnlyReplay || executingReplay || ReplayActive)
                return;
            if (!double.IsFinite(clockTime) || clockTime > Simulator.ClockTime || !request.PayloadValid() || !double.IsFinite(clockTime + request.Duration))
            {
                Trace.TraceWarning($"Camera replay could not record {request.Action} at {clockTime}.");
                RecordCameraActivity();
                return;
            }
            AppendManualHistory(new ReplayEntry<CameraReplayRequest>(clockTime, request));
        }

        /// <summary>Applies a cab or fallback keyboard request with the native cab interlocks.</summary>
        public void RequestReverserStep(bool forward)
        {
            MSTSLocomotive target = ResolveCabSwitchTarget();
            if (ReplayOwnsInput)
                TakeOverReplay();
            if (target is MSTSSteamLocomotive)
            {
                // The native overrides capture continuous cutoff input, not a discrete step.
                target.ApplyReverserRequest(forward);
                return;
            }

            double clockTime = Simulator.ClockTime;
            ReverserRequest request = new ReverserRequest()
            {
                Forward = forward,
                LeadIndex = target.Train?.LeadLocomotiveIndex,
                LeadCarId = target.CarID,
                LeadStockPath = GetReplayStockPath(target),
                CabOpposesTrain = target.Flipped ^ target.UsingRearCab,
                StartingDirection = target.Train == null ? null : target.Direction,
            };
            bool replayable = !resumedFromSnapshot && MatchesDiscreteReverserTarget(target, request);
            MidpointDirection direction = target.Direction == MidpointDirection.N
                ? (forward ? MidpointDirection.Forward : MidpointDirection.Reverse) : MidpointDirection.N;
            bool supported = SupportsRecordedReverser(target) && target.CanApplyReverserStep(direction)
                && target.Direction != (forward ? MidpointDirection.Forward : MidpointDirection.Reverse);
            if (supported && PeriodicCommandJournalAcceptingInputs)
            {
                bool valid = double.IsFinite(clockTime);
                CapturePeriodicCabInput(target, true, valid, valid ? new ReverserStepInput(clockTime, direction) : null, nameof(RequestReverserStep));
                target.ApplyReverserStep(direction);
            }
            else
            {
                PrepareManualOnlyInput(nameof(RequestReverserStep));
                target.ApplyReverserRequest(forward);
            }
            if (replayable)
                RecordAppliedReplayEntry(new ReplayEntry<ReverserRequest>(clockTime, request));
            else
                MarkManualHistoryIncomplete();
        }

        private bool MatchesDiscreteReverserTarget(MSTSLocomotive target, ReverserRequest request) =>
            request?.PayloadValid() == true && target is not MSTSSteamLocomotive
            && target.Train != null
            && ReferenceEquals(target.Train, Simulator.OriginalPlayerTrain)
            && target.IsLeadLocomotive() && target.Train.LeadLocomotiveIndex == request.LeadIndex
            && (target.Flipped ^ target.UsingRearCab) == request.CabOpposesTrain
            && target.Direction == request.StartingDirection
            && string.Equals(target.CarID, request.LeadCarId, StringComparison.Ordinal)
            && string.Equals(GetReplayStockPath(target), request.LeadStockPath, StringComparison.Ordinal);

        /// <summary>Applies a live wiper request and records it for manual replay.</summary>
        public void SetWiperState(bool enabled)
        {
            MSTSLocomotive target = ResolveCabSwitchTarget();
            CaptureLiveCabSwitch(target, enabled ? CabSwitchAction.WipersOn : CabSwitchAction.WipersOff, nameof(SetWiperState));
            ReplayEntry<WiperState> entry = new ReplayEntry<WiperState>(Simulator.ClockTime, new WiperState(enabled));
            WiperStateHandler.ApplyWiperState(target, entry.Payload);
            RecordAppliedReplayEntry(entry);
        }

        /// <summary>Toggles the live cab light and records the requested state for manual replay.</summary>
        public void ToggleCabLight()
        {
            MSTSLocomotive target = ResolveCabSwitchTarget();
            if (target is MSTSSteamLocomotive)
                return;

            bool enabled = !target.CabLightOn;
            CaptureLiveCabSwitch(target, enabled ? CabSwitchAction.CabLightOn : CabSwitchAction.CabLightOff, nameof(ToggleCabLight));
            ReplayEntry<CabLightState> entry = new ReplayEntry<CabLightState>(Simulator.ClockTime, new CabLightState { Enabled = enabled });
            target.SetCabLightState(entry.Payload.Enabled);
            RecordAppliedReplayEntry(entry);
        }

        /// <summary>Toggles a generic cab switch and records its requested state for manual replay.</summary>
        public void ToggleGenericCabItem(GenericCabItem item)
        {
            MSTSLocomotive target = ResolveCabSwitchTarget();
            bool enabled = !target.GetGenericCabItemState(item);
            CabSwitchAction action = item switch
            {
                GenericCabItem.Item1 => enabled ? CabSwitchAction.GenericItem1On : CabSwitchAction.GenericItem1Off,
                GenericCabItem.Item2 => enabled ? CabSwitchAction.GenericItem2On : CabSwitchAction.GenericItem2Off,
                _ => throw new ArgumentOutOfRangeException(nameof(item)),
            };
            CaptureLiveCabSwitch(target, action, nameof(ToggleGenericCabItem));
            ReplayEntry<GenericCabItemState> entry = new ReplayEntry<GenericCabItemState>(Simulator.ClockTime, new GenericCabItemState(item, enabled));
            target.SetGenericCabItemState(entry.Payload.Item, entry.Payload.Enabled);
            RecordAppliedReplayEntry(entry);
        }

        /// <summary>Applies a live master-key request through the locomotive power supply.</summary>
        public void SetMasterKey(bool enabled)
        {
            MSTSLocomotive locomotive = ResolveCabSwitchTarget();
            ILocomotivePowerSupply target = locomotive.LocomotivePowerSupply
                ?? throw new InvalidDataException("Master-key input requires a locomotive power supply.");
            CaptureLiveCabSwitch(locomotive, enabled ? CabSwitchAction.MasterKeyOn : CabSwitchAction.MasterKeyOff, nameof(SetMasterKey));
            ReplayEntry<MasterKeyRequest> entry = new ReplayEntry<MasterKeyRequest>(Simulator.ClockTime, new MasterKeyRequest { Enabled = enabled });
            ApplyMasterKeyRequest(target, enabled);
            RecordAppliedReplayEntry(entry);
        }

        /// <summary>Toggles and records the odometer counting direction.</summary>
        public void ToggleOdometerDirection()
        {
            MSTSLocomotive target = ResolveCabSwitchTarget();
            if (target.Train == null)
                return;
            bool countingUp = !target.OdometerCountingUp;
            CaptureLiveCabSwitch(target, countingUp ? CabSwitchAction.OdometerCountUp : CabSwitchAction.OdometerCountDown, nameof(ToggleOdometerDirection));
            ReplayEntry<OdometerDirectionRequest> entry = new ReplayEntry<OdometerDirectionRequest>(Simulator.ClockTime, new OdometerDirectionRequest { CountingUp = countingUp });
            target.SetOdometerDirection(entry.Payload.CountingUp);
            RecordAppliedReplayEntry(entry);
        }

        /// <summary>Applies a live headlight input and records it for manual replay.</summary>
        public void ChangeHeadlight(HeadlightAction action)
        {
            if (action == HeadlightAction.None || !Enum.IsDefined(action))
                throw new ArgumentOutOfRangeException(nameof(action));

            MSTSLocomotive target = ResolveCabSwitchTarget();
            CaptureLiveCabSwitch(target, action switch
            {
                HeadlightAction.Increase => CabSwitchAction.HeadlightIncrease,
                HeadlightAction.Decrease => CabSwitchAction.HeadlightDecrease,
                HeadlightAction.RailDriverSwitch => CabSwitchAction.HeadlightRailDriverSwitch,
                _ => throw new ArgumentOutOfRangeException(nameof(action)),
            }, nameof(ChangeHeadlight));
            ReplayEntry<HeadlightRequest> entry = new ReplayEntry<HeadlightRequest>(Simulator.ClockTime, new HeadlightRequest { Action = action });
            ApplyHeadlightRequest(target, action);
            RecordAppliedReplayEntry(entry);
        }

        /// <summary>Applies a live odometer reset press or release and records it for manual replay.</summary>
        public void SetOdometerResetButton(bool pressed)
        {
            MSTSLocomotive target = ResolveCabSwitchTarget();
            if (target.Train == null)
                return;
            CaptureLiveCabSwitch(target, pressed ? CabSwitchAction.OdometerResetPressed : CabSwitchAction.OdometerResetReleased, nameof(SetOdometerResetButton));
            ReplayEntry<OdometerResetRequest> entry = CreateOdometerResetEntry(pressed ? OdometerResetEdge.Press : OdometerResetEdge.Release);
            target.OdometerReset(pressed);
            RecordAppliedReplayEntry(entry);
        }

        private ReplayEntry<OdometerResetRequest> CreateOdometerResetEntry(OdometerResetEdge edge)
            => new ReplayEntry<OdometerResetRequest>(Simulator.ClockTime, new OdometerResetRequest { Edge = edge });

        private void ApplyReplayOdometerReset(MSTSLocomotive target, bool pressed)
        {
            if (target.Train == null)
                throw new InvalidDataException("Odometer reset playback requires a player train.");
            if (replayOdometerResetTarget != null && replayOdometerResetTarget != target)
                throw new InvalidDataException("Odometer reset playback cannot change player locomotive while pressed.");
            target.OdometerReset(pressed);
            replayOdometerResetTarget = pressed ? target : null;
        }

        /// <summary>Sets the live manual bell request and records it for manual replay.</summary>
        public void SetManualBell(bool enabled)
        {
            MSTSLocomotive target = ResolveCabSwitchTarget();
            CaptureLiveCabSwitch(target, enabled ? CabSwitchAction.BellOn : CabSwitchAction.BellOff, nameof(SetManualBell));
            target.ManualBell = enabled;
            RecordAppliedReplayEntry(new ReplayEntry<ManualBellRequest>(Simulator.ClockTime, new ManualBellRequest { Enabled = enabled }));
        }

        /// <summary>Applies a train-wide sander input and records it for manual replay.</summary>
        public void SetSander(bool enabled)
        {
            MSTSLocomotive target = ResolveTrainSwitchTarget();
            CaptureLiveCabSwitch(target, enabled ? CabSwitchAction.SanderOn : CabSwitchAction.SanderOff, nameof(SetSander));
            ApplySander(target, enabled);
            RecordAppliedReplayEntry(new ReplayEntry<SanderRequest>(Simulator.ClockTime, new SanderRequest { Enabled = enabled }));
        }

        /// <summary>Applies a train-wide fast vacuum exhauster input and records it for manual replay.</summary>
        public void SetVacuumExhauster(bool enabled)
        {
            MSTSLocomotive target = ResolveTrainSwitchTarget();
            CaptureLiveCabSwitch(target, enabled ? CabSwitchAction.VacuumExhausterOn : CabSwitchAction.VacuumExhausterOff, nameof(SetVacuumExhauster));
            ApplyVacuumExhauster(target, enabled);
            RecordAppliedReplayEntry(new ReplayEntry<VacuumExhausterRequest>(Simulator.ClockTime, new VacuumExhausterRequest { Enabled = enabled }));
        }

        private MSTSLocomotive ResolveTrainSwitchTarget()
        {
            MSTSLocomotive target = ResolveCabSwitchTarget();
            return target.Train != null ? target : throw new InvalidDataException("Train switch input requires a player train.");
        }

        /// <summary>Applies a train-wide pantograph request and records it for manual replay.</summary>
        public void SetPantograph(int number, bool raised)
        {
            if (number < 1 || number > Pantographs.MaxPantoID)
                throw new ArgumentOutOfRangeException(nameof(number));

            MSTSLocomotive target = ResolveTrainSwitchTarget();
            if (ReplayOwnsInput)
                TakeOverReplay();
            double clock = Simulator.ClockTime;
            PantographRequest request = new PantographRequest { Number = number, Raised = raised };
            bool supported = PeriodicCommandJournalAcceptingInputs && CanJournalPantograph(target, number);
            bool valid = double.IsFinite(clock);
            CapturePeriodicCabInput(target, supported, valid,
                supported && valid ? new PantographInput(clock) { Request = request } : null, nameof(SetPantograph));
            ApplyPantograph(target, number, raised);
            RecordAppliedReplayEntry(new ReplayEntry<PantographRequest>(clock, request));
        }

        private bool CanJournalPantograph(MSTSLocomotive target, int number) => IsOriginalDrivingJournalLocomotive(target)
            && target is MSTSDieselLocomotive && target.Train.Cars.Count == 1
            && target.LocomotivePowerSupply is ScriptedLocomotivePowerSupply supply && supply.UsesBuiltInDieselSupply
            && target.Pantographs[number] != null;

        private void ApplyJournalPantograph(PantographRequest request)
        {
            MSTSLocomotive target = journalPlayback.ResolveController(Simulator);
            if (!CanJournalPantograph(target, request.Number))
                throw new InvalidDataException("Journal pantograph request does not match the supported player train and equipment.");
            ApplyPantograph(target, request.Number, request.Raised.Value);
        }

        private static void ApplyPantograph(MSTSLocomotive target, int number, bool raised)
            => target.Train.SignalEvent(raised ? PowerSupplyEvent.RaisePantograph : PowerSupplyEvent.LowerPantograph, number);

        /// <summary>Resolves a cab-relative door toggle and records the resulting train-side request.</summary>
        public void ToggleTrainDoors(DoorSide cabSide)
        {
            if (cabSide is not (DoorSide.Left or DoorSide.Right))
                throw new ArgumentOutOfRangeException(nameof(cabSide));

            MSTSLocomotive target = ResolveTrainSwitchTarget();
            DoorSide side = target.GetCabFlipped() ^ target.Flipped ? Doors.FlippedDoorSide(cabSide) : cabSide;
            bool open = target.Train.DoorState(side) <= DoorState.Closing;
            CabSwitchAction action = side == DoorSide.Left
                ? (open ? CabSwitchAction.OpenLeftDoors : CabSwitchAction.CloseLeftDoors)
                : (open ? CabSwitchAction.OpenRightDoors : CabSwitchAction.CloseRightDoors);
            CaptureLiveCabSwitch(target, action, nameof(ToggleTrainDoors));
            target.Train.SetDoors(side, open);
            RecordAppliedReplayEntry(new ReplayEntry<TrainDoorRequest>(Simulator.ClockTime, new TrainDoorRequest { Side = side, Open = open }));
        }

        /// <summary>Applies a train-wide brake equipment request and records it for manual replay.</summary>
        public void RequestTrainBrakeEquipment(TrainBrakeEquipmentAction action)
        {
            if (action == TrainBrakeEquipmentAction.None || !Enum.IsDefined(action))
                throw new ArgumentOutOfRangeException(nameof(action));

            MSTSLocomotive target = ResolveTrainSwitchTarget();
            CaptureLiveCabSwitch(target, action switch
            {
                TrainBrakeEquipmentAction.ApplyHandbrakes => CabSwitchAction.ApplyHandbrakes,
                TrainBrakeEquipmentAction.ReleaseHandbrakes => CabSwitchAction.ReleaseHandbrakes,
                TrainBrakeEquipmentAction.AdvanceRetainers => CabSwitchAction.AdvanceRetainers,
                TrainBrakeEquipmentAction.ResetRetainers => CabSwitchAction.ResetRetainers,
                TrainBrakeEquipmentAction.ConnectHoses => CabSwitchAction.ConnectHoses,
                TrainBrakeEquipmentAction.DisconnectHoses => CabSwitchAction.DisconnectHoses,
                _ => throw new ArgumentOutOfRangeException(nameof(action)),
            }, nameof(RequestTrainBrakeEquipment));
            ApplyTrainBrakeEquipment(target, action);
            RecordAppliedReplayEntry(new ReplayEntry<TrainBrakeEquipmentRequest>(Simulator.ClockTime, new TrainBrakeEquipmentRequest { Action = action }));
        }

        public void RequestBrakeInitialization()
        {
            MSTSLocomotive target = ResolveTrainSwitchTarget();
            CaptureLiveCabSwitch(target, CabSwitchAction.InitializeBrakes, nameof(RequestBrakeInitialization));
            target.Train.UnconditionalInitializeBrakes();
            RecordAppliedReplayEntry(new ReplayEntry<BrakeInitializationRequest>(Simulator.ClockTime, new BrakeInitializationRequest()));
        }

        public void ToggleSteamValve(SteamValve valve)
        {
            if (valve == SteamValve.None || !Enum.IsDefined(valve))
                throw new ArgumentOutOfRangeException(nameof(valve));
            if (ResolveCabSwitchTarget() is not MSTSSteamLocomotive target
                || (valve == SteamValve.CompoundBypass && target.SteamEngineType != SteamEngineType.Compound))
                return;

            if (!executingReplay && ReplayOwnsInput)
                TakeOverReplay();
            bool open = valve switch
            {
                SteamValve.CylinderCocks => !target.CylinderCocksAreOpen,
                SteamValve.CompoundBypass => !target.CylinderCompoundOn,
                _ => !target.BlowdownValveOpen,
            };
            SteamValveRequest request = new SteamValveRequest { Valve = valve, Open = open };
            CaptureLiveSteamValve(target, request);
            ApplySteamValve(target, valve, open);
            RecordAppliedReplayEntry(new ReplayEntry<SteamValveRequest>(Simulator.ClockTime, request));
        }

        private bool SupportsJournalStationarySteamControls(MSTSLocomotive locomotive) => locomotive is MSTSSteamLocomotive steam
            && IsOriginalExploreLocomotive(locomotive) && locomotive.Train.ControlMode == TrainControlMode.Explorer
            && locomotive.Train.Cars.Count == 1 && locomotive.TrainControlSystem.BuiltInVigilance
            && !locomotive.TrainControlSystem.HasOverspeedMonitor && steam.CanJournalStationarySteamControls;

        private void CaptureLiveSteamValve(MSTSSteamLocomotive target, SteamValveRequest request)
        {
            if (executingReplay)
                return;
            bool supported = SupportsJournalStationarySteamControls(target);
            bool valid = double.IsFinite(Simulator.ClockTime);
            CapturePeriodicCabInput(target, supported, valid, supported && valid && PeriodicCommandJournalAcceptingInputs
                ? new JournalSteamValveInput(Simulator.ClockTime) { Request = request } : null, nameof(ToggleSteamValve));
        }

        private void ApplyJournalSteamValve(SteamValveRequest request)
        {
            MSTSLocomotive target = journalPlayback.ResolveController(Simulator);
            if (!SupportsJournalStationarySteamControls(target))
                throw new InvalidDataException("Journal steam valve input requires the original standalone Explore steam locomotive.");
            ApplySteamValve(target, request.Valve, request.Open.Value);
        }

        private static void ApplySteamValve(MSTSLocomotive locomotive, SteamValve valve, bool open)
        {
            if (locomotive is not MSTSSteamLocomotive target
                || (valve == SteamValve.CompoundBypass && target.SteamEngineType != SteamEngineType.Compound))
                throw new InvalidDataException("Steam valve replay requires a compatible steam locomotive.");
            switch (valve)
            {
                case SteamValve.CylinderCocks:
                    target.SetCylinderCocks(open);
                    break;
                case SteamValve.CompoundBypass:
                    target.SetCompoundBypass(open);
                    break;
                case SteamValve.Blowdown:
                    target.SetBlowdownValve(open);
                    break;
                default:
                    throw new InvalidDataException("Unsupported steam valve.");
            }
        }

        public void ToggleSteamFiringControl(SteamFiringControl control)
        {
            if (control == SteamFiringControl.None || !Enum.IsDefined(control))
                throw new ArgumentOutOfRangeException(nameof(control));
            if (ResolveCabSwitchTarget() is not MSTSSteamLocomotive target
                || (control != SteamFiringControl.ManualFiring && !target.FiringIsManual))
                return;

            if (!executingReplay && ReplayOwnsInput)
                TakeOverReplay();
            bool enabled = control switch
            {
                SteamFiringControl.ManualFiring => !target.FiringIsManual,
                SteamFiringControl.Injector1 => !target.Injector1IsOn,
                _ => !target.Injector2IsOn,
            };
            SteamFiringRequest request = new SteamFiringRequest { Control = control, Enabled = enabled };
            if (!executingReplay)
            {
                bool supported = SupportsJournalStationarySteamControls(target);
                bool valid = double.IsFinite(Simulator.ClockTime);
                CapturePeriodicCabInput(target, supported, valid, supported && valid && PeriodicCommandJournalAcceptingInputs
                    ? new JournalSteamFiringInput(Simulator.ClockTime) { Request = request } : null, nameof(ToggleSteamFiringControl));
            }
            ApplySteamFiringControl(target, control, enabled);
            RecordAppliedReplayEntry(new ReplayEntry<SteamFiringRequest>(Simulator.ClockTime, request));
        }

        private void ApplyJournalSteamFiring(SteamFiringRequest request)
        {
            MSTSLocomotive target = journalPlayback.ResolveController(Simulator);
            if (!SupportsJournalStationarySteamControls(target))
                throw new InvalidDataException("Journal steam firing input requires the original stationary Explore steam locomotive.");
            ApplySteamFiringControl(target, request.Control, request.Enabled.Value);
        }

        private static void ApplySteamFiringControl(MSTSLocomotive locomotive, SteamFiringControl control, bool enabled)
        {
            if (locomotive is not MSTSSteamLocomotive target)
                throw new InvalidDataException("Steam firing replay requires a steam locomotive.");
            if (control != SteamFiringControl.ManualFiring && !target.FiringIsManual)
                throw new InvalidDataException("Steam injector switch replay requires manual firing.");

            switch (control)
            {
                case SteamFiringControl.ManualFiring:
                    target.SetManualFiring(enabled);
                    break;
                case SteamFiringControl.Injector1:
                    target.SetInjector1(enabled);
                    break;
                case SteamFiringControl.Injector2:
                    target.SetInjector2(enabled);
                    break;
                default:
                    throw new InvalidDataException("Unsupported steam firing control.");
            }
        }

        public void RequestSteamGear(bool increase, Action takeOver)
        {
            ArgumentNullException.ThrowIfNull(takeOver);
            if (ResolveCabSwitchTarget() is not MSTSSteamLocomotive steam)
                return;
            SteamGearPosition? position = steam.GetRequestedGear(increase, warn: true);
            if (!position.HasValue)
                return;

            takeOver();
            if (!executingReplay)
            {
                if (ReplayOwnsInput)
                    TakeOverReplay();
                bool supported = SupportsJournalStationarySteamControls(steam);
                bool valid = double.IsFinite(Simulator.ClockTime);
                CapturePeriodicCabInput(steam, supported, valid, supported && valid && PeriodicCommandJournalAcceptingInputs
                    ? new JournalSteamGearInput(Simulator.ClockTime) { Position = position.Value } : null, nameof(RequestSteamGear));
            }
            steam.ApplySteamGear(position.Value);
            RecordAppliedReplayEntry(new ReplayEntry<SteamGearRequest>(Simulator.ClockTime, new SteamGearRequest { Position = position.Value }));
        }

        private void ApplyJournalSteamGear(SteamGearPosition position)
        {
            MSTSLocomotive target = journalPlayback.ResolveController(Simulator);
            if (target is not MSTSSteamLocomotive steam || !SupportsJournalStationarySteamControls(steam))
                throw new InvalidDataException("Journal steam gear selection requires the original stationary Explore steam locomotive.");
            steam.ApplySteamGear(position);
        }

        public void RequestSteamFiremanAction(SteamFiremanAction action)
        {
            if (action == SteamFiremanAction.None || !Enum.IsDefined(action))
                throw new ArgumentOutOfRangeException(nameof(action));
            if (ResolveCabSwitchTarget() is not MSTSSteamLocomotive target)
                return;

            if (!executingReplay)
            {
                if (ReplayOwnsInput)
                    TakeOverReplay();
                bool supported = SupportsJournalStationarySteamControls(target);
                bool valid = double.IsFinite(Simulator.ClockTime);
                CapturePeriodicCabInput(target, supported, valid, supported && valid && PeriodicCommandJournalAcceptingInputs
                    ? new JournalSteamFiremanInput(Simulator.ClockTime) { Action = action } : null, nameof(RequestSteamFiremanAction));
            }
            ApplySteamFiremanAction(target, action);
            RecordAppliedReplayEntry(new ReplayEntry<SteamFiremanRequest>(Simulator.ClockTime, new SteamFiremanRequest { Action = action }));
        }

        private static void ApplySteamFiremanAction(MSTSLocomotive locomotive, SteamFiremanAction action)
        {
            if (locomotive is not MSTSSteamLocomotive target)
                throw new InvalidDataException("Steam fireman replay requires a steam locomotive.");

            switch (action)
            {
                case SteamFiremanAction.ShovelCoal:
                    target.FireShovelfull();
                    break;
                case SteamFiremanAction.StartAddingFuel:
                    target.AIFireOn();
                    break;
                case SteamFiremanAction.StopAddingFuel:
                    target.AIFireOff();
                    break;
                case SteamFiremanAction.Reset:
                    target.AIFireReset();
                    break;
                default:
                    throw new InvalidDataException("Unsupported steam fireman action.");
            }
        }

        private static void ApplyTrainBrakeEquipment(MSTSLocomotive target, TrainBrakeEquipmentAction action)
        {
            switch (action)
            {
                case TrainBrakeEquipmentAction.ApplyHandbrakes:
                case TrainBrakeEquipmentAction.ReleaseHandbrakes:
                    target.SetTrainHandbrake(action == TrainBrakeEquipmentAction.ApplyHandbrakes);
                    break;
                case TrainBrakeEquipmentAction.AdvanceRetainers:
                case TrainBrakeEquipmentAction.ResetRetainers:
                    target.SetTrainRetainers(action == TrainBrakeEquipmentAction.AdvanceRetainers);
                    break;
                case TrainBrakeEquipmentAction.ConnectHoses:
                case TrainBrakeEquipmentAction.DisconnectHoses:
                    target.BrakeHoseConnect(action == TrainBrakeEquipmentAction.ConnectHoses);
                    break;
                default:
                    throw new InvalidDataException("Replay contains an invalid train brake equipment request.");
            }
        }

        private static void ApplySander(MSTSLocomotive target, bool enabled)
        {
            if (!enabled || !target.Sander)
                target.Train.SignalEvent(enabled ? TrainEvent.SanderOn : TrainEvent.SanderOff);
        }

        private static void ApplyVacuumExhauster(MSTSLocomotive target, bool enabled)
        {
            if (!enabled || !target.VacuumExhausterPressed)
                target.Train.SignalEvent(enabled ? TrainEvent.VacuumExhausterOn : TrainEvent.VacuumExhausterOff);
        }

        /// <summary>Toggles the live water scoop and records the requested position for manual replay.</summary>
        public void ToggleWaterScoop()
        {
            MSTSLocomotive target = ResolveCabSwitchTarget();
            bool lowered = !target.WaterScoopDown;
            CaptureLiveCabSwitch(target, lowered ? CabSwitchAction.WaterScoopLowered : CabSwitchAction.WaterScoopRaised, nameof(ToggleWaterScoop));
            target.SetWaterScoop(lowered, Simulator.Confirmer);
            RecordAppliedReplayEntry(new ReplayEntry<WaterScoopRequest>(Simulator.ClockTime, new WaterScoopRequest { Lowered = lowered }));
        }

        private static void ApplyHeadlightRequest(MSTSLocomotive target, HeadlightAction action)
        {
            switch (action)
            {
                case HeadlightAction.Increase:
                    target.StepHeadlight(true);
                    break;
                case HeadlightAction.Decrease:
                    target.StepHeadlight(false);
                    break;
                case HeadlightAction.RailDriverSwitch:
                    target.ApplyRailDriverHeadlightSwitch();
                    break;
                default:
                    throw new InvalidDataException("Unknown headlight replay action.");
            }
        }

        private ILocomotivePowerSupply ResolveMasterKeyTarget() => ResolveCabSwitchTarget().LocomotivePowerSupply
            ?? throw new InvalidDataException("Master-key input requires a locomotive power supply.");

        private static void ApplyMasterKeyRequest(ILocomotivePowerSupply target, bool enabled)
            => target.HandleEvent(enabled ? PowerSupplyEvent.TurnOnMasterKey : PowerSupplyEvent.TurnOffMasterKey);

        private MSTSLocomotive ResolveCabSwitchTarget() => Simulator.PlayerLocomotive
            ?? throw new InvalidDataException("Cab switch input requires a player locomotive.");

        private void PrepareManualOnlyInput(string command)
        {
            if (executingReplay)
                return;
            brakeJournalRecording?.Invalidate("An unsupported command was applied.");
            InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedCommand, command);
            if (ReplayOwnsInput)
                TakeOverReplay();
        }

        /// <summary>Records the outcome of a live hold without restarting the controller.</summary>
        public void RecordCompletedTrainBrakeAdjustment(bool increase, float target, double startTime)
        {
            RecordAppliedReplayEntry(new ReplayEntry<TrainBrakeAdjustment>(startTime, new TrainBrakeAdjustment(increase, target)));
        }

        /// <summary>Records an already-applied direct input, not a continuous brake ramp.</summary>
        public void RecordAppliedTrainBrakeValue(float value)
        {
            RecordAppliedReplayEntry(new ReplayEntry<TrainBrakeValue>(Simulator.ClockTime, new TrainBrakeValue(value)));
        }

        internal void RecordManualThrottle(MSTSLocomotive locomotive, ThrottleReplayRequest request)
        {
            if (executingReplay)
                return;
            if (!ReferenceEquals(locomotive, Simulator.PlayerLocomotive) || !locomotive.ManualThrottleReplayAvailable || !request.PayloadValid())
            {
                MarkReplayHistoryUnavailable();
                return;
            }
            PrepareManualOnlyInput(nameof(RecordManualThrottle));
            RecordAppliedReplayEntry(new ReplayEntry<ThrottleReplayRequest>(Simulator.ClockTime, request));
        }

        private void RecordAppliedReplayEntry(IReplayEntry entry)
        {
            if (executingReplay)
                return;
            if (ReplayOwnsInput)
                TakeOverReplay();
            AppendManualHistory(entry);
        }

        private void AppendManualHistory(IReplayEntry entry)
        {
            if (JournalOnlyReplay || manualHistoryState == ManualHistoryState.Overflowed)
                return;
            if (ReplayHistory.Count >= ReplayFile.MaxEntries)
            {
                manualHistoryState = ManualHistoryState.Overflowed;
                ReplayHistory = new Collection<IReplayEntry>();
                Trace.TraceWarning($"Manual replay history exceeded {ReplayFile.MaxEntries} entries; subsequent saves will not have a replay companion.");
                return;
            }
            ReplayHistory.Add(entry);
        }

        /// <summary>Begins a loaded replay and freezes its end and exclusive pause-before-end boundary.</summary>
        public void BeginReplay(bool pauseBeforeEnd, double pauseDurationSeconds)
        {
            ValidateCameraReplayCompatibility();
            InterruptReplayMovingTable();
            InterruptReplayRefill();
            InterruptReplayThrottle();
            InterruptReplayGearBox();
            InterruptReplayEngineBrake();
            InterruptReplayBrakemanBrake();
            InterruptReplayDynamicBrake();
            InterruptReplaySteamHandles();
            InterruptReplayPowerButtons();
            InterruptReplayCabButtons();
            ReleaseReplaySpeedPreset();
            ReleaseReplayAuxiliaryCruiseButtons();
            InterruptReplayCabMultiPosition();
            InterruptReplayCruiseControl();
            InterruptReplayAlerter();
            InterruptReplayTcsButtons();
            replayTcsTarget = Simulator.PlayerLocomotive?.TrainControlSystem;
            ReleaseReplayOdometerReset();
            recoveryBranchSelections = null;
            brakeJournalRecording?.Invalidate("Manual replay was started.");
            InvalidatePeriodicCommandJournal(CommandJournalStopReason.ReplayStarted);
            journalPlayback = null;
            BeginReplay(Simulator.PendingReplayEntries, pauseBeforeEnd, pauseDurationSeconds);
        }

        private void BeginReplay(ReplayEntryBuffer commands, bool pauseBeforeEnd, double pauseDurationSeconds)
        {
            ArgumentNullException.ThrowIfNull(commands);
            if (!double.IsFinite(pauseDurationSeconds) || pauseDurationSeconds < 0)
                throw new ArgumentOutOfRangeException(nameof(pauseDurationSeconds));
            if (!double.IsFinite(Simulator.ClockTime) || commands.Any(command => !double.IsFinite(command.ClockTime)))
                throw new ArgumentException("Replay clock and command times must be finite.", nameof(commands));

            ReleaseJournalPlaybackData();
            replayCommands = commands;
            recordedJournalPlayback = null;
            replayStarted = true;
            manuallySuspended = false;
            failed = false;
            clockDiscontinuity = false;
            completionReported = false;
            ReplayComplete = false;
            pendingClockSeconds = 0;
            waitStarted = null;
            waitingCommand = null;
            workBudgetPending = false;
            ReplayCutoff = false;
            ReplayEndsAt = commands.Count == 0 ? Simulator.ClockTime : commands.Max(command => command.ClockTime);
            cutoffClock = Math.Max(Simulator.ClockTime, ReplayEndsAt - pauseDurationSeconds);
            cutoffEnabled = pauseBeforeEnd && commands.Count > 0;
            PauseState = cutoffEnabled ? ReplayPauseState.Before : ReplayPauseState.Done;
            Status = ReplayPlaybackState.Running;
            if (commands.Count == 0)
                CompleteReplay();
        }

        /// <summary>Abandons unapplied commands and debt, releasing only the cutoff's pause.</summary>
        public void TakeOverReplay()
        {
            ReleaseJournalPlaybackData();
            InterruptReplayMovingTable();
            InterruptReplayRefill();
            InterruptReplayThrottle();
            InterruptReplayGearBox();
            InterruptReplayEngineBrake();
            InterruptReplayBrakemanBrake();
            InterruptReplayDynamicBrake();
            InterruptReplaySteamHandles();
            InterruptReplayPowerButtons();
            InterruptReplayCabButtons();
            ReleaseReplaySpeedPreset();
            ReleaseReplayAuxiliaryCruiseButtons();
            InterruptReplayCabMultiPosition();
            InterruptReplayCruiseControl();
            InterruptReplayAlerter();
            InterruptReplayTcsButtons();
            ReleaseReplayOdometerReset();
            recoveryBranchSelections = null;
            journalPlayback = null;
            recordedJournalPlayback = null;
            foreach (ScriptedBrakeController controller in EnumerateTrainBrakeControllers())
                controller.InterruptReplayTrainBrake();
            replayCommands?.Clear();
            replayStarted = false;
            if (Simulator.ActivityRun?.PendingEvent == true)
                Simulator.GamePaused = true;
            else if (ReplayCutoff && !manuallySuspended)
                Simulator.GamePaused = false;
            cutoffEnabled = false;
            ReplayCutoff = false;
            failed = false;
            clockDiscontinuity = false;
            pendingClockSeconds = 0;
            workBudgetPending = false;
            waitingCommand = null;
            waitStarted = null;
            ReplayComplete = false;
            PauseState = ReplayPauseState.Done;
            Status = ReplayPlaybackState.Inactive;
        }

        private void ReleaseReplayOdometerReset()
        {
            if (replayOdometerResetTarget == null)
                return;
            replayOdometerResetTarget.OdometerReset(false);
            if (replayOdometerResetTarget == Simulator.PlayerLocomotive && replayOdometerResetTarget.Train != null)
                AppendManualHistory(CreateOdometerResetEntry(OdometerResetEdge.Release));
            else
                MarkManualHistoryIncomplete();
            replayOdometerResetTarget = null;
        }

        private void InterruptReplayThrottle()
        {
            if (replayThrottleMotion != null)
            {
                if (replayThrottleMotion.UpdateValue != 0)
                    MarkManualHistoryIncomplete();
                replayThrottleMotion.StopIncrease(); // Either stop method clears the controller's movement without input effects.
                replayThrottleMotion = null;
            }
        }

        private void InterruptReplayEngineBrake()
        {
            if (replayEngineBrakeMotion == null)
                return;
            if (replayEngineBrakeMotion.UpdateValue != 0)
            {
                MarkManualHistoryIncomplete();
                replayEngineBrakeMotion.StopIncrease();
            }
            replayEngineBrakeMotion = null;
        }

        private void InterruptReplayDynamicBrake()
        {
            if (replayDynamicBrakeMotion != null && replayDynamicBrakeMotion.UpdateValue != 0)
            {
                MarkManualHistoryIncomplete();
                replayDynamicBrakeMotion.StopIncrease();
            }
            replayDynamicBrakeMotion = null;
        }

        private IEnumerable<ScriptedBrakeController> EnumerateTrainBrakeControllers()
        {
            if (Simulator.Trains != null)
            {
                foreach (Train train in Simulator.Trains)
                {
                    foreach (TrainCar car in train.Cars)
                    {
                        if (car is MSTSLocomotive locomotive && locomotive.TrainBrakeController != null)
                            yield return locomotive.TrainBrakeController;
                    }
                }
            }
            if (Simulator.PlayerLocomotive?.TrainBrakeController != null)
                yield return Simulator.PlayerLocomotive.TrainBrakeController;
        }

        /// <summary>Disables the frozen cutoff while retaining the suffix, debt, and independent manual suspension.</summary>
        public void ContinueReplay()
        {
            if (journalPlayback != null && cutoffEnabled)
                return; // Recovery stages only the exclusive prefix; this endpoint requires takeover.
            cutoffEnabled = false;
            ReplayCutoff = false;
            PauseState = ReplayPauseState.Done;
            RefreshStatus();
        }

        /// <summary>Suspends replay without taking ownership of native activity pauses or accepting more elapsed time.</summary>
        public void SuspendReplay()
        {
            manuallySuspended = true;
            RefreshStatus();
        }

        /// <summary>Releases only replay's manual suspension; pending native events remain paused.</summary>
        public void ResumeReplay()
        {
            manuallySuspended = false;
            RefreshStatus();
        }

        private void RefreshStatus()
        {
            if (!replayStarted)
                Status = ReplayPlaybackState.Inactive;
            else if (failed)
                Status = ReplayPlaybackState.Failed;
            else if (clockDiscontinuity)
                Status = ReplayPlaybackState.Blocked;
            else if (completionReported)
                Status = ReplayPlaybackState.Complete;
            else if (ReplayCutoff)
                Status = ReplayPlaybackState.Cutoff;
            else if (manuallySuspended)
                Status = ReplayPlaybackState.Suspended;
            else if (waitingCommand != null)
                Status = ReplayPlaybackState.Waiting;
            else if (!completionReported)
                Status = ReplayPlaybackState.Running;
        }

        /// <summary>Schedules native work at command boundaries. Accepted debt is retained exactly once.</summary>
        internal ReplayUpdateResult Update(double elapsedClockSeconds, ReplayWaitMode waitMode, Action<double> nativeStep)
        {
            try
            {
                return UpdateReplayAndSimulation(elapsedClockSeconds, waitMode, nativeStep);
            }
            catch when (journalWindowReader != null)
            {
                AbortJournalPlayback();
                throw;
            }
        }

        private ReplayUpdateResult UpdateReplayAndSimulation(double elapsedClockSeconds, ReplayWaitMode waitMode, Action<double> nativeStep)
        {
            if (!double.IsFinite(elapsedClockSeconds) || elapsedClockSeconds < 0)
                throw new ArgumentOutOfRangeException(nameof(elapsedClockSeconds));
            if (waitMode is not ReplayWaitMode.RealTime and not ReplayWaitMode.Accelerated)
                throw new ArgumentOutOfRangeException(nameof(waitMode));
            ArgumentNullException.ThrowIfNull(nativeStep);
            double initialGameTime = Simulator.GameTime;
            if (!ReplayActive)
            {
                if (journalPlayback != null)
                    return Result(initialGameTime);
                brakeJournalRecording?.ObserveBoundary(Simulator);
                ObservePeriodicCommandBoundary(periodicCommandClock);
                double expectedClock = Simulator.ClockTime + elapsedClockSeconds;
                AdvancePeriodicJournalStep(elapsedClockSeconds, expectedClock, nativeStep);
                if (Simulator.ClockTime != expectedClock)
                    brakeJournalRecording?.Invalidate("Native simulation changed the clock outside the journal timeline.");
                brakeJournalRecording?.ObserveBoundary(Simulator);
                CommitPeriodicJournalBoundary(expectedClock);
                return new ReplayUpdateResult(Simulator.GameTime - initialGameTime, 0, Status, false);
            }

            workBudgetPending = false;
            RefreshStatus();
            if (failed || clockDiscontinuity || manuallySuspended || ReplayCutoff)
                return Result(initialGameTime);

            if (recordedJournalPlayback != null)
                return UpdateRecordedJournal(elapsedClockSeconds, waitMode, nativeStep, initialGameTime);

            if (waitingCommand == null && !Simulator.GamePaused)
            {
                if (journalPlayback != null)
                    elapsedClockSeconds = Math.Min(elapsedClockSeconds, Math.Max(0, ReplayEndsAt - Simulator.ClockTime - pendingClockSeconds));
                if (!double.IsFinite(pendingClockSeconds + elapsedClockSeconds))
                    throw new ArgumentOutOfRangeException(nameof(elapsedClockSeconds));
                pendingClockSeconds += elapsedClockSeconds;
            }

            int commandsRemaining = commandBudget;
            int stepsRemaining = nativeStepBudget;
            int framesRemaining = journalFrameBudget;
            while (true)
            {
                if (!DispatchDueCommands(waitMode, ref commandsRemaining))
                    break;
                if (replayCommands.Count == 0 && journalWindowReader != null && !journalWindowReader.Finished)
                {
                    if (!TryLoadJournalChunk(ref framesRemaining))
                        break;
                    continue;
                }
                if (replayCommands.Count == 0 && pendingClockSeconds == 0)
                {
                    CompleteReplay();
                    break;
                }
                if (Simulator.GamePaused)
                {
                    Status = ReplayPlaybackState.Blocked;
                    break;
                }
                if (pendingClockSeconds == 0)
                    break;
                if (stepsRemaining-- == 0)
                {
                    workBudgetPending = true;
                    break;
                }

                double step = pendingClockSeconds;
                if (replayCommands.Count > 0)
                    step = Math.Min(step, Math.Max(0, replayCommands[0].ClockTime - Simulator.ClockTime));
                if (cutoffEnabled)
                    step = Math.Min(step, Math.Max(0, cutoffClock - Simulator.ClockTime));
                double beforeGameTime = Simulator.GameTime;
                double beforeClockTime = Simulator.ClockTime;
                failed = true;
                Status = ReplayPlaybackState.Failed;
                executingReplay = true;
                try
                {
                    if (journalPlayback != null)
                        slipperyTrackReplayMode = SlipperyTrackReplayMode.Legacy;
                    nativeStep(step);
                }
                finally
                {
                    ClearStagedSlipperyTrackDraws();
                    executingReplay = false;
                }
                double consumed = Simulator.GameTime - beforeGameTime;
                failed = false;
                Status = ReplayPlaybackState.Running;
                if (!double.IsFinite(Simulator.ClockTime) || !double.IsFinite(consumed)
                    || consumed <= 0 || Simulator.GameTime != beforeGameTime + step || Simulator.ClockTime != beforeClockTime + step)
                {
                    if (double.IsFinite(consumed))
                        pendingClockSeconds = Math.Max(0, pendingClockSeconds - Math.Max(0, consumed));
                    clockDiscontinuity = true;
                    Status = ReplayPlaybackState.Blocked;
                    break;
                }
                // Compare each clock at its own scale, then retire the submitted interval rather than a differently rounded clock difference.
                pendingClockSeconds = Math.Max(0, pendingClockSeconds - step);
            }
            return Result(initialGameTime);
        }

        private ReplayUpdateResult Result(double initialGameTime)
        {
            double pending = recordedJournalPlayback == null ? pendingClockSeconds : Math.Max(0, recordedJournalPlayback.RequestedClock - ReplayPosition);
            return new ReplayUpdateResult(Simulator.GameTime - initialGameTime, pending, Status, workBudgetPending);
        }

        /// <summary>
        /// Replays any commands that have become due.
        /// Issues commands from the pendingReplayEntries at the same time that they were originally issued.
        /// <para>
        /// Assumes pendingReplayEntries is already sorted by time.
        /// </para>
        /// </summary>
        public void Update(ReplayEntryBuffer pendingReplayEntries)
        {
            ArgumentNullException.ThrowIfNull(pendingReplayEntries, nameof(pendingReplayEntries));
            if (!replayStarted || !ReferenceEquals(replayCommands, pendingReplayEntries))
            {
                ValidateCameraReplayCompatibility();
                BeginReplay(pendingReplayEntries, false, 0);
            }
            workBudgetPending = false;
            if (recordedJournalPlayback != null)
                return;
            int remaining = commandBudget;
            if (DispatchDueCommands(ReplayWaitMode.RealTime, ref remaining) && replayCommands.Count == 0 && pendingClockSeconds == 0)
                CompleteReplay();
        }

        private bool DispatchDueCommands(ReplayWaitMode waitMode, ref int remaining)
        {
            while (true)
            {
                RefreshStatus();
                if (failed || clockDiscontinuity || manuallySuspended || ReplayCutoff)
                    return false;
                if (cutoffEnabled && ReplayPosition >= cutoffClock)
                {
                    if (recordedJournalPlayback?.UsesJournalTime == true)
                        ReplayEndsAt = Simulator.ClockTime;
                    ReplayCutoff = true;
                    PauseState = ReplayPauseState.Due;
                    Status = ReplayPlaybackState.Cutoff;
                    ReleaseJournalPlaybackData();
                    return false;
                }
                if (replayCommands.Count == 0 || (recordedJournalPlayback != null && !recordedJournalPlayback.InputDue))
                    return true;
                IReplayEntry command = replayCommands[0];
                ActivityAcknowledgementRequest acknowledgement = command switch
                {
                    ReplayEntry<ActivityAcknowledgementRequest> replay => replay.Payload,
                    ActivityAcknowledgementInput journal => journal.Request,
                    _ => null,
                };
                bool nativeResume = command switch
                {
                    ReplayEntry<ActivityAcknowledgementRequest> => CanReplayAcknowledgeActivity(acknowledgement),
                    ActivityAcknowledgementInput => CanReplayJournalActivityAcknowledgement(acknowledgement),
                    _ => false,
                };
                bool recordedJournalInput = recordedJournalPlayback != null && command is IJournalInput;
                bool skippedCamera = CameraReplaySuspended && command is ReplayEntry<CameraReplayRequest> presentation
                    && presentation.Payload?.Action is CameraReplayAction action && action is not (CameraReplayAction.EnterCab or CameraReplayAction.LeaveCab);
                if (Simulator.GamePaused && !nativeResume && !recordedJournalInput && !skippedCamera && command is not JournalPlaybackBoundary)
                {
                    Status = ReplayPlaybackState.Blocked;
                    return false;
                }
                double margin = Simulator.GamePaused && nativeResume ? 0.5 : 0;
                bool splitJournal = recordedJournalPlayback?.UsesJournalTime == true;
                if (splitJournal && command.ClockTime != Simulator.ClockTime)
                {
                    failed = true;
                    Status = ReplayPlaybackState.Failed;
                    throw new InvalidDataException("The route clock does not match its recorded journal boundary.");
                }
                if (!splitJournal && command.ClockTime > Simulator.ClockTime + margin)
                {
                    if (Simulator.GamePaused)
                        Status = ReplayPlaybackState.Blocked;
                    return !Simulator.GamePaused;
                }
                // The native acknowledgment tolerance never admits a command on or beyond the exclusive cutoff.
                if (cutoffEnabled && !splitJournal && command.ClockTime >= cutoffClock)
                {
                    if (Simulator.GamePaused)
                        Status = ReplayPlaybackState.Blocked;
                    return !Simulator.GamePaused;
                }
                if (remaining == 0)
                {
                    workBudgetPending = true;
                    return false;
                }
                double pauseDuration = nativeResume ? acknowledgement.PauseDurationSeconds.GetValueOrDefault() : 0;
                if (waitMode == ReplayWaitMode.RealTime && pauseDuration > 0)
                {
                    if (!double.IsFinite(pauseDuration))
                    {
                        failed = true;
                        Status = ReplayPlaybackState.Failed;
                        throw new InvalidDataException("Replay pause duration must be finite.");
                    }
                    if (!ReferenceEquals(waitingCommand, command))
                    {
                        waitingCommand = command;
                        waitStarted = Stopwatch.GetTimestamp();
                    }
                    if (Stopwatch.GetElapsedTime(waitStarted.Value).TotalSeconds < pauseDuration)
                    {
                        Status = ReplayPlaybackState.Waiting;
                        return false;
                    }
                }

                remaining--;
                waitingCommand = null;
                waitStarted = null;
                double beforeClock = Simulator.ClockTime;
                failed = true;
                Status = ReplayPlaybackState.Failed;
                executingReplay = true;
                try
                {
                    switch (command)
                    {
                        case ReplayEntry<TrainBrakeAdjustment> adjustment:
                            TrainBrakeHandler.ApplyAdjustment(Simulator.PlayerLocomotive, adjustment.Payload);
                            break;
                        case ReplayEntry<TrainBrakeValue> value:
                            TrainBrakeHandler.ApplyValue(Simulator.PlayerLocomotive, value.Payload);
                            break;
                        case ReplayEntry<WiperState> wiper:
                            WiperStateHandler.ApplyWiperState(ResolveCabSwitchTarget(), wiper.Payload);
                            break;
                        case ReplayEntry<CabLightState> light:
                            ResolveCabSwitchTarget().SetCabLightState(light.Payload.Enabled);
                            break;
                        case ReplayEntry<GenericCabItemState> item:
                            ResolveCabSwitchTarget().SetGenericCabItemState(item.Payload.Item, item.Payload.Enabled);
                            break;
                        case ReplayEntry<MasterKeyRequest> masterKey:
                            ApplyMasterKeyRequest(ResolveMasterKeyTarget(), masterKey.Payload.Enabled);
                            break;
                        case ReplayEntry<OdometerDirectionRequest> odometer:
                            MSTSLocomotive odometerTarget = ResolveCabSwitchTarget();
                            if (odometerTarget.Train == null)
                                throw new InvalidDataException("Odometer playback requires a player train.");
                            odometerTarget.SetOdometerDirection(odometer.Payload.CountingUp);
                            break;
                        case ReplayEntry<HeadlightRequest> headlight:
                            ApplyHeadlightRequest(ResolveCabSwitchTarget(), headlight.Payload.Action);
                            break;
                        case ReplayEntry<OdometerResetRequest> odometerReset:
                            ApplyReplayOdometerReset(ResolveCabSwitchTarget(), odometerReset.Payload.Edge switch
                            {
                                OdometerResetEdge.Press => true,
                                OdometerResetEdge.Release => false,
                                _ => throw new InvalidDataException("Unknown odometer reset replay edge."),
                            });
                            break;
                        case ReplayEntry<ManualBellRequest> bell:
                            ResolveCabSwitchTarget().ManualBell = bell.Payload.Enabled ?? throw new InvalidDataException("Manual bell replay requires a requested state.");
                            break;
                        case ReplayEntry<WaterScoopRequest> scoop:
                            ResolveCabSwitchTarget().SetWaterScoop(scoop.Payload.Lowered ?? throw new InvalidDataException("Water scoop replay requires a requested position."), Simulator.Confirmer);
                            break;
                        case ReplayEntry<SanderRequest> sander:
                            ApplySander(ResolveTrainSwitchTarget(), sander.Payload.Enabled ?? throw new InvalidDataException("Sander replay requires a requested state."));
                            break;
                        case ReplayEntry<VacuumExhausterRequest> exhauster:
                            ApplyVacuumExhauster(ResolveTrainSwitchTarget(), exhauster.Payload.Enabled ?? throw new InvalidDataException("Vacuum exhauster replay requires a requested state."));
                            break;
                        case ReplayEntry<PantographRequest> pantograph:
                            ApplyPantograph(ResolveTrainSwitchTarget(), pantograph.Payload.Number, pantograph.Payload.Raised ?? throw new InvalidDataException("Pantograph replay requires a requested position."));
                            break;
                        case ReplayEntry<TrainBrakeEquipmentRequest> equipment:
                            ApplyTrainBrakeEquipment(ResolveTrainSwitchTarget(), equipment.Payload.Action);
                            break;
                        case ReplayEntry<BrakeInitializationRequest>:
                            ResolveTrainSwitchTarget().Train.UnconditionalInitializeBrakes();
                            break;
                        case ReplayEntry<SteamValveRequest> valve:
                            ApplySteamValve(ResolveCabSwitchTarget(), valve.Payload.Valve,
                                valve.Payload.Open ?? throw new InvalidDataException("Steam valve replay requires a requested position."));
                            break;
                        case ReplayEntry<SteamFiringRequest> firing:
                            ApplySteamFiringControl(ResolveCabSwitchTarget(), firing.Payload.Control,
                                firing.Payload.Enabled ?? throw new InvalidDataException("Steam firing replay requires a requested position."));
                            break;
                        case ReplayEntry<SteamFiremanRequest> fireman:
                            ApplySteamFiremanAction(ResolveCabSwitchTarget(), fireman.Payload.Action);
                            break;
                        case ReplayEntry<SteamGearRequest> gear:
                            if (ResolveCabSwitchTarget() is not MSTSSteamLocomotive steam || !gear.Payload.Position.HasValue)
                                throw new InvalidDataException("Steam gear replay requires a steam locomotive and a requested position.");
                            steam.ApplySteamGear(gear.Payload.Position.Value);
                            break;
                        case ReplayEntry<SteamHandleRequest> handle:
                            ApplySteamHandle(handle.Payload);
                            break;
                        case ReplayEntry<TractionSwitchRequest> traction:
                            ApplyReplayTractionSwitch(traction.Payload);
                            break;
                        case ReplayEntry<PlayerPowerRequest> power:
                            ApplyReplayPlayerPower(power.Payload);
                            break;
                        case ReplayEntry<CabButtonRequest> cabButton:
                            ApplyReplayCabButton(cabButton.Payload);
                            break;
                        case ReplayEntry<SafetyControlRequest> safetyControl:
                            ApplyReplaySafetyControl(safetyControl.Payload);
                            break;
                        case ReplayEntry<TcsControlRequest> tcsControl:
                            ApplyReplayTcsControl(tcsControl.Payload);
                            break;
                        case ReplayEntry<DistributedPowerRequest> distributedPower:
                            ApplyReplayDistributedPower(distributedPower.Payload);
                            break;
                        case ReplayEntry<CarOperationRequest> carOperation:
                            ApplyReplayCarOperation(carOperation.Payload);
                            break;
                        case ReplayEntry<EndOfTrainControlRequest> endOfTrain:
                            ApplyReplayEndOfTrainControl(endOfTrain.Payload);
                            break;
                        case ReplayEntry<OutOfControlResetRequest> reset:
                            ApplyReplayOutOfControlReset(reset.Payload);
                            break;
                        case ReplayEntry<JunctionSwitchRequest> junction:
                            ApplyReplayJunctionSwitch(junction.Payload);
                            break;
                        case ReplayEntry<MovingTableReplayRequest> movingTable:
                            ApplyReplayMovingTable(movingTable.Payload);
                            break;
                        case ReplayEntry<RefillRequest> refill:
                            ApplyReplayRefill(refill.Payload);
                            break;
                        case ReplayEntry<ActivityAcknowledgementRequest> activity:
                            ApplyReplayActivityAcknowledgement(activity.Payload);
                            break;
                        case ActivityAcknowledgementInput activity:
                            ApplyJournalActivityAcknowledgement(activity);
                            break;
                        case ReplayEntry<CabChangeRequest> cabChange:
                            ApplyReplayCabChange(cabChange.Payload);
                            break;
                        case ReplayEntry<UncoupleRequest> uncouple:
                            ApplyReplayUncouple(uncouple.Payload);
                            break;
                        case ReplayEntry<EndOfTrainMountRequest> mount:
                            ApplyReplayEndOfTrainMount(mount.Payload);
                            break;
                        case ReplayEntry<ThrottleReplayRequest> throttleRequest:
                            MSTSLocomotive throttleTarget = Simulator.PlayerLocomotive;
                            if (throttleTarget?.ManualThrottleReplayAvailable != true || throttleRequest.Payload?.PayloadValid() != true)
                                throw new InvalidDataException("Manual throttle replay requires a valid request and a standalone throttle.");
                            throttleTarget.ApplyManualThrottle(throttleRequest.Payload);
                            replayThrottleMotion = throttleTarget.ThrottleController.UpdateValue != 0 ? throttleTarget.ThrottleController : null;
                            break;
                        case ReplayEntry<BrakeHandleRequest> brakeHandle:
                            ApplyManualBrakeHandle(brakeHandle.Payload);
                            break;
                        case ReplayEntry<CameraReplayRequest> camera:
                            switch (camera.Payload.Action)
                            {
                                case CameraReplayAction.EnterCab:
                                    Simulator.PlayerIsInCab = true;
                                    break;
                                case CameraReplayAction.LeaveCab:
                                    Simulator.PlayerIsInCab = false;
                                    break;
                                default:
                                    if (!CameraReplaySuspended)
                                        Simulator.ApplyCameraPresentation(camera.Payload, camera.ClockTime);
                                    break;
                            }
                            break;
                        case ReplayEntry<TrainDoorRequest> doors:
                            ResolveTrainSwitchTarget().Train.SetDoors(
                                doors.Payload.Side ?? throw new InvalidDataException("Door replay requires a train side."),
                                doors.Payload.Open ?? throw new InvalidDataException("Door replay requires a requested position."), broadcast: false);
                            break;
                        case ReplayThrottlePercentInput throttle:
                            if (!CanReplayThrottle(Simulator.PlayerLocomotive))
                                throw new InvalidDataException("Manual replay requires the original idle standalone throttle.");
                            Simulator.PlayerLocomotive.ApplyThrottlePercentWithSound(throttle.Percent);
                            break;
                        case JournalBrakeInput input:
                            TrainBrakeHandler.ApplyJournalInput(journalPlayback.ResolveController(Simulator), input);
                            break;
                        case JournalThrottlePercentInput input:
                            MSTSLocomotive analogTarget = journalPlayback.ResolveThrottleTarget(Simulator);
                            if (analogTarget.ThrottleController.UpdateValue != 0)
                                throw new InvalidDataException("Analog throttle playback requires an idle controller.");
                            analogTarget.ApplyThrottlePercentWithSound(input.Percent);
                            break;
                        case JournalThrottleValueInput input:
                            MSTSLocomotive cabThrottleTarget = journalPlayback.ResolveThrottleTarget(Simulator);
                            if (!CanJournalThrottleValue(cabThrottleTarget))
                                throw new InvalidDataException("Cab throttle playback requires an idle standalone diesel controller and built-in train control.");
                            cabThrottleTarget.ApplyThrottleValue(input.Value, false);
                            break;
                        case CruiseCabThrottleInput input:
                            ApplyJournalCruiseCabThrottle(input);
                            break;
                        case DirectCruiseInput input:
                            ApplyJournalDirectCruise(input);
                            break;
                        case CombinedAirBrakeInput input:
                            ApplyJournalCombinedAirBrake(input);
                            break;
                        case CombinedDynamicBrakeInput input:
                            ApplyJournalCombinedDynamicBrake(input);
                            break;
                        case CruiseControlInput input:
                            ApplyJournalCruiseControl(input);
                            break;
                        case CruiseCabAdjustmentInput input:
                            ApplyJournalCruiseCabAdjustment(input);
                            break;
                        case CruiseAuxiliaryInput input:
                            ApplyJournalCruiseAuxiliary(input);
                            break;
                        case AdhesionInput input:
                            ApplyJournalAdhesion(input);
                            break;
                        case CabMultiPositionInput input:
                            ApplyJournalCabMultiPosition(input);
                            break;
                        case JournalGearBoxValueInput input:
                            ApplyJournalGearBoxValue(input);
                            break;
                        case JournalGearBoxKeyInput input:
                            ApplyJournalGearBoxKey(input);
                            break;
                        case JournalSteamValveInput input:
                            ApplyJournalSteamValve(input.Request);
                            break;
                        case JournalSteamGearInput input:
                            ApplyJournalSteamGear(input.Position.Value);
                            break;
                        case JournalSteamFiringInput input:
                            ApplyJournalSteamFiring(input.Request);
                            break;
                        case JournalSteamFiremanInput input:
                            MSTSLocomotive firemanTarget = journalPlayback.ResolveController(Simulator);
                            if (!SupportsJournalStationarySteamControls(firemanTarget))
                                throw new InvalidDataException("Journal steam fireman input requires the original stationary Explore steam locomotive.");
                            ApplySteamFiremanAction(firemanTarget, input.Action);
                            break;
                        case JournalSteamBlowerInput input:
                            ApplyJournalSteamHandle(input.Request);
                            break;
                        case JournalSteamInjectorFlowInput input:
                            ApplyJournalSteamHandle(input.Request);
                            break;
                        case JournalSteamFiringRateInput input:
                            ApplyJournalSteamHandle(input.Request);
                            break;
                        case JournalSteamCabHandleInput input:
                            ApplyJournalSteamHandle(input.Request);
                            break;
                        case ThrottleKeyInput or ThrottleToZeroInput:
                            MSTSLocomotive motionTarget = journalPlayback?.ResolveThrottleTarget(Simulator) ?? Simulator.PlayerLocomotive;
                            if (!SupportsRecordedThrottle(motionTarget))
                                throw new InvalidDataException("Throttle motion playback requires the original standalone throttle.");
                            if (command is ThrottleKeyInput key)
                                motionTarget.ApplyStandaloneThrottleKey(key.Increase, key.Pressed);
                            else
                                motionTarget.ApplyThrottleToZero(0f);
                            replayThrottleMotion = motionTarget.ThrottleController.UpdateValue != 0 ? motionTarget.ThrottleController : null;
                            break;
                        case ReverserStepInput reverser:
                            MSTSLocomotive reverserTarget = journalPlayback?.ResolveController(Simulator) ?? Simulator.PlayerLocomotive;
                            if (!SupportsRecordedReverser(reverserTarget) || !reverserTarget.CanApplyReverserStep(reverser.Direction))
                                throw new InvalidDataException("Reverser playback requires an adjacent step on the original discrete reverser.");
                            reverserTarget.ApplyReverserStep(reverser.Direction);
                            break;
                        case ReplayEntry<ReverserRequest> reverserRequest:
                            MSTSLocomotive manualReverserTarget = ResolveCabSwitchTarget();
                            if (!MatchesDiscreteReverserTarget(manualReverserTarget, reverserRequest.Payload))
                                throw new InvalidDataException("Manual reverser playback requires the recorded discrete reverser on the original player lead.");
                            manualReverserTarget.ApplyReverserRequest(reverserRequest.Payload.Forward.Value);
                            break;
                        case EngineBrakeKeyInput engineBrake:
                            MSTSLocomotive brakeTarget = journalPlayback?.ResolveEngineBrakeTarget(Simulator) ?? Simulator.PlayerLocomotive;
                            if (!SupportsRecordedEngineBrake(brakeTarget))
                                throw new InvalidDataException("Independent brake playback requires the original built-in controller without cruise control.");
                            RequireReplayBrakeMotionTarget(brakeTarget);
                            brakeTarget.ApplyEngineBrakeKey(engineBrake.Increase, engineBrake.Pressed);
                            replayEngineBrakeMotion = brakeTarget.EngineBrakeController.UpdateValue != 0 ? brakeTarget.EngineBrakeController : null;
                            break;
                        case DynamicBrakeKeyInput dynamicBrake:
                            MSTSLocomotive dynamicTarget = journalPlayback?.ResolveDynamicBrakeTarget(Simulator) ?? Simulator.PlayerLocomotive;
                            if (!SupportsRecordedDynamicBrake(dynamicTarget))
                                throw new InvalidDataException("Dynamic brake playback requires the original standalone controller.");
                            RequireReplayBrakeMotionTarget(dynamicTarget);
                            if (dynamicTarget.DynamicBrakeInterventionActive || (Simulator.ActivityType != ActivityType.Activity
                                && !dynamicTarget.CanApplyDynamicBrakeKey(dynamicBrake.Increase, dynamicBrake.Pressed)))
                                throw new InvalidDataException(FormattableString.Invariant($"Dynamic brake cannot apply key edge at {dynamicBrake.ClockTime:R}: increase={dynamicBrake.Increase}, pressed={dynamicBrake.Pressed}, engaged={dynamicTarget.DynamicBrake}, brake={dynamicTarget.DynamicBrakePercent:R}, throttle={dynamicTarget.ThrottlePercent:R}, intervention={dynamicTarget.DynamicBrakeIntervention:R}."));
                            dynamicTarget.ApplyDynamicBrakeKey(dynamicBrake.Increase, dynamicBrake.Pressed);
                            replayDynamicBrakeMotion = dynamicTarget.DynamicBrakeController.UpdateValue != 0 ? dynamicTarget.DynamicBrakeController : null;
                            break;
                        case NotchedDynamicBrakeKeyInput notchedBrake:
                            MSTSLocomotive notchedTarget = journalPlayback.ResolveDynamicBrakeTarget(Simulator);
                            if (!SupportsRecordedNotchedDynamicBrake(notchedTarget) || notchedTarget.DynamicBrakeInterventionActive
                                || notchedTarget.DynamicBrakeDelayS != notchedBrake.EngagementDelay)
                                throw new InvalidDataException("Notched dynamic brake playback requires the recorded standalone controller and engagement delay.");
                            RequireReplayBrakeMotionTarget(notchedTarget);
                            // Even an idle release can reset vigilance on the native notched path.
                            notchedTarget.ApplyDynamicBrakeKey(notchedBrake.Increase, notchedBrake.Pressed);
                            break;
                        case JournalPlaybackBoundary:
                            _ = journalPlayback.ResolveController(Simulator);
                            break;
                        case JournalSlipperyTrackDraw draw:
                            if (recordedJournalPlayback?.CapturesSlipperyTrackDraws != true || !recordedJournalPlayback.HasNextStep)
                                throw new InvalidDataException("Slippery-track draw does not have a capture-capable native step.");
                            stagedSlipperyTrackDraws.Add(draw);
                            break;
                        case ExploreWeatherInput weather:
                            ApplyRecordedExploreWeather(weather);
                            break;
                        case RouteClockShiftInput clockShift:
                            ApplyJournalRouteClockShift(clockShift);
                            break;
                        case JournalWeatherLimitation limitation:
                            ApplyRecordedWeatherLimitation(limitation);
                            break;
                        case VigilanceButtonInput vigilanceButton:
                            ApplyJournalVigilanceButton(vigilanceButton);
                            break;
                        case CabSwitchInput cabSwitch:
                            ApplyJournalCabSwitch(cabSwitch);
                            break;
                        case JunctionSwitchInput junction:
                            _ = journalPlayback.ResolveController(Simulator);
                            ApplyReplayJunctionSwitch(junction.Request);
                            break;
                        case ExplorerSignalInput signal:
                            _ = journalPlayback.ResolveController(Simulator);
                            ApplyJournalExplorerSignalRequest(signal);
                            break;
                        case CarOperationInput carOperation:
                            ApplyJournalCarOperation(carOperation.Request);
                            break;
                        case ReverserPositionInput reverserPosition:
                            ApplyJournalReverserPosition(reverserPosition.Direction);
                            break;
                        case PantographInput pantograph:
                            ApplyJournalPantograph(pantograph.Request);
                            break;
                        case TractionSwitchInput traction:
                            ApplyJournalTractionSwitch(traction.Request);
                            break;
                        case ImmediateRefillInput refill:
                            ApplyJournalImmediateRefill(refill.Request);
                            break;
                        case CabChangeInput cabChange:
                            ApplyJournalCabChange(cabChange.Request);
                            break;
                        case UncoupleInput uncouple:
                            ApplyJournalUncouple(uncouple);
                            break;
                        case DistributedPowerInput distributedPower:
                            ApplyJournalDistributedPower(distributedPower);
                            break;
                        case OutOfControlResetInput reset:
                            ApplyJournalOutOfControlReset(reset);
                            break;
                        case DieselRefillInput dieselRefill:
                            ApplyJournalDieselRefill(dieselRefill.Request);
                            break;
                        case PlayerPowerInput power:
                            ApplyJournalPlayerPower(power.Action);
                            break;
                        case BrakeButtonInput brakeButton:
                            ApplyJournalBrakeButton(brakeButton);
                            break;
                        case EngineBrakeValueInput engineBrakeValue:
                            ApplyJournalEngineBrakeValue(engineBrakeValue.Value);
                            break;
                        case BrakemanBrakeInput brakemanBrake:
                            ApplyJournalBrakemanBrake(brakemanBrake.Request);
                            break;
                        case DynamicBrakeValueInput dynamicBrakeValue:
                            ApplyJournalDynamicBrakeValue(dynamicBrakeValue.Value);
                            break;
                        case EndOfTrainControlInput endOfTrainControl:
                            ApplyJournalEndOfTrainControl(endOfTrainControl);
                            break;
                        case EndOfTrainMountInput journalMount:
                            ApplyJournalEndOfTrainMount(journalMount);
                            break;
                        case CabOccupancyInput cabOccupancy:
                            _ = journalPlayback.ResolveController(Simulator);
                            Simulator.PlayerIsInCab = cabOccupancy.InsideCab;
                            break;
                        case VigilanceResetInput:
                            ResolveJournalVigilanceTarget().AlerterReset();
                            break;
                        case ReplaySaveMarker:
                            if (MovingTableReplayInteractionActive || RefillReplayInteractionActive)
                                throw new InvalidDataException("Replay reached a save marker during unfinished moving-table or refill work.");
                            if (replayTcsButtons.Count != 0)
                            {
                                InterruptReplayTcsButtons();
                                throw new InvalidDataException("Replay reached a save marker while holding an indexed TCS button.");
                            }
                            if (replayAlerterTarget != null)
                            {
                                InterruptReplayAlerter();
                                throw new InvalidDataException("Replay reached a save marker while holding the alerter button.");
                            }
                            if (replayThrottleMotion != null && replayThrottleMotion.UpdateValue != 0)
                            {
                                InterruptReplayThrottle();
                                throw new InvalidDataException("Replay reached a save marker during unfinished throttle movement.");
                            }
                            if ((replayEngineBrakeMotion != null && replayEngineBrakeMotion.UpdateValue != 0)
                                || (replayBrakemanBrakeMotion != null && replayBrakemanBrakeMotion.UpdateValue != 0)
                                || (replayDynamicBrakeMotion != null && replayDynamicBrakeMotion.UpdateValue != 0))
                            {
                                InterruptReplayEngineBrake();
                                InterruptReplayBrakemanBrake();
                                InterruptReplayDynamicBrake();
                                throw new InvalidDataException("Replay reached a save marker during unfinished brake handle movement.");
                            }
                            break;
                        default:
                            throw new NotSupportedException($"Unsupported replay entry: {command.GetType().Name}.");
                    }
                    failed = false;
                }
                finally
                {
                    executingReplay = false;
                    if (failed)
                    {
                        InterruptReplayMovingTable();
                        InterruptReplayRefill();
                    }
                }
                if (command is not IJournalInput and not JournalPlaybackBoundary
                    || (journalPlayback == null && command is ThrottleKeyInput or ThrottleToZeroInput or ReverserStepInput or EngineBrakeKeyInput or DynamicBrakeKeyInput))
                    AppendManualHistory(command);
                replayCommands.Advance();
                recordedJournalPlayback?.AdvanceInput();
                if (journalWindowReader != null)
                    JournalPlaybackProgress++;
                Status = ReplayPlaybackState.Running;
                if (Simulator.ClockTime != beforeClock && command is not RouteClockShiftInput)
                {
                    clockDiscontinuity = true;
                    Status = ReplayPlaybackState.Blocked;
                    ReleaseJournalPlaybackData();
                    return false;
                }
            }
        }

        private void CompleteReplay()
        {
            ReleaseJournalPlaybackData();
            Status = ReplayPlaybackState.Complete;
            if (!completionReported)
            {
                completionReported = true;
                ReplayComplete = true;
            }
        }

        /// <summary>Freezes the recorded prefix before asynchronous snapshot-file I/O starts.</summary>
        public PendingReplaySave CaptureReplaySave(string filePath, double snapshotClock)
        {
            if (JournalOnlyReplay)
                throw new NotSupportedException("This session records replay to its command journal only.");
            if (manualHistoryState == ManualHistoryState.Overflowed)
                throw new NotSupportedException("The session exceeded the manual replay history limit.");
            if (manualHistoryState == ManualHistoryState.Incomplete)
                throw new NotSupportedException("The session does not have a complete supported replay history.");
            if (Simulator.ActivityRun?.PendingEvent == true)
                throw new NotSupportedException("This replay format cannot publish while an activity acknowledgement is pending.");
            if (ReplayOwnsInput || EnumerateTrainBrakeControllers().Any(controller => controller.TrainBrakeInteractionActive))
                throw new NotSupportedException("This replay format cannot publish an active replay or unfinished brake interaction.");
            if (SteamHandleCheckpointIncomplete(Simulator.PlayerLocomotive))
                throw new NotSupportedException("This replay format cannot publish an unfinished steam handle interaction.");
            if (livePowerButtons.Count != 0)
                throw new NotSupportedException("This replay format cannot publish while a power-supply button is held.");
            if (liveCabButtons.Count != 0)
                throw new NotSupportedException("This replay format cannot publish while a cab button is held.");
            ScriptedTrainControlSystem trainControlSystem = Simulator.PlayerLocomotive?.TrainControlSystem;
            if (trainControlSystem?.AlerterButtonPressed == true)
                throw new NotSupportedException("This replay format cannot publish while the alerter button is held.");
            if (trainControlSystem?.IndexedTcsButtonHeld == true)
                throw new NotSupportedException("This replay format cannot publish while an indexed TCS button is held.");
            if (Simulator.PlayerLocomotive?.ThrottleController is MSTSNotchController throttle && throttle.UpdateValue != 0)
                throw new NotSupportedException("This replay format cannot publish an unfinished throttle interaction.");
            if (Simulator.PlayerLocomotive?.EngineBrakeController is ScriptedBrakeController engineBrake && engineBrake.UpdateValue != 0)
                throw new NotSupportedException("This replay format cannot publish an unfinished independent brake interaction.");
            if (Simulator.PlayerLocomotive?.BrakemanBrakeController is ScriptedBrakeController brakemanBrake && brakemanBrake.UpdateValue != 0)
                throw new NotSupportedException("This replay format cannot publish an unfinished brakeman brake interaction.");
            if (Simulator.PlayerLocomotive?.DynamicBrakeController is MSTSNotchController dynamicBrake && dynamicBrake.UpdateValue != 0)
                throw new NotSupportedException("This replay format cannot publish an unfinished dynamic brake interaction.");
            if (Simulator.PlayerLocomotive?.LocomotivePowerSupply?.MasterKey?.ShutoffTimerRunning == true)
                throw new NotSupportedException("This replay format cannot publish while the master-key shutoff timer is running.");
            if (Simulator.PlayerLocomotive?.OdometerResetButtonPressed == true)
                throw new NotSupportedException("This replay format cannot publish while the odometer reset button is held.");
            if (PlayerTrainDoorsMoving())
                throw new NotSupportedException("This replay format cannot publish while player train doors are moving.");
            if (MovingTableReplayInteractionActive || RefillReplayInteractionActive)
                throw new NotSupportedException("This replay format cannot publish during unfinished moving-table or refill work.");

            if (Simulator.ClockTime != snapshotClock)
                throw new InvalidDataException("The simulator clock moved after the snapshot was captured.");
            ReplaySaveMarker marker = new ReplaySaveMarker(snapshotClock, Path.GetFileNameWithoutExtension(filePath))
            {
                TractionSwitchCheckpointIncomplete = TractionSwitchCheckpointIncomplete(),
            };
            ValidateCameraReplayCompatibility();
            bool cameraAffectsAlerter = CameraAffectsAlerter;
            if (ReplayHistory.Any(entry => entry is ReplayEntry<MovingTableReplayRequest>)
                && (CameraHistoryOmitted || ReplayHistory.Any(entry => entry is ReplayEntry<CameraReplayRequest> camera
                    && camera.Payload.Action is not (CameraReplayAction.EnterCab or CameraReplayAction.LeaveCab))))
                throw new NotSupportedException("This replay format cannot publish moving-table inputs with changed camera placement.");
            if (liveCameraActivity && cameraAffectsAlerter)
                throw new NotSupportedException("This replay format cannot omit camera history while the external alerter is enabled.");
            IReplayEntry[] entries = ReplayFile.Capture(filePath, ReplayHistory, marker);
            bool cameraOmitted = cameraHistoryOmitted || liveCameraActivity;
            // Record the snapshot boundary here, not on the asynchronous file-write continuation.
            // Replay from a previous save ignores markers whose snapshot file does not exist.
            AppendManualHistory(marker);
            return new PendingReplaySave(filePath, entries, cameraOmitted);
        }

        private bool PlayerTrainDoorsMoving() => Simulator.PlayerLocomotive?.Train?.Cars.OfType<MSTSWagon>().Any(wagon =>
            wagon.Doors?[DoorSide.Left].State is DoorState.Opening or DoorState.Closing
            || wagon.Doors?[DoorSide.Right].State is DoorState.Opening or DoorState.Closing) == true;

        private void ValidateCameraReplayCompatibility()
        {
            if (cameraHistoryOmitted && CameraAffectsAlerter)
                throw new InvalidDataException("Replay omits camera history and requires the external alerter to be disabled.");
        }

        /// <summary>Blocking adapter for callers that cannot await replay loading.</summary>
        public void LoadReplayHistory(string filePath, double snapshotClock) => LoadReplayHistoryAsync(filePath, snapshotClock, CancellationToken.None).GetAwaiter().GetResult();

        /// <summary>Replaces history only after reading an entire supported replay file.</summary>
        public async Task LoadReplayHistoryAsync(string filePath, double snapshotClock, CancellationToken cancellationToken)
        {
            (Collection<IReplayEntry> entries, bool cameraOmitted) = await ReplayFile.ReadAsync(filePath, cancellationToken).ConfigureAwait(false);
            if (entries[^1].ClockTime != snapshotClock)
                throw new InvalidDataException("The replay endpoint does not match the saved snapshot clock.");
            cancellationToken.ThrowIfCancellationRequested();
            ReplayHistory = entries;
            manualHistoryState = ManualHistoryState.Available;
            cameraHistoryOmitted = cameraOmitted;
            liveCameraActivity = false;
        }

        /// <summary>Discards the recorded prefix at an unsupported reset without changing pending playback or recovery artifacts.</summary>
        public void DiscardManualReplayHistory()
        {
            ReplayHistory.Clear();
            liveCameraActivity = false;
            MarkManualHistoryIncomplete();
        }

        /// <summary>Prevents publishing an origin replay after resuming without history or accepting an unrecorded input.</summary>
        public void MarkReplayHistoryUnavailable() => MarkReplayHistoryUnavailable(null);

        /// <summary>Marks an explicitly unsupported live command as unavailable to replay and journal history.</summary>
        public void MarkReplayHistoryUnavailable(string command)
        {
            MarkManualHistoryIncomplete();
            brakeJournalRecording?.Invalidate("An input bypassed supported replay capture.");
            InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedCommand, command);
        }

        private void MarkManualHistoryIncomplete()
        {
            if (manualHistoryState == ManualHistoryState.Available)
                manualHistoryState = ManualHistoryState.Incomplete;
        }

        /// <summary>Finds the latest available earlier snapshot that precedes every entry in its replay suffix.</summary>
        public int FindReplayCheckpoint(Predicate<ReplaySaveMarker> snapshotExists)
        {
            ArgumentNullException.ThrowIfNull(snapshotExists);
            if (RequiresOriginForManualReplay())
                return -1;

            bool containsTractionInputs = ReplayHistory.Any(entry => entry is ReplayEntry<TractionSwitchRequest>);
            double earliestSuffixTime = double.PositiveInfinity;
            for (int index = ReplayHistory.Count - 1; index >= 0; index--)
            {
                IReplayEntry entry = ReplayHistory[index];
                // The terminal marker describes the selected save, not an earlier replay starting point.
                if (index < ReplayHistory.Count - 1 && entry is ReplaySaveMarker marker
                    && (!containsTractionInputs || marker.TractionSwitchCheckpointIncomplete == false)
                    && marker.ClockTime < earliestSuffixTime && snapshotExists(marker))
                    return index;
                earliestSuffixTime = Math.Min(earliestSuffixTime, entry.ClockTime);
            }
            return -1;
        }

        /// <summary>Moves the selected suffix into playback in stable clock order, retaining the recorded prefix.</summary>
        public void PrepareManualReplay(int startIndex)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(startIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(startIndex, ReplayHistory.Count);

            EnsureReplayCanBePrepared();

            if (startIndex > 0 && RequiresOriginForManualReplay())
                throw new InvalidDataException("The selected recording contains inputs that require replay from the origin.");
            if (startIndex > 0 && PlayerTrainDoorsMoving())
                throw new InvalidDataException("Replay cannot start from a checkpoint with moving player train doors.");
            if (startIndex > 0 && (!CanReplayTractionSwitchCheckpoint()
                || ReplayHistory[startIndex - 1] is ReplaySaveMarker marker && marker.TractionSwitchCheckpointIncomplete != false
                    && ReplayHistory.Any(entry => entry is ReplayEntry<TractionSwitchRequest>)))
                throw new InvalidDataException("Replay cannot start from a checkpoint with incomplete traction-switch state.");
            ValidateCameraReplayCompatibility();
            if (CameraAffectsAlerter && (startIndex != 0 || !HasInitialReplayCabOccupancy(Simulator.ClockTime)))
                throw new InvalidDataException("Replay with the external alerter requires an origin recording with initial cab occupancy.");

            MoveHistorySuffixToPendingReplay(startIndex);
            if (startIndex > 0)
                NoteSnapshotResume();
        }

        private bool HasInitialReplayCabOccupancy(double originClock) => ReplayHistory.Any(entry => entry.ClockTime == originClock
            && entry is ReplayEntry<CameraReplayRequest> camera && camera.Payload.Action is CameraReplayAction.EnterCab or CameraReplayAction.LeaveCab);

        /// <summary>Prepares origin playback for headless verification without desktop admission checks.</summary>
        /// <remarks>Call <see cref="BeginReplay"/> separately to validate and start playback.</remarks>
        public void PrepareHeadlessReplay()
        {
            EnsureReplayCanBePrepared();
            MoveHistorySuffixToPendingReplay(0);
        }

        private void EnsureReplayCanBePrepared()
        {
            if (ReplayActive)
                throw new InvalidOperationException("The current replay must end before preparing another replay.");
        }

        private void MoveHistorySuffixToPendingReplay(int startIndex)
        {
            Simulator.PendingReplayEntries.Clear();
            foreach (IReplayEntry entry in ReplayHistory.Skip(startIndex).OrderBy(entry => entry.ClockTime))
                Simulator.PendingReplayEntries.Add(entry);

            if (startIndex == 0)
                ReplayHistory.Clear();
            else
            {
                for (int index = ReplayHistory.Count - 1; index >= startIndex; index--)
                    ReplayHistory.RemoveAt(index);
            }
        }

        private bool RequiresOriginForManualReplay() => ReplayHistory.Any(entry => entry is ReplayEntry<PlayerPowerRequest>
            or ReplayEntry<OutOfControlResetRequest> or ReplayEntry<JunctionSwitchRequest>
            or ReplayEntry<MovingTableReplayRequest> or ReplayEntry<RefillRequest>
            or ReplayEntry<ActivityAcknowledgementRequest> or ReplayEntry<CabChangeRequest> or ReplayEntry<UncoupleRequest> or ReplayEntry<EndOfTrainMountRequest>
            or ReplayEntry<ReverserRequest>
            or ReplayEntry<CabButtonRequest> or ReplayEntry<ThrottleReplayRequest> or ReplayEntry<BrakeHandleRequest> or ReplayEntry<SafetyControlRequest>
            or ReplayEntry<TcsControlRequest> or ReplayEntry<DistributedPowerRequest> or ReplayEntry<CarOperationRequest>
            or ReplayEntry<EndOfTrainControlRequest>);

        public static void ReportReplayCommands(ReplayEntryBuffer list)
        {
            ArgumentNullException.ThrowIfNull(list, nameof(list));
            Trace.WriteLine("\nList of commands to replay:");
            foreach (IReplayEntry entry in list)
            {
                if (entry is ReplayEntry<TrainBrakeAdjustment> adjustment)
                    Trace.WriteLine($"Train brake at {entry.ClockTime}: increase={adjustment.Payload.Increase}, target={adjustment.Payload.Target}");
                else if (entry is ReplayEntry<TrainBrakeValue> value)
                    Trace.WriteLine($"Train brake at {entry.ClockTime}: value={value.Payload.Value}");
                else if (entry is ReplaySaveMarker marker)
                    Trace.WriteLine($"Save marker at {marker.ClockTime}: {marker.FileStem}");
                else
                    Trace.WriteLine($"Replay: {entry.ClockTime} {entry}");
            }

        }
    }
}
