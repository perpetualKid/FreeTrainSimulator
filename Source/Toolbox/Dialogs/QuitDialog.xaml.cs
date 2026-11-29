using System.Windows;

namespace FreeTrainSimulator.Toolbox.Dialogs
{
    /// <summary>
    /// WPF modal exit-confirmation dialog, replacing the legacy MonoGame <c>QuitWindow</c> popup in hosted
    /// mode. Using a WPF window (rather than a Win32 <c>MessageBox</c>) lets it reliably center on the owner
    /// window via <c>WindowStartupLocation="CenterOwner"</c>, including under per-monitor DPI.
    /// </summary>
    public partial class QuitDialog : Window
    {
        internal QuitDialog()
        {
            InitializeComponent();
        }

        private void ConfirmCloseButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
