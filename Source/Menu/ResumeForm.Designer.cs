using FreeTrainSimulator.Models.Settings;

namespace FreeTrainSimulator.Menu
{
    partial class ResumeForm {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();
            System.Windows.Forms.DataGridViewCellStyle dataGridViewCellStyle1 = new System.Windows.Forms.DataGridViewCellStyle();
            System.Windows.Forms.DataGridViewCellStyle dataGridViewCellStyle5 = new System.Windows.Forms.DataGridViewCellStyle();
            System.Windows.Forms.DataGridViewCellStyle dataGridViewCellStyle2 = new System.Windows.Forms.DataGridViewCellStyle();
            System.Windows.Forms.DataGridViewCellStyle dataGridViewCellStyle3 = new System.Windows.Forms.DataGridViewCellStyle();
            System.Windows.Forms.DataGridViewCellStyle dataGridViewCellStyle4 = new System.Windows.Forms.DataGridViewCellStyle();
            System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(ResumeForm));
            gridSaves = new System.Windows.Forms.DataGridView();
            realTimeDataGridViewTextBoxColumn = new System.Windows.Forms.DataGridViewTextBoxColumn();
            pathNameDataGridViewTextBoxColumn = new System.Windows.Forms.DataGridViewTextBoxColumn();
            gameTimeDataGridViewTextBoxColumn = new System.Windows.Forms.DataGridViewTextBoxColumn();
            currentTileDataGridViewTextBoxColumn = new System.Windows.Forms.DataGridViewTextBoxColumn();
            validDataGridViewCheckBoxColumn = new System.Windows.Forms.DataGridViewCheckBoxColumn();
            DebriefEvaluation = new System.Windows.Forms.DataGridViewCheckBoxColumn();
            saveBindingSource = new System.Windows.Forms.BindingSource(components);
            buttonResume = new System.Windows.Forms.Button();
            buttonDelete = new System.Windows.Forms.Button();
            buttonUndelete = new System.Windows.Forms.Button();
            labelInvalidSaves = new System.Windows.Forms.Label();
            buttonDeleteInvalid = new System.Windows.Forms.Button();
            toolTip = new System.Windows.Forms.ToolTip(components);
            buttonImportExportSaves = new System.Windows.Forms.Button();
            buttonReplayFromPreviousSave = new System.Windows.Forms.Button();
            replayOptions = new System.Windows.Forms.ContextMenuStrip(components);
            useManualReplay = new System.Windows.Forms.ToolStripMenuItem();
            buttonReplayFromStart = new System.Windows.Forms.Button();
            groupBoxInvalid = new System.Windows.Forms.GroupBox();
            tableLayoutPanel = new System.Windows.Forms.TableLayoutPanel();
            checkBoxReplayPauseBeforeEnd = new System.Windows.Forms.CheckBox();
            label1 = new System.Windows.Forms.Label();
            numericReplayPauseBeforeEnd = new System.Windows.Forms.NumericUpDown();
            panelSaves = new System.Windows.Forms.Panel();
            panelScreenshot = new System.Windows.Forms.Panel();
            pictureBoxScreenshot = new System.Windows.Forms.PictureBox();
            openFileDialog1 = new System.Windows.Forms.OpenFileDialog();
            multiplayerSavesPanel = new System.Windows.Forms.Panel();
            resumeTabs = new System.Windows.Forms.TabControl();
            savesTab = new System.Windows.Forms.TabPage();
            manualSavesUnavailable = new System.Windows.Forms.Label();
            recoveryTab = new System.Windows.Forms.TabPage();
            recoveryLayout = new System.Windows.Forms.TableLayoutPanel();
            recoveryProfile = new System.Windows.Forms.Label();
            recoveryFolderLabel = new System.Windows.Forms.Label();
            recoveryFolderFilter = new System.Windows.Forms.TextBox();
            recoveryRouteLabel = new System.Windows.Forms.Label();
            recoveryRouteFilter = new System.Windows.Forms.TextBox();
            recoveryScenarioLabel = new System.Windows.Forms.Label();
            recoveryScenarioFilter = new System.Windows.Forms.TextBox();
            recoveryStatus = new System.Windows.Forms.Label();
            recoverySessions = new System.Windows.Forms.ListView();
            recoveryFolderColumn = new System.Windows.Forms.ColumnHeader();
            recoveryRouteColumn = new System.Windows.Forms.ColumnHeader();
            recoveryModeColumn = new System.Windows.Forms.ColumnHeader();
            recoveryPathColumn = new System.Windows.Forms.ColumnHeader();
            recoveryConsistColumn = new System.Windows.Forms.ColumnHeader();
            recoveryRecordedColumn = new System.Windows.Forms.ColumnHeader();
            recoverySourceColumn = new System.Windows.Forms.ColumnHeader();
            recoveryDetails = new System.Windows.Forms.Label();
            checkpointPanel = new System.Windows.Forms.TableLayoutPanel();
            checkpointLabel = new System.Windows.Forms.Label();
            checkpointList = new System.Windows.Forms.ComboBox();
            resumeCheckpoint = new System.Windows.Forms.Button();
            replayCheckpoint = new System.Windows.Forms.Button();
            runActions = new System.Windows.Forms.FlowLayoutPanel();
            continueSession = new System.Windows.Forms.Button();
            recoverSession = new System.Windows.Forms.Button();
            ((System.ComponentModel.ISupportInitialize)gridSaves).BeginInit();
            ((System.ComponentModel.ISupportInitialize)saveBindingSource).BeginInit();
            replayOptions.SuspendLayout();
            groupBoxInvalid.SuspendLayout();
            tableLayoutPanel.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)numericReplayPauseBeforeEnd).BeginInit();
            panelSaves.SuspendLayout();
            panelScreenshot.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)pictureBoxScreenshot).BeginInit();
            resumeTabs.SuspendLayout();
            savesTab.SuspendLayout();
            recoveryTab.SuspendLayout();
            recoveryLayout.SuspendLayout();
            checkpointPanel.SuspendLayout();
            runActions.SuspendLayout();
            SuspendLayout();
            // 
            // gridSaves
            // 
            gridSaves.AllowUserToAddRows = false;
            gridSaves.AllowUserToDeleteRows = false;
            gridSaves.AutoGenerateColumns = false;
            gridSaves.AutoSizeRowsMode = System.Windows.Forms.DataGridViewAutoSizeRowsMode.AllCells;
            gridSaves.BackgroundColor = System.Drawing.SystemColors.Window;
            gridSaves.BorderStyle = System.Windows.Forms.BorderStyle.None;
            gridSaves.CellBorderStyle = System.Windows.Forms.DataGridViewCellBorderStyle.None;
            gridSaves.ColumnHeadersBorderStyle = System.Windows.Forms.DataGridViewHeaderBorderStyle.None;
            dataGridViewCellStyle1.Alignment = System.Windows.Forms.DataGridViewContentAlignment.MiddleLeft;
            dataGridViewCellStyle1.BackColor = System.Drawing.SystemColors.Control;
            dataGridViewCellStyle1.Font = new System.Drawing.Font("Segoe UI", 9F);
            dataGridViewCellStyle1.ForeColor = System.Drawing.SystemColors.ControlText;
            dataGridViewCellStyle1.SelectionBackColor = System.Drawing.SystemColors.Highlight;
            dataGridViewCellStyle1.SelectionForeColor = System.Drawing.SystemColors.HighlightText;
            dataGridViewCellStyle1.WrapMode = System.Windows.Forms.DataGridViewTriState.True;
            gridSaves.ColumnHeadersDefaultCellStyle = dataGridViewCellStyle1;
            gridSaves.ColumnHeadersHeight = 29;
            gridSaves.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            gridSaves.Columns.AddRange(new System.Windows.Forms.DataGridViewColumn[] { realTimeDataGridViewTextBoxColumn, pathNameDataGridViewTextBoxColumn, gameTimeDataGridViewTextBoxColumn, currentTileDataGridViewTextBoxColumn, validDataGridViewCheckBoxColumn, DebriefEvaluation });
            gridSaves.DataSource = saveBindingSource;
            dataGridViewCellStyle5.Alignment = System.Windows.Forms.DataGridViewContentAlignment.MiddleLeft;
            dataGridViewCellStyle5.BackColor = System.Drawing.SystemColors.Window;
            dataGridViewCellStyle5.Font = new System.Drawing.Font("Segoe UI", 9F);
            dataGridViewCellStyle5.ForeColor = System.Drawing.SystemColors.WindowText;
            dataGridViewCellStyle5.SelectionBackColor = System.Drawing.SystemColors.Highlight;
            dataGridViewCellStyle5.SelectionForeColor = System.Drawing.SystemColors.HighlightText;
            dataGridViewCellStyle5.WrapMode = System.Windows.Forms.DataGridViewTriState.False;
            gridSaves.DefaultCellStyle = dataGridViewCellStyle5;
            gridSaves.Dock = System.Windows.Forms.DockStyle.Fill;
            gridSaves.Location = new System.Drawing.Point(0, 0);
            gridSaves.Margin = new System.Windows.Forms.Padding(4);
            gridSaves.MultiSelect = false;
            gridSaves.Name = "gridSaves";
            gridSaves.ReadOnly = true;
            gridSaves.RowHeadersVisible = false;
            gridSaves.RowHeadersWidth = 51;
            gridSaves.RowTemplate.Resizable = System.Windows.Forms.DataGridViewTriState.False;
            gridSaves.SelectionMode = System.Windows.Forms.DataGridViewSelectionMode.FullRowSelect;
            gridSaves.Size = new System.Drawing.Size(499, 374);
            gridSaves.TabIndex = 0;
            gridSaves.SelectionChanged += GridSaves_SelectionChanged;
            gridSaves.DoubleClick += GridSaves_DoubleClick;
            // 
            // realTimeDataGridViewTextBoxColumn
            // 
            realTimeDataGridViewTextBoxColumn.DataPropertyName = "RealTime";
            dataGridViewCellStyle2.Alignment = System.Windows.Forms.DataGridViewContentAlignment.TopCenter;
            dataGridViewCellStyle2.Format = "g";
            dataGridViewCellStyle2.NullValue = null;
            realTimeDataGridViewTextBoxColumn.DefaultCellStyle = dataGridViewCellStyle2;
            realTimeDataGridViewTextBoxColumn.HeaderText = "Saved At";
            realTimeDataGridViewTextBoxColumn.MinimumWidth = 6;
            realTimeDataGridViewTextBoxColumn.Name = "realTimeDataGridViewTextBoxColumn";
            realTimeDataGridViewTextBoxColumn.ReadOnly = true;
            realTimeDataGridViewTextBoxColumn.Width = 102;
            // 
            // pathNameDataGridViewTextBoxColumn
            // 
            pathNameDataGridViewTextBoxColumn.DataPropertyName = "Path";
            pathNameDataGridViewTextBoxColumn.HeaderText = "Path";
            pathNameDataGridViewTextBoxColumn.MinimumWidth = 6;
            pathNameDataGridViewTextBoxColumn.Name = "pathNameDataGridViewTextBoxColumn";
            pathNameDataGridViewTextBoxColumn.ReadOnly = true;
            pathNameDataGridViewTextBoxColumn.Width = 116;
            // 
            // gameTimeDataGridViewTextBoxColumn
            // 
            gameTimeDataGridViewTextBoxColumn.DataPropertyName = "GameTime";
            dataGridViewCellStyle3.Alignment = System.Windows.Forms.DataGridViewContentAlignment.TopCenter;
            dataGridViewCellStyle3.Format = "hh\\:mm\\:ss";
            dataGridViewCellStyle3.NullValue = null;
            gameTimeDataGridViewTextBoxColumn.DefaultCellStyle = dataGridViewCellStyle3;
            gameTimeDataGridViewTextBoxColumn.HeaderText = "Time";
            gameTimeDataGridViewTextBoxColumn.MinimumWidth = 6;
            gameTimeDataGridViewTextBoxColumn.Name = "gameTimeDataGridViewTextBoxColumn";
            gameTimeDataGridViewTextBoxColumn.ReadOnly = true;
            gameTimeDataGridViewTextBoxColumn.Width = 78;
            // 
            // currentTileDataGridViewTextBoxColumn
            // 
            currentTileDataGridViewTextBoxColumn.DataPropertyName = "CurrentTile";
            dataGridViewCellStyle4.Alignment = System.Windows.Forms.DataGridViewContentAlignment.TopRight;
            currentTileDataGridViewTextBoxColumn.DefaultCellStyle = dataGridViewCellStyle4;
            currentTileDataGridViewTextBoxColumn.HeaderText = "Tile";
            currentTileDataGridViewTextBoxColumn.MinimumWidth = 6;
            currentTileDataGridViewTextBoxColumn.Name = "currentTileDataGridViewTextBoxColumn";
            currentTileDataGridViewTextBoxColumn.ReadOnly = true;
            currentTileDataGridViewTextBoxColumn.Width = 102;
            // 
            // validDataGridViewCheckBoxColumn
            // 
            validDataGridViewCheckBoxColumn.DataPropertyName = "ValidState";
            validDataGridViewCheckBoxColumn.HeaderText = "Valid";
            validDataGridViewCheckBoxColumn.MinimumWidth = 6;
            validDataGridViewCheckBoxColumn.Name = "validDataGridViewCheckBoxColumn";
            validDataGridViewCheckBoxColumn.ReadOnly = true;
            validDataGridViewCheckBoxColumn.ThreeState = true;
            validDataGridViewCheckBoxColumn.Width = 48;
            // 
            // DebriefEvaluation
            // 
            DebriefEvaluation.DataPropertyName = "DebriefEvaluation";
            DebriefEvaluation.HeaderText = "Eval";
            DebriefEvaluation.MinimumWidth = 6;
            DebriefEvaluation.Name = "DebriefEvaluation";
            DebriefEvaluation.ReadOnly = true;
            DebriefEvaluation.Width = 48;
            // 
            // saveBindingSource
            // 
            saveBindingSource.DataSource = typeof(SavePointModel);
            // 
            // buttonResume
            // 
            buttonResume.Anchor = System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Right;
            buttonResume.Location = new System.Drawing.Point(971, 491);
            buttonResume.Margin = new System.Windows.Forms.Padding(4);
            buttonResume.Name = "buttonResume";
            buttonResume.Size = new System.Drawing.Size(100, 28);
            buttonResume.TabIndex = 1;
            buttonResume.Text = "Resume";
            buttonResume.UseVisualStyleBackColor = true;
            buttonResume.Click += ButtonResume_Click;
            // 
            // buttonDelete
            // 
            buttonDelete.Anchor = System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Right;
            buttonDelete.Location = new System.Drawing.Point(405, 388);
            buttonDelete.Margin = new System.Windows.Forms.Padding(4);
            buttonDelete.Name = "buttonDelete";
            buttonDelete.Size = new System.Drawing.Size(100, 28);
            buttonDelete.TabIndex = 7;
            buttonDelete.Text = "Delete";
            toolTip.SetToolTip(buttonDelete, "Deletes the currently selected save or saves.");
            buttonDelete.UseVisualStyleBackColor = true;
            buttonDelete.Click += ButtonDelete_Click;
            // 
            // buttonUndelete
            // 
            buttonUndelete.Anchor = System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Right;
            buttonUndelete.Location = new System.Drawing.Point(405, 424);
            buttonUndelete.Margin = new System.Windows.Forms.Padding(4);
            buttonUndelete.Name = "buttonUndelete";
            buttonUndelete.Size = new System.Drawing.Size(100, 28);
            buttonUndelete.TabIndex = 8;
            buttonUndelete.Text = "Undelete";
            toolTip.SetToolTip(buttonUndelete, "Restores deleted saves to their original folders without replacing existing files.");
            buttonUndelete.UseVisualStyleBackColor = true;
            buttonUndelete.Click += ButtonUndelete_Click;
            // 
            // labelInvalidSaves
            // 
            labelInvalidSaves.Anchor = System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Left | System.Windows.Forms.AnchorStyles.Right;
            labelInvalidSaves.Location = new System.Drawing.Point(8, 20);
            labelInvalidSaves.Margin = new System.Windows.Forms.Padding(4, 0, 4, 0);
            labelInvalidSaves.Name = "labelInvalidSaves";
            labelInvalidSaves.Size = new System.Drawing.Size(377, 76);
            labelInvalidSaves.TabIndex = 0;
            // 
            // buttonDeleteInvalid
            // 
            buttonDeleteInvalid.Anchor = System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Left;
            buttonDeleteInvalid.Location = new System.Drawing.Point(8, 99);
            buttonDeleteInvalid.Margin = new System.Windows.Forms.Padding(4);
            buttonDeleteInvalid.Name = "buttonDeleteInvalid";
            buttonDeleteInvalid.Size = new System.Drawing.Size(259, 28);
            buttonDeleteInvalid.TabIndex = 1;
            buttonDeleteInvalid.Text = "Delete all invalid saves";
            buttonDeleteInvalid.UseVisualStyleBackColor = true;
            buttonDeleteInvalid.Click += ButtonDeleteInvalid_Click;
            // 
            // buttonImportExportSaves
            // 
            buttonImportExportSaves.Location = new System.Drawing.Point(405, 460);
            buttonImportExportSaves.Margin = new System.Windows.Forms.Padding(4);
            buttonImportExportSaves.Name = "buttonImportExportSaves";
            tableLayoutPanel.SetRowSpan(buttonImportExportSaves, 2);
            buttonImportExportSaves.Size = new System.Drawing.Size(100, 60);
            buttonImportExportSaves.TabIndex = 9;
            buttonImportExportSaves.Text = "Import/ export";
            toolTip.SetToolTip(buttonImportExportSaves, "Restores all saves deleted in this session.");
            buttonImportExportSaves.UseVisualStyleBackColor = true;
            buttonImportExportSaves.Click += ButtonImportExportSaves_Click;
            // 
            // buttonReplayFromPreviousSave
            // 
            buttonReplayFromPreviousSave.ContextMenuStrip = replayOptions;
            buttonReplayFromPreviousSave.Location = new System.Drawing.Point(513, 491);
            buttonReplayFromPreviousSave.Margin = new System.Windows.Forms.Padding(4);
            buttonReplayFromPreviousSave.Name = "buttonReplayFromPreviousSave";
            buttonReplayFromPreviousSave.Size = new System.Drawing.Size(200, 28);
            buttonReplayFromPreviousSave.TabIndex = 2;
            buttonReplayFromPreviousSave.Text = "Replay from previous save";
            toolTip.SetToolTip(buttonReplayFromPreviousSave, "When both histories exist, right-click or press Shift+F10 to choose manual replay.");
            buttonReplayFromPreviousSave.UseVisualStyleBackColor = true;
            buttonReplayFromPreviousSave.Click += ButtonReplayFromPreviousSave_Click;
            // 
            // replayOptions
            // 
            replayOptions.Items.AddRange(new System.Windows.Forms.ToolStripItem[] { useManualReplay });
            replayOptions.Name = "replayOptions";
            replayOptions.Size = new System.Drawing.Size(238, 26);
            // 
            // useManualReplay
            // 
            useManualReplay.CheckOnClick = true;
            useManualReplay.Name = "useManualReplay";
            useManualReplay.Size = new System.Drawing.Size(237, 22);
            useManualReplay.Text = "Use manual replay for this save";
            useManualReplay.Click += UseManualReplay_Click;
            // 
            // buttonReplayFromStart
            // 
            buttonReplayFromStart.ContextMenuStrip = replayOptions;
            buttonReplayFromStart.Location = new System.Drawing.Point(721, 491);
            buttonReplayFromStart.Margin = new System.Windows.Forms.Padding(4);
            buttonReplayFromStart.Name = "buttonReplayFromStart";
            buttonReplayFromStart.Size = new System.Drawing.Size(200, 28);
            buttonReplayFromStart.TabIndex = 3;
            buttonReplayFromStart.Text = "Replay from start";
            toolTip.SetToolTip(buttonReplayFromStart, "When both histories exist, right-click or press Shift+F10 to choose manual replay.");
            buttonReplayFromStart.UseVisualStyleBackColor = true;
            buttonReplayFromStart.Click += ButtonReplayFromStart_Click;
            // 
            // groupBoxInvalid
            // 
            groupBoxInvalid.Controls.Add(labelInvalidSaves);
            groupBoxInvalid.Controls.Add(buttonDeleteInvalid);
            groupBoxInvalid.Dock = System.Windows.Forms.DockStyle.Fill;
            groupBoxInvalid.Location = new System.Drawing.Point(4, 388);
            groupBoxInvalid.Margin = new System.Windows.Forms.Padding(4);
            groupBoxInvalid.Name = "groupBoxInvalid";
            groupBoxInvalid.Padding = new System.Windows.Forms.Padding(4);
            tableLayoutPanel.SetRowSpan(groupBoxInvalid, 4);
            groupBoxInvalid.Size = new System.Drawing.Size(393, 135);
            groupBoxInvalid.TabIndex = 10;
            groupBoxInvalid.TabStop = false;
            groupBoxInvalid.Text = "Invalid saves";
            // 
            // tableLayoutPanel
            // 
            tableLayoutPanel.ColumnCount = 5;
            tableLayoutPanel.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
            tableLayoutPanel.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle());
            tableLayoutPanel.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle());
            tableLayoutPanel.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle());
            tableLayoutPanel.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle());
            tableLayoutPanel.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 27F));
            tableLayoutPanel.Controls.Add(groupBoxInvalid, 0, 1);
            tableLayoutPanel.Controls.Add(buttonImportExportSaves, 1, 3);
            tableLayoutPanel.Controls.Add(buttonReplayFromPreviousSave, 2, 4);
            tableLayoutPanel.Controls.Add(buttonReplayFromStart, 3, 4);
            tableLayoutPanel.Controls.Add(buttonResume, 4, 4);
            tableLayoutPanel.Controls.Add(checkBoxReplayPauseBeforeEnd, 2, 2);
            tableLayoutPanel.Controls.Add(label1, 2, 3);
            tableLayoutPanel.Controls.Add(numericReplayPauseBeforeEnd, 3, 3);
            tableLayoutPanel.Controls.Add(buttonDelete, 1, 1);
            tableLayoutPanel.Controls.Add(buttonUndelete, 1, 2);
            tableLayoutPanel.Controls.Add(panelSaves, 0, 0);
            tableLayoutPanel.Controls.Add(panelScreenshot, 2, 0);
            tableLayoutPanel.Dock = System.Windows.Forms.DockStyle.Fill;
            tableLayoutPanel.Location = new System.Drawing.Point(8, 23);
            tableLayoutPanel.Margin = new System.Windows.Forms.Padding(0);
            tableLayoutPanel.Name = "tableLayoutPanel";
            tableLayoutPanel.RowCount = 5;
            tableLayoutPanel.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100F));
            tableLayoutPanel.RowStyles.Add(new System.Windows.Forms.RowStyle());
            tableLayoutPanel.RowStyles.Add(new System.Windows.Forms.RowStyle());
            tableLayoutPanel.RowStyles.Add(new System.Windows.Forms.RowStyle());
            tableLayoutPanel.RowStyles.Add(new System.Windows.Forms.RowStyle());
            tableLayoutPanel.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 20F));
            tableLayoutPanel.Size = new System.Drawing.Size(1075, 527);
            tableLayoutPanel.TabIndex = 0;
            // 
            // checkBoxReplayPauseBeforeEnd
            // 
            checkBoxReplayPauseBeforeEnd.AutoSize = true;
            checkBoxReplayPauseBeforeEnd.Checked = true;
            checkBoxReplayPauseBeforeEnd.CheckState = System.Windows.Forms.CheckState.Checked;
            checkBoxReplayPauseBeforeEnd.Location = new System.Drawing.Point(513, 424);
            checkBoxReplayPauseBeforeEnd.Margin = new System.Windows.Forms.Padding(4);
            checkBoxReplayPauseBeforeEnd.Name = "checkBoxReplayPauseBeforeEnd";
            checkBoxReplayPauseBeforeEnd.Size = new System.Drawing.Size(171, 19);
            checkBoxReplayPauseBeforeEnd.TabIndex = 4;
            checkBoxReplayPauseBeforeEnd.Text = "Pause manual replay at end";
            checkBoxReplayPauseBeforeEnd.UseVisualStyleBackColor = true;
            // 
            // label1
            // 
            label1.Anchor = System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Right;
            label1.AutoSize = true;
            label1.Location = new System.Drawing.Point(566, 456);
            label1.Margin = new System.Windows.Forms.Padding(4, 0, 4, 0);
            label1.Name = "label1";
            label1.Size = new System.Drawing.Size(147, 31);
            label1.TabIndex = 6;
            label1.Text = "Pause seconds before end:";
            label1.TextAlign = System.Drawing.ContentAlignment.MiddleRight;
            // 
            // numericReplayPauseBeforeEnd
            // 
            numericReplayPauseBeforeEnd.Anchor = System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Left;
            numericReplayPauseBeforeEnd.Location = new System.Drawing.Point(721, 460);
            numericReplayPauseBeforeEnd.Margin = new System.Windows.Forms.Padding(4);
            numericReplayPauseBeforeEnd.Maximum = new decimal(new int[] { 3600, 0, 0, 0 });
            numericReplayPauseBeforeEnd.Minimum = new decimal(new int[] { 3600, 0, 0, int.MinValue });
            numericReplayPauseBeforeEnd.Name = "numericReplayPauseBeforeEnd";
            numericReplayPauseBeforeEnd.Size = new System.Drawing.Size(69, 23);
            numericReplayPauseBeforeEnd.TabIndex = 5;
            numericReplayPauseBeforeEnd.TextAlign = System.Windows.Forms.HorizontalAlignment.Right;
            // 
            // panelSaves
            // 
            panelSaves.BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle;
            tableLayoutPanel.SetColumnSpan(panelSaves, 2);
            panelSaves.Controls.Add(gridSaves);
            panelSaves.Dock = System.Windows.Forms.DockStyle.Fill;
            panelSaves.Location = new System.Drawing.Point(4, 4);
            panelSaves.Margin = new System.Windows.Forms.Padding(4);
            panelSaves.Name = "panelSaves";
            panelSaves.Size = new System.Drawing.Size(501, 376);
            panelSaves.TabIndex = 11;
            // 
            // panelScreenshot
            // 
            panelScreenshot.BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle;
            tableLayoutPanel.SetColumnSpan(panelScreenshot, 3);
            panelScreenshot.Controls.Add(pictureBoxScreenshot);
            panelScreenshot.Dock = System.Windows.Forms.DockStyle.Fill;
            panelScreenshot.Location = new System.Drawing.Point(513, 4);
            panelScreenshot.Margin = new System.Windows.Forms.Padding(4);
            panelScreenshot.Name = "panelScreenshot";
            panelScreenshot.Size = new System.Drawing.Size(558, 376);
            panelScreenshot.TabIndex = 12;
            // 
            // pictureBoxScreenshot
            // 
            pictureBoxScreenshot.Dock = System.Windows.Forms.DockStyle.Fill;
            pictureBoxScreenshot.Location = new System.Drawing.Point(0, 0);
            pictureBoxScreenshot.Margin = new System.Windows.Forms.Padding(0);
            pictureBoxScreenshot.Name = "pictureBoxScreenshot";
            pictureBoxScreenshot.Size = new System.Drawing.Size(556, 374);
            pictureBoxScreenshot.SizeMode = System.Windows.Forms.PictureBoxSizeMode.Zoom;
            pictureBoxScreenshot.TabIndex = 5;
            pictureBoxScreenshot.TabStop = false;
            pictureBoxScreenshot.Click += PictureBoxScreenshot_Click;
            // 
            // openFileDialog1
            // 
            openFileDialog1.FileName = "openFileDialog1";
            // 
            // multiplayerSavesPanel
            // 
            multiplayerSavesPanel.Dock = System.Windows.Forms.DockStyle.Fill;
            multiplayerSavesPanel.Location = new System.Drawing.Point(0, 0);
            multiplayerSavesPanel.Name = "multiplayerSavesPanel";
            multiplayerSavesPanel.Padding = new System.Windows.Forms.Padding(12, 11, 12, 11);
            multiplayerSavesPanel.Size = new System.Drawing.Size(1099, 586);
            multiplayerSavesPanel.TabIndex = 1;
            multiplayerSavesPanel.Visible = false;
            // 
            // resumeTabs
            // 
            resumeTabs.Controls.Add(savesTab);
            resumeTabs.Controls.Add(recoveryTab);
            resumeTabs.Dock = System.Windows.Forms.DockStyle.Fill;
            resumeTabs.Location = new System.Drawing.Point(0, 0);
            resumeTabs.Name = "resumeTabs";
            resumeTabs.SelectedIndex = 0;
            resumeTabs.Size = new System.Drawing.Size(1099, 586);
            resumeTabs.TabIndex = 0;
            // 
            // savesTab
            // 
            savesTab.Controls.Add(tableLayoutPanel);
            savesTab.Controls.Add(manualSavesUnavailable);
            savesTab.Location = new System.Drawing.Point(4, 24);
            savesTab.Name = "savesTab";
            savesTab.Padding = new System.Windows.Forms.Padding(8);
            savesTab.Size = new System.Drawing.Size(1091, 558);
            savesTab.TabIndex = 0;
            savesTab.Text = "Saves and replays";
            // 
            // manualSavesUnavailable
            // 
            manualSavesUnavailable.AutoSize = true;
            manualSavesUnavailable.Dock = System.Windows.Forms.DockStyle.Top;
            manualSavesUnavailable.Location = new System.Drawing.Point(8, 8);
            manualSavesUnavailable.Name = "manualSavesUnavailable";
            manualSavesUnavailable.Size = new System.Drawing.Size(362, 15);
            manualSavesUnavailable.TabIndex = 1;
            manualSavesUnavailable.Text = "Select a route and scenario in the launcher to browse manual saves.";
            manualSavesUnavailable.Visible = false;
            // 
            // recoveryTab
            // 
            recoveryTab.Controls.Add(recoveryLayout);
            recoveryTab.Location = new System.Drawing.Point(4, 24);
            recoveryTab.Name = "recoveryTab";
            recoveryTab.Padding = new System.Windows.Forms.Padding(8);
            recoveryTab.Size = new System.Drawing.Size(1091, 558);
            recoveryTab.TabIndex = 1;
            recoveryTab.Text = "Recovery (preview)";
            // 
            // recoveryLayout
            // 
            recoveryLayout.ColumnCount = 2;
            recoveryLayout.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle());
            recoveryLayout.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
            recoveryLayout.Controls.Add(recoveryProfile, 0, 0);
            recoveryLayout.Controls.Add(recoveryFolderLabel, 0, 1);
            recoveryLayout.Controls.Add(recoveryFolderFilter, 1, 1);
            recoveryLayout.Controls.Add(recoveryRouteLabel, 0, 2);
            recoveryLayout.Controls.Add(recoveryRouteFilter, 1, 2);
            recoveryLayout.Controls.Add(recoveryScenarioLabel, 0, 3);
            recoveryLayout.Controls.Add(recoveryScenarioFilter, 1, 3);
            recoveryLayout.Controls.Add(recoveryStatus, 0, 4);
            recoveryLayout.Controls.Add(recoverySessions, 0, 5);
            recoveryLayout.Controls.Add(recoveryDetails, 0, 6);
            recoveryLayout.Controls.Add(checkpointPanel, 0, 7);
            recoveryLayout.Controls.Add(runActions, 0, 8);
            recoveryLayout.Dock = System.Windows.Forms.DockStyle.Fill;
            recoveryLayout.Location = new System.Drawing.Point(8, 8);
            recoveryLayout.Name = "recoveryLayout";
            recoveryLayout.RowCount = 9;
            recoveryLayout.RowStyles.Add(new System.Windows.Forms.RowStyle());
            recoveryLayout.RowStyles.Add(new System.Windows.Forms.RowStyle());
            recoveryLayout.RowStyles.Add(new System.Windows.Forms.RowStyle());
            recoveryLayout.RowStyles.Add(new System.Windows.Forms.RowStyle());
            recoveryLayout.RowStyles.Add(new System.Windows.Forms.RowStyle());
            recoveryLayout.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100F));
            recoveryLayout.RowStyles.Add(new System.Windows.Forms.RowStyle());
            recoveryLayout.RowStyles.Add(new System.Windows.Forms.RowStyle());
            recoveryLayout.RowStyles.Add(new System.Windows.Forms.RowStyle());
            recoveryLayout.Size = new System.Drawing.Size(1075, 542);
            recoveryLayout.TabIndex = 0;
            // 
            // recoveryProfile
            // 
            recoveryProfile.AutoSize = true;
            recoveryLayout.SetColumnSpan(recoveryProfile, 2);
            recoveryProfile.Location = new System.Drawing.Point(3, 0);
            recoveryProfile.Name = "recoveryProfile";
            recoveryProfile.Size = new System.Drawing.Size(207, 15);
            recoveryProfile.TabIndex = 0;
            recoveryProfile.Text = "Profile: {0}. Select a session to recover.";
            // 
            // recoveryFolderLabel
            // 
            recoveryFolderLabel.Anchor = System.Windows.Forms.AnchorStyles.Left;
            recoveryFolderLabel.AutoSize = true;
            recoveryFolderLabel.Location = new System.Drawing.Point(3, 22);
            recoveryFolderLabel.Name = "recoveryFolderLabel";
            recoveryFolderLabel.Size = new System.Drawing.Size(127, 15);
            recoveryFolderLabel.TabIndex = 0;
            recoveryFolderLabel.Text = "Filter by content folder";
            // 
            // recoveryFolderFilter
            // 
            recoveryFolderFilter.AccessibleName = "Filter by content folder";
            recoveryFolderFilter.Dock = System.Windows.Forms.DockStyle.Fill;
            recoveryFolderFilter.Location = new System.Drawing.Point(136, 18);
            recoveryFolderFilter.Name = "recoveryFolderFilter";
            recoveryFolderFilter.Size = new System.Drawing.Size(936, 23);
            recoveryFolderFilter.TabIndex = 1;
            // 
            // recoveryRouteLabel
            // 
            recoveryRouteLabel.Anchor = System.Windows.Forms.AnchorStyles.Left;
            recoveryRouteLabel.AutoSize = true;
            recoveryRouteLabel.Location = new System.Drawing.Point(3, 51);
            recoveryRouteLabel.Name = "recoveryRouteLabel";
            recoveryRouteLabel.Size = new System.Drawing.Size(80, 15);
            recoveryRouteLabel.TabIndex = 2;
            recoveryRouteLabel.Text = "Filter by route";
            // 
            // recoveryRouteFilter
            // 
            recoveryRouteFilter.AccessibleName = "Filter by route";
            recoveryRouteFilter.Dock = System.Windows.Forms.DockStyle.Fill;
            recoveryRouteFilter.Location = new System.Drawing.Point(136, 47);
            recoveryRouteFilter.Name = "recoveryRouteFilter";
            recoveryRouteFilter.Size = new System.Drawing.Size(936, 23);
            recoveryRouteFilter.TabIndex = 3;
            // recoveryScenarioLabel
            recoveryScenarioLabel.Anchor = System.Windows.Forms.AnchorStyles.Left;
            recoveryScenarioLabel.AutoSize = true;
            recoveryScenarioLabel.Name = "recoveryScenarioLabel";
            recoveryScenarioLabel.Text = "Filter by activity, path, or mode";
            // recoveryScenarioFilter
            recoveryScenarioFilter.Dock = System.Windows.Forms.DockStyle.Fill;
            recoveryScenarioFilter.Name = "recoveryScenarioFilter";
            recoveryScenarioFilter.TabIndex = 4;
            // 
            // recoveryStatus
            // 
            recoveryStatus.AutoSize = true;
            recoveryLayout.SetColumnSpan(recoveryStatus, 2);
            recoveryStatus.Dock = System.Windows.Forms.DockStyle.Fill;
            recoveryStatus.Location = new System.Drawing.Point(3, 73);
            recoveryStatus.Name = "recoveryStatus";
            recoveryStatus.Size = new System.Drawing.Size(1069, 15);
            recoveryStatus.TabIndex = 5;
            // 
            // recoverySessions
            // 
            recoverySessions.Columns.AddRange(new System.Windows.Forms.ColumnHeader[] { recoveryFolderColumn, recoveryRouteColumn, recoveryModeColumn, recoveryPathColumn, recoveryConsistColumn, recoveryRecordedColumn, recoverySourceColumn });
            recoveryLayout.SetColumnSpan(recoverySessions, 2);
            recoverySessions.Dock = System.Windows.Forms.DockStyle.Fill;
            recoverySessions.FullRowSelect = true;
            recoverySessions.Location = new System.Drawing.Point(3, 91);
            recoverySessions.MultiSelect = false;
            recoverySessions.Name = "recoverySessions";
            recoverySessions.Size = new System.Drawing.Size(1069, 359);
            recoverySessions.TabIndex = 6;
            recoverySessions.UseCompatibleStateImageBehavior = false;
            recoverySessions.View = System.Windows.Forms.View.Details;
            // 
            // recoveryFolderColumn
            // 
            recoveryFolderColumn.Text = "Content folder";
            recoveryFolderColumn.Width = 160;
            // 
            // recoveryRouteColumn
            // 
            recoveryRouteColumn.Text = "Route";
            recoveryRouteColumn.Width = 200;
            // 
            // recoveryModeColumn
            // 
            recoveryModeColumn.Text = "Mode";
            recoveryModeColumn.Width = 95;
            // 
            // recoveryPathColumn
            // 
            recoveryPathColumn.Text = "Path";
            recoveryPathColumn.Width = 200;
            // 
            // recoveryConsistColumn
            // 
            recoveryConsistColumn.Text = "Consist";
            recoveryConsistColumn.Width = 125;
            // 
            // recoveryRecordedColumn
            // 
            recoveryRecordedColumn.Text = "Last updated";
            recoveryRecordedColumn.Width = 130;
            // recoverySourceColumn
            recoverySourceColumn.Text = "Source";
            recoverySourceColumn.Width = 120;
            // 
            // recoveryDetails
            // 
            recoveryDetails.AutoSize = true;
            recoveryLayout.SetColumnSpan(recoveryDetails, 2);
            recoveryDetails.Dock = System.Windows.Forms.DockStyle.Fill;
            recoveryDetails.Location = new System.Drawing.Point(3, 453);
            recoveryDetails.Name = "recoveryDetails";
            recoveryDetails.Size = new System.Drawing.Size(1069, 15);
            recoveryDetails.TabIndex = 7;
            // 
            // checkpointPanel
            // 
            checkpointPanel.AutoSize = true;
            checkpointPanel.ColumnCount = 4;
            recoveryLayout.SetColumnSpan(checkpointPanel, 2);
            checkpointPanel.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle());
            checkpointPanel.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
            checkpointPanel.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle());
            checkpointPanel.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle());
            checkpointPanel.Controls.Add(checkpointLabel, 0, 0);
            checkpointPanel.Controls.Add(checkpointList, 1, 0);
            checkpointPanel.Controls.Add(resumeCheckpoint, 2, 0);
            checkpointPanel.Controls.Add(replayCheckpoint, 3, 0);
            checkpointPanel.Dock = System.Windows.Forms.DockStyle.Fill;
            checkpointPanel.Location = new System.Drawing.Point(3, 471);
            checkpointPanel.Name = "checkpointPanel";
            checkpointPanel.RowCount = 1;
            checkpointPanel.RowStyles.Add(new System.Windows.Forms.RowStyle());
            checkpointPanel.Size = new System.Drawing.Size(1069, 31);
            checkpointPanel.TabIndex = 8;
            // 
            // checkpointLabel
            // 
            checkpointLabel.Anchor = System.Windows.Forms.AnchorStyles.Left;
            checkpointLabel.AutoSize = true;
            checkpointLabel.Location = new System.Drawing.Point(3, 8);
            checkpointLabel.Name = "checkpointLabel";
            checkpointLabel.Size = new System.Drawing.Size(105, 15);
            checkpointLabel.TabIndex = 0;
            checkpointLabel.Text = "Saved checkpoints";
            // 
            // checkpointList
            // 
            checkpointList.AccessibleName = "Saved checkpoints";
            checkpointList.Dock = System.Windows.Forms.DockStyle.Fill;
            checkpointList.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            checkpointList.Location = new System.Drawing.Point(114, 3);
            checkpointList.Name = "checkpointList";
            checkpointList.Size = new System.Drawing.Size(658, 23);
            checkpointList.TabIndex = 1;
            // 
            // resumeCheckpoint
            // 
            resumeCheckpoint.AutoSize = true;
            resumeCheckpoint.Enabled = false;
            resumeCheckpoint.Location = new System.Drawing.Point(778, 3);
            resumeCheckpoint.Name = "resumeCheckpoint";
            resumeCheckpoint.Size = new System.Drawing.Size(154, 25);
            resumeCheckpoint.TabIndex = 2;
            resumeCheckpoint.Text = "Resume saved checkpoint";
            // 
            // replayCheckpoint
            // 
            replayCheckpoint.AutoSize = true;
            replayCheckpoint.Enabled = false;
            replayCheckpoint.Location = new System.Drawing.Point(938, 3);
            replayCheckpoint.Name = "replayCheckpoint";
            replayCheckpoint.Size = new System.Drawing.Size(128, 25);
            replayCheckpoint.TabIndex = 3;
            replayCheckpoint.Text = "Replay to checkpoint";
            // 
            // runActions
            // 
            runActions.Anchor = System.Windows.Forms.AnchorStyles.Right;
            runActions.AutoSize = true;
            recoveryLayout.SetColumnSpan(runActions, 2);
            runActions.Controls.Add(continueSession);
            runActions.Controls.Add(recoverSession);
            runActions.Location = new System.Drawing.Point(889, 508);
            runActions.Name = "runActions";
            runActions.Size = new System.Drawing.Size(183, 31);
            runActions.TabIndex = 9;
            runActions.WrapContents = false;
            // 
            // continueSession
            // 
            continueSession.AutoSize = true;
            continueSession.Enabled = false;
            continueSession.Location = new System.Drawing.Point(3, 3);
            continueSession.Name = "continueSession";
            continueSession.Size = new System.Drawing.Size(96, 25);
            continueSession.TabIndex = 0;
            continueSession.Text = "Exact Continue";
            // 
            // recoverSession
            // 
            recoverSession.Anchor = System.Windows.Forms.AnchorStyles.Right;
            recoverSession.AutoSize = true;
            recoverSession.Enabled = false;
            recoverSession.Location = new System.Drawing.Point(105, 3);
            recoverSession.Name = "recoverSession";
            recoverSession.Size = new System.Drawing.Size(75, 25);
            recoverSession.TabIndex = 1;
            recoverSession.Text = "Recover";
            // 
            // ResumeForm
            // 
            AcceptButton = buttonResume;
            AutoScaleDimensions = new System.Drawing.SizeF(7F, 15F);
            AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            ClientSize = new System.Drawing.Size(1099, 586);
            Controls.Add(resumeTabs);
            Controls.Add(multiplayerSavesPanel);
            Font = new System.Drawing.Font("Segoe UI", 9F);
            Icon = (System.Drawing.Icon)resources.GetObject("$this.Icon");
            Margin = new System.Windows.Forms.Padding(4);
            MinimizeBox = false;
            Name = "ResumeForm";
            StartPosition = System.Windows.Forms.FormStartPosition.CenterParent;
            Text = "Saved Games";
            FormClosing += ResumeForm_FormClosing;
            Shown += ResumeForm_Shown;
            ((System.ComponentModel.ISupportInitialize)gridSaves).EndInit();
            ((System.ComponentModel.ISupportInitialize)saveBindingSource).EndInit();
            replayOptions.ResumeLayout(false);
            groupBoxInvalid.ResumeLayout(false);
            tableLayoutPanel.ResumeLayout(false);
            tableLayoutPanel.PerformLayout();
            ((System.ComponentModel.ISupportInitialize)numericReplayPauseBeforeEnd).EndInit();
            panelSaves.ResumeLayout(false);
            panelScreenshot.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)pictureBoxScreenshot).EndInit();
            resumeTabs.ResumeLayout(false);
            savesTab.ResumeLayout(false);
            savesTab.PerformLayout();
            recoveryTab.ResumeLayout(false);
            recoveryLayout.ResumeLayout(false);
            recoveryLayout.PerformLayout();
            checkpointPanel.ResumeLayout(false);
            checkpointPanel.PerformLayout();
            runActions.ResumeLayout(false);
            runActions.PerformLayout();
            ResumeLayout(false);
        }

        #endregion

        private System.Windows.Forms.DataGridView gridSaves;
        private System.Windows.Forms.Button buttonResume;
        private System.Windows.Forms.Button buttonDelete;
        private System.Windows.Forms.Button buttonUndelete;
        private System.Windows.Forms.Label labelInvalidSaves;
        private System.Windows.Forms.Button buttonDeleteInvalid;
        private System.Windows.Forms.ToolTip toolTip;
        private System.Windows.Forms.ContextMenuStrip replayOptions;
        private System.Windows.Forms.ToolStripMenuItem useManualReplay;
        private System.Windows.Forms.BindingSource saveBindingSource;
        private System.Windows.Forms.GroupBox groupBoxInvalid;
        private System.Windows.Forms.TableLayoutPanel tableLayoutPanel;
        private System.Windows.Forms.Button buttonImportExportSaves;
        private System.Windows.Forms.PictureBox pictureBoxScreenshot;
        private System.Windows.Forms.NumericUpDown numericReplayPauseBeforeEnd;
        private System.Windows.Forms.Button buttonReplayFromPreviousSave;
        private System.Windows.Forms.Button buttonReplayFromStart;
        private System.Windows.Forms.Label label1;
        private System.Windows.Forms.OpenFileDialog openFileDialog1;
        private System.Windows.Forms.Panel panelSaves;
        private System.Windows.Forms.Panel panelScreenshot;
        private System.Windows.Forms.CheckBox checkBoxReplayPauseBeforeEnd;
        private System.Windows.Forms.DataGridViewTextBoxColumn realTimeDataGridViewTextBoxColumn;
        private System.Windows.Forms.DataGridViewTextBoxColumn pathNameDataGridViewTextBoxColumn;
        private System.Windows.Forms.DataGridViewTextBoxColumn gameTimeDataGridViewTextBoxColumn;
        private System.Windows.Forms.DataGridViewTextBoxColumn currentTileDataGridViewTextBoxColumn;
        private System.Windows.Forms.DataGridViewCheckBoxColumn validDataGridViewCheckBoxColumn;
        private System.Windows.Forms.Panel multiplayerSavesPanel;
        private System.Windows.Forms.TabControl resumeTabs;
        private System.Windows.Forms.TabPage savesTab;
        private System.Windows.Forms.TabPage recoveryTab;
        private System.Windows.Forms.Label manualSavesUnavailable;
        private System.Windows.Forms.TableLayoutPanel recoveryLayout;
        private System.Windows.Forms.Label recoveryProfile;
        private System.Windows.Forms.Label recoveryFolderLabel;
        private System.Windows.Forms.TextBox recoveryFolderFilter;
        private System.Windows.Forms.Label recoveryRouteLabel;
        private System.Windows.Forms.TextBox recoveryRouteFilter;
        private System.Windows.Forms.Label recoveryScenarioLabel;
        private System.Windows.Forms.TextBox recoveryScenarioFilter;
        private System.Windows.Forms.Label recoveryStatus;
        private System.Windows.Forms.ListView recoverySessions;
        private System.Windows.Forms.ColumnHeader recoveryFolderColumn;
        private System.Windows.Forms.ColumnHeader recoveryRouteColumn;
        private System.Windows.Forms.ColumnHeader recoveryModeColumn;
        private System.Windows.Forms.ColumnHeader recoveryPathColumn;
        private System.Windows.Forms.ColumnHeader recoveryConsistColumn;
        private System.Windows.Forms.ColumnHeader recoveryRecordedColumn;
        private System.Windows.Forms.ColumnHeader recoverySourceColumn;
        private System.Windows.Forms.Label recoveryDetails;
        private System.Windows.Forms.TableLayoutPanel checkpointPanel;
        private System.Windows.Forms.Label checkpointLabel;
        private System.Windows.Forms.ComboBox checkpointList;
        private System.Windows.Forms.Button resumeCheckpoint;
        private System.Windows.Forms.Button replayCheckpoint;
        private System.Windows.Forms.FlowLayoutPanel runActions;
        private System.Windows.Forms.Button continueSession;
        private System.Windows.Forms.Button recoverSession;
        private System.Windows.Forms.DataGridViewCheckBoxColumn DebriefEvaluation;
    }
}
