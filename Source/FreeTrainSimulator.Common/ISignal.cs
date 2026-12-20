namespace FreeTrainSimulator.Common
{
    public interface ISignal
    {
        SignalState State { get; set; }
        public bool CallOnEnabled { get; }
    }
}