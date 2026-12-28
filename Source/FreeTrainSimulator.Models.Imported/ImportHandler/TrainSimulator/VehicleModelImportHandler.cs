using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;

using Orts.Formats.Msts.Files;

namespace FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator
{
    internal sealed class VehicleModelImportHandler : ContentHandlerBase<VehicleModel>
    {
        internal static async Task<VehicleModel> Convert(string vehiclePath, string name, bool powered, FolderModel folder, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double? mass;
            double? maxForce = 0;
            if (powered)
            {
                EngineFile engine = EngineFile.ReadForImport(vehiclePath);
                mass = engine.Mass;
                maxForce = engine.MaxForce;
            }
            else
            {
                mass = WagonFile.ReadForImport(vehiclePath).Mass;
            }

            if (!mass.GetValueOrDefault().IsFinitePositive())
            {
                mass = 10_000; // Legacy TrainCar.InitialMassKG default, in kilograms.
                Trace.TraceWarning($"'{vehiclePath}': Missing or invalid Mass; using 10000 kg.");
            }
            if (powered && !maxForce.GetValueOrDefault().IsFinitePositive())
            {
                maxForce = null;
                Trace.TraceWarning($"'{vehiclePath}': Missing or invalid MaxForce; traction is unknown.");
            }

            VehicleModel vehicle = new VehicleModel()
            {
                Id = EscapeIdComponent(Path.GetFileName(Path.GetDirectoryName(vehiclePath))) + "-" + EscapeIdComponent(Path.GetFileName(vehiclePath)),
                Name = name,
                Mass = mass.GetValueOrDefault(),
                TractiveForce = maxForce,
                ServiceBrakeForce = 0,
            };
            cancellationToken.ThrowIfCancellationRequested();
            await Create(vehicle, folder, cancellationToken).ConfigureAwait(false);
            modelTaskCache[vehicle.Hierarchy()] = Task.FromResult(vehicle);
            collectionUpdateRequired[folder.Hierarchy()] = true;
            return vehicle;
        }

        private static string EscapeIdComponent(string component) => component.Replace("%", "%25", System.StringComparison.OrdinalIgnoreCase).Replace("-", "%2D", System.StringComparison.OrdinalIgnoreCase);
    }
}