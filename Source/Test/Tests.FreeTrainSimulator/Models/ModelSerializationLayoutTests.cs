using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Base;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Signalling;
using FreeTrainSimulator.Models.Track;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Models
{
    // Enforces the append-only serialization policy for ALL persisted models. MemoryPack Sequential layout serializes
    // members in base-first declaration order, and because non-[MemoryPackable] base records (e.g. ModelBase) are
    // flattened into their derived types, inserting a member ahead of an existing (including derived) member silently
    // shifts and corrupts reads of pre-existing files. Every [MemoryPackable] type in FreeTrainSimulator.Models has a
    // checked-in expectedmember order below; three guards keep this complete and honest:
    //   * MemberOrderMatchesSnapshot - each type's reflected order must equal its expectedlist.
    //   * EveryMemoryPackableTypeHasSnapshot - a newly added [MemoryPackable] type with no snapshot fails the build.
    //   * SnapshotDictionaryHasNoStaleEntries - a removed/renamed type must be dropped from the dictionary.
    // When a change is INTENTIONAL: append the new member LAST in the model, then update its expectedlist here. Never
    // insert ahead of existing members or reorder them (see the versioning remarks on ModelBase and ADR 0001).
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class ModelSerializationLayoutTests
    {
        // Keep earlier baselines intact; append a new entry when raising the content refresh floor.
        private static readonly IReadOnlyDictionary<string, string> ContentLayoutsByVersion = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["2.1.3-dev.3"] = "220D9C214D32398C1CB6373C20209887C1CD0AEFD354177E09AE0E9948C032D0",
            ["2.1.3-dev.7"] = "F46946E878402E04EFBF774F7E2A8055DAD4B3A14BF27A972B70D09139C707BA",
        };

        // Type -> exact expectedserialized member order (base-first flattened). Keep alphabetical by full name.
        private static readonly IReadOnlyDictionary<Type, string[]> Expected = new Dictionary<Type, string[]>
        {
            [typeof(ActivityModel)] = ["Id", "Name", "Version", "Tags", "Description", "Briefing", "StartTime", "Season", "Weather", "Difficulty", "Duration", "ActivityType", "PathId", "ConsistId", "InitialSpeed", "FuelLevels", "HazardProbability", "Settings"],
            [typeof(ActivityModelHeader)] = ["Id", "Name", "Version", "Tags", "Description", "Briefing", "StartTime", "Season", "Weather", "Difficulty", "Duration", "ActivityType", "PathId", "ConsistId"],
            [typeof(ContentModel)] = ["Id", "Name", "Version", "Tags", "ContentFolders"],
            [typeof(FolderModel)] = ["Id", "Name", "Version", "Tags", "ContentPath"],
            [typeof(PathModel)] = ["Id", "Name", "Version", "Tags", "Start", "End", "PlayerPath", "ValidationState", "PathNodes"],
            [typeof(PathModelHeader)] = ["Id", "Name", "Version", "Tags", "Start", "End", "PlayerPath", "ValidationState"],
            [typeof(PathNode)] = ["Location", "NodeType", "NodeIndex", "NextMainNode", "NextSidingNode", "WaitInfo"],
            [typeof(PathNodeWaitInfo)] = ["WaitOperation", "Duration", "TimeOfDay", "CarCount", "KeepRear", "UnknownCode"],
            [typeof(RouteConditionModel)] = ["TrackGauge", "Electrified", "MaxLineVoltage", "OverheadWireHeight", "DoubleWireEnabled", "DoubleWireHeight", "TriphaseEnabled", "TriphaseWidth"],
            [typeof(RouteModel)] = ["Id", "Name", "Version", "Tags", "Description", "MetricUnits", "Graphics", "EnvironmentConditions", "RouteKey", "RouteSounds", "RouteConditions", "SpeedRestrictions", "Settings", "SuperElevationRadiusSettings"],
            [typeof(RouteModelHeader)] = ["Id", "Name", "Version", "Tags", "Description", "MetricUnits", "Graphics"],
            [typeof(TestActivityModel)] = ["Id", "Name", "Version", "Tags", "Description", "Briefing", "StartTime", "Season", "Weather", "Difficulty", "Duration", "ActivityType", "PathId", "ConsistId", "Folder", "Route", "Activity", "Tested", "Passed", "Errors", "Load", "FPS"],
            [typeof(TimetableModel)] = ["Id", "Name", "Version", "Tags", "TimetableTrains"],
            [typeof(TimetableTrainModel)] = ["Id", "Name", "Version", "Tags", "Group", "Briefing", "WagonSet", "WagonSetReverse", "Path", "StartTime"],
            [typeof(WagonReferenceModel)] = ["Id", "Name", "Version", "Tags", "TrainCarType", "Description", "Uid", "Reverse", "Reference"],
            [typeof(WagonSetModel)] = ["Id", "Name", "Version", "Tags", "MaximumSpeed", "AccelerationFactor", "Durability", "TrainCars"],
            [typeof(WeatherModelHeader)] = ["Id", "Name", "Version", "Tags"],

            [typeof(RecoverySummary).Assembly.GetType("FreeTrainSimulator.Models.Recovery.RecoveryBaselineHeader", throwOnError: true)] = ["SessionId", "Mode", "Summary"],
            [typeof(RecoverySummary)] = ["ContentFolderName", "RouteName", "PathName", "ConsistName", "StartTime", "Season", "Weather", "ProfileName", "DrivingSession"],

            [typeof(AccessPathDetailSaveState)] = ["AccessPath", "AccessTraveller", "AccessPathName", "TableExitIndex", "TableVectorIndex", "TableMiddleEntry", "TableMiddleExit", "TableApproachOffset"],
            [typeof(ActionItemSaveState)] = ["ActionItemType", "Distance", "MaxSpeedLimit", "MaxSpeedSignal", "MaxTempSpeedLimit", "TrackSectionIndex", "RequiredSpeed", "ActivateDistance", "InsertedDistance", "RequestedTablePath", "NextActionType", "OriginalMaxTrainSpeed", "SignalItemSaveState"],
            [typeof(ActivityEvaluationState)] = ["CouplerBreaks", "TravellingTooFast", "TrainOverTurned", "BrakedHoseSnapped", "DistanceTravelled", "FullTrainBrakeUnder8kmh", "FullBrakeAbove16kmh", "OverSpeedCoupling", "EmergencyButtonStopped", "EmergencyButtonMoving", "OverSpeed", "OverSpeedInitialTime", "OverSpeedTime", "DepartBeforeBoarding", "AutoPilotRunning", "AutoPilotInitialTime", "AutoPilotTime"],
            [typeof(ActivityEventSaveState)] = ["TimesTriggered", "Enabled", "ActivationLevel"],
            [typeof(ActivitySaveState)] = ["Tasks", "CurrentTask", "PreviousTrainSpeed", "Completed", "Succeeded", "StartTime", "Events", "TriggeredEvent", "LogStationStops", "StationStopFile", "DeferredCompletionEvent"],
            [typeof(ActivityTaskSaveState)] = ["Completed", "CompletedAt", "Message", "ScheduledArrival", "ScheduledDeparture", "ActualArrival", "ActualDeparture", "PlatformEnd1", "PlatformEnd2", "BooardingTime", "BoardingEndTime", "TimerCheck", "Arrived", "ReadyToDepart", "DistanceToSignal"],
            [typeof(AiTrainSaveState)] = ["PlayerLocomotiveIndex", "StartTime", "MaxAcceleration", "MaxDeceleration", "PowerState", "Alpha10", "MovementState", "Efficiency", "MaxVelocity", "UnconditionalAttach", "DoorsCloseAdvance", "DoorsOpenDelay", "LevelCrossingHornPattern", "TrafficItemSaveStates"],
            [typeof(AttachInfoSaveState)] = ["TrainNumber", "TrainName", "StationPlatformReference", "FirstToArrive", "Reverse", "Valid", "ReadyToAttach"],
            [typeof(AuthoritySaveState)] = ["EndAuthorityType", "LastReservedSection", "Distance"],
            [typeof(AutomaticWeatherSaveState)] = ["FogConditions", "OvercastConditions", "PrecipitationConditions", "ActiveIndex", "NextChangeTime", "ActualVisibility", "LastVisibility", "FogChangeRate", "FogLiftTime", "PrecipitationWeatherType", "PrecipitationTotalDuration", "PrecipitationTotalSpread", "PrecipitationActualRate", "PrecipitationRequiredRate", "PrecipitationRateOfChange", "PrecipitationEndSpell", "PrecipitationNextSpell", "PrecipitationStartRate", "PrecipitationEndRate", "OvercastCloudCover", "OvercastCloudRateOfChange"],
            [typeof(AuxActionRefSaveState)] = ["NextAction", "RequiredSpeed", "RequiredDistance", "RouteIndex", "SubRouteIndex", "TrackCircuitSectionIndex", "Direction", "TriggerDistance", "GenericAction", "EndSignalIndex", "Duration", "Delay", "BrakeSection", "Absolute", "WaitPointAction", "LevelCrossingHornPattern"],
            [typeof(BrakeSystemSaveState)] = ["BrakeLine1Pressure", "BrakeLine2Pressure", "BrakeLine3Pressure", "HandBrake", "ReleaseRate", "RetainerPressureThreshold", "AutoCylinderPressure", "AuxReservoirPressure", "EmergencyReservoirPressure", "ControlReservoirPressure", "CylinderPressure", "VacuumReservoirPressure", "FullServicePressure", "TripleValveState", "FrontBrakeHoseConnected", "AngleCockAOpen", "AngleCockBOpen", "BleedOffValveOpen", "HoldingValveState", "CylinderVolume", "BailOffOn", "ManualBraking", "ManualBrakePipeStateSaved", "AirCylinderPressure", "PreviousAirBrakePipePressure"],
            [typeof(BuiltInVigilanceSaveState)] = ["Phase", "AlarmTimerOffset", "EmergencyTimerOffset", "PenaltyTimerOffset", "AlarmDisplay", "EmergencyDisplay", "AlarmSound", "PenaltyApplication", "Horn", "PowerAuthorization", "TractionAuthorization"],
            [typeof(CabRendererSaveState)] = ["ActiveScreens"],
            [typeof(CabSpringReturnSaveState)] = ["ControllerId", "Detent", "DisplayedDetent", "ElapsedSeconds", "MovedForward", "MovedAft"],
            [typeof(CameraSaveState)] = ["Location", "FieldOfView", "TargetLocation", "AttachedTrainCarIndex", "Distance", "BrowseTracking", "BrowseForward", "BrowseBackward", "TrackingPosition", "TrackingRotation", "TrackingRotationStart", "SideLocation", "UsingRearCab", "CurrentViewPoint", "PreviousViewPoint", "CarId", "MovementAccumulator", "TracksideAnchor", "TracksideAltitudeOffset"],
            [typeof(CircuitBreakerSaveState)] = ["ScriptName", "DelayTimer", "CircuitBreakerState", "TractionCutOffRelayState", "DriverClosingOrder", "DriverOpeningOrder", "DriverClosingAuthorization", "ClosingAuthorization"],
            [typeof(CommandSwitchSaveState)] = ["CommandSwitch", "CommandButtonOn", "CommandButtonOff", "State"],
            [typeof(ContainerSaveState)] = ["Name", "ShapeFileFolder", "ShapeFileName", "LoadFilePath", "ShapeOffset", "ContainerType", "Flipped", "Mass", "EmptyMass", "MaxMass", "RelativeStationPosition"],
            [typeof(ContainerStationSaveState)] = ["ContainerStationId", "ContainerStationStatus", "ContainerPosition", "VerticalOffset", "ContainerStacks"],
            [typeof(ContainerStackItem)] = ["Usable", "Containers", "SettledPositions"],
            [typeof(ContinuousInteractionHeader)] = ["InteractionId", "StartClock", "CaptureClock", "Phase", "ReplayOrigin", "EndReason"],
            [typeof(ControlTrailerSaveState)] = ["GearboxControllerSaveState", "GearBoxIndication", "GearIndex"],
            [typeof(ControllerSaveState)] = ["ControllerType", "CurrentValue", "MinimumValue", "MaximumValue", "StepSize", "NotchIndex", "NotchStates", "CheckNeutral", "ControllerPosition", "CurrentPosition", "ElapsedTimer", "EmergencyBrake", "Braking", "AnyKeyPressed", "AddPowerMode", "StateChanged", "TcsEmergencyBrake", "TcsFullServiceBrake", "TrainBrakeCapture", "PreviousNotchValue", "IntermediateValue"],
            [typeof(CouplerSaveState)] = ["Rigid", "R0X", "R0Y", "R0Delta", "Stiffness1", "Stiffness2", "CouplerSlackA", "CouplerSlackB", "Break1", "Break2"],
            [typeof(CruiseControlSaveState)] = ["SelectetdSpeed", "MaxForceDecreasing", "MaxForceIncreasing", "RestrictedRegionOdometerEnabled", "RestrictedRegionOdometerValue", "RestrictedRegionSelectedSpeed", "MaxAcceleration", "AxleNumber", "DynamicBrakePriority", "SpeedRegulatorMode", "SpeedSelectorMode", "TrainBrakePercent", "TrainLength", "TrainBrakeActive", "SelectedSpeedPresetPressed", "ForceControlInitialized", "SelectedSpeedClock", "SelectedSpeedLastStep", "SelectedForceStep", "AutomaticForcePercent", "AutomaticAccelerationDemandMpSS", "AutomaticForceBreakout", "AutomaticSlipReduction", "LaunchReductionElapsedSeconds", "LaunchPowerLimited"],
            [typeof(DeadlockInfoSaveState)] = ["DeadlockIndex", "AvailablePaths", "SerializedPathReferences", "SerializedTrainReferences", "SerializedTrainLengthFit", "SerializedTrainOwnPath", "SerializedInverseInfo", "SerializedTrainSubpathIndex", "NextTrainSubpathIndex"],
            [typeof(DeadlockPathInfoSaveState)] = ["Name", "PathInfo", "Groups", "UsableLength", "EndSectionIndex", "LastUsableSectionIndex", "AllowedTrains"],
            [typeof(DetachInfoSaveState)] = ["TrainNumber", "TrainName", "DetachPosition", "DetachSectionIndex", "DetachUnits", "DetachUnitsNumber", "DetachTime", "ReverseDetachedTrain", "PlayerAutoDetach", "DetachConsists", "Valid", "DetachFormedStatic"],
            [typeof(DieselEngineSaveState)] = ["DieselEngineState", "Rpm", "OutputPower", "DieselTemperature", "GovernorEnabled", "GearboxSaveState"],
            [typeof(DieselLocomotiveSaveState)] = ["GearboxControllerSaveState", "DieselLevel", "EngineSaveStates"],
            [typeof(DoorSaveState)] = ["DoorState", "Locked"],
            [typeof(DrivingSessionMetadata)] = ["SessionId", "FolderName", "RouteId", "Mode", "ScenarioId"],
            [typeof(DynamicWeatherPropertyState)] = ["Timer", "ChangeRate", "Value", "TransitionTime"],
            [typeof(DynamicWeatherSaveState)] = ["Overcast", "Fog", "PrecipitationIntensity", "PrecipitationLiquidity", "FogDistanceIncreasing", "StableWeatherTimer", "PrecipitationIntensityDelayTimer"],
            [typeof(EndOfTrainSaveState)] = ["DeviceId", "EndOfTrainState"],
            [typeof(FreightAnimationSaveState)] = ["IntakeOffset", "IntakeWidth", "PickupType", "Offset", "LoadingAreaLength", "AboveLoadingAreaLength", "LoadPosition", "Loaded", "Container"],
            [typeof(FreightAnimationsSetSaveState)] = ["FreightWeight", "FreightType", "FreightAnimations", "EmptyAnimations"],
            [typeof(GameSaveHeader)] = ["GameVersion", "Route", "Path", "MultiplayerGame", "GameTime", "RealSaveTime", "InitialLocation", "PlayerLocation", "DebriefEvaluation", "DrivingSession"],
            [typeof(GameSaveState)] = ["GameVersion", "Route", "Path", "MultiplayerGame", "GameTime", "RealSaveTime", "InitialLocation", "PlayerLocation", "DebriefEvaluation", "DrivingSession", "Simulator", "Viewer", "Evaluation", "ProfileSelections"],
            [typeof(GearBoxSaveState)] = ["GearIndex", "NextGearIndex", "GearedUp", "GearedDown", "ClutchActive", "ClutchValue", "ManualGearUp", "ManualGearDown", "ManualGearChange", "ManualGearTimer"],
            [typeof(LocomotiveSaveState)] = ["Bell", "Sander", "Wiper", "VacuumExhauster", "OdometerResetPosition", "OdometerCountingForward", "OdometerCountingUp", "OdometerVisible", "MainReservoirPressure", "CompressorActive", "VacuumMainReservoirVacuum", "VacuumExhausterActive", "TrainBrakePipeLeak", "AverageForce", "AxleSpeed", "CabLight", "RearCab", "PowerReduction", "ScoopBroken", "WaterScoopDown", "CurrentTrackSandBoxCapacity", "AdhesionFilter", "GenericItem1", "GenericItem2", "CalculatedCarHeaterSteamUsage", "RemoteControlGroup", "DistributedPowerUnitId", "PreviousGearBoxNotch", "PreviousChangedGearBoxNotch", "CurrentLocomotiveSteamHeatBoilerWaterCapacity", "ThrottleController", "TrainBrakeController", "EngineBrakeController", "BrakemanBrakeController", "DynamicBrakeController", "SteamHeatController", "TrainControlSystemSaveState", "AxleSaveState", "CruiseControlSaveState", "PowerSupplySaveState", "ControlTrailerSaveState", "DieselLocomotiveSaveState", "SteamLocomotiveSaveState", "ManualBell", "BellState", "EmergencyPushButtonLatched", "LocalThrottlePercent", "CombinedDynamicBrakeEngaged", "CombinedDynamicBrakeCommandStartTime", "CombinedDynamicBrakeControllerStartTime", "CombinedLocalDynamicBrakePercent", "CombinedDynamicBrakeForce", "SelectedTrainType", "CabSpringReturn"],
            [typeof(MovingTableSaveState)] = ["Index", "ContinousMotion", "MoveToTarget", "MoveToAutoTarget", "TurntableFrameRate", "ConnectedTrackEnd", "SendNotifications", "Used", "RelativeFrontTraveller", "RelativeRearTraveller", "FinalFrontTraveller", "FinalRearTraveller", "TrainsOnTable", "WaitingTrains", "MotionDirection", "Offset", "ForwardConnection", "BackwardConnection", "TargetOffset", "RotationDirection", "AutoRotationDirection", "Target"],
            [typeof(NotchSaveState)] = ["CurrentValue", "Smooth", "NotchStateType"],
            [typeof(PantographSaveState)] = ["PantographState", "Time", "Delay"],
            [typeof(PickupSaveState)] = ["PickupStaticConsist", "TrainNumber", "TrainName", "StationPlatformReference", "Valid"],
            [typeof(PowerSupplySaveState)] = ["BatterySwitchState", "MasterKeyState", "ElectricTrainSupplySwitchState", "FrontElectricTrainSupplyCableConnected", "ElectricTrainSupplyState", "LowVoltagePowerSupplyState", "BatteryState", "VentilationState", "HeatingState", "AirConditioningState", "MainPowerSupplyState", "AuxiliaryPowerSupplyState", "CabPowerSupplyState", "HeatFlowRate", "ScriptName", "CircuitBreakerState", "TractionCutOffRelayState"],
            [typeof(ScriptedTrainControlSystemSaveState)] = ["ScriptName", "ScriptState", "IndexedSwitches", "IndexedLatchedButtons", "BuiltInVigilance"],
            [typeof(ServiceTrafficItemSaveState)] = ["ArrivalTime", "DepartureTime", "Distance", "PlatformId"],
            [typeof(SignalEnvironmentSaveState)] = ["Signals", "TrackCircuitSectionsCount", "TrackCircuitSections", "LocationPassingPathsEnabled", "SerializedDeadlockReferences", "GlobalDeadlockIndex", "SerializedDeadlockDetails"],
            [typeof(SignalItemSaveState)] = ["SignalItemType", "SignalItemState", "SignalIndex", "DistanceFound", "DistanceTrain", "DistanceObject", "PassengerSpeed", "FreightSpeed", "Flag", "ActualSpeed", "Processed"],
            [typeof(SignalSaveState)] = ["SignalIndex", "SignalRoute", "EnabledTrainNumber", "NextActiveSignals", "TrainRouteIndex", "HoldState", "JunctionsPassed", "FullRoute", "AllowPartialRoute", "PropagatedAhead", "PropagatedPreviously", "ForcePropagationOnApproachControl", "SignalNumClearAheadActive", "RequestedNumClearAhead", "ApproachControlCleared", "ApproachControlSet", "ClaimLocked", "OverridePermission", "LockedTrains"],
            [typeof(SimulatorSaveState)] = ["ClockTime", "Season", "Weather", "WeatherFile", "TimetableFile", "SignalEnvironmentSaveState", "MovingTables", "ActiveMovingTable", "Activity", "ContainerStationsWire", "TimeTablePoolsWire", "Trains", "TimetableTrains", "TimetableStartTrains", "TimetableAutoGeneratedTrains", "PlayerIsInCab", "AdvancedAdhesionEnabled"],
            [typeof(StationStopSaveState)] = ["StationStopType", "PlatformReference", "RouteIndex", "SubrouteIndex", "TrackCircuitSectionIndex", "TrackDirection", "ExitSignal", "HoldSignal", "NoWaitSignal", "NoClaimAllowed", "CallOnAllowed", "StopOffset", "ArrivalTime", "DepartureTime", "ActualArrival", "ActualDeparture", "StationStopPassed", "ConnectionsWaiting", "ConnectionsAwaited", "ConnnectionDetails", "ActualMinStopTime", "KeepClearFront", "KeepClearRear", "TerminalStop", "ForcePosition", "CloseupSignal", "Closeup", "RestrictPlatformToSignal", "ExtendPlatformToSignal", "EndStop"],
            [typeof(SteamGearingSaveState)] = ["GearRatio", "MotiveForceGearRatio", "MaxSpeedMpH", "DisplayMaxSpeedMpH", "MaxTractiveEffortLbf", "MaxIndicatedHorsePower", "BoilerLimited", "DavisA", "EngagedDavisA", "NeutralDavisA", "MaxBoilerOutputHorsePower", "ConfiguredMaxIndicatedHorsePower"],
            [typeof(SteamLocomotiveSaveState)] = ["RestoreGame", "CutoffController", "Injector1Controller", "Injector2Controller", "BlowerController", "DamperController", "FireboxDoorController", "FiringRateController", "SmallEjectorController", "LargeEjectorController", "BoilerHeatOut", "BoilerHeatIn", "PreviousBoilerHeatOut", "PreviousBoilerHeatSmoothed", "BurnRate", "TenderCoalMass", "RestoredMaxTotalCombinedWaterVolume", "RestoredCombinedTenderWaterVolume", "CumulativeWaterConsumption", "CurrentAuxTenderWaterVolume", "CurrentLocoTenderWaterVolume", "PreviousTenderWaterVolume", "SteamAuxTenderCoupled", "CylinderSteamUsage", "BoilerHeat", "BoilerMass", "BoilerPressure", "CoalExhausted", "WaterExhausted", "FireExhausted", "FuelBoost", "FuelBoostOnTimer", "FuelBoostResetTimer", "FuelBoostReset", "Injector1Active", "Injector1Fraction", "Injector2Active", "Injector2Fraction", "InjectorLockedOut", "InjectorLockOutTime", "InjectorLockOutResetTime", "WaterTempNew", "BkwDelta", "WaterFraction", "BoilerSteamHeat", "BoilerWaterHeat", "BoilerWaterDensity", "BoilerSteamDensity", "Evaporation", "FireMass", "FlueTemp", "SteamGearPosition", "FuelBurnRateSmoothed", "BoilerHeatSmoothed", "FuelRateSmoothed", "CylinderCocksOpen", "CompoundBypassOpen", "BlowdownValveOpen", "ManualFiring", "AiFiringOrder", "AiFiringOverride", "Gearing", "BurnRateFilterValue", "BoilerHeatFilterValue", "FuelRateFilterValue", "CylinderCockHeatLoss", "SafetyValveHeatLoss", "SafetyValveOpen", "SafetyValve2Open", "SafetyValve3Open", "SafetyValve4Open", "PendingInjectorWaterDebit", "HeatRatio", "PressureRatio", "FullBoilerHeatRatio", "MaxBoilerHeatRatio", "FusiblePlugBlown", "TotalSteamUsage", "PreviousTotalSteamUsage", "FullBoilerHeat", "FullMaxPressureBoilerHeat", "ShovelAnyway", "RadiationSteamLoss", "BlowerBurnEffect", "DamperBurnEffect", "BlowerSteamUsage", "BlowerOn", "HotStart", "SmokeColorFilterValue", "TenderWaterControllerValue"],
            [typeof(TimetablePoolDetailSaveState)] = ["StoragePath", "StoragePathTraveller", "StoragePathReverseTraveller", "StorageName", "AccessPaths", "StoredUnits", "ClaimedUnits", "StorageLength", "StorageOffset", "TableExitIndex", "TableVectorIndex", "TableMiddleEntry", "TableMiddleExit", "RemainingLength", "MaxStoredUnits"],
            [typeof(TimetablePoolSaveState)] = ["PoolType", "PoolName", "ForceCreation", "PoolDetails", "AccessDetails", "TurntableIndex", "TurntableApproachClearance", "TurntableReleaseClearance", "TurntableSpeed", "TurntableFrameRate"],
            [typeof(TimetableTrainSaveState)] = ["CloseUpStabling", "Created", "CreatedAhead", "CreatedFromPool", "CreatedInPool", "ConsistName", "CreatePoolDirection", "MaxAccelerationPassenger", "MaxDecelerationPassenger", "MaxAccelerationFreight", "MaxDecelerationFreight", "ActivationTime", "TriggeredActivationRequired", "ActivationTriggerSaveStates", "WaitInfoSaveStates", "WaitInfoAnySaveStates", "StableCallOn", "FormedTrainNumber", "FormedStaticTrain", "ExitPool", "PoolAccessSection", "PoolStorageIndex", "PoolExitDirection", "FormedFromTrainNumber", "TimetableFormationCommand", "OriginalAiTrainNumber", "InheritStationStop", "FormsAtStation", "AttachInfoSaveState", "DetachInfoSaveStates", "TrainOnTurntableSaveState", "ActiveDetaches", "DetachUnits", "DetachPosition", "DetachPending", "PickupTrains", "PickupStaticTrains", "PickupStaticOnForms", "PickupNeeded", "TransferStationDetailsSaveStates", "TransferTrainDetailSateStates", "NeedAttach", "NeedStationTransfer", "NeedTrainTransfer", "DelayedStarts", "ReverseAddedDelay", "DelayedStartState", "DelayedStart", "RemainingDelay", "SpeedSettings", "SpeedRestrictionActive", "CruiseDelayMax", "DriverOnlyOperation", "ForceReversal", "Briefing"],
            [typeof(TimetableTurntableControlSaveState)] = ["ParentIndex", "PoolName", "MovingTableState", "MovingTableAction", "StoragePathIndex", "AccessPathIndex", "ReverseFormation", "TurnTableExit", "ClearingDistance", "TrainSpeedMax", "TrainSpeedSignal", "TrainSpeedLimit", "StopPositionOnTurntable", "TrainOnTable", "TrainNumber", "FrontOnBoard", "RearOnBoard", "TableRelativeCarPositions"],
            [typeof(TrackCircuitPartialPathRouteSaveState)] = ["RouteElements"],
            [typeof(TrackCircuitPositionSaveState)] = ["TrackCircuitSectionIndex", "Direction", "Offset", "RouteListIndex", "TrackNodeIndex", "DistanceTravelled"],
            [typeof(TrackCircuitReversalInfoSaveState)] = ["Valid", "LastDivergeIndex", "FirstDivergeIndex", "DivergeSectorIndex", "DivergeOffset", "SignalAvailable", "SignalUsed", "LastSignalIndex", "FirstSignalIndex", "SignalSectorIndex", "SignalOffset", "ReverseReversalOffset", "ReversalIndex", "ReversalSectionIndex", "ReversalActionInserted"],
            [typeof(TrackCircuitRouteElementAlternativePathSaveState)] = ["PathIndex", "TrackCircuitSectionIndex"],
            [typeof(TrackCircuitRouteElementSaveState)] = ["TrackCircuitSectionIndex", "Direction", "OutPin", "AlternativePathStart", "AlternativePathEnd", "FacingPoint", "AlternativePathIndex", "MovingTableApproachPath"],
            [typeof(TrackCircuitRoutePathSaveState)] = ["ActivePath", "ActiveAlternativePath", "RoutePaths", "AlternativePaths", "Waitpoints", "LoopEnd", "OriginalSubPath", "ReversalInfoSaveStates"],
            [typeof(TrackCircuitSectionSaveState)] = ["Index", "SerializedActivePins", "JunctionSetManual", "JunctionLastRoute", "TrackCircuitState", "SerializedDeadlockTraps", "DeadlocksActive", "DeadlocksAwaited", "DeadlockReference", "SerializedDeadlockBoundaries"],
            [typeof(TrackCircuitStateSaveState)] = ["OccupationStates", "TrainReservation", "SignalReserved", "TrainPreReserved", "TrainClaimed", "Forced"],
            [typeof(TrackTravellerSaveState)] = ["TrackNodeIndex", "SectionIndex", "SectionOffset", "Direction", "TrackDataBaseType"],
            [typeof(TrafficItemSaveState)] = ["Efficiency", "PlatformStartId"],
            [typeof(TrainAxleSaveState)] = ["SlipPercentage", "SlipSpeed", "AxleForce"],
            [typeof(TrainBrakeCaptureState)] = ["Started", "Current", "Completed"],
            [typeof(TrainBrakeInteractionObservation)] = ["Header", "Motion"],
            [typeof(TrainBrakeMotionState)] = ["CurrentValue", "IntermediateValue", "NotchIndex", "Direction", "Target", "ToZero"],
            [typeof(TrainBrakeSaveState)] = ["EqualReservoirPressure", "BrakeLine2Pressure", "BrakeLine3Pressure", "BrakeLine4Pressure", "RetainerSetting", "RetainerPercent", "TrainBrakePipeVolume", "TrainBrakeCylinderVolume", "TrainBrakeSystemVolume", "CurrentTrainBrakeSystemVolume", "VacuumBrakeEqualizerLocomotive"],
            [typeof(TrainCarSaveState)] = ["UId", "Flipped", "CarId", "MotiveForce", "FrictionForce", "Speed", "CouplerSlack", "HeadLightState", "OriginalConsist", "PreviousTiltingZRot", "BrakesStuck", "CarHeatingInitialized", "SteamHoseLeakRateRandom", "CurrentCompartmentHeat", "SteamHeatMainPipeSteamPressure", "CompartmentHeaterOn", "BrakeSystemSaveState", "WagonSaveState", "EndOfTrainSaveState", "LocomotiveSaveState", "CachedAbsoluteSpeed"],
            [typeof(TrainSaveState)] = ["TrainCars", "TrainNumber", "TrainName", "Speed", "InitialSpeed", "Acceleration", "TrainType", "MultiUnitDirection", "MultiUnitThrottle", "MultiUnitGearboxIndex", "MultiUnitDynamicBrake", "DistributedPowerThrottle", "DistributedPowerDynamicBrake", "DistributedPowerMode", "TrainBrakeSaveState", "TravellerSaveState", "LeadLocomotive", "AiBrake", "SlipperySpotDistance", "SlipperySpotLength", "TrainMaximumSpeed", "AllowedMaximumSpeed", "AllowedSignalMaximumSpeed", "AllowedLimitMaximumSpeed", "AllowedTemporaryLimitMaximumSpeed", "AllowedAbsoluteSignalMaximumSpeed", "AllowedAbsoluteLimitMaximumSpeed", "AllowedAbsoluteTemporaryLimitMaximumSpeed", "BrakingTime", "ContinuousBrakingTime", "RunningTime", "IncorporatedTrainNumber", "IncorporatingTrainNumber", "AuxTenderCoupled", "TrainTilting", "ClaimState", "EvaluateTrainSpeed", "EvaluationIntervall", "EvaluationLogContents", "EvaluationFile", "ValidRoutes", "RoutePathSaveState", "OccupiedTracks", "HoldingSignals", "StationStopSaveStates", "LastStationStop", "AtStation", "ReadyToDepart", "CheckStations", "AttachToTrainNumber", "DisplayMessage", "Delay", "PassedSignalSpeeds", "LastPassedSignals", "LoopSection", "AuthoritySaveStates", "ServiceTrafficTime", "ServiceTrafficItemSaveStates", "TrainControlMode", "OutOfControlReason", "DistanceTravelled", "PresentPositions", "PreviousPositions", "DistanceTravelledActions", "Pathless", "DeadlockInfo", "AuxActionsSaveStates", "AiTrainSaveState", "TimetableTrainSaveState", "MultiUnitReverser", "IndependentDistributedPowerBrake", "PhysicsWindSpeed", "PhysicsWindDirection"],
            [typeof(TransferInfoSaveState)] = ["TransferType", "TransferUnits", "TransferUnitsCount", "TransferConsists", "TrainNumber", "TrainName", "StationPlatformReference", "Valid"],
            [typeof(TriggerActivationSaveState)] = ["ActivatedTrain", "ActivationType", "PlatformId", "ActivatedTrainName"],
            [typeof(ViewerSaveState)] = ["PlayerTrainIndex", "PlayerLocomotiveIndex", "SelectedTrainIndex", "SelectedCameraIndex", "CabOffset", "NightTexturesLoaded", "DayTexturesLoaded", "CameraStates", "CurrentCamera", "CabState2D", "CabState3D", "WeatherState", "FreeRoamCameraStates", "ActiveFreeRoamCameraIndex", "Cab3DEnabled", "Cab2DLetterboxed", "AbovegroundCameraIndex", "AbovegroundFreeRoamCameraIndex"],
            [typeof(WagonSaveState)] = ["WagonFile", "SoundValues", "PantographSaveStates", "DoorSaveStates", "CouplerSaveStates", "Friction", "DavisA", "DavisB", "DavisC", "StandstillFriction", "MergeSpeedFriction", "BelowMergeSpeed", "Mass", "MaxBrakeForce", "MaxHandbrakeForce", "CurrentSteamHeatBoilerFuelCapacity", "CurrentCarSteamHeatBoilerWaterCapacity", "CarInsideTemp", "WheelBrakeSlideProtectionActive", "WheelBrakeSlideProtectionTimer", "DerailClimbDistance", "DerailPossible", "DerailExpected", "DerailElapsedTime", "PowerSupplySaveStates", "FreightAnimationsSaveState", "WeightControllerSaveState", "BrakeSystemConvertedForSimplifiedControls"],
            [typeof(WaitInfoSaveState)] = ["WaitInfoType", "ActiveWait", "ActiveRouteIndex", "ActiveSubrouteIndex", "ActiveSectionIndex", "TrainNumber", "MaxDelay", "OwnDelay", "NotStarted", "AtStart", "WaitTrigger", "WaitEndTrigger", "WaitingTrainSubpathIndex", "WaitingTrainRouteIndex", "StationIndex", "HoldTime", "CheckPath", "CheckDirection"],
            [typeof(WeatherConditionFogSaveState)] = ["Time", "SetTime", "LiftTime", "Visibility", "Overcast"],
            [typeof(WeatherConditionOvercastSaveState)] = ["Time", "Overcast", "Variation", "RateOfChange", "Visibility"],
            [typeof(WeatherConditionPrecipitationSaveState)] = ["Time", "PrecipitationWeatherType", "Densitiy", "Variation", "RateOfChange", "Probability", "Spread", "VisibilityAtMinDensity", "VisibilityAtMaxDensity", "OvercastPrecipitationStart", "OvercastBuildUp", "PrecipitationStartPhase", "OvercastDispersion", "PrecipitationEndPhase", "OvercastCondition"],
            [typeof(WeatherSaveState)] = ["WeatherType", "RandomizeWeather", "FogVisibilityDistance", "OvercastFactor", "PrecipitationIntensity", "PrecipitationLiquidity", "WindDirection", "WindSpeed", "DynamicWeather", "AutomaticWeather"],

            [typeof(AllProfileSettingsModel)] = ["Id", "Name", "Version", "Tags", "Profile", "UpdateMode"],
            [typeof(ProfileDispatcherSettingsModel)] = ["Id", "Name", "Version", "Tags", "WindowSettings", "WindowScreen"],
            [typeof(ProfileKeyboardSettingsModel)] = ["Id", "Name", "Version", "Tags", "userCommands"],
            [typeof(ProfileModel)] = ["Id", "Name", "Version", "Tags"],
            [typeof(ProfileRailDriverSettingsModel)] = ["Id", "Name", "Version", "Tags"],
            [typeof(ProfileSelectionsModel)] = ["Id", "Name", "Version", "Tags", "FolderName", "RouteId", "ActivityType", "PathId", "ActivityId", "LocomotiveId", "WagonSetId", "StartTime", "TimetableSet", "TimetableName", "TimetableTrain", "TimetableDay", "WeatherChanges", "Season", "Weather", "GamePlayAction", "GameSaveFile"],
            [typeof(ProfileUserSettingsModel)] = ["Id", "Name", "Version", "Tags", "LogLevel", "LogFileName", "LogFilePath", "ErrorDialogEnabled", "ShapeWarnings", "ConfigurationMessages", "Language", "PressureUnit", "MeasurementUnit", "PerformanceTuner", "PerformanceTunerTarget", "PauseAtStart", "TcsScripts", "NotificationsTimeout", "Confirmations", "Alerter", "AlerterExternal", "SpeedControl", "WindowSettings", "ScreenMode", "WindowScreen", "PopupLocations", "PopupStatus", "PopupSettings", "OdometerShortDistances", "VibrationLevel", "SoundVolumePercent", "SoundDetailLevel", "ExternalSoundPassThruPercent", "MultiSamplingCount", "DynamicShadows", "ShadowAllShapes", "ModelInstancing", "OverheadWireType", "VerticalSync", "Cab2DStretch", "ViewingDistance", "FarMountainsViewingDistance", "FieldOfView", "ExtendedDetailLevelView", "DetailLevelBias", "VisibleDetailLevel", "AmbientBrightness", "ShadowMapBlur", "ShadowMapCount", "ShadowMapResolution", "SignalLightGlow", "AdvancedAdhesion", "AdhesionFilterSize", "AdhesionFactor", "AdhesionFactorChange", "WeatherDependentAdhesion", "CouplersBreak", "CurveDependentSpeedLimits", "SimplifiedControls", "SteamHotStart", "DieselEngineRun", "ElectricPowerConnected", "ActivityRandomizationLevel", "WeatherRandomizationLevel", "ComputerTrainDoors", "GraduatedRelease", "RetainersOnAllCars", "BrakePipeChargingRate", "SuperElevationLevel", "TrackGauge", "UseLocationPassingPaths", "MstsEnvironment", "ForcedRedStationStops", "ValidateBrakingParams", "MultiplayerUser", "MultiplayerHost", "MultiplayerPort", "WebServer", "WebServerPort", "DataLogger", "DataLogSeparator", "DataLogSpeedUnits", "DataLogStart", "DataLogPerformance", "DataLogPhysics", "DataLogMisc", "DataLogSteamPerformance", "EvaluationTrainSpeed", "EvaluationInterval", "EvaluationContent", "EvaluationStationStops", "Profiling", "ProfilingFrameCount", "ProfilingTime", "ProfilingFps", "ReplayPause", "ReplayPauseDuration", "MultiPlayer", "RecoveryRecording"],

            [typeof(SignalAspect)] = ["Aspect", "DrawStateName", "SpeedLimit", "AspectFlags"],
            [typeof(SignalConfigurationModel)] = ["Id", "Name", "Version", "Tags", "LightTextures", "SignalTypes", "SignalShapes", "ScriptFiles", "CustomFunctionTypes", "CustomNormalSubTypes"],
            [typeof(SignalDrawState)] = ["Index", "Name", "SemaphorePosition", "DrawStateLights"],
            [typeof(SignalLight)] = ["Name", "Radius", "SemaphoreChange"],
            [typeof(SignalLightTexture)] = ["Name", "TextureFile", "U0", "V0", "U1", "V1"],
            [typeof(SignalShape)] = ["ShapeFileName", "Description", "SubObjects"],
            [typeof(SignalSubObject)] = ["MatrixName", "Description", "SignalSubType", "SignalSubSignalType", "SubObjectFlags"],
            [typeof(SignalType)] = ["Name", "Script", "FunctionType", "NormalSubType", "SignalFlags", "FlashTimeOn", "FlashTimeOff", "TransitionTime", "LightTexture", "SemaphoreAnimationnDuration", "DayGlow", "NightGlow", "DayLight", "SignalClearAheadMode", "ClearAheadNumber", "Lights", "DrawStates", "SignalAspects", "ApproachControlLimitPosition", "ApproachControlLimitSpeed"],

            [typeof(CarSpawnerTrackItem)] = ["Location", "TrackItemIndex", "NodeIndex", "SectionDistance", "Flags"],
            [typeof(CrossoverTrackItem)] = ["Location", "TrackItemIndex", "NodeIndex", "SectionDistance", "Flags", "ShapeIndex", "LinkedCrossoverItem"],
            [typeof(EmptyTrackItem)] = ["TrackItemIndex", "NodeIndex", "SectionDistance", "Flags"],
            [typeof(EndNode)] = ["Location", "WorldTile", "Direction", "NodeIndex", "WorldId"],
            [typeof(HazardTrackItem)] = ["Location", "TrackItemIndex", "NodeIndex", "SectionDistance", "Flags"],
            [typeof(JunctionNode)] = ["Location", "WorldTile", "Direction", "NodeIndex", "WorldId", "OpeningAngle", "MainRoute", "ClearanceDistance", "ShapeIndex"],
            [typeof(LevelCrossingTrackItem)] = ["Location", "TrackItemIndex", "NodeIndex", "SectionDistance", "Flags"],
            [typeof(MilepostTrackItem)] = ["Location", "TrackItemIndex", "NodeIndex", "SectionDistance", "Flags", "DistanceValue"],
            [typeof(PickupTrackItem)] = ["Location", "TrackItemIndex", "NodeIndex", "SectionDistance", "Flags"],
            [typeof(PlatformTrackItem)] = ["Location", "TrackItemIndex", "NodeIndex", "SectionDistance", "Flags", "PlatformFlags", "LinkedPlatformItem", "StationName", "PlatformName", "MinWaitingTime", "PassengersWaiting"],
            [typeof(RoadLevelCrossingTrackItem)] = ["Location", "TrackItemIndex", "NodeIndex", "SectionDistance", "Flags"],
            [typeof(SidingTrackItem)] = ["Location", "TrackItemIndex", "NodeIndex", "SectionDistance", "Flags", "SidingFlags", "LinkedSidingItem", "SidingName"],
            [typeof(SignalDirection)] = ["NodeIndex", "JunctionPath"],
            [typeof(SignalTrackItem)] = ["Location", "TrackItemIndex", "NodeIndex", "SectionDistance", "Flags", "SignalFlags", "Direction", "SignalData", "SignalType", "SignalDirection", "NormalSignal"],
            [typeof(SoundRegionTrackItem)] = ["Location", "TrackItemIndex", "NodeIndex", "SectionDistance", "Flags", "SoundRegionData1", "SoundRegionData2", "SoundRegionData3"],
            [typeof(SpeedpostTrackItem)] = ["Location", "TrackItemIndex", "NodeIndex", "SectionDistance", "Flags", "SpeedValue", "AlternativeSpeedValue", "SpeedpostType", "Angle"],
            [typeof(TrackDatabase)] = ["endNodes", "vectorNodes", "junctionNodes", "sidingTrackItems", "platformTrackItems", "speedpostTrackItems", "milepostTrackItems", "hazardTrackItems", "pickupTrackItems", "levelCrossingTrackItems", "roadLevelCrossingTrackItems", "soundRegionTrackItems", "signalTrackItems", "crossoverTrackItems", "carSpawnerTrackItems", "emptyTrackItems", "TrackDataBaseType", "TrackItemSelectors", "TrackNodeConnectors"],
            [typeof(TrackItemIndex)] = ["TrackItems"],
            [typeof(TrackModel)] = ["Id", "Name", "Version", "Tags", "TrackDatabase", "RoadDatabase"],
            [typeof(TrackNodeConnector)] = ["ConnectorType", "Link", "Direction"],
            [typeof(TrackNodeConnectorIndex)] = ["NodeIndex", "InboundCount", "TrackNodeConnectors"],
            [typeof(TrackSection)] = ["SectionIndex", "Gauge", "Length", "Curved", "Radius", "Angle"],
            [typeof(TrackSectionModel)] = ["Id", "Name", "Version", "Tags", "TrackSections", "TrackShapes", "TrackShapePaths"],
            [typeof(TrackShape)] = ["ShapeIndex", "FileName", "MainRoute", "ClearanceDistance", "ShapeType"],
            [typeof(TrackShapeOffset)] = ["Offset", "AngularOffset"],
            [typeof(TrackShapePath)] = ["TrackSections", "ShapeOffset"],
            [typeof(VectorNode)] = ["Location", "WorldTile", "NodeIndex", "WorldId", "VectorSections", "EndLocation"],
            [typeof(VectorSectionNode)] = ["Location", "WorldTile", "Direction", "NodeIndex", "WorldId", "EndLocation", "Flag1", "Flag2", "ShapeIndex"],
        };

        [TestMethod]
        [DynamicData(nameof(ExpectedTypes))]
        public void MemberOrderMatchesSnapshot(Type modelType)
        {
            ArgumentNullException.ThrowIfNull(modelType);

            string[] expected = Expected[modelType];
            string[] actual = SerializedMembers(modelType).Select(member => member.Name).ToArray();
            Assert.AreSequenceEqual(expected, actual, $"Serialized member order for {modelType.FullName} changed.{Environment.NewLine}" +
                $"Expected: [{string.Join(", ", expected)}]{Environment.NewLine}" +
                $"Actual:   [{string.Join(", ", actual)}]{Environment.NewLine}" +
                "Append new members LAST (never insert ahead of existing/derived members) and update the expected list. See ADR 0001.");
        }

        [TestMethod]
        public void ContentLayoutMatchesMinimumVersion()
        {
            List<string> layout = [$"{FileNameExtensions.SaveFile}|{FileNameExtensions.ImportedFile}"];
            foreach (Type type in DiscoverMemoryPackableModelTypes()
                .Where(type => type.Namespace is "FreeTrainSimulator.Models.Content" or "FreeTrainSimulator.Models.Track" or "FreeTrainSimulator.Models.Signalling")
                .OrderBy(type => type.FullName, StringComparer.Ordinal))
            {
                CustomAttributeData format = type.CustomAttributes.Single(attribute => attribute.AttributeType == typeof(MemoryPackableAttribute));
                ModelResolverAttribute storage = type.GetCustomAttribute<ModelResolverAttribute>(inherit: false);
                layout.Add($"{type.FullName}|{string.Join(",", format.ConstructorArguments)}|{storage?.Folder}|{storage?.FileExtension}|{storage?.ImportAware}");
                foreach (MemberInfo member in SerializedMembers(type))
                {
                    Type memberType = member is PropertyInfo property ? property.PropertyType : ((FieldInfo)member).FieldType;
                    layout.Add($"{member.Name}:{memberType}");
                }
            }

            string actual = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', layout))));
            string version = ContentModel.MinimumVersion;
            ContentLayoutsByVersion.TryGetValue(version, out string expected);
            Assert.AreEqual(expected, actual,
                $"Content layout no longer matches the baseline for {version}. For an intentional change, review authored-content compatibility, " +
                $"raise ContentModel.MinimumVersion, and add a new baseline with fingerprint {actual}. Do not raise the saved-game minimum for a content-only change.");
        }

        [TestMethod]
        public void EveryMemoryPackableTypeHasSnapshot()
        {
            IEnumerable<Type> discovered = DiscoverMemoryPackableModelTypes();
            List<string> missing = discovered.Where(type => !Expected.ContainsKey(type)).Select(type => type.FullName).OrderBy(name => name, StringComparer.Ordinal).ToList();

            Assert.IsEmpty(missing,
                $"These [MemoryPackable] model types have no member-order snapshot and are unguarded against the append-only rule:{Environment.NewLine}" +
                $"{string.Join(Environment.NewLine, missing)}{Environment.NewLine}" +
                "Add each to the Expected dictionary with its serialized member order.");
        }

        [TestMethod]
        public void SnapshotDictionaryHasNoStaleEntries()
        {
            HashSet<Type> discovered = DiscoverMemoryPackableModelTypes().ToHashSet();
            List<string> stale = Expected.Keys.Where(type => !discovered.Contains(type)).Select(type => type.FullName).OrderBy(name => name, StringComparer.Ordinal).ToList();

            Assert.IsEmpty(stale,
                $"These Expected entries no longer correspond to a [MemoryPackable] model type and should be removed:{Environment.NewLine}" +
                $"{string.Join(Environment.NewLine, stale)}");
        }

        public static IEnumerable<object[]> ExpectedTypes => Expected.Keys.Select(type => new object[] { type });

        private static IEnumerable<Type> DiscoverMemoryPackableModelTypes()
        {
            return typeof(PathModel).Assembly.GetTypes()
                .Where(type => type.GetCustomAttribute<MemoryPackableAttribute>() != null && !type.IsAbstract && !type.IsGenericTypeDefinition);
        }

        // Approximates the MemoryPack Sequential flattened member order: walk the type hierarchy base-first and, for
        // each type, take its declared public instance properties (metadata/declaration order) that MemoryPack
        // serializes. A property is serialized when it has a getter and is either settable (set/init) or backed by a
        // [MemoryPackConstructor] parameter (get-only records such as PathNode.Location). [MemoryPackIgnore] members
        // (inherited by overrides) and the compiler-generated record EqualityContract are excluded. For types mixing
        // serialized fields and auto-properties, their backing fields let us compare order in the same metadata table.
        private static List<MemberInfo> SerializedMembers(Type modelType)
        {
            HashSet<string> constructorParameters = MemoryPackConstructorParameterNames(modelType);

            List<Type> hierarchy = new List<Type>();
            for (Type current = modelType; current != null && current != typeof(object); current = current.BaseType)
                hierarchy.Add(current);
            hierarchy.Reverse();

            List<MemberInfo> members = new List<MemberInfo>();
            foreach (Type type in hierarchy)
            {
                const BindingFlags declaredInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
                List<PropertyInfo> properties = new List<PropertyInfo>();
                foreach (PropertyInfo property in type.GetProperties(declaredInstance))
                {
                    if (property.GetMethod == null)
                        continue;
                    bool explicitlyIncluded = property.GetCustomAttribute<MemoryPackIncludeAttribute>(inherit: true) != null;
                    if (!property.GetMethod.IsPublic && !explicitlyIncluded)
                        continue;
                    bool settable = property.SetMethod != null;
                    bool constructorBacked = constructorParameters.Contains(property.Name);
                    if (!settable && !constructorBacked)
                        continue;
                    if (property.GetCustomAttribute<MemoryPackIgnoreAttribute>(inherit: true) != null)
                        continue;
                    if (property.Name == "EqualityContract")
                        continue;
                    properties.Add(property);
                }

                FieldInfo[] fields = type.GetFields(declaredInstance).Where(field =>
                    (field.IsPublic || field.GetCustomAttribute<MemoryPackIncludeAttribute>() != null)
                    && field.GetCustomAttribute<MemoryPackIgnoreAttribute>() == null).ToArray();
                if (fields.Length == 0)
                {
                    members.AddRange(properties);
                    continue;
                }

                List<(int Order, MemberInfo Member)> orderedMembers = fields.Select(field => (field.MetadataToken, (MemberInfo)field)).ToList();
                foreach (PropertyInfo property in properties)
                {
                    FieldInfo backingField = type.GetField($"<{property.Name}>k__BackingField", declaredInstance);
                    Assert.IsNotNull(backingField, $"Cannot determine the order of {type.FullName}.{property.Name} relative to serialized fields.");
                    orderedMembers.Add((backingField.MetadataToken, property));
                }
                members.AddRange(orderedMembers.OrderBy(member => member.Order).Select(member => member.Member));
            }
            return members;
        }

        private static HashSet<string> MemoryPackConstructorParameterNames(Type modelType)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ConstructorInfo constructor in modelType.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
            {
                if (constructor.GetCustomAttribute<MemoryPackConstructorAttribute>() == null)
                    continue;
                foreach (ParameterInfo parameter in constructor.GetParameters())
                    _ = names.Add(parameter.Name);
            }
            return names;
        }
    }
}
