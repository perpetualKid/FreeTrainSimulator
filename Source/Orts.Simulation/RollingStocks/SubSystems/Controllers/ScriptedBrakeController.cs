// COPYRIGHT 2010, 2011, 2012, 2013 by the Open Rails project.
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

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Snapshots;
using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Common.DebugInfo;
using FreeTrainSimulator.Models.SaveState;

using Orts.Formats.Msts.Parsers;
using Orts.Scripting.Api;
using Orts.Simulation.RollingStocks.SubSystems.Brakes.MSTS;

namespace Orts.Simulation.RollingStocks.SubSystems.Controllers
{
    public class ScriptedBrakeController : IController, INameValueInformationProvider, ISaveStateApi<ControllerSaveState>
    {
        private protected readonly DetailInfoBase brakeInfo = new DetailInfoBase();
        private bool updateBrakeStatus;

        private protected readonly MSTSLocomotive locomotive;
        private readonly Simulator simulator;

        private string scriptName = "MSTS";
        private protected BrakeController script;
        private readonly List<IControllerNotch> notches = new List<IControllerNotch>();

        private bool emergencyBrakingPushButton;
        private bool tcsEmergencyBraking;
        private bool tcsFullServiceBraking;
        private bool overchargeButtonPressed;
        private bool quickReleaseButtonPressed;

        private TrainBrakeInteractionObservation trainBrakeStarted;
        private TrainBrakeInteractionObservation trainBrakeCompleted;
        private TrainBrakeCaptureState pendingTrainBrakeCapture;

        internal bool TrainBrakeCaptureSupported => this is ScriptedTrainBrakeController && script is MSTSBrakeController;
        internal bool BuiltInEngineBrake => this is ScriptedEngineBrakeController && script is MSTSBrakeController;
        internal bool UsesBuiltInBrakeScript => script is MSTSBrakeController;

        internal TrainBrakeMotionState CaptureJournalEngineBrakeMotion() => ((MSTSBrakeController)script).NotchController.CaptureBrakeMotion();

        internal void RestoreJournalEngineBrakeMotion(TrainBrakeMotionState motion)
        {
            MSTSNotchController controller = ((MSTSBrakeController)script).NotchController;
            controller.RestoreBrakeMotion(motion);
            CurrentValue = controller.CurrentValue;
            UpdateValue = controller.UpdateValue;
        }

        internal bool ReplayTrainBrakeActive => TrainBrakeCaptureSupported && trainBrakeStarted?.Header.ReplayOrigin == true;
        internal bool TrainBrakeInteractionActive => trainBrakeStarted != null || UpdateValue != 0;

        public bool EmergencyBraking => emergencyBrakingPushButton || tcsEmergencyBraking || BrakeController.IsEmergencyState(script.State);

        public bool EmergencyBrakingPushButton
        {
            get => emergencyBrakingPushButton;
            set
            {
                if (simulator.Confirmer != null)
                {
                    if (value && !emergencyBrakingPushButton && !tcsEmergencyBraking)
                        simulator.Confirmer.Confirm(CabControl.EmergencyBrake, CabSetting.On);
                    else if (!value && emergencyBrakingPushButton && !tcsEmergencyBraking)
                        simulator.Confirmer.Confirm(CabControl.EmergencyBrake, CabSetting.Off);
                }

                emergencyBrakingPushButton = value;
            }
        }

        public bool TCSEmergencyBraking
        {
            get => tcsEmergencyBraking;
            set
            {
                if (simulator.Confirmer != null)
                {
                    if (value && !emergencyBrakingPushButton && !tcsEmergencyBraking)
                        simulator.Confirmer.Confirm(CabControl.EmergencyBrake, CabSetting.On);
                    else if (!value && !emergencyBrakingPushButton && tcsEmergencyBraking)
                        simulator.Confirmer.Confirm(CabControl.EmergencyBrake, CabSetting.Off);
                }

                tcsEmergencyBraking = value;
            }
        }

        public bool TCSFullServiceBraking
        {
            get => tcsFullServiceBraking;
            set
            {
                if (simulator.Confirmer != null)
                {
                    if (value && !tcsFullServiceBraking)
                        simulator.Confirmer.Confirm(CabControl.TrainBrake, CabSetting.On);
                }

                tcsFullServiceBraking = value;
            }
        }

