using System;

using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Imported.State;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal sealed class MarkerActual
    {
        /// <summary>The selected committed save marker's checkpoint ID.</summary>
        public Guid CheckpointId { get; }

        /// <summary>The simulation clock in seconds after replay completes.</summary>
        public double Clock { get; }

        /// <summary>The elapsed game clock used by native timers.</summary>
        public double GameTime { get; }

        /// <summary>The train-brake controller value after replay completes.</summary>
        public double Brake { get; }

        /// <summary>The player train's signed speed in metres per second, or null if non-finite.</summary>
        public float? SpeedMetersPerSecond { get; }

        /// <summary>The player train front's MSTS tile X index.</summary>
        public int TileX { get; }

        /// <summary>The player train front's MSTS tile Z index.</summary>
        public int TileZ { get; }

        /// <summary>The front's tile-relative MSTS X coordinate in metres, or null if non-finite.</summary>
        public float? X { get; }

        /// <summary>The front's MSTS elevation in metres, or null if non-finite.</summary>
        public float? Y { get; }

        /// <summary>The front's tile-relative MSTS Z coordinate in metres, or null if non-finite.</summary>
        public float? Z { get; }

        /// <summary>The player locomotive's brake-pipe pressure in PSI, or null if non-finite.</summary>
        public float? BrakePipePsi { get; }

        /// <summary>The train-brake controller's emergency demand from the train control system.</summary>
        public bool TcsEmergencyBraking { get; }

        /// <summary>The built-in vigilance state and signed timer offsets, or null when not available.</summary>
        public BuiltInVigilanceSaveState Vigilance { get; }

        public MarkerActual(Guid checkpointId, double clock, double gameTime, double brake, float speedMetersPerSecond, WorldLocation front,
            float brakePipePsi, bool tcsEmergencyBraking, BuiltInVigilanceSaveState vigilance)
        {
            CheckpointId = checkpointId;
            Clock = clock;
            GameTime = gameTime;
            Brake = brake;
            SpeedMetersPerSecond = FiniteOrNull(speedMetersPerSecond);
            TileX = front.TileX;
            TileZ = front.TileZ;
            X = FiniteOrNull(front.Location.X);
            Y = FiniteOrNull(front.Location.Y);
            Z = FiniteOrNull(front.Location.Z);
            BrakePipePsi = FiniteOrNull(brakePipePsi);
            TcsEmergencyBraking = tcsEmergencyBraking;
            Vigilance = vigilance;
        }

        private static float? FiniteOrNull(float value) => float.IsFinite(value) ? value : null;
    }
}