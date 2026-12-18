using System;
using System.Collections.Generic;
using System.IO;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;

using Microsoft.Xna.Framework;

using Orts.Formats.Msts;
using Orts.Formats.Msts.Files;
using Orts.Formats.Msts.Models;
using Orts.Formats.Msts.Parsers;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private RefillRequest liveRefillPress;
        private DieselRefillInput liveJournalRefillPress;
        private MSTSNotchController liveJournalRefillController;
        private RefillRequest replayRefillPress;
        private MSTSNotchController replayRefillController;
        private Func<RefillPickupState, PickupObject> resolveReplayRefillPickup;
        private Action<bool> notifyReplayRefillStarted;

        private bool RefillReplayInteractionActive => liveRefillPress != null || liveJournalRefillPress != null || replayRefillPress != null;

        /// <summary>Whether the journal already owns a live refill press, even if its original viewer was replaced.</summary>
        public bool JournaledLocomotiveRefillActive => liveJournalRefillPress != null;

        /// <summary>Matches the tile-local pickup used by an active refill, falling back to native UID matching for other live refills.</summary>
        public bool IsActiveRefillPickup(uint objectId, in Tile tile)
        {
            RefillPickupState pickup = (replayRefillPress ?? liveJournalRefillPress?.Request ?? liveRefillPress)?.Pickup;
            return pickup == null ? objectId == MSTSWagon.RefillProcess.ActivePickupObjectUID
                : objectId == pickup.ObjectId && tile.X == pickup.TileX && tile.Z == pickup.TileZ;
        }

        /// <summary>Sets the viewer callback for resolving an exact, unique loaded route pickup.</summary>
        /// <param name="resolver">The viewer callback, or null to remove it.</param>
        public void SetReplayRefillPickupResolver(Func<RefillPickupState, PickupObject> resolver) => resolveReplayRefillPickup = resolver;

        /// <summary>Sets the viewer callback for presenting native refill operations during replay.</summary>
        /// <param name="notifier">The viewer callback (true for immediate refill), or null to remove it.</param>
        public void SetReplayRefillStartedNotifier(Action<bool> notifier) => notifyReplayRefillStarted = notifier;

        /// <summary>Applies the legacy immediate refill to the eligible locomotives of the specified consist.</summary>
        public void RefillImmediately(MSTSLocomotive player, Action takeOverReplay, Action notify)
        {
            Train train = player?.Train;
            if (train == null)
                return;

            List<MSTSLocomotive> targets = GetImmediateRefillTargets(player);
            if (targets.Count == 0)
                return;

            ArgumentNullException.ThrowIfNull(takeOverReplay);
            ArgumentNullException.ThrowIfNull(notify);

            takeOverReplay();
            if (ReplayOwnsInput)
                TakeOverReplay();
            double clock = Simulator.ClockTime;
            bool supported = PeriodicCommandJournalAcceptingInputs && SupportsJournalImmediateRefill(player);
            RefillRequest request = supported || (!resumedFromSnapshot && !JournalOnlyReplay)
                ? CaptureRefillRequest(player, null, null) : null;
            bool valid = request != null && double.IsFinite(clock);
            CapturePeriodicCabInput(player, supported, valid,
                supported && valid ? new ImmediateRefillInput(clock) { Request = request } : null, nameof(RefillImmediately));
            ApplyImmediateRefill(targets, notify);
            if (request == null || resumedFromSnapshot)
                MarkManualHistoryIncomplete();
            else
                RecordAppliedReplayEntry(new ReplayEntry<RefillRequest>(clock, request));
        }

        private bool SupportsJournalDieselRefill(MSTSLocomotive player) => IsOriginalExploreLocomotive(player)
            && player is MSTSDieselLocomotive diesel && diesel.Train?.Cars.Count == 1 && ReferenceEquals(diesel.Train.Cars[0], diesel)
            && diesel.TrainControlSystem.BuiltInVigilance && diesel.LocomotivePowerSupply is ScriptedDieselPowerSupply supply && supply.JournalPowerRequestsSupported
            && !diesel.IsSteamHeatFitted && float.IsFinite(diesel.MaxDieselLevelL) && diesel.MaxDieselLevelL > 0
            && diesel.WaterController.UpdateValue == 0;

        private bool SupportsJournalImmediateRefill(MSTSLocomotive player) => SupportsJournalDieselRefill(player) && ((MSTSDieselLocomotive)player).FuelController.UpdateValue == 0;

        private void ApplyJournalImmediateRefill(RefillRequest request)
        {
            MSTSLocomotive player = journalPlayback.ResolveController(Simulator);
            if (request == null || request.Pressed.HasValue || !SupportsJournalImmediateRefill(player))
                throw new InvalidDataException("Journal immediate refill does not match the supported player locomotive.");
            ApplyReplayRefill(request);
        }

        /// <summary>Records an accepted live locomotive pickup press after its controller has been initialized.</summary>
        public void RecordLocomotiveRefillPress(MSTSLocomotive player, MSTSWagon intakeCar, IntakePoint intake, MSTSLocomotive target,
            PickupObject pickup, in Tile tile, MSTSNotchController controller, bool controllerWasIdle, float initialFraction, double clock)
        {
            ArgumentNullException.ThrowIfNull(player);
            ArgumentNullException.ThrowIfNull(intakeCar);
            ArgumentNullException.ThrowIfNull(pickup);
            ArgumentNullException.ThrowIfNull(controller);

            Train train = player.Train;
            RefillPickupState pickupRequest = new RefillPickupState()
            {
                TileX = tile.X,
                TileZ = tile.Z,
                ObjectId = pickup.UiD,
                Type = pickup.PickupType,
                IntakeCarIndex = train.Cars.IndexOf(intakeCar),
                IntakeIndex = intakeCar.IntakePointList.IndexOf(intake),
                ControllerCarIndex = train.Cars.IndexOf(target),
                FeedRate = pickup.Capacity?.FeedRateKGpS,
                InitialFraction = initialFraction,
                StepSize = controller.StepSize,
                Maximum = controller.MaximumValue,
            };
            RefillRequest request = CaptureRefillRequest(player, true, pickupRequest);
            bool accepted = controllerWasIdle && liveRefillPress == null && liveJournalRefillPress == null && request != null
                && ReferenceEquals(resolveReplayRefillPickup?.Invoke(pickupRequest), pickup)
                && ReferenceEquals(ResolveLocomotiveRefillController(player, pickupRequest, pickup), controller);
            DieselRefillInput input = new DieselRefillInput(clock) { Request = request };
            bool supported = PeriodicCommandJournalAcceptingInputs && accepted && input.PayloadValid()
                && SupportsJournalDieselRefill(player) && player.SpeedMpS == 0 && train.SpeedMpS == 0
                && ReferenceEquals(ResolveLocomotiveRefillController(player, pickupRequest, ResolveJournalRefillPickup(pickupRequest)), controller);
            CapturePeriodicCabInput(player, supported, double.IsFinite(clock), input, nameof(RecordLocomotiveRefillPress));
            if (supported && PeriodicCommandJournalAcceptingInputs)
            {
                liveJournalRefillPress = input;
                liveJournalRefillController = controller;
            }

            if (!accepted || resumedFromSnapshot || JournalOnlyReplay)
            {
                liveRefillPress = null;
                MarkManualHistoryIncomplete();
                return;
            }

            liveRefillPress = request;
            RecordAppliedReplayEntry(new ReplayEntry<RefillRequest>(clock, request));
        }

        /// <summary>Stops a journaled refill even if the viewer no longer owns its original pickup match.</summary>
        public void StopJournaledLocomotiveRefill()
        {
            if (liveJournalRefillController == null)
                return;
            liveJournalRefillController.StopIncrease();
            MSTSWagon.RefillProcess.OkToRefill = false;
            MSTSWagon.RefillProcess.ActivePickupObjectUID = 0;
            RecordLocomotiveRefillRelease();
        }

        /// <summary>Records release at the current clock, after the live controller has been stopped.</summary>
        public void RecordLocomotiveRefillRelease()
        {
            DieselRefillInput journalPress = liveJournalRefillPress;
            liveJournalRefillPress = null;
            liveJournalRefillController = null;
            if (journalPress != null)
            {
                double clock = Simulator.ClockTime;
                CapturePeriodicCabInput(Simulator.PlayerLocomotive, true, double.IsFinite(clock),
                    new DieselRefillInput(clock) { Request = journalPress.Request with { Pressed = false } }, nameof(RecordLocomotiveRefillRelease));
            }
            RefillRequest press = liveRefillPress;
            liveRefillPress = null;
            if (press != null)
                RecordAppliedReplayEntry(new ReplayEntry<RefillRequest>(Simulator.ClockTime, press with { Pressed = false }));
        }

        private void ApplyReplayRefill(RefillRequest request)
        {
            if (request?.PayloadValid() != true)
                throw new InvalidDataException("Invalid refill replay request.");

            if (request.Pressed == false)
            {
                if (replayRefillPress == null || (replayRefillPress with { Pressed = false }) != request)
                    throw new InvalidDataException("Refill release does not match its active hold.");
                StopReplayRefill();
                return;
            }

            MSTSLocomotive player = Simulator.PlayerLocomotive;
            if (CaptureRefillRequest(player, request.Pressed, request.Pickup) != request)
                throw new InvalidDataException("Refill replay does not match the recorded player consist.");

            if (!request.Pressed.HasValue)
            {
                List<MSTSLocomotive> targets = GetImmediateRefillTargets(player);
                if (targets.Count == 0)
                    throw new InvalidDataException("Immediate refill replay has no eligible locomotive.");
                ApplyImmediateRefill(targets, () => notifyReplayRefillStarted?.Invoke(true));
                return;
            }

            ApplyContinuousRefill(player, request, resolveReplayRefillPickup);
        }

        private void ApplyJournalDieselRefill(RefillRequest request)
        {
            MSTSLocomotive player = journalPlayback.ResolveController(Simulator);
            if (!request.Pressed.Value)
            {
                ApplyReplayRefill(request);
                return;
            }
            if (!SupportsJournalImmediateRefill(player) || player.SpeedMpS != 0 || player.Train.SpeedMpS != 0
                || CaptureRefillRequest(player, true, request.Pickup) != request)
                throw new InvalidDataException("Journal refill does not match the recorded stationary diesel locomotive.");
            ApplyContinuousRefill(player, request, ResolveJournalRefillPickup);
        }

        private PickupObject ResolveJournalRefillPickup(RefillPickupState request)
        {
            Tile tile = new Tile(request.TileX.Value, request.TileZ.Value);
            string fileName = TileHelper.WorldFileName(tile);
            string worldFolder = Simulator.RouteFolder.WorldFolder;
            string path = Path.Combine(worldFolder, fileName);
            if (!File.Exists(path))
                return null;
            try
            {
                WorldFile world = new WorldFile(path);
                string overlay = Path.Combine(worldFolder, "Openrails", fileName);
                if (File.Exists(overlay))
                    world.InsertORSpecificData(overlay, null);
                PickupObject pickup = null;
                foreach (WorldObject item in world.Objects)
                {
                    if (item.UiD != request.ObjectId.Value)
                        continue;
                    if (pickup != null || item is not PickupObject match)
                        return null;
                    pickup = match;
                }
                return pickup;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or SBRException or STFException)
            {
                System.Diagnostics.Trace.TraceWarning("Unable to resolve journal refill pickup on tile {0}: {1}", fileName, error.Message);
                return null;
            }
        }

        private void ApplyContinuousRefill(MSTSLocomotive player, RefillRequest request, Func<RefillPickupState, PickupObject> resolver)
        {
            if (resolver == null)
                throw new NotSupportedException("Continuous refill replay requires a viewer that can resolve route pickups.");
            if (replayRefillPress != null)
                throw new InvalidDataException("Overlapping refill holds are not supported.");

            RefillPickupState pickupRequest = request.Pickup;
            PickupObject pickup = resolver(pickupRequest);
            MSTSNotchController controller = ResolveLocomotiveRefillController(player, pickupRequest, pickup);
            if (controller == null || controller.UpdateValue != 0 || controller.MaximumValue != pickupRequest.Maximum.Value)
                throw new InvalidDataException("Continuous refill replay does not match the recorded pickup or controller.");

            MSTSLocomotive target = (MSTSLocomotive)player.Train.Cars[pickupRequest.ControllerCarIndex.Value];
            if (target.GetFilledFraction(pickupRequest.Type) != pickupRequest.InitialFraction.Value)
                throw new InvalidDataException("Continuous refill replay does not match the recorded pickup, controller, or initial fraction.");

            // Diesel refill also reconfigures the other refill controller. Restore both on mismatch.
            MSTSNotchController otherController = target is MSTSDieselLocomotive
                ? target.GetRefillController(pickupRequest.Type == PickupType.FuelWater ? PickupType.FuelDiesel : PickupType.FuelWater)
                : null;
            float previousStepSize = controller.StepSize;
            float? otherStepSize = otherController?.StepSize;
            target.SetStepSize(pickup);
            if (controller.StepSize != pickupRequest.StepSize.Value)
            {
                controller.SetStepSize(previousStepSize);
                if (otherStepSize.HasValue)
                    otherController.SetStepSize(otherStepSize.Value);
                throw new InvalidDataException("Continuous refill replay does not match the recorded controller rate.");
            }
            controller.SetValue(pickupRequest.InitialFraction.Value);
            controller.CommandStartTime = Simulator.ClockTime;
            controller.StartIncrease(controller.MaximumValue);
            replayRefillController = controller;
            replayRefillPress = request;
            MSTSWagon.RefillProcess.ActivePickupObjectUID = unchecked((int)pickup.UiD);
            MSTSWagon.RefillProcess.OkToRefill = true;
            notifyReplayRefillStarted?.Invoke(false);
        }

        private static MSTSNotchController ResolveLocomotiveRefillController(MSTSLocomotive player, RefillPickupState request, PickupObject pickup)
        {
            Train train = player.Train;
            if (pickup?.PickupType != request.Type || pickup.UiD != request.ObjectId.Value || pickup.Capacity?.FeedRateKGpS != request.FeedRate
                || pickup.SpeedRange == null || player.SpeedMpS < pickup.SpeedRange.LowerLimit || player.SpeedMpS > pickup.SpeedRange.UpperLimit
                || request.IntakeCarIndex.Value >= train.Cars.Count || request.ControllerCarIndex.Value >= train.Cars.Count
                || train.Cars[request.IntakeCarIndex.Value] is not MSTSWagon wagon || request.IntakeIndex.Value >= wagon.IntakePointList.Count)
                return null;

            IntakePoint intake = wagon.IntakePointList[request.IntakeIndex.Value];
            if (intake.Type != request.Type || intake.LinkedFreightAnim is FreightAnimationDiscrete ||
                FindLocomotiveForRefillIntake(wagon) is not MSTSLocomotive target || !ReferenceEquals(target, train.Cars[request.ControllerCarIndex.Value])
                || target is not (MSTSDieselLocomotive or MSTSSteamLocomotive or MSTSElectricLocomotive))
                return null;

            Vector3 intakePosition = Vector3.Transform(new Vector3(0, 0, -intake.OffsetM), wagon.WorldPosition.XNAMatrix);
            WorldLocation intakeLocation = new(wagon.WorldPosition.Tile, intakePosition.X, intakePosition.Y, -intakePosition.Z);
            float distance = (float)Math.Sqrt(WorldLocation.GetDistanceSquared(intakeLocation, pickup.WorldPosition.WorldLocation));
            
            return !(distance - 2.5f <= intake.WidthM / 2) ? null : target.GetRefillController(request.Type);
        }

        /// <summary>Resolves the controller locomotive, including the legacy adjacent-steam-locomotive tender rules.</summary>
        public static MSTSLocomotive FindLocomotiveForRefillIntake(MSTSWagon wagon)
        {
            ArgumentNullException.ThrowIfNull(wagon);

            if (wagon.WagonType != WagonType.Tender)
                return wagon as MSTSLocomotive;

            Train train = wagon.Train;
            int index = train.Cars.IndexOf(wagon);
            MSTSSteamLocomotive previous = index > 0 ? train.Cars[index - 1] as MSTSSteamLocomotive : null;
            MSTSSteamLocomotive next = index >= 0 && index < train.Cars.Count - 1 ? train.Cars[index + 1] as MSTSSteamLocomotive : null;
            // Steam and tender normally face the same way; either order is possible after reversal.
            if (previous != null && !wagon.Flipped && !previous.Flipped)
                return previous;
            if (next != null && wagon.Flipped && next.Flipped)
                return next;
            return previous ?? next;
        }

        private RefillRequest CaptureRefillRequest(MSTSLocomotive player, bool? pressed, RefillPickupState pickup)
        {
            Train train = player?.Train;
            if (!ReferenceEquals(player, Simulator.PlayerLocomotive) || train == null || !ReferenceEquals(player, train.LeadLocomotive))
                return null;

            RefillRequest request = new()
            {
                Pressed = pressed,
                TrainNumber = train.Number,
                PlayerIndex = train.Cars.IndexOf(player),
                ConsistFingerprint = train.GetConsistFingerprint(GetReplayStockPath, requireCarOwnership: true,
                    (writer, car) => writer.Write(IsImmediateRefillTarget(car, player))),
                Pickup = pickup,
            };
            return request.PayloadValid() ? request : null;
        }

        private static List<MSTSLocomotive> GetImmediateRefillTargets(MSTSLocomotive player)
        {
            List<MSTSLocomotive> targets = new List<MSTSLocomotive>();
            foreach (TrainCar car in player.Train.Cars)
            {
                if (IsImmediateRefillTarget(car, player))
                    targets.Add((MSTSLocomotive)car);
            }
            return targets;
        }

        private static bool IsImmediateRefillTarget(TrainCar car, MSTSLocomotive player)
            => car is MSTSDieselLocomotive or MSTSSteamLocomotive || (car is MSTSElectricLocomotive && player.IsSteamHeatFitted);

        private static void ApplyImmediateRefill(List<MSTSLocomotive> targets, Action notify)
        {
            foreach (MSTSLocomotive target in targets)
            {
                notify();
                target.RefillImmediately();
            }
        }

        private void StopReplayRefill()
        {
            replayRefillController.StopIncrease();
            replayRefillController = null;
            replayRefillPress = null;
            MSTSWagon.RefillProcess.OkToRefill = false;
            MSTSWagon.RefillProcess.ActivePickupObjectUID = 0;
        }

        private void InterruptReplayRefill()
        {
            if (replayRefillPress == null)
                return;
            StopReplayRefill();
            MarkReplayHistoryUnavailable();
        }
    }
}