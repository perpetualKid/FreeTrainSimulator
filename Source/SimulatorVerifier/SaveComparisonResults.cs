namespace FreeTrainSimulator.SimulatorVerifier
{
    internal sealed class SaveActual
    {
        public double DistanceMeters { get; }
        public double TileX { get; }
        public double TileZ { get; }

        public SaveActual(double distanceMeters, double tileX, double tileZ)
        {
            DistanceMeters = distanceMeters;
            TileX = tileX;
            TileZ = tileZ;
        }
    }

    internal sealed class SaveExpected
    {
        public double MaximumDistanceMeters { get; }
        public double TileX { get; }
        public double TileZ { get; }

        public SaveExpected(double maximumDistanceMeters, double tileX, double tileZ)
        {
            MaximumDistanceMeters = maximumDistanceMeters;
            TileX = tileX;
            TileZ = tileZ;
        }
    }
}
