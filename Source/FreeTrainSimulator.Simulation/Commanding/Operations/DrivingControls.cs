namespace FreeTrainSimulator.Simulation.Commanding.Operations
{
    /// <summary>Logical traction and brake demand, each normalized to [0, 1].</summary>
    public readonly record struct DrivingControls
    {
        public double Traction { get; init; }
        public double Brake { get; init; }

        public bool PayloadValid() => Traction >= 0 && Traction <= 1 && Brake >= 0 && Brake <= 1;
    }
}