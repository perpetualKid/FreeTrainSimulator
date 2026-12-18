using System.Linq;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>Immediate consist refill or an edge of a continuous locomotive refill.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record RefillRequest
    {
        /// <summary>Null for immediate refill; otherwise the actual press or release edge.</summary>
        public required bool? Pressed { get; init; }

        /// <summary>The number of the recorded player train.</summary>
        public required int? TrainNumber { get; init; }

        /// <summary>The slot of the locomotive from which refill was requested.</summary>
        public required int? PlayerIndex { get; init; }

        /// <summary>Ordered stock identities and immediate refill eligibility.</summary>
        public required string ConsistFingerprint { get; init; }

        /// <summary>Exact pickup and controller for a hold; absent for immediate refill.</summary>
        public required RefillPickupState Pickup { get; init; }

        internal bool PayloadValid() => TrainNumber >= 0 && PlayerIndex >= 0
            && ConsistFingerprint?.Length == 64 && ConsistFingerprint.All(char.IsAsciiHexDigitUpper)
            && (Pressed.HasValue ? Pickup?.IsValid() == true : Pickup == null);
    }
}