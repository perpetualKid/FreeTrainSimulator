using System;

using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator;

using Orts.Formats.Msts;

namespace FreeTrainSimulator.Models.Imported.Shim
{
    /// <summary>Resolves legacy sources from the current model; only physical folders are cached by <see cref="FolderStructure"/>.</summary>
    public static class FileResolver
    {
        public static ContentFolderResolver ContentFolderResolver(FolderModel contentFolder)
        {
            ArgumentNullException.ThrowIfNull(contentFolder, nameof(contentFolder));
            return new ContentFolderResolver(contentFolder);
        }

        public static ContentRouteResolver ContentRouteResolver(RouteModelHeader routeModel) => new ContentRouteResolver(routeModel);
    }

    public sealed class ContentFolderResolver
    {
        public FolderModel ContentFolder { get; }

        public FolderStructure.ContentFolder MstsContentFolder { get; }

        public ContentFolderResolver(FolderModel contentFolderModel)
        {
            ContentFolder = contentFolderModel;
            MstsContentFolder = FolderStructure.Content(contentFolderModel?.ContentPath);
        }
    }

    public sealed class ContentRouteResolver
    {
        public FolderModel ContentFolder { get; }
        public RouteModelHeader RouteModel { get; }

        public FolderStructure.ContentFolder.RouteFolder MstsRouteFolder { get; }

        public ContentRouteResolver(RouteModelHeader routeModel)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            RouteModel = routeModel;
            MstsRouteFolder = routeModel.Parent.MstsContentFolder().Route(routeModel.Tags[RouteModelImportHandler.SourceNameKey]);
        }
    }
}
