using Orts.Simulation.Commanding.Logging;

namespace Orts.Simulation.Commanding
{
    /// <summary>
    /// A legacy executable replay entry. Commands with a shared receiver require it to be bound
    /// before execution. Replay files use the supported typed entries rather than serializing commands.
    /// </summary>
    public interface ICommand : IReplayEntry
    {
        /// <summary>
        /// The simulation clock at which the command is due, including the original start of continuous commands.
        /// </summary>
        new double ClockTime { get; set; }

        /// <summary>
        /// Call the Receiver to repeat the Command.
        /// Each class of command shares a single object, the Receiver, and the command executes by
        /// call methods of the Receiver.
        /// </summary>
        void Redo();

        /// <summary>
        /// Print the content of the command.
        /// </summary>
        void Report();
    }

    /// <summary>A recorded change to the view that does not take control of the simulation.</summary>
    public interface IPresentationCommand : ICommand
    {
    }
}
