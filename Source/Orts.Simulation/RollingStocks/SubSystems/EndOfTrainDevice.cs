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


using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Models.SaveState;

using Orts.Formats.Msts;
using Orts.Formats.Msts.Models;
using Orts.Formats.Msts.Parsers;
using Orts.Scripting.Api;
using Orts.Simulation.Physics;

namespace Orts.Simulation.RollingStocks.SubSystems
{
    public class EndOfTrainDevice : MSTSWagon
    {
        private readonly Simulator owningSimulator;
        private double? testEndsAt;
        private EndOfTrainLevel level;

        public float CommTestDelayS { get; private set; } = 5f;
        public float LocalTestDelayS { get; private set; } = 25f;

        public int ID { get; private set; }
        public EndOfTrainState State { get; set; }
        public bool EOTEmergencyBrakingOn { get; private set; }

        internal bool JournalBaselineReady => !testEndsAt.HasValue && !EOTEmergencyBrakingOn
            && (State is EndOfTrainState.Disarmed or EndOfTrainState.ArmNow or EndOfTrainState.ArmedTwoWay
                || (State == EndOfTrainState.Armed && level == EndOfTrainLevel.OneWay));

        public EndOfTrainDevice(string wagPath) : this(wagPath, null) { }

        internal EndOfTrainDevice(string wagPath, int? recordedId)
            : base(wagPath)
        {
            owningSimulator = Simulator.Instance;
            State = EndOfTrainState.Disarmed;
            ID = recordedId ?? StaticRandom.Next(0, 99999);
        }

        public override void Initialize()
        {
            base.Initialize();
        }

        public override void InitializeMoving()
        {
            base.InitializeMoving();
            InitializeLevel();
        }

        public void InitializeLevel()
        {
            switch (level)
            {
                case EndOfTrainLevel.OneWay:
                    State = EndOfTrainState.Armed;
                    break;
                case EndOfTrainLevel.TwoWay:
                    State = EndOfTrainState.ArmedTwoWay;
                    break;
                default:
                    break;
            }
        }

        public override void Update(double elapsedClockSeconds)
        {
            UpdateState();
            Train.Cars.Last().BrakeSystem.AngleCockBOpen = owningSimulator.PlayerLocomotive.Train == Train && State == EndOfTrainState.ArmedTwoWay &&
                (EOTEmergencyBrakingOn || BrakeController.IsEmergencyState(owningSimulator.PlayerLocomotive.TrainBrakeController.State));
            base.Update(elapsedClockSeconds);
        }

        private void UpdateState()
        {
            double now = owningSimulator.GameTime;
            switch (State)
            {
                case EndOfTrainState.CommTestOn:
                    if (now >= testEndsAt)
                    {
                        if (level == EndOfTrainLevel.TwoWay)
                        {
                            // The local test starts at comm expiry, even if an update arrives late.
                            testEndsAt += LocalTestDelayS;
                            State = EndOfTrainState.LocalTestOn;
                            goto case EndOfTrainState.LocalTestOn;
                        }

                        testEndsAt = null;
                        State = EndOfTrainState.Armed;
                    }
                    break;
                case EndOfTrainState.Armed:
                    // Older snapshots can contain this intermediate state on a two-way device.
                    if (level == EndOfTrainLevel.TwoWay)
                    {
                        testEndsAt = now + LocalTestDelayS;
                        State = EndOfTrainState.LocalTestOn;
                    }
                    break;
                case EndOfTrainState.LocalTestOn:
                    if (now >= testEndsAt)
                    {
                        testEndsAt = null;
                        State = EndOfTrainState.ArmNow;
                    }
                    break;
            }
        }

        public override void Parse(string lowercasetoken, STFReader stf)
        {
            ArgumentNullException.ThrowIfNull(stf);
            switch (lowercasetoken)
            {
                case "ortseot(level":
                    stf.MustMatch("(");
                    var eotLevel = stf.ReadString();
                    if (!EnumExtension.GetValue(eotLevel, out level))
                        STFException.TraceWarning(stf, "Skipped unknown EOT Level " + eotLevel);
                    break;
                default:
                    base.Parse(lowercasetoken, stf);
                    break;
            }
        }

        public override async ValueTask<TrainCarSaveState> Snapshot()
        {
            TrainCarSaveState saveState = await base.Snapshot().ConfigureAwait(false);

            EndOfTrainSaveState endOfTrainState = new EndOfTrainSaveState()
            {
                DeviceId = ID,
                EndOfTrainState = State,
            };

            return saveState with { EndOfTrainSaveState = endOfTrainState };
        }

        public override async ValueTask Restore([NotNull] TrainCarSaveState saveState)
        {
            await base.Restore(saveState).ConfigureAwait(false);
            ArgumentNullException.ThrowIfNull(saveState.EndOfTrainSaveState, nameof(saveState.EndOfTrainSaveState));

            ID = saveState.EndOfTrainSaveState.DeviceId;
            State = saveState.EndOfTrainSaveState.EndOfTrainState;

            // Snapshots do not carry timer progress, so an active test restarts on Resume.
            testEndsAt = State switch
            {
                EndOfTrainState.CommTestOn => owningSimulator.GameTime + CommTestDelayS,
                EndOfTrainState.LocalTestOn => owningSimulator.GameTime + LocalTestDelayS,
                _ => null,
            };
            if (Train != null)
                Train.EndOfTrainDevice = this;
        }

        public override void Copy(MSTSWagon source)
        {
            base.Copy(source);
            level = (source as EndOfTrainDevice)?.level ?? throw new InvalidCastException();
        }

        public float GetDataOf(CabViewControl cabViewControl)
        {
            ArgumentNullException.ThrowIfNull(cabViewControl);
            float data = 0;
            switch (cabViewControl.ControlType.CabViewControlType)
            {
                case CabViewControlType.Orts_Eot_Id:
                    data = ID;
                    break;
                case CabViewControlType.Orts_Eot_State_Display:
                    data = (float)(int)State;
                    break;
                case CabViewControlType.Orts_Eot_Emergency_Brake:
                    data = EOTEmergencyBrakingOn ? 1 : 0;
                    break;
            }
            return data;
        }

        internal bool CanApplyControl(EndOfTrainControl control) => control switch
        {
            EndOfTrainControl.CommTest => State == EndOfTrainState.Disarmed && level is EndOfTrainLevel.OneWay or EndOfTrainLevel.TwoWay,
            EndOfTrainControl.Disarm => State != EndOfTrainState.Disarmed,
            EndOfTrainControl.ArmTwoWay => State == EndOfTrainState.ArmNow,
            EndOfTrainControl.EmergencyBrake => State == EndOfTrainState.ArmedTwoWay,
            _ => throw new ArgumentOutOfRangeException(nameof(control)),
        };

        internal void ApplyControl(EndOfTrainControl control, bool? emergencyEnabled)
        {
            switch (control)
            {
                case EndOfTrainControl.CommTest:
                    testEndsAt = owningSimulator.GameTime + CommTestDelayS;
                    State = EndOfTrainState.CommTestOn;
                    break;
                case EndOfTrainControl.Disarm:
                    testEndsAt = null;
                    State = EndOfTrainState.Disarmed;
                    break;
                case EndOfTrainControl.ArmTwoWay:
                    State = EndOfTrainState.ArmedTwoWay;
                    break;
                case EndOfTrainControl.EmergencyBrake:
                    EOTEmergencyBrakingOn = emergencyEnabled.Value;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(control));
            }
        }
    }
}