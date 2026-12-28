using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Shim;

using MemoryPack;

namespace FreeTrainSimulator.Simulation.Explore
{
    internal sealed class ExploreFormation
    {
        private const string RevisionSchema = "FTS.Explore.Formation/1";

        internal FormationModel Model { get; }
        internal ExploreDriveRates Rates { get; }
        internal string Revision { get; }

        private ExploreFormation(FormationModel model, ExploreDriveRates rates, string revision)
        {
            Model = model;
            Rates = rates;
            Revision = revision;
        }

        internal static async Task<ExploreFormation> LoadAsync(FolderModel folder, string formationId, CancellationToken cancellationToken)
        {
            if (folder == null)
                throw new InvalidDataException("Native Explore formation loading requires a route owned by a content folder.");

            cancellationToken.ThrowIfCancellationRequested();
            FormationModel formation = await folder.GetFormation(formationId, CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (formation == null || !string.Equals(formationId, formation.Id, StringComparison.OrdinalIgnoreCase) || formation.Vehicles.IsDefaultOrEmpty)
                throw new InvalidDataException($"Native formation '{formationId}' is missing, has a mismatched ID, or contains no vehicles.");

            using (IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                hash.AppendData(MemoryPackSerializer.Serialize(RevisionSchema));
                hash.AppendData(MemoryPackSerializer.Serialize(folder.Hierarchy()));
                hash.AppendData(MemoryPackSerializer.Serialize(formation.Id));
                double mass = 0;
                double traction = 0;
                double brake = 0;
                int poweredVehicles = 0;
                foreach (FormationVehicle entry in formation.Vehicles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry == null || string.IsNullOrWhiteSpace(entry.VehicleId))
                        throw new InvalidDataException($"Native formation '{formationId}' contains an entry without a vehicle ID.");

                    VehicleModel vehicle;
                    try
                    {
                        vehicle = await folder.GetVehicle(entry.VehicleId, CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (ArgumentException error)
                    {
                        throw new InvalidDataException($"Native formation '{formationId}' contains invalid vehicle ID '{entry.VehicleId}'.", error);
                    }

                    if (vehicle == null || !string.Equals(entry.VehicleId, vehicle.Id, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Native formation '{formationId}' could not resolve vehicle '{entry.VehicleId}'.");
                    double tractiveForce = vehicle.TractiveForce ?? throw new InvalidDataException($"Explore requires a known tractive force for vehicle '{vehicle.Id}'.");
                    if (!vehicle.Mass.IsFinitePositive() || !tractiveForce.IsFiniteNonNegative() || !vehicle.ServiceBrakeForce.IsFinitePositive())
                        throw new InvalidDataException($"Native formation '{formationId}' has invalid mass or force data for vehicle '{vehicle.Id}'.");

                    mass += vehicle.Mass;
                    traction += tractiveForce;
                    brake += vehicle.ServiceBrakeForce;
                    if (tractiveForce > 0)
                        poweredVehicles++;

                    hash.AppendData(MemoryPackSerializer.Serialize((vehicle.Id, entry.Reversed, vehicle.Mass, tractiveForce, vehicle.ServiceBrakeForce)));
                }

                if (poweredVehicles != 1)
                    throw new InvalidDataException($"Native formation '{formationId}' must have exactly one powered vehicle for Explore.");

                // Temporary point-train approximation until vehicle traction and brake dynamics replace constant rates.
                ExploreDriveRates rates = new ExploreDriveRates { TractionAcceleration = traction / mass, BrakeDeceleration = brake / mass };
                if (!double.IsFinite(mass) || !rates.Valid)
                    throw new InvalidDataException($"Native formation '{formationId}' produces invalid Explore motion rates.");

                return new ExploreFormation(formation, rates, Convert.ToHexString(hash.GetHashAndReset()));
            }
        }
    }
}