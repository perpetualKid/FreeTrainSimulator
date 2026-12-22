using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.Handler;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.SaveState
{
    public static partial class SaveBrowseCatalog
    {
        /// <summary>Reads discovery metadata only; does not open snapshot payloads.</summary>
        public static async Task<ImmutableDictionary<string, GameSaveHeader>> DiscoverAsync(string userDataFolder, CancellationToken cancellationToken)
        {
            ImmutableDictionary<string, GameSaveHeader>.Builder saves = ImmutableDictionary.CreateBuilder<string, GameSaveHeader>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in SaveFileResolver.EnumerateSaveFiles(userDataFolder, string.Empty, includeDedicatedFolder: true))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    GameSaveHeader header = await GameSaveModelHandler.ReadHeaderAsync(path, cancellationToken).ConfigureAwait(false);
                    if (header != null)
                        saves[path] = header with { ImportedFolderName = await ImportedSaveFolder.ReadAsync(path, header.Route, cancellationToken).ConfigureAwait(false) };
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    LogReadSaveHeaderFailure(ApplicationSession.GetLogger(typeof(SaveBrowseCatalog)), path, error);
                }
            }
            return saves.ToImmutable();
        }

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Could not browse save header '{SavePath}'.")]
        private static partial void LogReadSaveHeaderFailure(ILogger logger, string savePath, Exception error);
    }
}