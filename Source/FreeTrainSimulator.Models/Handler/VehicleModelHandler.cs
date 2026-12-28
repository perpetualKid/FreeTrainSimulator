using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Content;

namespace FreeTrainSimulator.Models.Handler
{
    internal sealed class VehicleModelHandler : ContentHandlerBase<VehicleModelHeader>
    {
        internal static Task SaveAsync(VehicleModel model, FolderModel folder, CancellationToken cancellationToken) => SaveWithHeader<VehicleModelHeader, VehicleModel>(model, folder, cancellationToken);

        public static Task<ImmutableArray<VehicleModelHeader>> GetVehicles(FolderModel folderModel, CancellationToken cancellationToken)
            => GetOrAddCollection(folderModel, FromHeaderFile<VehicleModelHeader, FolderModel>, cancellationToken);

        public static Task<VehicleModel> GetExtended(string vehicleId, FolderModel folderModel, CancellationToken cancellationToken)
        {
            ValidateFileId(vehicleId, nameof(vehicleId));
            return GetOrAddExtended<VehicleModel, FolderModel>(vehicleId, folderModel, cancellationToken);
        }
    }
}