        public bool QuickReleaseButtonPressed
        {
            get => quickReleaseButtonPressed;
            set
            {
                if (simulator.Confirmer != null)
                {
                    if (value && !quickReleaseButtonPressed)
                        simulator.Confirmer.Confirm(CabControl.QuickRelease, CabSetting.On);
                    else if (!value && quickReleaseButtonPressed)
                        simulator.Confirmer.Confirm(CabControl.QuickRelease, CabSetting.Off);
                }

                quickReleaseButtonPressed = value;
            }
        }

        public bool OverchargeButtonPressed
        {
            get => overchargeButtonPressed;
            set
            {
                if (simulator.Confirmer != null)
                {
                    if (value && !overchargeButtonPressed)
                        simulator.Confirmer.Confirm(CabControl.Overcharge, CabSetting.On);
                    else if (!value && overchargeButtonPressed)
                        simulator.Confirmer.Confirm(CabControl.Overcharge, CabSetting.Off);
                }

                overchargeButtonPressed = value;
            }
        }

        public float MaxPressurePSI { get; set; }
        public float MaxOverchargePressurePSI { get; private set; }
        public float ReleaseRatePSIpS { get; private set; }
        public float QuickReleaseRatePSIpS { get; private set; }
        public float OverchargeEliminationRatePSIpS { get; private set; }
        public float SlowApplicationRatePSIpS { get; private set; }
        public float ApplyRatePSIpS { get; private set; }
        public float EmergencyRatePSIpS { get; private set; }
        public float FullServReductionPSI { get; private set; }
        public float MinReductionPSI { get; private set; }

        /// <summary>
        /// Needed for proper mouse operation in the cabview
        /// </summary>
        public float IntermediateValue { get { return script is MSTSBrakeController ? (script as MSTSBrakeController).NotchController.IntermediateValue : CurrentValue; } }

        /// <summary>
        /// Knowing actual notch and its change is needed for proper repeatability of mouse and RailDriver operation
        /// </summary>
        public int NotchIndex { get { return script is MSTSBrakeController ? (script as MSTSBrakeController).NotchController.NotchIndex : 0; } set { } }

        public ControllerState TrainBrakeControllerState
        {
            get
            {
                return script is MSTSBrakeController
                    ? notches.Count > 0 ? notches[NotchIndex].NotchStateType : ControllerState.Dummy
                    : script.State;
            }
        }

        private float oldValue;

        public float CurrentValue { get; set; }
        public float MinimumValue { get; set; }
        public float MaximumValue { get; set; }
        public float StepSize { get; set; }
        public float UpdateValue { get; set; }
        public double CommandStartTime { get; set; }

        public ScriptedBrakeController(MSTSLocomotive locomotive)
        {
            simulator = Simulator.Instance;
            this.locomotive = locomotive;

            MaxPressurePSI = 90;
            MaxOverchargePressurePSI = 95;
            ReleaseRatePSIpS = 5;
            QuickReleaseRatePSIpS = 10;
            OverchargeEliminationRatePSIpS = 0.036f;
            ApplyRatePSIpS = 2;
            SlowApplicationRatePSIpS = 1;
            EmergencyRatePSIpS = 10;
            FullServReductionPSI = 26;
            MinReductionPSI = 6;
        }

        protected ScriptedBrakeController(ScriptedBrakeController source, MSTSLocomotive locomotive)
        {
            ArgumentNullException.ThrowIfNull(source);

            simulator = Simulator.Instance;
            this.locomotive = locomotive;

            scriptName = source.scriptName;
            MaxPressurePSI = source.MaxPressurePSI;
            MaxOverchargePressurePSI = source.MaxOverchargePressurePSI;
            ReleaseRatePSIpS = source.ReleaseRatePSIpS;
            QuickReleaseRatePSIpS = source.QuickReleaseRatePSIpS;
            OverchargeEliminationRatePSIpS = source.OverchargeEliminationRatePSIpS;
            ApplyRatePSIpS = source.ApplyRatePSIpS;
            SlowApplicationRatePSIpS = source.SlowApplicationRatePSIpS;
            EmergencyRatePSIpS = source.EmergencyRatePSIpS;
            FullServReductionPSI = source.FullServReductionPSI;
            MinReductionPSI = source.MinReductionPSI;

            CurrentValue = source.CurrentValue;
            MinimumValue = source.MinimumValue;
            MaximumValue = source.MaximumValue;
            StepSize = source.StepSize;

            source.notches.ForEach((item) => { notches.Add(new MSTSNotch(item)); });

            Initialize();
        }

