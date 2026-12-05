using System;
using System.Collections.Generic;

using MemoryPack;

namespace Orts.Simulation.Commanding
{
    /// <summary>Passive applied input for the built-in train brake identified by the baseline.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalBrakeInput : IReplayJournalInput
    {
        /// <summary>Gets the simulation clock at which the input was applied.</summary>
        public double ClockTime { get; }
        /// <summary>Gets the original native input, not a completed-hold projection.</summary>
        public JournalBrakeInputKind Kind { get; }
        /// <summary>Gets the optional start target or the required direct value, depending on kind.</summary>
        public float? Value { get; }
        /// <summary>Gets whether a decrease start requested the native decrease-to-zero mode.</summary>
        public bool ToZero { get; }

        public JournalBrakeInput(double clockTime, JournalBrakeInputKind kind, float? value, bool toZero)
        {
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));
            if (!Enum.IsDefined(kind))
                throw new ArgumentOutOfRangeException(nameof(kind));
            if ((value.HasValue && !float.IsFinite(value.Value)) || (kind == JournalBrakeInputKind.SetValue && !value.HasValue)
                || (kind is JournalBrakeInputKind.StopIncrease or JournalBrakeInputKind.StopDecrease && value.HasValue))
                throw new ArgumentException("The journal brake input has an invalid value for its kind.", nameof(value));
            if (toZero && kind != JournalBrakeInputKind.StartDecrease)
                throw new ArgumentException("Decrease-to-zero requires a decrease start.", nameof(toZero));
            ClockTime = clockTime;
            Kind = kind;
            Value = value;
            ToZero = toZero;
        }
    }
}