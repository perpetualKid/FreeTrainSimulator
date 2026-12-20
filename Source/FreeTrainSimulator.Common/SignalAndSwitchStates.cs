namespace FreeTrainSimulator.Common
{
    public enum SignalState
    {
        Clear,
        Lock,
        Approach,
        Manual,
        CallOn,
    }

    public enum SwitchState
    {
        Invalid = -1,
        MainRoute,
        SideRoute,
    }
}