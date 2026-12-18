using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable]
    public sealed partial record TractionSwitchRequest
    {
        public required TractionSwitchDevice Device { get; init; }
        public required TractionSwitchAction Action { get; init; }

        internal bool PayloadValid() => Device is TractionSwitchDevice.CircuitBreaker or TractionSwitchDevice.TractionCutOffRelay
            && Action is >= TractionSwitchAction.CloseOrder and <= TractionSwitchAction.RemoveClosingAuthorization;

        internal static TractionSwitchAction ButtonRelease(TractionSwitchAction action) => action switch
        {
            TractionSwitchAction.PressCloseButton or TractionSwitchAction.ReleaseCloseButton => TractionSwitchAction.ReleaseCloseButton,
            TractionSwitchAction.PressOpenButton or TractionSwitchAction.ReleaseOpenButton => TractionSwitchAction.ReleaseOpenButton,
            _ => TractionSwitchAction.None,
        };
    }
}