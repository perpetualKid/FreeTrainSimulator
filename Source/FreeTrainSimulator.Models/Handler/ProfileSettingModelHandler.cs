using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.IO;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.Settings;

using MemoryPack;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.Handler
{
    /// <summary>
    /// Generic handler for per-profile settings files (<see cref="ProfileSettingsModelBase"/>
    /// subclasses). Reads and writes MemoryPack-serialized settings using a pooled buffer
    /// for efficiency, producing files such as <c>.usersettings</c>, <c>.keyboardsettings</c>,
    /// <c>.raildriversettings</c>, etc.
    /// </summary>
    /// <typeparam name="TSettingsModel">The concrete settings model type to serialize.</typeparam>
    internal sealed partial class ProfileSettingModelHandler<TSettingsModel> where TSettingsModel : ProfileSettingsModelBase
    {
        public const string SaveStateExtension = FileNameExtensions.SaveFile;

        //public static void SetValueByName(TSettingsModel instance, string propertyName, object value)
        //{
        //    IOrderedEnumerable<PropertyInfo> properties = typeof(TSettingsModel).GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(p => p.Name);
        //    properties.Where(p => p.Name == propertyName).FirstOrDefault()?.SetValue(instance, value);
        //}

        internal static async Task<TSettingsModel> FromFile(TSettingsModel instance, CancellationToken cancellationToken)
        {
            string targetFileName = ModelFileResolver<TSettingsModel>.FilePath(instance) + SaveStateExtension;

            if (!File.Exists(targetFileName))
                return instance;

            try
            {
                return await FileStreamOperations.ReadAsync(targetFileName, FileShare.Read, 4096, FileOptions.None, ReadSettingsAsync, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is MemoryPackSerializationException or InvalidDataException or EndOfStreamException)
            {
                LogReadFailure(ApplicationSession.GetLogger(typeof(ProfileSettingModelHandler<TSettingsModel>)), targetFileName, error.Message);
                return instance;
            }

            async Task<TSettingsModel> ReadSettingsAsync(FileStream stream, CancellationToken token)
            {
                long length = stream.Length;
                if (length <= 0 || length > Array.MaxLength)
                    throw new InvalidDataException("Invalid profile settings file length.");

                byte[] buffer = ArrayPool<byte>.Shared.Rent((int)length);
                try
                {
                    await stream.ReadExactlyAsync(buffer.AsMemory(0, (int)length), token).ConfigureAwait(false);
                    MemoryPackSerializer.Deserialize(buffer.AsSpan(0, (int)length), ref instance, null);
                    return instance;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }

        internal static async Task<TSettingsModel> ToFile(TSettingsModel model, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(model, nameof(model));
            cancellationToken.ThrowIfCancellationRequested();

            string targetFileName = ModelFileResolver<TSettingsModel>.FilePath(model) + SaveStateExtension;

            model.RefreshModel();

            try
            {
                _ = Directory.CreateDirectory(Path.GetDirectoryName(targetFileName));

                await FileStreamOperations.PublishOrReplaceAsync(targetFileName,
                    (stream, token) => MemoryPackSerializer.SerializeAsync(stream, model, null, token), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogSaveFailure(ApplicationSession.GetLogger(typeof(ProfileSettingModelHandler<TSettingsModel>)), ex.Message);
                throw;
            }
            return model;
        }

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Could not read profile settings '{Path}': {ErrorMessage}")]
        private static partial void LogReadFailure(ILogger logger, string path, string errorMessage);

        [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "{ErrorMessage}")]
        private static partial void LogSaveFailure(ILogger logger, string errorMessage);
    }
}
