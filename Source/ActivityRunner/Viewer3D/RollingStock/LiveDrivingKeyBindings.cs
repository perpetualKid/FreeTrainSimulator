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
using System.Collections.Generic;

using FreeTrainSimulator.Common.Input;

using Microsoft.Xna.Framework;

using Orts.Simulation.RollingStocks;
using Orts.Simulation.Commanding.Operations;

namespace Orts.ActivityRunner.Viewer3D.RollingStock
{
    internal sealed class LiveDrivingKeyBindings
    {
        private readonly Viewer viewer;
        private readonly List<(UserCommand Command, KeyEventType Edge, Action<UserCommandArgs, GameTime> Handler)> bindings = new List<(UserCommand Command, KeyEventType Edge, Action<UserCommandArgs, GameTime> Handler)>();

        internal LiveDrivingKeyBindings(Viewer viewer)
        {
            this.viewer = viewer;
        }

        internal void AddSteamHandle(UserCommand command, SteamHandleControl control, Action press, Action release)
        {
            Add(command, KeyEventType.KeyPressed, press);
            AddSteamHandleRelease(command, control, release);
        }

        internal void AddSteamHandleRelease(UserCommand command, SteamHandleControl control, Action release)
        {
            AddWithDeferredTakeover(command, KeyEventType.KeyReleased, beforeChange =>
            {
                if (!viewer.Log.CanReleaseLiveSteamHandle(control))
                    return;
                beforeChange();
                release();
            });
        }

        internal void Add(UserCommand command, KeyEventType edge, Action action)
        {
            Add(command, edge, action, false);
        }

        internal void Add(UserCommand command, KeyEventType edge, Action action, bool recoveryBrake)
        {
            void Handle(UserCommandArgs args, GameTime time)
            {
                if (recoveryBrake && viewer.AwaitingCommandJournalTakeover)
                {
                    if (edge != KeyEventType.KeyPressed)
                        return;
                    viewer.TakeOverRecoveredCommandJournal();
                }
                else
                {
                    viewer.TakeOverReplayForLiveInput();
                }
                action();
            }

            Register(command, edge, Handle);
        }

        private void Register(UserCommand command, KeyEventType edge, Action<UserCommandArgs, GameTime> handler)
        {
            viewer.UserCommandController.AddEvent(command, edge, handler);
            bindings.Add((command, edge, handler));
        }

        internal void AddPresentation(UserCommand command, KeyEventType edge, Action action)
            => Register(command, edge, (_, _) => action());

        internal void AddWithDeferredTakeover(UserCommand command, Action<bool, Action> handleEdge)
        {
            AddWithDeferredTakeover(command, KeyEventType.KeyPressed, beforeChange => handleEdge(true, beforeChange));
            AddWithDeferredTakeover(command, KeyEventType.KeyReleased, beforeChange => handleEdge(false, beforeChange));
        }

        internal void AddWithDeferredTakeover(UserCommand command, KeyEventType edge, Action<Action> handleEdge)
        {
            Register(command, edge, (_, _) => handleEdge(viewer.TakeOverReplayForLiveInput));
        }

        internal void Add(UserCommand command, Action press, Action release)
        {
            Add(command, KeyEventType.KeyPressed, press);
            Add(command, KeyEventType.KeyReleased, release);
        }

        internal void AddRecoveryBrake(UserCommand command, Action press, Action release)
        {
            Add(command, KeyEventType.KeyPressed, press, true);
            Add(command, KeyEventType.KeyReleased, release, true);
        }

        internal void AddRecoveryThrottle(UserCommand command, MSTSLocomotive locomotive, bool increase)
        {
            Register(command, KeyEventType.KeyPressed, (_, _) =>
            {
                if (viewer.AwaitingCommandJournalTakeover)
                    locomotive.HandleRecoveryThrottlePress(increase, viewer.TakeOverRecoveredCommandJournal);
                else
                    locomotive.HandleLiveThrottleKey(increase, true, viewer.TakeOverReplayForLiveInput);
            });
            Register(command, KeyEventType.KeyReleased, (_, _) =>
            {
                if (!viewer.AwaitingCommandJournalTakeover)
                    locomotive.HandleLiveThrottleKey(increase, false, viewer.TakeOverReplayForLiveInput);
            });
        }

        internal void RemoveAll()
        {
            foreach ((UserCommand Command, KeyEventType Edge, Action<UserCommandArgs, GameTime> Handler) in bindings)
                viewer.UserCommandController.RemoveEvent(Command, Edge, Handler);
            bindings.Clear();
        }
    }
}
