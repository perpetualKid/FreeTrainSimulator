using System.Windows;

using FreeTrainSimulator.Common.Logging;

namespace FreeTrainSimulator.Toolbox
{
    public partial class App : Application
    {
        private readonly ApplicationSession session = ApplicationSession.Start();

        protected override void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += (_, args) => session.ReportCrash(args.Exception);
            base.OnStartup(e);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                base.OnExit(e);
            }
            finally
            {
                session.Dispose();
            }
        }
    }
}
