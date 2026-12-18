using System;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>Passive applied input for the built-in train brake identified by the baseline.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalBrakeInput : JournalInput
    {
        /// <summary>Gets the original native input, not a completed-hold projection.</summary>
        public JournalBrakeInputKind Kind { get; }
        /// <summary>Gets the optional start target or the required direct value, depending on kind.</summary>
        public float? Value { get; }
        /// <summary>Gets whether a decrease start requested the native decrease-to-zero mode.</summary>
        public bool ToZero { get; }

        public override bool PayloadValid() => true;

        public JournalBrakeInput(double clockTime, JournalBrakeInputKind kind, float? value, bool toZero) : base(clockTime)
        {
            if (!Enum.IsDefined(kind))
                throw new ArgumentOutOfRangeException(nameof(kind));
            if ((value.HasValue && !float.IsFinite(value.Value)) || (kind is JournalBrakeInputKind.SetValue or JournalBrakeInputKind.SetPercent && !value.HasValue)
                || (kind is JournalBrakeInputKind.StopIncrease or JournalBrakeInputKind.StopDecrease && value.HasValue))
                throw new ArgumentException("The journal brake input has an invalid value for its kind.", nameof(value));
            if (toZero && kind != JournalBrakeInputKind.StartDecrease)
                throw new ArgumentException("Decrease-to-zero requires a decrease start.", nameof(toZero));
            Kind = kind;
            Value = value;
            ToZero = toZero;
        }
    }
}