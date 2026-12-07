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
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Common.Xna;

using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D.RollingStock.CabView;
using Orts.ActivityRunner.Viewer3D.RollingStock.SubSystems;
using Orts.ActivityRunner.Viewer3D.Sound;
using Orts.Formats.Msts;
using Orts.Formats.Msts.Models;
using Orts.Simulation;
using Orts.Simulation.Activities;
using Orts.Simulation.Commanding;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Multiplayer.Messaging;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.World;

namespace Orts.ActivityRunner.Viewer3D.RollingStock
{
    public class MSTSLocomotiveViewer : MSTSWagonViewer
    {
        private readonly MSTSLocomotive locomotive;

        public bool HasCabRenderer { get; private set; }
        public bool Has3DCabRenderer { get; private set; }
        public CabRenderer CabRenderer { get; private set; }
        public CabViewer3D CabViewer3D { get; private set; }
        public CabRenderer CabRenderer3D { get; internal set; } //allow user to have different setting of .cvf file under CABVIEW3D

        private bool emergencyButtonPressed;

        private readonly CruiseControlViewer cruiseControlViewer;

        public MSTSLocomotiveViewer(Viewer viewer, MSTSLocomotive car)
            : base(viewer, car)
        {
            locomotive = car;

            if (locomotive.CabSoundFileName != null)
                LoadCarSound(Path.GetDirectoryName(locomotive.WagFilePath), locomotive.CabSoundFileName);

            if (locomotive.TrainControlSystem != null && locomotive.TrainControlSystem.Sounds.Count > 0)
            {
                foreach (var script in locomotive.TrainControlSystem.Sounds.Keys)
                {
                    try
                    {
                        Viewer.SoundProcess.AddSoundSources(script, new Collection<SoundSourceBase>() {
                            new SoundSource(locomotive, this, locomotive.TrainControlSystem.Sounds[script])});
                    }
                    catch (Exception error) when (error is Exception)
                    {
                        Trace.TraceInformation($"File {locomotive.TrainControlSystem.Sounds[script]} in script of locomotive of train {locomotive.Train.Name} : {error.Message}");
                    }
                }
            }
            if (locomotive.CruiseControl != null)
            {
                cruiseControlViewer = new CruiseControlViewer(viewer, locomotive);
            }
        }

        protected virtual void StartGearBoxIncrease()
        {
            if (locomotive.GearBoxController != null)
            {
                Viewer.TakeOverReplayForLiveInput();
                locomotive.StartGearBoxIncrease();
            }
        }

        protected virtual void StopGearBoxIncrease()
        {
            if (locomotive.GearBoxController != null)
            {
                Viewer.TakeOverReplayForLiveInput();
                locomotive.StopGearBoxIncrease();
            }
        }

        protected virtual void StartGearBoxDecrease()
        {
            if (locomotive.GearBoxController != null)
            {
                Viewer.TakeOverReplayForLiveInput();
                locomotive.StartGearBoxDecrease();
            }
        }

        protected virtual void StopGearBoxDecrease()
        {
            if (locomotive.GearBoxController != null)
            {
                Viewer.TakeOverReplayForLiveInput();
                locomotive.StopGearBoxDecrease();
            }
        }

        protected virtual void ReverserControlForwards()
        {
            if (locomotive.Direction != MidpointDirection.Forward
            && (locomotive.ThrottlePercent >= 1
            || Math.Abs(locomotive.SpeedMpS) > 1))
            {
                Viewer.Simulator.Confirmer.Warning(CabControl.Reverser, CabSetting.Warn1);
                return;
            }
            Viewer.TakeOverReplayForLiveInput();
            _ = new ReverserCommand(Viewer.Log, true);    // No harm in trying to engage Forward when already engaged.
        }

        protected virtual void ReverserControlBackwards()
        {
            if (locomotive.Direction != MidpointDirection.Reverse
            && (locomotive.ThrottlePercent >= 1
            || Math.Abs(locomotive.SpeedMpS) > 1))
            {
                Viewer.Simulator.Confirmer.Warning(CabControl.Reverser, CabSetting.Warn1);
                return;
            }
            Viewer.TakeOverReplayForLiveInput();
            _ = new ReverserCommand(Viewer.Log, false);    // No harm in trying to engage Reverse when already engaged.
        }

        /// <summary>
        /// A keyboard or mouse click has occurred. Read the UserInput
        /// structure to determine what was pressed.
        /// </summary>
        public override void HandleUserInput(in ElapsedTime elapsedTime)
        {
            //Debrief eval
            if (!emergencyButtonPressed && locomotive.EmergencyButtonPressed && locomotive.IsPlayerTrain)
            {
                if (Math.Abs(locomotive.SpeedMpS) == 0)
                    ActivityEvaluation.Instance.EmergencyButtonStopped++;
                else
                    ActivityEvaluation.Instance.EmergencyButtonMoving++;
                emergencyButtonPressed = true;
            }
            if (emergencyButtonPressed && !locomotive.EmergencyButtonPressed)
                emergencyButtonPressed = false;
        }

