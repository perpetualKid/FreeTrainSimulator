using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Content;

namespace FreeTrainSimulator.Models.Handler
{
    internal sealed class FormationModelHandler : ContentHandlerBase<FormationModel>
    {
        public static Task<FormationModel> GetCore(string formationId, FolderModel folderModel, CancellationToken cancellationToken)
        {
            ValidateFileId(formationId, nameof(formationId));
            return GetOrAddCore(formationId, folderModel, cancellationToken);
        }
    }
}