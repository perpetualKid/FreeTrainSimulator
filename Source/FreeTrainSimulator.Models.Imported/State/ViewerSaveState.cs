using System.Collections.ObjectModel;
using System.Drawing;

using FreeTrainSimulator.Common.Api;

using MemoryPack;

namespace FreeTrainSimulator.Models.Imported.State
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class ViewerSaveState : SaveStateBase
    {
        public int PlayerTrainIndex { get; set; }
        public int PlayerLocomotiveIndex { get; set; }
        public int SelectedTrainIndex { get; set; }
        public int SelectedCameraIndex { get; set; }
        public Point CabOffset { get; set; }
        public bool NightTexturesLoaded { get; set; }
        public bool DayTexturesLoaded { get; set; }
        public Collection<CameraSaveState> CameraStates { get; private set; } = new Collection<CameraSaveState>();
        public CameraSaveState CurrentCamera { get; set; }
        public CabRendererSaveState CabState2D { get; set; }
        public CabRendererSaveState CabState3D { get; set; }
        public WeatherSaveState WeatherState { get; set; }
        public Collection<CameraSaveState> FreeRoamCameraStates { get; private set; } = new Collection<CameraSaveState>();
        public int? ActiveFreeRoamCameraIndex { get; set; }
        public bool? Cab3DEnabled { get; set; }
        public bool? Cab2DLetterboxed { get; set; }
        public int? AbovegroundCameraIndex { get; set; }
        public int? AbovegroundFreeRoamCameraIndex { get; set; }
    }
}
