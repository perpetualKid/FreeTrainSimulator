using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.SaveState;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Physics;
using Orts.Simulation.Signalling;
using Orts.Simulation.Track;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(TrainControlMode.AutoNode, false)]
        [DataRow(TrainControlMode.Explorer, true)]
        [DataRow(TrainControlMode.Manual, true)]
        public async Task ResumeRelinksOnlyValidSignalReservationsAsync(TrainControlMode mode, bool retained)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ResumeRelinksOnlyValidSignalReservationsAsync), [mode, retained], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await StartSignalExploreAsync(new SyntheticPathFixture(TestContext), true, Direction.Forward).ConfigureAwait(false);
            SignalEnvironment environment = simulator.SignalEnvironment;
            Signal signal = environment.Signals.Single();
            Train train = simulator.PlayerLocomotive.Train;
            typeof(Train).GetProperty(nameof(Train.ControlMode)).SetValue(train, mode);
            int sectionIndex = signal.TrackCircuitIndex;
            TrackCircuitSection other = TrackCircuitSection.TrackCircuitList.First(section => section.Index > 0 && section.Index != sectionIndex);
            train.ValidRoutes[Direction.Forward] = [new TrackCircuitRouteElement(other.Index, TrackDirection.Ahead)];
            EnumArray<Signal, Direction> nextSignals = (EnumArray<Signal, Direction>)typeof(Train).GetProperty("NextSignalObjects", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(train);
            nextSignals[Direction.Forward] = nextSignals[Direction.Backward] = null;

            SignalEnvironmentSaveState snapshot = await environment.Snapshot().ConfigureAwait(false);
            TrackCircuitSectionSaveState sectionState = snapshot.TrackCircuitSections[sectionIndex];
            await environment.Restore(snapshot with
            {
                Signals = [snapshot.Signals[0] with { EnabledTrainNumber = train.Number }],
                TrackCircuitSections = snapshot.TrackCircuitSections.SetItem(sectionIndex, sectionState with
                {
                    TrackCircuitState = sectionState.TrackCircuitState with
                    {
                        // This fixture reuses an environment that already has its live occupations.
                        OccupationStates = [],
                        TrainReservation = new TrainReservationItemSaveState(train.Number, Direction.Forward),
                    },
                }),
            }).ConfigureAwait(false);
            TrackCircuitSection.TrackCircuitList[sectionIndex].CircuitState.RestoreTrains(simulator.Trains, sectionIndex);
            signal.RestoreTrains(simulator.Trains);

            Assert.AreSame(retained ? train : null, TrackCircuitSection.TrackCircuitList[sectionIndex].CircuitState.TrainReserved?.Train);
            Assert.AreSame(retained ? train : null, signal.EnabledTrain?.Train);
        }

        [TestMethod]
        [DataRow("signal")]
        [DataRow("section")]
        [DataRow("link")]
        public async Task ResumeRejectsKnownTopologyMismatchBeforeApplyingSignalStateAsync(string mismatch)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ResumeRejectsKnownTopologyMismatchBeforeApplyingSignalStateAsync), [mismatch], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await StartSignalExploreAsync(new SyntheticPathFixture(TestContext), true, Direction.Forward).ConfigureAwait(false);
            SignalEnvironment environment = simulator.SignalEnvironment;
            Signal signal = environment.Signals.Single();
            SignalEnvironmentSaveState snapshot = await environment.Snapshot().ConfigureAwait(false);
            signal.HoldState = SignalHoldState.None;
            SignalSaveState savedSignal = snapshot.Signals[0] with { HoldState = SignalHoldState.ManualLock };
            await environment.Restore(snapshot with { Signals = [savedSignal] }).ConfigureAwait(false);
            Assert.AreEqual(SignalHoldState.ManualLock, signal.HoldState);
            signal.HoldState = SignalHoldState.None;
            snapshot = snapshot with { Signals = [savedSignal] };

            string errorText;
            if (mismatch == "signal")
            {
                snapshot = snapshot with { Signals = [savedSignal with { SignalIndex = savedSignal.SignalIndex + 1 }] };
                errorText = "Signal order";
            }
            else if (mismatch == "section")
            {
                ImmutableArray<TrackCircuitSectionSaveState> sections = snapshot.TrackCircuitSections;
                snapshot = snapshot with { TrackCircuitSections = sections.SetItem(0, sections[1]).SetItem(1, sections[0]) };
                errorText = "TrackCircuit order";
            }
            else
            {
                (int index, int direction, int location) = (from section in snapshot.TrackCircuitSections
                                                            from pinDirection in Enumerable.Range(0, 2)
                                                            from pinLocation in Enumerable.Range(0, 2)
                                                            where section.ActivePins[pinDirection, pinLocation].Link >= 0
                                                            select (section.Index, pinDirection, pinLocation)).First();
                TrackCircuitSection liveSection = TrackCircuitSection.TrackCircuitList[index];
                liveSection.Pins[(TrackDirection)direction, (SignalLocation)location] = liveSection.Pins[(TrackDirection)direction, (SignalLocation)location].FromLink(-1);
                errorText = "links do not match";
            }

            SavedRouteTopologyMismatchException error = await Assert.ThrowsExactlyAsync<SavedRouteTopologyMismatchException>(() => environment.Restore(snapshot).AsTask()).ConfigureAwait(false);
            Assert.Contains(errorText, error.Message, System.StringComparison.Ordinal);
            Assert.AreEqual(SignalHoldState.None, signal.HoldState);
        }

        [TestMethod]
        public async Task ResumeDoesNotClassifyMissingSignalAsRouteMismatchAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ResumeDoesNotClassifyMissingSignalAsRouteMismatchAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await StartSignalExploreAsync(new SyntheticPathFixture(TestContext), true, Direction.Forward).ConfigureAwait(false);
            SignalEnvironment environment = simulator.SignalEnvironment;
            SignalEnvironmentSaveState snapshot = await environment.Snapshot().ConfigureAwait(false);

            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => environment.Restore(snapshot with { Signals = [null] }).AsTask()).ConfigureAwait(false);
        }
    }
}