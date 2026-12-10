namespace Orts.Simulation.Commanding.Operations
{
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