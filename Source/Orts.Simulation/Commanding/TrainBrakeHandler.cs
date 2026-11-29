using System;

using FreeTrainSimulator.Online.Operations;

using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    /// <summary>Applies concrete brake inputs to a resolved locomotive without recording another command.</summary>
    public static class TrainBrakeHandler
    {
        /// <summary>Starts the existing conditional target ramp, preserving equal/null/wrong-direction no-ops.</summary>
        public static void ApplyAdjustment(MSTSLocomotive locomotive, TrainBrakeAdjustment adjustment)
        {
            ArgumentNullException.ThrowIfNull(locomotive);
            ArgumentNullException.ThrowIfNull(adjustment);
            if (adjustment.Target.HasValue && !float.IsFinite(adjustment.Target.Value))
                throw new ArgumentOutOfRangeException(nameof(adjustment));
            locomotive.TrainBrakeChangeTo(adjustment.Increase, adjustment.Target);
        }

        /// <summary>Applies a direct value through native controller and feedback behavior without a ramp.</summary>
        public static void ApplyValue(MSTSLocomotive locomotive, TrainBrakeValue value)
        {
            ArgumentNullException.ThrowIfNull(locomotive);
            ArgumentNullException.ThrowIfNull(value);
            if (!float.IsFinite(value.Value))
                throw new ArgumentOutOfRangeException(nameof(value));
            locomotive.ApplyTrainBrakeValue(value.Value);
        }
    }
}