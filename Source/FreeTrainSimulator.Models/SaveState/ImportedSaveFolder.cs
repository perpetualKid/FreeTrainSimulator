using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.IO;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Local destination selected at import, not part of a portable save pack.</summary>
    public static class ImportedSaveFolder
    {
        internal const string Extension = ".importfolder";
        private const int MaxBytes = 4096;
        private static readonly UTF8Encoding encoding = new UTF8Encoding(false, true);

        public static async Task<string> ReadAsync(string savePath, string routeId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string associationPath = Path.ChangeExtension(savePath, Extension);
            if (!File.Exists(associationPath))
                return null;

            try
            {
                using (FileStream stream = File.OpenRead(associationPath))
                {
                    if (stream.Length is <= 0 or > MaxBytes)
                        throw new InvalidDataException("Invalid imported save folder association length.");
                    byte[] data = new byte[(int)stream.Length];
                    await stream.ReadExactlyAsync(data, cancellationToken).ConfigureAwait(false);
                    string[] fields = encoding.GetString(data).Split('\n');
                    if (fields.Length != 2 || !ValidField(fields[0]) || !ValidField(fields[1])
                        || !string.Equals(fields[0], routeId, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The imported save folder association does not match the saved route.");
                    return fields[1];
                }
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DecoderFallbackException error)
            {
                throw new InvalidDataException("Invalid imported save folder association encoding.", error);
            }
        }

        internal static Task PublishAsync(string savePath, string routeId, string folderName, CancellationToken cancellationToken)
        {
            if (!ValidField(routeId) || !ValidField(folderName) || encoding.GetByteCount(routeId + "\n" + folderName) > MaxBytes)
                throw new InvalidDataException("Invalid import destination folder or route identifier.");

            byte[] data = encoding.GetBytes(routeId + "\n" + folderName);
            return FileStreamOperations.PublishWithDiskFlushAsync(Path.ChangeExtension(savePath, Extension), FileAccess.Write, overwrite: false,
                (stream, token) => stream.WriteAsync(data, token), cancellationToken);
        }

        private static bool ValidField(string value) => !string.IsNullOrWhiteSpace(value) && value.AsSpan().IndexOfAny('\r', '\n', '\0') < 0;
    }
}