namespace Orts.Simulation.Timetables
{
    internal static class PoolAccessState
    {
        // Nonnegative values are storage indices; negative values are access results.
        public const int PoolClaimed = -1;
        public const int PoolOverflow = -2;
        public const int PoolInvalid = -3;
    }
}