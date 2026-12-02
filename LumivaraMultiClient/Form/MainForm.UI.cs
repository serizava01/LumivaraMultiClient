using LumivaraMultiClient.Services;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace LumivaraMultiClient.Forms
{
    public partial class MainForm
    {
        // =========================================================
        // UI CONTROLS
        // =========================================================
        private Panel headerPanel, footerPanel, sidebarPanel, contentPanel, dashboardScrollPanel;
        private FlowLayoutPanel clientListPanel;
        private TableLayoutPanel gridLayout;

        private Label lblSelectedClient, lblRunningCount, lblPageInfo, lbURlnow;
        private Button btnMuteAll, btnSyncScripts, btnHideToTray, btnWiki, btnUpdates, btnGithub, btnBuildtest, btnPrevPage, btnNextPage, btnLabExport;
        private ComboBox nummonitor;
        private CheckBox chkDiagnosticLog;
        private CheckBox chkNetworkLog;
        private bool isLoadingNetworkLog = false;
        private CheckBox chkDatabaseLog;

        // =========================================================
        // COLOR PALETTE (Modern Dark)
        // =========================================================
        private readonly Color clrBg = Color.FromArgb(30, 30, 30);
        private readonly Color clrPanel = Color.FromArgb(45, 45, 48);
        private readonly Color clrHeader = Color.FromArgb(37, 37, 38);
        private readonly Color clrText = Color.FromArgb(240, 240, 240);
        private readonly Color clrAccent = Color.FromArgb(0, 122, 204);

        // =========================================================
        // UI INITIALIZATION
        // =========================================================
        private void InitializeMainUI()
        {
            Text = "Online Web Browser - Dashboard";
            Size = new Size(1400, 900);
            MinimumSize = new Size(900, 600);
            StartPosition = FormStartPosition.CenterScreen;
            WindowState = FormWindowState.Maximized;
            BackColor = clrBg;

            // --- HEADER ---
            headerPanel = new Panel { Dock = DockStyle.Top, Height = 45, BackColor = clrHeader, Padding = new Padding(10, 0, 10, 0) };
            lblSelectedClient = new Label { Text = "ยังไม่ได้เลือก Client", AutoSize = true, Location = new Point(10, 14), Font = new Font("Segoe UI", 10f, FontStyle.Bold), ForeColor = clrAccent };
            lblRunningCount = new Label { Text = "Running: 0", AutoSize = true, Location = new Point(190, 14), Font = new Font("Segoe UI", 9f), ForeColor = Color.Gray };
            nummonitor = new ComboBox { Location = new Point(280, 11), Width = 80, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = clrPanel, ForeColor = clrText };
            lbURlnow = new Label { Text = "URL: " + Url, AutoSize = true, Location = new Point(380, 14), Font = new Font("Segoe UI", 9f), ForeColor = Color.Gray };

            btnPrevPage = new Button { Text = "<", Width = 30, Height = 25, Anchor = AnchorStyles.Top | AnchorStyles.Right, Location = new Point(headerPanel.ClientSize.Width - 220, 10), FlatStyle = FlatStyle.Flat, ForeColor = clrText, BackColor = clrPanel, Cursor = Cursors.Hand };
            btnPrevPage.FlatAppearance.BorderSize = 0;
            btnPrevPage.Click += (s, e) => { if (currentPage > 1) { currentPage--; RelayoutClientGrid(); } };

            lblPageInfo = new Label { Text = "Page 1", Width = 60, Height = 25, TextAlign = ContentAlignment.MiddleCenter, Anchor = AnchorStyles.Top | AnchorStyles.Right, Location = new Point(headerPanel.ClientSize.Width - 190, 14), ForeColor = clrText };

            btnNextPage = new Button { Text = ">", Width = 30, Height = 25, Anchor = AnchorStyles.Top | AnchorStyles.Right, Location = new Point(headerPanel.ClientSize.Width - 130, 10), FlatStyle = FlatStyle.Flat, ForeColor = clrText, BackColor = clrPanel, Cursor = Cursors.Hand };
            btnNextPage.FlatAppearance.BorderSize = 0;
            btnNextPage.Click += (s, e) => { if (currentPage * ItemsPerPage < runningClients.Count) { currentPage++; RelayoutClientGrid(); } };

            headerPanel.Controls.AddRange(new Control[] { lblSelectedClient, lblRunningCount, nummonitor, lbURlnow, btnPrevPage, lblPageInfo, btnNextPage });

            // --- FOOTER ---
            footerPanel = new Panel { Dock = DockStyle.Bottom, Height = 50, BackColor = clrHeader, Padding = new Padding(10, 5, 10, 5) };

            Button btnStartAll = new Button { Text = "▶ เปิดทั้งหมด", Width = 120, Height = 32, Location = new Point(10, 9), BackColor = clrAccent, ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
            btnStartAll.FlatAppearance.BorderSize = 0;
            btnStartAll.Click += (s, e) => StartAllClients();

            Button btnStopAll = new Button { Text = "⏹ ปิดทั้งหมด", Width = 120, Height = 32, Location = new Point(140, 9), BackColor = Color.FromArgb(204, 51, 51), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
            btnStopAll.FlatAppearance.BorderSize = 0;
            btnStopAll.Click += (s, e) => StopAllClients();

            btnMuteAll = new Button { Text = "🔊 ปิดเสียงทั้งหมด", Width = 140, Height = 32, Location = new Point(270, 9), BackColor = Color.FromArgb(70, 70, 70), ForeColor = clrText, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
            btnMuteAll.FlatAppearance.BorderSize = 0;
            btnMuteAll.Click += (s, e) => ToggleMuteAll();

            chkDiagnosticLog = new CheckBox
            {Text = "เก็บ Log", AutoSize = false, Width = 90, Height = 32, Location = new Point(420, 9), TextAlign = ContentAlignment.MiddleRight, Checked = true, Font = new Font("Segoe UI", 9f), ForeColor = clrText, BackColor = Color.Transparent, Cursor = Cursors.Hand };
            chkDiagnosticLog.CheckedChanged += ChkDiagnosticLog_CheckedChanged;
            chkNetworkLog = new CheckBox
            { Text = "Log Network", AutoSize = false, Width = 110, Height = 32, Location = new Point(520, 9), TextAlign = ContentAlignment.MiddleRight, Checked = true, Font = new Font("Segoe UI", 9f), ForeColor = clrText, BackColor = Color.Transparent, Cursor = Cursors.Hand };
            chkNetworkLog.CheckedChanged += ChkNetworkLog_CheckedChanged;
            chkDatabaseLog = new CheckBox
            {
                Text = "Log DB",
                AutoSize = false,
                Width = 90,
                Height = 32,
                Location = new Point(640, 9),
                TextAlign = ContentAlignment.MiddleRight,
                Checked = true,
                Font = new Font("Segoe UI", 9f),
                ForeColor = clrText,
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand
            };
            chkDatabaseLog.CheckedChanged += ChkDatabaseLog_CheckedChanged;

            footerPanel.Controls.AddRange(new Control[] { btnStartAll, btnStopAll, btnMuteAll, chkDiagnosticLog, chkNetworkLog, chkDatabaseLog });

            // --- SIDEBAR ---
            sidebarPanel = new Panel { Dock = DockStyle.Left, Width = 220, BackColor = clrPanel };
            Label lblClients = new Label { Text = "CLIENTS", Dock = DockStyle.Top, Height = 45, Padding = new Padding(15, 15, 0, 0), Font = new Font("Segoe UI", 10f, FontStyle.Bold), ForeColor = Color.Gray, BackColor = clrPanel };
            clientListPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(5), BackColor = clrPanel };

            FlowLayoutPanel bottomButtonPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = clrPanel,
                Padding = new Padding(10),
                AutoScroll = true
            };

            btnHideToTray = CreateSidebarButton("ซ่อนไป Tray"); btnHideToTray.Click += delegate { HideToSystemTray(); };
            btnWiki = CreateSidebarButton("Wiki"); btnWiki.Click += delegate { LinkStart(urlWiki); };
            btnUpdates = CreateSidebarButton("Update"); btnUpdates.Click += delegate { LinkStart(urlChangelog); };
            btnGithub = CreateSidebarButton("GitHub"); btnGithub.Click += delegate { LinkStart("https://github.com/serizava01"); };
            btnBuildtest = CreateSidebarButton("BuildTest"); btnBuildtest.Click += delegate { LinkStart(urlBuildTest); };
            btnLabExport = CreateSidebarButton("ส่งบิลด์เข้า Lab"); btnLabExport.Click += delegate { ExportBuildToLab(); };
            btnSyncScripts = CreateSidebarButton("ซิงค์สคริปต์");

            btnSyncScripts.Click += async delegate
            {
                btnSyncScripts.Enabled = false;
                btnSyncScripts.Text = "กำลังซิงค์...";
                var result = await ScriptManager.SyncScriptsAsync();
                btnSyncScripts.Enabled = true;
                btnSyncScripts.Text = "ซิงค์สคริปต์";
                if (result.IsSuccess)
                {
                    MessageBox.Show($"ซิงค์เสร็จสิ้น!\n\nโหลดใหม่: {result.Downloaded}\nข้าม (มีอยู่แล้ว): {result.Skipped}\nล้มเหลว: {result.Failed}",
                        "สำเร็จ", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    MessageBox.Show("ซิงค์ล้มเหลว: " + result.Error, "ผิดพลาด", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };

            bottomButtonPanel.Controls.Add(btnHideToTray);
            bottomButtonPanel.Controls.Add(btnWiki);
            bottomButtonPanel.Controls.Add(btnUpdates);
            bottomButtonPanel.Controls.Add(btnBuildtest);
            bottomButtonPanel.Controls.Add(btnLabExport);
            bottomButtonPanel.Controls.Add(btnGithub);
            bottomButtonPanel.Controls.Add(btnSyncScripts);

            sidebarPanel.Controls.AddRange(new Control[] { clientListPanel, bottomButtonPanel, lblClients });

            // --- DASHBOARD ---
            contentPanel = new Panel { Dock = DockStyle.Fill, BackColor = clrBg, Padding = new Padding(5) };
            dashboardScrollPanel = new Panel { Dock = DockStyle.Fill, AutoScroll = false, BackColor = clrBg };
            contentPanel.Controls.Add(dashboardScrollPanel);

            gridLayout = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = false, ColumnCount = 0, RowCount = 0, BackColor = clrBg, Padding = new Padding(0) };
            dashboardScrollPanel.Controls.Add(gridLayout);
            dashboardScrollPanel.Resize += (s, e) => RelayoutClientGrid();

            Controls.Add(contentPanel);
            Controls.Add(sidebarPanel);
            Controls.Add(footerPanel);
            Controls.Add(headerPanel);

            Resize += (s, e) => RelayoutClientGrid();
        }

        private Button CreateSidebarButton(string text)
        {
            Button button = new Button
            {
                Text = text,
                Width = 200,
                Height = 35,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.White,
                BackColor = Color.FromArgb(55, 55, 55),
                Cursor = Cursors.Hand,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(10, 0, 0, 0),
                Font = new Font("Segoe UI", 9f),
                Margin = new Padding(0, 0, 0, 5)
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = clrAccent;
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(0, 90, 158);
            return button;
        }
    }
}