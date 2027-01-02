using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Runtime.Track;

using GetText;

using MemoryPack;

namespace FreeTrainSimulator.Toolbox.PathEditing
{
    internal sealed record PathSourceUpdate
    {
        internal required string Message { get; init; }
        internal PathModel Candidate { get; init; }
        internal bool UpdatesTraversal { get; init; }
        internal PathModel EditorModel { get; init; }
        internal long EditorRevision { get; init; }
        internal long RouteVersion { get; init; }
        internal RouteModelHeader Route { get; init; }
        internal string NativeDigest { get; init; }
        internal string IncomingDigest { get; init; }
        internal byte[] IncomingBytes { get; init; }

        internal static async Task<PathSourceUpdate> PreviewAsync(PathModel editorModel, long revision, RouteModelHeader route, long routeVersion, TrackWorld trackWorld, CancellationToken token)
        {
            Catalog catalog = CatalogManager.Catalog;
            if (editorModel == null || editorModel.Imported || route == null || !ValidId(editorModel.Id))
                return Refusal(catalog.GetString("Open a saved native path before applying a source update."));

            string nativeFile = ModelFileResolver<PathModelHeader>.FilePath(editorModel.Id, route) + FileNameExtensions.SaveFile;
            try
            {
                byte[] nativeBytes = await File.ReadAllBytesAsync(nativeFile, token).ConfigureAwait(false);
                PathModel native = MemoryPackSerializer.Deserialize<PathModel>(nativeBytes);
                if (native == null || !SameId(native.Id, editorModel.Id) || native.Tags == null ||
                    !native.Tags.TryGetValue(PathSourceBaseline.Tag, out string baselineDigest) || !PathSourceBaseline.ValidDigest(baselineDigest))
                    return Refusal(catalog.GetString("This path has no verified source baseline."));

                byte[] baselineBytes = await File.ReadAllBytesAsync(PathSourceBaseline.FilePath(route, baselineDigest), token).ConfigureAwait(false);
                if (!string.Equals(Digest(baselineBytes), baselineDigest, StringComparison.Ordinal))
                    return Refusal(catalog.GetString("This path has no verified source baseline."));
                PathModel baseline = MemoryPackSerializer.Deserialize<PathModel>(baselineBytes);
                if (baseline == null || !ValidId(baseline.Id) || !MatchingSource(native, baseline))
                    return Refusal(catalog.GetString("The saved path and source baseline do not identify the same legacy path."));

                string importFile = ModelFileResolver<PathModelHeader>.FilePath(baseline.Id, route) + FileNameExtensions.ImportedFile;
                byte[] incomingBytes = await File.ReadAllBytesAsync(importFile, token).ConfigureAwait(false);
                PathModel incoming = MemoryPackSerializer.Deserialize<PathModel>(incomingBytes);
                if (incoming == null || !SameId(incoming.Id, baseline.Id) || !MatchingSource(baseline, incoming))
                    return Refusal(catalog.GetString("The latest import does not identify the same legacy path."));

                string incomingDigest = Digest(incomingBytes);
                if (string.Equals(incomingDigest, baselineDigest, StringComparison.Ordinal))
                    return Refusal(catalog.GetString("The source path has not changed since the last accepted import."));
                if (string.IsNullOrEmpty(baseline.Version) || !string.Equals(baseline.Version, incoming.Version, StringComparison.Ordinal) ||
                    baseline.PathNodes.IsDefault || native.PathNodes.IsDefault || incoming.PathNodes.IsDefault)
                    return Refusal(catalog.GetString("These source revisions cannot be compared safely because their captured data may differ."));

                List<string> changes = new List<string>();
                List<string> retained = new List<string>();
                List<string> conflicts = new List<string>();
                ImmutableArray<PathNode> traversal = native.PathNodes;
                string traversalLabel = catalog.GetString("Traversal, branches and operations");
                if (!baseline.PathNodes.SequenceEqual(incoming.PathNodes))
                {
                    PathPersistenceValidationResult original = PathPersistenceValidationPolicy.ValidateForPersistence(baseline, trackWorld);
                    PathPersistenceValidationResult latest = PathPersistenceValidationPolicy.ValidateForPersistence(incoming, trackWorld);
                    if (!CanCompareTraversal(original) || !CanCompareTraversal(latest))
                        return Refusal(catalog.GetString("The source traversal cannot be compared unambiguously on the loaded track."));

                    traversal = Merge(traversalLabel, original.PathModel.PathNodes, native.PathNodes, latest.PathModel.PathNodes,
                        static (left, right) => left.SequenceEqual(right));
                }
                else if (!baseline.PathNodes.SequenceEqual(native.PathNodes))
                {
                    PathPersistenceValidationResult original = PathPersistenceValidationPolicy.ValidateForPersistence(baseline, trackWorld);
                    if (!CanCompareTraversal(original) || !original.PathModel.PathNodes.SequenceEqual(native.PathNodes))
                        retained.Add(traversalLabel);
                }

                PathModel candidate = native with
                {
                    Name = Merge(catalog.GetString("Name"), baseline.Name, native.Name, incoming.Name, EqualityComparer<string>.Default.Equals),
                    Start = Merge(catalog.GetString("Start"), baseline.Start, native.Start, incoming.Start, EqualityComparer<string>.Default.Equals),
                    End = Merge(catalog.GetString("End"), baseline.End, native.End, incoming.End, EqualityComparer<string>.Default.Equals),
                    PlayerPath = Merge(catalog.GetString("Player path"), baseline.PlayerPath, native.PlayerPath, incoming.PlayerPath, EqualityComparer<bool>.Default.Equals),
                    PathNodes = traversal,
                };
                if (conflicts.Count != 0)
                    return Refusal(catalog.GetString("Source and native edits conflict in: {0}. No changes were applied.", string.Join(", ", conflicts)));

                return new PathSourceUpdate
                {
                    Message = string.Join(Environment.NewLine + Environment.NewLine, new[]
                    {
                        retained.Count == 0 ? null : catalog.GetString("Keep native changes in: {0}.", string.Join(", ", retained)),
                        changes.Count == 0
                            ? catalog.GetString("Accept the latest import as the baseline without changing path values?")
                            : catalog.GetString("Update from source: {0}. Apply and save?", string.Join(", ", changes)),
                    }.Where(static text => text != null)),
                    Candidate = candidate,
                    UpdatesTraversal = !traversal.Equals(native.PathNodes),
                    EditorModel = editorModel,
                    EditorRevision = revision,
                    RouteVersion = routeVersion,
                    Route = route,
                    NativeDigest = Digest(nativeBytes),
                    IncomingDigest = incomingDigest,
                    IncomingBytes = incomingBytes,
                };

                T Merge<T>(string field, T original, T local, T source, Func<T, T, bool> equal)
                {
                    if (equal(original, source) || equal(local, source))
                    {
                        if (!equal(original, local))
                            retained.Add(field);
                        return local;
                    }
                    if (!equal(original, local))
                    {
                        conflicts.Add(field);
                        return local;
                    }
                    changes.Add(field);
                    return source;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or MemoryPackSerializationException)
            {
                return Refusal(catalog.GetString("Cannot read the saved path, source baseline, or latest import: {0}", error.Message));
            }
        }

        private static bool CanCompareTraversal(PathPersistenceValidationResult result) => result.PersistenceAllowed &&
            !result.Resolution.Diagnostics.Any(static diagnostic => diagnostic.Code == PathRouteDiagnosticCode.AmbiguousRoute);

        private static bool MatchingSource(PathModel left, PathModel right) =>
            left.Tags != null && left.Tags.TryGetValue(PathSourceBaseline.SourceTag, out string leftSource) && !string.IsNullOrWhiteSpace(leftSource) &&
            right.Tags != null && right.Tags.TryGetValue(PathSourceBaseline.SourceTag, out string rightSource) && SameId(leftSource, rightSource);

        private static bool ValidId(string id) => !string.IsNullOrWhiteSpace(id) && id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
            !id.Contains('/') && !id.Contains('\\');

        private static bool SameId(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        internal static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

        internal static PathSourceUpdate Refusal(string message) => new PathSourceUpdate { Message = message };
    }
}