namespace FreeTrainSimulator.Common
{
    public enum TimetableFormationCommand
    {
        TerminationFormed,
        TerminationTriggered,
        Detached,
        Created,
        None,
    }

    public enum TriggerActivationType
    {
        Start,
        Dispose,
        StationStop,
        StationDepart,
    }

    public enum DetachPositionInfo
    {
        Start,
        Station,
        Section,
        End,
        Activation,
    }

    public enum TransferUnits
    {
        OnlyPower,
        LeadingPower,
        AllLeadingPower,
        TrailingPower,
        AllTrailingPower,
        NonPower,
        UnitsAtFront,
        UnitsAtEnd,
        Consists
    }
}