        public static ScriptedBrakeController From(ScriptedBrakeController source, MSTSLocomotive locomotive)
        {
            return source switch
            {
                ScriptedEngineBrakeController => new ScriptedEngineBrakeController(source, locomotive),
                ScriptedTrainBrakeController => new ScriptedTrainBrakeController(source, locomotive),
                ScriptedBrakeController => new ScriptedBrakeController(source, locomotive),
                _ => null,
            };
        }

        public void Parse(STFReader stf)
        {
            ArgumentNullException.ThrowIfNull(stf);
            Parse(stf.Tree.ToLower(), stf);
        }

        public void Parse(string lowercasetoken, STFReader stf)
        {
            ArgumentNullException.ThrowIfNull(stf);

            switch (lowercasetoken)
            {
                case "engine(trainbrakescontrollermaxsystempressure":
                case "engine(enginebrakescontrollermaxsystempressure":
                    MaxPressurePSI = stf.ReadFloatBlock(STFReader.Units.PressureDefaultPSI, null);
                    break;

                case "engine(ortstrainbrakescontrollermaxoverchargepressure":
                    MaxOverchargePressurePSI = stf.ReadFloatBlock(STFReader.Units.PressureDefaultPSI, null);
                    break;

                case "engine(trainbrakescontrollermaxreleaserate":
                case "engine(enginebrakescontrollermaxreleaserate":
                    ReleaseRatePSIpS = stf.ReadFloatBlock(STFReader.Units.PressureRateDefaultPSIpS, null);
                    break;

                case "engine(trainbrakescontrollermaxquickreleaserate":
                case "engine(enginebrakescontrollermaxquickreleaserate":
                    QuickReleaseRatePSIpS = stf.ReadFloatBlock(STFReader.Units.PressureRateDefaultPSIpS, null);
                    break;

                case "engine(ortstrainbrakescontrolleroverchargeeliminationrate":
                    OverchargeEliminationRatePSIpS = stf.ReadFloatBlock(STFReader.Units.PressureRateDefaultPSIpS, null);
                    break;

                case "engine(trainbrakescontrollermaxapplicationrate":
                case "engine(enginebrakescontrollermaxapplicationrate":
                    ApplyRatePSIpS = stf.ReadFloatBlock(STFReader.Units.PressureRateDefaultPSIpS, null);
                    break;

                case "engine(trainbrakescontrolleremergencyapplicationrate":
                case "engine(enginebrakescontrolleremergencyapplicationrate":
                    EmergencyRatePSIpS = stf.ReadFloatBlock(STFReader.Units.PressureRateDefaultPSIpS, null);
                    break;

                case "engine(trainbrakescontrollerfullservicepressuredrop":
                case "engine(enginebrakescontrollerfullservicepressuredrop":
                    FullServReductionPSI = stf.ReadFloatBlock(STFReader.Units.PressureDefaultPSI, null);
                    break;

                case "engine(trainbrakescontrollerminpressurereduction":
                case "engine(enginebrakescontrollerminpressurereduction":
                    MinReductionPSI = stf.ReadFloatBlock(STFReader.Units.PressureDefaultPSI, null);
                    break;

                case "engine(ortstrainbrakescontrollerslowapplicationrate":
                case "engine(ortsenginebrakescontrollerslowapplicationrate":
                    SlowApplicationRatePSIpS = stf.ReadFloatBlock(STFReader.Units.PressureRateDefaultPSIpS, null);
                    break;

                case "engine(enginecontrollers(brake_train":
                case "engine(enginecontrollers(brake_engine":
                case "engine(enginecontrollers(brake_brakeman":
                    stf.MustMatch("(");
                    MinimumValue = stf.ReadFloat(STFReader.Units.None, null);
                    MaximumValue = stf.ReadFloat(STFReader.Units.None, null);
                    StepSize = stf.ReadFloat(STFReader.Units.None, null);
                    CurrentValue = stf.ReadFloat(STFReader.Units.None, null);
                    string token = stf.ReadItem(); // s/b numnotches
                    if (!string.Equals(token, "NumNotches", StringComparison.OrdinalIgnoreCase)) // handle error in gp38.eng where extra parameter provided before NumNotches statement 
                        stf.ReadItem();
                    stf.MustMatch("(");
                    stf.ReadInt(null);
                    stf.ParseBlock(new STFReader.TokenProcessor[] {
                        new STFReader.TokenProcessor("notch", ()=>{
                            stf.MustMatch("(");
                            float value = stf.ReadFloat(STFReader.Units.None, null);
                            int smooth = stf.ReadInt(null);
                            string type = stf.ReadString();
                            notches.Add(new MSTSNotch(value, smooth, type, stf));
                            if (type != ")") stf.SkipRestOfBlock();
                        }),
                    });
                    break;

                case "engine(ortstrainbrakecontroller":
                case "engine(ortsenginebrakecontroller":
                    scriptName = stf.ReadStringBlock(null);
                    break;
            }
        }

