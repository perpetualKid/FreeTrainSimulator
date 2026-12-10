// COPYRIGHT 2009, 2010, 2011, 2012, 2013, 2014 by the Open Rails project.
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
using System.Collections.Generic;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;

using Microsoft.Xna.Framework;

using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;

namespace Orts.ActivityRunner.Viewer3D.RollingStock
{
    public class MSTSSteamLocomotiveViewer : MSTSLocomotiveViewer
    {
        private float color_Value;

        private MSTSSteamLocomotive SteamLocomotive => (MSTSSteamLocomotive)Car;

        private List<ParticleEmitterViewer> Cylinders = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Cylinders2 = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Cylinders11 = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Cylinders12 = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Cylinders21 = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Cylinders22 = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Cylinders31 = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Cylinders32 = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Cylinders41 = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Cylinders42 = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> CylinderSteamExhaust1 = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> CylinderSteamExhaust2 = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> CylinderSteamExhaust3 = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> CylinderSteamExhaust4 = new List<ParticleEmitterViewer>(); 
        private List<ParticleEmitterViewer> Blowdown = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Drainpipe = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Injectors1 = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Injectors2 = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Compressor = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Generator = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> SafetyValves = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Stack = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> Whistle = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> SmallEjector = new List<ParticleEmitterViewer>();
        private List<ParticleEmitterViewer> LargeEjector = new List<ParticleEmitterViewer>();

        public MSTSSteamLocomotiveViewer(Viewer viewer, MSTSSteamLocomotive car)
            : base(viewer, car)
        {
            // Now all the particle drawers have been setup, assign them textures based
            // on what emitters we know about.
            string steamTexture = viewer.Simulator.RouteFolder.ContentFolder.TextureFile("smokemain.ace");

            foreach (KeyValuePair<string, List<ParticleEmitterViewer>> emitter in ParticleDrawers)
            {
                if (emitter.Key.Equals("cylindersfx", StringComparison.OrdinalIgnoreCase)) // This parameter retained as legacy parameters only, ideally they should be removed eventually
                    Cylinders.AddRange(emitter.Value);
                else if (emitter.Key.Equals("cylinders2fx", StringComparison.OrdinalIgnoreCase)) // This parameter retained as legacy parameters only, ideally they should be removed eventually
                {
                    Cylinders2.AddRange(emitter.Value);
                    car.Cylinder2SteamEffects = true;
                }
                else if (emitter.Key.Equals("cylinders11fx", StringComparison.OrdinalIgnoreCase))
                {
                    Cylinders11.AddRange(emitter.Value);
                    car.CylinderAdvancedSteamEffects = true;
                }
                else if (emitter.Key.Equals("cylinders12fx", StringComparison.OrdinalIgnoreCase))
                    Cylinders12.AddRange(emitter.Value);
                else if (emitter.Key.Equals("cylinders21fx", StringComparison.OrdinalIgnoreCase))
                    Cylinders21.AddRange(emitter.Value);
                else if (emitter.Key.Equals("cylinders22fx", StringComparison.OrdinalIgnoreCase))
                    Cylinders22.AddRange(emitter.Value);
                else if (emitter.Key.Equals("cylinders31fx", StringComparison.OrdinalIgnoreCase))
                    Cylinders31.AddRange(emitter.Value);
                else if (emitter.Key.Equals("cylinders32fx", StringComparison.OrdinalIgnoreCase))
                    Cylinders32.AddRange(emitter.Value);
                else if (emitter.Key.Equals("cylinders41fx", StringComparison.OrdinalIgnoreCase))
                    Cylinders41.AddRange(emitter.Value);
                else if (emitter.Key.Equals("cylinders42fx", StringComparison.OrdinalIgnoreCase))
                    Cylinders42.AddRange(emitter.Value);
                else if (emitter.Key.Equals("cylindersteamexhaust1fx", StringComparison.OrdinalIgnoreCase))
                {
                    CylinderSteamExhaust1.AddRange(emitter.Value);
                    car.CylinderAdvancedSteamExhaustEffects = true;
                }
                else if (emitter.Key.Equals("cylindersteamexhaust2fx", StringComparison.OrdinalIgnoreCase))
                    CylinderSteamExhaust2.AddRange(emitter.Value);
                else if (emitter.Key.Equals("cylindersteamexhaust3fx", StringComparison.OrdinalIgnoreCase))
                    CylinderSteamExhaust3.AddRange(emitter.Value);
                else if (emitter.Key.Equals("cylindersteamexhaust4fx", StringComparison.OrdinalIgnoreCase))
                    CylinderSteamExhaust4.AddRange(emitter.Value);
                else if (emitter.Key.Equals("blowdownfx", StringComparison.OrdinalIgnoreCase))
                    Blowdown.AddRange(emitter.Value);
                else if (emitter.Key.Equals("drainpipefx", StringComparison.OrdinalIgnoreCase))        // Drainpipe was not used in MSTS, and has no control set up for it
                    Drainpipe.AddRange(emitter.Value);
                else if (emitter.Key.Equals("injectors1fx", StringComparison.OrdinalIgnoreCase))
                    Injectors1.AddRange(emitter.Value);
                else if (emitter.Key.Equals("injectors2fx", StringComparison.OrdinalIgnoreCase))
                    Injectors2.AddRange(emitter.Value);
                else if (emitter.Key.Equals("smallejectorfx", StringComparison.OrdinalIgnoreCase))
                    SmallEjector.AddRange(emitter.Value);
                else if (emitter.Key.Equals("largeejectorfx", StringComparison.OrdinalIgnoreCase))
                    LargeEjector.AddRange(emitter.Value);
                else if (emitter.Key.Equals("compressorfx", StringComparison.OrdinalIgnoreCase))
                    Compressor.AddRange(emitter.Value);
                else if (emitter.Key.Equals("generatorfx", StringComparison.OrdinalIgnoreCase))
                {
                    Generator.AddRange(emitter.Value);
                    car.GeneratorSteamEffects = true;
                }
                else if (emitter.Key.Equals("safetyvalvesfx", StringComparison.OrdinalIgnoreCase))
                    SafetyValves.AddRange(emitter.Value);
                else if (emitter.Key.Equals("stackfx", StringComparison.OrdinalIgnoreCase))
                    Stack.AddRange(emitter.Value);
                else if (emitter.Key.Equals("whistlefx", StringComparison.OrdinalIgnoreCase))
                    Whistle.AddRange(emitter.Value);
                foreach (var drawer in emitter.Value)
                    drawer.Initialize(steamTexture);
            }
        }

