using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.IO;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;

using MemoryPack;

namespace FreeTrainSimulator.Toolbox.PathEditing
{
    internal static class PathSourceBaseline
    {
        internal const string Tag = "PathSourceBaseline";
        internal const string SourceTag = "MstsSourcePath";
        private const string directoryName = "SourceBaselines";
        private const string fileEnding = ".path.baseline";

        internal static async Task<PathModel> AttachAsync(PathModel native, PathModel openedImport, RouteModelHeader route, CancellationToken cancellationToken)
        {
            if (openedImport == null || native.Tags?.ContainsKey(Tag) == true)
                return native;

            return await AttachRevisionAsync(native, MemoryPackSerializer.Serialize(openedImport), route, cancellationToken).ConfigureAwait(false);
        }

        internal static async Task<PathModel> AttachRevisionAsync(PathModel native, byte[] payload, RouteModelHeader route, CancellationToken cancellationToken)
        {
            string digest = PathSourceUpdate.Digest(payload);
            string file = FilePath(route, digest);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            if (!File.Exists(file))
            {
                try
                {
                    await FileStreamOperations.PublishWithDiskFlushAsync(file, FileAccess.Write, false,
                        (stream, token) => stream.WriteAsync(payload, token), cancellationToken).ConfigureAwait(false);
                    return WithReference(native, digest);
                }
                catch (IOException) when (File.Exists(file)) { }
            }

            byte[] existing = await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false);
            if (!payload.AsSpan().SequenceEqual(existing))
                throw new IOException($"Path source baseline does not match its digest: {file}");

            return WithReference(native, digest);
        }

        private static PathModel WithReference(PathModel native, string digest) =>
            native with { Tags = (native.Tags ?? ImmutableDictionary<string, string>.Empty).SetItem(Tag, digest) };

        internal static ImmutableDictionary<string, string> RemoveReferences(ImmutableDictionary<string, string> tags) =>
            tags?.Remove(Tag).Remove(SourceTag);

        internal static bool ValidDigest(string digest) => digest?.Length == 64 && digest.AsSpan().IndexOfAnyExcept("0123456789ABCDEF") < 0;

        internal static string FilePath(RouteModelHeader route, string digest) =>
            Path.Combine(ModelFileResolver<PathModelHeader>.FolderPath(route), directoryName, digest + fileEnding);
    }
}