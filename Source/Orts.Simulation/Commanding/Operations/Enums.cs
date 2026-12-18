namespace Orts.Simulation.Commanding.Operations
{
    public enum AdhesionAction
    {
        ResetWheelSlip = 1,
        ToggleAdvancedAdhesion = 2,
    }

    public enum CruiseAuxiliaryAction
    {
        RestrictedSpeedZone = 1,
        ToggleTrainType,
        ZeroSpeed,
        DeltaSpeed,
    }

    /// <summary>A native cruise keyboard edge or explicit mode request.</summary>
    public enum CruiseControlAction
    {
        IncreaseSpeedPressed,
        IncreaseSpeedReleased,
        DecreaseSpeedPressed,
        DecreaseSpeedReleased,
        IncreaseForcePressed,
        IncreaseForceReleased,
        DecreaseForcePressed,
        DecreaseForceReleased,
        IncreaseRegulatorMode,
        DecreaseRegulatorMode,
        IncreaseSelectorModePressed,
        IncreaseSelectorModeReleased,
        DecreaseSelectorMode,
    }

    internal enum CombinedDynamicBrakeAction
    {
        None,
        Throttle,
        Arm,
        Brake,
        Disengage,
    }

    public enum DirectCruiseAction
    {
        SetSpeed = 1,
        PressSpeedPreset = 2,
        ReleaseSpeedPreset = 3,
        IncreaseAxles = 4,
        DecreaseAxles = 5,
    }

    internal enum JournalBrakeInputKind
    {
        StartIncrease = 1,
        StartDecrease = 2,
        StopIncrease = 3,
        StopDecrease = 4,
        SetValue = 5,
        SetPercent = 6,
    }

    internal enum CabSwitchAction
    {
        WipersOff = 1,
        WipersOn = 2,
        HeadlightIncrease = 3,
        HeadlightDecrease = 4,
        HeadlightRailDriverSwitch = 5,
        SanderOff = 6,
        SanderOn = 7,
        CabLightOff = 8,
        CabLightOn = 9,
        BellOff = 10,
        BellOn = 11,
        VacuumExhausterOff = 12,
        VacuumExhausterOn = 13,
        OpenLeftDoors = 14,
        CloseLeftDoors = 15,
        OpenRightDoors = 16,
        CloseRightDoors = 17,
        ApplyHandbrakes = 18,
        ReleaseHandbrakes = 19,
        AdvanceRetainers = 20,
        ResetRetainers = 21,
        ConnectHoses = 22,
        DisconnectHoses = 23,
        InitializeBrakes = 24,
        EmergencyPushButtonReleased = 25,
        EmergencyPushButtonPressed = 26,
        GenericItem1Off = 27,
        GenericItem1On = 28,
        GenericItem2Off = 29,
        GenericItem2On = 30,
        OdometerCountDown = 31,
        OdometerCountUp = 32,
        OdometerResetReleased = 33,
        OdometerResetPressed = 34,
        MasterKeyOff = 35,
        MasterKeyOn = 36,
        WaterScoopRaised = 37,
        WaterScoopLowered = 38,
    }

    internal enum VigilanceButton
    {
        Alerter = 1,
        Horn = 2,
    }

    public enum MovingTableReplayKind
    {
        Unknown,
        Turntable,
        TransferTable,
    }

    public enum DistributedPowerAction
    {
        None,
        MoveToFront,
        MoveToBack,
        Idle,
        Traction,
        DynamicBrake,
        Increase,
        Decrease,
    }

    public enum TcsControl
    {
        None,
        MomentaryButton,
        LatchedButton,
        Switch,
    }

    public enum SafetyControl
    {
        None,
        Alerter,
        EmergencyPushButton,
    }

    public enum BrakeHandle
    {
        None,
        Independent,
        Brakeman,
        Dynamic,
    }

    public enum BrakeHandleAction
    {
        None,
        StartIncrease,
        StopIncrease,
        StartDecrease,
        StopDecrease,
        SetValue,
    }

    public enum ThrottleReplayAction
    {
        None,
        IncreasePressed,
        IncreaseReleased,
        DecreasePressed,
        DecreaseReleased,
        SetValue,
        ToZero,
    }

    public enum TractionSwitchDevice
    {
        None,
        CircuitBreaker,
        TractionCutOffRelay,
    }

    public enum PlayerPowerAction
    {
        None,
        CloseBatterySwitch,
        OpenBatterySwitch,
        PressBatteryClose,
        ReleaseBatteryClose,
        PressBatteryOpen,
        ReleaseBatteryOpen,
        PressServiceRetention,
        ReleaseServiceRetention,
        PressServiceRetentionCancellation,
        ReleaseServiceRetentionCancellation,
        ToggleDieselEngine,
        SwitchOnElectricTrainSupply,
        SwitchOffElectricTrainSupply,
        ToggleHelperEngines,
    }

    public enum CabButton
    {
        None = 0,
        BailOff = 1,
        QuickRelease,
        Overcharge,
        Horn,
    }

    public enum CabButtonSource
    {
        DrivingCommand,
        Cab,
        RailDriver,
    }

    public enum TractionSwitchAction
    {
        None,
        CloseOrder,
        OpenOrder,
        PressCloseButton,
        ReleaseCloseButton,
        PressOpenButton,
        ReleaseOpenButton,
        GiveClosingAuthorization,
        RemoveClosingAuthorization,
    }

    public enum CameraReplayAction
    {
        None,
        EnterCab,
        LeaveCab,
        Cab2D,
        Cab3D,
        Front,
        Rear,
        Trackside,
        SpecialTrackside,
        Passenger,
        Brakeman,
        HeadOutFront,
        HeadOutRear,
        CreateFreeRoam,
        RecallFreeRoam,
        EnableCab3D,
        DisableCab3D,
        Reset,
        RotatePitch,
        RotateYaw,
        MouseRotate,
        MoveX,
        MoveY,
        MoveZ,
        Translate,
        TrackX,
        TrackY,
        TrackDistance,
        FirstCar,
        LastCar,
        PreviousCar,
        NextCar,
        BrowseForward,
        BrowseBackward,
        FieldOfView,
        PassengerViewpoint,
        Cab2DLetterbox,
        Cab2DShiftLeft,
        Cab2DShiftRight,
        Cab2DScroll,
        Cab2DPan,
        TracksidePan,
        TracksideElevation,
        TracksideZoom,
        TracksidePlacement,
    }

    public enum SteamFiremanAction
    {
        None,
        ShovelCoal,
        StartAddingFuel,
        StopAddingFuel,
        Reset,
    }

    public enum SteamFiringControl
    {
        None,
        ManualFiring,
        Injector1,
        Injector2,
    }

    public enum SteamValve
    {
        None,
        CylinderCocks,
        CompoundBypass,
        Blowdown,
    }

    public enum TrainBrakeEquipmentAction
    {
        None = 0,
        ApplyHandbrakes = 1,
        ReleaseHandbrakes = 2,
        AdvanceRetainers = 3,
        ResetRetainers = 4,
        ConnectHoses = 5,
        DisconnectHoses = 6,
    }

    public enum HeadlightAction
    {
        None = 0,
        Increase = 1,
        Decrease = 2,
        RailDriverSwitch = 3,
    }

    public enum OdometerResetEdge
    {
        None = 0,
        Press = 1,
        Release = 2,
    }
}