        public override void RegisterUserCommandHandling()
        {
            Viewer.UserCommandController.AddEvent(UserCommand.CameraToggleShowCab, KeyEventType.KeyPressed, ShowCabCommand, true);
            DrivingKeys.Add(UserCommand.DebugResetWheelSlip, KeyEventType.KeyPressed, DebugResetWheelSlipCommand);
            DrivingKeys.Add(UserCommand.DebugToggleAdvancedAdhesion, KeyEventType.KeyPressed, DebugToggleAdvancedAdhesionCommand);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlReverserForward, KeyEventType.KeyPressed, ReverserControlForwards, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlReverserBackward, KeyEventType.KeyPressed, ReverserControlBackwards, true);
            DrivingKeys.AddThrottle(UserCommand.ControlThrottleIncrease, (pressed, beforeChange) => locomotive.HandleLiveThrottleKey(true, pressed, beforeChange));
            DrivingKeys.AddThrottle(UserCommand.ControlThrottleDecrease, (pressed, beforeChange) => locomotive.HandleLiveThrottleKey(false, pressed, beforeChange));
            DrivingKeys.AddWithDeferredTakeover(UserCommand.ControlThrottleZero, KeyEventType.KeyPressed, locomotive.ThrottleToZero);
            DrivingKeys.AddRecoveryBrake(UserCommand.ControlTrainBrakeIncrease, locomotive.StartTrainBrakeIncrease, locomotive.StopTrainBrakeIncrease);
            DrivingKeys.AddRecoveryBrake(UserCommand.ControlTrainBrakeDecrease, locomotive.StartTrainBrakeDecrease, locomotive.StopTrainBrakeDecrease);
            DrivingKeys.Add(UserCommand.ControlTrainBrakeZero, KeyEventType.KeyPressed, locomotive.StartTrainBrakeZero, true);
            DrivingKeys.Add(UserCommand.ControlEngineBrakeIncrease, locomotive.StartEngineBrakeIncrease, locomotive.StopEngineBrakeIncrease);
            DrivingKeys.Add(UserCommand.ControlEngineBrakeDecrease, locomotive.StartEngineBrakeDecrease, locomotive.StopEngineBrakeDecrease);
            DrivingKeys.Add(UserCommand.ControlBrakemanBrakeIncrease, locomotive.StartBrakemanBrakeIncrease, locomotive.StopBrakemanBrakeIncrease);
            DrivingKeys.Add(UserCommand.ControlBrakemanBrakeDecrease, locomotive.StartBrakemanBrakeDecrease, locomotive.StopBrakemanBrakeDecrease);
            DrivingKeys.Add(UserCommand.ControlDynamicBrakeIncrease, locomotive.StartDynamicBrakeIncrease, locomotive.StopDynamicBrakeIncrease);
            DrivingKeys.Add(UserCommand.ControlDynamicBrakeDecrease, locomotive.StartDynamicBrakeDecrease, locomotive.StopDynamicBrakeDecrease);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlGearUp, KeyEventType.KeyPressed, StartGearBoxIncrease, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlGearDown, KeyEventType.KeyPressed, StartGearBoxDecrease, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlGearUp, KeyEventType.KeyReleased, StopGearBoxIncrease, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlGearDown, KeyEventType.KeyReleased, StopGearBoxDecrease, true);
            DrivingKeys.Add(UserCommand.ControlSteamHeatIncrease, locomotive.StartSteamHeatIncrease, locomotive.StopSteamHeatIncrease);
            DrivingKeys.Add(UserCommand.ControlSteamHeatDecrease, locomotive.StartSteamHeatDecrease, locomotive.StopSteamHeatDecrease);
            DrivingKeys.Add(UserCommand.ControlBailOff, BailOffOnCommand, BailOffOffCommand);
            DrivingKeys.Add(UserCommand.ControlInitializeBrakes, KeyEventType.KeyPressed, InitializeBrakesCommand);
            DrivingKeys.Add(UserCommand.ControlHandbrakeNone, KeyEventType.KeyPressed, HandbrakeNoneCommand);
            DrivingKeys.Add(UserCommand.ControlHandbrakeFull, KeyEventType.KeyPressed, HandbrakeFullCommand);
            DrivingKeys.Add(UserCommand.ControlRetainersOff, KeyEventType.KeyPressed, RetainersOffCommand);
            DrivingKeys.Add(UserCommand.ControlRetainersOn, KeyEventType.KeyPressed, RetainersOnCommand);
            DrivingKeys.Add(UserCommand.ControlBrakeHoseConnect, KeyEventType.KeyPressed, BrakeHoseConnectCommand);
            DrivingKeys.Add(UserCommand.ControlBrakeHoseDisconnect, KeyEventType.KeyPressed, BrakeHoseDisconnectCommand);
            DrivingKeys.Add(UserCommand.ControlEmergencyPushButton, KeyEventType.KeyPressed, EmergencyPushButtonCommand);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlEOTEmergencyBrake, KeyEventType.KeyPressed, EOTEmergencyBrakeCommand, true);
            DrivingKeys.Add(UserCommand.ControlSander, SanderOnCommand, SanderOffCommand);
            DrivingKeys.Add(UserCommand.ControlSanderToggle, KeyEventType.KeyPressed, SanderToogleCommand);
            DrivingKeys.Add(UserCommand.ControlWiper, KeyEventType.KeyPressed, WiperCommand);
            DrivingKeys.Add(UserCommand.ControlHorn, HornOnCommand, HornOffCommand);
            DrivingKeys.Add(UserCommand.ControlBell, BellOnCommand, BellOffCommand);
            DrivingKeys.Add(UserCommand.ControlBellToggle, KeyEventType.KeyPressed, BellToggleCommand);
            DrivingKeys.Add(UserCommand.ControlAlerter, AlerterOnCommand, AlerterOffCommand);
            DrivingKeys.Add(UserCommand.ControlHeadlightIncrease, KeyEventType.KeyPressed, HeadlightIncreaseCommand);
            DrivingKeys.Add(UserCommand.ControlHeadlightDecrease, KeyEventType.KeyPressed, HeadlightDecreaseCommand);
            DrivingKeys.Add(UserCommand.ControlLight, KeyEventType.KeyPressed, ToggleCabLightCommand);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlRefill, KeyEventType.KeyPressed, AttemptToRefillOrUnload, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlRefill, KeyEventType.KeyReleased, StopRefillingOrUnloading, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlDiscreteUnload, KeyEventType.KeyPressed, AttemptToRefillOrUnloadContainer, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlDiscreteUnload, KeyEventType.KeyReleased, StopRefillingOrUnloadingContainer, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlImmediateRefill, KeyEventType.KeyPressed, ImmediateRefill, true);
            DrivingKeys.Add(UserCommand.ControlWaterScoop, KeyEventType.KeyPressed, ToggleWaterScoopCommand);
            DrivingKeys.Add(UserCommand.ControlOdoMeterReset, ResetOdometerOnCommand, ResetOdometerOffCommand);
            DrivingKeys.Add(UserCommand.ControlOdoMeterDirection, KeyEventType.KeyPressed, ToggleOdometerDirectionCommand);
            DrivingKeys.Add(UserCommand.ControlCabRadio, KeyEventType.KeyPressed, CabRadioCommand);
            DrivingKeys.Add(UserCommand.ControlDieselHelper, KeyEventType.KeyPressed, ToggleHelpersEngineCommand);
            DrivingKeys.Add(UserCommand.ControlGenericItem1, KeyEventType.KeyPressed, ToggleGenericCommand1);
            DrivingKeys.Add(UserCommand.ControlGenericItem2, KeyEventType.KeyPressed, ToggleGenericCommand2);
            DrivingKeys.Add(UserCommand.ControlTCSGeneric1, TCSGenericCommand1On, TCSGenericCommand1Off);
            DrivingKeys.Add(UserCommand.ControlTCSGeneric2, TCSGenericCommand2On, TCSGenericCommand2Off);

            //Distributed power
            DrivingKeys.Add(UserCommand.ControlDistributedPowerMoveToFront, KeyEventType.KeyPressed, DistributedPowerMoveToFront);
            DrivingKeys.Add(UserCommand.ControlDistributedPowerMoveToBack, KeyEventType.KeyPressed, DistributedPowerMoveToBack);
            DrivingKeys.Add(UserCommand.ControlDistributedPOwerTraction, KeyEventType.KeyPressed, DistributedPowerTraction);
            DrivingKeys.Add(UserCommand.ControlDistributedPowerIdle, KeyEventType.KeyPressed, DistributedPowerIdle);
            DrivingKeys.Add(UserCommand.ControlDistributedPowerBrake, KeyEventType.KeyPressed, DistributedPowerBrake);
            DrivingKeys.Add(UserCommand.ControlDistributedIncrease, KeyEventType.KeyPressed, DistributedPowerIncrease);
            DrivingKeys.Add(UserCommand.ControlDistributedPowerDecrease, KeyEventType.KeyPressed, DistributedPowerDecrease);

            Viewer.UserCommandController.AddEvent(AnalogUserCommand.Light, LightSwitchCommand);
            Viewer.UserCommandController.AddEvent(AnalogUserCommand.Wiper, WiperSwitchCommand);
            Viewer.UserCommandController.AddEvent(AnalogUserCommand.Direction, DirectionHandleCommand);
            Viewer.UserCommandController.AddEvent(AnalogUserCommand.Throttle, ThrottleHandleCommand);
            Viewer.UserCommandController.AddEvent(AnalogUserCommand.DynamicBrake, DynamicBrakeHandleCommand);
            Viewer.UserCommandController.AddEvent(AnalogUserCommand.TrainBrake, TrainBrakeHandleCommand);
            Viewer.UserCommandController.AddEvent(AnalogUserCommand.EngineBrake, EngineBrakeHandleCommand);
            Viewer.UserCommandController.AddEvent(AnalogUserCommand.BailOff, BailOffHandleCommand);
            Viewer.UserCommandController.AddEvent(AnalogUserCommand.CabActivity, AlerterResetCommand);

            cruiseControlViewer?.RegisterUserCommandHandling();
            base.RegisterUserCommandHandling();
        }

        public override void UnregisterUserCommandHandling()
        {
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlEOTEmergencyBrake, KeyEventType.KeyPressed, EOTEmergencyBrakeCommand);
            Viewer.UserCommandController.RemoveEvent(UserCommand.CameraToggleShowCab, KeyEventType.KeyPressed, ShowCabCommand);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlReverserForward, KeyEventType.KeyPressed, ReverserControlForwards);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlReverserBackward, KeyEventType.KeyPressed, ReverserControlBackwards);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlGearUp, KeyEventType.KeyPressed, StartGearBoxIncrease);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlGearDown, KeyEventType.KeyPressed, StartGearBoxDecrease);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlGearUp, KeyEventType.KeyReleased, StopGearBoxIncrease);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlGearDown, KeyEventType.KeyReleased, StopGearBoxDecrease);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlRefill, KeyEventType.KeyPressed, AttemptToRefillOrUnload);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlRefill, KeyEventType.KeyReleased, StopRefillingOrUnloading);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlDiscreteUnload, KeyEventType.KeyPressed, AttemptToRefillOrUnloadContainer);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlDiscreteUnload, KeyEventType.KeyReleased, StopRefillingOrUnloadingContainer);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlImmediateRefill, KeyEventType.KeyPressed, ImmediateRefill);
            Viewer.UserCommandController.RemoveEvent(AnalogUserCommand.Light, LightSwitchCommand);
            Viewer.UserCommandController.RemoveEvent(AnalogUserCommand.Wiper, WiperSwitchCommand);
            Viewer.UserCommandController.RemoveEvent(AnalogUserCommand.Direction, DirectionHandleCommand);
            Viewer.UserCommandController.RemoveEvent(AnalogUserCommand.Throttle, ThrottleHandleCommand);
            Viewer.UserCommandController.RemoveEvent(AnalogUserCommand.DynamicBrake, DynamicBrakeHandleCommand);
            Viewer.UserCommandController.RemoveEvent(AnalogUserCommand.TrainBrake, TrainBrakeHandleCommand);
            Viewer.UserCommandController.RemoveEvent(AnalogUserCommand.EngineBrake, EngineBrakeHandleCommand);
            Viewer.UserCommandController.RemoveEvent(AnalogUserCommand.BailOff, BailOffHandleCommand);
            Viewer.UserCommandController.RemoveEvent(AnalogUserCommand.CabActivity, AlerterResetCommand);

            cruiseControlViewer?.UnregisterUserCommandHandling();

            base.UnregisterUserCommandHandling();
        }

        #region private event handlers
        // To be able to attach and detach from UserCommandController we need some actual instance
        // therefore can't use anonymous lambda
