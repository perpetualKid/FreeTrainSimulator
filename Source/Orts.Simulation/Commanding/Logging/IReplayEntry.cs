namespace Orts.Simulation.Commanding.Logging
{
    /// <summary>The scheduling contract shared by passive records and remaining legacy commands.</summary>
    public interface IReplayEntry
    {
        /// <summary>Gets the value of <see cref="Simulator.ClockTime"/> in seconds at which this entry is due.</summary>
        double ClockTime { get; }
    }
}