// COPYRIGHT 2009, 2010, 2011, 2012, 2013, 2014, 2015 by the Open Rails project.
// 
// This file is part of Open Rails.
// 
// Open Rails is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// 
// Open Rails is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
// 
// You should have received a copy of the GNU General Public License
// along with Open Rails.  If not, see <http://www.gnu.org/licenses/>.

// This file is the responsibility of the 3D & Environment Team. 

using System;
using System.Linq;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Common.Input;

using Microsoft.Xna.Framework;

using Orts.Formats.Msts;
using Orts.Formats.Msts.Models;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;
using Orts.Simulation.RollingStocks.SubSystems;
using Orts.Simulation.RollingStocks;

namespace Orts.ActivityRunner.Viewer3D.RollingStock.CabView
{
    /// <summary>
    /// Discrete renderer for Lever, Twostate, Tristate, Multistate, Signal
    /// </summary>
    public class CabViewDiscreteRenderer : CabViewControlRenderer, ICabViewMouseControlRenderer
    {
        private protected readonly CabViewFramedControl ControlDiscrete;
        private readonly Rectangle SourceRectangle;
        private Rectangle DestinationRectangle;
        private readonly float CVCFlashTimeOn = 0.75f;
        private readonly float CVCFlashTimeTotal = 1.5f;
        private float CumulativeTime;
        private bool ButtonState;
        private int previousFrameIndex;

        /// <summary>
        /// Accumulated mouse movement. Used for controls with no assigned notch controllers, e.g. headlight and reverser.
        /// </summary>
        private float IntermediateValue;

        public CabViewDiscreteRenderer(Viewer viewer, MSTSLocomotive locomotive, CabViewFramedControl control, CabShader shader)
            : base(viewer, locomotive, control, shader)
        {
            ControlDiscrete = control;
            CabTextureManager.DisassembleTexture(viewer.Game.GraphicsDevice, base.control.AceFile, base.control.Bounds.Width, base.control.Bounds.Height, ControlDiscrete.FramesCount, ControlDiscrete.FramesX, ControlDiscrete.FramesY);
            texture = CabTextureManager.GetTextureByIndexes(base.control.AceFile, 0, false, false, out nightTexture, cabLightDirectory);
            SourceRectangle = new Rectangle(0, 0, texture.Width, texture.Height);
        }

        public override void PrepareFrame(RenderFrame frame, in ElapsedTime elapsedTime)
        {
            var index = GetDrawIndex();

            var mS = control as CabViewMultiStateDisplayControl;
            if (mS != null)
            {
                CumulativeTime += (float)elapsedTime.ClockSeconds;
                while (CumulativeTime > CVCFlashTimeTotal)
                    CumulativeTime -= CVCFlashTimeTotal;
                if (mS.Styles.Count > index && mS.Styles[index] == 1 && CumulativeTime > CVCFlashTimeOn)
                    return;
            }

            PrepareFrameForIndex(frame, elapsedTime, index);
        }

        protected void PrepareFrameForIndex(RenderFrame frame, ElapsedTime elapsedTime, int index)
        {
            var dark = viewer.MaterialManager.sunDirection.Y <= -0.085f || viewer.Camera.IsUnderground;

            texture = CabTextureManager.GetTextureByIndexes(control.AceFile, index, dark, locomotive.CabLightOn, out nightTexture, cabLightDirectory);
            if (texture == SharedMaterialManager.MissingTexture)
                return;

            base.PrepareFrame(frame, elapsedTime);

            // Cab view height and vertical position adjusted to allow for clip or stretch.
            var xratio = (float)viewer.CabWidthPixels / 640;
            var yratio = (float)viewer.CabHeightPixels / 480;
            // Cab view position adjusted to allow for letterboxing.
            DestinationRectangle.X = (int)(xratio * control.Bounds.X * 1.0001) - viewer.CabXOffsetPixels + viewer.CabXLetterboxPixels;
            DestinationRectangle.Y = (int)(yratio * control.Bounds.Y * 1.0001) + viewer.CabYOffsetPixels + viewer.CabYLetterboxPixels;
            DestinationRectangle.Width = (int)(xratio * Math.Min(control.Bounds.Width, texture.Width));  // Allow only downscaling of the texture, and not upscaling
            DestinationRectangle.Height = (int)(yratio * Math.Min(control.Bounds.Height, texture.Height));  // Allow only downscaling of the texture, and not upscaling
        }

        public override void Draw()
        {
            shader?.SetTextureData(DestinationRectangle.Left, DestinationRectangle.Top, DestinationRectangle.Width, DestinationRectangle.Height);
            controlView.SpriteBatch.Draw(texture, DestinationRectangle, SourceRectangle, Color.White);
        }

