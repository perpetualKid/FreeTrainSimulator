using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Content;

namespace FreeTrainSimulator.Models.Handler
{
    internal sealed class FormationModelHandler : ContentHandlerBase<FormationModelHeader>
    {
        public static Task SaveAsync(FormationModel model, FolderModel folder, CancellationToken cancellationToken) => SaveWithHeader<FormationModelHeader, FormationModel>(model, folder, cancellationToken);

        public static Task<ImmutableArray<FormationModelHeader>> GetFormations(FolderModel folderModel, CancellationToken cancellationToken)
            => GetOrAddCollection(folderModel, FromHeaderFile<FormationModelHeader, FolderModel>, cancellationToken);

        public static Task<FormationModel> GetExtended(string formationId, FolderModel folderModel, CancellationToken cancellationToken)
        {
            ValidateFileId(formationId, nameof(formationId));
            return GetOrAddExtended<FormationModel, FolderModel>(formationId, folderModel, cancellationToken);
        }
    }
}