        public void Initialize()
        {
            if (scriptName != null && scriptName != "MSTS")
            {
                script = simulator.ScriptManager.Load(Path.Combine(Path.GetDirectoryName(locomotive.WagFilePath), "Script"), scriptName) as BrakeController;
            }
            if (script == null)
            {
                script = new MSTSBrakeController();
                (script as MSTSBrakeController).ForceControllerReleaseGraduated = simulator.UserSettings.GraduatedRelease;
            }

            // AbstractScriptClass
            script.ClockTime = () => (float)simulator.ClockTime;
            script.GameTime = () => (float)simulator.GameTime;
            script.PreUpdate = () => simulator.PreUpdate;
            script.DistanceM = () => locomotive.DistanceTravelled;
            script.SpeedMpS = () => Math.Abs(locomotive.SpeedMpS);
            script.Confirm = simulator.Confirmer.Confirm;
            script.Message = simulator.Confirmer.Message;
            script.SignalEvent = locomotive.SignalEvent;
            script.SignalEventToTrain = (evt) =>
            {
                if (locomotive.Train != null)
                {
                    locomotive.Train.SignalEvent(evt);
                }
            };

            // BrakeController
            script.EmergencyBrakingPushButton = () => EmergencyBrakingPushButton;
            script.TCSEmergencyBraking = () => TCSEmergencyBraking;
            script.TCSFullServiceBraking = () => TCSFullServiceBraking;
            script.QuickReleaseButtonPressed = () => QuickReleaseButtonPressed;
            script.OverchargeButtonPressed = () => OverchargeButtonPressed;
            script.IsLowVoltagePowerSupplyOn = () => locomotive.LocomotivePowerSupply.LowVoltagePowerSupplyOn;
            script.IsCabPowerSupplyOn = () => locomotive.LocomotivePowerSupply.CabPowerSupplyOn;

            script.MainReservoirPressureBar = () =>
            {
                return locomotive.Train != null ? (float)Pressure.Atmospheric.FromPSI(locomotive.MainResPressurePSI) : float.MaxValue;
            };
            script.MaxPressureBar = () => (float)Pressure.Atmospheric.FromPSI(MaxPressurePSI);
            script.MaxOverchargePressureBar = () => (float)Pressure.Atmospheric.FromPSI(MaxOverchargePressurePSI);
            script.ReleaseRateBarpS = () => (float)Rate.Pressure.FromPSIpS(ReleaseRatePSIpS);
            script.QuickReleaseRateBarpS = () => (float)Rate.Pressure.FromPSIpS(QuickReleaseRatePSIpS);
            script.OverchargeEliminationRateBarpS = () => (float)Rate.Pressure.FromPSIpS(OverchargeEliminationRatePSIpS);
            script.SlowApplicationRateBarpS = () => (float)Rate.Pressure.FromPSIpS(SlowApplicationRatePSIpS);
            script.ApplyRateBarpS = () => (float)Rate.Pressure.FromPSIpS(ApplyRatePSIpS);
            script.EmergencyRateBarpS = () => (float)Rate.Pressure.FromPSIpS(EmergencyRatePSIpS);
            script.FullServReductionBar = () => (float)Pressure.Atmospheric.FromPSI(FullServReductionPSI);
            script.MinReductionBar = () => (float)Pressure.Atmospheric.FromPSI(MinReductionPSI);
            script.CurrentValue = () => CurrentValue;
            script.MinimumValue = () => MinimumValue;
            script.MaximumValue = () => MaximumValue;
            script.StepSize = () => StepSize;
            script.UpdateValue = () => UpdateValue;
            script.Notches = () => notches;
            script.CruiseControlBrakeDemand = () => locomotive.CruiseControl != null ? locomotive.CruiseControl.TrainBrakePercent / 100 : 0;

            script.SetCurrentValue = (value) => CurrentValue = value;
            script.SetUpdateValue = (value) => UpdateValue = value;

            script.SetDynamicBrakeIntervention = (value) =>
            {
                // TODO: Set dynamic brake intervention instead of controller position
                // There are some issues that need to be identified and fixed before setting the intervention directly
                if (locomotive.DynamicBrakeController == null)
                    return;
                locomotive.DynamicBrakeChangeActiveState(value > 0);
                locomotive.DynamicBrakeController.SetValue(value);
            };

            script.Initialize();
            if (pendingTrainBrakeCapture != null)
            {
                RestoreTrainBrakeCapture(pendingTrainBrakeCapture);
                pendingTrainBrakeCapture = null;
            }
        }

