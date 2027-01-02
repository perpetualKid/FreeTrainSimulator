using FreeTrainSimulator.Models.Content;

namespace FreeTrainSimulator.Toolbox.PathEditing
{
    // Carries editor state through the existing path-selection request without persisting it.
    internal sealed record TransientPathDraft : PathModelHeader
    {
        internal PathModel Model { get; }
        internal PathModel OpenedImport { get; }

        internal TransientPathDraft(PathModel model, PathModel openedImport) : base(model)
        {
            Model = model;
            OpenedImport = openedImport;
        }
    }
}