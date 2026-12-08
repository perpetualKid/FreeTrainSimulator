using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Logging
{

    /// <summary>A scheduled payload. Construction and decoding do not record or apply it.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class ReplayEntry<T> : IReplayEntry where T : class
    {
        /// <summary>Gets the effective clock, including the original start time for completed holds.</summary>
        public double ClockTime { get; }

        /// <summary>Gets the passive operation data.</summary>
        public T Payload { get; }

        public ReplayEntry(double clockTime, T payload)
        {
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));

            ArgumentNullException.ThrowIfNull(payload);
            ClockTime = clockTime;
            Payload = payload;
        }
    }
}