        public void InitializeMoving()
        {
            script.InitializeMoving();
        }

        public float Update(double elapsedSeconds)
        {
            pendingTrainBrakeCapture = null;
            float result = script?.Update(elapsedSeconds) ?? 0;
            if (TrainBrakeCaptureSupported && trainBrakeStarted != null && ((MSTSBrakeController)script).NotchController.UpdateValue == 0)
                CompleteTrainBrakeInteraction(ContinuousInteractionEndReason.TargetReached);
            if (updateBrakeStatus)
            {
                UpdateBrakeStatus();
                updateBrakeStatus = false;
            }
            return result;
        }

        public (double pressurePSI, double epPressureBar) UpdatePressure(double pressurePSI, double epPressureBar, double elapsedClockSeconds)
        {
            if (script != null)
            {
                // Conversion is needed until the pressures of the brake system are converted to Pressure.Atmospheric.
                double pressureBar = Pressure.Atmospheric.FromPSI(pressurePSI);
                var result = script.UpdatePressure(pressureBar, epPressureBar, elapsedClockSeconds);
                pressurePSI = Pressure.Atmospheric.ToPSI(result.Item1);
                epPressureBar = result.Item2;
            }
            return (pressurePSI, epPressureBar);
        }

        public double UpdateEngineBrakePressure(double pressurePSI, double elapsedClockSeconds)
        {
            if (script != null)
            {
                // Conversion is needed until the pressures of the brake system are converted to Pressure.Atmospheric.
                double pressureBar = Pressure.Atmospheric.FromPSI(pressurePSI);
                pressureBar = script.UpdateEngineBrakePressure(pressureBar, elapsedClockSeconds);
                pressurePSI = Pressure.Atmospheric.ToPSI(pressureBar);
            }
            return pressurePSI;
        }

        public void SignalEvent(BrakeControllerEvent evt)
        {
            if (script != null)
            {
                pendingTrainBrakeCapture = null;
                PrepareTrainBrakeStart(evt, null, false);
                script.HandleEvent(evt);
                ObserveTrainBrakeEvent(evt);
            }
        }

        public void SignalEvent(BrakeControllerEvent evt, float? value)
        {
            if (script != null)
            {
                pendingTrainBrakeCapture = null;
                PrepareTrainBrakeStart(evt, value, true);
                script.HandleEvent(evt, value);
                ObserveTrainBrakeEvent(evt);
            }
            else
            {
                if (evt == BrakeControllerEvent.SetCurrentValue && value.HasValue)
                {
                    CurrentValue = value.Value;
                }
            }
        }

        public void StartIncrease()
        {
            SignalEvent(BrakeControllerEvent.StartIncrease);
        }

        public void StopIncrease()
        {
            SignalEvent(BrakeControllerEvent.StopIncrease);
        }

        public void StartDecrease()
        {
            SignalEvent(BrakeControllerEvent.StartDecrease);
        }

