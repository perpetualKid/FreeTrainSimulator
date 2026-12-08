using System.Threading;
using System.Threading.Tasks;

namespace Orts.Simulation.Commanding.Logging
{
    /// <summary>A frozen replay prefix that can be published after its snapshot file succeeds.</summary>
    public sealed class PendingReplaySave
    {
        private readonly string filePath;
        private readonly IReplayEntry[] entries;

        internal PendingReplaySave(string filePath, IReplayEntry[] entries)
        {
            this.filePath = filePath;
            this.entries = entries;
        }

        /// <summary>Blocking adapter for callers that cannot await replay publication.</summary>
        public void Publish() => PublishAsync(CancellationToken.None).GetAwaiter().GetResult();

        /// <summary>Replaces the destination only after writing the complete replay.</summary>
        public Task PublishAsync(CancellationToken cancellationToken) => ReplayFile.WriteAsync(filePath, entries, cancellationToken);
    }
}