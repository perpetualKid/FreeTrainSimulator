using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Graphics.MapView;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime.Track;
using FreeTrainSimulator.Toolbox.PathEditing;
using FreeTrainSimulator.Toolbox.ToolWindows;
using FreeTrainSimulator.Toolbox.ViewModels;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Tests.FreeTrainSimulator.Common;
using Tests.FreeTrainSimulator.Simulator;

namespace Tests.FreeTrainSimulator.Toolbox.ToolWindows
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class TrainPathToolWindowTests
    {
        /// <summary>Provides cancellation and retained synthetic fixture locations for this test run.</summary>
        public TestContext TestContext { get; set; }

        private static readonly int[] expectedArray13762 = new[] { 1, 3, 7, 6, 2 };

        [STATestMethod]
        public void WhenViewModelStillDisplaysAAfterBridgePublishesBThenCommandsNeverAccessWpfEditorOrMutateB()
        {
            using (BlockingCollection<Action> ownerWork = new BlockingCollection<Action>())
            {
                ConcurrentQueue<Action> commands = new ConcurrentQueue<Action>();
                Thread ownerThread = new Thread(() =>
                {
                    foreach (Action action in ownerWork.GetConsumingEnumerable(TestContext.CancellationToken))
                        action();
                })
                { IsBackground = true };
                ownerThread.SetApartmentState(ApartmentState.STA);
                ownerThread.Start();
                void OnOwner(Action action)
                {
                    TaskCompletionSource completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    ownerWork.Add(() =>
                    {
                        try
                        {
                            action();
                            completion.SetResult();
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            completion.SetException(exception);
                        }
                    }, TestContext.CancellationToken);
                    completion.Task.GetAwaiter().GetResult();
                }

                PathEditor editor = null;
                try
                {
                    TrainPathToolWindow bridge = null;
                    int saves = 0;
                    OnOwner(() =>
                    {
                        editor = CreatePathEditor(CreateEventPath(PathNodeType.Via, null));
                        Assert.IsTrue(editor.SetMetadataCommand("A edited", "Start", "End", true).Success);
                        editor.SelectAuthoredNode(1);
                        bridge = new TrainPathToolWindow(() =>
                        {
                            Assert.AreEqual(ownerThread.ManagedThreadId, Environment.CurrentManagedThreadId, "Editor access must remain on the owner.");
                            return editor;
                        }, () => null, commands.Enqueue, () => { }, () => saves++, _ => { }, () => { }, () => { })
                        { Active = true };
                        bridge.RefreshSnapshot();
                    });
                    using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                    {
                        using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler))
                        {
                            viewModel.Start();
                            Assert.IsTrue(viewModel.CanSetSelectedWaitPoint && viewModel.CanUndo && viewModel.CanSavePath);
                            PathModel replacement = null;
                            OnOwner(() =>
                            {
                                Assert.IsTrue(editor.InitializePathAsync(CreateEventPath(PathNodeType.Via, null) with { Id = "path-b", Name = "B" }, TestContext.CancellationToken).GetAwaiter().GetResult());
                                Assert.IsTrue(editor.SetMetadataCommand("B edited", "B start", "B end", false).Success);
                                replacement = editor.TryCaptureCurrentPathModel();
                                bridge.RefreshSnapshot();
                            });

                            viewModel.PathName = "Stale A";
                            viewModel.CommitMetadata();
                            viewModel.SelectedNodeWaitTime = 30;
                            viewModel.UndoCommand.Execute(null);
                            viewModel.SavePathCommand.Execute(null);
                            Assert.HasCount(4, commands);
                            OnOwner(() =>
                            {
                                while (commands.TryDequeue(out Action command))
                                    command();
                                Assert.AreSame(replacement, editor.TryCaptureCurrentPathModel());
                                Assert.IsTrue(editor.CanUndo);
                                Assert.AreEqual(0, saves);
                            });
                        }
                    }
                }
                finally
                {
                    OnOwner(() => editor?.Dispose());
                    ownerWork.CompleteAdding();
                    ownerThread.Join();
                }
            }
        }

        [TestMethod]
        [DataRow("reload")]
        [DataRow("edit-undo")]
        [DataRow("owner")]
        [DataRow("placement")]
        [DataRow("stop")]
        [DataRow("unload")]
        public async Task WhenOnlyMenuOwnershipChangesThenSnapshotInvalidatesAndReusesItsWitness(string transition)
        {
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                using (PathEditor replacement = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
                {
                    PathModel source = CreateEventPath(PathNodeType.Via, null);
                    Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                    Assert.IsTrue(await replacement.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                    PathEditor current = editor;
                    TrainPathToolWindow bridge = CreateCandidateBridge(() => current);
                    bridge.RefreshSnapshot();
                    TrainPathSnapshot before = bridge.CaptureTrainPathSnapshot();
                    Assert.IsTrue(before.NodeMenuOwnership.Items.IsEmpty);
                    bridge.RefreshSnapshot();
                    Assert.AreSame(before, bridge.CaptureTrainPathSnapshot());

                    if (transition == "reload")
                        Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                    else if (transition == "edit-undo")
                    {
                        long lifetime = editor.PathLifetime;
                        long revision = editor.CompositionRevision;
                        Assert.IsTrue(editor.SetMetadataCommand("ABA", source.Start, source.End, false).Success);
                        Assert.IsTrue(editor.Undo());
                        PathModel restored = editor.TryCaptureCurrentPathModel();
                        Assert.AreEqual(source with { ValidationState = restored.ValidationState }, restored);
                        Assert.AreEqual(lifetime, editor.PathLifetime);
                        Assert.IsGreaterThan(revision, editor.CompositionRevision);
                    }
                    else if (transition == "owner")
                        current = replacement;
                    else if (transition == "placement")
                        Assert.IsTrue(editor.BeginMoveNodeCommand(1).Success);
                    else if (transition == "stop")
                        editor.Stop();
                    else
                        current = null;

                    bridge.RefreshSnapshot();
                    TrainPathSnapshot after = bridge.CaptureTrainPathSnapshot();
                    Assert.AreNotSame(before, after);
                    Assert.AreNotSame(before.NodeMenuOwnership, after.NodeMenuOwnership);
                    Assert.IsFalse(before.NodeMenuOwnership.IsCurrent(current));
                    Assert.IsTrue(after.NodeMenuOwnership.Items.IsEmpty);
                    bridge.RefreshSnapshot();
                    Assert.AreSame(after, bridge.CaptureTrainPathSnapshot());
                    editor.SelectAuthoredNode(0);
                    bridge.RefreshSnapshot();
                    Assert.AreSame(after.NodeMenuOwnership, bridge.CaptureTrainPathSnapshot().NodeMenuOwnership);
                }
            }
        }

        [TestMethod]
        public async Task WhenOrdinaryEditsAreQueuedThenLoadingAnotherPathCannotEditIt()
        {
            Queue<Action> commands = new Queue<Action>();
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                PathModel source = CreateEventPath(PathNodeType.Via, null);
                Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                bridge.RefreshSnapshot();
                bridge.SetMetadata("Queued for A", "Start A", "End A", true);
                bridge.SetWaitPoint(1, 30);

                PathModel replacement = source with { Id = "path-b", Name = "Path B" };
                Assert.IsTrue(await editor.InitializePathAsync(replacement, TestContext.CancellationToken).ConfigureAwait(false));
                while (commands.TryDequeue(out Action command))
                    command();

                Assert.AreSame(replacement, editor.TryCaptureCurrentPathModel());
                Assert.IsFalse(editor.CanUndo);
                bridge.RefreshSnapshot();
                Assert.IsTrue(bridge.CaptureTrainPathSnapshot().CommandResultIsWarning);
            }
        }

        [TestMethod]
        [DataRow("same-instance")]
        [DataRow("a-b-a")]
        [DataRow("new-owner")]
        [DataRow("new")]
        [DataRow("combine")]
        [DataRow("unload")]
        [DataRow("stop")]
        public async Task WhenOrdinaryEditsAreQueuedThenEveryPathLifetimeReplacementRejectsThem(string transition)
        {
            Queue<Action> commands = new Queue<Action>();
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                using (PathEditor otherOwner = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
                {
                    PathEditor current = editor;
                    PathModel source = CreateEventPath(PathNodeType.Via, null);
                    Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                    TrainPathToolWindow bridge = new TrainPathToolWindow(() => current, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                    bridge.RefreshSnapshot();
                    bridge.SetMetadata("Stale metadata", "Stale start", "Stale end", true);
                    bridge.SetWaitPoint(1, 30);

                    switch (transition)
                    {
                        case "same-instance":
                            Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                            break;
                        case "a-b-a":
                            Assert.IsTrue(await editor.InitializePathAsync(source with { Id = "path-b" }, TestContext.CancellationToken).ConfigureAwait(false));
                            Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                            break;
                        case "new-owner":
                            Assert.IsTrue(await otherOwner.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                            current = otherOwner;
                            break;
                        case "new":
                            editor.InitializeNewPath();
                            break;
                        case "combine":
                            Assert.IsTrue(editor.CombinePathsCommand(PathEditResult.Succeeded("Combined", source, ImmutableArray<int>.Empty)).Success);
                            break;
                        case "unload":
                            Assert.IsTrue(await editor.InitializePathAsync(null, TestContext.CancellationToken).ConfigureAwait(false));
                            break;
                        case "stop":
                            editor.Stop();
                            break;
                    }
                    PathModel expected = current.TryCaptureCurrentPathModel();
                    while (commands.TryDequeue(out Action command))
                        command();

                    Assert.AreSame(expected, current.TryCaptureCurrentPathModel());
                    Assert.IsFalse(current.CanUndo);
                    bridge.RefreshSnapshot();
                    Assert.IsTrue(bridge.CaptureTrainPathSnapshot().CommandResultIsWarning);
                }
            }
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(false, true)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public async Task WhenHistoryCommandIsQueuedThenReplacementPathHistoryIsUntouched(bool redo, bool replaceOwner)
        {
            Queue<Action> commands = new Queue<Action>();
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                using (PathEditor otherOwner = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
                {
                    PathEditor current = editor;
                    PathModel source = CreateEventPath(PathNodeType.Via, null);
                    Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                    Assert.IsTrue(editor.SetMetadataCommand("A edit", "Start", "End", true).Success);
                    if (redo)
                        Assert.IsTrue(editor.Undo());
                    TrainPathToolWindow bridge = new TrainPathToolWindow(() => current, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                    bridge.RefreshSnapshot();
                    if (redo)
                        bridge.Redo();
                    else
                        bridge.Undo();

                    current = replaceOwner ? otherOwner : editor;
                    Assert.IsTrue(await current.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                    Assert.IsTrue(current.SetMetadataCommand("Replacement edit", "Start", "End", true).Success);
                    if (redo)
                        Assert.IsTrue(current.Undo());
                    PathModel expected = current.TryCaptureCurrentPathModel();
                    (bool CanUndo, bool CanRedo) history = (current.CanUndo, current.CanRedo);
                    commands.Dequeue()();

                    Assert.AreSame(expected, current.TryCaptureCurrentPathModel());
                    Assert.AreEqual(history, (current.CanUndo, current.CanRedo));
                    bridge.RefreshSnapshot();
                    Assert.IsTrue(bridge.CaptureTrainPathSnapshot().CommandResultIsWarning);
                }
            }
        }

        [TestMethod]
        public async Task WhenSamePathEditsAndHistoryCommandsAreQueuedThenNoSnapshotRefreshIsRequired()
        {
            Queue<Action> commands = new Queue<Action>();
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                Assert.IsTrue(await editor.InitializePathAsync(CreateEventPath(PathNodeType.Via, null), TestContext.CancellationToken).ConfigureAwait(false));
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                bridge.RefreshSnapshot();
                long lifetime = editor.PathLifetime;
                long revision = editor.CompositionRevision;
                bridge.SetMetadata("Updated", "Start", "End", true);
                bridge.SetWaitPoint(1, 30);
                while (commands.TryDequeue(out Action command))
                    command();

                PathModel edited = editor.TryCaptureCurrentPathModel();
                Assert.AreEqual(("Updated", 30), (edited.Name, PathWaitOperationCodec.GetMstsWaitCode(edited.PathNodes[1].WaitInfo)));
                bridge.Undo();
                bridge.Undo();
                bridge.Redo();
                bridge.Redo();
                while (commands.TryDequeue(out Action command))
                    command();

                Assert.AreSame(edited, editor.TryCaptureCurrentPathModel());
                Assert.AreEqual(lifetime, editor.PathLifetime);
                Assert.IsGreaterThan(revision, editor.CompositionRevision);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task WhenLoadIsInFlightThenBothRequestAndCommitInvalidateQueuedEdits(bool captureDuringLoad)
        {
            Queue<Action> commands = new Queue<Action>();
            Queue<Action> commits = new Queue<Action>();
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld()),
                new UserCommandController<global::FreeTrainSimulator.Toolbox.UserCommand>(), action => action(), commit =>
                {
                    TaskCompletionSource<bool> completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    commits.Enqueue(() => completion.SetResult(commit()));
                    return completion.Task;
                }))
            {
                PathModel source = CreateEventPath(PathNodeType.Via, null);
                Task<bool> initialLoad = editor.InitializePathAsync(source, TestContext.CancellationToken);
                commits.Dequeue()();
                Assert.IsTrue(await initialLoad.ConfigureAwait(false));
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                bridge.RefreshSnapshot();
                long initialLifetime = editor.PathLifetime;

                if (!captureDuringLoad)
                    bridge.SetMetadata("Before request", "Start", "End", true);

                Task<bool> reload = editor.InitializePathAsync(source, TestContext.CancellationToken);
                Assert.IsFalse(reload.IsCompleted);
                Assert.IsGreaterThan(initialLifetime, editor.PathLifetime);

                if (captureDuringLoad)
                {
                    bridge.RefreshSnapshot();
                    bridge.SetMetadata("Before commit", "Start", "End", true);
                    long loadingLifetime = editor.PathLifetime;
                    commits.Dequeue()();
                    Assert.IsTrue(await reload.ConfigureAwait(false));
                    Assert.IsGreaterThan(loadingLifetime, editor.PathLifetime);
                }
                commands.Dequeue()();
                Assert.AreSame(source, editor.TryCaptureCurrentPathModel());
                Assert.IsFalse(editor.CanUndo);
                bridge.RefreshSnapshot();
                Assert.IsTrue(bridge.CaptureTrainPathSnapshot().CommandResultIsWarning);
                if (!captureDuringLoad)
                {
                    commits.Dequeue()();
                    Assert.IsTrue(await reload.ConfigureAwait(false));
                }
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task WhenDisplayedSnapshotIsStaleThenCommandsDoNotRecaptureReplacementOwnership(bool replaceOwner)
        {
            Queue<Action> commands = new Queue<Action>();
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                using (PathEditor otherOwner = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
                {
                    PathEditor current = editor;
                    PathModel source = CreateEventPath(PathNodeType.Via, null);
                    Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                    TrainPathToolWindow bridge = new TrainPathToolWindow(() => current, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                    bridge.RefreshSnapshot();
                    TrainPathSnapshot displayed = bridge.CaptureTrainPathSnapshot();

                    current = replaceOwner ? otherOwner : editor;
                    Assert.IsTrue(await current.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                    bridge.RefreshSnapshot();
                    bridge.ExecuteDisplayedPathCommand(displayed, command => command.SetMetadata("Stale pane", "Start", "End", true));
                    bridge.ExecuteDisplayedPathCommand(displayed, command => command.SetWaitPoint(1, 30));
                    while (commands.TryDequeue(out Action command))
                        command();
                    Assert.AreSame(source, current.TryCaptureCurrentPathModel());

                    bridge.RefreshSnapshot();
                    TrainPathSnapshot refreshed = bridge.CaptureTrainPathSnapshot();
                    Assert.AreNotSame(displayed, refreshed);
                    Assert.AreSame(current, refreshed.PathEditorOwner);
                    Assert.AreEqual(current.PathLifetime, refreshed.PathLifetime);
                    bridge.ExecuteDisplayedPathCommand(refreshed, command => command.SetMetadata("Fresh pane", "Start", "End", true));
                    bridge.ExecuteDisplayedPathCommand(refreshed, command => command.SetWaitPoint(1, 30));
                    while (commands.TryDequeue(out Action command))
                        command();
                    Assert.AreEqual(("Fresh pane", 30), (current.TryCaptureCurrentPathModel().Name,
                        PathWaitOperationCodec.GetMstsWaitCode(current.TryCaptureCurrentPathModel().PathNodes[1].WaitInfo)));
                }
            }
        }

        [TestMethod]
        public async Task WhenDisplayedCommandDoesNotChangeStateThenAcknowledgementReusesPublishedSnapshotAndWitness()
        {
            Queue<Action> commands = new Queue<Action>();
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                PathModel source = CreateEventPath(PathNodeType.Via, null);
                Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                bridge.RefreshSnapshot();
                TrainPathSnapshot displayed = bridge.CaptureTrainPathSnapshot();
                TrainPathSnapshot acknowledged = null;
                int commandCount = 0;
                int acknowledgementCount = 0;
                int acknowledgementThreadId = -1;

                bridge.ExecuteDisplayedPathCommand(displayed, command =>
                {
                    commandCount++;
                    command.Undo();
                }, current =>
                {
                    acknowledgementCount++;
                    acknowledgementThreadId = Environment.CurrentManagedThreadId;
                    acknowledged = current;
                });
                Assert.AreEqual((0, 0, 1), (commandCount, acknowledgementCount, commands.Count));
                await Task.Run(() =>
                {
                    commands.Dequeue()();
                    Assert.AreEqual(Environment.CurrentManagedThreadId, acknowledgementThreadId);
                }, TestContext.CancellationToken).ConfigureAwait(false);

                Assert.AreEqual((1, 1, 0), (commandCount, acknowledgementCount, commands.Count));
                Assert.AreSame(displayed, acknowledged);
                Assert.AreSame(bridge.CaptureTrainPathSnapshot(), acknowledged);
                Assert.AreSame(displayed.NodeMenuOwnership, acknowledged.NodeMenuOwnership);
                Assert.AreSame(source, editor.TryCaptureCurrentPathModel());
                Assert.AreEqual((false, false), (editor.CanUndo, editor.CanRedo));
            }
        }

        [TestMethod]
        [DataRow(0)] // Missing owner.
        [DataRow(1)] // Stopped owner.
        [DataRow(2)] // Replaced owner, even with the same displayed path.
        public async Task WhenDisplayedCommandOwnerIsRefusedThenAcknowledgementRunsOnceOnOwnerWithNull(int transition)
        {
            Queue<Action> commands = new Queue<Action>();
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                using (PathEditor replacement = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
                {
                    PathModel source = CreateEventPath(PathNodeType.Via, null);
                    foreach (PathEditor owner in new PathEditor[] { editor, replacement })
                    {
                        Assert.IsTrue(await owner.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                        Assert.IsTrue(owner.SetMetadataCommand("First edit", "Start", "End", true).Success);
                        Assert.IsTrue(owner.SetMetadataCommand("Redo entry", "Start", "End", true).Success);
                        Assert.IsTrue(owner.Undo());
                        Assert.AreEqual((true, true), (owner.CanUndo, owner.CanRedo));
                    }
                    PathEditor current = editor;
                    TrainPathToolWindow bridge = new TrainPathToolWindow(() => current, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                    bridge.RefreshSnapshot();
                    TrainPathSnapshot displayed = bridge.CaptureTrainPathSnapshot();
                    TrainPathSnapshot acknowledged = displayed;
                    int commandCount = 0;
                    int acknowledgementCount = 0;
                    int acknowledgementThreadId = -1;

                    bridge.ExecuteDisplayedPathCommand(displayed, command =>
                    {
                        commandCount++;
                        command.SetMetadata("Stale edit", "Stale start", "Stale end", false);
                    }, snapshot =>
                    {
                        acknowledgementCount++;
                        acknowledgementThreadId = Environment.CurrentManagedThreadId;
                        acknowledged = snapshot;
                    });
                    Action[] transitions = new Action[] { () => current = null, editor.Stop, () => current = replacement };
                    transitions[transition]();
                    PathModel originalModel = editor.TryCaptureCurrentPathModel();
                    PathModel replacementModel = replacement.TryCaptureCurrentPathModel();
                    (bool CanUndo, bool CanRedo, long Revision) originalHistory = (editor.CanUndo, editor.CanRedo, editor.CompositionRevision);
                    (bool CanUndo, bool CanRedo, long Revision) replacementHistory = (replacement.CanUndo, replacement.CanRedo, replacement.CompositionRevision);
                    Assert.AreEqual((0, 0, 1), (commandCount, acknowledgementCount, commands.Count));
                    await Task.Run(() =>
                    {
                        commands.Dequeue()();
                        Assert.AreEqual(Environment.CurrentManagedThreadId, acknowledgementThreadId);
                    }, TestContext.CancellationToken).ConfigureAwait(false);

                    Assert.AreEqual((0, 1, 0), (commandCount, acknowledgementCount, commands.Count));
                    Assert.IsNull(acknowledged);
                    Assert.AreSame(originalModel, editor.TryCaptureCurrentPathModel());
                    Assert.AreSame(replacementModel, replacement.TryCaptureCurrentPathModel());
                    Assert.AreEqual(originalHistory, (editor.CanUndo, editor.CanRedo, editor.CompositionRevision));
                    Assert.AreEqual(replacementHistory, (replacement.CanUndo, replacement.CanRedo, replacement.CompositionRevision));
                }
            }
        }

        [TestMethod]
        public async Task WhenDisplayedCommandMutatesActivePathThenAcknowledgementPublishesFullCurrentImmutableState()
        {
            Queue<Action> commands = new Queue<Action>();
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                PathModel source = CreateEventPath(PathNodeType.Via, null);
                Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                Assert.IsTrue(editor.SetMetadataCommand("Redo entry", "Start", "End", false).Success);
                Assert.IsTrue(editor.Undo());
                editor.SelectAuthoredNode(2);
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                bridge.RefreshSnapshot();
                TrainPathSnapshot displayed = bridge.CaptureTrainPathSnapshot();
                TrainPathSnapshot acknowledged = null;
                int commandCount = 0;
                int acknowledgementCount = 0;
                int acknowledgementThreadId = -1;

                bridge.ExecuteDisplayedPathCommand(displayed, command =>
                {
                    commandCount++;
                    command.SetMetadata("Acknowledged path", "New start", "New end", true);
                    command.SetWaitPoint(1, 30);
                    command.HighlightNode(1);
                }, current =>
                {
                    acknowledgementCount++;
                    acknowledgementThreadId = Environment.CurrentManagedThreadId;
                    acknowledged = current;
                    Assert.AreSame(current, bridge.CaptureTrainPathSnapshot());
                });
                Assert.AreEqual((0, 0, 1), (commandCount, acknowledgementCount, commands.Count));
                await Task.Run(() =>
                {
                    commands.Dequeue()();
                    Assert.AreEqual(Environment.CurrentManagedThreadId, acknowledgementThreadId);
                }, TestContext.CancellationToken).ConfigureAwait(false);

                Assert.AreEqual((1, 1, 0), (commandCount, acknowledgementCount, commands.Count));
                Assert.IsNotNull(acknowledged);
                Assert.AreNotSame(displayed, acknowledged);
                Assert.AreSame(editor, acknowledged.PathEditorOwner);
                Assert.AreEqual(editor.PathLifetime, acknowledged.PathLifetime);
                Assert.AreNotSame(displayed.NodeMenuOwnership, acknowledged.NodeMenuOwnership);
                Assert.IsTrue(acknowledged.NodeMenuOwnership.IsCurrent(editor));
                Assert.AreEqual(source.Id, acknowledged.SelectedPathId);
                Assert.AreEqual(("Acknowledged path", "New start", "New end", true), (acknowledged.PathName, acknowledged.PathStart, acknowledged.PathEnd, acknowledged.PlayerPath));
                Assert.AreEqual((source.Id, "Acknowledged path", true), (acknowledged.Paths.Single().Id, acknowledged.Paths.Single().Name, acknowledged.Paths.Single().HasUnsavedChanges));
                Assert.HasCount(source.PathNodes.Length, acknowledged.Nodes);
                Assert.AreSequenceEqual(editor.TryCaptureCurrentPathModel().PathNodes.Select(node => node.NodeType).ToArray(), acknowledged.Nodes.Select(node => node.NodeType).ToArray());
                Assert.AreEqual(1, acknowledged.SelectedNodeIndex);
                Assert.AreEqual(30, acknowledged.Nodes[1].WaitTime);
                Assert.AreEqual((true, false, true, true), (acknowledged.CanUndo, acknowledged.CanRedo, acknowledged.CanSavePath, acknowledged.CanClearSelectedWaitPoint));
                Assert.AreEqual(FormatStrings.FormatYesNo(true), acknowledged.Metadata.Single(row => row.Name == "Can Undo").Value);
                Assert.AreEqual(FormatStrings.FormatYesNo(false), acknowledged.Metadata.Single(row => row.Name == "Can Redo").Value);
                Assert.IsFalse(acknowledged.CommandResultIsWarning);
                Assert.IsGreaterThan(displayed.CommandResultVersion, acknowledged.CommandResultVersion);
                bridge.RefreshSnapshot();
                Assert.AreSame(acknowledged, bridge.CaptureTrainPathSnapshot());

                Assert.AreEqual((source.Name, source.Start, source.End, source.PlayerPath), (displayed.PathName, displayed.PathStart, displayed.PathEnd, displayed.PlayerPath));
                Assert.AreEqual((2, false, true, false), (displayed.SelectedNodeIndex, displayed.CanUndo, displayed.CanRedo, displayed.CanClearSelectedWaitPoint));
                Assert.IsNull(displayed.Nodes[1].WaitTime);
                Assert.IsTrue(editor.SetMetadataCommand("Later edit", "Later start", "Later end", false).Success);
                Assert.IsTrue(editor.SetWaitPointCommand(1, 60).Success);
                Assert.AreEqual(("Acknowledged path", "New start", "New end", true), (acknowledged.PathName, acknowledged.PathStart, acknowledged.PathEnd, acknowledged.PlayerPath));
                Assert.AreEqual(30, acknowledged.Nodes[1].WaitTime);
            }
        }

        [TestMethod]
        [DataRow("empty")]
        [DataRow("paths-only")]
        [DataRow("old")]
        [DataRow("inactive")]
        public async Task WhenNativeNewPathHereRunsThenCommandsIgnoreHiddenOrOldPaneOwnership(string pane)
        {
            Queue<Action> commands = new Queue<Action>();
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                PathModel source = CreateEventPath(PathNodeType.Via, null);
                Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                PathEditor current = pane == "paths-only" ? null : editor;
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => current, () => null, commands.Enqueue, () => { current = editor; editor.InitializeNewPath(); }, () => { }, _ => { }, () => { }, () => { }) { Active = true };

                if (pane != "empty")
                    bridge.RefreshSnapshot();

                bridge.Active = pane == "old";
                TrainPathSnapshot cached = bridge.CaptureTrainPathSnapshot();

                bridge.StartNewPathAt(source.PathNodes[0], false);
                commands.Dequeue()();
                bridge.AddRoutePointHere(source.PathNodes[^1], false, true);
                bridge.SetMetadata("Native new path", "Native start", "Native end", true);
                while (commands.TryDequeue(out Action command))
                    command();
                PathModel authored = editor.TryCaptureCurrentPathModel();
                Assert.AreEqual("Native new path", authored.Name);
                Assert.HasCount(2, authored.PathNodes);
                Assert.IsFalse(editor.IsBuildingRoute);
                bridge.Undo();
                bridge.Redo();
                while (commands.TryDequeue(out Action command))
                    command();
                Assert.AreSame(authored, editor.TryCaptureCurrentPathModel());
                Assert.AreSame(cached, bridge.CaptureTrainPathSnapshot());
            }
        }

        [TestMethod]
        public async Task WhenNativeSubmissionOverlapsDisplayedScopeThenItUsesItsOwnOwnerAndScopeRestoresAfterFailure()
        {
            ConcurrentQueue<Action> commands = new ConcurrentQueue<Action>();
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                using (PathEditor replacement = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
                {
                    PathModel source = CreateEventPath(PathNodeType.Via, null);
                    Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                    Assert.IsTrue(await replacement.InitializePathAsync(source with { Id = "b" }, TestContext.CancellationToken).ConfigureAwait(false));
                    PathEditor current = editor;
                    TrainPathToolWindow bridge = new TrainPathToolWindow(() => current, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                    bridge.RefreshSnapshot();
                    bridge.ExecuteDisplayedPathCommand(bridge.CaptureTrainPathSnapshot(), command =>
                    {
                        current = replacement;
                        Thread nativeThread = new Thread(() => command.SetMetadata("Native B", "Start", "End", true));
                        nativeThread.Start();
                        nativeThread.Join();
                        throw new InvalidOperationException("End displayed scope.");
                    });
                    Assert.IsTrue(commands.TryDequeue(out Action displayed));
                    _ = Assert.ThrowsExactly<InvalidOperationException>(displayed);
                    Assert.HasCount(1, commands);
                    Assert.IsTrue(commands.TryDequeue(out Action native));
                    native();
                    Assert.AreEqual("Native B", replacement.TryCaptureCurrentPathModel().Name);
                    bridge.SetWaitPoint(1, 30);
                    Assert.HasCount(1, commands);
                    Assert.IsTrue(commands.TryDequeue(out native));
                    native();
                    Assert.AreEqual(30, PathWaitOperationCodec.GetMstsWaitCode(replacement.TryCaptureCurrentPathModel().PathNodes[1].WaitInfo));
                    Assert.AreSame(source, editor.TryCaptureCurrentPathModel());
                }
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task WhenOnlyPathOwnershipChangesThenSnapshotIsRepublishedAndReused(bool replaceOwner)
        {
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                using (PathEditor otherOwner = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
                {
                    PathEditor current = editor;
                    PathModel source = CreateEventPath(PathNodeType.Via, null);
                    Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                    TrainPathToolWindow bridge = CreateCandidateBridge(() => current);
                    bridge.RefreshSnapshot();
                    TrainPathSnapshot before = bridge.CaptureTrainPathSnapshot();

                    current = replaceOwner ? otherOwner : editor;
                    Assert.IsTrue(await current.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                    bridge.RefreshSnapshot();
                    TrainPathSnapshot after = bridge.CaptureTrainPathSnapshot();
                    Assert.AreNotSame(before, after);
                    Assert.AreSame(current, after.PathEditorOwner);
                    Assert.AreEqual(current.PathLifetime, after.PathLifetime);
                    bridge.RefreshSnapshot();
                    Assert.AreSame(after, bridge.CaptureTrainPathSnapshot());
                }
            }
        }

        [TestMethod]
        public async Task WhenSaveIsQueuedThenReloadCannotSaveTheReplacementPath()
        {
            Queue<Action> commands = new Queue<Action>();
            int saves = 0;
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                PathModel source = CreateEventPath(PathNodeType.Via, null);
                Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, commands.Enqueue, () => { }, () => saves++, _ => { }, () => { }, () => { }) { Active = true };
                bridge.RefreshSnapshot();
                bridge.SavePath();
                Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                commands.Dequeue()();

                Assert.AreEqual(0, saves);
                Assert.AreSame(source, editor.TryCaptureCurrentPathModel());
                bridge.RefreshSnapshot();
                Assert.IsTrue(bridge.CaptureTrainPathSnapshot().CommandResultIsWarning);
            }
        }

        [TestMethod]
        public void WhenCancelNewPathIsQueuedThenAnotherNewDraftCannotBeUnloaded()
        {
            Queue<Action> commands = new Queue<Action>();
            int unloads = 0;
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                editor.InitializeNewPath();
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => unloads++, () => { }) { Active = true };
                bridge.RefreshSnapshot();
                bridge.CancelNewPath();
                editor.InitializeNewPath();
                PathModel replacement = editor.TryCaptureCurrentPathModel();
                commands.Dequeue()();

                Assert.AreEqual(0, unloads);
                Assert.AreSame(replacement, editor.TryCaptureCurrentPathModel());
                bridge.RefreshSnapshot();
                Assert.IsTrue(bridge.CaptureTrainPathSnapshot().CommandResultIsWarning);
            }
        }

        [TestMethod]
        public async Task WhenSnapshotIsRefreshedAfterStopThenMetadataStillCannotMutateTheStoppedEditor()
        {
            Queue<Action> commands = new Queue<Action>();
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                PathModel source = CreateEventPath(PathNodeType.Via, null);
                Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                editor.Stop();
                bridge.RefreshSnapshot();
                bridge.SetMetadata("After stop", "Start", "End", true);
                commands.Dequeue()();

                Assert.AreSame(source, editor.TryCaptureCurrentPathModel());
                bridge.RefreshSnapshot();
                Assert.IsTrue(bridge.CaptureTrainPathSnapshot().CommandResultIsWarning);
            }
        }

        [TestMethod]
        public async Task WhenNodeMenuIsCapturedDuringLoadThenSameInstanceCommitInvalidatesIt()
        {
            Queue<Action> commands = new Queue<Action>();
            Queue<Action> commits = new Queue<Action>();
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld()),
                new UserCommandController<global::FreeTrainSimulator.Toolbox.UserCommand>(), action => action(), commit =>
                {
                    TaskCompletionSource<bool> completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    commits.Enqueue(() => completion.SetResult(commit()));
                    return completion.Task;
                }))
            {
                PathModel source = CreateEventPath(PathNodeType.Wait, PathWaitOperationCodec.FromMstsWaitTime(30));
                Task<bool> initialLoad = editor.InitializePathAsync(source, TestContext.CancellationToken);
                commits.Dequeue()();
                Assert.IsTrue(await initialLoad.ConfigureAwait(false));
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, commands.Enqueue,
                    () => { }, () => { }, _ => { }, () => { }, () => { })
                { Active = true };

                Task<bool> reload = editor.InitializePathAsync(source, TestContext.CancellationToken);
                PathEditorMenuRequest menu = CaptureNodeMenuRequest(bridge, 1, commands);
                MapContextMenuItem clearWait = menu.Items.Single(item => item.Action == MapContextMenuAction.ClearWaitPoint);
                bridge.ExecuteNodeAction(menu, clearWait);
                commits.Dequeue()();
                Assert.IsTrue(await reload.ConfigureAwait(false));
                commands.Dequeue()();

                Assert.IsFalse(menu.IsCurrent(editor));
                Assert.AreSame(source, editor.TryCaptureCurrentPathModel());
                bridge.RefreshSnapshot();
                Assert.IsTrue(bridge.CaptureTrainPathSnapshot().CommandResultIsWarning);
            }
        }

        [TestMethod]
        [DataRow(3, PathNodeType.Via, 4, 4, "Passing branches must be strictly separated; touching, nested, or overlapping branches are not supported.")]
        [DataRow(6, PathNodeType.Via, -1, 5, "The passing branch is cyclic, shared, nested, or does not rejoin the main route.")]
        [DataRow(6, PathNodeType.Via, -1, 1, "The passing branch does not rejoin a later main-route node.")]
        [DataRow(0, PathNodeType.Via, 1, -1, "Passing topology requires exactly one main-route start node.")]
        [DataRow(1, PathNodeType.Via, 2, -1, "The path contains disconnected nodes outside the main route and passing branches.")]
        public void WhenPassingTopologyRefusalIsPublishedThenItsExactTemplateIsPresented(int index, PathNodeType type, int main, int siding, string expected)
        {
            PathModel source = CreateSupportedPassingBranchPath();
            source = source with
            {
                PathNodes = source.PathNodes.SetItem(index, source.PathNodes[index] with
                { NodeType = type, NextMainNode = main, NextSidingNode = siding })
            };

            PathEditResult result = PathModelEditor.RemovePassingBranch(source, 1);
            TrainPathSnapshot snapshot = PresentPassingBranchResult(result);

            Assert.AreEqual((false, expected, PathEditorMessageKind.PassingBranchOutcome, expected, true),
                (result.Success, result.Message, result.MessageKind, snapshot.CommandResultMessage, snapshot.CommandResultIsWarning));
        }

        [TestMethod]
        public void WhenThirdPassingBranchIsRefusedThenItsExactCeilingMessageIsPresented()
        {
            PathModel source = CreatePathModel(PathNodeType.Start, PathNodeType.Via, PathNodeType.Via, PathNodeType.Via,
                PathNodeType.Via, PathNodeType.Via, PathNodeType.Via, PathNodeType.End);
            source = PathModelEditor.CreatePassingBranch(source, 0, 1).PathModel;
            source = PathModelEditor.CreatePassingBranch(source, 3, 4).PathModel;

            PathEditResult result = PathModelEditor.CreatePassingBranch(source, 6, 7);
            TrainPathSnapshot snapshot = PresentPassingBranchResult(result);

            const string expected = "At most two strictly separated passing branches can be authored.";
            Assert.AreEqual((false, expected, expected, true),
                (result.Success, result.Message, snapshot.CommandResultMessage, snapshot.CommandResultIsWarning));
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(4)]
        public void WhenEndpointRemovalIsRefusedThenPresentationRetainsItsOriginalNodeIndex(int nodeIndex)
        {
            PathEditResult result = PathModelEditor.RemoveViaPoint(CreateSupportedPassingBranchPath(), nodeIndex);

            TrainPathSnapshot snapshot = PresentPassingBranchResult(result);

            string expected = $"Node {nodeIndex} is a start or end node and is not a via point.";
            Assert.AreEqual((expected, nodeIndex, expected, true),
                (result.Message, result.MessageFormat.GetArgument(0), snapshot.CommandResultMessage, snapshot.CommandResultIsWarning));
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(6)]
        public void WhenSelectedNodeDoesNotStartPassingBranchThenPresentationRetainsItsOriginalIndex(int nodeIndex)
        {
            PathEditResult result = PathModelEditor.RemovePassingBranch(CreateSupportedPassingBranchPath(), nodeIndex);

            TrainPathSnapshot snapshot = PresentPassingBranchResult(result);

            string expected = $"Node {nodeIndex} does not start a passing branch.";
            Assert.AreEqual((expected, nodeIndex, expected, true),
                (result.Message, result.MessageFormat.GetArgument(0), snapshot.CommandResultMessage, snapshot.CommandResultIsWarning));
        }

        [TestMethod]
        public void WhenPassingBranchRemovalRemapsStorageThenPresentationUsesTheOriginalStartIndex()
        {
            PathModel source = CreateSupportedPassingBranchPath();
            int[] order = [5, 6, 0, 1, 2, 3, 4];
            Dictionary<int, int> indexMap = order.Select((oldIndex, newIndex) => (oldIndex, newIndex))
                .ToDictionary(item => item.oldIndex, item => item.newIndex);
            source = source with
            {
                PathNodes = order.Select(index => source.PathNodes[index] with
                {
                    NextMainNode = indexMap.GetValueOrDefault(source.PathNodes[index].NextMainNode, -1),
                    NextSidingNode = indexMap.GetValueOrDefault(source.PathNodes[index].NextSidingNode, -1),
                }).ToImmutableArray()
            };

            PathEditResult result = PathModelEditor.RemovePassingBranch(source, 3);
            TrainPathSnapshot snapshot = PresentPassingBranchResult(result);

            Assert.AreEqual((true, "Removed passing branch from node 3.", 1, "Removed passing branch from node 3.", false),
                (result.Success, result.Message, result.ChangedNodeIndexes[0], snapshot.CommandResultMessage, snapshot.CommandResultIsWarning));
        }

        [TestMethod]
        public void WhenNullNodeRefusalIsPublishedThenPresentationRetainsTheOriginalIndex()
        {
            PathModel source = CreateSupportedPassingBranchPath();
            source = source with { PathNodes = source.PathNodes.SetItem(6, null) };

            PathEditResult result = PathModelEditor.RemoveRestOfPath(source, 2);
            TrainPathSnapshot snapshot = PresentPassingBranchResult(result);

            Assert.AreEqual(("Node 6 is null.", "Node {0} is null.", "Node 6 is null.", true), (result.Message, result.MessageFormat.Format, snapshot.CommandResultMessage, snapshot.CommandResultIsWarning));
        }

        [TestMethod]
        public void WhenTopologyFailureIsNestedThenPresentationPreservesBothNodeAndDetailedCause()
        {
            FormattableString cause = $"Node {7} is null.";
            FormattableString message = $"Truncating after node {3} would invalidate the passing topology: {cause}";
            PathEditResult result = PathEditResult.Failed(message.ToString(System.Globalization.CultureInfo.InvariantCulture), PathEditorMessageKind.PassingBranchOutcome, null)
                with
            { MessageFormat = message };

            TrainPathSnapshot snapshot = PresentPassingBranchResult(result);

            const string expected = "Truncating after node 3 would invalidate the passing topology: Node 7 is null.";
            Assert.AreEqual((expected, expected, true), (result.Message, snapshot.CommandResultMessage, snapshot.CommandResultIsWarning));
        }

        [TestMethod]
        public void WhenWaitSetterRejectsPassingTopologyThenItsDetailedCauseReachesPresentation()
        {
            PathModel source = CreateSupportedPassingBranchPath();
            source = source with { PathNodes = source.PathNodes.SetItem(6, source.PathNodes[6] with { NextSidingNode = 5 }) };

            PathEditResult result = PathModelEditor.SetWaitPoint(source, 2, 10);
            TrainPathSnapshot snapshot = PresentPassingBranchResult(result);

            const string expected = "The passing branch is cyclic, shared, nested, or does not rejoin the main route.";
            Assert.AreEqual((expected, expected, true), (result.Message, snapshot.CommandResultMessage, snapshot.CommandResultIsWarning));
        }

        private static TrainPathSnapshot PresentPassingBranchResult(PathEditResult result)
        {
            TrainPathToolWindow bridge = CreateTrainPathToolWindow(action => action());
            bridge.Active = true;
            // A different raw message proves the bridge uses the originating template, not English fallback.
            bridge.ReportCompositionResult(PathEditorCommandResult.FromPathEditResult(result with { Message = "Machine diagnostic remains separate." }));
            bridge.RefreshSnapshot();
            return bridge.CaptureTrainPathSnapshot();
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void WhenCombineIsQueuedThenChangedCheckboxSelectionOrRouteCannotCombineAnotherPair(bool changeRoute)
        {
            Queue<Action> commands = new Queue<Action>();
            int combines = 0;
            TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, commands.Enqueue,
                () => { }, () => { }, _ => { }, () => { }, () => { }, null, (_, _) => Task.CompletedTask, null,
                _ => { combines++; return Task.CompletedTask; })
            { Active = true };
            ImmutableArray<TrainPathComparisonRow> rows = [
                new TrainPathComparisonRow("first", "First", 1, true, false, null, System.Drawing.Color.Empty),
                new TrainPathComparisonRow("second", "Second", 1, true, false, null, System.Drawing.Color.Empty)];
            bridge.UpdateComparisons(rows);
            bridge.RefreshSnapshot();
            Assert.IsTrue(bridge.CaptureTrainPathSnapshot().CanCombineSelectedPaths);
            bridge.CombineSelectedPaths(true);
            bridge.UpdateComparisons(changeRoute
                ? rows.Select(row => row with { RouteContentVersion = 2 }).ToImmutableArray()
                : rows.SetItem(1, rows[1] with { Id = "other" }));
            commands.Dequeue()();
            bridge.RefreshSnapshot();

            Assert.AreEqual(0, combines);
            Assert.IsTrue(bridge.CaptureTrainPathSnapshot().CommandResultIsWarning);
            Assert.Contains("changed", bridge.CaptureTrainPathSnapshot().CommandResultMessage);
        }

        [TestMethod]
        public void WhenInactiveRefreshSnapshotThenSnapshotStaysEmpty()
        {
            TrainPathToolWindow trainPathToolWindow = CreateTrainPathToolWindow(_ => { });
            trainPathToolWindow.Active = false;

            trainPathToolWindow.RefreshSnapshot();

            Assert.AreEqual(TrainPathSnapshot.Empty, trainPathToolWindow.CaptureTrainPathSnapshot());
        }

        [TestMethod]
        [DataRow(PathNodeType.Via, true, false, true, false)]
        [DataRow(PathNodeType.Wait, true, true, false, false)]
        [DataRow(PathNodeType.Reversal, false, false, true, true)]
        [DataRow(PathNodeType.Wait | PathNodeType.Reversal, false, true, false, true)]
        public void WhenNodeIsSelectedThenSnapshotPublishesAllAuthoritativeEventCapabilities(PathNodeType type, bool canSetWait, bool canClearWait, bool canSetReversal, bool canClearReversal)
        {
            using (PathEditor editor = CreatePathEditor(CreateEventPath(type, null)))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                bridge.HighlightNode(1);

                bridge.RefreshSnapshot();
                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();

                Assert.AreEqual((canSetWait, canClearWait, canSetReversal, canClearReversal),
                    (snapshot.CanSetSelectedWaitPoint, snapshot.CanClearSelectedWaitPoint, snapshot.CanSetSelectedReversalPoint, snapshot.CanClearSelectedReversalPoint));
            }
        }

        [TestMethod]
        public void WhenEventCapabilitiesChangeWithoutBridgeInvalidationThenSnapshotIsRepublished()
        {
            using (PathEditor editor = CreatePathEditor(CreateEventPath(PathNodeType.Via, null)))
            {
                _ = editor.SetWaitPoint(2, 10);
                editor.SelectAuthoredNode(1);
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                bridge.RefreshSnapshot();
                TrainPathSnapshot before = bridge.CaptureTrainPathSnapshot();

                _ = editor.SetReversalPoint(1);
                bridge.RefreshSnapshot();
                TrainPathSnapshot after = bridge.CaptureTrainPathSnapshot();

                Assert.AreEqual((true, false, true), (before.CanSetSelectedWaitPoint, after.CanSetSelectedWaitPoint, after.CanClearSelectedReversalPoint));
            }
        }

        [TestMethod]
        public void WhenImportedPassingWaitIsSelectedThenSnapshotAndNodeMenuAllowClearButNotSet()
        {
            PathModel source = CreateSupportedPassingBranchPath();
            source = source with
            {
                PathNodes = source.PathNodes.SetItem(5, source.PathNodes[5] with
                {
                    NodeType = PathNodeType.Via | PathNodeType.Wait,
                    WaitInfo = PathWaitOperationCodec.FromMstsWaitTime(30),
                })
            };
            using (PathEditor editor = CreatePathEditor(source))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                bridge.HighlightNode(5);

                bridge.RefreshSnapshot();
                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();
                ImmutableArray<MapContextMenuItem> actions = CaptureNodeMenuRequest(bridge, 5, null).Items;

                Assert.AreEqual((false, true, true, false), (snapshot.CanSetSelectedWaitPoint, snapshot.CanClearSelectedWaitPoint,
                    actions.Any(item => item.Action == MapContextMenuAction.ClearWaitPoint), actions.Any(item => item.Action == MapContextMenuAction.SetReversalPoint)));
            }
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(30)]
        public void WhenPayloadOnlyWaitIsClearedInRepairModeThenSnapshotPublishesTheActualRepair(int waitTime)
        {
            PathModel source = CreateEventPath(PathNodeType.Via, null);
            source = source with
            {
                PathNodes = source.PathNodes.SetItem(0, source.PathNodes[0] with
                {
                    NextMainNode = 99,
                    WaitInfo = PathWaitOperationCodec.FromMstsWaitTime(waitTime),
                })
            };
            using (PathEditor editor = CreatePathEditor(source))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                bridge.HighlightNode(0);
                bridge.RefreshSnapshot();
                TrainPathSnapshot before = bridge.CaptureTrainPathSnapshot();

                bridge.ClearWaitPoint(0);
                bridge.RefreshSnapshot();
                TrainPathSnapshot after = bridge.CaptureTrainPathSnapshot();

                Assert.AreEqual((true, false, true, false, true), (before.IsRepairMode, before.CanSetSelectedWaitPoint,
                    before.CanClearSelectedWaitPoint, after.CanClearSelectedWaitPoint, editor.TryCaptureCurrentPathModel().PathNodes[0].WaitInfo == null));
            }
        }

        [TestMethod]
        public void WhenFirstReversalIsClearedInRepairModeThenSnapshotPublishesTheActualRepair()
        {
            PathModel source = CreateEventPath(PathNodeType.Via, null);
            source = source with
            {
                PathNodes = source.PathNodes.SetItem(0, source.PathNodes[0] with
                {
                    NodeType = PathNodeType.Start | PathNodeType.Reversal,
                    NextMainNode = 99,
                })
            };
            using (PathEditor editor = CreatePathEditor(source))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                bridge.HighlightNode(0);
                bridge.RefreshSnapshot();
                TrainPathSnapshot before = bridge.CaptureTrainPathSnapshot();

                bridge.ClearReversalPoint(0);
                bridge.RefreshSnapshot();
                TrainPathSnapshot after = bridge.CaptureTrainPathSnapshot();

                Assert.AreEqual((true, false, true, false, false), (before.IsRepairMode, before.CanSetSelectedReversalPoint,
                    before.CanClearSelectedReversalPoint, after.CanClearSelectedReversalPoint,
                    editor.TryCaptureCurrentPathModel().PathNodes[0].NodeType.Includes(PathNodeType.Reversal)));
            }
        }

        [TestMethod]
        public void WhenSimulatorEventBlocksSaveThenMergedIssuesContainOneAuthoredTargetAndFocusIt()
        {
            using (PathEditor editor = CreatePathEditor(CreateEventPath(PathNodeType.Wait | PathNodeType.Reversal, PathWaitOperationCodec.FromMstsWaitTime(30))))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                bridge.RefreshSnapshot();
                int beforeCount = bridge.CaptureTrainPathSnapshot().Diagnostics.Count(row => row.Code == PathRouteDiagnosticCode.UnsupportedCombinedWaitReversal);

                bridge.SavePath();
                bridge.RefreshSnapshot();
                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();

                Assert.AreEqual((1, 1, (int?)1), (beforeCount, snapshot.Diagnostics.Count(row => row.Code == PathRouteDiagnosticCode.UnsupportedCombinedWaitReversal),
                    snapshot.BlockedSaveDiagnostic?.NodeIndex));
            }
        }

        [TestMethod]
        [DataRow(-1)]
        [DataRow(1)]
        public void WhenBlockedSaveAddsAnEventDiagnosticThenSnapshotPreservesItsPublishedTarget(int nodeIndex)
        {
            using (PathEditor editor = CreatePathEditor(CreateEventPath(PathNodeType.Via, null)))
            {
                PathModel model = editor.TryCaptureCurrentPathModel();
                PathRouteDiagnostic diagnostic = new PathRouteDiagnostic(PathRouteDiagnosticSeverity.Error,
                    PathRouteDiagnosticCode.MultipleReversalsInContinuousVector, "Unsupported reversal traversal.", nodeIndex, -1, -1,
                    "Inspect reversal points.");
                PathPersistenceValidationResult validation = new PathPersistenceValidationResult(false, model, editor.ResolveCurrent(model),
                ImmutableArray.Create(diagnostic), default, diagnostic.Message, diagnostic);
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);

                _ = bridge.ReportBlockedSave(validation, model);
                bridge.RefreshSnapshot();
                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();
                TrainPathDiagnosticRow row = snapshot.Diagnostics.Single(item => item.Code == diagnostic.Code);

                Assert.AreEqual((nodeIndex, -1, -1, (int?)nodeIndex), (row.NodeIndex, row.FromNodeIndex, row.ToNodeIndex, snapshot.BlockedSaveDiagnostic?.NodeIndex));
            }
        }

        [TestMethod]
        public void WhenRepairDraftHasSimulatorAndResolverIssuesThenSnapshotRetainsBoth()
        {
            PathModel source = CreateEventPath(PathNodeType.Wait | PathNodeType.Reversal, PathWaitOperationCodec.FromMstsWaitTime(30));
            source = source with { PathNodes = source.PathNodes.SetItem(1, source.PathNodes[1] with { NextMainNode = 99 }) };
            using (PathEditor editor = CreatePathEditor(source))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);

                bridge.RefreshSnapshot();
                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();

                Assert.AreEqual((true, true), (snapshot.Diagnostics.Any(row => row.Code == PathRouteDiagnosticCode.UnsupportedCombinedWaitReversal && row.NodeIndex == 1),
                    snapshot.Diagnostics.Any(row => row.Code != PathRouteDiagnosticCode.UnsupportedCombinedWaitReversal)));
            }
        }

        private static PathModel CreateEventPath(PathNodeType nodeType, PathNodeWaitInfo waitInfo)
        {
            return new PathModel
            {
                Id = "event-path",
                Name = "Event Path",
                PathNodes = ImmutableArray.Create(
                    CreatePathNode(0, PathNodeType.Start, 1, -1),
                    CreatePathNode(25, nodeType, 2, -1) with { WaitInfo = waitInfo },
                    CreatePathNode(50, PathNodeType.Via, 3, -1),
                    CreatePathNode(100, PathNodeType.End, -1, -1)),
            };
        }

        [TestMethod]
        public void WhenMainRouteDecisionIsPendingThenSnapshotPublishesTentativeSpanWithoutExplicitPreview()
        {
            TrackWorld trackWorld = TrackWorldTestFixture.CreateAmbiguousSwitchTrackWorld();
            using (PathEditor editor = CreatePathEditor(CreateCandidatePath(trackWorld, false), trackWorld))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                bridge.RefreshSnapshot();

                _ = editor.SetEndAnchorCommand(CreateAnchoredNode(trackWorld, 2, PathNodeType.None, -1), false);
                bridge.RefreshSnapshot();
                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();

                Assert.AreEqual((true, 2, -1, -1), (snapshot.HasPendingAmbiguousSpanCommit, snapshot.RouteCandidates.Length,
                    snapshot.PreviewedRouteCandidateFromNodeIndex, snapshot.PreviewedRouteCandidateIndex));
            }
        }

        [TestMethod]
        public void WhenBuildRouteCandidateIsPendingThenSnapshotDisablesAuthoritativeFinishCapability()
        {
            TrackWorld trackWorld = TrackWorldTestFixture.CreateAmbiguousSwitchTrackWorld();
            using (PathEditor editor = CreatePathEditor(CreateCandidatePath(trackWorld, true), trackWorld))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                Assert.IsTrue(editor.ContinuePathCommand().Success);
                bridge.RefreshSnapshot();
                Assert.IsTrue(bridge.CaptureTrainPathSnapshot().CanFinishPath);
                Assert.IsFalse(editor.AddRoutePointHereCommand(CreateAnchoredNode(trackWorld, 2, PathNodeType.End, -1), false, false).Success);
                Assert.IsTrue(editor.HasPendingAmbiguousSpanCommit);

                bridge.RefreshSnapshot();

                Assert.AreEqual((false, false), (editor.CanFinishPath, bridge.CaptureTrainPathSnapshot().CanFinishPath));
            }
        }

        [TestMethod]
        public void WhenBuildRouteCandidateIsCanceledThenSnapshotRestoresAuthoritativeFinishCapability()
        {
            TrackWorld trackWorld = TrackWorldTestFixture.CreateAmbiguousSwitchTrackWorld();
            using (PathEditor editor = CreatePathEditor(CreateCandidatePath(trackWorld, true), trackWorld))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                Assert.IsTrue(editor.ContinuePathCommand().Success);
                Assert.IsFalse(editor.AddRoutePointHereCommand(CreateAnchoredNode(trackWorld, 2, PathNodeType.End, -1), false, false).Success);
                bridge.RefreshSnapshot();
                Assert.IsFalse(bridge.CaptureTrainPathSnapshot().CanFinishPath);

                bridge.CancelPathInteraction();
                bridge.RefreshSnapshot();

                Assert.AreEqual((true, true, true), (editor.IsBuildingRoute, editor.CanFinishPath, bridge.CaptureTrainPathSnapshot().CanFinishPath));
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void WhenRoutePointCommandIsRepeatedDuringCandidateSelectionThenBridgePreservesPendingPreview(bool finishPath)
        {
            TrackWorld trackWorld = TrackWorldTestFixture.CreateAmbiguousSwitchTrackWorld();
            using (PathEditor editor = CreatePathEditor(CreateCandidatePath(trackWorld, true), trackWorld))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                PathNode anchor = CreateAnchoredNode(trackWorld, 2, PathNodeType.End, -1);
                Assert.IsTrue(editor.ContinuePathCommand().Success);
                Assert.IsFalse(editor.AddRoutePointHereCommand(anchor, false, false).Success);
                Assert.IsTrue(editor.PreviewPendingRouteCandidate(0, 1).Success);
                PathModel baseline = editor.TryCaptureCurrentPathModel();
                object pending = typeof(PathEditor).GetField("pendingAmbiguousSpanCommit", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(editor);

                bridge.AddRoutePointHere(anchor, false, finishPath);
                bridge.RefreshSnapshot();

                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();
                Assert.AreEqual((true, true, false, 0, 1), (snapshot.CommandResultIsWarning, snapshot.HasPendingAmbiguousSpanCommit,
                    snapshot.CanFinishPath, snapshot.PreviewedRouteCandidateFromNodeIndex, snapshot.PreviewedRouteCandidateIndex));
                Assert.AreSame(baseline, editor.TryCaptureCurrentPathModel());
                Assert.AreSame(pending, typeof(PathEditor).GetField("pendingAmbiguousSpanCommit", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(editor));
            }
        }

        [TestMethod]
        public void WhenOrdinaryAmbiguousPathIsInspectedThenCandidateRowsDoNotImplyPendingDecision()
        {
            TrackWorld trackWorld = TrackWorldTestFixture.CreateAmbiguousSwitchTrackWorld();
            using (PathEditor editor = CreatePathEditor(CreateCandidatePath(trackWorld, true), trackWorld))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);

                bridge.RefreshSnapshot();
                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();

                Assert.AreEqual((false, 2, -1, -1), (snapshot.HasPendingAmbiguousSpanCommit, snapshot.RouteCandidates.Length,
                    snapshot.PreviewedRouteCandidateFromNodeIndex, snapshot.PreviewedRouteCandidateIndex));
            }
        }

        [TestMethod]
        public void WhenKeyboardCyclesCandidateWithoutBridgeInvalidationThenSnapshotPublishesChangedIdentity()
        {
            TrackWorld trackWorld = TrackWorldTestFixture.CreateAmbiguousSwitchTrackWorld();
            using (PathEditor editor = CreatePathEditor(CreateCandidatePath(trackWorld, false), trackWorld))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                _ = editor.SetEndAnchorCommand(CreateAnchoredNode(trackWorld, 2, PathNodeType.None, -1), false);
                _ = editor.PreviewRouteCandidateCommand(0, 0);
                bridge.RefreshSnapshot();

                _ = editor.CycleRouteCandidateCommand(1);
                bridge.RefreshSnapshot();
                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();

                Assert.AreEqual((0, 1), (snapshot.PreviewedRouteCandidateFromNodeIndex, snapshot.PreviewedRouteCandidateIndex));
            }
        }

        [TestMethod]
        public void WhenPreviewIdentityChangesThenSnapshotEqualityIncludesIt()
        {
            TrackWorld trackWorld = TrackWorldTestFixture.CreateAmbiguousSwitchTrackWorld();
            using (PathEditor editor = CreatePathEditor(CreateCandidatePath(trackWorld, false), trackWorld))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                _ = editor.SetEndAnchorCommand(CreateAnchoredNode(trackWorld, 2, PathNodeType.None, -1), false);
                _ = editor.PreviewRouteCandidate(0, 0);
                bridge.RefreshSnapshot();
                TrainPathSnapshot before = bridge.CaptureTrainPathSnapshot();

                _ = editor.PreviewRouteCandidate(0, 1);
                bridge.RefreshSnapshot();
                TrainPathSnapshot after = bridge.CaptureTrainPathSnapshot();

                Assert.AreNotEqual(before, before with { PreviewedRouteCandidateIndex = after.PreviewedRouteCandidateIndex });
            }
        }

        [TestMethod]
        public void WhenPendingPreviewIsUnchangedThenRefreshReusesSnapshot()
        {
            TrackWorld trackWorld = TrackWorldTestFixture.CreateAmbiguousSwitchTrackWorld();
            using (PathEditor editor = CreatePathEditor(CreateCandidatePath(trackWorld, false), trackWorld))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                _ = editor.SetEndAnchorCommand(CreateAnchoredNode(trackWorld, 2, PathNodeType.None, -1), false);
                _ = editor.PreviewRouteCandidate(0, 1);
                bridge.RefreshSnapshot();
                TrainPathSnapshot before = bridge.CaptureTrainPathSnapshot();

                bridge.RefreshSnapshot();

                Assert.AreSame(before, bridge.CaptureTrainPathSnapshot());
            }
        }

        [TestMethod]
        public void WhenPendingPreviewIsCanceledThenSnapshotClearsDecisionAndIdentity()
        {
            TrackWorld trackWorld = TrackWorldTestFixture.CreateAmbiguousSwitchTrackWorld();
            using (PathEditor editor = CreatePathEditor(CreateCandidatePath(trackWorld, false), trackWorld))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                _ = editor.SetEndAnchorCommand(CreateAnchoredNode(trackWorld, 2, PathNodeType.None, -1), false);
                _ = editor.PreviewRouteCandidate(0, 1);
                bridge.RefreshSnapshot();

                editor.ClearRouteCandidatePreview();
                bridge.RefreshSnapshot();
                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();

                Assert.AreEqual((false, 0, -1, -1), (snapshot.HasPendingAmbiguousSpanCommit, snapshot.RouteCandidates.Length,
                    snapshot.PreviewedRouteCandidateFromNodeIndex, snapshot.PreviewedRouteCandidateIndex));
            }
        }

        [TestMethod]
        public void WhenEditorIsRemovedThenSnapshotClearsAllCandidateInteractionState()
        {
            TrackWorld trackWorld = TrackWorldTestFixture.CreateAmbiguousSwitchTrackWorld();
            using (PathEditor editor = CreatePathEditor(CreateCandidatePath(trackWorld, false), trackWorld))
            {
                PathEditor currentEditor = editor;
                TrainPathToolWindow bridge = CreateCandidateBridge(() => currentEditor);
                _ = editor.SetEndAnchorCommand(CreateAnchoredNode(trackWorld, 2, PathNodeType.None, -1), false);
                _ = editor.PreviewRouteCandidate(0, 1);
                bridge.RefreshSnapshot();
                currentEditor = null;
                bridge.RefreshSnapshot();

                Assert.AreEqual(TrainPathSnapshot.Empty, bridge.CaptureTrainPathSnapshot());
            }
        }

        [TestMethod]
        public void WhenPassingCandidateIsPreviewedThenSnapshotRetainsExclusivePassingPhaseAndIdentity()
        {
            TrackWorld trackWorld = CreateThreeRouteTrackWorld();
            PathModel source = new PathModel
            {
                Id = "passing-candidate-path",
                Name = "Passing Candidate Path",
                PathNodes = ImmutableArray.Create(CreateAnchoredNode(trackWorld, 1, PathNodeType.Start, 1),
                    CreateAnchoredNode(trackWorld, 4, PathNodeType.Via, 2), CreateAnchoredNode(trackWorld, 2, PathNodeType.End, -1)),
            };
            using (PathEditor editor = CreatePathEditor(source, trackWorld))
            {
                PathModel baseline = editor.TryCaptureCurrentPathModel();
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                _ = editor.BeginPassingBranchCommand(0);
                _ = editor.CompletePassingBranchCommand(2);

                ResolvedRouteCandidate selectedCandidate = editor.GetSpanCandidates(0)[1];
                PathModel branched = PathModelEditor.CreatePassingBranch(source, 0, 2).PathModel;
                PathModel anchored = PathModelEditor.AddPassingBranchAnchors(branched, 0, selectedCandidate.GeneratedIntermediaryAnchors).PathModel;
                PathRouteResolution selected = PathRouteResolver.Resolve(anchored, trackWorld, TestContext.CancellationToken);
                PathEditResult preview = editor.PreviewRouteCandidate(0, 1);
                Assert.IsTrue(preview.Success, preview.Message);
                bridge.RefreshSnapshot();
                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();

                PathRouteResolution verified = PathRouteResolver.Resolve(preview.PathModel, trackWorld, TestContext.CancellationToken);
                ResolvedPathRoute passing = verified.PassingRoutes.Single();
                PathRouteAnchor start = verified.AuthoredNodeAnchors[passing.StartNodeIndex];
                PathRouteAnchor rejoin = verified.AuthoredNodeAnchors[passing.EndNodeIndex];
                Assert.IsTrue(verified.IsValid, string.Join(";", verified.Diagnostics.Select(diagnostic => diagnostic.Message)));
                Assert.AreSequenceEqual(expectedArray13762, selectedCandidate.RouteNodeIndexes);
                Assert.IsTrue(selected.MainRoute.HasSamePhysicalTraversal(verified.MainRoute));
                Assert.IsTrue(selected.PassingRoutes.Single().HasSamePhysicalTraversal(passing));
                Assert.AreEqual((selected.AuthoredNodeAnchors[0].Location, 1, selected.AuthoredNodeAnchors[0].TrackVectorSectionIndex,
                    selected.AuthoredNodeAnchors[2].Location, 2, selected.AuthoredNodeAnchors[2].TrackVectorSectionIndex),
                    (start.Location, start.TrackNodeIndex, start.TrackVectorSectionIndex, rejoin.Location, rejoin.TrackNodeIndex, rejoin.TrackVectorSectionIndex));
                Assert.IsEmpty(PathSimulatorEventCompatibility.Validate(preview.PathModel, verified.MainRoute.StartNodeIndex));
                Assert.AreSame(baseline, editor.TryCaptureCurrentPathModel());
                Assert.AreEqual((false, true, PassingBranchAuthoringPhase.SelectingCandidate, 0, 1),
                    (snapshot.HasPendingAmbiguousSpanCommit, snapshot.HasPendingPassingBranchCandidate, snapshot.PassingBranchPhase,
                    snapshot.PreviewedRouteCandidateFromNodeIndex, snapshot.PreviewedRouteCandidateIndex));
            }
        }

        [TestMethod]
        public void WhenPassingCandidateIsCanceledThenSnapshotClearsPhaseAndIdentity()
        {
            TrackWorld trackWorld = CreateThreeRouteTrackWorld();
            PathModel source = new PathModel
            {
                Id = "passing-candidate-path",
                Name = "Passing Candidate Path",
                PathNodes = ImmutableArray.Create(CreateAnchoredNode(trackWorld, 1, PathNodeType.Start, 1),
                    CreateAnchoredNode(trackWorld, 4, PathNodeType.Via, 2), CreateAnchoredNode(trackWorld, 2, PathNodeType.End, -1)),
            };
            using (PathEditor editor = CreatePathEditor(source, trackWorld))
            {
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                _ = editor.BeginPassingBranchCommand(0);
                _ = editor.CompletePassingBranchCommand(2);
                PathEditResult preview = editor.PreviewRouteCandidate(0, 1);
                Assert.IsTrue(preview.Success, preview.Message);
                bridge.RefreshSnapshot();

                _ = editor.CancelPassingBranchCommand();
                bridge.RefreshSnapshot();
                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();

                Assert.AreEqual((false, false, PassingBranchAuthoringPhase.Idle, -1, -1),
                    (snapshot.HasPendingAmbiguousSpanCommit, snapshot.HasPendingPassingBranchCandidate, snapshot.PassingBranchPhase,
                    snapshot.PreviewedRouteCandidateFromNodeIndex, snapshot.PreviewedRouteCandidateIndex));
            }
        }

        private static TrackWorld CreateThreeRouteTrackWorld()
        {
            TrackDatabase original = TrackWorldTestFixture.CreateParallelTrackWorld().TrackDatabase;
            // Generated Junction anchors need a nonzero spatial tile and renderable connected vector sections.
            Tile tile = new Tile(1, 0);
            ImmutableArray<TrackNodeBase> nodes = original.TrackNodes.Select(node => node switch
            {
                VectorNode vector => new VectorNode(new WorldLocation(tile, vector.Location.Location), tile,
                    new WorldLocation(tile, vector.EndLocation.Location))
                {
                    NodeIndex = vector.NodeIndex,
                    VectorSections = ImmutableArray.Create(new VectorSectionNode(new WorldLocation(tile, vector.Location.Location), tile,
                        new Vector3(0, MathHelper.PiOver2, 0), new WorldLocation(tile, vector.EndLocation.Location))
                    { NodeIndex = 1 }),
                },
                JunctionNode junction => new JunctionNode(new WorldLocation(tile, junction.Location.Location), tile,
                    junction.Direction)
                { NodeIndex = junction.NodeIndex },
                _ => node,
            }).ToImmutableArray();
            TrackDatabase database = new TrackDatabase
            {
                TrackNodes = nodes.Add(nodes[5] with { NodeIndex = 7 }),
                TrackNodeConnectors = original.TrackNodeConnectors
                    .SetItem(3, new TrackNodeConnectorIndex
                    {
                        NodeIndex = 3,
                        TrackNodeConnectors = ImmutableArray.Create(
                        new TrackNodeConnector { Link = 1 }, new TrackNodeConnector { Link = 4 }, new TrackNodeConnector { Link = 5 }, new TrackNodeConnector { Link = 7 })
                    })
                    .SetItem(6, new TrackNodeConnectorIndex
                    {
                        NodeIndex = 6,
                        TrackNodeConnectors = ImmutableArray.Create(
                        new TrackNodeConnector { Link = 2 }, new TrackNodeConnector { Link = 4 }, new TrackNodeConnector { Link = 5 }, new TrackNodeConnector { Link = 7 })
                    })
                    .Add(new TrackNodeConnectorIndex { NodeIndex = 7, TrackNodeConnectors = ImmutableArray.Create(new TrackNodeConnector { Link = 3 }, new TrackNodeConnector { Link = 6 }) }),
            };
            TrackWorldTestFixture.InitializeTrackDatabase(database);
            return TrackWorld.Initialize(null, new TrackModel { TrackDatabase = database }, new TrackSectionModel
            {
                TrackSections = ImmutableDictionary<int, TrackSection>.Empty.Add(1,
                    new TrackSection { SectionIndex = 1, Gauge = 1.435f, Length = 50 }),
            });
        }

        private static TrainPathToolWindow CreateCandidateBridge(Func<PathEditor> editorAccessor)
        {
            return new TrainPathToolWindow(editorAccessor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
        }

        internal static PathEditorMenuRequest CaptureNodeMenuRequest(TrainPathToolWindow bridge, int nodeIndex, Queue<Action> commands)
        {
            bridge.Active = true;
            bridge.RefreshSnapshot();
            PathEditorMenuRequest result = null;
            bridge.RequestNodeMenu(bridge.CaptureTrainPathSnapshot().NodeMenuOwnership, nodeIndex, request => result = request);
            if (commands != null)
                while (commands.TryDequeue(out Action command))
                    command();
            Assert.IsNotNull(result);
            return result;
        }

        private static PathModel CreateCandidatePath(TrackWorld trackWorld, bool includeEnd)
        {
            PathNode start = CreateAnchoredNode(trackWorld, 1, PathNodeType.Start, includeEnd ? 1 : -1);
            return new PathModel
            {
                Id = "candidate-path",
                Name = "Candidate Path",
                PathNodes = includeEnd ? ImmutableArray.Create(start, CreateAnchoredNode(trackWorld, 2, PathNodeType.End, -1)) : ImmutableArray.Create(start),
            };
        }

        [TestMethod]
        public void WhenNodeActionsAreRequestedThenTheyUseSharedMapActionVocabulary()
        {
            PathModel source = CreatePathModel(PathNodeType.Start, PathNodeType.Via, PathNodeType.End);
            using (PathEditor editor = CreatePathEditor(source))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { });

                ImmutableArray<MapContextMenuItem> actions = CaptureNodeMenuRequest(trainPathToolWindow, 1, null).Items;

                Assert.Contains(MapContextMenuAction.MoveNode, actions.Select(item => item.Action));
                Assert.Contains(MapContextMenuAction.SetReversalPoint, actions.Select(item => item.Action));
                Assert.Contains(MapContextMenuAction.RemoveViaPoint, actions.Select(item => item.Action));
            }
        }

        [TestMethod]
        [DataRow(1)]
        [DataRow(3)]
        public void WhenPassingBranchEndpointActionsAreRequestedThenGenericRemovalIsNotOffered(int nodeIndex)
        {
            using (PathEditor editor = CreatePathEditor(CreateSupportedPassingBranchPath()))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(),
                    () => { }, () => { }, _ => { }, () => { }, () => { });

                ImmutableArray<MapContextMenuItem> actions = CaptureNodeMenuRequest(trainPathToolWindow, nodeIndex, null).Items;

                Assert.DoesNotContain(MapContextMenuAction.RemoveViaPoint, actions.Select(item => item.Action));
            }
        }

        [TestMethod]
        [DataRow(0, PassingBranchNodeRole.BranchStart, false)]
        [DataRow(2, PassingBranchNodeRole.BranchRejoin, false)]
        [DataRow(1, PassingBranchNodeRole.MainRoute, true)]
        [DataRow(3, PassingBranchNodeRole.BranchInterior, true)]
        public async Task WhenResolvedPassingNodeActionsAreRequestedThenMoveIsOfferedOnlyForMovableRoles(int nodeIndex, PassingBranchNodeRole expectedRole, bool canMove)
        {
            TrackWorld world = TrackWorldTestFixture.CreateSidingTrackWorld();
            PathModel source = new PathModel
            {
                Id = "resolved-passing-node-actions",
                PathNodes = ImmutableArray.Create(
                    CreateAnchoredNode(world, 1, PathNodeType.Start, 1) with { NextSidingNode = 3 },
                    CreateAnchoredNode(world, 4, PathNodeType.Via, 2),
                    CreateAnchoredNode(world, 2, PathNodeType.End, -1),
                    CreateAnchoredNode(world, 5, PathNodeType.Via, -1) with { NextSidingNode = 2 }),
            };
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(world)))
            {
                Assert.IsTrue(await editor.InitializePathAsync(source, CancellationToken.None).ConfigureAwait(false));
                Assert.IsTrue(editor.ResolveCurrent(source).IsValid);
                Assert.IsTrue(PathModelEditor.TryGetPassingBranchNodeRole(source, nodeIndex, out PassingBranchNodeRole role, out string failure), failure);
                Assert.AreEqual(expectedRole, role);
                PathModel baseline = editor.TryCaptureCurrentPathModel();
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);

                ImmutableArray<MapContextMenuItem> actions = CaptureNodeMenuRequest(bridge, nodeIndex, null).Items;

                Assert.AreEqual(canMove, actions.Any(item => item.Action == MapContextMenuAction.MoveNode));
                Assert.AreSame(baseline, editor.TryCaptureCurrentPathModel());
                Assert.AreEqual((false, false, false, false, false), (editor.EditMode, editor.IsPlacementActive, editor.HasUnsavedChanges, editor.CanUndo, editor.CanRedo));
            }
        }

        [TestMethod]
        [DataRow(0, PathRouteDiagnosticCode.MissingStartNode)]
        [DataRow(1, PathRouteDiagnosticCode.MissingStartNode)]
        [DataRow(2, PathRouteDiagnosticCode.MissingStartNode)]
        [DataRow(3, PathRouteDiagnosticCode.MissingStartNode)]
        [DataRow(0, PathRouteDiagnosticCode.InvalidMainLink)]
        [DataRow(1, PathRouteDiagnosticCode.InvalidMainLink)]
        [DataRow(2, PathRouteDiagnosticCode.InvalidMainLink)]
        [DataRow(3, PathRouteDiagnosticCode.InvalidMainLink)]
        [DataRow(0, PathRouteDiagnosticCode.MissingEndNode)]
        [DataRow(2, PathRouteDiagnosticCode.MissingEndNode)]
        public async Task WhenRepairPassingNodeCannotBeMovedThenBridgeHidesMoveAndReportsActualRefusal(int nodeIndex, PathRouteDiagnosticCode defect)
        {
            TrackWorld world = TrackWorldTestFixture.CreateSidingTrackWorld();
            PathModel source = new PathModel
            {
                Id = "repair-passing-node-actions",
                PathNodes = ImmutableArray.Create(
                    CreateAnchoredNode(world, 1, PathNodeType.Start, 1) with { NextSidingNode = 3 },
                    CreateAnchoredNode(world, 4, PathNodeType.Via, 2),
                    CreateAnchoredNode(world, 2, PathNodeType.End, -1),
                    CreateAnchoredNode(world, 5, PathNodeType.Via, -1) with { NextSidingNode = 2 }),
            };
            source = source with
            {
                PathNodes = defect switch
                {
                    PathRouteDiagnosticCode.MissingStartNode => source.PathNodes.SetItem(0, source.PathNodes[0] with { NodeType = PathNodeType.Via }),
                    PathRouteDiagnosticCode.InvalidMainLink => source.PathNodes.SetItem(1, source.PathNodes[1] with { NextMainNode = source.PathNodes.Length + 1 }),
                    PathRouteDiagnosticCode.MissingEndNode => source.PathNodes.SetItem(2, source.PathNodes[2] with { NodeType = PathNodeType.Via }),
                    _ => throw new ArgumentOutOfRangeException(nameof(defect)),
                },
            };
            TestPathEditorContext context = new TestPathEditorContext(world);
            using (PathEditor editor = new PathEditor(context))
            {
                Assert.IsTrue(await editor.InitializePathAsync(source, CancellationToken.None).ConfigureAwait(false));
                Assert.IsTrue(editor.ResolveCurrent(source).Diagnostics.Any(diagnostic => diagnostic.Code == defect && diagnostic.Severity == PathRouteDiagnosticSeverity.Fatal));
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                bridge.HighlightNode(nodeIndex);
                PathModel baseline = editor.TryCaptureCurrentPathModel();
                (bool, ToolboxContentMode) mode = (editor.EditMode, context.ContentMode);
                bridge.RefreshSnapshot();
                Assert.AreEqual((true, false), (bridge.CaptureTrainPathSnapshot().IsRepairMode, bridge.CaptureTrainPathSnapshot().CanMoveSelectedNode));
                Assert.DoesNotContain(MapContextMenuAction.MoveNode, CaptureNodeMenuRequest(bridge, nodeIndex, null).Items.Select(item => item.Action));

                bridge.ExecuteNodeAction(MapContextMenuAction.MoveNode, nodeIndex);
                bridge.RefreshSnapshot();

                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();
                Assert.IsTrue(snapshot.CommandResultIsWarning);
                Assert.Contains($"Cannot move path node {nodeIndex}", snapshot.CommandResultMessage);
                Assert.AreEqual((true, false), (snapshot.IsRepairMode, snapshot.CanMoveSelectedNode));
                Assert.AreSame(baseline, editor.TryCaptureCurrentPathModel());
                Assert.AreEqual(nodeIndex, editor.SelectedAuthoredNodeIndex);
                Assert.AreEqual(mode, (editor.EditMode, context.ContentMode));
                Assert.AreEqual((false, false, false, false), (editor.IsPlacementActive, editor.HasUnsavedChanges, editor.CanUndo, editor.CanRedo));
            }
        }

        [TestMethod]
        public void WhenPassingBranchInteriorRemovalWouldCollapseRouteThenGenericRemovalIsNotOffered()
        {
            using (PathEditor editor = CreatePathEditor(CreateSupportedPassingBranchPath()))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(),
                    () => { }, () => { }, _ => { }, () => { }, () => { });

                ImmutableArray<MapContextMenuItem> actions = CaptureNodeMenuRequest(trainPathToolWindow, 5, null).Items;

                Assert.DoesNotContain(MapContextMenuAction.RemoveViaPoint, actions.Select(item => item.Action));
            }
        }

        [TestMethod]
        public void WhenSupportedMainRouteCutoffActionsAreRequestedThenTruncationIsOffered()
        {
            using (PathEditor editor = CreatePathEditor(CreateSupportedPassingBranchPath()))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(),
                    () => { }, () => { }, _ => { }, () => { }, () => { });

                ImmutableArray<MapContextMenuItem> actions = CaptureNodeMenuRequest(trainPathToolWindow, 2, null).Items;

                Assert.Contains(MapContextMenuAction.RemoveRestOfPath, actions.Select(item => item.Action));
            }
        }

        [TestMethod]
        [DataRow(4)]
        [DataRow(5)]
        public void WhenUnsupportedCutoffActionsAreRequestedThenTruncationIsNotOffered(int nodeIndex)
        {
            using (PathEditor editor = CreatePathEditor(CreateSupportedPassingBranchPath()))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(),
                    () => { }, () => { }, _ => { }, () => { }, () => { });

                ImmutableArray<MapContextMenuItem> actions = CaptureNodeMenuRequest(trainPathToolWindow, nodeIndex, null).Items;

                Assert.DoesNotContain(MapContextMenuAction.RemoveRestOfPath, actions.Select(item => item.Action));
            }
        }

        [TestMethod]
        public void WhenRejectedTruncationActionExecutesThenActualWarningIsPublished()
        {
            using (PathEditor editor = CreatePathEditor(CreateSupportedPassingBranchPath()))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(),
                    () => { }, () => { }, _ => { }, () => { }, () => { })
                {
                    Active = true,
                };
                PathModel baseline = editor.TryCaptureCurrentPathModel();

                trainPathToolWindow.ExecuteNodeAction(MapContextMenuAction.RemoveRestOfPath, 5);
                trainPathToolWindow.RefreshSnapshot();

                TrainPathSnapshot snapshot = trainPathToolWindow.CaptureTrainPathSnapshot();
                Assert.IsTrue(snapshot.CommandResultIsWarning);
                Assert.AreSame(baseline, editor.TryCaptureCurrentPathModel());
                Assert.IsFalse(editor.CanUndo);
            }
        }

        [TestMethod]
        public void WhenSupportedTruncationActionExecutesThenOneUndoRestoresBranchAndTail()
        {
            PathModel source = CreateSupportedPassingBranchPath();
            using (PathEditor editor = CreatePathEditor(source))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { });

                trainPathToolWindow.ExecuteNodeAction(MapContextMenuAction.RemoveRestOfPath, 2);

                Assert.IsFalse(editor.TryCaptureCurrentPathModel().PathNodes.Any(node => node.NextSidingNode >= 0));
                Assert.IsTrue(editor.Undo());
                Assert.AreSequenceEqual(source.PathNodes, editor.TryCaptureCurrentPathModel().PathNodes);
            }
        }

        [TestMethod]
        public void WhenSharedNodeActionIsExecutedThenExistingEditorCommandRuns()
        {
            PathModel source = CreatePathModel(PathNodeType.Start, PathNodeType.Via, PathNodeType.End);
            using (PathEditor editor = CreatePathEditor(source))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { });

                trainPathToolWindow.ExecuteNodeAction(MapContextMenuAction.SetReversalPoint, 1);

                Assert.IsTrue(editor.TryCaptureCurrentPathModel().PathNodes[1].NodeType.Includes(PathNodeType.Reversal));
            }
        }

        [TestMethod]
        public void WhenCapturedNodeActionExecutesThenLaterSelectionDoesNotChangeItsTarget()
        {
            PathModel source = CreatePathModel(PathNodeType.Start, PathNodeType.Via, PathNodeType.Via, PathNodeType.End);
            using (PathEditor editor = CreatePathEditor(source))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(),
                    () => { }, () => { }, _ => { }, () => { }, () => { });
                MapContextMenuItem captured = new MapContextMenuItem(MapContextMenuAction.SetReversalPoint, 1);
                editor.SelectAuthoredNode(2);

                trainPathToolWindow.ExecuteNodeAction(captured.Action, captured.NodeIndex);

                Assert.IsTrue(editor.TryCaptureCurrentPathModel().PathNodes[1].NodeType.Includes(PathNodeType.Reversal));
                Assert.IsFalse(editor.TryCaptureCurrentPathModel().PathNodes[2].NodeType.Includes(PathNodeType.Reversal));
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task WhenCurrentGuidedCommandsReachBridgeThenCapabilitiesAndActualCompletionArePublished(bool confirm)
        {
            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext);
            TrackWorld world = TrackWorld.Initialize(null, fixture.Track, fixture.Sections);
            PathModel saved = await fixture.GenerateSelectedPath(4, TestContext.CancellationToken).ConfigureAwait(false);
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(world)))
            {
                Assert.IsTrue(await editor.InitializePathAsync(saved, TestContext.CancellationToken).ConfigureAwait(false));
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                PathModel source = editor.TryCaptureCurrentPathModel();
                int split = source.PathNodes.IndexOf(source.PathNodes.Single(node => node.Location == SyntheticPathFixture.Location(0, 0)));
                int rejoin = source.PathNodes.IndexOf(source.PathNodes.Single(node => node.Location == SyntheticPathFixture.Location(100, 0)));
                bridge.BeginPassingBranch(split);
                editor.SelectAuthoredNode(split);
                bridge.RefreshSnapshot();
                Assert.IsFalse(bridge.CaptureTrainPathSnapshot().CanRejoinPassingBranchWithVia);
                editor.SelectAuthoredNode(rejoin);
                bridge.RefreshSnapshot();
                Assert.IsTrue(bridge.CaptureTrainPathSnapshot().CanRejoinPassingBranchWithVia);
                Assert.Contains(MapContextMenuAction.RejoinPassingBranchWithVia, CaptureNodeMenuRequest(bridge, rejoin, null).Items.Select(item => item.Action));

                bridge.ExecuteNodeAction(MapContextMenuAction.RejoinPassingBranchWithVia, rejoin);
                bridge.RefreshSnapshot();
                TrainPathSnapshot placing = bridge.CaptureTrainPathSnapshot();
                Assert.AreEqual((PassingBranchAuthoringPhase.PlacingVia, false, false, false),
                    (placing.PassingBranchPhase, placing.CanCommitPlacement, placing.CanFinishPath, bridge.CanSavePath));
                bridge.PreviewPassingBranchVia(SyntheticPathFixture.Node(PathNodeType.Via, 5, 50, 100, -1, -1), false);
                bridge.RefreshSnapshot();
                TrainPathSnapshot preview = bridge.CaptureTrainPathSnapshot();
                Assert.AreEqual((PassingBranchAuthoringPhase.ConfirmingVia, true, false, false),
                    (preview.PassingBranchPhase, preview.CanCommitPlacement, preview.CanFinishPath, bridge.CanSavePath), preview.CommandResultMessage);
                Assert.AreSame(source, editor.TryCaptureCurrentPathModel());
                bridge.RefreshSnapshot();
                Assert.AreSame(preview, bridge.CaptureTrainPathSnapshot());

                bridge.ExecuteNodeAction(confirm ? MapContextMenuAction.ConfirmPassingBranchVia : MapContextMenuAction.CancelPassingBranch, rejoin);
                bridge.RefreshSnapshot();

                Assert.AreEqual((PassingBranchAuthoringPhase.Idle, confirm, confirm, false),
                    (bridge.CaptureTrainPathSnapshot().PassingBranchPhase, editor.HasUnsavedChanges, editor.CanUndo,
                    bridge.CaptureTrainPathSnapshot().CommandResultIsWarning));
            }
        }

        [TestMethod]
        public void WhenSelectingPassingRejoinThenSnapshotPublishesTruthfulSelectedNodeCapability()
        {
            TrackWorld trackWorld = TrackWorldTestFixture.CreateSidingTrackWorld();
            using (PathEditor editor = CreatePathEditor(CreateSidingEndpointPath(trackWorld), trackWorld))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(),
                    () => { }, () => { }, _ => { }, () => { }, () => { })
                { Active = true };
                Assert.IsTrue(editor.BeginPassingBranchCommand(0).Success);
                editor.SelectAuthoredNode(0);
                trainPathToolWindow.RefreshSnapshot();
                TrainPathSnapshot ineligible = trainPathToolWindow.CaptureTrainPathSnapshot();

                editor.SelectAuthoredNode(1);
                trainPathToolWindow.RefreshSnapshot();
                TrainPathSnapshot eligible = trainPathToolWindow.CaptureTrainPathSnapshot();

                Assert.AreEqual(PassingBranchAuthoringPhase.SelectingRejoin, ineligible.PassingBranchPhase);
                Assert.IsTrue(ineligible.CanCancelPassingBranch);
                Assert.IsFalse(ineligible.CanCompletePassingBranch);
                Assert.IsTrue(eligible.CanCompletePassingBranch);
            }
        }

        [TestMethod]
        public void WhenMetadataIsSetThenEditorModelIsUpdatedAndDirty()
        {
            PathModel source = CreatePathModel(PathNodeType.Start, PathNodeType.End) with { Name = "Old Name" };
            using (PathEditor editor = CreatePathEditor(source))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { });

                trainPathToolWindow.SetMetadata("New Name", "Start", "End", true);

                Assert.AreEqual("New Name", editor.TryCaptureCurrentPathModel().Name);
                Assert.IsTrue(editor.HasUnsavedChanges);
                Assert.IsTrue(trainPathToolWindow.CanSavePath);
            }
        }

        [TestMethod]
        public void WhenExistingPathIsUnchangedThenSaveIsDisabled()
        {
            using (PathEditor editor = CreatePathEditor(CreatePathModel(PathNodeType.Start, PathNodeType.End)))
            {
                typeof(PathEditor).GetField("unsavedChanges", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(editor, false);
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(),
                    () => { }, () => { }, _ => { }, () => { }, () => { });

                Assert.IsFalse(trainPathToolWindow.CanSavePath);
            }
        }

        [TestMethod]
        public async Task WhenCleanPathIsReopenedThenSnapshotAllowsContinueWhileSaveRemainsDisabled()
        {
            PathModel source = CreatePathModel(PathNodeType.Start, PathNodeType.End);
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                Assert.IsTrue(await editor.InitializePathAsync(source, CancellationToken.None).ConfigureAwait(false));
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(),
                    () => { }, () => { }, _ => { }, () => { }, () => { })
                { Active = true };

                trainPathToolWindow.RefreshSnapshot();
                Assert.IsTrue(trainPathToolWindow.CaptureTrainPathSnapshot().CanContinuePath);
                Assert.IsFalse(trainPathToolWindow.CanSavePath);

                trainPathToolWindow.ContinuePath();
                trainPathToolWindow.RefreshSnapshot();
                Assert.IsFalse(trainPathToolWindow.CaptureTrainPathSnapshot().CanContinuePath);
                Assert.IsFalse(trainPathToolWindow.CanSavePath);

                Assert.IsTrue(editor.CancelPlacement());
                trainPathToolWindow.RefreshSnapshot();
                Assert.IsTrue(trainPathToolWindow.CaptureTrainPathSnapshot().CanContinuePath);
                Assert.IsFalse(trainPathToolWindow.CanSavePath);

                trainPathToolWindow.SetMetadata("Updated Name", source.Start, source.End, source.PlayerPath);
                Assert.IsTrue(trainPathToolWindow.CanSavePath);
            }
        }

        [TestMethod]
        public async Task WhenCleanPathIsLoadedInViewModeThenSnapshotAllowsReResolveWithoutStartingPlacement()
        {
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                Assert.IsTrue(await editor.InitializePathAsync(CreatePathModel(PathNodeType.Start, PathNodeType.End), CancellationToken.None).ConfigureAwait(false));
                PathModel baseline = editor.TryCaptureCurrentPathModel();
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);

                bridge.RefreshSnapshot();
                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();

                Assert.IsTrue(editor.CanSnapToTrack);
                Assert.IsTrue(snapshot.CanSnapToTrack);
                Assert.AreSame(baseline, editor.TryCaptureCurrentPathModel());
                Assert.AreEqual((false, false, false, false, false), (editor.EditMode, editor.IsPlacementActive, editor.HasUnsavedChanges, editor.CanUndo, editor.CanRedo));
            }
        }

        [TestMethod]
        public async Task WhenMissingStartIsRepairedThenSnapshotAllowsFinishingWithoutAnotherEdit()
        {
            PathModel source = CreatePathModel(PathNodeType.Via, PathNodeType.End);
            TestPathEditorContext context = new TestPathEditorContext(CreateInitializedTrackWorld());
            using (PathEditor editor = new PathEditor(context))
            {
                Assert.IsTrue(await editor.InitializePathAsync(source, CancellationToken.None).ConfigureAwait(false));
                Assert.IsTrue(editor.IsRepairMode);
                TrainPathToolWindow bridge = CreateCandidateBridge(() => editor);
                bridge.SetStartAnchor(source.PathNodes[0], false);
                Assert.IsFalse(editor.IsRepairMode);
                Assert.IsTrue(editor.IsBuildingRoute);
                PathModel repaired = editor.TryCaptureCurrentPathModel();
                bool canUndo = editor.CanUndo;
                bool canRedo = editor.CanRedo;
                bool dirty = editor.HasUnsavedChanges;
                bridge.RefreshSnapshot();
                Assert.IsTrue(bridge.CaptureTrainPathSnapshot().CanFinishPath);

                bridge.FinishPath();
                bridge.RefreshSnapshot();

                Assert.AreEqual((false, false, ToolboxContentMode.ViewPath, canUndo, canRedo, dirty, false),
                    (editor.IsBuildingRoute, editor.EditMode, context.ContentMode, editor.CanUndo, editor.CanRedo,
                    editor.HasUnsavedChanges, bridge.CaptureTrainPathSnapshot().CanFinishPath));
                Assert.AreSequenceEqual(repaired.PathNodes, editor.TryCaptureCurrentPathModel().PathNodes);
                Assert.IsTrue(editor.Undo());
                Assert.AreSequenceEqual(source.PathNodes, editor.TryCaptureCurrentPathModel().PathNodes);
                Assert.IsFalse(editor.CanUndo, "Finishing must not add another undo step after the start repair.");
            }
        }

        [TestMethod]
        public void WhenMetadataCommitIsUnchangedThenPathRemainsClean()
        {
            PathModel source = CreatePathModel(PathNodeType.Start, PathNodeType.End);
            using (PathEditor editor = CreatePathEditor(source))
            {
                typeof(PathEditor).GetField("unsavedChanges", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(editor, false);
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { });

                trainPathToolWindow.SetMetadata(source.Name, source.Start, source.End, source.PlayerPath);

                Assert.IsFalse(editor.HasUnsavedChanges);
            }
        }

        [TestMethod]
        public void WhenSnapshotContainsExistingMetadataThenEditableFieldsArePopulated()
        {
            PathModel source = CreatePathModel(PathNodeType.Start, PathNodeType.End) with
            {
                Name = "Existing Path",
                Start = "Depot",
                End = "Terminal",
                PlayerPath = true,
            };

            using (PathEditor editor = CreatePathEditor(source))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { })
                { Active = true };

                trainPathToolWindow.RefreshSnapshot();
                TrainPathSnapshot snapshot = trainPathToolWindow.CaptureTrainPathSnapshot();

                Assert.AreEqual("Existing Path", snapshot.PathName);
                Assert.AreEqual("Depot", snapshot.PathStart);
                Assert.AreEqual("Terminal", snapshot.PathEnd);
                Assert.IsTrue(snapshot.PlayerPath);
            }
        }

        [TestMethod]
        public void WhenActiveWithNoEditorRefreshSnapshotThenSnapshotStaysEmpty()
        {
            TrainPathToolWindow trainPathToolWindow = CreateTrainPathToolWindow(_ => { });
            trainPathToolWindow.Active = true;

            trainPathToolWindow.RefreshSnapshot();

            Assert.AreEqual(TrainPathSnapshot.Empty, trainPathToolWindow.CaptureTrainPathSnapshot());
        }

        [TestMethod]
        public void WhenActiveWithNoEditorButPathsUpdatedThenSnapshotSurfacesPathsWithValidationState()
        {
            // Regression: after loading a route or running "Validate All" no path is being edited, yet the
            // available-paths list and its validation markers must still be published.
            TrainPathToolWindow trainPathToolWindow = CreateTrainPathToolWindow(_ => { });
            trainPathToolWindow.Active = true;
            ImmutableArray<PathModelHeader> paths = ImmutableArray.Create(
                new PathModelHeader { Id = "p1", Name = "Alpha", ValidationState = PathValidationState.Valid },
                new PathModelHeader { Id = "p2", Name = "Beta", ValidationState = PathValidationState.Invalid });
            trainPathToolWindow.UpdatePaths(paths);

            trainPathToolWindow.RefreshSnapshot();

            TrainPathSnapshot snapshot = trainPathToolWindow.CaptureTrainPathSnapshot();
            Assert.HasCount(2, snapshot.Paths);
            Assert.AreEqual(PathValidationState.Valid, snapshot.Paths[0].ValidationState);
            Assert.AreEqual(PathValidationState.Invalid, snapshot.Paths[1].ValidationState);
        }

        [TestMethod]
        public void WhenPathsInvalidatedThenSnapshotClearsPreviousPaths()
        {
            TrainPathToolWindow trainPathToolWindow = CreateTrainPathToolWindow(action => action());
            trainPathToolWindow.Active = true;
            trainPathToolWindow.UpdatePaths(ImmutableArray.Create(new PathModelHeader { Id = "old", Name = "Old Path" }));
            trainPathToolWindow.RefreshSnapshot();

            trainPathToolWindow.InvalidatePaths();
            trainPathToolWindow.RefreshSnapshot();

            Assert.IsTrue(trainPathToolWindow.CaptureTrainPathSnapshot().Paths.IsEmpty);
        }

        [TestMethod]
        public void WhenPathListRefreshContainsTransientPathThenUnsavedModelIsPreserved()
        {
            TrainPathToolWindow trainPathToolWindow = CreateTrainPathToolWindow(action => action());
            Dictionary<string, PathModel> transientPaths = (Dictionary<string, PathModel>)typeof(TrainPathToolWindow)
                .GetField("transientPaths", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(trainPathToolWindow);
            PathModel transientPath = new PathModel { Id = "edited", Name = "Unsaved Name" };
            transientPaths.Add(transientPath.Id, transientPath);

            trainPathToolWindow.UpdatePaths(ImmutableArray.Create(new PathModelHeader { Id = transientPath.Id, Name = "Persisted Name" }));

            Assert.AreSame(transientPath, transientPaths[transientPath.Id]);
        }

        [TestMethod]
        public void WhenCurrentPathIsNotSavedThenBuildPathRowsAddsVirtualCurrentPathFirst()
        {
            ImmutableArray<PathModelHeader> savedPaths = ImmutableArray.Create(new PathModelHeader { Id = "saved", Name = "Saved Path", ValidationState = PathValidationState.Valid });
            PathModel currentPath = new PathModel
            {
                Id = "<New Path>",
                Name = "<New Path>",
                ValidationState = PathValidationState.NotValidated,
            };

            ImmutableArray<TrainPathListRow> rows = TrainPathToolWindow.BuildPathRows(savedPaths, currentPath);

            Assert.HasCount(2, rows);
            Assert.AreEqual("<New Path>", rows[0].Id);
            Assert.AreEqual(PathValidationState.NotValidated, rows[0].ValidationState);
            Assert.AreEqual("saved", rows[1].Id);
        }

        [TestMethod]
        public void WhenCurrentPathIsSavedThenBuildPathRowsDoesNotDuplicateIt()
        {
            ImmutableArray<PathModelHeader> savedPaths = ImmutableArray.Create(new PathModelHeader { Id = "path-1", Name = "Saved Path", ValidationState = PathValidationState.Valid });
            PathModel currentPath = new PathModel
            {
                Id = "path-1",
                Name = "Saved Path",
                ValidationState = PathValidationState.Valid,
            };

            ImmutableArray<TrainPathListRow> rows = TrainPathToolWindow.BuildPathRows(savedPaths, currentPath);

            Assert.HasCount(1, rows);
            Assert.AreEqual("path-1", rows[0].Id);
        }

        [TestMethod]
        public void WhenCurrentPathOverridesSavedPathThenBuildPathRowsUsesCurrentValidationState()
        {
            ImmutableArray<PathModelHeader> savedPaths = ImmutableArray.Create(new PathModelHeader { Id = "path-1", Name = "Saved Path", ValidationState = PathValidationState.Invalid });
            PathModel currentPath = new PathModel
            {
                Id = "path-1",
                Name = "Saved Path",
                ValidationState = PathValidationState.Valid,
            };

            ImmutableArray<TrainPathListRow> rows = TrainPathToolWindow.BuildPathRows(savedPaths, currentPath);

            Assert.HasCount(1, rows);
            Assert.AreEqual(PathValidationState.Valid, rows[0].ValidationState);
        }

        [TestMethod]
        public void WhenTransientPathExistsThenBuildPathRowsIncludesItBeforeSavedPaths()
        {
            ImmutableArray<PathModelHeader> savedPaths = ImmutableArray.Create(new PathModelHeader { Id = "saved", Name = "Saved Path", ValidationState = PathValidationState.Valid });
            ImmutableArray<PathModel> transientPaths = ImmutableArray.Create(new PathModel
            {
                Id = "edited",
                Name = "Edited Path",
                ValidationState = PathValidationState.NotValidated,
            });

            ImmutableArray<TrainPathListRow> rows = TrainPathToolWindow.BuildPathRows(savedPaths, transientPaths, null);

            Assert.HasCount(2, rows);
            Assert.AreEqual("edited", rows[0].Id);
            Assert.AreEqual("saved", rows[1].Id);
        }

        [TestMethod]
        public void WhenTransientPathExistsThenHasUnsavedPathChangesIsTrue()
        {
            TrainPathToolWindow trainPathToolWindow = CreateTrainPathToolWindow(action => action());
            Dictionary<string, PathModel> transientPaths = (Dictionary<string, PathModel>)typeof(TrainPathToolWindow)
                .GetField("transientPaths", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(trainPathToolWindow);
            transientPaths.Add("edited", new PathModel { Id = "edited", Name = "Edited Path" });

            Assert.IsTrue(trainPathToolWindow.HasUnsavedPathChanges);
        }

        [TestMethod]
        public void WhenTransientNewPathIsSavedThenSourceAndTargetAreNoLongerUnsaved()
        {
            PathModel savedModel = CreatePathModel(PathNodeType.Start, PathNodeType.End) with { Id = "saved-path" };
            using (PathEditor editor = CreatePathEditor(savedModel))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { });
                Dictionary<string, PathModel> transientPaths = (Dictionary<string, PathModel>)typeof(TrainPathToolWindow)
                    .GetField("transientPaths", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(trainPathToolWindow);
                transientPaths.Add(PathEditor.NewPathId, new PathModel { Id = PathEditor.NewPathId, Name = "New Path" });
                transientPaths.Add("saved-path", savedModel);

                bool completed = trainPathToolWindow.CompleteSavedPath(PathEditor.NewPathId, "saved-path",
                    editor.TryCaptureCurrentPathModel(), "Path saved.");

                Assert.IsTrue(completed);
                Assert.IsEmpty(transientPaths);
            }
        }

        [TestMethod]
        public void WhenNoEditorOrTransientPathThenHasUnsavedPathChangesIsFalse()
        {
            TrainPathToolWindow trainPathToolWindow = CreateTrainPathToolWindow(action => action());

            Assert.IsFalse(trainPathToolWindow.HasUnsavedPathChanges);
        }

        [TestMethod]
        public void WhenTransientPathMatchesSavedPathThenBuildPathRowsDoesNotDuplicateIt()
        {
            ImmutableArray<PathModelHeader> savedPaths = ImmutableArray.Create(new PathModelHeader { Id = "path-1", Name = "Saved Path", ValidationState = PathValidationState.Valid });
            ImmutableArray<PathModel> transientPaths = ImmutableArray.Create(new PathModel
            {
                Id = "path-1",
                Name = "Edited Path",
                ValidationState = PathValidationState.Invalid,
            });

            ImmutableArray<TrainPathListRow> rows = TrainPathToolWindow.BuildPathRows(savedPaths, transientPaths, null);

            Assert.HasCount(1, rows);
            Assert.AreEqual("path-1", rows[0].Id);
            Assert.AreEqual(PathValidationState.Invalid, rows[0].ValidationState);
        }

        [TestMethod]
        public void WhenPathIsTransientThenBuildPathRowsMarksItAsUnsaved()
        {
            ImmutableArray<PathModelHeader> savedPaths = ImmutableArray.Create(new PathModelHeader { Id = "path-1", Name = "Saved Path", ValidationState = PathValidationState.Valid });
            ImmutableArray<PathModel> transientPaths = ImmutableArray.Create(new PathModel { Id = "path-1", Name = "Saved Path" });

            ImmutableArray<TrainPathListRow> rows = TrainPathToolWindow.BuildPathRows(savedPaths, transientPaths, null, false);

            Assert.IsTrue(rows[0].HasUnsavedChanges);
        }

        [TestMethod]
        public void WhenPathIsSavedAndUnchangedThenBuildPathRowsDoesNotMarkItAsUnsaved()
        {
            ImmutableArray<PathModelHeader> savedPaths = ImmutableArray.Create(new PathModelHeader { Id = "path-1", Name = "Saved Path", ValidationState = PathValidationState.Valid });

            ImmutableArray<TrainPathListRow> rows = TrainPathToolWindow.BuildPathRows(savedPaths, ImmutableArray<PathModel>.Empty, null, false);

            Assert.IsFalse(rows[0].HasUnsavedChanges);
        }

        [TestMethod]
        public void WhenCurrentPathHasPendingEditsThenBuildPathRowsMarksOnlyThatPathAsUnsaved()
        {
            ImmutableArray<PathModelHeader> savedPaths = ImmutableArray.Create(
                new PathModelHeader { Id = "path-1", Name = "Edited Path", ValidationState = PathValidationState.Valid },
                new PathModelHeader { Id = "path-2", Name = "Other Path", ValidationState = PathValidationState.Valid });
            PathModel currentPath = new PathModel { Id = "path-1", Name = "Edited Path", ValidationState = PathValidationState.Valid };

            ImmutableArray<TrainPathListRow> rows = TrainPathToolWindow.BuildPathRows(savedPaths, ImmutableArray<PathModel>.Empty, currentPath, true);

            Assert.IsTrue(rows.Single(row => row.Id == "path-1").HasUnsavedChanges);
            Assert.IsFalse(rows.Single(row => row.Id == "path-2").HasUnsavedChanges);
        }

        [TestMethod]
        public void WhenCurrentPathWasNeverSavedThenBuildPathRowsMarksItAsUnsaved()
        {
            PathModel currentPath = new PathModel { Id = "new-path", Name = "New Path" };

            ImmutableArray<TrainPathListRow> rows = TrainPathToolWindow.BuildPathRows(ImmutableArray<PathModelHeader>.Empty, currentPath);

            Assert.IsTrue(rows[0].HasUnsavedChanges);
        }

        [TestMethod]
        public void WhenStartNewPathPlacementSucceedsThenActualGuidanceIsPublished()
        {
            PathEditor editor = null;
            TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () =>
            {
                editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld()));
                editor.InitializeNewPath();
            }, () => { }, _ => { }, () => { }, () => { })
            {
                Active = true,
            };

            try
            {
                trainPathToolWindow.StartNewPathPlacement();
                trainPathToolWindow.RefreshSnapshot();

                Assert.AreEqual("Select a valid track location for the start anchor.", trainPathToolWindow.CaptureTrainPathSnapshot().CommandResultMessage);
            }
            finally
            {
                editor?.Dispose();
            }
        }

        [TestMethod]
        public void WhenStartNewPathPlacementHasNoEditorThenActualWarningIsPublished()
        {
            TrainPathToolWindow trainPathToolWindow = CreateTrainPathToolWindow(action => action());
            trainPathToolWindow.Active = true;

            trainPathToolWindow.StartNewPathPlacement();
            trainPathToolWindow.RefreshSnapshot();

            TrainPathSnapshot snapshot = trainPathToolWindow.CaptureTrainPathSnapshot();
            Assert.AreEqual("Cannot start a new path because no path editor is active.", snapshot.CommandResultMessage);
            Assert.IsTrue(snapshot.CommandResultIsWarning);
        }

        [TestMethod]
        public void WhenNewPathIsActiveThenCancelNewPathUnloadsIt()
        {
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                editor.InitializeNewPath();
                int unloadActions = 0;
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => unloadActions++, () => { })
                {
                    Active = true,
                };

                trainPathToolWindow.CancelNewPath();
                trainPathToolWindow.RefreshSnapshot();

                Assert.AreEqual(1, unloadActions);
                Assert.AreEqual("New path canceled.", trainPathToolWindow.CaptureTrainPathSnapshot().CommandResultMessage);
            }
        }

        [TestMethod]
        public void WhenSavedPathIsActiveThenCancelNewPathDoesNotUnloadIt()
        {
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                int unloadActions = 0;
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => unloadActions++, () => { })
                {
                    Active = true,
                };

                trainPathToolWindow.CancelNewPath();
                trainPathToolWindow.RefreshSnapshot();

                Assert.AreEqual(0, unloadActions);
                Assert.AreEqual("No unsaved new path is active.", trainPathToolWindow.CaptureTrainPathSnapshot().CommandResultMessage);
            }
        }

        [TestMethod]
        public void WhenSelectPathThenLoadPathActionIsCalled()
        {
            PathModelHeader loadedPath = null;
            TrainPathToolWindow trainPathToolWindow = CreateTrainPathToolWindow(action => action(), () => { }, () => { }, path => loadedPath = path, () => { });
            trainPathToolWindow.UpdatePaths(ImmutableArray.Create(new PathModelHeader { Id = "path-1", Name = "First Path" }));

            trainPathToolWindow.SelectPath("path-1");

            Assert.IsNotNull(loadedPath);
            Assert.AreEqual("path-1", loadedPath.Id);
        }

        [TestMethod]
        public void WhenSelectPathIsTransientThenUnsavedModelIsLoaded()
        {
            PathModel source = CreatePathModel(PathNodeType.Start, PathNodeType.End) with { Id = "edited", Name = "Edited Path" };
            using (PathEditor editor = CreatePathEditor(source))
            {
                _ = editor.SetMetadataCommand("Unsaved Name", source.Start, source.End, source.PlayerPath);
                PathModelHeader loadedPath = null;
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, path => loadedPath = path, () => { }, () => { });
                trainPathToolWindow.UpdatePaths(ImmutableArray.Create(new PathModelHeader { Id = "saved", Name = "Saved Path" }));

                trainPathToolWindow.SelectPath("saved");
                trainPathToolWindow.SelectPath("edited");

                Assert.AreEqual("edited", loadedPath.Id);
                Assert.AreEqual("Unsaved Name", loadedPath.Name);
            }
        }

        [TestMethod]
        public void WhenSelectedPathIsNoLongerAvailableThenWarningIsPublished()
        {
            PathModelHeader loadedPath = null;
            TrainPathToolWindow trainPathToolWindow = CreateTrainPathToolWindow(action => action(), () => { }, () => { }, path => loadedPath = path, () => { });
            trainPathToolWindow.Active = true;

            trainPathToolWindow.SelectPath("missing-path");
            trainPathToolWindow.RefreshSnapshot();

            TrainPathSnapshot snapshot = trainPathToolWindow.CaptureTrainPathSnapshot();
            Assert.IsNull(loadedPath);
            Assert.AreEqual("Path 'missing-path' is no longer available.", snapshot.CommandResultMessage);
            Assert.IsTrue(snapshot.CommandResultIsWarning);
            Assert.AreEqual(1, snapshot.CommandResultVersion);
        }

        [TestMethod]
        public void WhenEditorCommandSucceedsThenSnapshotPublishesActualResult()
        {
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                editor.InitializeNewPath();
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { })
                {
                    Active = true,
                };

                trainPathToolWindow.BeginStartAnchorPlacement();
                trainPathToolWindow.RefreshSnapshot();

                Assert.AreEqual("Select a valid track location for the start anchor.", trainPathToolWindow.CaptureTrainPathSnapshot().CommandResultMessage);
            }
        }

        [TestMethod]
        public void WhenEditorCommandFailsThenSnapshotPublishesActualWarning()
        {
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                editor.InitializeNewPath();
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { })
                {
                    Active = true,
                };

                trainPathToolWindow.BeginEndAnchorPlacement();
                trainPathToolWindow.RefreshSnapshot();

                TrainPathSnapshot snapshot = trainPathToolWindow.CaptureTrainPathSnapshot();
                Assert.AreEqual("Set a start anchor before placing the end anchor.", snapshot.CommandResultMessage);
                Assert.IsTrue(snapshot.CommandResultIsWarning);
            }
        }

        [TestMethod]
        public void WhenSelectPathClearedThenUnloadPathActionIsCalled()
        {
            int unloads = 0;
            TrainPathToolWindow trainPathToolWindow = CreateTrainPathToolWindow(action => action(), () => { }, () => { }, _ => { }, () => unloads++);

            trainPathToolWindow.SelectPath(null);

            Assert.AreEqual(1, unloads);
        }

        [TestMethod]
        public void WhenCreatePathThenCreateActionIsMarshaled()
        {
            int invocations = 0;
            int createActions = 0;
            TrainPathToolWindow trainPathToolWindow = CreateTrainPathToolWindow(action => { invocations++; action(); }, () => createActions++, () => { });

            trainPathToolWindow.CreatePath();

            Assert.AreEqual(1, invocations);
            Assert.AreEqual(1, createActions);
        }

        [TestMethod]
        public void WhenSavePathThenSaveActionIsMarshaled()
        {
            int invocations = 0;
            int saveActions = 0;
            using (PathEditor editor = CreatePathEditor(CreatePathModel(PathNodeType.Start, PathNodeType.End)))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null,
                    action => { invocations++; action(); }, () => { }, () => saveActions++, _ => { }, () => { }, () => { });

                trainPathToolWindow.SavePath();
            }

            Assert.AreEqual(1, invocations);
            Assert.AreEqual(1, saveActions);
        }

        [TestMethod]
        public void WhenSaveValidationIsBlockedThenSaveActionIsNotInvokedAndDiagnosticIsExposed()
        {
            int saveActions = 0;
            PathModel invalidPath = CreatePathModel(PathNodeType.Start | PathNodeType.Junction, PathNodeType.Via, PathNodeType.End);
            using (PathEditor editor = CreatePathEditor(invalidPath))
            {
                _ = editor.SetWaitPointCommand(1, 10);
                _ = editor.Undo();
                typeof(PathEditor).GetField("unsavedChanges", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(editor, false);
                PathModel committedModel = editor.TryCaptureCurrentPathModel();
                bool canUndo = editor.CanUndo;
                bool canRedo = editor.CanRedo;
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null,
                    action => action(), () => { }, () => saveActions++, _ => { }, () => { }, () => { })
                {
                    Active = true,
                };

                trainPathToolWindow.SavePath();
                trainPathToolWindow.RefreshSnapshot();

                TrainPathSnapshot snapshot = trainPathToolWindow.CaptureTrainPathSnapshot();
                Assert.AreEqual(0, saveActions);
                Assert.IsFalse(string.IsNullOrWhiteSpace(snapshot.BlockedSaveMessage));
                Assert.AreEqual(PathRouteDiagnosticCode.NoJunctionNode, snapshot.BlockedSaveDiagnostic?.Code);
                Assert.AreSame(committedModel, editor.TryCaptureCurrentPathModel());
                Assert.IsFalse(editor.HasUnsavedChanges);
                Assert.AreEqual(canUndo, editor.CanUndo);
                Assert.AreEqual(canRedo, editor.CanRedo);
            }
        }

        [TestMethod]
        public void WhenPostDialogSaveIsBlockedThenFeedbackIsPublishedForTheCurrentEditorModel()
        {
            PathModel invalidPath = CreatePathModel(PathNodeType.Start | PathNodeType.Junction, PathNodeType.Via, PathNodeType.End);
            using (PathEditor editor = CreatePathEditor(invalidPath))
            {
                PathModel saveModel = new PathModel(invalidPath) { Name = "Updated Path Name" };
                PathPersistenceValidationResult validation = PathPersistenceValidationPolicy.ValidateForPersistence(saveModel, CreateInitializedTrackWorld());
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { })
                {
                    Active = true,
                };

                trainPathToolWindow.ReportBlockedSave(validation, editor.TryCaptureCurrentPathModel());
                trainPathToolWindow.RefreshSnapshot();

                Assert.IsFalse(string.IsNullOrWhiteSpace(trainPathToolWindow.CaptureTrainPathSnapshot().BlockedSaveMessage));
            }
        }

        [TestMethod]
        public void WhenBlockedSaveSourceIsStaleThenFeedbackIsNotPublished()
        {
            PathModel invalidPath = CreatePathModel(PathNodeType.Start | PathNodeType.Junction, PathNodeType.Via, PathNodeType.End);
            using (PathEditor editor = CreatePathEditor(invalidPath))
            {
                PathModel staleSource = editor.TryCaptureCurrentPathModel();
                PathPersistenceValidationResult validation = PathPersistenceValidationPolicy.ValidateForPersistence(staleSource, CreateInitializedTrackWorld());
                _ = editor.SetMetadataCommand("Newer Edit", staleSource.Start, staleSource.End, staleSource.PlayerPath);
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { })
                {
                    Active = true,
                };

                bool published = trainPathToolWindow.ReportBlockedSave(validation, staleSource);
                trainPathToolWindow.RefreshSnapshot();

                Assert.IsFalse(published);
                Assert.IsNull(trainPathToolWindow.CaptureTrainPathSnapshot().BlockedSaveMessage);
            }
        }

        [TestMethod]
        public void WhenSaveFailureIsReportedRepeatedlyThenEachWarningIsPublished()
        {
            using (PathEditor editor = CreatePathEditor(CreatePathModel(PathNodeType.Start, PathNodeType.End)))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { })
                {
                    Active = true,
                };
                trainPathToolWindow.RefreshSnapshot();
                int initialVersion = trainPathToolWindow.CaptureTrainPathSnapshot().CommandResultVersion;
                PathModel sourceModel = editor.TryCaptureCurrentPathModel();

                trainPathToolWindow.ReportSaveFailure("The path could not be saved. Your changes are still available; try saving again.", sourceModel);
                trainPathToolWindow.RefreshSnapshot();
                TrainPathSnapshot firstFailure = trainPathToolWindow.CaptureTrainPathSnapshot();
                trainPathToolWindow.ReportSaveFailure("The path could not be saved. Your changes are still available; try saving again.", sourceModel);
                trainPathToolWindow.RefreshSnapshot();
                TrainPathSnapshot secondFailure = trainPathToolWindow.CaptureTrainPathSnapshot();

                Assert.AreEqual("The path could not be saved. Your changes are still available; try saving again.", secondFailure.CommandResultMessage);
                Assert.IsTrue(secondFailure.CommandResultIsWarning);
                Assert.IsGreaterThan(initialVersion, firstFailure.CommandResultVersion);
                Assert.IsGreaterThan(firstFailure.CommandResultVersion, secondFailure.CommandResultVersion);
            }
        }

        [TestMethod]
        public void WhenSaveFailureSourceIsStaleThenWarningIsNotPublished()
        {
            using (PathEditor editor = CreatePathEditor(CreatePathModel(PathNodeType.Start, PathNodeType.End)))
            {
                PathModel staleSource = editor.TryCaptureCurrentPathModel();
                _ = editor.SetMetadataCommand("Newer Edit", staleSource.Start, staleSource.End, staleSource.PlayerPath);
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { })
                {
                    Active = true,
                };
                trainPathToolWindow.RefreshSnapshot();
                int commandVersion = trainPathToolWindow.CaptureTrainPathSnapshot().CommandResultVersion;

                bool published = trainPathToolWindow.ReportSaveFailure("Stale save failure.", staleSource);
                trainPathToolWindow.RefreshSnapshot();

                TrainPathSnapshot snapshot = trainPathToolWindow.CaptureTrainPathSnapshot();
                Assert.IsFalse(published);
                Assert.AreEqual(commandVersion, snapshot.CommandResultVersion);
                Assert.IsNull(snapshot.CommandResultMessage);
            }
        }

        [TestMethod]
        public async Task WhenValidateAllContextChangesBeforeCompletionThenOldPathsAreNotPublished()
        {
            TaskCompletionSource<ImmutableArray<PathModelHeader>> validationCompletion = new TaskCompletionSource<ImmutableArray<PathModelHeader>>(TaskCreationOptions.RunContinuationsAsynchronously);
            ITrainPathToolingContext currentContext = new TestToolingContext(() => validationCompletion.Task);
            TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => null, () => currentContext, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { })
            {
                Active = true,
            };

            Task<bool> validation = trainPathToolWindow.ValidateAllPaths();
            currentContext = new TestToolingContext(() => Task.FromResult(ImmutableArray<PathModelHeader>.Empty));
            validationCompletion.SetResult(ImmutableArray.Create(new PathModelHeader { Id = "old-route-path", Name = "Old Route Path" }));
            _ = await validation.ConfigureAwait(false);
            trainPathToolWindow.RefreshSnapshot();

            Assert.IsTrue(trainPathToolWindow.CaptureTrainPathSnapshot().Paths.IsEmpty);
        }

        [TestMethod]
        public async Task WhenValidationUsesSessionCallbackThenCompletionIncludesRefresh()
        {
            TaskCompletionSource releaseValidation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource releaseCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => throw new InvalidOperationException("Session captures context on its owner."),
                action => action(), () => { }, () => { }, _ => { }, () => { }, () => { }, async refresh =>
                {
                    await releaseValidation.Task.ConfigureAwait(false);
                    refresh(ImmutableArray.Create(new PathModelHeader { Id = "validated", Name = "Validated", ValidationState = PathValidationState.Valid }));
                    refreshed.SetResult();
                    await releaseCompletion.Task.ConfigureAwait(false);
                    return true;
                })
            { Active = true };

            Task<bool> validation = bridge.ValidateAllPaths();
            bool waitsForValidation = !validation.IsCompleted;
            releaseValidation.SetResult();
            await refreshed.Task.ConfigureAwait(false);
            bool waitsForCompletion = !validation.IsCompleted;
            releaseCompletion.SetResult();
            bool result = await validation.ConfigureAwait(false);
            bridge.RefreshSnapshot();

            Assert.AreEqual((true, true, true, "validated"),
                (waitsForValidation, waitsForCompletion, result, bridge.CaptureTrainPathSnapshot().Paths.Single().Id));
        }

        [TestMethod]
        public async Task WhenValidationAdmissionRejectsThenToolWindowDoesNotReadContextOrRefresh()
        {
            TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => throw new InvalidOperationException("No context access after stop."),
                _ => Assert.Fail("Rejected validation must not dispatch refresh."), () => { }, () => { }, _ => { }, () => { }, () => { },
                _ => Task.FromException<bool>(new ObjectDisposedException("session")));

            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(bridge.ValidateAllPaths).ConfigureAwait(false);
        }

        [TestMethod]
        public void WhenSaveSucceedsAfterFailureThenSuccessFeedbackReplacesTheWarning()
        {
            using (PathEditor editor = CreatePathEditor(CreatePathModel(PathNodeType.Start, PathNodeType.End)))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { })
                {
                    Active = true,
                };
                trainPathToolWindow.ReportSaveFailure("The path could not be saved.", editor.TryCaptureCurrentPathModel());
                trainPathToolWindow.CompleteSavedPath(editor.PathId, editor.PathId, editor.TryCaptureCurrentPathModel(), "Path saved.");
                trainPathToolWindow.RefreshSnapshot();

                TrainPathSnapshot snapshot = trainPathToolWindow.CaptureTrainPathSnapshot();
                Assert.AreEqual("Path saved.", snapshot.CommandResultMessage);
                Assert.IsFalse(snapshot.CommandResultIsWarning);
            }
        }

        [TestMethod]
        public void WhenSavedModelIsNoLongerCurrentThenCompletionDoesNotPublishOrRemoveTransientState()
        {
            PathModel currentModel = CreatePathModel(PathNodeType.Start, PathNodeType.End) with { Id = "current-path" };
            PathModel staleSavedModel = currentModel with { Name = "Stale Saved Path" };
            using (PathEditor editor = CreatePathEditor(currentModel))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null,
                    action => action(), () => { }, () => { }, _ => { }, () => { }, () => { })
                {
                    Active = true,
                };
                Dictionary<string, PathModel> transientPaths = (Dictionary<string, PathModel>)typeof(TrainPathToolWindow)
                    .GetField("transientPaths", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(trainPathToolWindow);
                transientPaths.Add(currentModel.Id, currentModel);
                trainPathToolWindow.RefreshSnapshot();
                int commandVersion = trainPathToolWindow.CaptureTrainPathSnapshot().CommandResultVersion;

                bool completed = trainPathToolWindow.CompleteSavedPath(currentModel.Id, currentModel.Id,
                    staleSavedModel, "Path saved.");
                trainPathToolWindow.RefreshSnapshot();

                Assert.IsFalse(completed);
                Assert.IsTrue(trainPathToolWindow.HasUnsavedPathChanges);
                Assert.AreEqual(commandVersion, trainPathToolWindow.CaptureTrainPathSnapshot().CommandResultVersion);
            }
        }

        [TestMethod]
        public void WhenHighlightNodeInvokedWithNullEditorThenMarshaledActionIsSafeNoOp()
        {
            TrainPathToolWindow trainPathToolWindow = CreateTrainPathToolWindow(action => action());

            trainPathToolWindow.HighlightNode(0);

            Assert.AreEqual(TrainPathSnapshot.Empty, trainPathToolWindow.CaptureTrainPathSnapshot());
        }

        [TestMethod]
        public void WhenInactiveRefreshSnapshotThenPathEditorIsNotQueried()
        {
            int editorQueries = 0;
            TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => { editorQueries++; return null; }, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { })
            {
                Active = false,
            };

            trainPathToolWindow.RefreshSnapshot();

            Assert.AreEqual(0, editorQueries);
        }

        [TestMethod]
        public void WhenResolverHasNoDiagnosticsThenDiagnosticRowsAreEmpty()
        {
            PathRouteResolution resolution = new PathRouteResolution(null, ImmutableArray<PathRouteDiagnostic>.Empty);

            ImmutableArray<TrainPathDiagnosticRow> rows = TrainPathToolWindow.BuildResolverDiagnostics(resolution);

            Assert.IsTrue(rows.IsEmpty);
        }

        [TestMethod]
        public void WhenEventDiagnosticIsPresentedThenDefaultCatalogRetainsItsTextAndAuthoredTarget()
        {
            PathRouteDiagnostic diagnostic = PathSimulatorEventCompatibility.ValidateNode(PathNodeType.Wait, 30, 7, false, true, false);
            PathRouteResolution resolution = new PathRouteResolution(null, ImmutableArray.Create(diagnostic));

            TrainPathDiagnosticRow row = TrainPathToolWindow.BuildResolverDiagnostics(resolution).Single();

            Assert.AreEqual((diagnostic.Message, diagnostic.SuggestedAction, diagnostic.NodeIndex), (row.Message, row.SuggestedAction, row.NodeIndex));
        }

        [TestMethod]
        public void WhenEventDiagnosticHasNoAuthoredTargetThenPresentationDoesNotInventAnIndex()
        {
            PathRouteDiagnostic diagnostic = PathSimulatorEventCompatibility.ValidateNode(
                PathNodeType.Wait, 30, 7, false, true, false) with
            { NodeIndex = -1 };
            PathRouteResolution resolution = new PathRouteResolution(null, ImmutableArray.Create(diagnostic));

            TrainPathDiagnosticRow row = TrainPathToolWindow.BuildResolverDiagnostics(resolution).Single();

            Assert.AreEqual((diagnostic.Message, diagnostic.SuggestedAction, -1), (row.Message, row.SuggestedAction, row.NodeIndex));
        }

        [TestMethod]
        public void WhenResolverHasNodeDiagnosticThenDiagnosticRowPreservesNodeTargetAndAction()
        {
            PathRouteDiagnostic diagnostic = new PathRouteDiagnostic(PathRouteDiagnosticSeverity.Warning, PathRouteDiagnosticCode.MissingEndNode,
                "Path has no end node.", 2, "Add or mark an end node.");
            PathRouteResolution resolution = new PathRouteResolution(null, ImmutableArray.Create(diagnostic));

            ImmutableArray<TrainPathDiagnosticRow> rows = TrainPathToolWindow.BuildResolverDiagnostics(resolution);

            Assert.HasCount(1, rows);
            Assert.AreEqual(PathRouteDiagnosticSeverity.Warning, rows[0].Severity);
            Assert.AreEqual(PathRouteDiagnosticCode.MissingEndNode, rows[0].Code);
            Assert.AreEqual("Path has no end node.", rows[0].Message);
            Assert.AreEqual(2, rows[0].NodeIndex);
            Assert.AreEqual("Add or mark an end node.", rows[0].SuggestedAction);
            Assert.IsTrue(rows[0].HasNodeTarget);
            Assert.IsFalse(rows[0].HasSpanTarget);
        }

        [TestMethod]
        public void WhenResolverHasSpanDiagnosticThenDiagnosticRowPreservesSpanTarget()
        {
            PathRouteDiagnostic diagnostic = new PathRouteDiagnostic(PathRouteDiagnosticSeverity.Warning, PathRouteDiagnosticCode.AmbiguousRoute,
                "Nodes 1-4 have equal-cost routes.", 1, 4, "Choose a route candidate.");
            PathRouteResolution resolution = new PathRouteResolution(null, ImmutableArray.Create(diagnostic));

            ImmutableArray<TrainPathDiagnosticRow> rows = TrainPathToolWindow.BuildResolverDiagnostics(resolution);

            Assert.HasCount(1, rows);
            Assert.AreEqual(1, rows[0].FromNodeIndex);
            Assert.AreEqual(4, rows[0].ToNodeIndex);
            Assert.IsFalse(rows[0].HasNodeTarget);
            Assert.IsTrue(rows[0].HasSpanTarget);
            Assert.IsFalse(rows[0].CanRepair);
        }

        [TestMethod]
        public void WhenPathHasNodeFeaturesThenEditorStateMetadataSummarizesThem()
        {
            TestTrainPath trainPath = new TestTrainPath(new PathModel
            {
                Id = "test-path",
                Name = "Test Path",
            });
            trainPath.PathPoints.Add(new TestTrainPathPoint(PathNodeType.Start) { NextSidingNode = 1 });
            trainPath.PathPoints.Add(new TestTrainPathPoint(PathNodeType.Wait | PathNodeType.Reversal) { WaitInfo = PathWaitOperationCodec.FromMstsWaitTime(30) });
            trainPath.PathPoints.Add(new TestTrainPathPoint(PathNodeType.End) { ValidationResult = PathNodeInvalidReasons.NotOnTrack });

            ImmutableArray<ToolWindowRow> rows = TrainPathToolWindow.BuildEditorStateMetadata(trainPath);

            Assert.AreEqual("3", rows.Single(row => row.Name == "Node Count").Value);
            Assert.AreEqual("Yes", rows.Single(row => row.Name == "Has End").Value);
            Assert.AreEqual("Yes", rows.Single(row => row.Name == "Has Broken Nodes").Value);
            Assert.AreEqual("Yes", rows.Single(row => row.Name == "Has Passing Paths").Value);
            Assert.AreEqual("Yes", rows.Single(row => row.Name == "Has Wait Nodes").Value);
            Assert.AreEqual("Yes", rows.Single(row => row.Name == "Has Reversal Nodes").Value);
        }

        [TestMethod]
        public void WhenEditorHistoryAvailabilityChangesThenHistoryMetadataReflectsState()
        {
            ImmutableArray<ToolWindowRow> rows = TrainPathToolWindow.BuildEditorHistoryMetadata(true, false);

            Assert.AreEqual("Yes", rows.Single(row => row.Name == "Can Undo").Value);
            Assert.AreEqual("No", rows.Single(row => row.Name == "Can Redo").Value);
        }

        [TestMethod]
        public void WhenGeneratedPreviewIsActiveThenSnapshotRowsUseAuthoredNodeIndices()
        {
            PathModel authoredPath = CreatePathModel(PathNodeType.Start, PathNodeType.End);
            PathModel previewPath = CreatePathModel(PathNodeType.Start, PathNodeType.Via, PathNodeType.End);
            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                editor.InitializeNewPath();
                typeof(PathEditor).GetMethod("RestoreSnapshot", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(editor, new object[] { authoredPath });
                typeof(PathEditor).GetMethod("SetPreviewPath", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(editor, new object[] { previewPath });
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { })
                {
                    Active = true,
                };

                trainPathToolWindow.RefreshSnapshot();

                TrainPathSnapshot snapshot = trainPathToolWindow.CaptureTrainPathSnapshot();
                Assert.HasCount(authoredPath.PathNodes.Length, snapshot.Nodes);
                Assert.AreEqual(authoredPath.PathNodes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), snapshot.Metadata.Single(row => row.Name == "Node Count").Value);
            }
        }

        [TestMethod]
        [DataRow("empty")]
        [DataRow("default")]
        [DataRow("serialized-default")]
        [DataRow("header-only")]
        public async Task WhenEmptyPathIsLoadedThenSnapshotShowsRepairModeAndEmptyPathDiagnostic(string sourceKind)
        {
            PathModel source = new PathModel { Id = "empty", Name = "Empty", PathNodes = sourceKind == "empty" ? ImmutableArray<PathNode>.Empty : default };
            if (sourceKind == "serialized-default")
                source = MemoryPackSerializer.Deserialize<PathModel>(MemoryPackSerializer.Serialize(source));
            else if (sourceKind == "header-only")
                source = MemoryPackSerializer.Deserialize<PathModel>(MemoryPackSerializer.Serialize(new PathModelHeader { Id = source.Id, Name = source.Name }));

            using (PathEditor editor = new PathEditor(new TestPathEditorContext(CreateInitializedTrackWorld())))
            {
                Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(false));
                Assert.AreEqual(sourceKind != "empty", source.PathNodes.IsDefault);
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { })
                {
                    Active = true,
                };

                trainPathToolWindow.RefreshSnapshot();

                TrainPathSnapshot snapshot = trainPathToolWindow.CaptureTrainPathSnapshot();
                Assert.IsTrue(snapshot.IsRepairMode);
                Assert.IsTrue(snapshot.Nodes.IsEmpty);
                Assert.AreEqual("0", snapshot.Metadata.Single(row => row.Name == "Authored Node Count").Value);
                Assert.IsTrue(snapshot.Diagnostics.Any(row => row.Code == PathRouteDiagnosticCode.EmptyPath));
                Assert.IsTrue(snapshot.CanPlaceStartAnchor);
                Assert.IsFalse(snapshot.CanPlaceEndAnchor);
                Assert.IsFalse(snapshot.CanSavePath);

                trainPathToolWindow.RefreshSnapshot();
                Assert.AreSame(snapshot, trainPathToolWindow.CaptureTrainPathSnapshot());
            }
        }

        [TestMethod]
        public void WhenFatalPathIsLoadedThenSnapshotShowsRepairModeRawNodesAndDiagnostics()
        {
            PathModel fatalPath = CreatePathModel(PathNodeType.Start);
            using (PathEditor editor = CreatePathEditor(fatalPath))
            {
                TrainPathToolWindow trainPathToolWindow = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { })
                {
                    Active = true,
                };

                trainPathToolWindow.HighlightNode(0);
                trainPathToolWindow.RefreshSnapshot();

                TrainPathSnapshot snapshot = trainPathToolWindow.CaptureTrainPathSnapshot();
                Assert.IsTrue(snapshot.IsRepairMode);
                Assert.HasCount(1, snapshot.Nodes);
                Assert.AreEqual(0, snapshot.SelectedNodeIndex);
                Assert.IsTrue(snapshot.CanMoveSelectedNode);
                Assert.AreEqual(fatalPath.PathNodes[0].NodeIndex, snapshot.Nodes[0].TrackNodeIndex);
                Assert.IsFalse(snapshot.Diagnostics.IsEmpty);
                Assert.IsTrue(snapshot.RouteCandidates.IsEmpty);
                Assert.AreEqual("Repair", snapshot.Metadata.Single(row => row.Name == "Editor Mode").Value);
                Assert.AreEqual("Not constructed", snapshot.Metadata.Single(row => row.Name == "Runtime Route").Value);

                trainPathToolWindow.RefreshSnapshot();
                Assert.AreEqual(0, trainPathToolWindow.CaptureTrainPathSnapshot().SelectedNodeIndex);
            }
        }

        [TestMethod]
        public void WhenPathPointHasDefaultConnectivityThenToPathModelThrowsInvalidOperationException()
        {
            TestTrainPath trainPath = new TestTrainPath(new PathModel
            {
                Id = "test-path",
                Name = "Test Path",
            });
            trainPath.PathPoints.Add(new TestTrainPathPoint(PathNodeType.Start));

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => trainPath.ConvertToPathModel(new PathModelHeader()));

            Assert.AreEqual("Invalid path point not on track segment", exception.Message);
        }

        private sealed record TestTrainPath : TrainPathBase
        {
            public TestTrainPath(PathModel pathModel)
                : base(pathModel, CreateInitializedTrackWorld())
            {
            }

            protected override TrackSegmentSectionBase<TrainPathSegmentBase> InitializeSection(in PointD startLocation, in PointD endLocation)
            {
                throw new System.NotSupportedException();
            }

            protected override TrackSegmentSectionBase<TrainPathSegmentBase> InitializeSection(TrackWorld trackWorld, int trackNodeIndex)
            {
                throw new System.NotSupportedException();
            }

            protected override TrackSegmentSectionBase<TrainPathSegmentBase> InitializeSection(TrackWorld trackWorld, int trackNodeIndex,
                in PointD startLocation, in PointD endLocation)
            {
                throw new System.NotSupportedException();
            }

            public override double DistanceSquared(in PointD point)
            {
                return double.NaN;
            }

            public PathModel ConvertToPathModel(PathModelHeader pathModelHeader)
            {
                return ToPathModel(pathModelHeader);
            }
        }

        private sealed record TestTrainPathPoint : TrainPathPointBase
        {
            public TestTrainPathPoint(PathNodeType nodeType)
                : base(PointD.None, nodeType)
            {
            }
        }

        private static TrainPathToolWindow CreateTrainPathToolWindow(Action<Action> invoker)
        {
            return CreateTrainPathToolWindow(invoker, () => { }, () => { });
        }

        private static TrainPathToolWindow CreateTrainPathToolWindow(Action<Action> invoker, Action createPathAction, Action savePathAction)
        {
            return CreateTrainPathToolWindow(invoker, createPathAction, savePathAction, _ => { }, () => { });
        }

        private static TrainPathToolWindow CreateTrainPathToolWindow(Action<Action> invoker, Action createPathAction, Action savePathAction,
            Action<PathModelHeader> loadPathAction, Action unloadPathAction)
        {
            return new TrainPathToolWindow(() => null, () => null, invoker, createPathAction, savePathAction, loadPathAction, unloadPathAction, () => { });
        }

        private static PathModel CreatePathModel(params PathNodeType[] nodeTypes)
        {
            ImmutableArray<PathNode>.Builder nodes = ImmutableArray.CreateBuilder<PathNode>(nodeTypes.Length);
            for (int i = 0; i < nodeTypes.Length; i++)
            {
                nodes.Add(new PathNode(new WorldLocation(new Tile(0, 0), new Vector3(i * 100, 0, 0)))
                {
                    NodeType = nodeTypes[i],
                    NodeIndex = 1,
                    NextMainNode = i == nodeTypes.Length - 1 ? -1 : i + 1,
                    NextSidingNode = -1,
                });
            }

            return new PathModel
            {
                Id = "test-path",
                Name = "Test Path",
                PathNodes = nodes.ToImmutable(),
            };
        }

        private static PathModel CreateSidingEndpointPath(TrackWorld trackWorld)
        {
            return new PathModel
            {
                Id = "siding-endpoint-path",
                Name = "Siding Endpoint Path",
                PathNodes = ImmutableArray.Create(
                    CreateAnchoredNode(trackWorld, 1, PathNodeType.Start, 1),
                    CreateAnchoredNode(trackWorld, 4, PathNodeType.End, -1)),
            };
        }

        private static PathNode CreateAnchoredNode(TrackWorld trackWorld, int trackNodeIndex, PathNodeType nodeType, int nextMainNode)
        {
            return new PathNode(trackWorld.TrackDatabase.TrackNodes[trackNodeIndex].Location)
            {
                NodeType = nodeType,
                NodeIndex = trackNodeIndex,
                NextMainNode = nextMainNode,
                NextSidingNode = -1,
            };
        }

        private static PathModel CreateSupportedPassingBranchPath()
        {
            return new PathModel
            {
                Id = "passing-path",
                Name = "Passing Path",
                PathNodes = ImmutableArray.Create(
                    CreatePathNode(0, PathNodeType.Start, 1, -1),
                    CreatePathNode(20, PathNodeType.Via, 2, 5),
                    CreatePathNode(40, PathNodeType.Via, 3, -1),
                    CreatePathNode(60, PathNodeType.Via, 4, -1),
                    CreatePathNode(100, PathNodeType.End, -1, -1),
                    CreatePathNode(50, PathNodeType.Via, -1, 6),
                    CreatePathNode(70, PathNodeType.Via, -1, 3)),
            };
        }

        private static PathNode CreatePathNode(float x, PathNodeType nodeType, int nextMainNode, int nextSidingNode)
        {
            return new PathNode(new WorldLocation(new Tile(0, 0), new Vector3(x, 0, 0)))
            {
                NodeType = nodeType,
                NodeIndex = 1,
                NextMainNode = nextMainNode,
                NextSidingNode = nextSidingNode,
            };
        }

        private static PathEditor CreatePathEditor(PathModel pathModel)
        {
            return CreatePathEditor(pathModel, CreateInitializedTrackWorld());
        }

        private static PathEditor CreatePathEditor(PathModel pathModel, TrackWorld trackWorld)
        {
            PathEditor editor = new PathEditor(new TestPathEditorContext(trackWorld));
            editor.InitializeNewPath();
            typeof(PathEditor).GetMethod("RestoreSnapshot", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(editor, new object[] { pathModel });
            return editor;
        }

        private sealed class TestToolingContext : ITrainPathToolingContext
        {
            private readonly Func<Task<ImmutableArray<PathModelHeader>>> validateAllPaths;

            public TestToolingContext(Func<Task<ImmutableArray<PathModelHeader>>> validateAllPaths)
            {
                this.validateAllPaths = validateAllPaths;
            }

            public bool UseMetricUnits => true;

            public TrackWorld TrackWorld => null;

            public Task<ImmutableArray<PathModelHeader>> GetPaths() => Task.FromResult(ImmutableArray<PathModelHeader>.Empty);

            public Task<ImmutableArray<PathModelHeader>> ValidateAllPaths() => validateAllPaths();
        }

        private sealed class TestPathEditorContext : IPathEditorContext, IPathEditorContextServicesAccessor
        {
            private readonly IPathEditorServices services;

            public IMapRenderer Renderer => null;

            public IMapViewport Viewport => null;

            public ToolboxContentMode ContentMode { get; set; }

            public PathEditorBase PathEditor { get; set; }

            public void RequestRedraw() { }

            IPathEditorServices IPathEditorContextServicesAccessor.Services => services;

            public TestPathEditorContext(TrackWorld trackWorld)
            {
                services = new PathEditorServices(trackWorld);
            }
        }

        private static TrackWorld CreateInitializedTrackWorld() => TrackWorldTestFixture.CreateSingleVectorNodeTrackWorld();
    }
}
