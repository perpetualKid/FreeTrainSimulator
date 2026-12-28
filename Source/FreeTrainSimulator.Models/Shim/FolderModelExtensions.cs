using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;

namespace FreeTrainSimulator.Models.Shim
{
    /// <summary>
    /// Extension methods for <see cref="FolderModel"/> providing convenient access to
    /// routes and rolling stock within a content folder.
    /// </summary>
    public static class FolderModelExtensions
    {
        public static Task<ImmutableArray<RouteModelHeader>> GetRoutes(this FolderModel folderModel, CancellationToken cancellationToken) => RouteModelHandler.GetRoutes(folderModel, cancellationToken);
        public static Task<ImmutableArray<WagonSetModel>> GetWagonSets(this FolderModel folderModel, CancellationToken cancellationToken) => WagonSetModelHandler.GetWagonSets(folderModel, cancellationToken);
        public static ValueTask<ImmutableArray<WagonReferenceModel>> GetLocomotives(this FolderModel folderModel, CancellationToken cancellationToken) => WagonSetModelHandler.GetLocomotives(folderModel, cancellationToken);
        public static Task<ImmutableArray<FormationModelHeader>> GetFormations(this FolderModel folderModel, CancellationToken cancellationToken) => FormationModelHandler.GetFormations(folderModel, cancellationToken);
        public static Task<ImmutableArray<VehicleModelHeader>> GetVehicles(this FolderModel folderModel, CancellationToken cancellationToken) => VehicleModelHandler.GetVehicles(folderModel, cancellationToken);

        public static Task PrepareDirectoryAsync(this FolderModel folderModel, CancellationToken cancellationToken) => FolderModelHandler.PrepareDirectoryAsync(folderModel, cancellationToken);
        public static Task SaveImportedAsync(this FolderModel folderModel, RouteModel model, CancellationToken cancellationToken) => RouteModelHandler.SaveAsync(model, folderModel, cancellationToken);
        public static Task SaveImportedAsync(this FolderModel folderModel, WagonReferenceModel model, CancellationToken cancellationToken) => WagonReferenceHandler.SaveAsync(model, folderModel, cancellationToken);
        public static Task SaveImportedAsync(this FolderModel folderModel, WagonSetModel model, CancellationToken cancellationToken) => WagonSetModelHandler.SaveAsync(model, folderModel, cancellationToken);
        public static Task SaveImportedAsync(this FolderModel folderModel, VehicleModel model, CancellationToken cancellationToken) => VehicleModelHandler.SaveAsync(model, folderModel, cancellationToken);
        public static Task SaveImportedAsync(this FolderModel folderModel, FormationModel model, CancellationToken cancellationToken) => FormationModelHandler.SaveAsync(model, folderModel, cancellationToken);

        public static Task<FormationModel> GetFormation(this FolderModel folderModel, string formationId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(folderModel, nameof(folderModel));
            ArgumentException.ThrowIfNullOrEmpty(formationId, nameof(formationId));

            return FormationModelHandler.GetExtended(formationId, folderModel, cancellationToken);
        }

        public static Task<VehicleModel> GetVehicle(this FolderModel folderModel, string vehicleId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(folderModel, nameof(folderModel));
            ArgumentException.ThrowIfNullOrEmpty(vehicleId, nameof(vehicleId));

            return VehicleModelHandler.GetExtended(vehicleId, folderModel, cancellationToken);
        }

        public static async ValueTask<RouteModel> RouteModel(this FolderModel folderModel, string routeId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(folderModel, nameof(folderModel));
            ArgumentException.ThrowIfNullOrEmpty(routeId, nameof(routeId));

            return await RouteModelHandler.GetExtended(routeId, folderModel, cancellationToken).ConfigureAwait(false);
        }

        public static async ValueTask<WagonSetModel> WagonSetModel(this FolderModel folderModel, string wagonSetId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(folderModel, nameof(folderModel));
            ArgumentException.ThrowIfNullOrEmpty(wagonSetId, nameof(wagonSetId));

            return await WagonSetModelHandler.GetCore(wagonSetId, folderModel, cancellationToken).ConfigureAwait(false);
        }
    }
}
