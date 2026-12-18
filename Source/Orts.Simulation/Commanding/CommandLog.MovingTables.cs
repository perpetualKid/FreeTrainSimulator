using System;
using System.IO;

using FreeTrainSimulator.Common;

using Microsoft.Xna.Framework;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Physics;
using Orts.Simulation.World;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private MovingTable movingTableInteraction;
        private MovingTableReplayRequest lastMovingTableEdge;
        private bool playingMovingTableInput;
        private double movingTableAnimationClock;
        private Func<MovingTable, double?, bool> tryAnimateMovingTable;

        /// <summary>Sets the viewer callback that finds and advances the exact shape, or only checks capability when the supplied time is null.</summary>
        /// <param name="animator">The viewer callback, or null to remove it.</param>
        public void SetMovingTableReplayAnimator(Func<MovingTable, double?, bool> animator) => tryAnimateMovingTable = animator;

        private bool MovingTableReplayInteractionActive => movingTableInteraction != null || IsMovingTableInMotion(Simulator.ActiveMovingTable);

        /// <summary>Prevents the viewer's live camera selection from redirecting an applied replay hold.</summary>
        public bool ReplayControlsMovingTable => playingMovingTableInput;

        /// <summary>Applies a native key edge with the viewer's normal selection and takeover behavior.</summary>
        public void HandleMovingTableInput(MovingTable table, bool pressed, bool clockwise, Action beforeChange)
        {
            ArgumentNullException.ThrowIfNull(beforeChange);
            if (table == null || (!pressed && (playingMovingTableInput || !table.ContinuousMotion)))
                return;

            beforeChange();
            if (ReplayOwnsInput)
                TakeOverReplay();
            bool wasMoving = IsMovingTableInMotion(table);
            double clockTime = Simulator.ClockTime;
            bool canCapture = !resumedFromSnapshot && (pressed ? movingTableInteraction == null && !wasMoving
                : ReferenceEquals(table, movingTableInteraction) && lastMovingTableEdge.Pressed == true)
                && CanReplayMovingTable(table);
            MovingTableReplayRequest request = canCapture ? DescribeMovingTableEdge(table, pressed, clockwise) : null;
            MovingTable previousActiveTable = Simulator.ActiveMovingTable;
            Simulator.ActiveMovingTable = table;
            if (pressed)
            {
                table.StartContinuous(clockwise);
                // A blocked stationary press does not change simulation state.
                if (!wasMoving && !IsMovingTableInMotion(table))
                {
                    Simulator.ActiveMovingTable = previousActiveTable;
                    return;
                }
            }
            else
            {
                table.ComputeTarget(clockwise);
                if (request != null)
                    request = DescribeMovingTableReleaseResult(table, request);
            }

            PrepareManualOnlyInput(nameof(HandleMovingTableInput));
            if (request?.PayloadValid() == true && (pressed ? table.ContinuousMotion : request.Seeking == false))
            {
                RecordAppliedReplayEntry(new ReplayEntry<MovingTableReplayRequest>(clockTime, request));
                TrackMovingTableEdge(table, request, false);
            }
            else
            {
                ClearMovingTableInteraction();
                MarkReplayHistoryUnavailable();
            }
        }

        private void ApplyReplayMovingTable(MovingTableReplayRequest request)
        {
            MovingTable table = null;
            if (request?.PayloadValid() == true)
            {
                foreach (MovingTable candidate in Simulator.MovingTables)
                {
                    if (candidate.UID != request.Uid || !string.Equals(candidate.WFile, request.WorldFile, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (table != null)
                        throw RejectMovingTableReplay("Moving-table replay identity is ambiguous.");
                    table = candidate;
                }
            }

            if (table == null || !CanReplayMovingTable(table))
                throw RejectMovingTableReplay("Moving-table replay requires the recorded table and a viewer able to animate it.");

            bool pressed = request.Pressed.Value;
            if (pressed ? movingTableInteraction != null || IsMovingTableInMotion(table)
                : !playingMovingTableInput || !ReferenceEquals(table, movingTableInteraction) || lastMovingTableEdge.Pressed != true || !table.ContinuousMotion)
                throw RejectMovingTableReplay("Moving-table replay key edges do not match native motion.");

            // A scheduler slice can reach the release before the viewer has prepared its next frame.
            if (!pressed && Simulator.ClockTime > movingTableAnimationClock
                && tryAnimateMovingTable?.Invoke(table, Simulator.ClockTime - movingTableAnimationClock) != true)
                throw RejectMovingTableReplay("Moving-table replay could not advance the recorded table to its release time.");

            MovingTableReplayRequest actual = DescribeMovingTableEdge(table, pressed, request.Clockwise.Value);
            float difference = actual.Pose.Value - request.Pose.Value;
            bool poseMatches = Math.Abs(table is TurnTable ? MathHelper.WrapAngle(difference) : difference)
                <= (table is TurnTable ? 0.005f : 0.05f);
            if (!poseMatches || actual.Kind != request.Kind || actual.ConnectedTrackEnd != request.ConnectedTrackEnd
                || actual.TrainNumber != request.TrainNumber || actual.ControlMode != request.ControlMode)
                throw RejectMovingTableReplay("Moving-table replay does not match the recorded pose, connection, or train.");

            Simulator.ActiveMovingTable = table;
            // These native wrappers preserve local checks. The MP gate above makes their broadcast paths unreachable.
            if (pressed)
                table.StartContinuous(request.Clockwise.Value);
            else
                table.ComputeTarget(request.Clockwise.Value);

            MovingTableReplayRequest result = pressed ? null : DescribeMovingTableReleaseResult(table, actual);
            if (pressed ? !table.ContinuousMotion : table.ContinuousMotion || result.Seeking != request.Seeking
                || result.ForwardTarget != request.ForwardTarget || result.RearTarget != request.RearTarget)
                throw RejectMovingTableReplay("Moving-table replay did not produce the recorded native movement or target.");
            TrackMovingTableEdge(table, request, true);
        }

        private bool CanReplayMovingTable(MovingTable table)
        {
            if (table is not (TurnTable or TransferTable) || tryAnimateMovingTable?.Invoke(table, null) != true || MultiPlayerManager.IsMultiPlayer()
                || Simulator.TimetableMode || table.InUse || table.GoToAutoTarget || table.RemotelyControlled || table.AlignToRemote
                || table.TrainsOnMovingTable.Count > 1
                || table is TurnTable turntable && (turntable.MaxAngle > 0 || turntable.AutoRotationDirection != Rotation.None)
                || table is TransferTable transfer && (transfer.VerticalTransfer || !float.IsFinite(transfer.Span) || transfer.Span <= 0))
                return false;
            if (table.TrainsOnMovingTable.Count == 0)
                return true;

            TrainOnMovingTable occupant = table.TrainsOnMovingTable[0];
            Train train = occupant.Train;
            return occupant.FrontOnBoard && occupant.BackOnBoard && train != null
                && ReferenceEquals(train, Simulator.OriginalPlayerTrain) && ReferenceEquals(train, Simulator.PlayerLocomotive?.Train)
                && (train.ControlMode == TrainControlMode.TurnTable || table.ConnectedTrackEnd >= 0);
        }

        private static MovingTableReplayRequest DescribeMovingTableEdge(MovingTable table, bool pressed, bool clockwise)
        {
            Train train = table.TrainsOnMovingTable.Count == 1 ? table.TrainsOnMovingTable[0].Train : null;
            return new MovingTableReplayRequest
            {
                WorldFile = table.WFile,
                Uid = table.UID,
                Kind = table is TurnTable ? MovingTableReplayKind.Turntable : MovingTableReplayKind.TransferTable,
                Pressed = pressed,
                Clockwise = clockwise,
                Pose = table is TurnTable turntable ? turntable.YAngle : ((TransferTable)table).OffsetPos,
                ConnectedTrackEnd = table.ConnectedTrackEnd,
                TrainNumber = train?.Number,
                ControlMode = train?.ControlMode,
                Seeking = null,
                ForwardTarget = null,
                RearTarget = null,
            };
        }

        private static MovingTableReplayRequest DescribeMovingTableReleaseResult(MovingTable table, MovingTableReplayRequest request)
            => request with
            {
                Seeking = IsMovingTableInMotion(table),
                ForwardTarget = table is TurnTable turntable ? turntable.ForwardConnectedTarget : ((TransferTable)table).ConnectedTarget,
                RearTarget = table is TurnTable rotatingTable ? rotatingTable.RearConnectedTarget : -1,
            };

        private static bool IsMovingTableInMotion(MovingTable table) => table != null && (table.ContinuousMotion || table.GoToTarget
            || table.GoToAutoTarget || (table is TurnTable turntable
                ? turntable.RotationDirection != Rotation.None || turntable.AutoRotationDirection != Rotation.None
                : table is TransferTable transfer && transfer.MotionDirection != MidpointDirection.N));

        private static bool MovingTableRequiresViewer(MovingTable table) => table != null
            && (IsMovingTableInMotion(table) || table.TrainsOnMovingTable.Count != 0);

        private static bool MovingTablesReadyForJournalBaseline(Simulator simulator) =>
            simulator.PlayerLocomotive?.Train?.ControlMode != TrainControlMode.TurnTable
            && !MovingTableRequiresViewer(simulator.ActiveMovingTable)
            && !simulator.MovingTables.Exists(MovingTableRequiresViewer);

        private bool LiveMovingTableStateUnsupported => commandJournalSelections != null
            && (MovingTableRequiresViewer(Simulator.ActiveMovingTable)
                || Simulator.PlayerLocomotive?.Train?.ControlMode == TrainControlMode.TurnTable);

        private void TrackMovingTableEdge(MovingTable table, MovingTableReplayRequest request, bool replay)
        {
            movingTableInteraction = table;
            lastMovingTableEdge = request;
            movingTableAnimationClock = Simulator.ClockTime;
            playingMovingTableInput = replay;
            if (!request.Pressed.Value && request.Seeking == false && !IsMovingTableInMotion(table))
                ClearMovingTableInteraction();
        }

        /// <summary>Only advance motion after its input time in the frame containing a replay edge.</summary>
        public double MovingTableAnimationSeconds(MovingTable table, double frameClockSeconds)
        {
            if (!playingMovingTableInput || !ReferenceEquals(table, movingTableInteraction))
                return frameClockSeconds;
            double clockSeconds = Math.Clamp(Simulator.ClockTime - movingTableAnimationClock, 0, frameClockSeconds);
            movingTableAnimationClock = Simulator.ClockTime;
            return clockSeconds;
        }

        /// <summary>Checks that frame-driven motion is still supported after camera or scenery changes.</summary>
        public void ObserveMovingTableFrame()
        {
            MovingTable table = movingTableInteraction;
            if (table == null)
                return;

            if (IsMovingTableInMotion(table) && table.ContinuousMotion == lastMovingTableEdge.Pressed
                && ReferenceEquals(table, Simulator.ActiveMovingTable) && CanReplayMovingTable(table)
                && (table.TrainsOnMovingTable.Count == 1 ? table.TrainsOnMovingTable[0].Train.Number : (int?)null) == lastMovingTableEdge.TrainNumber)
                return;

            if (playingMovingTableInput)
            {
                InterruptReplayMovingTable();
                failed = true;
                Status = ReplayPlaybackState.Failed;
            }
            else
            {
                ClearMovingTableInteraction();
                MarkReplayHistoryUnavailable();
            }
        }

        private InvalidDataException RejectMovingTableReplay(string message)
        {
            InterruptReplayMovingTable();
            return new InvalidDataException(message);
        }

        private void InterruptReplayMovingTable()
        {
            if (!playingMovingTableInput)
                return;
            if (movingTableInteraction is TurnTable turntable)
                turntable.StopReplayRotation();
            else if (movingTableInteraction is TransferTable transfer)
                transfer.StopReplayTransfer();
            ClearMovingTableInteraction();
            MarkReplayHistoryUnavailable();
        }

        private void ClearMovingTableInteraction()
        {
            movingTableInteraction = null;
            lastMovingTableEdge = null;
            playingMovingTableInput = false;
        }
    }
}