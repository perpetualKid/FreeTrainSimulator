using System.Collections.Immutable;
using System.ComponentModel;

using FreeTrainSimulator.Toolbox.Hosting;

namespace FreeTrainSimulator.Toolbox.ViewModels
{
    /// <summary>The Routes pane's binding source, both before and after the map host starts.</summary>
    internal interface IRouteBrowser : INotifyPropertyChanged
    {
        ImmutableArray<ToolboxMenuEntry> ContentFolders { get; }
        ImmutableArray<ToolboxMenuEntry> Routes { get; }
        bool Enabled { get; }
        string StatusMessage { get; }
        string Error { get; }
        ToolboxMenuEntry SelectedFolder { get; set; }
        ToolboxMenuEntry SelectedRoute { get; set; }
    }
}