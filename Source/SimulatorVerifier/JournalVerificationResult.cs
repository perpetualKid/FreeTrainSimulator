namespace FreeTrainSimulator.SimulatorVerifier
{
    internal sealed class JournalActual
    {
        public double CutoffClock { get; }
        public double Brake { get; }
        public bool TornTail { get; }

        public JournalActual(double cutoffClock, double brake, bool tornTail)
        {
            CutoffClock = cutoffClock;
            Brake = brake;
            TornTail = tornTail;
        }
    }

    internal sealed class JournalExpected
    {
        public double CutoffClock { get; }
        public double Brake { get; }
        public bool TornTail { get; }
        public double ClockTolerance { get; }
        public double BrakeTolerance { get; }

        public JournalExpected(double cutoffClock, double brake, bool tornTail, double clockTolerance, double brakeTolerance)
        {
            CutoffClock = cutoffClock;
            Brake = brake;
            TornTail = tornTail;
            ClockTolerance = clockTolerance;
            BrakeTolerance = brakeTolerance;
        }
    }
}
