using System.Linq;
using System.Security.Cryptography;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A distributed-power operation addressed to the current player consist.</summary>
    [MemoryPackable(GenerateType.VersionTolerant)]
    public sealed partial record DistributedPowerRequest
    {
        /// <summary>The native train operation to apply.</summary>
        [MemoryPackOrder(0)]
        public required DistributedPowerAction Action { get; init; }

        /// <summary>The player train's runtime number.</summary>
        [MemoryPackOrder(1)]
        public required int? TrainNumber { get; init; }

        /// <summary>The lead locomotive's slot in the ordered consist.</summary>
        [MemoryPackOrder(2)]
        public required int? LeadIndex { get; init; }

        /// <summary>SHA-256 fingerprint of the ordered vehicles and their pre-action remote groups.</summary>
        [MemoryPackOrder(3)]
        public required string ConsistFingerprint { get; init; }

        internal bool IsValid() => Action is >= DistributedPowerAction.MoveToFront and <= DistributedPowerAction.Decrease
            && TrainNumber.HasValue && LeadIndex >= 0 && ConsistFingerprint?.Length == SHA256.HashSizeInBytes * 2
            && ConsistFingerprint.All(char.IsAsciiHexDigitUpper);
    }
}