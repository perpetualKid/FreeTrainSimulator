// COPYRIGHT 2012, 2013, 2014, 2015 by the Open Rails project.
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
using Orts.ActivityRunner.Viewer3D.PopupWindows;
using Orts.ActivityRunner.Viewer3D.RollingStock;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Logging;

namespace Orts.ActivityRunner.Viewer3D
{
    [Serializable()]
    public abstract class ActivityCommand : PausedCommand
    {
        internal static ActivityWindow Receiver { get; set; }

        protected readonly string EventNameLabel;

        protected ActivityCommand(CommandLog log, string eventNameLabel, double pauseDurationS)
            : base(log, pauseDurationS)
        {
            EventNameLabel = eventNameLabel;
            //Redo(); // More consistent but untested
        }

        public override string ToString()
        {
            return $"{base.ToString()} Event: {EventNameLabel} ";
        }
    }

    /// <summary>
    /// Command to automatically re-fuel and re-water locomotive or tender.
    /// </summary>
    [Serializable()]
    public sealed class ImmediateRefillCommand : Command
    {
        public static MSTSLocomotiveViewer Receiver { get; set; }

        public ImmediateRefillCommand(CommandLog log)
            : this(log, true)
        {
        }

        private ImmediateRefillCommand(CommandLog log, bool apply)
            : base(log)
        {
            if (apply)
                Redo();
        }

        /// <summary>Records a successfully applied refill without applying it a second time.</summary>
        public static ImmediateRefillCommand RecordAppliedRefill(CommandLog log)
        {
            return new ImmediateRefillCommand(log, false);
        }

        public override void Redo()
        {
            if (Receiver == null)
                throw new NotSupportedException("Immediate refill replay requires a locomotive viewer.");
            if (!Receiver.ApplyImmediateRefill())
                throw new InvalidOperationException("Immediate refill replay has no supported locomotive target.");
            // Report();
        }
    }

    /// <summary>
    /// Continuous command to re-fuel and re-water locomotive or tender.
    /// </summary>
    [Serializable()]
    public sealed class RefillCommand : ContinuousCommand
    {
        public static MSTSLocomotiveViewer Receiver { get; set; }

        public RefillCommand(CommandLog log, float? target, double startTime)
            : base(log, true, target, startTime)
        {
            base.target = target;        // Fraction from 0 to 1.0
            this.ClockTime = startTime;  // Continuous commands are created at end of change, so overwrite time when command was created
        }

        public override void Redo()
        {
            if (Receiver == null)
                throw new NotSupportedException("Continuous refill replay requires a locomotive viewer.");
            Receiver.RefillChangeTo(target);
            // Report();
        }
    }


    // Other
    [Serializable()]
    public sealed class ChangeCabCommand : Command
    {
        public static Viewer Receiver { get; set; }

        public ChangeCabCommand(CommandLog log)
            : base(log)
        {
            Redo();
        }

        public override void Redo()
        {
            Receiver.ChangeCab();
            // Report();
        }
    }

    [Serializable()]
    public sealed class ToggleSwitchAheadCommand : Command
    {
        public static Viewer Receiver { get; set; }

        public ToggleSwitchAheadCommand(CommandLog log)
            : base(log)
        {
            Redo();
        }

        public override void Redo()
        {
            Receiver.ToggleSwitchAhead();
            // Report();
        }
    }

    [Serializable()]
    public sealed class ToggleSwitchBehindCommand : Command
    {
        public static Viewer Receiver { get; set; }

        public ToggleSwitchBehindCommand(CommandLog log)
            : base(log)
        {
            Redo();
        }

        public override void Redo()
        {
            Receiver.ToggleSwitchBehind();
            // Report();
        }
    }

    [Serializable()]
    public sealed class ToggleAnySwitchCommand : IndexCommand
    {
        public static Viewer Receiver { get; set; }

        public ToggleAnySwitchCommand(CommandLog log, int index)
            : base(log, index)
        {
            Redo();
        }

        public override void Redo()
        {
            Receiver.ToggleAnySwitch(index);
            // Report();
        }
    }

    [Serializable()]
    public sealed class UncoupleCommand : Command
    {
        public static Viewer Receiver { get; set; }

        private readonly int carPosition;    // 0 for head of train

        public UncoupleCommand(CommandLog log, int carPosition)
            : base(log)
        {
            this.carPosition = carPosition;
            Redo();
        }

        public override void Redo()
        {
            Receiver.UncoupleBehind(carPosition);
            // Report();
        }

        public override string ToString()
        {
            return $"{base.ToString()} - {carPosition}";
        }
    }

    [Serializable()]
    public sealed class CloseAndResumeActivityCommand : ActivityCommand
    {
        public CloseAndResumeActivityCommand(CommandLog log, string eventNameLabel, double pauseDurationS)
            : base(log, eventNameLabel, pauseDurationS)
        {
            Redo();
        }

        public override void Redo()
        {
            Orts.Simulation.Activities.Activity activity = Simulation.Simulator.Instance?.ActivityRun
                ?? throw new InvalidOperationException("Activity replay cannot resume without an active activity.");
            if (!activity.IsPendingEvent(EventNameLabel))
                throw new InvalidOperationException($"Activity replay cannot acknowledge the pending event as '{EventNameLabel}'.");

            if (Receiver != null)
                Receiver.CloseAndResumeCommand();
            else
            {
                if (!activity.AcknowledgeTriggeredEvent(EventNameLabel))
                    throw new InvalidOperationException($"Activity replay cannot acknowledge the pending event as '{EventNameLabel}'.");
            }
        }

        public override bool CanResumeActivity(Orts.Simulation.Activities.Activity activity)
        {
            return activity?.IsPendingEvent(EventNameLabel) == true;
        }
    }

    [Serializable()]
    public sealed class QuitActivityCommand : ActivityCommand
    {
        public QuitActivityCommand(CommandLog log, string eventNameLabel, double pauseDurationS)
            : base(log, eventNameLabel, pauseDurationS)
        {
            Redo();
        }

        public override void Redo()
        {
            if (Receiver == null)
                throw new NotSupportedException("Quitting an activity during headless replay is not supported.");
            Receiver.QuitActivityCommand();
        }
    }
}
