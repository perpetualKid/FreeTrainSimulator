namespace Orts.Simulation.Commanding.Operations
{
    internal enum JournalBrakeInputKind : byte
    {
        StartIncrease = 1,
        StartDecrease = 2,
        StopIncrease = 3,
        StopDecrease = 4,
        SetValue = 5,
    }
}