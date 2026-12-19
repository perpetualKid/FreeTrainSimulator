using System.Collections.Immutable;
using System.Drawing;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Viewer state captured for a game save or a clean Continue snapshot.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ViewerSaveState
    {
        public int PlayerTrainIndex { get; init; }
        public int PlayerLocomotiveIndex { get; init; }
        public int SelectedTrainIndex { get; init; }
        public int SelectedCameraIndex { get; init; }
        public Point CabOffset { get; init; }
        public bool NightTexturesLoaded { get; init; }
        public bool DayTexturesLoaded { get; init; }
        public ImmutableArray<CameraSaveState> CameraStates { get; init; } = [];
        public CameraSaveState CurrentCamera { get; init; }
        public CabRendererSaveState CabState2D { get; init; }
        public CabRendererSaveState CabState3D { get; init; }
        public WeatherSaveState WeatherState { get; init; }
        public ImmutableArray<CameraSaveState> FreeRoamCameraStates { get; init; } = [];
        public int? ActiveFreeRoamCameraIndex { get; init; }
        public bool? Cab3DEnabled { get; init; }
        public bool? Cab2DLetterboxed { get; init; }
        public int? AbovegroundCameraIndex { get; init; }
        public int? AbovegroundFreeRoamCameraIndex { get; init; }
    }
}
