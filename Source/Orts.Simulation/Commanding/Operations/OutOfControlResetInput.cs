using System.Collections.Immutable;
using System.Security.Cryptography;

using FreeTrainSimulator.Common;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record OutOfControlResetInput : IJournalInput
    {
        /// <summary>The native input boundary in simulation clock seconds.</summary>
        public required double ClockTime { get; init; }

        /// <summary>The original lead and incident identity.</summary>
        public required OutOfControlResetRequest Request { get; init; }

        /// <summary>The pre-reset Explore authority proof.</summary>
        public required ImmutableArray<byte> BoundaryDigest { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime) && Request?.PayloadValid() == true
            && Request.Reason == OutOfControlReason.PassedAtDanger && Request.ModeBeforeIncident == TrainControlMode.Explorer
            && !BoundaryDigest.IsDefault && BoundaryDigest.Length == SHA256.HashSizeInBytes;
    }
}