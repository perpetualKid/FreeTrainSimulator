using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Content;

namespace FreeTrainSimulator.Models.Handler
{
    internal sealed class VehicleModelHandler : ContentHandlerBase<VehicleModel>
    {
        public static Task<VehicleModel> GetCore(string vehicleId, FolderModel folderModel, CancellationToken cancellationToken)
        {
            ValidateFileId(vehicleId, nameof(vehicleId));
            return GetOrAddCore(vehicleId, folderModel, cancellationToken);
        }
    }
}