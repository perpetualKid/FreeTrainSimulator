namespace FreeTrainSimulator.Common.Snapshots
{
    public interface ISaveStateRestoreApi<TSaveState, TRuntime>
        where TSaveState : class
        where TRuntime : ISaveStateApi<TSaveState>
    {
        TRuntime CreateRuntimeTarget(TSaveState saveState);
    }
}