        public void StopDecrease()
        {
            SignalEvent(BrakeControllerEvent.StopDecrease);
        }

        public void StartIncrease(float? target)
        {
            SignalEvent(BrakeControllerEvent.StartIncrease, target);
        }

        public void StartDecrease(float? target, bool toZero = false)
        {
            if (toZero)
                SignalEvent(BrakeControllerEvent.StartDecreaseToZero, target);
            else
                SignalEvent(BrakeControllerEvent.StartDecrease, target);
        }

        /// <summary>
        /// Sets service-brake demand; values above 100 select the controller's full travel, including emergency.
        /// </summary>
        public float SetPercent(float percent)
        {
            if (percent > 100)
                SignalEvent(BrakeControllerEvent.SetCurrentValue, MaximumValue);
            else
                SignalEvent(BrakeControllerEvent.SetCurrentPercent, percent);
            return CurrentValue;
        }

        internal bool ValueWouldChange(float value) => script switch
        {
            MSTSBrakeController builtIn => builtIn.NotchController.ValueWouldChange(value),
            null => CurrentValue != value,
            // A custom script can mutate even when the requested value equals the reported handle value.
            _ => true,
        };

        public int SetValue(float value)
        {
            int oldNotch = NotchIndex;
            SignalEvent(BrakeControllerEvent.SetCurrentValue, value);

            int change = NotchIndex > oldNotch || CurrentValue > oldValue + 0.1f || CurrentValue == 1 && oldValue < 1
                ? 1 : NotchIndex < oldNotch || CurrentValue < oldValue - 0.1f || CurrentValue == 0 && oldValue > 0 ? -1 : 0;
            if (change != 0)
                oldValue = CurrentValue;
            return change;
        }

        public bool IsValid()
        {
            return script == null || script.IsValid();
        }

        public ControllerState State => script?.State ?? ControllerState.Dummy;

        public float ControllerValue => script?.StateFraction ?? float.NaN;

        public string GetStatus()
        {
            string status = script?.State.GetLocalizedDescription();
            string percentage = script?.StateFraction > -1 ? $"{script.StateFraction * 100:N0}%" : null;
            return FormatStrings.JoinIfNotEmpty(' ', status, percentage);
        }

        public InformationDictionary DetailInfo => GetBrakeStatus();

        public Dictionary<string, FormatOption> FormattingOptions => brakeInfo.FormattingOptions;

        public ValueTask<ControllerSaveState> Snapshot()
        {
            return ValueTask.FromResult(new ControllerSaveState() 
            { 
                ControllerType = ControllerType.BrakeController,
                CurrentValue = CurrentValue,
                EmergencyBrake = EmergencyBrakingPushButton,
                TcsEmergencyBrake = TCSEmergencyBraking,
                TcsFullServiceBrake = TCSFullServiceBraking,
                TrainBrakeCapture = CaptureTrainBrakeState(),
                PreviousNotchValue = oldValue,
            });
        }

        internal TrainBrakeCaptureState CaptureTrainBrakeState() => TrainBrakeCaptureSupported
            ? new TrainBrakeCaptureState(trainBrakeStarted,
                CaptureTrainBrakeObservation(trainBrakeStarted == null ? ContinuousInteractionPhase.Inactive : ContinuousInteractionPhase.Progress,
                    ContinuousInteractionEndReason.None), trainBrakeCompleted)
            : null;

        public ValueTask Restore(ControllerSaveState saveState)
        {
            ArgumentNullException.ThrowIfNull(saveState, nameof(saveState));

            saveState.TrainBrakeCapture?.Validate();
            if (saveState.TrainBrakeCapture != null && script != null)
            {
                if (!TrainBrakeCaptureSupported)
                    throw new NotSupportedException("Active train-brake capture requires the built-in MSTS controller.");
                ((MSTSBrakeController)script).NotchController.ValidateBrakeMotion(saveState.TrainBrakeCapture.Current.Motion);
            }
            SignalEvent(BrakeControllerEvent.SetCurrentValue, saveState.CurrentValue);
            oldValue = saveState.PreviousNotchValue;
            EmergencyBrakingPushButton = saveState.EmergencyBrake;
            TCSEmergencyBraking = saveState.TcsEmergencyBrake;
            TCSFullServiceBraking = saveState.TcsFullServiceBrake;

            trainBrakeStarted = null;
            trainBrakeCompleted = null;
            pendingTrainBrakeCapture = saveState.TrainBrakeCapture;
            if (pendingTrainBrakeCapture != null && script != null)
                RestoreTrainBrakeCapture(pendingTrainBrakeCapture);
            else if (pendingTrainBrakeCapture == null && TrainBrakeCaptureSupported)
            {
                MSTSNotchController controller = ((MSTSBrakeController)script).NotchController;
                controller.RestoreBrakeMotion(new TrainBrakeMotionState(controller.CurrentValue, controller.CurrentValue, controller.NotchIndex, 0, null, false));
                UpdateValue = 0;
            }

            return ValueTask.CompletedTask;
        }

