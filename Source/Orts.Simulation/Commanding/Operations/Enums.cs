namespace Orts.Simulation.Commanding.Operations
{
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