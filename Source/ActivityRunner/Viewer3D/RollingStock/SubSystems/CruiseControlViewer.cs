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
        private readonly Viewer viewer;
        private readonly MSTSLocomotive locomotive;
        private readonly CruiseControl cruiseControl;
        private readonly LiveDrivingKeyBindings drivingKeys;

        public CruiseControlViewer(Viewer viewer, MSTSLocomotive locomotive)
        {
            ArgumentNullException.ThrowIfNull(viewer);
            ArgumentNullException.ThrowIfNull(locomotive);
            this.viewer = viewer;
            drivingKeys = new LiveDrivingKeyBindings(viewer);
            this.locomotive = locomotive;
            this.cruiseControl = locomotive.CruiseControl;
        }

        public void RegisterUserCommandHandling()
        {
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorMaxAccelerationDecrease,
                Unsupported(UserCommand.ControlSpeedRegulatorMaxAccelerationDecrease, cruiseControl.SpeedRegulatorMaxForceStartDecrease),
                Unsupported(UserCommand.ControlSpeedRegulatorMaxAccelerationDecrease, cruiseControl.SpeedRegulatorMaxForceStopDecrease));
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorMaxAccelerationIncrease,
                Unsupported(UserCommand.ControlSpeedRegulatorMaxAccelerationIncrease, cruiseControl.SpeedRegulatorMaxForceStartIncrease),
                Unsupported(UserCommand.ControlSpeedRegulatorMaxAccelerationIncrease, cruiseControl.SpeedRegulatorMaxForceStopIncrease));
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorModeDecrease, KeyEventType.KeyPressed,
                Unsupported(UserCommand.ControlSpeedRegulatorModeDecrease, cruiseControl.SpeedRegulatorModeDecrease));
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorModeIncrease, KeyEventType.KeyPressed,
                Unsupported(UserCommand.ControlSpeedRegulatorModeIncrease, cruiseControl.SpeedRegulatorModeIncrease));
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorSelectedSpeedDecrease,
                Unsupported(UserCommand.ControlSpeedRegulatorSelectedSpeedDecrease, cruiseControl.SpeedRegulatorSelectedSpeedStartDecrease),
                Unsupported(UserCommand.ControlSpeedRegulatorSelectedSpeedDecrease, cruiseControl.SpeedRegulatorSelectedSpeedStopDecrease));
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorSelectedSpeedIncrease,
                Unsupported(UserCommand.ControlSpeedRegulatorSelectedSpeedIncrease, cruiseControl.SpeedRegulatorSelectedSpeedStartIncrease),
                Unsupported(UserCommand.ControlSpeedRegulatorSelectedSpeedIncrease, cruiseControl.SpeedRegulatorSelectedSpeedStopIncrease));
            drivingKeys.Add(UserCommand.ControlNumberOfAxlesDecrease, KeyEventType.KeyPressed,
                Unsupported(UserCommand.ControlNumberOfAxlesDecrease, cruiseControl.NumberOfAxlesDecrease));
            drivingKeys.Add(UserCommand.ControlNumberOfAxlesIncrease, KeyEventType.KeyPressed,
                Unsupported(UserCommand.ControlNumberOfAxlesIncrease, cruiseControl.NumerOfAxlesIncrease));
            drivingKeys.Add(UserCommand.ControlRestrictedSpeedZoneActive, KeyEventType.KeyPressed,
                Unsupported(UserCommand.ControlRestrictedSpeedZoneActive, cruiseControl.ActivateRestrictedSpeedZone));
            drivingKeys.Add(UserCommand.ControlCruiseControlModeIncrease,
                Unsupported(UserCommand.ControlCruiseControlModeIncrease, cruiseControl.SpeedSelectorModeStartIncrease),
                Unsupported(UserCommand.ControlCruiseControlModeIncrease, cruiseControl.SpeedSelectorModeStopIncrease));
            drivingKeys.Add(UserCommand.ControlCruiseControlModeDecrease, KeyEventType.KeyPressed,
                Unsupported(UserCommand.ControlCruiseControlModeDecrease, cruiseControl.SpeedSelectorModeDecrease));
            drivingKeys.Add(UserCommand.ControlTrainTypePaxCargo, KeyEventType.KeyReleased,
                Unsupported(UserCommand.ControlTrainTypePaxCargo, locomotive.ChangeTrainTypePaxCargo));
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorSelectedSpeedToZero, KeyEventType.KeyReleased,
                Unsupported(UserCommand.ControlSpeedRegulatorSelectedSpeedToZero, ControlSpeedRegulatorSelectedSpeedToZero));
        }

        public void UnregisterUserCommandHandling()
        {
            drivingKeys.RemoveAll();
        }

        private Action Unsupported(UserCommand command, Action mutation) =>
            () => viewer.ApplyUnsupportedSimulationCommand(command.ToString(), mutation);

        private void ControlSpeedRegulatorSelectedSpeedToZero() => cruiseControl.SetSpeed(0);
    }
}