        private void PrepareTrainBrakeStart(BrakeControllerEvent evt, float? value, bool hasValue)
        {
            if (!TrainBrakeCaptureSupported || trainBrakeStarted == null
                || evt is not BrakeControllerEvent.StartIncrease and not BrakeControllerEvent.StartDecrease and not BrakeControllerEvent.StartDecreaseToZero)
                return;
            MSTSNotchController controller = ((MSTSBrakeController)script).NotchController;
            float direction = evt == BrakeControllerEvent.StartIncrease ? 1 : -1;
            float? target = hasValue ? value : controller.MovementTarget;
            bool toZero = hasValue ? evt == BrakeControllerEvent.StartDecreaseToZero : controller.ToZero;
            TrainBrakeMotionState start = trainBrakeStarted.Motion;
            if (start.Direction != direction || start.Target != target || start.ToZero != toZero
                || trainBrakeStarted.Header.ReplayOrigin != (simulator.Log?.ExecutingReplay == true))
                CompleteTrainBrakeInteraction(ContinuousInteractionEndReason.Replaced);
        }

        private void ObserveTrainBrakeEvent(BrakeControllerEvent evt)
        {
            if (!TrainBrakeCaptureSupported)
                return;
            if (evt is BrakeControllerEvent.StartIncrease or BrakeControllerEvent.StartDecrease or BrakeControllerEvent.StartDecreaseToZero)
            {
                trainBrakeStarted ??= CaptureTrainBrakeObservation(ContinuousInteractionPhase.Started, ContinuousInteractionEndReason.None);
            }
            else if (evt is BrakeControllerEvent.StopIncrease or BrakeControllerEvent.StopDecrease)
            {
                CompleteTrainBrakeInteraction(ContinuousInteractionEndReason.Stopped);
            }
        }

        private TrainBrakeInteractionObservation CaptureTrainBrakeObservation(ContinuousInteractionPhase phase, ContinuousInteractionEndReason reason)
        {
            bool started = phase == ContinuousInteractionPhase.Started;
            bool inactive = phase == ContinuousInteractionPhase.Inactive;
            ContinuousInteractionHeader header = new ContinuousInteractionHeader(
                inactive ? Guid.Empty : started ? Guid.NewGuid() : trainBrakeStarted.Header.InteractionId,
                inactive || started ? simulator.ClockTime : trainBrakeStarted.Header.StartClock,
                simulator.ClockTime, phase,
                started ? simulator.Log?.ExecutingReplay == true : !inactive && trainBrakeStarted.Header.ReplayOrigin, reason);
            return new TrainBrakeInteractionObservation(header, ((MSTSBrakeController)script).NotchController.CaptureBrakeMotion());
        }

        private void CompleteTrainBrakeInteraction(ContinuousInteractionEndReason reason)
        {
            if (trainBrakeStarted == null)
                return;
            trainBrakeCompleted = CaptureTrainBrakeObservation(ContinuousInteractionPhase.Completed, reason);
            trainBrakeStarted = null;
        }

        internal void InterruptReplayTrainBrake()
        {
            if (!ReplayTrainBrakeActive)
                return;
            pendingTrainBrakeCapture = null;
            script.HandleEvent(BrakeControllerEvent.StopIncrease);
            CompleteTrainBrakeInteraction(ContinuousInteractionEndReason.ReplayTakeover);
        }