#pragma warning disable IDE0022 // Use block body for methods
        private void ShowCabCommand() => locomotive.ShowCab = !locomotive.ShowCab;
        private void DebugResetWheelSlipCommand() => locomotive.Train.SignalEvent(TrainEvent.ResetWheelSlip);
        private void DebugToggleAdvancedAdhesionCommand()
        {
            locomotive.Train.SignalEvent(TrainEvent.ResetWheelSlip);
            Viewer.UserSettings.AdvancedAdhesion = !Viewer.UserSettings.AdvancedAdhesion;
        }
        private void BailOffOnCommand() => _ = new BailOffCommand(Viewer.Log, true);
        private void BailOffOffCommand() => _ = new BailOffCommand(Viewer.Log, false);
        private void InitializeBrakesCommand() => _ = new InitializeBrakesCommand(Viewer.Log);
        private void HandbrakeNoneCommand() => _ = new HandbrakeCommand(Viewer.Log, false);
        private void HandbrakeFullCommand() => _ = new HandbrakeCommand(Viewer.Log, true);
        private void RetainersOffCommand() => _ = new RetainersCommand(Viewer.Log, false);
        private void RetainersOnCommand() => _ = new RetainersCommand(Viewer.Log, true);
        private void BrakeHoseConnectCommand() => _ = new BrakeHoseConnectCommand(Viewer.Log, true);
        private void BrakeHoseDisconnectCommand() => _ = new BrakeHoseConnectCommand(Viewer.Log, false);
        private void EmergencyPushButtonCommand() => _ = new EmergencyPushButtonCommand(Viewer.Log, !locomotive.EmergencyButtonPressed);
        private void EOTEmergencyBrakeCommand()
        {
            if (locomotive.Train.EndOfTrainDevice?.State != EndOfTrainState.ArmedTwoWay)
                return;

            Viewer.TakeOverReplayForLiveInput();
            _ = new ToggleEOTEmergencyBrakeCommand(Viewer.Log);
        }
        private void SanderOnCommand() => _ = new SanderCommand(Viewer.Log, true);
        private void SanderOffCommand() => _ = new SanderCommand(Viewer.Log, false);
        private void SanderToogleCommand() => _ = new SanderCommand(Viewer.Log, !locomotive.Sander);
        private void WiperCommand()
        {
            _ = new WipersCommand(Viewer.Log, !locomotive.Wiper);
            MultiPlayerManager.Broadcast(new TrainEventMessage() { TrainEvent = locomotive.Wiper ? TrainEvent.WiperOn : TrainEvent.WiperOff });
        }
        private void HornOnCommand() => _ = new HornCommand(Viewer.Log, true);
        private void HornOffCommand() => _ = new HornCommand(Viewer.Log, false);
        private void BellOnCommand() => _ = new BellCommand(Viewer.Log, true);
        private void BellOffCommand() => _ = new BellCommand(Viewer.Log, false);
        private void BellToggleCommand() => _ = new BellCommand(Viewer.Log, !locomotive.ManualBell);
        private void AlerterOnCommand() => _ = new AlerterCommand(Viewer.Log, true);
        private void AlerterOffCommand() => _ = new AlerterCommand(Viewer.Log, false);
        private void HeadlightIncreaseCommand()
        {
            _ = new HeadlightCommand(Viewer.Log, true);
            MultiPlayerManager.Broadcast(new TrainEventMessage()
            {
                TrainEvent = MSTSWagon.Headlight switch
                {
                    HeadLightState.HeadlightDimmed => TrainEvent.HeadlightDim,
                    HeadLightState.HeadlightOn => TrainEvent.HeadlightOn,
                    _ => TrainEvent.HeadlightOff,
                }
            });
        }
        private void HeadlightDecreaseCommand()
        {
            _ = new HeadlightCommand(Viewer.Log, false);
            MultiPlayerManager.Broadcast(new TrainEventMessage()
            {
                TrainEvent = MSTSWagon.Headlight switch
                {
                    HeadLightState.HeadlightOff => TrainEvent.HeadlightOff,
                    HeadLightState.HeadlightDimmed => TrainEvent.HeadlightDim,
                    _ => TrainEvent.HeadlightOn,
                }
            });
        }
        private void ToggleCabLightCommand() => _ = new ToggleCabLightCommand(Viewer.Log);
        private void ToggleWaterScoopCommand() => _ = new ToggleWaterScoopCommand(Viewer.Log);
        private void ResetOdometerOnCommand() => _ = new ResetOdometerCommand(Viewer.Log, true);
        private void ResetOdometerOffCommand() => _ = new ResetOdometerCommand(Viewer.Log, false);
        private void ToggleOdometerDirectionCommand() => _ = new ToggleOdometerDirectionCommand(Viewer.Log);
        private void CabRadioCommand() => _ = new CabRadioCommand(Viewer.Log, !locomotive.CabRadioOn);
        private void ToggleHelpersEngineCommand() => _ = new ToggleHelpersEngineCommand(Viewer.Log);
        private void ToggleGenericCommand1() => _ = new ToggleGenericItem1Command(Viewer.Log);
        private void ToggleGenericCommand2() => _ = new ToggleGenericItem2Command(Viewer.Log);
        private void TCSGenericCommand1On()
        {
            _ = new TCSButtonCommand(Viewer.Log, true, 0);
            locomotive.TrainControlSystem.TCSCommandSwitchOn.TryGetValue(0, out bool pressed);
            _ = new TCSSwitchCommand(Viewer.Log, !pressed, 0);
        }
        private void TCSGenericCommand1Off()
        {
            _ = new TCSButtonCommand(Viewer.Log, false, 0);
        }
        private void TCSGenericCommand2On()
        {
            _ = new TCSButtonCommand(Viewer.Log, true, 1);
            locomotive.TrainControlSystem.TCSCommandSwitchOn.TryGetValue(1, out bool pressed);
            _ = new TCSSwitchCommand(Viewer.Log, !pressed, 1);
        }
        private void TCSGenericCommand2Off()
        {
            _ = new TCSButtonCommand(Viewer.Log, false, 1);
        }
        private void DistributedPowerMoveToFront()
        {
            _ = new DistributedPowerMoveToFrontCommand(Viewer.Log);
        }
        private void DistributedPowerMoveToBack()
        {
            _ = new DistributedPowerMoveToBackCommand(Viewer.Log);
        }
        private void DistributedPowerTraction()
        {
            _ = new DistributedPowerTractionCommand(Viewer.Log);
        }
        private void DistributedPowerIdle()
        {
            _ = new DistributedPowerIdleCommand(Viewer.Log);
        }
        private void DistributedPowerBrake()
        {
            _ = new DistributedPowerDynamicBrakeCommand(Viewer.Log);
        }
        private void DistributedPowerIncrease()
        {
            _ = new DistributedPowerIncreaseCommand(Viewer.Log);
        }
        private void DistributedPowerDecrease()
        {
            _ = new DistributedPowerDecreaseCommand(Viewer.Log);
        }

        private void LightSwitchCommand(UserCommandArgs commandArgs, GameTime gameTime)
        {
            if (commandArgs is UserCommandArgs<int>)
            {
                Viewer.TakeOverReplayForLiveInput();
                // changing Headlight more than one step at a time doesn't work for some reason
                if (locomotive.Headlight < HeadLightState.HeadlightOn)
                {
                    locomotive.Headlight = locomotive.Headlight.Next();
                }
                if (locomotive.Headlight > HeadLightState.HeadlightOff)
                {
                    locomotive.Headlight = locomotive.Headlight.Previous();
                }
                locomotive.SignalEvent(locomotive.Headlight switch
                {
                    HeadLightState.HeadlightOff => TrainEvent.HeadlightOff,
                    HeadLightState.HeadlightDimmed => TrainEvent.HeadlightDim,
                    HeadLightState.HeadlightOn => TrainEvent.HeadlightOn,
                    _ => throw new NotImplementedException()
                });
                locomotive.SignalEvent(TrainEvent.LightSwitchToggle);
            }
        }

        private void WiperSwitchCommand(UserCommandArgs commandArgs, GameTime gameTime)
        {
            if (commandArgs is UserCommandArgs<int> switchCommandArgs)
            {
                bool enabled = switchCommandArgs.Value != 1;
                if (locomotive.Wiper != enabled)
                {
                    Viewer.TakeOverReplayForLiveInput();
                    locomotive.SignalEvent(enabled ? TrainEvent.WiperOn : TrainEvent.WiperOff);
                }
            }
        }

        private void DirectionHandleCommand(UserCommandArgs commandArgs, GameTime gameTime)
        {
            if (commandArgs is UserCommandArgs<float> handleCommandArgs)
            {
                ApplyLiveDirectionHandle(handleCommandArgs.Value);
            }
        }

        private protected virtual void ApplyLiveDirectionHandle(float value)
        {
            MidpointDirection direction = value > 50 ? MidpointDirection.Forward : value < -50 ? MidpointDirection.Reverse : MidpointDirection.N;
            if (locomotive.Direction != direction && locomotive.ThrottlePercent < 1)
            {
                Viewer.TakeOverReplayForLiveInput();
                locomotive.SetDirection(direction);
            }
        }

        private void ThrottleHandleCommand(UserCommandArgs commandArgs, GameTime gameTime)
        {
            if (commandArgs is UserCommandArgs<float> handleCommandArgs)
            {
                Viewer.TakeOverReplayForLiveInput();
                locomotive.SetThrottlePercentWithSound(handleCommandArgs.Value);
            }
        }

        private void DynamicBrakeHandleCommand(UserCommandArgs commandArgs, GameTime gameTime)
        {
            if (commandArgs is UserCommandArgs<float> handleCommandArgs && locomotive.CombinedControlType != CombinedControl.ThrottleAir &&
                locomotive.DynamicBrakeController != null && locomotive.ThrottlePercent == 0)
            {
                Viewer.TakeOverReplayForLiveInput();
                locomotive.SetDynamicBrakePercentWithSound(handleCommandArgs.Value);
            }
        }

        private void TrainBrakeHandleCommand(UserCommandArgs commandArgs, GameTime gameTime)
        {
            if (commandArgs is UserCommandArgs<float> handleCommandArgs && float.IsFinite(handleCommandArgs.Value) && locomotive.TrainBrakeController?.IsValid() == true)
            {
                Viewer.TakeOverReplayForLiveInput();
                Viewer.Log.MarkReplayHistoryUnavailable();
                locomotive.SetTrainBrakePercent(handleCommandArgs.Value);
            }
        }

        private void EngineBrakeHandleCommand(UserCommandArgs commandArgs, GameTime gameTime)
        {
            if (commandArgs is UserCommandArgs<float> handleCommandArgs && locomotive.EngineBrakeController != null)
            {
                Viewer.TakeOverReplayForLiveInput();
                locomotive.SetEngineBrakePercent(handleCommandArgs.Value);
            }
        }

        private void BailOffHandleCommand(UserCommandArgs commandArgs, GameTime gameTime)
        {
            if (commandArgs is UserCommandArgs<bool> handleCommandArgs && locomotive.BailOff != handleCommandArgs.Value)
            {
                Viewer.TakeOverReplayForLiveInput();
                locomotive.SetBailOff(handleCommandArgs.Value);
            }
        }

        private void AlerterResetCommand(UserCommandArgs commandArgs, GameTime gameTime)
        {
            // RailDriver sends UserCommandArgs.Empty (a fresh, untyped argument) for cab activity.
            if (commandArgs?.GetType() == typeof(UserCommandArgs))
            {
                Viewer.TakeOverReplayForLiveInput();
                locomotive.AlerterReset();
            }
        }

