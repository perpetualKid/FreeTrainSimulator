using System;
using System.IO;

using FreeTrainSimulator.Common;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;
using Orts.Simulation.RollingStocks.SubSystems.PowerTransmissions;

namespace Orts.Simulation.Commanding
{
    public sealed partial class CommandLog
    {
        private MSTSNotchController replayGearBoxMotion;

        private bool SupportsJournalGearBox(MSTSLocomotive locomotive) => IsOriginalExploreLocomotive(locomotive)
            && locomotive is MSTSDieselLocomotive diesel && diesel.Train.Cars.Count == 1
            && diesel.TrainControlSystem.BuiltInVigilance && !diesel.TrainControlSystem.HasOverspeedMonitor
            && diesel.DieselTransmissionType == DieselTransmissionType.Legacy && diesel.DieselEngines.Count == 1
            && diesel.DieselEngines[0].GearBox is GearBox gearBox && gearBox.GearBoxOperation == GearBoxOperation.Manual
            && diesel.GearBoxController != null && diesel.GearBoxController.MinimumValue == 0
            && diesel.GearBoxController.MaximumValue == gearBox.NumOfGears;

        private bool CanJournalGearBoxValue(MSTSLocomotive locomotive, float value) => SupportsJournalGearBox(locomotive)
            && locomotive.GearBoxController.UpdateValue == 0 && value >= 0 && value <= locomotive.GearBoxController.MaximumValue;

        internal void TakeOverForLiveGearBoxInput(MSTSLocomotive locomotive)
        {
            if (!executingReplay && ReferenceEquals(locomotive, Simulator.PlayerLocomotive) && ReplayOwnsInput)
                TakeOverReplay();
        }

        internal void RecordLiveGearBoxValue(MSTSLocomotive locomotive, float value)
        {
            if (executingReplay)
                return;

            MarkManualHistoryIncomplete();
            bool valid = float.IsFinite(value) && value >= 0 && double.IsFinite(Simulator.ClockTime);
            bool supported = CanJournalGearBoxValue(locomotive, value);
            CapturePeriodicCabInput(locomotive, supported, valid, supported && valid && PeriodicCommandJournalAcceptingInputs
                ? new JournalGearBoxValueInput(Simulator.ClockTime, value) : null, nameof(MSTSLocomotive.SetGearBoxValue));
        }

        internal void RecordLiveGearBoxKey(MSTSLocomotive locomotive, bool increase, bool pressed, string command)
        {
            if (executingReplay)
                return;

            TakeOverForLiveGearBoxInput(locomotive);
            if (!pressed && locomotive.GearBoxController.UpdateValue == 0)
                return;

            MarkManualHistoryIncomplete();
            bool supported = SupportsJournalGearBox(locomotive);
            bool valid = double.IsFinite(Simulator.ClockTime);
            CapturePeriodicCabInput(locomotive, supported, valid, supported && valid && PeriodicCommandJournalAcceptingInputs
                ? new JournalGearBoxKeyInput(Simulator.ClockTime) { Increase = increase, Pressed = pressed } : null, command);
        }

        private void ApplyJournalGearBoxKey(JournalGearBoxKeyInput input)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            if (!SupportsJournalGearBox(locomotive) || (!input.Pressed && locomotive.GearBoxController.UpdateValue == 0))
                throw new InvalidDataException("Journal gearbox key does not match the recorded controller or motion.");

            if (input.Pressed)
            {
                if (input.Increase)
                    locomotive.StartGearBoxIncrease();
                else
                    locomotive.StartGearBoxDecrease();
            }
            else if (input.Increase)
                locomotive.StopGearBoxIncrease();
            else
                locomotive.StopGearBoxDecrease();

            replayGearBoxMotion = locomotive.GearBoxController.UpdateValue != 0 ? locomotive.GearBoxController : null;
        }

        private void InterruptReplayGearBox()
        {
            replayGearBoxMotion?.StopIncrease();
            replayGearBoxMotion = null;
        }

        private void ApplyJournalGearBoxValue(JournalGearBoxValueInput input)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            if (!CanJournalGearBoxValue(locomotive, input.Value))
                throw new InvalidDataException("Cab gearbox playback requires the original idle manual gearbox on a supported diesel.");

            locomotive.ApplyGearBoxValue(input.Value);
        }

        private void RequireSettledJournalGearBox(MSTSLocomotive locomotive)
        {
            if (locomotive.GearBoxController != null && locomotive.GearBoxController.UpdateValue != 0)
                throw new InvalidOperationException("A journal baseline cannot restore a held gearbox control.");
            foreach (TrainCar car in locomotive.Train.Cars)
            {
                if (car is not MSTSDieselLocomotive diesel || diesel.DieselTransmissionType != DieselTransmissionType.Mechanic)
                    continue;

                foreach (DieselEngine engine in diesel.DieselEngines)
                {
                    GearBox mechanicalGearBox = engine.GearBox;
                    if (mechanicalGearBox != null && (mechanicalGearBox.ManualGearChange || mechanicalGearBox.ManualGearBoxChangeOn
                        || mechanicalGearBox.ManualGearTimerS != 0))
                        throw new InvalidOperationException("A journal baseline cannot restore an active mechanical gearbox shift.");
                }
            }
            if (!SupportsJournalGearBox(locomotive))
                return;

            GearBox gearBox = ((MSTSDieselLocomotive)locomotive).DieselEngines[0].GearBox;
            if (gearBox.CurrentGearIndex != gearBox.NextGearIndex
                || locomotive.GearBoxController.NotchIndex != gearBox.CurrentGearIndex + 1)
                throw new InvalidOperationException("A journal baseline requires a settled manual gearbox.");
        }
    }
}