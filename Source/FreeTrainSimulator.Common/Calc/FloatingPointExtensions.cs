namespace FreeTrainSimulator.Common.Calc
{
    public static class FloatingPointExtensions
    {
        /// <summary>Returns true for finite values strictly greater than zero.</summary>
        public static bool IsFinitePositive(this double value) => double.IsFinite(value) && value > 0;

        /// <summary>Returns true for finite values greater than or equal to zero, including signed zero.</summary>
        public static bool IsFiniteNonNegative(this double value) => double.IsFinite(value) && value >= 0;
    }
}