        /// <summary>
        /// Determines the index of the Texture to be drawn
        /// </summary>
        /// <returns>index of the Texture</returns>
        public int GetDrawIndex()
        {
            float data = !IsPowered && control.ValueIfDisabled != null ? (float)control.ValueIfDisabled : locomotive.GetDataOf(control);

            int index = previousFrameIndex;
            switch (ControlDiscrete.ControlType.CabViewControlType)
            {
                case CabViewControlType.Engine_Brake:
                case CabViewControlType.Brakeman_Brake:
                case CabViewControlType.Train_Brake:
                case CabViewControlType.Regulator:
                case CabViewControlType.CutOff:
                case CabViewControlType.Blower:
                case CabViewControlType.Dampers_Front:
                case CabViewControlType.Steam_Heat:
                case CabViewControlType.Orts_Water_Scoop:
                case CabViewControlType.Water_Injector1:
                case CabViewControlType.Water_Injector2:
                case CabViewControlType.Small_Ejector:
                case CabViewControlType.Orts_Large_Ejector:
                case CabViewControlType.FireHole:
                case CabViewControlType.Throttle:
                case CabViewControlType.Throttle_Display:
                    index = PercentToIndex(data);
                    break;
                case CabViewControlType.Friction_Braking:
                    index = data > 0.001 ? 1 : 0;
                    break;
                case CabViewControlType.Dynamic_Brake:
                case CabViewControlType.Dynamic_Brake_Display:
                    var dynBrakePercent = locomotive.Train.TrainType == TrainType.AiPlayerHosting ?
                        locomotive.DynamicBrakePercent : locomotive.LocalDynamicBrakePercent;
                    if (locomotive.DynamicBrakeController != null)
                    {
                        if (dynBrakePercent == -1)
                        {
                            index = 0;
                            break;
                        }
                        if (!locomotive.HasSmoothStruc)
                        {
                            index = locomotive.DynamicBrakeController.NotchIndex;
                        }
                        else
                        {
                            index = locomotive.CruiseControl != null &&
                                locomotive.CruiseControl.SpeedRegulatorMode == SpeedRegulatorMode.Auto && !locomotive.CruiseControl.DynamicBrakePriority ||
                                locomotive.DynamicBrakeIntervention > 0 ? 0 : PercentToIndex(dynBrakePercent);
                        }
                    }
                    else
                    {
                        index = PercentToIndex(dynBrakePercent);
                    }
                    break;
                case CabViewControlType.Cph_Display:
                    if (locomotive.CombinedControlType == CombinedControl.ThrottleDynamic && locomotive.DynamicBrakePercent >= 0)
                        // TODO <CSComment> This is a sort of hack to allow MSTS-compliant operation of Dynamic brake indications in the standard USA case with 8 steps (e.g. Dash9)
                        // This hack returns to code of previous OR versions (e.g. release 1.0).
                        // The clean solution for MSTS compliance would be not to increment the percentage of the dynamic brake at first dynamic brake key pression, so that
                        // subsequent steps become of 12.5% as in MSTS instead of 11.11% as in OR. This requires changes in the physics logic </CSComment>
                        index = (int)(ControlDiscrete.FramesCount * locomotive.GetCombinedHandleValue(false));
                    else
                        index = PercentToIndex(locomotive.GetCombinedHandleValue(false));
                    break;
                case CabViewControlType.Cp_Handle:
                    if (locomotive.CombinedControlType == CombinedControl.ThrottleDynamic && locomotive.DynamicBrakePercent >= 0
                        || locomotive.CombinedControlType == CombinedControl.ThrottleAir && locomotive.TrainBrakeController.CurrentValue > 0)
                        index = PercentToIndex(locomotive.GetCombinedHandleValue(false));
                    else
                        index = PercentToIndex(locomotive.GetCombinedHandleValue(false));
                    break;
                case CabViewControlType.Orts_Selected_Speed_Display:
                    if (locomotive.CruiseControl == null)
                    {
                        index = 0;
                        break;
                    }
                    index = (int)Speed.MeterPerSecond.ToKpH(locomotive.CruiseControl.SelectedSpeedMpS) / 10;
                    break;
                case CabViewControlType.Alerter_Display:
                case CabViewControlType.Reset:
                case CabViewControlType.Wipers:
                case CabViewControlType.ExternalWipers:
                case CabViewControlType.LeftDoor:
                case CabViewControlType.RightDoor:
                case CabViewControlType.Mirrors:
                case CabViewControlType.Horn:
                case CabViewControlType.Vacuum_Exhauster:
                case CabViewControlType.Whistle:
                case CabViewControlType.Bell:
                case CabViewControlType.Sanders:
                case CabViewControlType.Sanding:
                case CabViewControlType.WheelSlip:
                case CabViewControlType.Front_HLight:
                case CabViewControlType.Pantograph:
                case CabViewControlType.Pantograph2:
                case CabViewControlType.Orts_Pantograph3:
                case CabViewControlType.Orts_Pantograph4:
                case CabViewControlType.Pantographs_4:
                case CabViewControlType.Pantographs_4C:
                case CabViewControlType.Pantographs_5:
                case CabViewControlType.Panto_Display:
                case CabViewControlType.Orts_Circuit_Breaker_Driver_Closing_Order:
                case CabViewControlType.Orts_Circuit_Breaker_Driver_Opening_Order:
                case CabViewControlType.Orts_Circuit_Breaker_Driver_Closing_Authorization:
                case CabViewControlType.Orts_Circuit_Breaker_State:
                case CabViewControlType.Orts_Circuit_Breaker_Closed:
                case CabViewControlType.Orts_Circuit_Breaker_Open:
                case CabViewControlType.Orts_Circuit_Breaker_Authorized:
                case CabViewControlType.Orts_Circuit_Breaker_Open_And_Authorized:
                case CabViewControlType.Orts_Traction_CutOff_Relay_Driver_Closing_Order:
                case CabViewControlType.Orts_Traction_CutOff_Relay_Driver_Opening_Order:
                case CabViewControlType.Orts_Traction_CutOff_Relay_Driver_Closing_Authorization:
                case CabViewControlType.Orts_Traction_CutOff_Relay_State:
                case CabViewControlType.Orts_Traction_CutOff_Relay_Closed:
                case CabViewControlType.Orts_Traction_CutOff_Relay_Open:
                case CabViewControlType.Orts_Traction_CutOff_Relay_Authorized:
                case CabViewControlType.Orts_Traction_CutOff_Relay_Open_And_Authorized:
                case CabViewControlType.Direction:
                case CabViewControlType.Direction_Display:
                case CabViewControlType.Aspect_Display:
                case CabViewControlType.Gears:
                case CabViewControlType.OverSpeed:
                case CabViewControlType.Penalty_App:
                case CabViewControlType.Emergency_Brake:
                case CabViewControlType.Orts_Bailoff:
                case CabViewControlType.Orts_QuickRelease:
                case CabViewControlType.Orts_Overcharge:
                case CabViewControlType.Doors_Display:
                case CabViewControlType.Cyl_Cocks:
                case CabViewControlType.Orts_BlowDown_Valve:
                case CabViewControlType.Orts_Cyl_Comp:
                case CabViewControlType.Steam_Inj1:
                case CabViewControlType.Steam_Inj2:
                case CabViewControlType.Gears_Display:
                case CabViewControlType.Cab_Radio:
                case CabViewControlType.Orts_Player_Diesel_Engine:
                case CabViewControlType.Orts_Helpers_Diesel_Engines:
                case CabViewControlType.Orts_Player_Diesel_Engine_State:
                case CabViewControlType.Orts_Player_Diesel_Engine_Starter:
                case CabViewControlType.Orts_Player_Diesel_Engine_Stopper:
                case CabViewControlType.Orts_CabLight:
                case CabViewControlType.Orts_LeftDoor:
                case CabViewControlType.Orts_RightDoor:
                case CabViewControlType.Orts_Mirros:
                case CabViewControlType.Orts_Battery_Switch_Command_Switch:
                case CabViewControlType.Orts_Battery_Switch_Command_Button_Close:
                case CabViewControlType.Orts_Battery_Switch_Command_Button_Open:
                case CabViewControlType.Orts_Battery_Switch_On:
                case CabViewControlType.Orts_Master_Key:
                case CabViewControlType.Orts_Current_Cab_In_Use:
                case CabViewControlType.Orts_Other_Cab_In_Use:
                case CabViewControlType.Orts_Service_Retention_Button:
                case CabViewControlType.Orts_Service_Retention_Cancellation_Button:
                case CabViewControlType.Orts_Electric_Train_Supply_Command_Switch:
                case CabViewControlType.Orts_Electric_Train_Supply_On:
                case CabViewControlType.Orts_Odometer_Direction:
                case CabViewControlType.Orts_Odometer_Reset:
                case CabViewControlType.Orts_Generic_Item1:
                case CabViewControlType.Orts_Generic_Item2:
                case CabViewControlType.Orts_Eot_Emergency_Brake:
                    index = (int)data;
                    break;
                case CabViewControlType.Orts_Screen_Select:
                case CabViewControlType.Orts_DistributedPower_MoveToBack:
                case CabViewControlType.Orts_DistributedPower_MoveToFront:
                case CabViewControlType.Orts_DistributedPower_Traction:
                case CabViewControlType.Orts_DistributedPower_Idle:
                case CabViewControlType.Orts_DistributedPower_Brake:
                case CabViewControlType.Orts_DistributedPower_Increase:
                case CabViewControlType.Orts_DistributedPower_Decrease:
                case CabViewControlType.Orts_Eot_Comm_Test:
                case CabViewControlType.Orts_Eot_Disarm:
                case CabViewControlType.Orts_Eot_Arm_Two_Way:
                    index = ButtonState ? 1 : 0;
                    break;
                case CabViewControlType.Orts_Static_Display:
                    index = 0;
                    break;
                case CabViewControlType.Orts_Eot_State_Display:
                    index = ControlDiscrete.Values.FindIndex(ind => ind > (int)data) - 1;
                    if (index == -2)
                        index = ControlDiscrete.Values.Count - 1;
                    break;

                // Train Control System controls
                case CabViewControlType.Orts_TCS:
                // Jindrich
                case CabViewControlType.Orts_Restricted_Speed_Zone_Active:
                case CabViewControlType.Orts_Selected_Speed_Mode:
                case CabViewControlType.Orts_Selected_Speed_Regulator_Mode:
                case CabViewControlType.Orts_Selected_Speed_Maximum_Acceleration:
                case CabViewControlType.Orts_Number_Of_Axes_Display_Units:
                case CabViewControlType.Orts_Number_Of_Axes_Display_Tens:
                case CabViewControlType.Orts_Number_Of_Axes_Display_Hundreds:
                case CabViewControlType.Orts_Train_Length_Metres:
                case CabViewControlType.Orts_Remaining_Train_Length_Speed_Restricted:
                case CabViewControlType.Orts_Remaining_Train_Length_Percent:
                case CabViewControlType.Orts_Motive_Force:
                case CabViewControlType.Orts_Motive_Force_KiloNewton:
                case CabViewControlType.Orts_Maximum_Force:
                case CabViewControlType.Orts_Selected_Speed:
                case CabViewControlType.Orts_Force_In_Percent_Throttle_And_Dynamic_Brake:
                case CabViewControlType.Orts_Train_Type_Pax_Or_Cargo:
                case CabViewControlType.Orts_Controller_Voltage:
                case CabViewControlType.Orts_Ampers_By_Controller_Voltage:
                case CabViewControlType.Orts_CC_Selected_Speed:
                case CabViewControlType.Orts_Multi_Position_Controller:
                case CabViewControlType.Orts_Acceleration_In_Time:
                case CabViewControlType.Orts_CC_Speed_0:
                case CabViewControlType.Orts_CC_Speed_Delta:
                    index = (int)data;
                    break;
                case CabViewControlType.Orts_Selected_Speed_Selector:
                    float fraction = data / (float)ControlDiscrete.ScaleRangeMax;
                    index = MathHelper.Clamp(0, (int)(fraction * ((ControlDiscrete as CabViewDiscreteControl).FramesCount - 1)), (ControlDiscrete as CabViewDiscreteControl).FramesCount - 1);
                    break;
            }
            // If it is a control with NumPositions and NumValues, the index becomes the reference to the Positions entry, which in turn is the frame index within the .ace file
            if (ControlDiscrete is CabViewDiscreteControl && !(ControlDiscrete is CabViewSignalControl) && (ControlDiscrete as CabViewDiscreteControl).Positions.Count > index &&
                (ControlDiscrete as CabViewDiscreteControl).Positions.Count == ControlDiscrete.Values.Count && index >= 0)
                index = (ControlDiscrete as CabViewDiscreteControl).Positions[index];

            if (index >= ControlDiscrete.FramesCount)
                index = ControlDiscrete.FramesCount - 1;
            if (index < 0)
                index = 0;
            previousFrameIndex = index;
            return index;
        }

