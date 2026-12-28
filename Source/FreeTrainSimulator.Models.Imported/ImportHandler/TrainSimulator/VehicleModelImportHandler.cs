using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;

using Orts.Formats.Msts.Files;

namespace FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator
{
    internal sealed class VehicleModelImportHandler : ContentHandlerBase<VehicleModelHeader>
    {
        internal static async Task<VehicleModel> Convert(string vehiclePath, string name, bool powered, FolderModel folder, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double? mass;
            double? maxForce = 0;
            string wagonType;
            VehiclePropulsion propulsion = VehiclePropulsion.None;
            if (powered)
            {
                (mass, maxForce, wagonType, string engineType) = EngineFile.ReadForImport(vehiclePath);
                propulsion = engineType?.ToUpperInvariant() switch
                {
                    "STEAM" => VehiclePropulsion.Steam,
                    "DIESEL" => VehiclePropulsion.Diesel,
                    "ELECTRIC" => VehiclePropulsion.Electric,
                    "CONTROL" => VehiclePropulsion.None,
                    _ => VehiclePropulsion.Unknown,
                };
                if (propulsion == VehiclePropulsion.None)
                    maxForce = 0;
            }
            else
            {
                (mass, wagonType) = WagonFile.ReadForImport(vehiclePath);
            }

            wagonType = wagonType?.ToUpperInvariant();
            TrainCarType category = wagonType switch
            {
                "ENGINE" => TrainCarType.Engine,
                "TENDER" => TrainCarType.Tender,
                _ => propulsion != VehiclePropulsion.None ? TrainCarType.Engine : TrainCarType.Wagon,
            };
            VehicleLoadCapabilities loadCapabilities = wagonType switch
            {
                "PASSENGER" or "CARRIAGE" => VehicleLoadCapabilities.Passenger,
                "FREIGHT" => VehicleLoadCapabilities.Freight,
                _ => VehicleLoadCapabilities.None,
            };

            if (!mass.GetValueOrDefault().IsFinitePositive())
            {
                mass = 10_000; // Legacy TrainCar.InitialMassKG default, in kilograms.
                Trace.TraceWarning($"'{vehiclePath}': Missing or invalid Mass; using 10000 kg.");
            }
            if (propulsion != VehiclePropulsion.None && !maxForce.GetValueOrDefault().IsFinitePositive())
            {
                maxForce = null;
                Trace.TraceWarning($"'{vehiclePath}': Missing or invalid MaxForce; traction is unknown.");
            }

            VehicleModel vehicle = new VehicleModel()
            {
                Id = EscapeIdComponent(Path.GetFileName(Path.GetDirectoryName(vehiclePath))) + "-" + EscapeIdComponent(Path.GetFileName(vehiclePath)),
                Name = name,
                Category = category,
                Propulsion = propulsion,
                LoadCapabilities = loadCapabilities,
                Mass = mass.GetValueOrDefault(),
                TractiveForce = maxForce,
                ServiceBrakeForce = 0,
            };
            cancellationToken.ThrowIfCancellationRequested();
            await CreateWithHeader<VehicleModelHeader, VehicleModel, FolderModel>(vehicle, folder, cancellationToken).ConfigureAwait(false);
            modelTaskCache[vehicle.Hierarchy()] = Task.FromResult<VehicleModelHeader>(vehicle);
            collectionUpdateRequired[folder.Hierarchy()] = true;
            return vehicle;
        }

        private static string EscapeIdComponent(string component) => component.Replace("%", "%25", System.StringComparison.OrdinalIgnoreCase).Replace("-", "%2D", System.StringComparison.OrdinalIgnoreCase);
    }
}