        internal void AdoptRestoredTrainBrakeForReplay()
        {
            // Transfer ownership only; retain the original start and the native motion already restored by the snapshot.
            ContinuousInteractionHeader start = trainBrakeStarted.Header;
            trainBrakeStarted = new TrainBrakeInteractionObservation(new ContinuousInteractionHeader(start.InteractionId, start.StartClock,
                start.CaptureClock, start.Phase, true, start.EndReason), trainBrakeStarted.Motion);
        }

        private void RestoreTrainBrakeCapture(TrainBrakeCaptureState capture)
        {
            if (!TrainBrakeCaptureSupported)
                throw new NotSupportedException("Active train-brake capture requires the built-in MSTS controller.");
            ArgumentNullException.ThrowIfNull(capture);
            capture.Validate();
            MSTSNotchController controller = ((MSTSBrakeController)script).NotchController;
            controller.RestoreBrakeMotion(capture.Current.Motion);
            CurrentValue = controller.CurrentValue;
            UpdateValue = controller.UpdateValue;
            trainBrakeStarted = capture.Started;
            trainBrakeCompleted = capture.Completed;
            if (trainBrakeStarted != null)
                controller.CommandStartTime = CommandStartTime = trainBrakeStarted.Header.StartClock;
        }

        private protected virtual void UpdateBrakeStatus()
        {
            brakeInfo["State"] = script?.State.GetLocalizedDescription();
            float fraction = script?.StateFraction ?? float.NaN;
            brakeInfo["Value"] = float.IsNaN(fraction) ? null : $"{fraction * 100:N0}%";
            brakeInfo["Status"] = FormatStrings.JoinIfNotEmpty(' ', brakeInfo["State"], brakeInfo["Value"]);
            brakeInfo["StatusShort"] = FormatStrings.JoinIfNotEmpty(' ', brakeInfo["State"].Max(string.IsNullOrEmpty(brakeInfo["Value"]) ? 20 : 5), brakeInfo["Value"]);
        }

        private InformationDictionary GetBrakeStatus()
        {
            updateBrakeStatus = true;
            return brakeInfo;
        }
    }

    public class ScriptedTrainBrakeController : ScriptedBrakeController
    {
        public ScriptedTrainBrakeController(MSTSLocomotive locomotive) :
            base(locomotive)
        { }

        internal ScriptedTrainBrakeController(ScriptedBrakeController source, MSTSLocomotive locomotive) :
            base(source, locomotive)
        { }
    }

    public class ScriptedEngineBrakeController : ScriptedBrakeController
    {
        public ScriptedEngineBrakeController(MSTSLocomotive locomotive) :
            base(locomotive)
        { }

        internal ScriptedEngineBrakeController(ScriptedBrakeController source, MSTSLocomotive locomotive) :
            base(source, locomotive)
        { }

        private protected override void UpdateBrakeStatus()
        {
            base.UpdateBrakeStatus();
            // If brake type is only a state, and no numerical fraction application is displayed in the HUD, then display Brake Cylinder (BC) pressure
            if (script == null || float.IsNaN(script.StateFraction)) // Test to see if a brake state only is present without a fraction of application, if no value, display BC pressure
            {
                if (locomotive.BrakeSystem is VacuumSinglePipe)
                {
                    if (locomotive.SteamEngineBrakeFitted)
                    {
                        brakeInfo["Value"] = $"{(int)(CurrentValue * 100):N0}%";
                        brakeInfo["Status"] = FormatStrings.JoinIfNotEmpty(' ', brakeInfo["State"], brakeInfo["Value"]);
                        brakeInfo["StatusShort"] = FormatStrings.JoinIfNotEmpty(' ', brakeInfo["State"].Max(5), brakeInfo["Value"]);
                    }
                    else
                    {
                        brakeInfo["BC"] = locomotive.BrakeSystem.BrakeInfo.DetailInfo["BC"];
                    }
                }
                else
                {
                    brakeInfo["BC"] = locomotive.BrakeSystem.BrakeInfo.DetailInfo["BC"];
                    brakeInfo["BailOff"] = locomotive.BailOff ? Simulator.Catalog.GetString("BailOff") : null;
                }
                // Fraction not found so display BC                
            }
            else
            {
                brakeInfo["BailOff"] = locomotive.BailOff ? Simulator.Catalog.GetString("BailOff") : null;
            }
        }
    }
}