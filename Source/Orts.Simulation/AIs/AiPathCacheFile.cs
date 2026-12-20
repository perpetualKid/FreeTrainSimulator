using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Runtime;

using MemoryPack;

namespace Orts.Simulation.AIs
{
    internal static class AiPathCacheFile
    {
        internal const string CacheType = "Path-v2";

        internal static string TrackFingerprint(RuntimeDataResolver resolver) =>
            Fingerprint(resolver.TrackWorld.TrackDatabase) + Fingerprint(resolver.TrackSections);

        internal static AIPath LoadOrBuild(string filePath, PathModel source, string trackFingerprint)
        {
            string inputFingerprint = trackFingerprint + Fingerprint(source);
            if (File.Exists(filePath))
            {
                try
                {
                    byte[] file = File.ReadAllBytes(filePath);
                    if (file.Length <= SHA256.HashSizeInBytes || !file.AsSpan(0, SHA256.HashSizeInBytes).SequenceEqual(SHA256.HashData(file.AsSpan(SHA256.HashSizeInBytes))))
                        throw new InvalidDataException("Timetable path cache checksum does not match.");

                    AiPathCacheEntry cached = MemoryPackSerializer.Deserialize<AiPathCacheEntry>(file.AsSpan(SHA256.HashSizeInBytes));
                    if (cached?.InputFingerprint == inputFingerprint)
                        return new AIPath(source.Name, cached.Nodes);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or MemoryPackSerializationException)
                {
                    Trace.TraceWarning("Unable to read timetable path cache '{0}': {1}", filePath, error.Message);
                }
            }

            AIPath path = new AIPath(source, true);
            if (path.Nodes != null)
            {
                try
                {
                    byte[] payload = MemoryPackSerializer.Serialize(new AiPathCacheEntry
                    {
                        InputFingerprint = inputFingerprint,
                        Nodes = path.CaptureCacheNodes(),
                    });
                    using (FileStream stream = File.Create(filePath))
                    {
                        stream.Write(SHA256.HashData(payload));
                        stream.Write(payload);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or MemoryPackSerializationException)
                {
                    Trace.TraceWarning("Unable to write timetable path cache '{0}': {1}", filePath, error.Message);
                }
            }
            return path;
        }

        private static string Fingerprint<T>(T model) => Convert.ToHexString(SHA256.HashData(MemoryPackSerializer.Serialize(model)));
    }
}