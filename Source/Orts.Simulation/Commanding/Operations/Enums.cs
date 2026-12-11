namespace Orts.Simulation.Commanding.Operations
{
    public enum EndOfTrainControl
    {
        None,
        CommTest,
        Disarm,
        ArmTwoWay,
        EmergencyBrake,
    }

    public enum MovingTableReplayKind
    {
        Unknown,
        Turntable,
        TransferTable,
    }

    public enum CarOperation
    {
        None,
        Handbrake,
        FrontBrakeHose,
        FrontAngleCock,
        RearAngleCock,
        BleedOffValve,
        FrontElectricTrainSupplyCable,
        Battery,
        MultipleUnitConnection,
        MainPower,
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

    public enum SteamHandleControl
    {
        None,
        Cutoff,
        Injector1,
        Injector2,
        Blower,
        Damper,
        FireboxDoor,
        FiringRate,
        SmallEjector,
        LargeEjector,
        SteamHeat,
    }

    public enum SteamHandleAction
    {
        None,
        Increase,
        Decrease,
        Stop,
        SetValue,
        SetPercent,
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