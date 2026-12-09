using LumivaraMultiClient.Controls;
using LumivaraMultiClient.Models;
using LumivaraMultiClient.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LumivaraMultiClient.Forms
{
    public partial class MainForm : Form
    {
        // =========================================================
        // STATE
        // =========================================================
        private readonly Dictionary<string, GameTabControl> runningClients = new Dictionary<string, GameTabControl>();
        private readonly Dictionary<string, Panel> clientItems = new Dictionary<string, Panel>();
        private readonly Dictionary<string, Label> clientStatusLabels = new Dictionary<string, Label>();
        private readonly Dictionary<string, AccountProfile> profiles = new Dictionary<string, AccountProfile>();

        private List<string> _pendingActiveProfiles = new List<string>();
        private System.Threading.CancellationTokenSource startAllCts;
        private string selectedProfileId = null;
        private string maximizedProfileId = null;

        private readonly string Url = "https://play.nightcamp.app/";
        private readonly string urlWiki = "https://play.nightcamp.app/wiki/index.html";
        private readonly string urlChangelog = "https://play.nightcamp.app/wiki/index.html#news";
        private readonly string urlBuildTest = "https://wikimer.pages.dev/";

        private const int MaxClientsInCombo = 100;
        private const int ItemsPerPage = 12;
        private const int parallelBatchSize = 5;
        private const int delayBetweenBatches = 3000;

        private int currentPage = 1;
        private int maxClients = 4;
        private bool isGlobalMute = false;
        private bool isLoadingClientCount = false;
        private bool isLoadingDiagnosticLog = false;
        private bool isHiddenToTray = false;
        private bool isClosingConfirmed = false;
        private bool isLoadingDatabaseLog = false;
        private TrayManager _trayManager;

        // =========================================================
        // CONSTRUCTOR
        // =========================================================
        public MainForm()
        {
            try
            {
                InitializeComponent();
                InitializeMainUI();
                InitializeTrayIcon();

                CreateClientList();
                LoadConfigFromFile();
                LoadSavedInstances();

                Resize += (s, e) => { UpdateAllClientsActiveState(); RelayoutClientGrid(); };
            }
            catch (Exception ex)
            {
                MessageBox.Show("เกิดข้อผิดพลาดตอนเริ่มโปรแกรม:\n\n" + ex.Message + "\n\n" + ex.StackTrace,
                    "Startup Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Application.Exit();
            }
        }

        // =========================================================
        // DASHBOARD LAYOUT
        // =========================================================
        private void RelayoutClientGrid()
        {
            if (gridLayout == null || dashboardScrollPanel == null) return;

            gridLayout.SuspendLayout();
            foreach (Control c in gridLayout.Controls) c.Parent = null;
            gridLayout.Controls.Clear();
            gridLayout.ColumnStyles.Clear();
            gridLayout.RowStyles.Clear();

            var activeClients = runningClients.ToList();
            int count = activeClients.Count;

            if (count == 0)
            {
                Label lblEmpty = new Label { Text = "ไม่มี Client ที่เปิดอยู่\n\nดับเบิลคลิกที่รายชื่อด้านซ้ายเพื่อเปิด", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 14f), ForeColor = Color.Gray };
                gridLayout.ColumnCount = 1; gridLayout.RowCount = 1;
                gridLayout.Controls.Add(lblEmpty, 0, 0);
                gridLayout.ResumeLayout();
                return;
            }

            if (!string.IsNullOrEmpty(maximizedProfileId) && runningClients.ContainsKey(maximizedProfileId))
            {
                gridLayout.ColumnCount = 1; gridLayout.RowCount = 1;
                gridLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
                gridLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

                var gc = runningClients[maximizedProfileId];
                gridLayout.Controls.Add(gc, 0, 0);
                gc.Dock = DockStyle.Fill; gc.Margin = new Padding(0);
                gc.BackColor = Color.Orange; gc.Padding = new Padding(1);
                gridLayout.ResumeLayout();
                return;
            }

            int cols = 1, rows = 1;
            if (count == 1) { cols = 1; rows = 1; }
            else if (count == 2) { cols = 2; rows = 1; }
            else if (count <= 4) { cols = 2; rows = 2; }
            else if (count <= 6) { cols = 3; rows = 2; }
            else if (count <= 9) { cols = 3; rows = 3; }
            else if (count <= 12) { cols = 4; rows = 3; }
            else { cols = (int)Math.Ceiling(Math.Sqrt(count)); rows = (int)Math.Ceiling((double)count / cols); }

            gridLayout.ColumnCount = cols; gridLayout.RowCount = rows;
            for (int i = 0; i < cols; i++) gridLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / cols));
            for (int i = 0; i < rows; i++) gridLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / rows));

            int index = 0;
            foreach (var kv in activeClients)
            {
                GameTabControl gc = kv.Value;
                if (gc == null || gc.IsDisposed) continue;

                int r = index / cols, c = index % cols;
                gridLayout.Controls.Add(gc, c, r);

                gc.Dock = DockStyle.Fill;
                gc.Margin = new Padding(0);
                gc.BackColor = (kv.Key == selectedProfileId) ? Color.Orange : Color.Black;
                gc.Padding = (kv.Key == selectedProfileId) ? new Padding(1) : new Padding(0);

                gc.MouseDown -= Gc_MouseDown;
                gc.MouseDown += Gc_MouseDown;
                index++;
            }
            gridLayout.ResumeLayout();
        }

        private void Gc_MouseDown(object sender, MouseEventArgs e)
        {
            GameTabControl gc = sender as GameTabControl;
            if (gc == null) return;
            var pair = runningClients.FirstOrDefault(p => p.Value == gc);
            if (!string.IsNullOrEmpty(pair.Key)) SelectClient(pair.Key);
        }

        // =========================================================
        // CLIENT MANAGEMENT
        // =========================================================
        private void SelectClient(string profileId)
        {
            if (!profiles.ContainsKey(profileId)) return;
            selectedProfileId = profileId;

            foreach (var pair in clientItems)
                pair.Value.BackColor = (pair.Key == profileId) ? Color.FromArgb(70, 70, 70) : Color.FromArgb(45, 45, 45);

            lblSelectedClient.Text = profiles[profileId].Title;
            if (lbURlnow != null) lbURlnow.Text = "URL: " + (profiles[profileId].TargetUrl ?? Url);

            RelayoutClientGrid();
            UpdateAllClientsActiveState();
        }

        private void StartClientInstance(string profileId)
        {
            if (!profiles.ContainsKey(profileId)) return;
            if (runningClients.ContainsKey(profileId)) { SelectClient(profileId); return; }

            AccountProfile profile = profiles[profileId];
            try
            {
                GameTabControl gameControl = new GameTabControl(profile);
                gameControl.Dock = DockStyle.Fill;

                gameControl.CloseRequested += (id) => { if (InvokeRequired) Invoke(new Action(() => StopClientInstance(id))); else StopClientInstance(id); };
                gameControl.UrlChanged += (id, newUrl) =>
                {
                    if (id == selectedProfileId && lbURlnow != null)
                    {
                        if (this.InvokeRequired) this.Invoke(new Action(() => lbURlnow.Text = "URL: " + newUrl));
                        else lbURlnow.Text = "URL: " + newUrl;
                    }
                };
                gameControl.ToggleMaximizeRequested += (id) => { if (InvokeRequired) Invoke(new Action(() => ToggleClientMaximize(id))); else ToggleClientMaximize(id); };

                runningClients.Add(profileId, gameControl);

                gameControl.IsMuted = isGlobalMute;

                UpdateMuteUI();
                UpdateClientStatus(profileId, true);
                SelectClient(profileId);
                UpdateAppTitle();
                SaveConfig();
            }
            catch (Exception ex) { MessageBox.Show("ไม่สามารถเปิด " + profile.Title + " ได้\n\n" + ex.Message, "Start Client Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private void StopClientInstance(string profileId)
        {
            if (!runningClients.ContainsKey(profileId)) return;
            GameTabControl gameControl = runningClients[profileId];

            if (gameControl.Parent != null) gameControl.Parent.Controls.Remove(gameControl);
            try { gameControl.Dispose(); } catch { }

            runningClients.Remove(profileId);
            UpdateClientStatus(profileId, false);

            if (selectedProfileId == profileId) { selectedProfileId = null; lblSelectedClient.Text = "ยังไม่ได้เลือก Client"; }
            if (maximizedProfileId == profileId) maximizedProfileId = null;

            RelayoutClientGrid();
            UpdateAllClientsActiveState();
            UpdateAppTitle();
            SaveConfig();
        }

        private async void StartAllClients()
        {
            if (startAllCts != null && !startAllCts.IsCancellationRequested)
            {
                MessageBox.Show("กำลังเปิด Client อยู่ กรุณารอสักครู่...", "แจ้งเตือน", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            startAllCts = new System.Threading.CancellationTokenSource();
            var token = startAllCts.Token;

            List<string> profilesToStart = new List<string>();
            for (int i = 1; i <= maxClients; i++)
            {
                string profileId = "Online_Web_Browser" + i;
                if (!runningClients.ContainsKey(profileId)) profilesToStart.Add(profileId);
            }

            if (profilesToStart.Count == 0)
            {
                MessageBox.Show("Client ทั้งหมดถูกเปิดอยู่แล้ว", "แจ้งเตือน", MessageBoxButtons.OK, MessageBoxIcon.Information);
                startAllCts.Dispose(); startAllCts = null;
                return;
            }

            int totalToStart = profilesToStart.Count;
            int startedCount = 0;

            try
            {
                for (int i = 0; i < profilesToStart.Count; i += parallelBatchSize)
                {
                    if (token.IsCancellationRequested) break;

                    var batch = profilesToStart.Skip(i).Take(parallelBatchSize).ToList();
                    int batchNumber = (i / parallelBatchSize) + 1;
                    int totalBatches = (int)Math.Ceiling((double)profilesToStart.Count / parallelBatchSize);

                    this.Text = $"Running: {runningClients.Count} | กำลังเริ่ม Batch {batchNumber}/{totalBatches}...";

                    List<Task> batchTasks = new List<Task>();
                    foreach (string profileId in batch)
                    {
                        if (token.IsCancellationRequested) break;
                        StartClientInstance(profileId);
                        startedCount++;

                        if (runningClients.TryGetValue(profileId, out var gc) && gc.NavigationTcs != null)
                            batchTasks.Add(WaitForClientReadyAsync(gc, token, $"[จอ {startedCount}/{totalToStart}]"));
                    }

                    if (batchTasks.Count > 0)
                    {
                        this.Text = $"Running: {runningClients.Count} | กำลังรอโหลด Batch {batchNumber}/{totalBatches}...";
                        await Task.WhenAll(batchTasks);
                    }

                    this.Text = $"Running: {runningClients.Count} | Batch {batchNumber}/{totalBatches} โหลดเสร็จแล้ว!";

                    if (i + parallelBatchSize < profilesToStart.Count && !token.IsCancellationRequested)
                    {
                        this.Text = $"Running: {runningClients.Count} | พักเครื่อง {delayBetweenBatches / 1000} วินาที...";
                        await Task.Delay(delayBetweenBatches, token);
                    }
                }

                this.Text = $"Running: {runningClients.Count} | เปิดครบทั้งหมดแล้ว!";
            }
            catch (TaskCanceledException) { this.Text = $"Running: {runningClients.Count} | ยกเลิกการเปิด"; }
            finally
            {
                UpdateAppTitle();
                if (startAllCts != null) { startAllCts.Dispose(); startAllCts = null; }
            }
        }

        private async Task WaitForClientReadyAsync(GameTabControl gc, System.Threading.CancellationToken token, string prefix = "")
        {
            try
            {
                if (gc.NavigationTcs != null)
                {
                    var timeout1 = Task.Delay(20000, token);
                    await Task.WhenAny(gc.NavigationTcs.Task, timeout1);
                }

                int waitLoop = 0;
                int minWaitBeforePass = 8;

                while (waitLoop < 60)
                {
                    if (token.IsCancellationRequested) break;
                    if (gc.IsPageFullyLoaded && waitLoop >= minWaitBeforePass) break;

                    await Task.Delay(1000, token);
                    waitLoop++;

                    if (gc.InvokeRequired)
                        gc.BeginInvoke(new Action(() => lblRunningCount.Text = $"Running: {runningClients.Count} | {prefix} รอโหลด... {waitLoop}s"));
                }
            }
            catch (TaskCanceledException) { }
        }

        private void StopAllClients()
        {
            if (startAllCts != null && !startAllCts.IsCancellationRequested) startAllCts.Cancel();
            if (runningClients.Count == 0) return;

            DialogResult r = MessageBox.Show($"ต้องการปิด Client ทั้งหมด {runningClients.Count} จอใช่หรือไม่?", "ยืนยันการปิดทั้งหมด", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) return;

            var keys = new List<string>(runningClients.Keys);
            foreach (string key in keys) StopClientInstance(key);
        }

        private void ToggleMuteAll()
        {
            isGlobalMute = !isGlobalMute;
            foreach (var gc in runningClients.Values)
                if (gc != null && !gc.IsDisposed) gc.IsMuted = isGlobalMute;

            UpdateMuteUI();
            SaveConfig();
        }

        private void UpdateMuteUI()
        {
            if (btnMuteAll == null) return;
            btnMuteAll.Text = isGlobalMute ? "🔇 เปิดเสียงคืน" : "🔊 ปิดเสียงทั้งหมด";
            btnMuteAll.BackColor = isGlobalMute ? Color.Orange : Color.FromArgb(70, 70, 70);

        }

        private void ToggleClientMaximize(string profileId)
        {
            maximizedProfileId = (maximizedProfileId == profileId) ? null : profileId;
            RelayoutClientGrid();
        }

        // =========================================================
        // SIDEBAR & STATUS
        // =========================================================
        private void CreateClientList()
        {
            for (int i = 1; i <= 100; i++)
            {
                string profileId = "Online_Web_Browser" + i;
                if (!profiles.ContainsKey(profileId))
                    profiles[profileId] = new AccountProfile { ProfileId = profileId, Title = "Client " + i, TargetUrl = Url };
            }
            RebuildClientList();
        }

        private void RebuildClientList()
        {
            if (clientListPanel == null) return;
            string oldSelectedProfileId = selectedProfileId;
            clientListPanel.SuspendLayout();
            try
            {
                clientListPanel.Controls.Clear(); clientItems.Clear(); clientStatusLabels.Clear();
                for (int i = 1; i <= maxClients; i++)
                {
                    string profileId = "Online_Web_Browser" + i;
                    if (!profiles.ContainsKey(profileId))
                        profiles[profileId] = new AccountProfile { ProfileId = profileId, Title = "Client " + i, TargetUrl = Url };
                    CreateClientItem(profiles[profileId]);
                }
            }
            finally { clientListPanel.ResumeLayout(); }

            foreach (var pair in runningClients)
                if (clientStatusLabels.ContainsKey(pair.Key)) UpdateClientStatus(pair.Key, true);

            if (!string.IsNullOrEmpty(oldSelectedProfileId))
            {
                if (clientItems.ContainsKey(oldSelectedProfileId)) SelectClient(oldSelectedProfileId);
                else { selectedProfileId = null; lblSelectedClient.Text = "ยังไม่ได้เลือก Client"; }
            }
        }

        private void CreateClientItem(AccountProfile profile)
        {
            Panel item = new Panel { Width = 190, Height = 36, Margin = new Padding(0, 0, 0, 2), BackColor = Color.FromArgb(45, 45, 45), Cursor = Cursors.Hand, Tag = profile.ProfileId };
            Label status = new Label { Text = "●", AutoSize = true, Location = new Point(8, 8), Font = new Font("Segoe UI Symbol", 10f), ForeColor = Color.Red, Cursor = Cursors.Hand, Tag = item };
            Label title = new Label { Text = profile.Title, AutoSize = false, Width = 150, Height = 16, Location = new Point(25, 3), Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), ForeColor = Color.White, Cursor = Cursors.Hand, Tag = item, AutoEllipsis = true };
            Label state = new Label { Text = "Stopped", AutoSize = true, Location = new Point(25, 19), Font = new Font("Segoe UI", 7.5f), ForeColor = Color.Silver, Cursor = Cursors.Hand, Tag = item };

            item.Controls.AddRange(new Control[] { status, title, state });
            clientItems[profile.ProfileId] = item;
            clientStatusLabels[profile.ProfileId] = status;

            item.Click += ClientItem_Click; item.DoubleClick += ClientItem_DoubleClick; item.MouseUp += ClientItem_MouseUp;
            status.Click += ClientChild_Click; title.Click += ClientChild_Click; state.Click += ClientChild_Click;
            status.DoubleClick += ClientChild_DoubleClick; title.DoubleClick += ClientChild_DoubleClick; state.DoubleClick += ClientChild_DoubleClick;
            status.MouseUp += ClientChild_MouseUp; title.MouseUp += ClientChild_MouseUp; state.MouseUp += ClientChild_MouseUp;

            clientListPanel.Controls.Add(item);
        }

        private void ClientItem_Click(object sender, EventArgs e) { Panel item = sender as Panel; if (item != null) SelectClientFromPanel(item); }
        private void ClientItem_DoubleClick(object sender, EventArgs e) { Panel item = sender as Panel; if (item != null) StartClientFromPanel(item); }
        private void ClientItem_MouseUp(object sender, MouseEventArgs e) { if (e.Button != MouseButtons.Right) return; Panel item = sender as Panel; if (item == null) return; SelectClientFromPanel(item); ShowClientContextMenu(item, e.Location); }
        private void ClientChild_Click(object sender, EventArgs e) { Panel item = GetClientItemFromControl(sender as Control); if (item != null) SelectClientFromPanel(item); }
        private void ClientChild_DoubleClick(object sender, EventArgs e) { Panel item = GetClientItemFromControl(sender as Control); if (item != null) StartClientFromPanel(item); }
        private void ClientChild_MouseUp(object sender, MouseEventArgs e) { if (e.Button != MouseButtons.Right) return; Control control = sender as Control; Panel item = GetClientItemFromControl(control); if (item == null) return; SelectClientFromPanel(item); ShowClientContextMenu(control, e.Location); }

        private Panel GetClientItemFromControl(Control control)
        {
            if (control == null) return null;
            Panel item = control.Tag as Panel;
            return item ?? (control.Parent as Panel);
        }

        private void SelectClientFromPanel(Panel item)
        {
            string profileId = item != null ? item.Tag as string : null;
            if (!string.IsNullOrEmpty(profileId)) SelectClient(profileId);
        }

        private void StartClientFromPanel(Panel item)
        {
            string profileId = item != null ? item.Tag as string : null;
            if (string.IsNullOrEmpty(profileId)) return;
            if (runningClients.ContainsKey(profileId)) { SelectClient(profileId); return; }
            StartClientInstance(profileId);
        }

        private void UpdateClientStatus(string profileId, bool active)
        {
            if (!clientStatusLabels.ContainsKey(profileId)) return;
            clientStatusLabels[profileId].ForeColor = active ? Color.LimeGreen : Color.Red;
            if (!clientItems.ContainsKey(profileId)) return;
            Panel item = clientItems[profileId];
            if (item.Controls.Count >= 3 && item.Controls[2] is Label state)
                state.Text = active ? "Running" : "Stopped";
        }

        private void UpdateAllClientsActiveState()
        {
            bool isAppActive = !isHiddenToTray && WindowState != FormWindowState.Minimized;
            foreach (var pair in runningClients) pair.Value.SetActive(isAppActive);
        }

        private void UpdateAppTitle()
        {
            int count = runningClients.Count;
            Text = $"Online Web Browser ({count} Client(s) Running)";
            if (lblRunningCount != null) lblRunningCount.Text = "Running: " + count;
        }

        private void RefreshClientItemUI(AccountProfile profile)
        {
            if (profile == null || !clientItems.ContainsKey(profile.ProfileId)) return;
            Panel item = clientItems[profile.ProfileId];
            if (item.Controls.Count >= 2 && item.Controls[1] is Label titleLabel) titleLabel.Text = profile.Title;
        }

        // =========================================================
        // CONFIG HELPERS
        // =========================================================
        private void SaveConfig()
        {
            if (chkDiagnosticLog == null || chkNetworkLog == null || chkDatabaseLog == null) return;

            ConfigManager.Save(
                        maxClients,
                        chkDiagnosticLog.Checked,
                        chkNetworkLog.Checked,
                        chkDatabaseLog.Checked,
                        isGlobalMute,
                        profiles,
                        runningClients,
                        Url);
        }
        private void ChkNetworkLog_CheckedChanged(object sender, EventArgs e)
        {

            if (isLoadingNetworkLog || chkNetworkLog == null) return;

            WebViewManager.NetworkLoggingEnabled = chkNetworkLog.Checked;
            SaveConfig();

            if (chkNetworkLog.Checked)
                WebViewManager.WriteDiagnosticLog("System", "Network logging ENABLED by user.");
        }
        private void InitializeClientCountSelector()
        {
            if (nummonitor == null) return;
            isLoadingClientCount = true;
            nummonitor.Items.Clear();
            for (int i = 1; i <= MaxClientsInCombo; i++) nummonitor.Items.Add(i.ToString());
            nummonitor.SelectedIndex = maxClients - 1;
            nummonitor.SelectedIndexChanged += Nummonitor_SelectedIndexChanged;
            isLoadingClientCount = false;
        }

        private void SetClientCountComboValue()
        {
            if (nummonitor == null) return;
            if (maxClients < 1) maxClients = 1;
            if (maxClients > MaxClientsInCombo) maxClients = MaxClientsInCombo;
            isLoadingClientCount = true;
            nummonitor.SelectedIndex = maxClients - 1;
            isLoadingClientCount = false;
        }

        private void Nummonitor_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (isLoadingClientCount || nummonitor == null || nummonitor.SelectedIndex < 0) return;
            int newCount = nummonitor.SelectedIndex + 1;
            if (runningClients.Count > newCount)
            {
                MessageBox.Show($"ตอนนี้มี Client กำลังเปิดอยู่ {runningClients.Count} จอ\n\nกรุณาปิด Client ที่เกินจำนวนก่อน", "ไม่สามารถลดจำนวน Client", MessageBoxButtons.OK, MessageBoxIcon.Information);
                SetClientCountComboValue(); return;
            }
            maxClients = newCount;
            RebuildClientList();
            SaveConfig();
        }

        private void ChkDiagnosticLog_CheckedChanged(object sender, EventArgs e)
        {
            if (isLoadingDiagnosticLog || chkDiagnosticLog == null) return;
            WebViewManager.DiagnosticLoggingEnabled = chkDiagnosticLog.Checked;
            SaveConfig();
            if (chkDiagnosticLog.Checked) WebViewManager.WriteDiagnosticLog("System", "Diagnostic logging ENABLED by user.");
        }

        // =========================================================
        // CONTEXT MENU & PROFILE EDITING
        // =========================================================
        private void ShowClientContextMenu(Control control, Point location)
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            var startItem = new ToolStripMenuItem("เปิด Client"); startItem.Click += (s, e) => { if (!string.IsNullOrEmpty(selectedProfileId)) StartClientInstance(selectedProfileId); };
            var stopItem = new ToolStripMenuItem("ปิด Client"); stopItem.Click += (s, e) => { if (!string.IsNullOrEmpty(selectedProfileId)) StopClientInstance(selectedProfileId); };
            var settingsItem = new ToolStripMenuItem("ตั้งค่า Client..."); settingsItem.Click += EditSelectedClient_Click;
            var deleteItem = new ToolStripMenuItem("ลบข้อมูลล็อกอินของจอนี้"); deleteItem.Click += DeleteSelectedClient_Click;

            menu.Items.AddRange(new ToolStripItem[] { startItem, stopItem, new ToolStripSeparator(), settingsItem, new ToolStripSeparator(), deleteItem });
            menu.Show(control, location);
        }

        private void EditSelectedClient_Click(object sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(selectedProfileId) || !profiles.ContainsKey(selectedProfileId)) return;
            AccountProfile profile = profiles[selectedProfileId];
            using (ClientSettingsForm dialog = new ClientSettingsForm(profile, Url))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                bool urlChanged = !string.Equals(profile.TargetUrl, dialog.ClientUrl, StringComparison.OrdinalIgnoreCase);
                bool titleChanged = !string.Equals(profile.Title, dialog.ClientTitle, StringComparison.Ordinal);
                if (!urlChanged && !titleChanged) return;

                profile.Title = dialog.ClientTitle; profile.TargetUrl = dialog.ClientUrl;
                RefreshClientItemUI(profile);
                if (selectedProfileId == profile.ProfileId) lblSelectedClient.Text = profile.Title;
                if (urlChanged && runningClients.ContainsKey(profile.ProfileId))
                    runningClients[profile.ProfileId].NavigateTo(profile.TargetUrl);
                SaveConfig();
            }
        }

        private void DeleteSelectedClient_Click(object sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(selectedProfileId) || !profiles.ContainsKey(selectedProfileId)) return;
            AccountProfile profile = profiles[selectedProfileId];

            DialogResult result = MessageBox.Show($"แน่ใจว่าต้องการลบข้อมูลล็อกอิน ชื่อ และ URL ของ {profile.Title} หรือไม่?", "ยืนยันการลบข้อมูล", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (result != DialogResult.Yes) return;

            StopClientInstance(profile.ProfileId);
            DeleteProfileDataFolder(profile.ProfileId);

            profile.Title = "Client " + GetClientNumber(profile.ProfileId);
            profile.TargetUrl = Url;
            RefreshClientItemUI(profile);

            if (selectedProfileId == profile.ProfileId)
            {
                lblSelectedClient.Text = profile.Title;
                if (lbURlnow != null) lbURlnow.Text = "URL: " + profile.TargetUrl;
            }
            SaveConfig();
        }

        private void DeleteProfileDataFolder(string profileId)
        {
            string profileFolder = WebViewManager.GetProfilePath(profileId);
            if (string.IsNullOrEmpty(profileFolder) || !Directory.Exists(profileFolder)) return;
            try { Directory.Delete(profileFolder, true); }
            catch { Task.Run(async delegate { await Task.Delay(2000); try { if (Directory.Exists(profileFolder)) Directory.Delete(profileFolder, true); } catch { } }); }
        }

        private static int GetClientNumber(string profileId)
        {
            if (string.IsNullOrEmpty(profileId)) return 0;
            const string prefix = "Online_Web_Browser";
            if (!profileId.StartsWith(prefix, StringComparison.Ordinal)) return 0;
            return int.TryParse(profileId.Substring(prefix.Length), out int n) ? n : 0;
        }

        // =========================================================
        // TRAY & FORM LIFECYCLE
        // =========================================================
        private void InitializeTrayIcon()
        {
            Icon appIcon = null;
            try
            {
                if (Properties.Resources.sync_24dp_E3E3E3_FILL0_wght400_GRAD0_opsz24 != null)
                    using (MemoryStream ms = new MemoryStream(Properties.Resources.sync_24dp_E3E3E3_FILL0_wght400_GRAD0_opsz24))
                        appIcon = new Icon(ms);
            }
            catch { appIcon = SystemIcons.Application; }
            if (appIcon == null) appIcon = SystemIcons.Application;
            Icon = appIcon;

            _trayManager = new TrayManager(appIcon, "Online Web Browser");
            _trayManager.ShowRequested += ShowFromSystemTray;
            _trayManager.ExitRequested += ExitApplication;
        }

        private void HideToSystemTray()
        {
            if (_trayManager == null) return;
            isHiddenToTray = true;
            _trayManager.Show();
            Hide();
            UpdateAllClientsActiveState();
        }

        private void ShowFromSystemTray()
        {
            if (_trayManager == null) return;
            isHiddenToTray = false;
            Show();
            WindowState = FormWindowState.Normal;
            BringToFront();
            Activate();
            _trayManager.Hide();
            UpdateAllClientsActiveState();
            RelayoutClientGrid();
        }

        private void CloseAllClients()
        {
            List<GameTabControl> clients = new List<GameTabControl>(runningClients.Values);
            runningClients.Clear();
            foreach (GameTabControl gameControl in clients)
            {
                try { if (gameControl.Parent != null) gameControl.Parent.Controls.Remove(gameControl); } catch { }
                try { gameControl.Dispose(); } catch { }
            }
        }

        private void ExitApplication()
        {
            isClosingConfirmed = true;
            SaveConfig();
            CloseAllClients();
            _trayManager?.Dispose();
            Application.Exit();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!isClosingConfirmed && e.CloseReason == CloseReason.UserClosing && runningClients.Count > 0)
            {
                DialogResult r = MessageBox.Show($"มี Client กำลังรันอยู่ {runningClients.Count} จอ\n\nต้องการปิดโปรแกรมทั้งหมดหรือไม่?", "ยืนยันปิดโปรแกรม", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) { e.Cancel = true; return; }
            }
            SaveConfig();
            CloseAllClients();
            _trayManager?.Dispose();
            base.OnFormClosing(e);
        }

        public void LinkStart(string url)
        {
            if (string.IsNullOrEmpty(url)) return;
            try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show("ไม่สามารถเปิดเบราว์เซอร์ได้: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private void LoadSavedInstances()
        {
            foreach (var pair in profiles) RefreshClientItemUI(pair.Value);
            RebuildClientList();

            var activeProfiles = _pendingActiveProfiles ?? new List<string>();
            if (activeProfiles.Count == 0) activeProfiles.Add("Online_Web_Browser1");

            foreach (string profileId in activeProfiles)
                StartClientInstance(profileId);

            SaveConfig();
        }
        private void ChkDatabaseLog_CheckedChanged(object sender, EventArgs e)
        {
            if (isLoadingDatabaseLog || chkDatabaseLog == null) return;
            WebViewManager.DatabaseLoggingEnabled = chkDatabaseLog.Checked;
            SaveConfig();
            if (chkDatabaseLog.Checked)
                WebViewManager.WriteDiagnosticLog("System", "Database logging ENABLED by user.");
        }
        private void LoadConfigFromFile()
        {
            ConfigManager.Load(profiles, out int savedMax, out bool savedLog, out bool savedNetLog,
                               out bool savedMute, out List<string> activeProfiles, out bool savedDbLog);

            maxClients = savedMax;
            isGlobalMute = savedMute;
            WebViewManager.DiagnosticLoggingEnabled = savedLog;
            WebViewManager.NetworkLoggingEnabled = savedNetLog;
            WebViewManager.DatabaseLoggingEnabled = savedDbLog;

            InitializeClientCountSelector();
            SetClientCountComboValue();

            isLoadingDiagnosticLog = true;
            if (chkDiagnosticLog != null) chkDiagnosticLog.Checked = savedLog;
            isLoadingDiagnosticLog = false;

            isLoadingNetworkLog = true;
            if (chkNetworkLog != null) chkNetworkLog.Checked = savedNetLog;
            isLoadingNetworkLog = false;

            isLoadingDatabaseLog = true;
            if (chkDatabaseLog != null) chkDatabaseLog.Checked = savedDbLog;
            isLoadingDatabaseLog = false;

            UpdateMuteUI();
            _pendingActiveProfiles = activeProfiles;
        }

        private async void ExportBuildToLab()
        {
            if (string.IsNullOrEmpty(selectedProfileId) || !runningClients.ContainsKey(selectedProfileId))
            {
                MessageBox.Show("กรุณาเลือก Client ที่กำลังเปิดอยู่ก่อนครับ", "ไม่ได้เลือก Client", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            GameTabControl gc = runningClients[selectedProfileId];
            if (gc == null || gc.WebView == null || gc.WebView.CoreWebView2 == null)
            {
                MessageBox.Show("Client นี้ยังโหลดไม่เสร็จ หรือไม่พร้อมใช้งาน", "ไม่พร้อม", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string script = await ScriptManager.LoadScriptAsync("ExportToLab.js");

            if (string.IsNullOrEmpty(script))
            {
                MessageBox.Show(
                    "ไม่พบไฟล์สคริปต์ ExportToLab.js\n\n" +
                    "กรุณาตรวจสอบ:\n" +
                    "1. มีไฟล์ Scripts/ExportToLab.js ในโฟลเดอร์โปรแกรม\n" +
                    "2. หรือเชื่อมต่ออินเทอร์เน็ตเพื่อให้โปรแกรมโหลดจาก GitHub",
                    "ไม่พบสคริปต์", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            try
            {
                _ = gc.WebView.ExecuteScriptAsync(script);
            }
            catch (Exception ex)
            {
                MessageBox.Show("เกิดข้อผิดพลาดในการรันสคริปต์: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        public async Task<List<System.Text.Json.JsonElement>> ScanMapsFromActiveClient()
        {
            if (string.IsNullOrEmpty(selectedProfileId) || !runningClients.ContainsKey(selectedProfileId))
                return new List<System.Text.Json.JsonElement>();

            var gc = runningClients[selectedProfileId];
            return await gc.ScanMapsAsync();
        }
        private void  FiledelteXml()
        { 
            string folderpath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory);
            string[] XmlFilepath = Directory.GetFiles(folderpath, "*.xml");
            foreach (var item in XmlFilepath)
            {
                File.Delete(item);
            }
        }
        private void MainForm_Load(object sender, EventArgs e)
        {
            FiledelteXml();

        }
    }
}