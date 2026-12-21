using System;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Graphics.MapView;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime;
using FreeTrainSimulator.Runtime.Track;
using FreeTrainSimulator.Toolbox.PathEditing;
using FreeTrainSimulator.Toolbox.ToolWindows;

using Microsoft.Extensions.Logging;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace FreeTrainSimulator.Toolbox
{
    public partial class GameWindow : Game
    {
        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "{Reason}")]
        private static partial void LogMoveNodeCommitFailed(ILogger logger, string reason);

        [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Unsupported map context menu action {Action}.")]
        private static partial void LogUnsupportedMapContextMenuAction(ILogger logger, MapContextMenuAction action);

        #region private declarations
        private static readonly Vector2 moveLeft = new Vector2(1, 0);
        private static readonly Vector2 moveRight = new Vector2(-1, 0);
        private static readonly Vector2 moveUp = new Vector2(0, 1);
        private static readonly Vector2 moveDown = new Vector2(0, -1);

        // Set while the left button is held and the pointer has moved, i.e. the interaction is a pan drag
        // rather than a click. Reset on every left button press.
        private bool pointerDraggedSinceLeftPress;

        #endregion

        private const int zoomAmplifier = 3;

        // Pointer radius, in screen pixels, used to hit test path nodes on the map surface.
        private const int nodeHitTestRadiusPixels = 10;

        /// <summary>
        /// Raised on the game thread when the user requests the map context menu. The WPF shell re-raises this
        /// on its dispatcher and shows the menu.
        /// </summary>
        internal event EventHandler<MapContextMenuRequestedEventArgs> MapContextMenuRequested;

        public void ChangeScreenMode()
        {
            SetScreenMode(currentScreenMode.Next());
        }

        public void CloseWindow()
        {
            PrepareExitApplication();
        }

        internal void PrepareExitApplication()
        {
            // The WPF shell owns the exit confirmation dialog; raise an event so it can prompt and then close
            // the window.
            ExitRequested?.Invoke(this, EventArgs.Empty);
        }

        public void MouseDragging(UserCommandArgs userCommandArgs)
        {
            if (userCommandArgs is PointerMoveCommandArgs mouseMoveCommandArgs && contentArea is IMapHostControl hostControl)
            {
                pointerDraggedSinceLeftPress = true;
                hostControl.UpdatePosition(mouseMoveCommandArgs.Delta);
            }
        }

        public void MouseWheel(UserCommandArgs userCommandArgs, KeyModifiers modifiers)
        {
            if (userCommandArgs is ScrollCommandArgs mouseWheelCommandArgs && contentArea is IMapHostControl hostControl)
            {
                hostControl.UpdateScaleAt(mouseWheelCommandArgs.Position, Math.Sign(mouseWheelCommandArgs.Delta) * ZoomAmplifier(modifiers));
            }
        }

        // Right click on the map surface: hit test the current path and ask the shell to show the context menu.
        // The hit test cascades node -> span -> map, so path-scoped actions stay reachable on empty map.
        internal void RequestMapContextMenu(UserCommandArgs userCommandArgs)
        {
            if (userCommandArgs is not PointerCommandArgs pointerCommandArgs)
                return;

            PathEditor editor = HostedPathEditor;
            ContentArea content = contentArea;
            if (editor == null || content == null)
                return;

            PointD location = content.ScreenToWorldCoordinates(pointerCommandArgs.Position);
            double tolerance = content.Scale > 0
                ? nodeHitTestRadiusPixels / content.Scale
                : 0;
            PathNode contextAnchor = TryCreateContextAnchor(location, tolerance);
            JunctionNode contextJunction = contextAnchor == null
                ? null
                : editor.RuntimeTrackWorld?.JunctionAt(contextAnchor.Location);

            MapContextMenuActionBuilder.MapContextMenuState state = new MapContextMenuActionBuilder.MapContextMenuState
            {
                IsPlacementActive = editor.IsPlacementActive,
                IsPlacingPassingBranchVia = editor.IsPlacingPassingBranchVia,
                CanConfirmPassingBranchVia = editor.IsPlacingPassingBranchVia && editor.CanCommitPlacement,
                IsBuildingRoute = editor.IsBuildingRoute,
                CanFinishPath = editor.CanFinishPath,
                CanSetStartAnchor = editor.CanPlaceStartAnchor,
                CanSetEndAnchor = editor.CanPlaceEndAnchor,
                CanUndo = editor.CanUndo,
                CanRedo = editor.CanRedo,
                CanContinuePath = editor.CanContinuePath,
                CanReResolvePath = editor.CanSnapToTrack,
                CanSavePath = hostedTrainPathToolWindow?.CanSavePath == true,
                CanStartNewPath = hostedTrainPathToolWindow?.CanCreatePath == true,
                IsNewPath = editor.IsNewPath,
                CanCancelPassingBranch = editor.CanCancelPassingBranch,
            };

            ImmutableArray<MapContextMenuItem> items;
            if (editor.TryGetPathNodeAt(location, tolerance, out int nodeIndex))
            {
                state = state with
                {
                    CanBeginPassingBranch = editor.CanBeginPassingBranch(nodeIndex),
                    CanCompletePassingBranch = editor.CanCompletePassingBranch(nodeIndex),
                    CanRejoinPassingBranchWithVia = editor.CanRejoinPassingBranchWithVia(nodeIndex),
                    CanRemovePassingBranch = editor.CanRemovePassingBranch(nodeIndex),
                    CanClearWaitPoint = editor.CanClearWaitPoint(nodeIndex),
                    CanSetReversalPoint = editor.CanSetReversalPoint(nodeIndex),
                    CanClearReversalPoint = editor.CanClearReversalPoint(nodeIndex),
                    CanRemoveViaPoint = editor.CanRemoveViaPoint(nodeIndex),
                    CanRepairNode = editor.CanRepairNode(nodeIndex),
                    CanRemoveRestOfPath = editor.CanRemoveRestOfPath(nodeIndex),
                };
                items = MapContextMenuActionBuilder.BuildForNode(
                    editor.TrainPath?.PathPoints[nodeIndex], nodeIndex, editor.CanMoveNode(nodeIndex), state, contextAnchor);
            }
            else if (editor.TryGetPathSpanAt(location, tolerance, out int fromNodeIndex, out PathNode placementAnchor))
            {
                state = state with { CanRemoveRestOfPath = editor.CanRemoveRestOfPath(fromNodeIndex) };
                items = MapContextMenuActionBuilder.BuildForSpan(fromNodeIndex, placementAnchor, editor.GetSpanCandidates(fromNodeIndex),
                    contextJunction?.NodeIndex ?? -1, state);
            }
            else
            {
                items = MapContextMenuActionBuilder.BuildForMap(state, contextAnchor);
                nodeIndex = -1;
            }

            if (items.IsDefaultOrEmpty)
                return;

            MapContextMenuRequested?.Invoke(this, new MapContextMenuRequestedEventArgs(
                pointerCommandArgs.Position.X, pointerCommandArgs.Position.Y, nodeIndex, items, editor));
        }

        // Left button press on the map surface: starts a new pointer interaction, which turns into a pan drag
        // only if the pointer subsequently moves.
        internal void BeginPointerInteraction(UserCommandArgs userCommandArgs)
        {
            pointerDraggedSinceLeftPress = false;
        }

        // Left button release on the map surface commits an in-progress node move to the previewed target
        // location.
        //
        // NOTE: this deliberately commits on release rather than on press, and only when the interaction was a
        // click rather than a pan drag; committing on press would consume the button-down that starts a pan and
        // move the node to whatever was under the pointer at that moment. If a future interaction model makes
        // panning and node moving mutually exclusive (for example an explicit move mode that disables panning),
        // this can be simplified back to a plain CommonUserCommand.PointerPressed handler without the
        // pointerDraggedSinceLeftPress guard.
        internal void CommitPendingNodeMove(UserCommandArgs userCommandArgs)
        {
            bool dragged = pointerDraggedSinceLeftPress;
            pointerDraggedSinceLeftPress = false;

            if (session?.IsStopping == true)
                return;

            PathEditor editor = HostedPathEditor;
            if (dragged || editor == null || !editor.CanCommitMoveNode)
                return;

            PathEditorCommandResult result = editor.CommitMoveNodeCommand();
            if (!result.Success)
                LogMoveNodeCommitFailed(Logger, result.Message);

            userCommandArgs?.Handled = true;
        }

        // Cancels an in-progress node move, leaving the path unchanged.
        internal void CancelPendingNodeMove(UserCommandArgs userCommandArgs)
        {
            PathEditor editor = HostedPathEditor;
            if (editor == null || !editor.IsMovingNode)
                return;

            _ = editor.CancelMoveNodeCommand();

            userCommandArgs?.Handled = true;
        }

        private void CancelPathEditorInteraction(UserCommandArgs userCommandArgs)
        {
            if (HostedPathEditor?.CanCancelPathInteraction != true)
                return;

            ExecutePathEditorKeyboardAction(userCommandArgs, toolWindow => toolWindow.CancelPathInteraction());
        }

        private void UndoPathEditor(UserCommandArgs userCommandArgs)
        {
            ExecutePathEditorKeyboardAction(userCommandArgs, toolWindow => toolWindow.Undo());
        }

        private void RedoPathEditor(UserCommandArgs userCommandArgs)
        {
            ExecutePathEditorKeyboardAction(userCommandArgs, toolWindow => toolWindow.Redo());
        }

        private void RemoveSelectedViaPoint(UserCommandArgs userCommandArgs)
        {
            PathEditor editor = HostedPathEditor;
            if (editor == null || !editor.CanRemoveViaPoint(editor.SelectedAuthoredNodeIndex))
                return;

            ExecutePathEditorKeyboardAction(userCommandArgs, toolWindow => toolWindow.RemoveSelectedViaPoint());
        }

        private void CommitPathPlacement(UserCommandArgs userCommandArgs)
        {
            PathEditor editor = HostedPathEditor;
            if (editor?.CanCommitPlacement != true)
                return;

            ExecutePathEditorKeyboardAction(userCommandArgs, toolWindow => toolWindow.CommitPlacement());
        }

        private void NextRouteCandidate(UserCommandArgs userCommandArgs)
        {
            ExecutePathEditorKeyboardAction(userCommandArgs, toolWindow => toolWindow.CycleRouteCandidate(1));
        }

        private void PreviousRouteCandidate(UserCommandArgs userCommandArgs)
        {
            ExecutePathEditorKeyboardAction(userCommandArgs, toolWindow => toolWindow.CycleRouteCandidate(-1));
        }

        private void AcceptRouteCandidate(UserCommandArgs userCommandArgs)
        {
            ExecutePathEditorKeyboardAction(userCommandArgs, toolWindow => toolWindow.AcceptPreviewedRouteCandidate());
        }

        private void ExecutePathEditorKeyboardAction(UserCommandArgs userCommandArgs, Action<TrainPathToolWindow> action)
        {
            TrainPathToolWindow toolWindow = hostedTrainPathToolWindow;
            if (toolWindow == null)
                return;

            action(toolWindow);
            userCommandArgs.Handled = true;
            FocusHostedWindow();
        }

        /// <summary>
        /// Applies a node-related action selected from the map context menu. Routed through the train path tool
        /// window rather than the path editor directly, so its node list, status message and dirty state stay in
        /// sync with edits started on the map.
        /// </summary>
        internal void ExecuteMapContextMenuAction(MapContextMenuRequestedEventArgs request, MapContextMenuItem item)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(item);
            TrainPathToolWindow toolWindow = hostedTrainPathToolWindow;
            if (toolWindow == null || session?.IsStopping == true || !request.IsCurrent(HostedPathEditor)
                || !request.Items.Contains(item))
                return;

            MapContextMenuAction action = item.Action;
            int nodeIndex = item.NodeIndex;
            int candidateIndex = item.CandidateIndex;
            PathNode placementAnchor = item.PlacementAnchor;
            switch (action)
            {
                case MapContextMenuAction.MoveNode:
                case MapContextMenuAction.CancelPlacement:
                case MapContextMenuAction.RemoveViaPoint:
                case MapContextMenuAction.ClearWaitPoint:
                case MapContextMenuAction.SetReversalPoint:
                case MapContextMenuAction.ClearReversalPoint:
                case MapContextMenuAction.RepairNode:
                case MapContextMenuAction.StartPassingBranch:
                case MapContextMenuAction.RejoinPassingBranch:
                case MapContextMenuAction.RejoinPassingBranchWithVia:
                case MapContextMenuAction.ConfirmPassingBranchVia:
                case MapContextMenuAction.CancelPassingBranch:
                case MapContextMenuAction.RemovePassingBranch:
                case MapContextMenuAction.RemoveRestOfPath:
                    toolWindow.ExecuteNodeAction(action, nodeIndex);
                    break;
                case MapContextMenuAction.AddViaPoint:
                    if (placementAnchor == null)
                        toolWindow.BeginViaPointPlacement(nodeIndex);
                    else
                    {
                        bool junction = HostedPathEditor?.RuntimeTrackWorld?.JunctionAt(placementAnchor.Location) != null;
                        toolWindow.AddViaPointHere(nodeIndex, placementAnchor, junction);
                    }
                    break;
                case MapContextMenuAction.PreviewPassingBranchViaHere:
                    if (placementAnchor != null)
                    {
                        bool junction = HostedPathEditor?.RuntimeTrackWorld?.JunctionAt(placementAnchor.Location) != null;
                        toolWindow.PreviewPassingBranchVia(placementAnchor, junction);
                    }
                    break;
                case MapContextMenuAction.SelectRouteCandidate:
                case MapContextMenuAction.RouteThroughJunctionExit:
                    toolWindow.AcceptRouteCandidate(nodeIndex, candidateIndex);
                    break;
                case MapContextMenuAction.ContinuePath:
                    toolWindow.ContinuePath();
                    break;
                case MapContextMenuAction.AddRoutePointHere:
                    ApplyRoutePoint(toolWindow, placementAnchor, false);
                    break;
                case MapContextMenuAction.FinishPathHere:
                    ApplyRoutePoint(toolWindow, placementAnchor, true);
                    break;
                case MapContextMenuAction.FinishPath:
                    toolWindow.FinishPath();
                    break;
                case MapContextMenuAction.ReResolvePath:
                    toolWindow.SnapToTrack();
                    break;
                case MapContextMenuAction.StartNewPath:
                    toolWindow.CreatePath();
                    break;
                case MapContextMenuAction.StartNewPathHere:
                    if (placementAnchor != null)
                    {
                        bool junction = HostedPathEditor?.RuntimeTrackWorld?.JunctionAt(placementAnchor.Location) != null;
                        toolWindow.StartNewPathAt(placementAnchor, junction);
                    }
                    break;
                case MapContextMenuAction.SetStartHere:
                    ApplyContextAnchor(toolWindow, placementAnchor, true);
                    break;
                case MapContextMenuAction.SetEndHere:
                    ApplyContextAnchor(toolWindow, placementAnchor, false);
                    break;
                case MapContextMenuAction.SavePath:
                    toolWindow.SavePath();
                    break;
                case MapContextMenuAction.Undo:
                    toolWindow.Undo();
                    break;
                case MapContextMenuAction.Redo:
                    toolWindow.Redo();
                    break;
                default:
                    LogUnsupportedMapContextMenuAction(Logger, action);
                    break;
            }
        }

        private void ApplyRoutePoint(TrainPathToolWindow toolWindow, PathNode anchor, bool finishPath)
        {
            if (anchor == null)
                return;

            bool junction = HostedPathEditor?.RuntimeTrackWorld?.JunctionAt(anchor.Location) != null;
            toolWindow.AddRoutePointHere(anchor, junction, finishPath);
        }

        private void ApplyContextAnchor(TrainPathToolWindow toolWindow, PathNode anchor, bool isStart)
        {
            if (anchor == null)
                return;

            bool junction = HostedPathEditor?.RuntimeTrackWorld?.JunctionAt(anchor.Location) != null;
            if (isStart)
                toolWindow.SetStartAnchor(anchor, junction);
            else
                toolWindow.SetEndAnchor(anchor, junction);
        }

        private PathNode TryCreateContextAnchor(in PointD location, double toleranceMeters)
        {
            TrackWorld trackWorld = HostedPathEditor?.RuntimeTrackWorld;
            if (trackWorld == null)
                return null;

            WorldLocation worldLocation = PointD.ToWorldLocation(location);
            JunctionNode junctionNode = trackWorld.JunctionAt(worldLocation);
            if (junctionNode != null)
            {
                return new PathNode(junctionNode.Location)
                {
                    NodeIndex = junctionNode.NodeIndex,
                };
            }

            TrackDistanceDiagnostic nearest = trackWorld.NearestTrackDistance(location);
            if (nearest == null || nearest.DistanceMeters > Math.Max(1.0, toleranceMeters))
                return null;

            foreach (SectionGeometry geometry in trackWorld.SectionGeometry.Values)
            {
                if (geometry.Node.NodeIndex != nearest.TrackNodeIndex || geometry.SectionIndex != nearest.TrackVectorSectionIndex)
                    continue;

                return new PathNode(geometry.SnapToSection(worldLocation))
                {
                    NodeIndex = nearest.TrackNodeIndex,
                };
            }

            return null;
        }

        private void MoveByKeyLeft(UserCommandArgs commandArgs)
        {
            if (contentArea is IMapHostControl hostControl)
                hostControl.UpdatePosition(moveLeft * MovementAmplifier(commandArgs));
        }

        private void MoveByKeyRight(UserCommandArgs commandArgs)
        {
            if (contentArea is IMapHostControl hostControl)
                hostControl.UpdatePosition(moveRight * MovementAmplifier(commandArgs));
        }

        private void MoveByKeyUp(UserCommandArgs commandArgs)
        {
            if (contentArea is IMapHostControl hostControl)
                hostControl.UpdatePosition(moveUp * MovementAmplifier(commandArgs));
        }

        private void MoveByKeyDown(UserCommandArgs commandArgs)
        {
            if (contentArea is IMapHostControl hostControl)
                hostControl.UpdatePosition(moveDown * MovementAmplifier(commandArgs));
        }

        private static int MovementAmplifier(UserCommandArgs commandArgs)
        {
            int amplifier = 5;
            if (commandArgs is ModifiableKeyCommandArgs modifiableKeyCommand)
            {
                if ((modifiableKeyCommand.AdditionalModifiers & KeyModifiers.Control) == KeyModifiers.Control)
                    amplifier = 1;
                else if ((modifiableKeyCommand.AdditionalModifiers & KeyModifiers.Shift) == KeyModifiers.Shift)
                    amplifier = 10;
            }
            return amplifier;
        }

        private static int ZoomAmplifier(KeyModifiers modifiers)
        {
            int amplifier = zoomAmplifier;
            if ((modifiers & KeyModifiers.Control) == KeyModifiers.Control)
                amplifier = 1;
            else if ((modifiers & KeyModifiers.Shift) == KeyModifiers.Shift)
                amplifier = 5;
            return amplifier;
        }

        private static int ZoomAmplifier(UserCommandArgs commandArgs)
        {
            return commandArgs is ModifiableKeyCommandArgs modifiableKeyCommand ? ZoomAmplifier(modifiableKeyCommand.AdditionalModifiers) : zoomAmplifier;
        }

        private void ZoomIn(UserCommandArgs commandArgs)
        {
            Zoom(ZoomAmplifier(commandArgs));
        }

        private void ZoomOut(UserCommandArgs commandArgs)
        {
            Zoom(-ZoomAmplifier(commandArgs));
        }

        private long nextUpdate;
        private void Zoom(int steps)
        {
            if (Environment.TickCount64 > nextUpdate && contentArea is IMapHostControl hostControl)
            {
                hostControl.UpdateScale(steps);
                nextUpdate = Environment.TickCount64 + 30;
            }
        }

        private void ResetZoomAndLocation()
        {
            if (contentArea is IMapHostControl hostControl)
                hostControl.ResetSize(Window.ClientBounds.Size, 60);
        }

        internal void ShowAboutWindow()
        {
            // The WPF shell shows its own About dialog; raise an event for it.
            AboutRequested?.Invoke(this, EventArgs.Empty);
        }

        // Raised on the game thread in hosted mode when the user requests the About dialog, so the WPF shell
        // can show its own modal dialog instead of the legacy MonoGame popup.
        internal event EventHandler AboutRequested;

        // Raised on the game thread in hosted mode when the user requests application exit (menu or quit
        // command), so the WPF shell can show its own confirmation and drive window close.
        internal event EventHandler ExitRequested;

        // Raised on the game thread in hosted mode when the user requests a screenshot, so the WPF shell can
        // show an owned save dialog and submit the chosen file path back to the game thread for capture.
        internal event EventHandler ScreenshotRequested;

        // Raised on the game thread whenever the active language/catalog changes (initial load and any later
        // language switch), so the WPF shell can re-localize its own chrome and dialogs against the same
        // gettext catalog.
        internal event EventHandler LanguageChanged;

        internal void RaiseLanguageChanged() => LanguageChanged?.Invoke(this, EventArgs.Empty);

        internal void PrintScreen()
            => ObserveGameThreadOperation(session.RunAsync(() =>
            {
                PrintScreenCore();
                return Task.CompletedTask;
            }));

        private void PrintScreenCore()
        {
            if (hostedReattachCallback != null)
            {
                ScreenshotRequested?.Invoke(this, EventArgs.Empty);
                return;
            }

            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.DefaultExt = "png";
                dialog.FileName = $"{RuntimeInfo.ApplicationName} {DateTime.Now.ToString("yyyy-MM-dd hh-mm-ss", CultureInfo.CurrentCulture)}";
                dialog.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                dialog.Filter = $"{Catalog.GetString("Image files (*.png)")}|*.png";
                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    SaveScreenshot(dialog.FileName);
                }
            }
        }

        internal Task SaveScreenshotAsync(string fileName)
        {
            return string.IsNullOrWhiteSpace(fileName)
                ? throw new ArgumentException("Screenshot file name must not be empty.", nameof(fileName))
                : session.RunAsync(() =>
            {
                SaveScreenshot(fileName);
                return Task.CompletedTask;
            });
        }

        private void SaveScreenshot(string fileName)
        {
            GraphicsDeviceManager graphicsDeviceManager = GraphicsManager;
            byte[] backBuffer = new byte[graphicsDeviceManager.PreferredBackBufferWidth * graphicsDeviceManager.PreferredBackBufferHeight * 4];
            GraphicsDevice graphicsDevice = graphicsDeviceManager.GraphicsDevice;
            using (RenderTarget2D screenshot = new RenderTarget2D(graphicsDevice, graphicsDeviceManager.PreferredBackBufferWidth, graphicsDeviceManager.PreferredBackBufferHeight, false, graphicsDevice.PresentationParameters.BackBufferFormat, DepthFormat.None))
            {
                graphicsDevice.GetBackBufferData(backBuffer);
                screenshot.SetData(backBuffer);
                using (FileStream stream = File.OpenWrite(fileName))
                {
                    screenshot.SaveAsPng(stream, graphicsDeviceManager.PreferredBackBufferWidth, graphicsDeviceManager.PreferredBackBufferHeight);
                }
            }
        }

        internal TrainPathSaveState CaptureTrainPathSaveState() => session.CaptureTrainPathSaveState();

        internal Task<bool> TrainPathIdExistsAsync(string pathId) => session.TrainPathIdExistsAsync(pathId);

        internal Task SubmitTrainPathSaveAsync(TrainPathSaveRequest saveRequest) => session.SubmitTrainPathSaveAsync(saveRequest);
    }
}
