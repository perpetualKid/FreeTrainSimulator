using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Toolbox.PathEditing;
using GetText;
using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Toolbox
{
    internal sealed partial class ToolboxSession
    {
        [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Cannot save train path because the active route or path changed before save submission.")]
        private static partial void LogTrainPathSaveSubmissionStale(ILogger logger);

        [LoggerMessage(EventId = 7, Level = LogLevel.Information, Message = "Save As for train path '{PathId}' was not confirmed.")]
        private static partial void LogTrainPathSaveAsNotConfirmed(ILogger logger, string pathId);

        [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "Cannot save train path because the active route or path changed before persistence began.")]
        private static partial void LogTrainPathPersistenceStale(ILogger logger);

        [LoggerMessage(EventId = 9, Level = LogLevel.Warning, Message = "{Reason}")]
        private static partial void LogTrainPathPersistenceBlocked(ILogger logger, string reason);

        [LoggerMessage(EventId = 10, Level = LogLevel.Warning, Message = "Train path persistence succeeded, but save finalization was canceled: {Reason}")]
        private static partial void LogTrainPathSaveFinalizationCanceled(ILogger logger, string reason);

        [LoggerMessage(EventId = 11, Level = LogLevel.Information, Message = "Train path save was canceled: {Reason}")]
        private static partial void LogTrainPathSaveCanceled(ILogger logger, string reason);

        [LoggerMessage(EventId = 12, Level = LogLevel.Error, Message = "Train path persistence succeeded, but save finalization failed.")]
        private static partial void LogTrainPathSaveFinalizationFailed(ILogger logger, Exception exception);

        [LoggerMessage(EventId = 13, Level = LogLevel.Error, Message = "Failed to save train path.")]
        private static partial void LogTrainPathSaveFailed(ILogger logger, Exception exception);

        [LoggerMessage(EventId = 14, Level = LogLevel.Information, Message = "Train path list refresh was canceled after save: {Reason}")]
        private static partial void LogTrainPathListRefreshCanceled(ILogger logger, string reason);

        [LoggerMessage(EventId = 15, Level = LogLevel.Error, Message = "Failed to refresh the train path list after save.")]
        private static partial void LogTrainPathListRefreshFailed(ILogger logger, Exception exception);

        private PathEditor saveDialogEditor;
        private PathModel saveDialogSource;
        private long saveDialogRouteVersion;
        private readonly SemaphoreSlim pathWriteGate = new SemaphoreSlim(1, 1);

        private Task<T> SerializePathWrite<T>(Func<Task<T>> write) => SerializePathWrite(write, lifetime.Token);

        private async Task<T> SerializePathWrite<T>(Func<Task<T>> write, CancellationToken cancellationToken)
        {
            await pathWriteGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return await write().ConfigureAwait(false);
            }
            finally
            {
                _ = pathWriteGate.Release();
            }
        }

        internal TrainPathSaveState CaptureTrainPathSaveState()
        {
            if (IsStopping)
                throw new InvalidOperationException("The Toolbox session is stopping.");

            PathModel pathModel = pathEditor?.TryCaptureCurrentPathModel();

            if (pathModel == null)
                return null;

            saveDialogEditor = pathEditor;
            saveDialogSource = pathModel;
            saveDialogRouteVersion = routeContentVersion;
            PathModelHeader pathDetails = new PathModelHeader
            {
                Id = pathModel.Id,
                Name = pathModel.Name,
                Start = pathModel.Start,
                End = pathModel.End,
                PlayerPath = pathModel.PlayerPath,
            };
            return new TrainPathSaveState(pathDetails, pathModel.Id);
        }

        internal Task<bool> TrainPathIdExistsAsync(string pathId) => RunAsync(() =>
        {
            RouteModelHeader route = selectedRoute;
            return Task.FromResult(!string.IsNullOrWhiteSpace(pathId) && route != null && route.PathExists(pathId));
        });

        internal Task SubmitTrainPathSaveAsync(TrainPathSaveRequest saveRequest) => RunAsync(() => SerializePathWrite(async () =>
        {
            await SavePathCoreAsync(saveRequest).ConfigureAwait(false);
            return true;
        }));

        internal Task<PathSourceUpdate> PreviewPathSourceUpdateAsync() => RunAsync(() =>
        {
            PathEditor editor = pathEditor;
            PathModel path = editor?.TryCaptureCurrentPathModel();
            long revision = editor?.CompositionRevision ?? 0;
            return editor?.CanUpdateSource(path, revision) == true
                ? PathSourceUpdate.PreviewAsync(path, revision, selectedRoute, routeContentVersion, editor.RuntimeTrackWorld, lifetime.Token)
                : Task.FromResult(PathSourceUpdate.Refusal(CatalogManager.Catalog.GetString("Open a saved native path with no pending edits before updating it from source.")));
        });

        internal Task<string> ApplyPathSourceUpdateAsync(PathSourceUpdate preview) => RunAsync(() => SerializePathWrite(async () =>
        {
            PathEditor editor = null;
            long routeVersion = 0;
            PathSaveOperation operation = await game.InvokeOnGameThreadAsync(() =>
            {
                editor = pathEditor;
                routeVersion = routeContentVersion;
                return Task.FromResult(!IsStopping && preview.Candidate != null && preview.RouteVersion == routeVersion && ReferenceEquals(preview.Route, selectedRoute)
                    ? editor?.BeginSourceUpdate(preview, lifetime.Token) : null);
            }).ConfigureAwait(false);
            Catalog catalog = CatalogManager.Catalog;
            if (operation == null)
                return catalog.GetString("The active route or path changed. Review the source update again.");

            PathPersistenceValidationResult result = await PathSaveOperationConsumer.ConsumeAsync(editor, operation, game.InvokeOnGameThreadAsync).ConfigureAwait(false);
            if (!result.PersistenceAllowed)
                return result.FailureMessage;

            string message = catalog.GetString("Source update saved.");
            await game.InvokeOnGameThreadAsync(() =>
            {
                if (ReferenceEquals(editor, pathEditor) && ReferenceEquals(editor.TryCaptureCurrentPathModel(), result.PathModel))
                    game.HostedServices?.TrainPathToolWindow?.CompleteSavedPath(operation.SourcePathId, result.PathModel.Id, result.PathModel, message);
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            await RefreshSavedPathComparisonAfterSaveAsync(preview.Route, routeVersion, result.PathModel.Id).ConfigureAwait(false);
            await RefreshPathListAfterSaveAsync(preview.Route, routeVersion).ConfigureAwait(false);
            return message;
        }));

        private async Task SavePathCoreAsync(TrainPathSaveRequest saveRequest)
        {
            ArgumentNullException.ThrowIfNull(saveRequest);
            PathEditor editor = pathEditor;
            RouteModelHeader route = selectedRoute;
            PathModel submittedSourceModel = editor?.TryCaptureCurrentPathModel();
            long saveRouteContentVersion = routeContentVersion;

            if (editor == null || route == null || !ReferenceEquals(editor, saveDialogEditor)
                || !ReferenceEquals(submittedSourceModel, saveDialogSource) || saveDialogRouteVersion != saveRouteContentVersion
                || !string.Equals(editor.PathId, saveRequest.SourcePathId, StringComparison.OrdinalIgnoreCase))
            {
                LogTrainPathSaveSubmissionStale(Logger);
                return;
            }

            PathSaveOperation operation = null;

            try
            {
                bool targetPathExists = route.PathExists(saveRequest.PathDetails.Id);

                if (!saveRequest.CanSubmit(targetPathExists))
                {
                    LogTrainPathSaveAsNotConfirmed(Logger, saveRequest.PathDetails.Id);
                    return;
                }

                operation = await game.InvokeOnGameThreadAsync(() =>
                {
                    if (IsStopping || saveRouteContentVersion != routeContentVersion || !ReferenceEquals(selectedRoute, route)
                        || !ReferenceEquals(pathEditor, editor) || !ReferenceEquals(editor.TryCaptureCurrentPathModel(), submittedSourceModel))
                    {
                        LogTrainPathPersistenceStale(Logger);
                        return Task.FromResult<PathSaveOperation>(null);
                    }
                    return Task.FromResult(editor.BeginSave(saveRequest.PathDetails));
                }).ConfigureAwait(false);

                if (operation == null)
                    return;

                // Once persistence starts, drain its actual result, even after session cancellation.
                PathPersistenceValidationResult validation = await PathSaveOperationConsumer.ConsumeAsync(editor, operation, game.InvokeOnGameThreadAsync).ConfigureAwait(false);
                if (!validation.PersistenceAllowed)
                {
                    LogTrainPathPersistenceBlocked(Logger, validation.FailureMessage);
                    await game.InvokeOnGameThreadAsync(() =>
                    {
                        if (ReferenceEquals(pathEditor, editor))
                            game.HostedServices?.TrainPathToolWindow?.ReportBlockedSave(validation, operation.SourceModel);
                        return Task.CompletedTask;
                    }).ConfigureAwait(false);
                    return;
                }
                bool saveCompletionApplied = await game.InvokeOnGameThreadAsync(() =>
                {
                    bool current = ReferenceEquals(pathEditor, editor) && ReferenceEquals(editor.TryCaptureCurrentPathModel(), validation.PathModel);
                    return Task.FromResult(current && (game.HostedServices?.TrainPathToolWindow?.CompleteSavedPath(operation.SourcePathId,
                        validation.PathModel.Id, validation.PathModel, game.Catalog.GetString("Path saved.")) ?? true));
                }).ConfigureAwait(false);

                if (!saveCompletionApplied)
                    return;
            }
            catch (OperationCanceledException ex)
            {
                if (PersistenceSucceeded(operation))
                {
                    LogTrainPathSaveFinalizationCanceled(Logger, ex.Message);
                    return;
                }
                LogTrainPathSaveCanceled(Logger, ex.Message);
                await ReportTrainPathStatusWarningAsync(editor, saveRequest.SourcePathId, operation?.SourceModel ?? submittedSourceModel,
                    game.Catalog.GetString("Path save was canceled. Your changes are still available; try saving again.")).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                if (PersistenceSucceeded(operation))
                {
                    LogTrainPathSaveFinalizationFailed(Logger, ex);
                    return;
                }
                LogTrainPathSaveFailed(Logger, ex);
                string message = ex is UnauthorizedAccessException
                    ? game.Catalog.GetString("The path could not be saved because access was denied. Your changes are still available; try saving again.")
                    : game.Catalog.GetString("The path could not be saved. Your changes are still available; try saving again.");
                await ReportTrainPathStatusWarningAsync(editor, saveRequest.SourcePathId, operation?.SourceModel ?? submittedSourceModel, message).ConfigureAwait(false);
                return;
            }
            finally
            {
                // Persistence owns the saved baseline even when the editor that initiated it is no longer current.
                if (PersistenceSucceeded(operation))
                {
                    await RefreshSavedPathComparisonAfterSaveAsync(route, saveRouteContentVersion, (await operation.PersistenceTask.ConfigureAwait(false)).PathModel.Id).ConfigureAwait(false);
                    await RefreshPathListAfterSaveAsync(route, saveRouteContentVersion).ConfigureAwait(false);
                }
            }
        }

        private static bool PersistenceSucceeded(PathSaveOperation operation)
            => operation?.PersistenceTask.IsCompletedSuccessfully == true && operation.PersistenceTask.Result.PersistenceAllowed;

        private Task ReportTrainPathStatusWarningAsync(PathEditor editor, string expectedPathId, PathModel expectedSourceModel, string message)
            => game.InvokeOnGameThreadAsync(() =>
            {
                if (ReferenceEquals(pathEditor, editor) && string.Equals(editor.PathId, expectedPathId, StringComparison.OrdinalIgnoreCase))
                    game.HostedServices?.TrainPathToolWindow?.ReportSaveFailure(message, expectedSourceModel);
                return Task.CompletedTask;
            });

        private async Task RefreshPathListAfterSaveAsync(RouteModelHeader route, long saveRouteContentVersion)
        {
            try
            {
                long? refreshVersion = await game.InvokeOnGameThreadAsync(() =>
                {
                    if (IsStopping || saveRouteContentVersion != routeContentVersion || !ReferenceEquals(selectedRoute, route))
                        return Task.FromResult<long?>(null);

                    return Task.FromResult<long?>(Interlocked.Increment(ref pathListRefreshVersion));
                }).ConfigureAwait(false);
                if (!refreshVersion.HasValue)
                    return;

                ImmutableArray<PathModelHeader> paths = await route.GetRoutePaths(CancellationToken.None).WaitAsync(lifetime.Token).ConfigureAwait(false);
                await game.InvokeOnGameThreadAsync(() =>
                {
                    if (!IsStopping && refreshVersion == pathListRefreshVersion && saveRouteContentVersion == routeContentVersion && ReferenceEquals(selectedRoute, route))
                    {
                        menuPaths = paths;
                        menuPath = PathEntry(pathEditor?.TryCaptureCurrentPathModel());
                        PublishMenu();
                        game.HostedServices?.TrainPathToolWindow?.UpdatePaths(paths);
                        PublishSavedPathComparisons();
                    }
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex)
            {
                LogTrainPathListRefreshCanceled(Logger, ex.Message);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                LogTrainPathListRefreshFailed(Logger, ex);
            }
        }
    }
}
