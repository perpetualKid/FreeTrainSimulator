namespace FreeTrainSimulator.Common
{
    public interface IRuntimeReferenceResolver
    {
        ISignal SignalById(int signalId);

        /// <summary>
        /// Resolves an <see cref="IJunction"/> by the track node index of the junction node
        /// </summary>
        IJunction SwitchByNodeIndex(int nodeIndex);
    }
}