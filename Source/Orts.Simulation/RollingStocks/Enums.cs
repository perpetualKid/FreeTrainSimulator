namespace Orts.Simulation.RollingStocks
{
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
}