#pragma warning restore IDE0022 // Use block body for methods
        #endregion

        /// <summary>
        /// We are about to display a video frame.  Calculate positions for 
        /// animated objects, and add their primitives to the RenderFrame list.
        /// </summary>
        public override void PrepareFrame(RenderFrame frame, in ElapsedTime elapsedTime)
        {
            if (Viewer.Camera.AttachedCar == this.MSTSWagon && Viewer.Camera.Style == CameraStyle.Cab3D)
            {
                if (CabViewer3D != null)
                    CabViewer3D.PrepareFrame(frame, elapsedTime);
            }

            // Wipers and bell animation
            wipers.UpdateLoop(locomotive.Wiper, elapsedTime);
            bell.UpdateLoop(locomotive.Bell, elapsedTime, trainCarShape.SharedShape.CustomAnimationFPS);
            item1Continuous.UpdateLoop(locomotive.GenericItem1, elapsedTime, trainCarShape.SharedShape.CustomAnimationFPS);
            item2Continuous.UpdateLoop(locomotive.GenericItem2, elapsedTime, trainCarShape.SharedShape.CustomAnimationFPS);

            // Draw 2D CAB View - by GeorgeS
            if (Viewer.Camera.AttachedCar == this.MSTSWagon &&
                Viewer.Camera.Style == CameraStyle.Cab)
            {
                if (CabRenderer != null)
                    CabRenderer.PrepareFrame(frame, elapsedTime);
            }

            base.PrepareFrame(frame, elapsedTime);
        }

        internal override void LoadForPlayer()
        {
            if (!HasCabRenderer)
            {
                if (locomotive.CabViews[CabViewType.Front]?.CVFFile != null && locomotive.CabViews[CabViewType.Front]?.CVFFile?.Views2D?.Count > 0)
                    CabRenderer = new CabRenderer(Viewer, locomotive);
                HasCabRenderer = true;
            }
            if (!Has3DCabRenderer)
            {
                if (locomotive.CabViewpoints != null)
                {
                    try
                    {
                        CabViewer3D = new CabViewer3D(Viewer, this.locomotive, this);
                        Has3DCabRenderer = true;
                    }
                    catch (Exception error) when (error is Exception)
                    {
                        Trace.TraceWarning("Could not load 3D cab. {0}", error);
                    }
                }
            }
        }

        internal override void Mark()
        {
            CabRenderer?.Mark();
            CabRenderer3D?.Mark();
            CabViewer3D?.Mark();
            base.Mark();
        }

        /// <summary>
        /// Release sounds of TCS if any, but not for player locomotive
        /// </summary>
        public override void Unload()
        {
            if (locomotive.TrainControlSystem != null && locomotive.TrainControlSystem.Sounds.Count > 0)
                foreach (var script in locomotive.TrainControlSystem.Sounds.Keys)
                {
                    Viewer.SoundProcess.RemoveSoundSources(script);
                }
            base.Unload();
        }

        /// <summary>
        /// Finds the pickup point which is closest to the loco or tender that uses coal, water or diesel oil.
        /// Uses that pickup to refill the loco or tender.
        /// Not implemented yet:
        /// 1. allowing for the position of the intake on the wagon/loco.
        /// 2. allowing for the rate at with the pickup can supply.
        /// 3. refilling any but the first loco in the player's train.
        /// 4. refilling AI trains.
        /// 5. animation is in place, but the animated object should be able to swing into place first, then the refueling process begins.
        /// 6. currently ignores locos and tenders without intake points.
        /// The note below may not be accurate since I released a fix that allows the setting of both coal and water level for the tender to be set at start of activity(EK).
        /// Note that the activity class currently parses the initial level of diesel oil, coal and water
        /// but does not use it yet.
        /// Note: With the introduction of the  animated object, I implemented the RefillProcess class as a starter to allow outside classes to use, but
        /// to solve #5 above, its probably best that the processes below be combined in a common class so that both Shapes.cs and FuelPickup.cs can properly keep up with events(EK).
        /// </summary>
        #region Refill loco or tender from pickup points

        private WagonAndMatchingPickup MatchedWagonAndPickup;


        /// <summary>
        /// Holds data for an intake point on a wagon (e.g. tender) or loco and a pickup point which can supply that intake. 
        /// </summary>
        public class WagonAndMatchingPickup
        {
            public PickupObject Pickup;
            public MSTSWagon Wagon;
            public MSTSLocomotive SteamLocomotiveWithTender;
            public IntakePoint IntakePoint;

        }

        /// <summary>
        /// Scans the train's cars for intake points and the world files for pickup refilling points of the same type.
        /// (e.g. "fuelwater").
        /// TODO: Allow for position of intake point within the car. Currently all intake points are assumed to be at the back of the car.
        /// </summary>
        /// <param name="train"></param>
        /// <returns>a combination of intake point and pickup that are closest</returns>
        // <CJComment> Might be better in the MSTSLocomotive class, but can't see the World objects from there. </CJComment>
        private WagonAndMatchingPickup GetMatchingPickup(Train train, bool onlyUnload = false)
        {
            var worldFiles = Viewer.World.Scenery.WorldFiles;
            var shortestD2 = float.MaxValue;
            WagonAndMatchingPickup nearestPickup = null;
            float distanceFromFrontOfTrainM = 0f;
            int index = 0;
            ContainerHandlingStation containerStation = null;
            foreach (var car in train.Cars)
            {
                if (car is MSTSWagon)
                {
                    MSTSWagon wagon = (MSTSWagon)car;
                    foreach (var intake in wagon.IntakePointList)
                    {
                        // TODO Use the value calculated below
                        //if (intake.DistanceFromFrontOfTrainM == null)
                        //{
                        //    intake.DistanceFromFrontOfTrainM = distanceFromFrontOfTrainM + (wagon.LengthM / 2) - intake.OffsetM;
                        //}
                        foreach (var worldFile in worldFiles)
                        {
                            foreach (var pickup in worldFile.PickupList)
                            {
                                if ((wagon.FreightAnimations != null && (wagon.FreightAnimations.FreightType == pickup.PickupType ||
                                    wagon.FreightAnimations.FreightType == PickupType.None) &&
                                    intake.Type == pickup.PickupType)
                                 || (intake.Type == pickup.PickupType && intake.Type > PickupType.FreightSand && (wagon.WagonType == WagonType.Tender || wagon is MSTSLocomotive)))
                                {
                                    if (intake.Type == PickupType.Container)
                                    {
                                        if (!intake.Validity(onlyUnload, pickup, Viewer.Simulator.ContainerManager, wagon.FreightAnimations, out containerStation))
                                            continue;
                                    }

                                    VectorExtension.Transform(new Vector3(0, 0, -intake.OffsetM), car.WorldPosition.XNAMatrix, out Vector3 intakePosition);

                                    WorldLocation intakeLocation = new WorldLocation(car.WorldPosition.Tile, intakePosition.X, intakePosition.Y, -intakePosition.Z);

                                    float d2 = (float)WorldLocation.GetDistanceSquared(intakeLocation, pickup.WorldPosition.WorldLocation);
                                    if (intake.Type == PickupType.Container && containerStation != null &&
                                        (wagon.Train.FrontTrackNodeIndex == containerStation.TrackNode.Index ||
                                        wagon.Train.RearTrackNodeIndex == containerStation.TrackNode.Index) &&
                                        d2 < containerStation.MinZSpan * containerStation.MinZSpan)
                                    // for container it's enough if the intake is within the reachable range of the container crane
                                    {
                                        nearestPickup = new WagonAndMatchingPickup
                                        {
                                            Pickup = pickup,
                                            Wagon = wagon,
                                            IntakePoint = intake
                                        };
                                        return nearestPickup;
                                    }
                                    if (d2 < shortestD2)
                                    {
                                        shortestD2 = d2;
                                        nearestPickup = new WagonAndMatchingPickup();
                                        nearestPickup.Pickup = pickup;
                                        nearestPickup.Wagon = wagon;
                                        if (wagon.WagonType == WagonType.Tender)
                                        {
                                            // Normal arrangement would be steam locomotive followed by the tender car.
                                            if (index > 0 && train.Cars[index - 1] is MSTSSteamLocomotive && !wagon.Flipped && !train.Cars[index - 1].Flipped)
                                                nearestPickup.SteamLocomotiveWithTender = train.Cars[index - 1] as MSTSLocomotive;
                                            // but after reversal point or turntable reversal order of cars is reversed too!
                                            else if (index < train.Cars.Count - 1 && train.Cars[index + 1] is MSTSSteamLocomotive && wagon.Flipped && train.Cars[index + 1].Flipped)
                                                nearestPickup.SteamLocomotiveWithTender = train.Cars[index + 1] as MSTSLocomotive;
                                            else if (index > 0 && train.Cars[index - 1] is MSTSSteamLocomotive)
                                                nearestPickup.SteamLocomotiveWithTender = train.Cars[index - 1] as MSTSLocomotive;
                                            else if (index < train.Cars.Count - 1 && train.Cars[index + 1] is MSTSSteamLocomotive)
                                                nearestPickup.SteamLocomotiveWithTender = train.Cars[index + 1] as MSTSLocomotive;
                                        }
                                        nearestPickup.IntakePoint = intake;
                                    }
                                }
                            }
                        }
                    }
                    distanceFromFrontOfTrainM += wagon.CarLengthM;
                }
                index++;
            }
            return nearestPickup;
        }

        /// <summary>
        /// Returns 
        /// TODO Allow for position of intake point within the car. Currently all intake points are assumed to be at the back of the car.
        /// </summary>
        /// <param name="match"></param>
        /// <returns></returns>
        private float GetDistanceToM(WagonAndMatchingPickup match)
        {
            VectorExtension.Transform(new Vector3(0, 0, -match.IntakePoint.OffsetM), match.Wagon.WorldPosition.XNAMatrix, out Vector3 intakePosition);

            var intakeLocation = new WorldLocation(match.Wagon.WorldPosition.Tile, intakePosition.X, intakePosition.Y, -intakePosition.Z);

            return (float)Math.Sqrt(WorldLocation.GetDistanceSquared(intakeLocation, match.Pickup.WorldPosition.WorldLocation));
        }

        /// <summary>
        // This process is tied to the Shift T key combination
        // The purpose of is to perform immediate refueling without having to pull up alongside the fueling station.
        /// </summary>
        public void ImmediateRefill()
        {
            if (ApplyImmediateRefill(liveInput: true))
                _ = ImmediateRefillCommand.RecordAppliedRefill(Viewer.Log);
        }

        internal bool ApplyImmediateRefill() => ApplyImmediateRefill(liveInput: false);

        private bool ApplyImmediateRefill(bool liveInput)
        {
            MSTSLocomotive loco = this.locomotive;

            if (loco == null)
                return false;

            bool applied = false;
            foreach (var car in loco.Train.Cars)
            {
                // There is no need to check for the tender.  The MSTSSteamLocomotive is the primary key in the refueling process when using immediate refueling.
                // Electric locomotives may have steam heat boilers fitted, and they can refill these
                if (car is MSTSDieselLocomotive || car is MSTSSteamLocomotive || (car is MSTSElectricLocomotive && loco.IsSteamHeatFitted))
                {
                    if (liveInput && !applied)
                        Viewer.TakeOverReplayForLiveInput();
                    Viewer.Simulator.Confirmer.Message(ConfirmLevel.None, Viewer.Catalog.GetString("Refill: Immediate refill process selected, refilling immediately."));
                    (car as MSTSLocomotive).RefillImmediately();
                    applied = true;
                }
            }
            return applied;
        }


        public void AttemptToRefillOrUnloadContainer()
        {
            AttemptToRefillOrUnload(true);
        }

        public void AttemptToRefillOrUnload()
        {
            AttemptToRefillOrUnload(false);
        }

        /// <summary>
        /// Prompts if cannot refill yet, else starts continuous refilling.
        /// Tries to find the nearest supply (pickup point) which can refill the locos and tenders in the train.  
        /// </summary>
        public void AttemptToRefillOrUnload(bool onlyUnload)
        {
            if (MatchedWagonAndPickup != null && MatchedWagonAndPickup.Pickup.PickupType != PickupType.Container)
                return;

            MSTSLocomotive loco = this.locomotive;

            WagonAndMatchingPickup match = GetMatchingPickup(loco.Train, onlyUnload);
            if (match == null && !(loco is MSTSElectricLocomotive && loco.IsSteamHeatFitted))
                return;
            if (match == null)
            {
                Viewer.Simulator.Confirmer.Message(ConfirmLevel.None, Viewer.Catalog.GetString("Refill: Electric loco and no pickup. Command rejected"));
                return;
            }

            float distanceToPickupM = GetDistanceToM(match);
            ContainerHandlingStation containerStation = null;
            if (match.IntakePoint.LinkedFreightAnim is FreightAnimationDiscrete)
            // for container cranes handle distance management using Z span of crane
            {
                containerStation = Viewer.Simulator.ContainerManager.ContainerStations.Where(item => item.Key == match.Pickup.TrackItemIds.TrackDbItems[0]).Select(item => item.Value).First();
                if (distanceToPickupM > containerStation.MinZSpan)
                {
                    Simulator.Instance.Confirmer.Message(ConfirmLevel.None, Viewer.Catalog.GetString("Container crane: Distance to {0} supply is {1}.",
                        match.Pickup.PickupType.GetLocalizedDescription(), Viewer.Catalog.GetPluralString("{0} meter", "{0} meters", (long)(distanceToPickupM + 0.5f))));
                    return;
                }
            }
            else
            {
                distanceToPickupM -= 2.5f; // Deduct an extra 2.5 so that the tedious placement is less of an issue.
                if (distanceToPickupM > match.IntakePoint.WidthM / 2)
                {
                    Viewer.Simulator.Confirmer.Message(ConfirmLevel.None, Viewer.Catalog.GetString("Refill: Distance to {0} supply is {1}.",
                        match.Pickup.PickupType.GetLocalizedDescription(), Viewer.Catalog.GetPluralString("{0} meter", "{0} meters", (long)(distanceToPickupM + 1f))));
                    return;
                }
                if (distanceToPickupM <= match.IntakePoint.WidthM / 2)
                    MSTSWagon.RefillProcess.ActivePickupObjectUID = (int)match.Pickup.UiD;
            }
            if (loco.SpeedMpS != 0 && match.Pickup.SpeedRange.UpperLimit == 0f)
            {
                Viewer.Simulator.Confirmer.Message(ConfirmLevel.None, Viewer.Catalog.GetString("Refill: Loco must be stationary to refill {0}.",
                    match.Pickup.PickupType.GetLocalizedDescription()));
                return;
            }
            if (loco.SpeedMpS < match.Pickup.SpeedRange.LowerLimit)
            {
                Viewer.Simulator.Confirmer.Message(ConfirmLevel.None, Viewer.Catalog.GetString("Refill: Loco speed must exceed {0}.",
                    FormatStrings.FormatSpeedLimit(match.Pickup.SpeedRange.LowerLimit, Viewer.MilepostUnitsMetric)));
                return;
            }
            if (loco.SpeedMpS > match.Pickup.SpeedRange.UpperLimit)
            {
                double speedLimitMpH = Speed.MeterPerSecond.ToMpH(match.Pickup.SpeedRange.UpperLimit);
                Viewer.Simulator.Confirmer.Message(ConfirmLevel.None, Viewer.Catalog.GetString("Refill: Loco speed must not exceed {0}.",
                    FormatStrings.FormatSpeedLimit(match.Pickup.SpeedRange.UpperLimit, Viewer.MilepostUnitsMetric)));
                return;
            }
            if (match.Wagon is MSTSDieselLocomotive || match.Wagon is MSTSSteamLocomotive || match.Wagon is MSTSElectricLocomotive || (match.Wagon.WagonType == WagonType.Tender && match.SteamLocomotiveWithTender != null))
            {
                // Note: The tender contains the intake information, but the steam locomotive includes the controller information that is needed for the refueling process.

                float fraction = match.SteamLocomotiveWithTender != null
                    ? match.SteamLocomotiveWithTender.GetFilledFraction(match.Pickup.PickupType)
                    : match.Wagon.GetFilledFraction(match.Pickup.PickupType);

                // classical MSTS Freightanim, handled as usual

                if (fraction > 0.99)
                {
                    Viewer.Simulator.Confirmer.Message(ConfirmLevel.None, Viewer.Catalog.GetString("Refill: {0} supply now replenished.",
                        match.Pickup.PickupType.GetLocalizedDescription()));
                    return;
                }
                else
                {
                    TrainCar refillCar = match.SteamLocomotiveWithTender ?? (TrainCar)match.Wagon;
                    if (StartRefilling(match.Pickup, fraction, refillCar))
                    {
                        Viewer.TakeOverReplayForLiveInput();
                        MSTSWagon.RefillProcess.OkToRefill = true;
                        MatchedWagonAndPickup = match;
                    }
                }
            }
            else if (match.Wagon.FreightAnimations?.Animations?.Count > 0 && match.Wagon.FreightAnimations.Animations[0] is FreightAnimationContinuous)
            {
                // freight wagon animation
                float fraction = match.Wagon.GetFilledFraction(match.Pickup.PickupType);
                if (fraction > 0.99 && match.Pickup.Capacity.FeedRateKGpS >= 0)
                {
                    Viewer.Simulator.Confirmer.Message(ConfirmLevel.None, Viewer.Catalog.GetString("Refill: {0} supply now replenished.",
                        match.Pickup.PickupType.GetLocalizedDescription()));
                    return;
                }
                else if (fraction < 0.01 && match.Pickup.Capacity.FeedRateKGpS < 0)
                {
                    Viewer.Simulator.Confirmer.Message(ConfirmLevel.None, Viewer.Catalog.GetString("Unload: {0} fuel or freight now unloaded.",
                        match.Pickup.PickupType.GetLocalizedDescription()));
                    return;
                }
                else
                {
                    bool unload = match.Pickup.Capacity.FeedRateKGpS < 0;
                    if (match.Wagon.StartRefillingOrUnloading(match.Pickup, match.IntakePoint, fraction, unload))
                    {
                        Viewer.TakeOverReplayForLiveInput();
                        MSTSWagon.RefillProcess.OkToRefill = true;
                        MSTSWagon.RefillProcess.Unload = unload;
                        MatchedWagonAndPickup = match;
                    }
                }
            }
            else if (match.IntakePoint.LinkedFreightAnim is FreightAnimationDiscrete load)
            {
                // discrete freight wagon animation
                if (load.Loaded && !onlyUnload)
                {
                    Viewer.Simulator.Confirmer.Message(ConfirmLevel.None, Viewer.Catalog.GetString($"{match.Pickup.PickupType.GetLocalizedDescription()} now loaded."));
                    return;
                }
                else if (!load.Loaded && onlyUnload)
                {
                    Viewer.Simulator.Confirmer.Message(ConfirmLevel.None, Viewer.Catalog.GetString($"{match.Pickup.PickupType.GetLocalizedDescription()}"));
                    return;
                }

                if (!match.Wagon.TryStartContainerTransfer(containerStation, load, onlyUnload, Viewer.TakeOverReplayForLiveInput))
                    return;

                MSTSWagon.RefillProcess.ActivePickupObjectUID = (int)match.Pickup.UiD;
                MSTSWagon.RefillProcess.OkToRefill = true;
                MSTSWagon.RefillProcess.Unload = onlyUnload;
                MatchedWagonAndPickup = match;  // Save away for HandleUserInput() to use when key is released.
            }
        }

        /// <summary>
        /// Called by RefillCommand during replay.
        /// </summary>
        public void RefillChangeTo(float? target)
        {
            if (target.HasValue && !float.IsFinite(target.Value))
                throw new ArgumentOutOfRangeException(nameof(target));

            WagonAndMatchingPickup match = GetMatchingPickup(locomotive.Train) ?? throw new InvalidOperationException("Continuous refill replay cannot resolve its pickup.");
            MSTSLocomotive refillLocomotive = (match.SteamLocomotiveWithTender ?? match.Wagon as MSTSLocomotive) ?? throw new NotSupportedException("Continuous freight refill replay is not supported by this command.");
            MSTSNotchController controller = refillLocomotive.GetRefillController(match.Pickup.PickupType) ?? throw new NotSupportedException("Continuous refill replay cannot resolve a compatible controller.");
            controller.StartIncrease(target);
        }

        /// <summary>
        /// Starts a continuous increase in controlled value. This method also receives TrainCar car to process individual locomotives for refueling.
        /// </summary>
        /// <param name="type">Pickup point</param>
        public bool StartRefilling(PickupObject matchPickup, float fraction, TrainCar car)
        {
            MSTSNotchController controller = (car as MSTSLocomotive).GetRefillController(matchPickup.PickupType);

            if (controller == null)
            {
                Viewer.Simulator.Confirmer.Message(ConfirmLevel.Error, Viewer.Catalog.GetString("Incompatible pickup type"));
                return false;
            }
            (car as MSTSLocomotive).SetStepSize(matchPickup);
            controller.SetValue(fraction);
            controller.CommandStartTime = Viewer.Simulator.ClockTime;  // for Replay to use 
            Viewer.Simulator.Confirmer.Message(ConfirmLevel.Information, Viewer.Catalog.GetString("Starting refill"));
            controller.StartIncrease(controller.MaximumValue);
            return true;
        }

        /// <summary>
        /// Starts a continuous increase in controlled value.
        /// </summary>
        /// <param name="type">Pickup point</param>
        public void StartRefilling(PickupType type, float fraction)
        {
            MSTSNotchController controller = locomotive.GetRefillController(type);
            if (controller == null)
            {
                Viewer.Simulator.Confirmer.Message(ConfirmLevel.Error, Viewer.Catalog.GetString("Incompatible pickup type"));
                return;
            }
            controller.SetValue(fraction);
            controller.CommandStartTime = Viewer.Simulator.ClockTime;  // for Replay to use 
            Viewer.Simulator.Confirmer.Message(ConfirmLevel.Information, Viewer.Catalog.GetString("Starting refill"));
            controller.StartIncrease(controller.MaximumValue);
        }

        public void StopRefillingOrUnloadingContainer()
        {
            StopRefillingOrUnloading(true);
        }

        public void StopRefillingOrUnloading()
        {
            StopRefillingOrUnloading(true);
        }

        /// <summary>
        /// Ends a continuous increase in controlled value.
        /// </summary>
        public void StopRefillingOrUnloading(bool onlyUnload)
        {
            if (MatchedWagonAndPickup == null)
                return;
            if (MatchedWagonAndPickup.Pickup.PickupType == PickupType.Container)
                return;
            WagonAndMatchingPickup match = MatchedWagonAndPickup;
            MSTSNotchController controller;
            if (match.Wagon is MSTSElectricLocomotive || match.Wagon is MSTSDieselLocomotive || match.Wagon is MSTSSteamLocomotive || (match.Wagon.WagonType == WagonType.Tender && match.SteamLocomotiveWithTender != null))
            {
                controller = match.SteamLocomotiveWithTender != null
                    ? match.SteamLocomotiveWithTender.GetRefillController(MatchedWagonAndPickup.Pickup.PickupType)
                    : (match.Wagon as MSTSLocomotive).GetRefillController(MatchedWagonAndPickup.Pickup.PickupType);
            }
            else
            {
                controller = match.Wagon.WeightLoadController;
            }

            if (controller == null)
                throw new InvalidOperationException("An accepted refill has no controller.");
            Viewer.TakeOverReplayForLiveInput();
            if (controller == match.Wagon.WeightLoadController)
                match.Wagon.StopRefillingOrUnloading();
            else if (controller.UpdateValue >= 0)
                controller.StopIncrease();
            else
                controller.StopDecrease();
            MSTSWagon.RefillProcess.OkToRefill = false;
            MSTSWagon.RefillProcess.ActivePickupObjectUID = 0;
            MatchedWagonAndPickup = null;
            _ = new RefillCommand(Viewer.Log, controller.CurrentValue, controller.CommandStartTime);
        }
        #endregion
    } // Class LocomotiveViewer
}
