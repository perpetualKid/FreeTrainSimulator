using System;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.SaveState;

namespace FreeTrainSimulator.Models.Shim
{
    public static class GameSaveStateExtensions
    {
        /// <summary>Returns the path of the native save represented by the entry.</summary>
        public static string SourceFile(this GameSaveEntry entry) => entry?.Tags[GameSaveEntryHandler.SourceNameKey];

        /// <summary>Reads and validates the current contents of a native save file.</summary>
        public static Task<GameSaveState> ReadSaveAsync(string path, CancellationToken cancellationToken) =>
            GameSaveModelHandler.ReadAsync(path, cancellationToken);

        /// <summary>Publishes a standalone save without replacing an existing file.</summary>
        public static Task PublishNewAsync(this GameSaveState snapshot, string path, CancellationToken cancellationToken) =>
            GameSaveModelHandler.PublishNewAsync(path, snapshot, cancellationToken);

        /// <summary>Publishes the save and returns a separate task that reports whether a journal marker was linked.</summary>
        public static Task<Task<bool>> PublishNewWithTimelineAsync(this GameSaveState snapshot, string path, Guid sessionId, Guid checkpointId, Task<bool> markerDurability, CancellationToken cancellationToken) =>
            GameSaveModelHandler.PublishNewWithTimelineAsync(path, snapshot, sessionId, checkpointId, markerDurability, cancellationToken);

        /// <summary>Reads the recovery session association from a timeline companion file.</summary>
        public static Task<(Guid SessionId, bool HasMarkerLink)> ReadTimelineLinkAsync(string path, CancellationToken cancellationToken) =>
            GameSaveModelHandler.ReadTimelineLinkAsync(path, cancellationToken);

        /// <summary>Reads the session and checkpoint identities from a timeline companion without opening the save.</summary>
        public static Task<(Guid SessionId, Guid CheckpointId)> ReadTimelineMarkerAsync(string path, CancellationToken cancellationToken) =>
            GameSaveModelHandler.ReadTimelineMarkerAsync(path, cancellationToken);

        /// <summary>Opens a save and verifies its binding to the marker in its timeline companion before decoding it.</summary>
        public static Task<(Guid SessionId, Guid CheckpointId, GameSaveState Snapshot)> ReadMarkerCheckpointAsync(string savePath, CancellationToken cancellationToken) =>
            GameSaveModelHandler.ReadMarkerCheckpointAsync(savePath, cancellationToken);
    }
}