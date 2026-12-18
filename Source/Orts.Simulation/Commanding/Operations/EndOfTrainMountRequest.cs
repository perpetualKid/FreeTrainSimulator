using System;
using System.Linq;
using System.Security.Cryptography;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>Mount or remove an EOT device on the original stopped player consist.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record EndOfTrainMountRequest
    {
        public required bool? Mount { get; init; }
        public required int? TrainNumber { get; init; }
        public required int? LeadIndex { get; init; }
        public required string ConsistFingerprint { get; init; }

        /// <summary>The content path relative to the EOT devices folder.</summary>
        public required string StockPath { get; init; }

        internal bool PayloadValid() => Mount.HasValue && TrainNumber >= 0 && LeadIndex >= 0
            && ConsistFingerprint?.Length == SHA256.HashSizeInBytes * 2 && ConsistFingerprint.All(char.IsAsciiHexDigitUpper)
            && IsDevicePath(StockPath);

        internal static bool IsDevicePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length > 512 || !path.EndsWith(".eot", StringComparison.OrdinalIgnoreCase) || path.IndexOfAny(['\\', ':', '<', '>', '"', '|', '?', '*']) >= 0 || path.Any(char.IsControl))
                return false;
            string[] parts = path.Split('/');
            return parts.Length == 2 && parts.All(part => part.Length > 0 && !part.EndsWith('.') && !part.EndsWith(' '));
        }
    }
}