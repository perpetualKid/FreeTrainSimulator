namespace FreeTrainSimulator.Toolbox.ViewModels
{
    /// <summary>Starts or stops updates as a dockable tool window is shown or hidden.</summary>
    internal interface IToolWindowLifecycle
    {
        void Start();

        void Stop();
    }
}