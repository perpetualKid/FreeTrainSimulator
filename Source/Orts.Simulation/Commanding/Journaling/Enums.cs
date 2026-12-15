namespace Orts.Simulation.Commanding.Journaling
{
    internal enum CommandJournalStopReason
    {
        Clean,
        UnsupportedCommand,
        ReplayStarted,
        TargetChanged,
        ClockDiscontinuity,
        UnsupportedSimulationState,
        Overflow,
        InvalidInput,
        WriteFailure,
        RetentionLimitReached,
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

    // The journal frame stores the input kind as a one-byte payload marker.
    internal enum JournalInputKind : byte
    {
        BrakeInput = 1,
        ThrottlePercent = 2,
        ThrottleKey = 3,
        ThrottleToZero = 4,
        ReverserStep = 5,
        EngineBrakeKey = 6,
        DynamicBrakeKey = 7,
        VigilanceButton = 8,
        CabOccupancy = 9,
        VigilanceReset = 10,
        SaveMarker = 11,
        CabSwitch = 12,
        JunctionSwitch = 13,
        PlayerPower = 14,
        BrakeButton = 15,
        EngineBrakeValue = 16,
        BrakemanBrake = 17,
        DynamicBrakeValue = 18,
        EndOfTrainControl = 19,
        EndOfTrainMount = 20,
        ExplorerSignalRequest = 21,
        CarOperation = 22,
        ReverserPosition = 23,
        Pantograph = 24,
        TractionSwitch = 25,
        ImmediateRefill = 26,
        CabChange = 27,
        Uncouple = 28,
        DieselRefill = 29,
        ThrottleValue = 30,
        GearBoxValue = 31,
        GearBoxKey = 32,
        SteamValve = 33,
        SteamGear = 34,
        SteamFiring = 35,
        SteamFireman = 36,
        SteamBlower = 37,
        SteamInjectorFlow = 38,
    }
}