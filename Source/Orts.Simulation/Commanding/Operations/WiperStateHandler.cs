using System;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Online.Operations;

using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>
    /// Applies shared wiper-state payloads through native simulation events without publishing messages.
    /// </summary>
    public static class WiperStateHandler
    {
        /// <summary>
        /// Signals a wiper event on the resolved car, preserving sound and player confirmation behavior.
        /// Repeated requests remain events even when the state is unchanged.
        /// </summary>
        /// <param name="car">The resolved car, including non-locomotive cars.</param>
        /// <param name="state">The requested wiper state.</param>
        public static void ApplyWiperState(TrainCar car, WiperState state)
        {
            ArgumentNullException.ThrowIfNull(car, nameof(car));
            ArgumentNullException.ThrowIfNull(state, nameof(state));

            car.SignalEvent(state.Enabled ? TrainEvent.WiperOn : TrainEvent.WiperOff);
        }

        /// <summary>
        /// Signals a wiper event on every car through the train's existing event dispatch.
        /// </summary>
        /// <param name="train">The resolved train.</param>
        /// <param name="state">The requested wiper state.</param>
        public static void ApplyWiperState(Train train, WiperState state)
        {
            ArgumentNullException.ThrowIfNull(train, nameof(train));
            ArgumentNullException.ThrowIfNull(state, nameof(state));

            train.SignalEvent(state.Enabled ? TrainEvent.WiperOn : TrainEvent.WiperOff);
        }
    }
}