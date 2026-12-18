using System;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A native moving-table key edge and the state needed to apply it to the same table.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record MovingTableReplayRequest
    {
        public required string WorldFile { get; init; }
        public required int? Uid { get; init; }
        public required MovingTableReplayKind Kind { get; init; }
        public required bool? Pressed { get; init; }
        public required bool? Clockwise { get; init; }

        /// <summary>The platform's pre-input angle in radians or offset in metres.</summary>
        public required float? Pose { get; init; }

        public required int? ConnectedTrackEnd { get; init; }

        /// <summary>The fully aboard original player train, or null for an empty table.</summary>
        public required int? TrainNumber { get; init; }
        public required TrainControlMode? ControlMode { get; init; }

        /// <summary>The native release chose to continue towards an exit rather than stop here.</summary>
        public required bool? Seeking { get; init; }

        /// <summary>Native target end indices, with -1 denoting no candidate.</summary>
        public required int? ForwardTarget { get; init; }
        public required int? RearTarget { get; init; }

        internal bool PayloadValid() => !string.IsNullOrWhiteSpace(WorldFile) && Uid >= 0
            && Kind is MovingTableReplayKind.Turntable or MovingTableReplayKind.TransferTable
            && Pressed.HasValue && Clockwise.HasValue && Pose.HasValue && float.IsFinite(Pose.Value)
            && (Kind != MovingTableReplayKind.Turntable || Math.Abs(Pose.Value) <= MathF.PI)
            && ConnectedTrackEnd >= -1 && TrainNumber.HasValue == ControlMode.HasValue
            && (!ControlMode.HasValue || ControlMode is TrainControlMode.Manual or TrainControlMode.Explorer
                or TrainControlMode.Undefined or TrainControlMode.TurnTable)
            && (Pressed.Value ? Seeking == null && ForwardTarget == null && RearTarget == null
                : Seeking == false && ForwardTarget == -1 && RearTarget == -1);
    }
}