using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Launch;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Models.Imported.Shim;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;

using GetText;
using GetText.WindowsForms;

namespace FreeTrainSimulator.Menu
{
    public partial class ImportExportSaveForm : Form
    {
        private readonly SavePointModel savePoint;
        private readonly ActivityType saveMode;
        private readonly RouteModelHeader destinationRoute;

        private readonly ICatalog catalog;
        private bool transferInProgress;

        internal ImportExportSaveForm(SavePointModel savePoint, ActivityType saveMode, RouteModelHeader destinationRoute, ICatalog catalog)
        {
            this.catalog = catalog;
            InitializeComponent();  // Needed so that setting StartPosition = CenterParent is respected.

            Localizer.Localize(this, catalog);

            this.savePoint = savePoint;
            this.saveMode = saveMode;
            this.destinationRoute = destinationRoute;
            if (!Directory.Exists(RuntimeInfo.SavePackFolder))
                Directory.CreateDirectory(RuntimeInfo.SavePackFolder);
            UpdateFileList(null);
            bExport.Enabled = (savePoint != null);
            ofdImportSave.Filter = $"{RuntimeInfo.ProductName}{catalog.GetString("Save Packs")} (*{FileNameExtensions.SavePackFile})|*{FileNameExtensions.SavePackFile}|{catalog.GetString("All files")} (*.*)|*";
        }

        #region Event handlers
        private async void ButtonImportSave_Click(object sender, EventArgs e)
        {
            // Show the dialog and get result.
            ofdImportSave.InitialDirectory = RuntimeInfo.SavePackFolder;
            if (ofdImportSave.ShowDialog() == DialogResult.OK)
            {
                string path = ofdImportSave.FileName;
                DialogResult destination = destinationRoute == null ? DialogResult.No : MessageBox.Show(this,
                    catalog.GetString("Import a separate copy for route '{0}' in content folder '{1}'? Choose No to keep the pack's original folder association.",
                        destinationRoute.Name, destinationRoute.Parent.Name), Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (destination == DialogResult.Cancel)
                    return;
                await TransferSavePackAsync(async () =>
                {
                    if (destination == DialogResult.Yes)
                        await SavePackFile.ImportAsync(path, RuntimeInfo.UserDataFolder, destinationRoute.Parent.Name, destinationRoute.Id, CancellationToken.None).ConfigureAwait(true);
                    else
                        await SavePackFile.ImportAsync(path, RuntimeInfo.UserDataFolder, CancellationToken.None).ConfigureAwait(true);
                    return true;
                },
                    catalog.GetString("Save Pack '{0}' imported successfully.", Path.GetFileNameWithoutExtension(path))).ConfigureAwait(true);
            }
        }

        private async void BExportClick(object sender, EventArgs e)
        {
            string savePath = savePoint.SourceFile();
            string fullZipFilePath = Path.Combine(RuntimeInfo.SavePackFolder, savePoint.Name + FileNameExtensions.SavePackFile);
            await TransferSavePackAsync(() => ExportSavePackAsync(fullZipFilePath, savePath),
                catalog.GetString("Save Pack '{0}' exported successfully.", Path.GetFileNameWithoutExtension(savePath))).ConfigureAwait(true);
        }

        private async Task<bool> ExportSavePackAsync(string packPath, string savePath)
        {
            if (saveMode != ActivityType.Activity && (File.Exists(Path.ChangeExtension(savePath, FileNameExtensions.TimelineFile))
                || File.Exists(Path.ChangeExtension(savePath, FileNameExtensions.JournalReplayFile))))
            {
                ProcessStartInfo start = new ProcessStartInfo(RuntimeInfo.ActivityRunnerPath)
                {
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                start.ArgumentList.Add(ActivityRunnerLaunchArguments.ExportSavePackCommand);
                start.ArgumentList.Add(savePath);
                start.ArgumentList.Add(packPath);
                FreeTrainSimulator.Common.Logging.ApplicationSession.ConfigureChildProcess(start);
                try
                {
                    using (Process worker = Process.Start(start))
                    {
                        string diagnostic = await worker.StandardError.ReadToEndAsync().ConfigureAwait(true);
                        await worker.WaitForExitAsync().ConfigureAwait(true);
                        if (worker.ExitCode == 0)
                            return true;
                        LogCheckpointExportFailed(Logger, worker.ExitCode, diagnostic);
                    }
                }
                catch (System.ComponentModel.Win32Exception error)
                {
                    LogCheckpointExportStartFailed(Logger, error);
                }

                if (MessageBox.Show(this, catalog.GetString("Could not include the checkpoint replay. Export the save without it?"),
                    RuntimeInfo.ProductName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return false;
            }

            await SavePackFile.ExportAsync(packPath, savePath, CancellationToken.None).ConfigureAwait(true);
            return true;
        }

        private void ButtonViewSavePacksFolderClick(object sender, EventArgs e)
        {
            ProcessStartInfo processStart = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{RuntimeInfo.SavePackFolder}\"" // Opens the SavePoint Packs folder
            };
            if (savePoint != null)
            {
                string targetFile = Path.GetFileNameWithoutExtension(savePoint.SourceFile()) + FileNameExtensions.SavePackFile;
                string fullZipFilePath = Path.Combine(RuntimeInfo.SavePackFolder, targetFile);
                if (File.Exists(fullZipFilePath))
                {
                    processStart.Arguments = $"/select,\"{fullZipFilePath}\""; // Opens the SavePoint Packs folder and selects the exported SavePack
                }
            }
            Process.Start(processStart);
        }
        #endregion

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e == null)
                return;

            base.OnFormClosing(e);
            if (transferInProgress && e.CloseReason == CloseReason.UserClosing)
                e.Cancel = true;
        }

        private async Task TransferSavePackAsync(Func<Task<bool>> transfer, string successMessage)
        {
            transferInProgress = true;
            bImportSave.Enabled = bExport.Enabled = false;
            UseWaitCursor = true;
            try
            {
                if (await transfer().ConfigureAwait(true) && !IsDisposed)
                    UpdateFileList(successMessage);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                LogSavePackTransferFailed(Logger, error);
                if (!IsDisposed)
                    MessageBox.Show(this, catalog.GetString("Save pack transfer failed: {0}", error.Message), RuntimeInfo.ProductName,
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                transferInProgress = false;
                if (!IsDisposed)
                {
                    UseWaitCursor = false;
                    bImportSave.Enabled = true;
                    bExport.Enabled = savePoint != null;
                }
            }
        }

        private void UpdateFileList(string message)
        {
            string[] files = Directory.GetFiles(RuntimeInfo.SavePackFolder, "*" + FileNameExtensions.SavePackFile);
            textBoxSavePacks.Text = string.IsNullOrEmpty(message) ? "" : message + "\r\n";
            textBoxSavePacks.Text += catalog.GetPluralString("Save Pack folder contains {0} save pack:", "Save Pack folder contains {0} save packs:", files.Length);
            foreach (string s in files)
                textBoxSavePacks.Text += "\r\n    " + Path.GetFileNameWithoutExtension(s);
        }
    }
}