        /// <summary>
        /// Overrides the base method as steam locomotives have continuous reverser controls and so
        /// lacks the throttle interlock and warning in other locomotives. 
        /// </summary>
        protected override void ReverserControlForwards()
        {
            Viewer.TakeOverReplayForLiveInput();
            SteamLocomotive.StartReverseIncrease(null);
        }

        /// <summary>
        /// Overrides the base method as steam locomotives have continuous reverser controls and so
        /// lacks the throttle interlock and warning in other locomotives. 
        /// </summary>
        protected override void ReverserControlBackwards()
        {
            Viewer.TakeOverReplayForLiveInput();
            SteamLocomotive.StartReverseDecrease(null);
        }

        /// <summary>
        /// Overrides the base method as steam locomotives have only rudimentary gear boxes. 
        /// </summary>
        protected override void StartGearBoxIncrease()
        {
            Viewer.Log.RequestSteamGear(true, Viewer.TakeOverReplayForLiveInput);
        }

        protected override void StopGearBoxIncrease()
        {
        }

        protected override void StartGearBoxDecrease()
        {
            Viewer.Log.RequestSteamGear(false, Viewer.TakeOverReplayForLiveInput);
        }

        protected override void StopGearBoxDecrease()
        {
        }

        public override void RegisterUserCommandHandling()
        {
            // The base registers the virtual press handlers; steam also has release edges.
            DrivingKeys.AddSteamHandleRelease(UserCommand.ControlReverserForward, SteamHandleControl.Cutoff, SteamLocomotive.StopReverseIncrease);
            DrivingKeys.AddSteamHandleRelease(UserCommand.ControlReverserBackward, SteamHandleControl.Cutoff, SteamLocomotive.StopReverseDecrease);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlFiring, KeyEventType.KeyPressed, ToggleManualFiringCommand, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlAIFireOn, KeyEventType.KeyPressed, AIFireOnCommand, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlAIFireOff, KeyEventType.KeyPressed, AIFireOffCommand, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlAIFireReset, KeyEventType.KeyPressed, AIFireResetCommand, true);
            DrivingKeys.AddSteamHandle(UserCommand.ControlInjector1Increase, SteamHandleControl.Injector1, SteamLocomotive.StartInjector1Increase, SteamLocomotive.StopInjector1Increase);
            DrivingKeys.AddSteamHandle(UserCommand.ControlInjector1Decrease, SteamHandleControl.Injector1, SteamLocomotive.StartInjector1Decrease, SteamLocomotive.StopInjector1Decrease);
            DrivingKeys.AddSteamHandle(UserCommand.ControlInjector2Increase, SteamHandleControl.Injector2, SteamLocomotive.StartInjector2Increase, SteamLocomotive.StopInjector2Increase);
            DrivingKeys.AddSteamHandle(UserCommand.ControlInjector2Decrease, SteamHandleControl.Injector2, SteamLocomotive.StartInjector2Decrease, SteamLocomotive.StopInjector2Decrease);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlInjector1, KeyEventType.KeyPressed, ToggleInjector1Command, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlInjector2, KeyEventType.KeyPressed, ToggleInjector2Command, true);
            DrivingKeys.AddSteamHandle(UserCommand.ControlBlowerIncrease, SteamHandleControl.Blower, SteamLocomotive.StartBlowerIncrease, SteamLocomotive.StopBlowerIncrease);
            DrivingKeys.AddSteamHandle(UserCommand.ControlBlowerDecrease, SteamHandleControl.Blower, SteamLocomotive.StartBlowerDecrease, SteamLocomotive.StopBlowerDecrease);
            DrivingKeys.AddSteamHandle(UserCommand.ControlDamperIncrease, SteamHandleControl.Damper, SteamLocomotive.StartDamperIncrease, SteamLocomotive.StopDamperIncrease);
            DrivingKeys.AddSteamHandle(UserCommand.ControlDamperDecrease, SteamHandleControl.Damper, SteamLocomotive.StartDamperDecrease, SteamLocomotive.StopDamperDecrease);
            DrivingKeys.AddSteamHandle(UserCommand.ControlFireboxOpen, SteamHandleControl.FireboxDoor, SteamLocomotive.StartFireboxDoorIncrease, SteamLocomotive.StopFireboxDoorIncrease);
            DrivingKeys.AddSteamHandle(UserCommand.ControlFireboxClose, SteamHandleControl.FireboxDoor, SteamLocomotive.StartFireboxDoorDecrease, SteamLocomotive.StopFireboxDoorDecrease);
            DrivingKeys.AddSteamHandle(UserCommand.ControlFiringRateIncrease, SteamHandleControl.FiringRate, SteamLocomotive.StartFiringRateIncrease, SteamLocomotive.StopFiringRateIncrease);
            DrivingKeys.AddSteamHandle(UserCommand.ControlFiringRateDecrease, SteamHandleControl.FiringRate, SteamLocomotive.StartFiringRateDecrease, SteamLocomotive.StopFiringRateDecrease);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlFireShovelFull, KeyEventType.KeyPressed, FireShovelfullCommand, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlBlowdownValve, KeyEventType.KeyPressed, ToggleBlowdownValveCommand, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlCylinderCocks, KeyEventType.KeyPressed, ToggleCylinderCocksCommand, true);
            Viewer.UserCommandController.AddEvent(UserCommand.ControlCylinderCompound, KeyEventType.KeyPressed, ToggleCylinderCompoundCommand, true);
            if (SteamLocomotive.SmallEjectorControllerFitted)
            {
                DrivingKeys.AddSteamHandle(UserCommand.ControlSmallEjectorIncrease, SteamHandleControl.SmallEjector, SteamLocomotive.StartSmallEjectorIncrease, SteamLocomotive.StopSmallEjectorIncrease);
                DrivingKeys.AddSteamHandle(UserCommand.ControlSmallEjectorDecrease, SteamHandleControl.SmallEjector, SteamLocomotive.StartSmallEjectorDecrease, SteamLocomotive.StopSmallEjectorDecrease);
            }
            if (SteamLocomotive.LargeEjectorControllerFitted)
            {
                DrivingKeys.AddSteamHandle(UserCommand.ControlLargeEjectorIncrease, SteamHandleControl.LargeEjector, SteamLocomotive.StartLargeEjectorIncrease, SteamLocomotive.StopLargeEjectorIncrease);
                DrivingKeys.AddSteamHandle(UserCommand.ControlLargeEjectorDecrease, SteamHandleControl.LargeEjector, SteamLocomotive.StartLargeEjectorDecrease, SteamLocomotive.StopLargeEjectorDecrease);
            }

            base.RegisterUserCommandHandling();
        }

        public override void UnregisterUserCommandHandling()
        {
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlFiring, KeyEventType.KeyPressed, ToggleManualFiringCommand);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlAIFireOn, KeyEventType.KeyPressed, AIFireOnCommand);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlAIFireOff, KeyEventType.KeyPressed, AIFireOffCommand);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlAIFireReset, KeyEventType.KeyPressed, AIFireResetCommand);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlInjector1, KeyEventType.KeyPressed, ToggleInjector1Command);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlInjector2, KeyEventType.KeyPressed, ToggleInjector2Command);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlFireShovelFull, KeyEventType.KeyPressed, FireShovelfullCommand);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlBlowdownValve, KeyEventType.KeyPressed, ToggleBlowdownValveCommand);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlCylinderCocks, KeyEventType.KeyPressed, ToggleCylinderCocksCommand);
            Viewer.UserCommandController.RemoveEvent(UserCommand.ControlCylinderCompound, KeyEventType.KeyPressed, ToggleCylinderCompoundCommand);

            base.UnregisterUserCommandHandling();
        }

        private void FireShovelfullCommand()
        {
            Viewer.TakeOverReplayForLiveInput();
            Viewer.Log.RequestSteamFiremanAction(SteamFiremanAction.ShovelCoal);
        }

        private void ToggleBlowdownValveCommand()
        {
            Viewer.TakeOverReplayForLiveInput();
            Viewer.Log.ToggleSteamValve(SteamValve.Blowdown);
        }

        private void ToggleCylinderCocksCommand()
        {
            Viewer.TakeOverReplayForLiveInput();
            Viewer.Log.ToggleSteamValve(SteamValve.CylinderCocks);
        }

        private void ToggleCylinderCompoundCommand()
        {
            Viewer.TakeOverReplayForLiveInput();
            Viewer.Log.ToggleSteamValve(SteamValve.CompoundBypass);
        }
        private void ToggleInjector1Command()
        {
            Viewer.TakeOverReplayForLiveInput();
            Viewer.Log.ToggleSteamFiringControl(SteamFiringControl.Injector1);
        }

        private void ToggleInjector2Command()
        {
            Viewer.TakeOverReplayForLiveInput();
            Viewer.Log.ToggleSteamFiringControl(SteamFiringControl.Injector2);
        }

        private void ToggleManualFiringCommand()
        {
            Viewer.TakeOverReplayForLiveInput();
            Viewer.Log.ToggleSteamFiringControl(SteamFiringControl.ManualFiring);
        }

        private void AIFireOnCommand()
        {
            Viewer.TakeOverReplayForLiveInput();
            Viewer.Log.RequestSteamFiremanAction(SteamFiremanAction.StartAddingFuel);
        }

        private void AIFireOffCommand()
        {
            Viewer.TakeOverReplayForLiveInput();
            Viewer.Log.RequestSteamFiremanAction(SteamFiremanAction.StopAddingFuel);
        }

        private void AIFireResetCommand()
        {
            Viewer.TakeOverReplayForLiveInput();
            Viewer.Log.RequestSteamFiremanAction(SteamFiremanAction.Reset);
        }

        private protected override void ApplyLiveDirectionHandle(float value)
        {
            Viewer.TakeOverReplayForLiveInput();
            SteamLocomotive.SetCutoffPercent(value);
        }
        /// <summary>
        /// We are about to display a video frame.  Calculate positions for 
        /// animated objects, and add their primitives to the RenderFrame list.
        /// </summary>
        public override void PrepareFrame(RenderFrame frame, in ElapsedTime elapsedTime)
        {
            var car = Car as MSTSSteamLocomotive;
            car.StackCount = Stack.Count;

            foreach (var drawer in Cylinders)
                drawer.SetOutput(car.Cylinders1SteamVelocityMpS, car.Cylinders1SteamVolumeM3pS, car.Cylinder1ParticleDurationS);

            foreach (var drawer in Cylinders2)
                drawer.SetOutput(car.Cylinders2SteamVelocityMpS, car.Cylinders2SteamVolumeM3pS, car.Cylinder2ParticleDurationS);

            foreach (var drawer in Cylinders11)
                drawer.SetOutput(car.Cylinders1SteamVelocityMpS, car.Cylinders11SteamVolumeM3pS, car.Cylinder1ParticleDurationS);

            foreach (var drawer in Cylinders12)
                drawer.SetOutput(car.Cylinders2SteamVelocityMpS, car.Cylinders12SteamVolumeM3pS, car.Cylinder2ParticleDurationS);

            foreach (var drawer in Cylinders21)
                drawer.SetOutput(car.Cylinders1SteamVelocityMpS, car.Cylinders21SteamVolumeM3pS, car.Cylinder1ParticleDurationS);

            foreach (var drawer in Cylinders22)
                drawer.SetOutput(car.Cylinders2SteamVelocityMpS, car.Cylinders22SteamVolumeM3pS, car.Cylinder2ParticleDurationS);

            foreach (var drawer in Cylinders31)
                drawer.SetOutput(car.Cylinders1SteamVelocityMpS, car.Cylinders31SteamVolumeM3pS, car.Cylinder1ParticleDurationS);

            foreach (var drawer in Cylinders32)
                drawer.SetOutput(car.Cylinders2SteamVelocityMpS, car.Cylinders32SteamVolumeM3pS, car.Cylinder2ParticleDurationS);

            foreach (var drawer in Cylinders41)
                drawer.SetOutput(car.Cylinders1SteamVelocityMpS, car.Cylinders41SteamVolumeM3pS, car.Cylinder1ParticleDurationS);

            foreach (var drawer in Cylinders42)
                drawer.SetOutput(car.Cylinders2SteamVelocityMpS, car.Cylinders42SteamVolumeM3pS, car.Cylinder2ParticleDurationS);

            foreach (var drawer in Blowdown)
                drawer.SetOutput(car.BlowdownSteamVelocityMpS, car.BlowdownSteamVolumeM3pS, car.BlowdownParticleDurationS);

            foreach (var drawer in CylinderSteamExhaust1)
                drawer.SetOutput(car.CylinderSteamExhaustSteamVelocityMpS, car.CylinderSteamExhaust1SteamVolumeM3pS, car.CylinderSteamExhaustParticleDurationS);

            foreach (var drawer in CylinderSteamExhaust2)
                drawer.SetOutput(car.CylinderSteamExhaustSteamVelocityMpS, car.CylinderSteamExhaust2SteamVolumeM3pS, car.CylinderSteamExhaustParticleDurationS);

            foreach (var drawer in CylinderSteamExhaust3)
                drawer.SetOutput(car.CylinderSteamExhaustSteamVelocityMpS, car.CylinderSteamExhaust3SteamVolumeM3pS, car.CylinderSteamExhaustParticleDurationS);

            foreach (var drawer in CylinderSteamExhaust4)
                drawer.SetOutput(car.CylinderSteamExhaustSteamVelocityMpS, car.CylinderSteamExhaust4SteamVolumeM3pS, car.CylinderSteamExhaustParticleDurationS);

            // TODO: Drainpipe - Not used in either MSTS or OR - currently disabled by zero values set in SteamLocomotive file
            foreach (var drawer in Drainpipe)
                drawer.SetOutput(car.DrainpipeSteamVelocityMpS, car.DrainpipeSteamVolumeM3pS, car.DrainpipeParticleDurationS);

            foreach (var drawer in Injectors1)
                drawer.SetOutput(car.Injector1SteamVelocityMpS, car.Injector1SteamVolumeM3pS, car.Injector1ParticleDurationS);

            foreach (var drawer in Injectors2)
                drawer.SetOutput(car.Injector2SteamVelocityMpS, car.Injector2SteamVolumeM3pS, car.Injector2ParticleDurationS);

            foreach (var drawer in SmallEjector)
                drawer.SetOutput(car.SmallEjectorSteamVelocityMpS, car.SmallEjectorSteamVolumeM3pS, car.SmallEjectorParticleDurationS);

            foreach (var drawer in LargeEjector)
                drawer.SetOutput(car.LargeEjectorSteamVelocityMpS, car.LargeEjectorSteamVolumeM3pS, car.LargeEjectorParticleDurationS);

            foreach (var drawer in Compressor)
                drawer.SetOutput(car.CompressorSteamVelocityMpS, car.CompressorSteamVolumeM3pS, car.CompressorParticleDurationS);

            foreach (var drawer in Generator)
                drawer.SetOutput(car.GeneratorSteamVelocityMpS, car.GeneratorSteamVolumeM3pS, car.GeneratorParticleDurationS);

            foreach (var drawer in SafetyValves)
                drawer.SetOutput(car.SafetyValvesSteamVelocityMpS, car.SafetyValvesSteamVolumeM3pS, car.SafetyValvesParticleDurationS);

            foreach (var drawer in Stack)
            {
                color_Value = (float)car.SmokeColor.SmoothedValue;
                drawer.SetOutput((float)car.StackSteamVelocityMpS.SmoothedValue, car.StackSteamVolumeM3pS, car.StackParticleDurationS, new Color(color_Value, color_Value, color_Value));
            }

            foreach (var drawer in Whistle)
                drawer.SetOutput(car.WhistleSteamVelocityMpS, car.WhistleSteamVolumeM3pS, car.WhistleParticleDurationS);

            base.PrepareFrame(frame, elapsedTime);
        }
    }
}
