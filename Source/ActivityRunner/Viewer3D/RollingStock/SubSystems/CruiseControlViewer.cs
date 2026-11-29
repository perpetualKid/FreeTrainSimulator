// COPYRIGHT 2015 by the Open Rails project.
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

using FreeTrainSimulator.Common.Input;

using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems;

namespace Orts.ActivityRunner.Viewer3D.RollingStock.SubSystems
{
    public class CruiseControlViewer
    {
        private readonly MSTSLocomotive locomotive;
        private readonly CruiseControl cruiseControl;
        private readonly LiveDrivingKeyBindings drivingKeys;

        public CruiseControlViewer(Viewer viewer, MSTSLocomotive locomotive)
        {
            ArgumentNullException.ThrowIfNull(locomotive);
            drivingKeys = new LiveDrivingKeyBindings(viewer);
            this.locomotive = locomotive;
            this.cruiseControl = locomotive.CruiseControl;
        }

        public void RegisterUserCommandHandling()
        {
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorMaxAccelerationDecrease, cruiseControl.SpeedRegulatorMaxForceStartDecrease, cruiseControl.SpeedRegulatorMaxForceStopDecrease);
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorMaxAccelerationIncrease, cruiseControl.SpeedRegulatorMaxForceStartIncrease, cruiseControl.SpeedRegulatorMaxForceStopIncrease);
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorModeDecrease, KeyEventType.KeyPressed, cruiseControl.SpeedRegulatorModeDecrease);
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorModeIncrease, KeyEventType.KeyPressed, cruiseControl.SpeedRegulatorModeIncrease);
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorSelectedSpeedDecrease, cruiseControl.SpeedRegulatorSelectedSpeedStartDecrease, cruiseControl.SpeedRegulatorSelectedSpeedStopDecrease);
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorSelectedSpeedIncrease, cruiseControl.SpeedRegulatorSelectedSpeedStartIncrease, cruiseControl.SpeedRegulatorSelectedSpeedStopIncrease);
            drivingKeys.Add(UserCommand.ControlNumberOfAxlesDecrease, KeyEventType.KeyPressed, cruiseControl.NumberOfAxlesDecrease);
            drivingKeys.Add(UserCommand.ControlNumberOfAxlesDecrease, KeyEventType.KeyPressed, cruiseControl.NumerOfAxlesIncrease);
            drivingKeys.Add(UserCommand.ControlRestrictedSpeedZoneActive, KeyEventType.KeyPressed, cruiseControl.ActivateRestrictedSpeedZone);
            drivingKeys.Add(UserCommand.ControlCruiseControlModeIncrease, cruiseControl.SpeedSelectorModeStartIncrease, cruiseControl.SpeedSelectorModeStopIncrease);
            drivingKeys.Add(UserCommand.ControlCruiseControlModeDecrease, KeyEventType.KeyPressed, cruiseControl.SpeedSelectorModeDecrease);
            drivingKeys.Add(UserCommand.ControlTrainTypePaxCargo, KeyEventType.KeyReleased, locomotive.ChangeTrainTypePaxCargo);
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorSelectedSpeedToZero, KeyEventType.KeyReleased, ControlSpeedRegulatorSelectedSpeedToZero);
        }

        public void UnregisterUserCommandHandling()
        {
            drivingKeys.RemoveAll();
        }

        private void ControlSpeedRegulatorSelectedSpeedToZero() => cruiseControl.SetSpeed(0);
    }
}
