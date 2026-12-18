using System;
using System.IO;
using System.Linq;

using FreeTrainSimulator.Common;

using Orts.Formats.Msts;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.Brakes.MSTS;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private bool resumedFromSnapshot;
        private bool journalDistributedPowerAvailable;

        private void SetJournalDieselCapabilities(JournalSegmentBaseline baseline, MSTSLocomotive lead)
        {
            // The adjacent transfer pair and the separated DP pair are disjoint layouts.
            journalLeadTransferAvailable = baseline?.DieselCompanion != null && FindJournalTransferCompanion(lead) != null;
            journalDistributedPowerAvailable = baseline?.DieselCompanion != null && FindJournalDistributedPowerRemote(lead) != null;
        }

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
            if (ReplayOwnsInput)
                TakeOverReplay();
            MSTSLocomotive player = ResolveCabSwitchTarget();
            Train train = player.Train ?? throw new InvalidOperationException("Distributed power requires a player train.");
            DistributedPowerRequest request = new DistributedPowerRequest()
            {
                Action = action,
                TrainNumber = train.Number,
                LeadIndex = train.LeadLocomotiveIndex,
                ConsistFingerprint = GetDistributedPowerConsistFingerprint(train),
            };
            double clock = Simulator.ClockTime;
            bool valid = double.IsFinite(clock) && request.PayloadValid();
            bool supported = PeriodicCommandJournalAcceptingInputs && SupportsJournalDistributedPower(player, action);
            CapturePeriodicCabInput(player, supported, valid,
                supported && valid ? new DistributedPowerInput { ClockTime = clock, Request = request } : null, nameof(ChangeDistributedPower));
            if (resumedFromSnapshot || !request.PayloadValid() || !ReferenceEquals(train.LeadLocomotive, Simulator.PlayerLocomotive))
                MarkReplayHistoryUnavailable();
            else
                RecordAppliedReplayEntry(new ReplayEntry<DistributedPowerRequest>(clock, request));
            ApplyDistributedPower(train, action);
        }

        private void ApplyReplayDistributedPower(DistributedPowerRequest request)
        {
            MSTSLocomotive player = Simulator.PlayerLocomotive;
            ApplyMatchedDistributedPower(player, request);
        }

        private void ApplyJournalDistributedPower(DistributedPowerInput input)
        {
            MSTSLocomotive player = journalPlayback.ResolveController(Simulator);
            if (!HasRecordedJournalCadence || !input.PayloadValid() || !SupportsJournalDistributedPower(player, input.Request.Action))
                throw new InvalidDataException("Journal distributed power requires recorded native steps and an eligible diesel consist and action.");
            ApplyMatchedDistributedPower(player, input.Request);
        }

        private void ApplyMatchedDistributedPower(MSTSLocomotive player, DistributedPowerRequest request)
        {
            Train train = player?.Train;
            if (request?.PayloadValid() != true || train == null || !ReferenceEquals(train.LeadLocomotive, player)
                || train.Number != request.TrainNumber || train.LeadLocomotiveIndex != request.LeadIndex
                || !string.Equals(request.ConsistFingerprint, GetDistributedPowerConsistFingerprint(train), StringComparison.Ordinal))
                throw new InvalidDataException("Distributed-power replay does not match the recorded player consist and lead locomotive.");

            ApplyDistributedPower(train, request.Action);
        }

        private bool SupportsJournalDistributedPower(MSTSLocomotive player, DistributedPowerAction action)
        {
            if (!journalDistributedPowerAvailable || !IsOriginalExploreLocomotive(player)
                || FindJournalDistributedPowerRemote(player) is not MSTSDieselLocomotive remote
                || player.ThrottlePercent != 0 || player.DynamicBrakePercent != -1 || player.DynamicBrakeInterventionActive
                || player.ThrottleController.UpdateValue != 0)
                return false;

            Train train = player.Train;
            bool idle = train.DistributedPowerMode == DistributedPowerMode.Idle;
            bool asyncGroup = remote.RemoteControlGroup == RemoteControlGroup.RearGroupAsync;
            // While independently braking, only relative adjustments and explicit release are supported.
            if (train.DistributedPowerMode == DistributedPowerMode.Brake)
                return asyncGroup && train.IndependentDistributedPowerBrake && train.DPThrottlePercent == 0
                    && train.DPDynamicBrakePercent is >= 0 and <= 100
                    && action is DistributedPowerAction.Increase or DistributedPowerAction.Decrease or DistributedPowerAction.Idle;

            if (train.DPDynamicBrakePercent > 0)
                return false;

            return action switch
            {
                DistributedPowerAction.MoveToBack => !asyncGroup && idle && DistributedPowerControllersMatchRestore(player),
                DistributedPowerAction.MoveToFront => asyncGroup && idle,
                DistributedPowerAction.Traction => asyncGroup && idle,
                DistributedPowerAction.DynamicBrake => asyncGroup && (idle || train.DistributedPowerMode == DistributedPowerMode.Traction)
                    && train.DPDynamicBrakePercent is -1 or 0,
                DistributedPowerAction.Increase or DistributedPowerAction.Decrease or DistributedPowerAction.Idle =>
                    asyncGroup && train.DistributedPowerMode == DistributedPowerMode.Traction,
                _ => false,
            };
        }

        private static MSTSDieselLocomotive FindJournalDistributedPowerRemote(MSTSLocomotive player)
        {
            if (player is not MSTSDieselLocomotive lead || lead.Train == null)
                return null;
            Train train = lead.Train;
            if (train.Cars.Count != 3 || train.ControlMode != TrainControlMode.Explorer || train.EndOfTrainDevice != null
                || train.LeadLocomotiveIndex != 0 || !ReferenceEquals(train.Cars[0], lead) || !ReferenceEquals(train.LeadLocomotive, lead)
                || lead.Flipped || lead.RemoteControlGroup != RemoteControlGroup.FrontGroupSync || lead.DistributedPowerUnitId != 1
                || lead.DistributedPowerDynamicBrakeController == null || !HasJournalDistributedPowerEquipment(lead)
                || train.Cars[1] is not MSTSWagon wagon || wagon.GetType() != typeof(MSTSWagon) || wagon.WagonType != WagonType.Freight
                || wagon.PowerSupply != null || wagon.BrakeSystem?.GetType() != typeof(AirSinglePipe) || wagon.BrakeSystemConvertedForSimplifiedControls
                || train.Cars[2] is not MSTSDieselLocomotive remote || remote.Flipped || remote.DistributedPowerUnitId != 2
                || remote.RemoteControlGroup is not (RemoteControlGroup.FrontGroupSync or RemoteControlGroup.RearGroupAsync)
                || !HasJournalDistributedPowerEquipment(remote))
                return null;
            return remote;
        }

        private static bool HasJournalDistributedPowerEquipment(MSTSDieselLocomotive diesel) =>
            GetJournalTransferRelay(diesel)?.UsesBuiltInAutomaticRelay == true && diesel.TrainBrakeController.TrainBrakeCaptureSupported
            && diesel.BrakeSystem?.GetType() == typeof(AirSinglePipe) && !diesel.BrakeSystemConvertedForSimplifiedControls
            && diesel.ManualDynamicBrakeAvailable && diesel.DieselTransmissionType == DieselTransmissionType.Legacy
            && diesel.GearBoxController == null && diesel.DieselEngines.Count == 1 && diesel.StandaloneJournalThrottleAvailable;

        private static bool DistributedPowerControllersMatchRestore(MSTSLocomotive lead) =>
            MatchesRestore(lead.DistributedPowerThrottleController, lead.Train.DPThrottlePercent)
            && MatchesRestore(lead.DistributedPowerDynamicBrakeController, lead.Train.DPDynamicBrakePercent);

        private static bool MatchesRestore(MSTSNotchController controller, float percent) =>
            float.IsFinite(percent) && controller.UpdateValue == 0 && !controller.ValueWouldChange(percent / 100f);

        private static MSTSDieselLocomotive GetDistributedPowerBaselineRemote(MSTSLocomotive lead, bool requireReady)
        {
            MSTSDieselLocomotive remote = FindJournalDistributedPowerRemote(lead);
            if (remote != null && DistributedPowerReadyForJournalBaseline((MSTSDieselLocomotive)lead, remote))
                return remote;
            return requireReady
                ? throw new InvalidOperationException("A distributed-power journal baseline requires synchronized groups, reconstructible idle controllers, and settled diesels.")
                : null;
        }

        private static bool DistributedPowerReadyForJournalBaseline(MSTSDieselLocomotive lead, MSTSDieselLocomotive remote) =>
            DistributedPowerControllersMatchRestore(lead) && lead.Train.DistributedPowerMode == DistributedPowerMode.Idle
            && lead.Train.DPThrottlePercent == 0 && lead.Train.DPDynamicBrakePercent is -1 or 0
            && remote.RemoteControlGroup == RemoteControlGroup.FrontGroupSync && lead.Train.SpeedMpS == 0
            && DieselReadyForDistributedPowerBaseline(lead) && DieselReadyForDistributedPowerBaseline(remote);

        private static bool DieselReadyForDistributedPowerBaseline(MSTSDieselLocomotive diesel) =>
            IsSettledTransferLocomotive(diesel) && diesel.MotiveForceN == 0 && HasRestorableJournalDieselFuel(diesel)
            && diesel.DieselEngines[0].AtRestForJournalBaseline;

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