        public bool IsMouseWithin(Point mousePoint)
        {
            return ControlDiscrete.MouseControl & DestinationRectangle.Contains(mousePoint.X, mousePoint.Y);
        }

        public string GetControlName(Point mousePoint)
        {
            return ControlDiscrete.ControlType.CabViewControlType == CabViewControlType.Orts_TCS
                ? locomotive.TrainControlSystem.GetDisplayString(ControlDiscrete.ControlType.Id)
                : GetControlType().ToString();
        }

        public string ControlLabel => control.Label;

        private CommandLog BeginCabSimulationCommand()
        {
            viewer.TakeOverReplayForLiveInput();
            return viewer.Log;
        }

        /// <summary>
        /// Handles cabview mouse events, and changes the corresponding locomotive control values.
        /// </summary>
        public void HandleUserInput(GenericButtonEventType buttonEventType, Point position, Vector2 delta)
        {
            if (buttonEventType is not (GenericButtonEventType.Pressed or GenericButtonEventType.Down or GenericButtonEventType.Released))
                return;

            if (ControlDiscrete.ControlStyle is not (CabViewControlStyle.OnOff or CabViewControlStyle.While_Pressed or CabViewControlStyle.Pressed) &&
                (ControlDiscrete.Orientation > 0 ? control.Bounds.Height <= 0 || !float.IsFinite(delta.Y) : control.Bounds.Width <= 0 || !float.IsFinite(delta.X)))
                return;

            // Some switches produce two commands from one pointer event. Accumulate that event's motion only once.
            float? notchStep = null;
            float UpdateCommandValue(float value, GenericButtonEventType inputEvent, Vector2 movement)
            {
                switch (ControlDiscrete.ControlStyle)
                {
                    case CabViewControlStyle.OnOff:
                        return inputEvent == GenericButtonEventType.Pressed ? 1 - value : value;
                    case CabViewControlStyle.While_Pressed:
                    case CabViewControlStyle.Pressed:
                        return inputEvent == GenericButtonEventType.Pressed ? 1 : 0;
                    case CabViewControlStyle.None:
                        if (!notchStep.HasValue)
                        {
                            IntermediateValue += RelativeMovement(movement);
                            notchStep = IntermediateValue > 0.5f ? 1 : IntermediateValue < -0.5f ? -1 : 0;
                            if (notchStep != 0)
                                IntermediateValue %= 0.5f;
                        }
                        return notchStep.Value;
                    default:
                        return value + RelativeMovement(movement);
                }
            }

            float RelativeMovement(Vector2 movement) => (ControlDiscrete.Orientation > 0 ? movement.Y / control.Bounds.Height : movement.X / control.Bounds.Width) * (ControlDiscrete.Direction > 0 ? -1 : 1);

            void SetCabControlValue(float currentValue, Action<float> setValue)
            {
                float value = UpdateCommandValue(currentValue, buttonEventType, delta);
                if (float.IsFinite(value) && value != currentValue)
                {
                    viewer.TakeOverReplayForLiveInput();
                    setValue(value);
                }
            }

            void SetTractionControl(TractionSwitchDevice device, bool currentValue, bool closingOrder, bool authorization)
            {
                if (authorization)
                {
                    SetCabControlValue(currentValue ? 1 : 0, value => viewer.Log.SetTractionSwitchInput(device,
                        value > 0 ? TractionSwitchAction.GiveClosingAuthorization : TractionSwitchAction.RemoveClosingAuthorization,
                        viewer.TakeOverReplayForLiveInput));
                    return;
                }

                if (buttonEventType == GenericButtonEventType.Down)
                {
                    if (closingOrder && ControlDiscrete.ControlStyle is not (CabViewControlStyle.OnOff or CabViewControlStyle.While_Pressed or CabViewControlStyle.Pressed))
                        SetCabControlValue(currentValue ? 1 : 0, value => viewer.Log.SetTractionSwitchInput(device,
                            value > 0 ? TractionSwitchAction.CloseOrder : TractionSwitchAction.OpenOrder, viewer.TakeOverReplayForLiveInput));
                    return;
                }

                bool pressed = buttonEventType == GenericButtonEventType.Pressed;
                TractionSwitchAction action = closingOrder
                    ? pressed ? TractionSwitchAction.PressCloseButton : TractionSwitchAction.ReleaseCloseButton
                    : pressed ? TractionSwitchAction.PressOpenButton : TractionSwitchAction.ReleaseOpenButton;
                TractionSwitchAction order = closingOrder && (pressed || ControlDiscrete.ControlStyle is CabViewControlStyle.While_Pressed or CabViewControlStyle.Pressed)
                    ? UpdateCommandValue(currentValue ? 1 : 0, buttonEventType, delta) > 0 ? TractionSwitchAction.CloseOrder : TractionSwitchAction.OpenOrder
                    : TractionSwitchAction.None;
                viewer.Log.SetCabTractionSwitchInput(device, action, order, viewer.TakeOverReplayForLiveInput);
            }

            void SetPowerButton(PlayerPowerAction press, PlayerPowerAction release)
            {
                if (ControlDiscrete.ControlStyle is CabViewControlStyle.While_Pressed or CabViewControlStyle.Pressed
                    && buttonEventType == GenericButtonEventType.Down)
                    return;

                bool pressed = buttonEventType != GenericButtonEventType.Released
                    && UpdateCommandValue(buttonEventType == GenericButtonEventType.Pressed ? 1 : 0, buttonEventType, delta) > 0;
                viewer.Log.SetCabPlayerPower(pressed ? press : release, viewer.TakeOverReplayForLiveInput);
            }

            void SetCabButton(CabButton button, bool pressed)
            {
                if (ControlDiscrete.ControlStyle is CabViewControlStyle.While_Pressed or CabViewControlStyle.Pressed
                    && buttonEventType == GenericButtonEventType.Down)
                    return;

                bool requested = UpdateCommandValue(pressed ? 1 : 0, buttonEventType, delta) > 0;
                if (requested != pressed || requested && buttonEventType == GenericButtonEventType.Pressed)
                    viewer.Log.SetCabButton(button, requested,
                        CabButtonSource.Cab, viewer.TakeOverReplayForLiveInput);
            }

            switch (control.ControlType.CabViewControlType)
            {
                case CabViewControlType.Regulator:
                case CabViewControlType.Throttle:
                    if (locomotive.CruiseControl?.SelectedMaxAccelerationPercent == 0 && locomotive.CruiseControl.SpeedRegulatorMode == SpeedRegulatorMode.Auto
                        && (locomotive.CruiseControl.DisableCruiseControlOnThrottleAndZeroForce || locomotive.CruiseControl.DisableCruiseControlOnThrottleAndZeroForceAndZeroSpeed &&
                        locomotive.CruiseControl.SelectedSpeedMpS == 0))
                    {
                        viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(), () =>
                        {
                            if (locomotive.CruiseControl.ZeroSelectedSpeedWhenPassingToThrottleMode)
                                locomotive.CruiseControl.SetSpeed(0);
                            if (locomotive.ThrottleController.CurrentValue == 0)
                            {
                                locomotive.CruiseControl.SpeedRegulatorMode = SpeedRegulatorMode.Manual;
                                locomotive.CruiseControl.DynamicBrakePriority = false;
                            }
                            locomotive.CruiseControl.SkipThrottleDisplay = false;
                        });
                    }
                    if (locomotive.CruiseControl?.SpeedRegulatorMode == SpeedRegulatorMode.Auto
                        && locomotive.CruiseControl.SelectedMaxAccelerationPercent != 0 && locomotive.CruiseControl.HasIndependentThrottleDynamicBrakeLever)
                        break;
                    SetCabControlValue(locomotive.ThrottleController.IntermediateValue, locomotive.SetThrottleValue);
                    break;
                case CabViewControlType.Engine_Brake:
                    SetCabControlValue(locomotive.EngineBrakeController.IntermediateValue, locomotive.SetEngineBrakeValue);
                    break;
                case CabViewControlType.Brakeman_Brake:
                    SetCabControlValue(locomotive.BrakemanBrakeController.IntermediateValue, locomotive.SetBrakemanBrakeValue);
                    break;
                case CabViewControlType.Train_Brake:
                    SetCabControlValue(locomotive.TrainBrakeController.IntermediateValue, locomotive.SetTrainBrakeValue);
                    break;
                case CabViewControlType.Dynamic_Brake:
                    SetCabControlValue(locomotive.DynamicBrakeController.IntermediateValue, locomotive.SetDynamicBrakeValue);
                    break;
                case CabViewControlType.Gears:
                    SetCabControlValue(locomotive.GearBoxController.IntermediateValue, locomotive.SetGearBoxValue);
                    break;
                case CabViewControlType.Direction:
                    float dir = UpdateCommandValue(0, buttonEventType, delta);
                    if (dir != 0)
                        BeginCabSimulationCommand().RequestReverserStep(dir > 0);
                    break;
                case CabViewControlType.Front_HLight:
                    float hl = UpdateCommandValue(0, buttonEventType, delta);
                    if (hl != 0)
                        BeginCabSimulationCommand().ChangeHeadlight(hl > 0 ? HeadlightAction.Increase : HeadlightAction.Decrease);
                    break;
                case CabViewControlType.Whistle:
                case CabViewControlType.Horn:
                    SetCabButton(CabButton.Horn, viewer.Log.IsLiveCabButtonHeld(CabButton.Horn, CabButtonSource.Cab));
                    break;
                case CabViewControlType.Vacuum_Exhauster:
                    BeginCabSimulationCommand().SetVacuumExhauster(UpdateCommandValue(locomotive.VacuumExhausterPressed ? 1 : 0, buttonEventType, delta) > 0);
                    break;
                case CabViewControlType.Bell:
                    BeginCabSimulationCommand().SetManualBell(UpdateCommandValue(locomotive.ManualBell ? 1 : 0, buttonEventType, delta) > 0);
                    break;
                case CabViewControlType.Sanders:
                case CabViewControlType.Sanding:
                    BeginCabSimulationCommand().SetSander(UpdateCommandValue(locomotive.Sander ? 1 : 0, buttonEventType, delta) > 0);
                    break;
                case CabViewControlType.Pantograph:
                    BeginCabSimulationCommand().SetPantograph(1, UpdateCommandValue(locomotive.Pantographs[1].CommandUp ? 1 : 0, buttonEventType, delta) > 0);
                    break;
                case CabViewControlType.Pantograph2:
                    BeginCabSimulationCommand().SetPantograph(2, UpdateCommandValue(locomotive.Pantographs[2].CommandUp ? 1 : 0, buttonEventType, delta) > 0);
                    break;
                case CabViewControlType.Orts_Pantograph3:
                    BeginCabSimulationCommand().SetPantograph(3, UpdateCommandValue(locomotive.Pantographs[3].CommandUp ? 1 : 0, buttonEventType, delta) > 0);
                    break;
                case CabViewControlType.Orts_Pantograph4:
                    BeginCabSimulationCommand().SetPantograph(4, UpdateCommandValue(locomotive.Pantographs[4].CommandUp ? 1 : 0, buttonEventType, delta) > 0);
                    break;
                case CabViewControlType.Pantographs_4C:
                case CabViewControlType.Pantographs_4:
                    float pantos = UpdateCommandValue(0, buttonEventType, delta);
                    if (pantos != 0)
                    {
#pragma warning disable CA1508 // Avoid dead conditional code // 20230221 - false positive                        
                        if (locomotive.Pantographs[1].State == PantographState.Down && locomotive.Pantographs[2].State == PantographState.Down)
                        {
                            if (pantos > 0)
                                BeginCabSimulationCommand().SetPantograph(1, true);
                            else if (control.ControlType.CabViewControlType == CabViewControlType.Pantographs_4C)
                                BeginCabSimulationCommand().SetPantograph(2, true);
                        }
                        else if (locomotive.Pantographs[1].State == PantographState.Up && locomotive.Pantographs[2].State == PantographState.Down)
                        {
                            if (pantos > 0)
                                BeginCabSimulationCommand().SetPantograph(2, true);
                            else
                                BeginCabSimulationCommand().SetPantograph(1, false);
                        }
                        else if (locomotive.Pantographs[1].State == PantographState.Up && locomotive.Pantographs[2].State == PantographState.Up)
                        {
                            if (pantos > 0)
                                BeginCabSimulationCommand().SetPantograph(1, false);
                            else
                                BeginCabSimulationCommand().SetPantograph(2, false);
                        }
                        else if (locomotive.Pantographs[1].State == PantographState.Down && locomotive.Pantographs[2].State == PantographState.Up)
                        {
                            if (pantos < 0)
                                BeginCabSimulationCommand().SetPantograph(1, true);
                            else if (control.ControlType.CabViewControlType == CabViewControlType.Pantographs_4C)
                                BeginCabSimulationCommand().SetPantograph(2, false);
                        }
#pragma warning restore CA1508 // Avoid dead conditional code
                    }
                    break;
                case CabViewControlType.Steam_Heat:
                    SetCabControlValue(locomotive.SteamHeatController.IntermediateValue, locomotive.SetSteamHeatValue);
                    break;
                case CabViewControlType.Orts_Water_Scoop:
                    if ((locomotive.WaterScoopDown ? 1 : 0) != UpdateCommandValue(locomotive.WaterScoopDown ? 1 : 0, buttonEventType, delta))
                        BeginCabSimulationCommand().ToggleWaterScoop();
                    break;
                case CabViewControlType.Orts_Circuit_Breaker_Driver_Closing_Order:
                case CabViewControlType.Orts_Circuit_Breaker_Driver_Opening_Order:
                case CabViewControlType.Orts_Circuit_Breaker_Driver_Closing_Authorization:
                    if (locomotive is MSTSElectricLocomotive electric && electric.ElectricPowerSupply.CircuitBreaker is ScriptedCircuitBreaker breaker)
                    {
                        bool authorization = control.ControlType.CabViewControlType == CabViewControlType.Orts_Circuit_Breaker_Driver_Closing_Authorization;
                        SetTractionControl(TractionSwitchDevice.CircuitBreaker, authorization ? breaker.DriverClosingAuthorization : breaker.DriverClosingOrder,
                            control.ControlType.CabViewControlType == CabViewControlType.Orts_Circuit_Breaker_Driver_Closing_Order, authorization);
                    }
                    break;
                case CabViewControlType.Orts_Traction_CutOff_Relay_Driver_Closing_Order:
                case CabViewControlType.Orts_Traction_CutOff_Relay_Driver_Opening_Order:
                case CabViewControlType.Orts_Traction_CutOff_Relay_Driver_Closing_Authorization:
                    if (locomotive is MSTSDieselLocomotive diesel && diesel.DieselPowerSupply.TractionCutOffRelay is ScriptedTractionCutOffRelay relay)
                    {
                        bool authorization = control.ControlType.CabViewControlType == CabViewControlType.Orts_Traction_CutOff_Relay_Driver_Closing_Authorization;
                        SetTractionControl(TractionSwitchDevice.TractionCutOffRelay, authorization ? relay.DriverClosingAuthorization : relay.DriverClosingOrder,
                            control.ControlType.CabViewControlType == CabViewControlType.Orts_Traction_CutOff_Relay_Driver_Closing_Order, authorization);
                    }
                    break;
                case CabViewControlType.Emergency_Brake:
                    if ((locomotive.EmergencyButtonPressed ? 1 : 0) != UpdateCommandValue(locomotive.EmergencyButtonPressed ? 1 : 0, buttonEventType, delta))
                        BeginCabSimulationCommand().ToggleEmergencyPushButton();
                    break;
                case CabViewControlType.Orts_Bailoff:
                    SetCabButton(CabButton.BailOff, locomotive.BailOff);
                    break;
                case CabViewControlType.Orts_QuickRelease:
                    if (locomotive.TrainBrakeController != null)
                        SetCabButton(CabButton.QuickRelease, locomotive.TrainBrakeController.QuickReleaseButtonPressed);
                    break;
                case CabViewControlType.Orts_Overcharge:
                    if (locomotive.TrainBrakeController != null)
                        SetCabButton(CabButton.Overcharge, locomotive.TrainBrakeController.OverchargeButtonPressed);
                    break;
                case CabViewControlType.Reset:
                    BeginCabSimulationCommand().SetAlerterButton(UpdateCommandValue(locomotive.TrainControlSystem.AlerterButtonPressed ? 1 : 0, buttonEventType, delta) > 0);
                    break;
                case CabViewControlType.Cp_Handle:
                    if (locomotive.CruiseControl?.SelectedMaxAccelerationPercent == 0 && locomotive.CruiseControl.SpeedRegulatorMode == SpeedRegulatorMode.Auto
                         && (locomotive.CruiseControl.DisableCruiseControlOnThrottleAndZeroForce || locomotive.CruiseControl.DisableCruiseControlOnThrottleAndZeroForceAndZeroSpeed && locomotive.CruiseControl.SelectedSpeedMpS == 0))
                    {
                        viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(), () =>
                        {
                            if (locomotive.CruiseControl.ZeroSelectedSpeedWhenPassingToThrottleMode)
                                locomotive.CruiseControl.SetSpeed(0);
                            if (locomotive.ThrottleController.CurrentValue == 0)
                            {
                                locomotive.CruiseControl.SpeedRegulatorMode = SpeedRegulatorMode.Manual;
                                locomotive.CruiseControl.DynamicBrakePriority = false;
                            }
                            locomotive.CruiseControl.SkipThrottleDisplay = false;
                        });
                    }
                    if (locomotive.CruiseControl?.SpeedRegulatorMode == SpeedRegulatorMode.Auto
                        && locomotive.CruiseControl.SelectedMaxAccelerationPercent != 0 && locomotive.CruiseControl.HasIndependentThrottleDynamicBrakeLever)
                        break;
                    SetCabControlValue(locomotive.GetCombinedHandleValue(true), locomotive.SetCombinedHandleValue);
                    break;
                // Steam locomotives only:
                case CabViewControlType.CutOff:
                    MSTSSteamLocomotive steam = (MSTSSteamLocomotive)locomotive;
                    SetCabControlValue(steam.CutoffController.IntermediateValue, steam.SetCutoffValue);
                    break;
                case CabViewControlType.Blower:
                    steam = (MSTSSteamLocomotive)locomotive;
                    SetCabControlValue(steam.BlowerController.IntermediateValue, steam.SetBlowerValue);
                    break;
                case CabViewControlType.Dampers_Front:
                    steam = (MSTSSteamLocomotive)locomotive;
                    SetCabControlValue(steam.DamperController.IntermediateValue, steam.SetDamperValue);
                    break;
                case CabViewControlType.FireHole:
                    steam = (MSTSSteamLocomotive)locomotive;
                    SetCabControlValue(steam.FireboxDoorController.IntermediateValue, steam.SetFireboxDoorValue);
                    break;
                case CabViewControlType.Water_Injector1:
                    steam = (MSTSSteamLocomotive)locomotive;
                    SetCabControlValue(steam.Injector1Controller.IntermediateValue, steam.SetInjector1Value);
                    break;
                case CabViewControlType.Water_Injector2:
                    steam = (MSTSSteamLocomotive)locomotive;
                    SetCabControlValue(steam.Injector2Controller.IntermediateValue, steam.SetInjector2Value);
                    break;
                case CabViewControlType.Cyl_Cocks:
                    if (((locomotive as MSTSSteamLocomotive).CylinderCocksAreOpen ? 1 : 0) != UpdateCommandValue((locomotive as MSTSSteamLocomotive).CylinderCocksAreOpen ? 1 : 0, buttonEventType, delta))
                        BeginCabSimulationCommand().ToggleSteamValve(SteamValve.CylinderCocks);
                    break;
                case CabViewControlType.Orts_BlowDown_Valve:
                    if (((locomotive as MSTSSteamLocomotive).BlowdownValveOpen ? 1 : 0) != UpdateCommandValue((locomotive as MSTSSteamLocomotive).BlowdownValveOpen ? 1 : 0, buttonEventType, delta))
                        BeginCabSimulationCommand().ToggleSteamValve(SteamValve.Blowdown);
                    break;
                case CabViewControlType.Orts_Cyl_Comp:
                    if (((locomotive as MSTSSteamLocomotive).CylinderCompoundOn ? 1 : 0) != UpdateCommandValue((locomotive as MSTSSteamLocomotive).CylinderCompoundOn ? 1 : 0, buttonEventType, delta))
                        BeginCabSimulationCommand().ToggleSteamValve(SteamValve.CompoundBypass);
                    break;
                case CabViewControlType.Steam_Inj1:
                    if (((locomotive as MSTSSteamLocomotive).Injector1IsOn ? 1 : 0) != UpdateCommandValue((locomotive as MSTSSteamLocomotive).Injector1IsOn ? 1 : 0, buttonEventType, delta))
                        BeginCabSimulationCommand().ToggleSteamFiringControl(SteamFiringControl.Injector1);
                    break;
                case CabViewControlType.Steam_Inj2:
                    if (((locomotive as MSTSSteamLocomotive).Injector2IsOn ? 1 : 0) != UpdateCommandValue((locomotive as MSTSSteamLocomotive).Injector2IsOn ? 1 : 0, buttonEventType, delta))
                        BeginCabSimulationCommand().ToggleSteamFiringControl(SteamFiringControl.Injector2);
                    break;
                case CabViewControlType.Small_Ejector:
                    steam = (MSTSSteamLocomotive)locomotive;
                    if (steam.SmallEjectorControllerFitted)
                        SetCabControlValue(steam.SmallEjectorController.IntermediateValue, steam.SetSmallEjectorValue);
                    break;
                case CabViewControlType.Orts_Large_Ejector:
                    steam = (MSTSSteamLocomotive)locomotive;
                    if (steam.LargeEjectorControllerFitted)
                        SetCabControlValue(steam.LargeEjectorController.IntermediateValue, steam.SetLargeEjectorValue);
                    break;
                //
                case CabViewControlType.Cab_Radio:
                    locomotive.ToggleCabRadio(UpdateCommandValue(locomotive.CabRadioOn ? 1 : 0, buttonEventType, delta) > 0);
                    break;
                case CabViewControlType.Wipers:
                    BeginCabSimulationCommand().SetWiperState(UpdateCommandValue(locomotive.Wiper ? 1 : 0, buttonEventType, delta) > 0);
                    break;
                case CabViewControlType.Orts_Player_Diesel_Engine:
                    MSTSDieselLocomotive dieselLoco = locomotive as MSTSDieselLocomotive;
                    if (dieselLoco != null && (dieselLoco.DieselEngines[0].State == DieselEngineState.Running ||
                                dieselLoco.DieselEngines[0].State == DieselEngineState.Stopped) &&
                                UpdateCommandValue(1, buttonEventType, delta) == 0)
                        viewer.Log.SetCabPlayerPower(PlayerPowerAction.ToggleDieselEngine, viewer.TakeOverReplayForLiveInput);
                    break;
                case CabViewControlType.Orts_Helpers_Diesel_Engines:
                    foreach (TrainCar car in locomotive.Train.Cars)
                    {
                        dieselLoco = car as MSTSDieselLocomotive;
                        if (dieselLoco != null && dieselLoco.RemoteControlGroup != RemoteControlGroup.Unconnected)
                        {
                            if (car == viewer.Simulator.PlayerLocomotive && dieselLoco.DieselEngines.Count > 1)
                            {
                                if ((dieselLoco.DieselEngines[1].State == DieselEngineState.Running ||
                                            dieselLoco.DieselEngines[1].State == DieselEngineState.Stopped) &&
                                            UpdateCommandValue(1, buttonEventType, delta) == 0)
                                    viewer.Log.SetCabPlayerPower(PlayerPowerAction.ToggleHelperEngines, viewer.TakeOverReplayForLiveInput);
                                break;
                            }
                            else if (car != viewer.Simulator.PlayerLocomotive && dieselLoco.RemoteControlGroup >= 0)
                            {
                                if ((dieselLoco.DieselEngines[0].State == DieselEngineState.Running ||
                                            dieselLoco.DieselEngines[0].State == DieselEngineState.Stopped) &&
                                            UpdateCommandValue(1, buttonEventType, delta) == 0)
                                    viewer.Log.SetCabPlayerPower(PlayerPowerAction.ToggleHelperEngines, viewer.TakeOverReplayForLiveInput);
                                break;
                            }
                        }
                    }
                    break;
                case CabViewControlType.Orts_Player_Diesel_Engine_Starter:
                    dieselLoco = locomotive as MSTSDieselLocomotive;
                    if (dieselLoco != null && dieselLoco.DieselEngines[0].State == DieselEngineState.Stopped &&
                                UpdateCommandValue(1, buttonEventType, delta) == 0)
                        viewer.Log.SetCabPlayerPower(PlayerPowerAction.ToggleDieselEngine, viewer.TakeOverReplayForLiveInput);
                    break;
                case CabViewControlType.Orts_Player_Diesel_Engine_Stopper:
                    dieselLoco = locomotive as MSTSDieselLocomotive;
                    if (dieselLoco != null && dieselLoco.DieselEngines[0].State == DieselEngineState.Running &&
                                UpdateCommandValue(1, buttonEventType, delta) == 0)
                        viewer.Log.SetCabPlayerPower(PlayerPowerAction.ToggleDieselEngine, viewer.TakeOverReplayForLiveInput);
                    break;
                case CabViewControlType.Orts_CabLight:
                    if ((locomotive.CabLightOn ? 1 : 0) != UpdateCommandValue(locomotive.CabLightOn ? 1 : 0, buttonEventType, delta))
                        BeginCabSimulationCommand().ToggleCabLight();
                    break;
                case CabViewControlType.Orts_LeftDoor:
                case CabViewControlType.Orts_RightDoor:
                    {
                        bool right = control.ControlType.CabViewControlType == CabViewControlType.Orts_RightDoor ^ locomotive.Flipped ^ locomotive.GetCabFlipped();
                        var state = locomotive.Train.DoorState(right ? DoorSide.Right : DoorSide.Left);
                        int open = state >= DoorState.Opening ? 1 : 0;
                        // Preserve the cab selector's orientation mapping before the train-side toggle.
                        if (open != UpdateCommandValue(open, buttonEventType, delta))
                            BeginCabSimulationCommand().ToggleTrainDoors(right ? DoorSide.Right : DoorSide.Left);
                    }
                    break;
                case CabViewControlType.Orts_Mirros:
                    if ((locomotive.MirrorOpen ? 1 : 0) != UpdateCommandValue(locomotive.MirrorOpen ? 1 : 0, buttonEventType, delta))
                        locomotive.ToggleMirrors();
                    break;
                case CabViewControlType.Orts_Battery_Switch_Command_Switch:
                    if (locomotive.LocomotivePowerSupply?.BatterySwitch is BatterySwitch battery)
                    {
                        bool close = UpdateCommandValue(battery.CommandSwitch ? 1 : 0, buttonEventType, delta) > 0;
                        if (buttonEventType == GenericButtonEventType.Pressed || close != battery.CommandSwitch)
                            viewer.Log.SetCabPlayerPower(close ? PlayerPowerAction.CloseBatterySwitch : PlayerPowerAction.OpenBatterySwitch, viewer.TakeOverReplayForLiveInput);
                    }
                    break;
                case CabViewControlType.Orts_Battery_Switch_Command_Button_Close:
                    SetPowerButton(PlayerPowerAction.PressBatteryClose, PlayerPowerAction.ReleaseBatteryClose);
                    break;
                case CabViewControlType.Orts_Battery_Switch_Command_Button_Open:
                    SetPowerButton(PlayerPowerAction.PressBatteryOpen, PlayerPowerAction.ReleaseBatteryOpen);
                    break;
                case CabViewControlType.Orts_Master_Key:
                    BeginCabSimulationCommand().SetMasterKey(UpdateCommandValue(locomotive.LocomotivePowerSupply.MasterKey.CommandSwitch ? 1 : 0, buttonEventType, delta) > 0);
                    break;
                case CabViewControlType.Orts_Service_Retention_Button:
                    SetPowerButton(PlayerPowerAction.PressServiceRetention, PlayerPowerAction.ReleaseServiceRetention);
                    break;
                case CabViewControlType.Orts_Service_Retention_Cancellation_Button:
                    SetPowerButton(PlayerPowerAction.PressServiceRetentionCancellation, PlayerPowerAction.ReleaseServiceRetentionCancellation);
                    break;
                case CabViewControlType.Orts_Electric_Train_Supply_Command_Switch:
                    if (locomotive.LocomotivePowerSupply?.ElectricTrainSupplySwitch is ElectricTrainSupplySwitch supplySwitch)
                    {
                        bool enabled = UpdateCommandValue(supplySwitch.CommandSwitch ? 1 : 0, buttonEventType, delta) > 0;
                        viewer.Log.SetCabPlayerPower(enabled ? PlayerPowerAction.SwitchOnElectricTrainSupply : PlayerPowerAction.SwitchOffElectricTrainSupply,
                            viewer.TakeOverReplayForLiveInput);
                    }
                    break;
                case CabViewControlType.Orts_Odometer_Direction:
                    if (UpdateCommandValue(1, buttonEventType, delta) == 0)
                        BeginCabSimulationCommand().ToggleOdometerDirection();
                    break;
                case CabViewControlType.Orts_Odometer_Reset:
                    BeginCabSimulationCommand().SetOdometerResetButton(UpdateCommandValue(locomotive.OdometerResetButtonPressed ? 1 : 0, buttonEventType, delta) > 0);
                    break;
                case CabViewControlType.Orts_Generic_Item1:
                    if ((locomotive.GenericItem1 ? 1 : 0) != UpdateCommandValue(locomotive.GenericItem1 ? 1 : 0, buttonEventType, delta))
                        BeginCabSimulationCommand().ToggleGenericCabItem(GenericCabItem.Item1);
                    break;
                case CabViewControlType.Orts_Generic_Item2:
                    if ((locomotive.GenericItem2 ? 1 : 0) != UpdateCommandValue(locomotive.GenericItem2 ? 1 : 0, buttonEventType, delta))
                        BeginCabSimulationCommand().ToggleGenericCabItem(GenericCabItem.Item2);
                    break;
                case CabViewControlType.Orts_Screen_Select:
                    bool buttonState = UpdateCommandValue(ButtonState ? 1 : 0, buttonEventType, delta) > 0;
                    if (buttonState && control is CabViewDiscreteControl screenControl && screenControl.NewScreens != null && viewer.PlayerLocomotiveViewer is MSTSLocomotiveViewer locomotiveViewer)
                    {
                        CabRenderer renderer = viewer.Camera is CabCamera3D ? locomotiveViewer.CabRenderer3D : locomotiveViewer.CabRenderer;
                        foreach (CabViewScreenData newScreen in screenControl.NewScreens)
                        {
                            int display = newScreen.NewScreenDisplay == -1 ? screenControl.Display : newScreen.NewScreenDisplay;
                            renderer.ActiveScreen[display] = newScreen.NewScreen;
                        }
                    }
                    ButtonState = buttonState;
                    break;
                // Train Control System controls
                case CabViewControlType.Orts_TCS:
                    if (!ReferenceEquals(locomotive, viewer.Simulator.PlayerLocomotive))
                        break;
                    int commandIndex = control.ControlType.Id - 1;
                    CommandLog tcsLog = BeginCabSimulationCommand();
                    locomotive.TrainControlSystem.TCSCommandButtonDown.TryGetValue(commandIndex, out bool currentValue);
                    bool buttonDown = UpdateCommandValue(1, buttonEventType, delta) > 0;
                    if (buttonDown != currentValue)
                        tcsLog.SetTcsButton(commandIndex, buttonDown, ControlDiscrete.ControlStyle is CabViewControlStyle.While_Pressed or CabViewControlStyle.Pressed);
                    locomotive.TrainControlSystem.TCSCommandSwitchOn.TryGetValue(commandIndex, out bool currentSwitchValue);
                    tcsLog.SetTcsSwitch(commandIndex, UpdateCommandValue(currentSwitchValue ? 1 : 0, buttonEventType, delta) > 0);
                    break;
                // Jindrich
                case CabViewControlType.Orts_CC_Selected_Speed:
                    if (locomotive.CruiseControl == null)
                        break;
                    float p = UpdateCommandValue(0, buttonEventType, delta);
                    if (p == 1)
                    {
                        viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(), () =>
                        {
                            locomotive.CruiseControl.SetSpeed(control.Parameter1);
                            locomotive.CruiseControl.SelectedSpeedPressed = true;
                        });
                    }
                    else if (p == 0 && locomotive.CruiseControl.SelectedSpeedPressed)
                    {
                        viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                            () => locomotive.CruiseControl.SelectedSpeedPressed = false);
                    }
                    break;
                case CabViewControlType.Orts_Selected_Speed_Regulator_Mode:
                    p = UpdateCommandValue(0, buttonEventType, delta);
                    if (control.ControlStyle == CabViewControlStyle.OnOff)
                    {
                        if (p == 1)
                        {
                            if (locomotive.CruiseControl.SpeedRegulatorMode == SpeedRegulatorMode.Manual)
                            {
                                viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                                    locomotive.CruiseControl.SpeedRegulatorModeIncrease);
                            }
                            else if (locomotive.CruiseControl.SpeedRegulatorMode == SpeedRegulatorMode.Auto)
                            {
                                viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                                    locomotive.CruiseControl.SpeedRegulatorModeDecrease);
                            }
                        }
                    }
                    else
                    {
                        if (p == 1)
                        {
                            viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                                locomotive.CruiseControl.SpeedRegulatorModeIncrease);
                        }
                        else if (p == -1)
                        {
                            viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                                locomotive.CruiseControl.SpeedRegulatorModeDecrease);
                        }
                    }
                    break;
                case CabViewControlType.Orts_Selected_Speed_Mode:
                    p = UpdateCommandValue(0, buttonEventType, delta);
                    if (p == 1)
                    {
                        viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                            locomotive.CruiseControl.SpeedSelectorModeStartIncrease);
                    }
                    else if (locomotive.CruiseControl.SpeedSelectorMode == SpeedSelectorMode.Start)
                    {
                        if (buttonEventType == GenericButtonEventType.Released)
                        {
                            viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                                locomotive.CruiseControl.SpeedSelectorModeStopIncrease);
                        }
                    }
                    else if (p == -1)
                    {
                        viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                            locomotive.CruiseControl.SpeedSelectorModeDecrease);
                    }
                    break;
                case CabViewControlType.Orts_Restricted_Speed_Zone_Active:
                    if (UpdateCommandValue(0, buttonEventType, delta) == 1)
                    {
                        viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                            locomotive.CruiseControl.ActivateRestrictedSpeedZone);
                    }
                    break;
                case CabViewControlType.Orts_Number_Of_Axes_Increase:
                    if (UpdateCommandValue(0, buttonEventType, delta) == 1)
                    {
                        viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                            locomotive.CruiseControl.NumerOfAxlesIncrease);
                    }
                    break;
                case CabViewControlType.Orts_Number_Of_Axes_Decrease:
                    if (UpdateCommandValue(0, buttonEventType, delta) == 1)
                    {
                        viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                            locomotive.CruiseControl.NumberOfAxlesDecrease);
                    }
                    break;
                case CabViewControlType.Orts_Selected_Speed_Selector:
                    p = UpdateCommandValue(0, buttonEventType, delta);
                    if (p != 0)
                    {
                        viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                            () => locomotive.CruiseControl.SpeedRegulatorSelectedSpeedChangeByMouse(p, control.ControlUnit == CabViewControlUnit.Km_Per_Hour, (float)control.ScaleRangeMax));
                    }
                    break;
                case CabViewControlType.Orts_Selected_Speed_Maximum_Acceleration:
                    p = UpdateCommandValue(0, buttonEventType, delta);
                    if (p != 0)
                    {
                        viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                            () => locomotive.CruiseControl.SpeedRegulatorMaxForceChangeByMouse(p, (float)control.ScaleRangeMax));
                    }
                    break;
                case CabViewControlType.Orts_Multi_Position_Controller:
                    {
                        foreach (MultiPositionController mpc in locomotive.MultiPositionControllers)
                        {
                            if (mpc.ControllerId == control.ControlId)
                            {
                                p = UpdateCommandValue(0, buttonEventType, delta);
                                if (mpc.StateChanged && p == 0 && buttonEventType == GenericButtonEventType.Down)
                                    continue;
                                viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(), () =>
                                {
                                    if (!mpc.StateChanged)
                                        mpc.StateChanged = true;
                                    if (p != 0 && locomotive.CruiseControl.SelectedMaxAccelerationPercent == 0 && locomotive.CruiseControl.DisableCruiseControlOnThrottleAndZeroForce &&
                                        locomotive.CruiseControl.ForceRegulatorAutoWhenNonZeroSpeedSelectedAndThrottleAtZero && locomotive.ThrottleController.CurrentValue == 0 &&
                                        locomotive.DynamicBrakeController.CurrentValue == 0 && locomotive.CruiseControl.SpeedRegulatorMode == SpeedRegulatorMode.Manual)
                                        locomotive.CruiseControl.SpeedRegulatorMode = SpeedRegulatorMode.Auto;
                                    if (p == 1)
                                    {
                                        if (mpc.ControllerBinding == CruiseControllerBinding.SelectedSpeed && locomotive.CruiseControl.ForceRegulatorAutoWhenNonZeroSpeedSelected)
                                        {
                                            locomotive.CruiseControl.SpeedRegulatorMode = SpeedRegulatorMode.Auto;
                                            locomotive.CruiseControl.SpeedSelectorMode = SpeedSelectorMode.On;
                                        }
                                        mpc.DoMovement(Movement.Forward);
                                    }
                                    if (p == -1)
                                        mpc.DoMovement(Movement.Backward);
                                    if (p == 0 && buttonEventType != GenericButtonEventType.Down)
                                    {
                                        mpc.DoMovement(Movement.Neutral);
                                        mpc.StateChanged = false;
                                    }
                                });
                            }
                        }
                        break;
                    }
                case CabViewControlType.Orts_CC_Speed_0:
                    {
                        viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                            () => locomotive.CruiseControl.SetSpeed(0, UpdateCommandValue(0, buttonEventType, delta) == 1, true));
                        break;
                    }
                case CabViewControlType.Orts_CC_Speed_Delta:
                    {
                        viewer.ApplyUnsupportedSimulationCommand(control.ControlType.CabViewControlType.ToString(),
                            () => locomotive.CruiseControl.SetSpeed(control.Parameter1, UpdateCommandValue(0, buttonEventType, delta) == 1, false));
                        break;
                    }
                case CabViewControlType.Orts_DistributedPower_MoveToFront:
                case CabViewControlType.Orts_DistributedPower_MoveToBack:
                case CabViewControlType.Orts_DistributedPower_Idle:
                case CabViewControlType.Orts_DistributedPower_Traction:
                case CabViewControlType.Orts_DistributedPower_Brake:
                case CabViewControlType.Orts_DistributedPower_Increase:
                case CabViewControlType.Orts_DistributedPower_Decrease:
                    if (!ReferenceEquals(locomotive, viewer.Simulator.PlayerLocomotive))
                        break;
                    float distributedPowerValue = UpdateCommandValue(ButtonState ? 1 : 0, buttonEventType, delta);
                    if (!ButtonState && distributedPowerValue != 0)
                    {
                        DistributedPowerAction action = control.ControlType.CabViewControlType switch
                        {
                            CabViewControlType.Orts_DistributedPower_MoveToFront => DistributedPowerAction.MoveToFront,
                            CabViewControlType.Orts_DistributedPower_MoveToBack => DistributedPowerAction.MoveToBack,
                            CabViewControlType.Orts_DistributedPower_Idle => DistributedPowerAction.Idle,
                            CabViewControlType.Orts_DistributedPower_Traction => DistributedPowerAction.Traction,
                            CabViewControlType.Orts_DistributedPower_Brake => DistributedPowerAction.DynamicBrake,
                            CabViewControlType.Orts_DistributedPower_Increase => DistributedPowerAction.Increase,
                            _ => DistributedPowerAction.Decrease,
                        };
                        BeginCabSimulationCommand().ChangeDistributedPower(action);
                    }
                    ButtonState = distributedPowerValue > 0;
                    break;
                case CabViewControlType.Orts_Eot_Comm_Test:
                    buttonState = UpdateCommandValue(ButtonState ? 1 : 0, buttonEventType, delta) > 0;
                    if (!ButtonState && (ButtonState ? 1 : 0) != UpdateCommandValue(ButtonState ? 1 : 0, buttonEventType, delta))
                        viewer.Log.RequestEndOfTrainControl(EndOfTrainControl.CommTest, viewer.TakeOverReplayForLiveInput);
                    ButtonState = buttonState;
                    break;
                case CabViewControlType.Orts_Eot_Disarm:
                    buttonState = UpdateCommandValue(ButtonState ? 1 : 0, buttonEventType, delta) > 0;
                    if (!ButtonState && (ButtonState ? 1 : 0) != UpdateCommandValue(ButtonState ? 1 : 0, buttonEventType, delta))
                        viewer.Log.RequestEndOfTrainControl(EndOfTrainControl.Disarm, viewer.TakeOverReplayForLiveInput);
                    ButtonState = buttonState;
                    break;
                case CabViewControlType.Orts_Eot_Arm_Two_Way:
                    buttonState = UpdateCommandValue(ButtonState ? 1 : 0, buttonEventType, delta) > 0;
                    if (!ButtonState && (ButtonState ? 1 : 0) != UpdateCommandValue(ButtonState ? 1 : 0, buttonEventType, delta))
                        viewer.Log.RequestEndOfTrainControl(EndOfTrainControl.ArmTwoWay, viewer.TakeOverReplayForLiveInput);
                    ButtonState = buttonState;
                    break;
                case CabViewControlType.Orts_Eot_Emergency_Brake:
                    if (UpdateCommandValue(0, buttonEventType, delta) == 1)
                    {
                        if (locomotive.Train?.EndOfTrainDevice != null)
                        {
                            viewer.Log.RequestEndOfTrainControl(EndOfTrainControl.EmergencyBrake, viewer.TakeOverReplayForLiveInput);
                        }
                    }
                    break;
            }
        }

        /// <summary>
        /// Translates a percent value to a display index
        /// </summary>
        /// <param name="percent">Percent to be translated</param>
        /// <returns>The calculated display index by the Control's Values</returns>
        protected int PercentToIndex(float percent)
        {
            int index = 0;

            if (percent > 1)
                percent /= 100f;

            if (ControlDiscrete.ScaleRangeMin != ControlDiscrete.ScaleRangeMax && !(ControlDiscrete.ScaleRangeMin == 0 && ControlDiscrete.ScaleRangeMax == 0))
                percent = MathHelper.Clamp(percent, (float)ControlDiscrete.ScaleRangeMin, (float)ControlDiscrete.ScaleRangeMax);

            if (ControlDiscrete.Values.Count > 1)
            {
                try
                {
                    float val = ControlDiscrete.Values[0] <= ControlDiscrete.Values[^1] ?
                        ControlDiscrete.Values.Last(v => (float)v <= percent + 0.00001) : ControlDiscrete.Values.First(v => (float)v <= percent + 0.00001);
                    index = ControlDiscrete.Values.IndexOf(val);
                }
                catch (Exception ex) when (ex is Exception)
                {
                    var val = ControlDiscrete.Values.Min();
                    index = ControlDiscrete.Values.IndexOf(val);
                }
            }
            else if (ControlDiscrete.ScaleRangeMax != ControlDiscrete.ScaleRangeMin)
            {
                index = (int)(percent / (ControlDiscrete.ScaleRangeMax - ControlDiscrete.ScaleRangeMin) * ControlDiscrete.FramesCount);
            }

            return index;
        }
    }
}
