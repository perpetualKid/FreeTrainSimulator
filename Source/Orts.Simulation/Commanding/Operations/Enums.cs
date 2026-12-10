namespace Orts.Simulation.Commanding.Operations
{
    public enum HeadlightAction
    {
        Increase = 1,
        Decrease = 2,
        RailDriverSwitch = 3,
    }

    internal enum JournalBrakeInputKind : byte
    {
        StartIncrease = 1,
        StartDecrease = 2,
        StopIncrease = 3,
        StopDecrease = 4,
        SetValue = 5,
    }

    public enum OdometerResetEdge
    {
        Press = 1,
        Release = 2,
    }
}