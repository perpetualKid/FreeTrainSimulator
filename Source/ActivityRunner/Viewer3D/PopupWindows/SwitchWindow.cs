using System;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Graphics.Window;
using FreeTrainSimulator.Graphics.Window.Controls;
using FreeTrainSimulator.Graphics.Window.Controls.Layout;
using FreeTrainSimulator.Graphics.Xna;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime;
using FreeTrainSimulator.Runtime.Track;

using GetText;

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

using Orts.Simulation;
using Orts.Simulation.Physics;
using Orts.Simulation.Track;

namespace Orts.ActivityRunner.Viewer3D.PopupWindows
{
    internal sealed class SwitchWindow : WindowBase
    {
        private const int SwitchImageSize = 32;
        private readonly Action<Direction> toggleJunction;
#pragma warning disable CA2213 // Disposable fields should be disposed
        private ImageControl forwardEye;
        private ImageControl backwardEye;
        private ImageControl trainDirection;
        private ImageControl forwardSwitch;
        private ImageControl backwardSwitch;
#pragma warning restore CA2213 // Disposable fields should be disposed
        private Rectangle eyeSection = new Rectangle(0, (int)(4.25 * SwitchImageSize), SwitchImageSize, SwitchImageSize / 2);
        private Rectangle directionSection = new Rectangle(0, 4 * SwitchImageSize, SwitchImageSize, SwitchImageSize);
        private Rectangle switchSection = new Rectangle(0, 0, SwitchImageSize, SwitchImageSize);
        private Texture2D switchStatesTexture;

        public SwitchWindow(WindowManager owner, Point relativeLocation, Action<Direction> toggleJunction, Catalog catalog = null) :
            base(owner, (catalog ??= CatalogManager.Catalog).GetString("Switch"), relativeLocation, new Point(74, 94), catalog)
        {
            ArgumentNullException.ThrowIfNull(toggleJunction);
            this.toggleJunction = toggleJunction;
            CloseButton = false;
        }

        protected override ControlLayout Layout(ControlLayout layout, float headerScaling = 1)
        {
            layout = base.Layout(layout, headerScaling).AddLayoutHorizontal();
            ControlLayout verticalLayout = layout.AddLayoutVertical(SwitchImageSize);
            verticalLayout.Add(forwardEye = new ImageControl(this, switchStatesTexture, 0, 0, eyeSection));
            verticalLayout.Add(trainDirection = new ImageControl(this, switchStatesTexture, 0, 0, directionSection));
            verticalLayout.Add(backwardEye = new ImageControl(this, switchStatesTexture, 0, 0, eyeSection));
            verticalLayout = layout.AddLayoutVertical(layout.RemainingWidth);
            verticalLayout.Add(forwardSwitch = new ImageControl(this, switchStatesTexture, 0, 0, switchSection));
            verticalLayout.Add(backwardSwitch = new ImageControl(this, switchStatesTexture, 0, 0, switchSection));
            forwardSwitch.OnClick += SwitchForward_OnClick;
            backwardSwitch.OnClick += SwitchBackward_OnClick;
            return layout;
        }

        private void SwitchBackward_OnClick(object sender, MouseClickEventArgs e)
        {
            toggleJunction(Direction.Backward);
        }

        private void SwitchForward_OnClick(object sender, MouseClickEventArgs e)
        {
            toggleJunction(Direction.Forward);
        }

        protected override void Initialize()
        {
            switchStatesTexture = TextureManager.GetTextureStatic(System.IO.Path.Combine(RuntimeInfo.ContentFolder, "SwitchStates.png"), Owner.Game);
            base.Initialize();
        }

        protected override void Update(GameTime gameTime, bool shouldUpdate)
        {
            if (shouldUpdate)
            {
                UpdateEye();
                UpdateDirection();
                UpdateSwitchState();
            }
            base.Update(gameTime, shouldUpdate);
        }

        private void UpdateEye()
        {
            bool flipped = Simulator.Instance.PlayerLocomotive.Flipped ^ Simulator.Instance.PlayerLocomotive.GetCabFlipped();
            eyeSection.X = (flipped) ? 0 : 3 * SwitchImageSize;
            forwardEye.ClippingRectangle = eyeSection;
            eyeSection.X = (!flipped) ? 0 : 3 * SwitchImageSize;
            backwardEye.ClippingRectangle = eyeSection;
        }

        private void UpdateDirection()
        {
            directionSection.X = Simulator.Instance.PlayerLocomotive.Train.MUDirection switch
            {
                MidpointDirection.Forward => 2 * SwitchImageSize,
                MidpointDirection.Reverse => 1 * SwitchImageSize,
                _ => 0,
            };
            trainDirection.ClippingRectangle = directionSection;
        }

        private void UpdateSwitchState()
        {
            void UpdateSwitch(bool front)
            {
                switchSection.Location = Point.Zero;
                Train playerTrain = Simulator.Instance.PlayerLocomotive.Train;
                TrackTraveller trackTraveller = front ? playerTrain.FrontTrackTraveller : playerTrain.RearTrackTraveller;
                // For rear, reverse direction to look behind the train
                TrackTraveller traveller = front ? trackTraveller : trackTraveller.Reverse();

                (JunctionNode Junction, VectorNode ApproachNode)? junctionResult = traveller.NextJunction();
                if (!junctionResult.HasValue)
                    return;

                JunctionNode switchNode = junctionResult.Value.Junction;
                TrackDatabase trackDatabase = RuntimeDataResolver.Instance.TrackWorld.TrackDatabase;
                ReadOnlySpan<TrackNodeConnector> inConnectors = trackDatabase.TrackNodeConnectors[switchNode.NodeIndex].InConnectors;
                bool switchBranchesAwayFromUs = !inConnectors.IsEmpty && inConnectors[0].Link == junctionResult.Value.ApproachNode.NodeIndex;
                bool switchMainRouteIsLeft = switchNode.OpeningAngle > 0;  // align the switch

                switchSection.X = ((switchBranchesAwayFromUs == front ? 1 : 3) + (switchMainRouteIsLeft ? 1 : 0)) * SwitchImageSize;
                switchSection.Y = RuntimeDataResolver.Instance.TrackWorld.SwitchStates[switchNode.NodeIndex] * SwitchImageSize;
                TrackCircuitSection switchCircuitSection = Simulator.Instance.SignalEnvironment.GetJunctionSection(switchNode.NodeIndex);
                if (switchCircuitSection != null)
                {
                    if (switchCircuitSection.CircuitState.Occupied() || switchCircuitSection.CircuitState.SignalReserved >= 0 ||
                        (switchCircuitSection.CircuitState.TrainReserved != null && switchCircuitSection.CircuitState.TrainReserved.Train.ControlMode != TrainControlMode.Manual))
                        switchSection.Y += 2 * SwitchImageSize;
                }
            }
            UpdateSwitch(true);
            forwardSwitch.ClippingRectangle = switchSection;
            UpdateSwitch(false);
            backwardSwitch.ClippingRectangle = switchSection;
        }

        protected override void Dispose(bool disposing)
        {
            switchStatesTexture?.Dispose();
            base.Dispose(disposing);
        }
    }
}
