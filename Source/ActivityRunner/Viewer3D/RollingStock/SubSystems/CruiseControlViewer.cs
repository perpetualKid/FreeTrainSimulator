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

using Orts.Simulation.Commanding.Operations;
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
            BindCruiseHold(UserCommand.ControlSpeedRegulatorMaxAccelerationDecrease, CruiseControlAction.DecreaseForcePressed, CruiseControlAction.DecreaseForceReleased);
            BindCruiseHold(UserCommand.ControlSpeedRegulatorMaxAccelerationIncrease, CruiseControlAction.IncreaseForcePressed, CruiseControlAction.IncreaseForceReleased);
            BindCruisePress(UserCommand.ControlSpeedRegulatorModeDecrease, CruiseControlAction.DecreaseRegulatorMode);
            BindCruisePress(UserCommand.ControlSpeedRegulatorModeIncrease, CruiseControlAction.IncreaseRegulatorMode);
            BindCruiseHold(UserCommand.ControlSpeedRegulatorSelectedSpeedDecrease, CruiseControlAction.DecreaseSpeedPressed, CruiseControlAction.DecreaseSpeedReleased);
            BindCruiseHold(UserCommand.ControlSpeedRegulatorSelectedSpeedIncrease, CruiseControlAction.IncreaseSpeedPressed, CruiseControlAction.IncreaseSpeedReleased);
            drivingKeys.Add(UserCommand.ControlNumberOfAxlesDecrease, KeyEventType.KeyPressed,
                () => Direct(DirectCruiseAction.DecreaseAxles, null));
            drivingKeys.Add(UserCommand.ControlNumberOfAxlesIncrease, KeyEventType.KeyPressed,
                () => Direct(DirectCruiseAction.IncreaseAxles, null));
            drivingKeys.Add(UserCommand.ControlRestrictedSpeedZoneActive, KeyEventType.KeyPressed,
                Unsupported(UserCommand.ControlRestrictedSpeedZoneActive, cruiseControl.ActivateRestrictedSpeedZone));
            BindCruiseHold(UserCommand.ControlCruiseControlModeIncrease, CruiseControlAction.IncreaseSelectorModePressed, CruiseControlAction.IncreaseSelectorModeReleased);
            BindCruisePress(UserCommand.ControlCruiseControlModeDecrease, CruiseControlAction.DecreaseSelectorMode);
            drivingKeys.Add(UserCommand.ControlTrainTypePaxCargo, KeyEventType.KeyReleased,
                Unsupported(UserCommand.ControlTrainTypePaxCargo, locomotive.ChangeTrainTypePaxCargo));
            drivingKeys.Add(UserCommand.ControlSpeedRegulatorSelectedSpeedToZero, KeyEventType.KeyReleased,
                () => Direct(DirectCruiseAction.SetSpeed, 0));
        }

        public void UnregisterUserCommandHandling()
        {
            drivingKeys.RemoveAll();
        }

        private Action Unsupported(UserCommand command, Action mutation) =>
            () => viewer.ApplyUnsupportedSimulationCommand(command.ToString(), mutation);

        private void BindCruiseHold(UserCommand command, CruiseControlAction press, CruiseControlAction release) =>
            drivingKeys.AddWithDeferredTakeover(command, (pressed, beforeApply) => viewer.Log.SetCruiseControlInput(locomotive, pressed ? press : release, beforeApply));

        private void BindCruisePress(UserCommand command, CruiseControlAction action) =>
            drivingKeys.AddWithDeferredTakeover(command, KeyEventType.KeyPressed, beforeApply => viewer.Log.SetCruiseControlInput(locomotive, action, beforeApply));

        private void Direct(DirectCruiseAction action, float? speed) =>
            viewer.Log.SetDirectCruiseInput(locomotive, action, speed, viewer.TakeOverReplayForLiveInput);
    }
}
