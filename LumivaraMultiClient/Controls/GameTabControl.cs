using LumivaraMultiClient.Forms;
using LumivaraMultiClient.Models;
using LumivaraMultiClient.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LumivaraMultiClient.Controls
{
    public class GameTabControl : UserControl
    {
        // =========================================================
        // Public Properties & Events
        // =========================================================
        public WebView2 WebView { get; private set; }
        public AccountProfile Profile { get; private set; }
        public TaskCompletionSource<bool> NavigationTcs { get; private set; }
        public bool IsPageFullyLoaded { get; private set; } = false;

        public event Action<string> ToggleMaximizeRequested;
        public event Action<string> CloseRequested;
        public event Action<string, string> UrlChanged;

        public bool AutoRefreshEnabled
        {
            get { return chkAutoRefresh != null && chkAutoRefresh.Checked; }
            set { if (chkAutoRefresh != null) chkAutoRefresh.Checked = value; }
        }

        public bool QoLEnabled
        {
            get { return chkQoL != null && chkQoL.Checked; }
            set { if (chkQoL != null) chkQoL.Checked = value; }
        }

        private bool _isMuted = false;
        public bool IsMuted
        {
            get { return _isMuted; }
            set { _isMuted = value; ApplyMuteToWebView(); }
        }

        // =========================================================
        // Private Fields
        // =========================================================
        private Panel topBar;
        private FlowLayoutPanel qolBar;
        private Button btnMute;
        private Button btnRefresh;
        private Button btnMarket;
        private Button btnLoot;
        private LootHistoryForm lootDialog;
        private Button btnCardLook;
        private CheckBox chkAutoRefresh;
        private CheckBox chkQoL;
        private CheckBox chkComand;
        private Label lblTitle;
        private Label lblQoLHint;
        private Button btnAutoFarm;
        private bool isAutoFarmRunning = false;
        private bool IsCommandRunning = false;
        private AutoFarmSettingsForm autoFarmDialog;
        private Label lblStats;

        // =========================================================
        // ข้อมูลเฉพาะของแต่ละจอ: Data\WebViewData\<profileId>\Helper\
        //   maps_cache.json        รายชื่อแมพที่สแกน (เลเวล/EXP/สถานะวาร์ปต่างกันตามตัวละคร)
        //   autofarm_settings.json ค่าตั้งของหน้าต่าง Auto Farm
        //   Scripts\<ชื่อ>.js       สคริปต์เฉพาะจอ (ถ้ามี จะถูกใช้แทนไฟล์กลางใน Scripts ของจอนี้)
        // =========================================================
        public string HelperDataPath
        {
            get
            {
                string id = Profile != null && !string.IsNullOrWhiteSpace(Profile.ProfileId) ? Profile.ProfileId : "default";
                return Path.Combine(WebViewManager.GetProfilePath(id), "Helper");
            }
        }

        // ไฟล์กลางเดิม (ข้างไฟล์ .exe) ใช้เป็นค่าตั้งต้นครั้งแรกของจอที่ยังไม่มีไฟล์ของตัวเอง
        private static readonly string LegacyMapCachePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "maps_cache.json");
        private string MapCachePath { get { return Path.Combine(HelperDataPath, "maps_cache.json"); } }
        private List<JsonElement> mapCache = new List<JsonElement>();
        private bool mapCacheLoaded;

        public IReadOnlyList<JsonElement> CachedMaps
        {
            get
            {
                if (!mapCacheLoaded)
                {
                    mapCacheLoaded = true;
                    try
                    {
                        string path = File.Exists(MapCachePath) ? MapCachePath : LegacyMapCachePath;
                        if (File.Exists(path))
                        {
                            using (var doc = JsonDocument.Parse(File.ReadAllText(path)))
                            {
                                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                                {
                                    var list = new List<JsonElement>();
                                    foreach (var item in doc.RootElement.EnumerateArray())
                                        list.Add(item.Clone());
                                    if (list.Count > 0) mapCache = list;
                                }
                            }
                        }
                    }
                    catch { }
                }
                return mapCache;
            }
        }

        private void SaveMapCache(List<JsonElement> maps)
        {
            if (maps == null || maps.Count == 0) return;
            mapCache = maps;
            mapCacheLoaded = true;
            try
            {
                Directory.CreateDirectory(HelperDataPath);
                File.WriteAllText(MapCachePath, "[" + string.Join(",", maps.Select(m => m.GetRawText())) + "]");
            }
            catch { }
        }

        // สคริปต์เฉพาะจอ: Helper\Scripts\<ชื่อไฟล์เดียวกับใน Scripts> ถ้ามีจะใช้ตัวนี้แทนไฟล์กลาง
        private string ResolveScriptPath(string scriptName, out bool customScript)
        {
            customScript = false;
            try
            {
                string custom = Path.Combine(HelperDataPath, "Scripts", scriptName);
                if (File.Exists(custom))
                {
                    customScript = true;
                    return custom;
                }
            }
            catch { }
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Scripts", scriptName);
        }

        private bool isInitializing;
        private bool isDisposed;
        private bool isRefreshing;
        private bool isCollectingDiagnostic;
        private bool isActive = true;

        private int consecutiveLowFpsCount = 0;
        private const int LowFpsThreshold = 10;
        private const int MaxConsecutiveLowFpsChecks = 3;
        private const double MaxHeapUsageRatio = 0.85;

        private readonly Stopwatch refreshTimer = new Stopwatch();
        private readonly Dictionary<ulong, Stopwatch> navigationTimers = new Dictionary<ulong, Stopwatch>();
        private TaskCompletionSource<List<JsonElement>> pendingScanMapsTcs;
        private Timer refreshProgressTimer;
        private Timer diagnosticTimer;
        private Timer refreshTimeoutTimer;

        private DateTime lastProcessSampleTime = DateTime.MinValue;
        private TimeSpan lastWebViewCpuTime = TimeSpan.Zero;

        private const int RefreshProgressIntervalMilliseconds = 15000;
        private const int DiagnosticIntervalMilliseconds = 30000;
        private const int RefreshTimeoutMilliseconds = 180000;

        // กันหน้าเกมรู้ว่าเสียโฟกัส (เช่น ตอนหน้าต่างตั้งค่า Auto Farm เปิดอยู่) เพื่อไม่ให้เกมหยุด/ชะลอ
        private const string KeepFocusScript = @"
            (function () {
                if (window.__lumiKeepFocus) return;
                window.__lumiKeepFocus = true;
                var stop = function (e) {
                    if (e.target === window || e.target === document) e.stopImmediatePropagation();
                };
                window.addEventListener('blur', stop, true);
                document.addEventListener('blur', stop, true);
                try { document.hasFocus = function () { return true; }; } catch (err) {}
            })();";

        private static readonly string[] QoLScripts = { "card-inspect.js", "market-search.js", "travel.js", "auto-farm.js" };

        // =========================================================
        // Constructor
        // =========================================================
        public GameTabControl(AccountProfile profile)
        {
            if (profile == null) throw new ArgumentNullException("profile");
            Profile = profile;
            InitializeComponents();
            _ = InitGameAsync();
        }

        // =========================================================
        // Public Methods
        // =========================================================
        public void SetActive(bool active)
        {
            if (isDisposed) return;
            isActive = active;
            consecutiveLowFpsCount = 0;
            try
            {
                if (WebView != null && WebView.CoreWebView2 != null)
                {
                    if (active) WebViewManager.SetMemoryNormal(WebView);
                    else WebViewManager.SetMemoryLow(WebView);
                }
                if (diagnosticTimer != null) { if (active) diagnosticTimer.Start(); else diagnosticTimer.Stop(); }
            }
            catch { }
        }

        public void NavigateTo(string url)
        {
            if (isDisposed || string.IsNullOrWhiteSpace(url)) return;
            Profile.TargetUrl = url;

            if (WebView != null && WebView.CoreWebView2 != null)
            {
                try
                {
                    Uri uri;
                    if (Uri.TryCreate(url, UriKind.Absolute, out uri))
                        WebView.Source = uri;
                }
                catch { }
            }
        }

        // =========================================================
        // UI Initialization
        // =========================================================
        private void InitializeComponents()
        {
            Dock = DockStyle.Fill;
            BackColor = Color.FromArgb(30, 30, 30);

            // --- Top bar ---
            topBar = new Panel { Dock = DockStyle.Top, Height = 32, BackColor = Color.FromArgb(50, 50, 50), Padding = new Padding(5, 0, 5, 0) };

            lblTitle = new Label
            {
                Text = Profile.Title,
                Dock = DockStyle.Left,
                Width = 150,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = Color.White,
                AutoEllipsis = true
            };
            btnAutoFarm = CreateQoLButton("Helper", "เริ่ม/หยุด Helper");
            btnAutoFarm.Click += async (s, e) => await ShowAutoFarmDialogAsync();

            btnRefresh = CreateTopBarButton("⟳", "รีเฟรช");
            btnRefresh.Click += BtnRefresh_Click;

            btnMute = CreateTopBarButton("🔊", "ปิดเสียง");
            btnMute.Click += BtnMute_Click;

            chkAutoRefresh = new CheckBox
            {
                Text = "Auto",
                Width = 50,
                Height = 24,
                Dock = DockStyle.Right,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.LightGreen,
                Cursor = Cursors.Hand
            };
            chkAutoRefresh.CheckedChanged += (s, e) => { consecutiveLowFpsCount = 0; };

            chkQoL = new CheckBox
            {
                Text = "QoL",
                Width = 50,
                Height = 24,
                Dock = DockStyle.Right,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.Orange,
                Cursor = Cursors.Hand,
                Checked = true
            };
            chkQoL.CheckedChanged += async (s, e) =>
            {
                if (chkQoL.Checked && WebView != null && WebView.CoreWebView2 != null)
                    await InjectQoLScriptsAsync();
            };

            chkComand = new CheckBox
            {
                Text = "Dev",
                Width = 50,
                Height = 24,
                Dock = DockStyle.Right,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.LightGray,
                Cursor = Cursors.Hand
            };
            chkComand.CheckedChanged += (s, e) =>
            {
                if (chkComand.Checked)
                {
                    CoreWebView2 core = WebView?.CoreWebView2;
                    if (core != null)
                    {
                        core.OpenDevToolsWindow();
                        chkComand.Checked = false;
                    }
                }

            };
            Button btnMaximize = CreateTopBarButton("⛶", "ขยายหน้าจอ");
            btnMaximize.Click += (s, e) => { ToggleMaximizeRequested?.Invoke(Profile.ProfileId); };

            Button btnClose = CreateTopBarButton("✕", "ปิด");
            btnClose.Click += (s, e) => { CloseRequested?.Invoke(Profile.ProfileId); };

            topBar.Controls.Add(lblTitle);
            topBar.Controls.Add(btnClose);
            topBar.Controls.Add(btnMaximize);
            topBar.Controls.Add(btnRefresh);
            topBar.Controls.Add(btnMute);
            topBar.Controls.Add(chkAutoRefresh);
            topBar.Controls.Add(chkQoL);
            topBar.Controls.Add(chkComand);

            // --- QoL Toolbar ---
            qolBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 38,
                BackColor = Color.FromArgb(35, 35, 38),
                Padding = new Padding(5, 3, 5, 3),
                WrapContents = false,
                AutoScroll = true
            };

            btnMarket = CreateQoLButton("🛒 ตลาดกลาง", "เปิดตลาดกลาง (Market Search)");
            btnMarket.Click += async (s, e) => await InvokeQoLActionAsync("market");
            btnMarket.Enabled = false;

            btnLoot = CreateQoLButton("🎴 การ์ด/รูน", "ดูการ์ดและรูนที่เก็บได้ระหว่างฟาร์ม");
            btnLoot.Click += async (s, e) => await ShowLootHistoryAsync();

            btnCardLook = CreateQoLButton("💡 วิธีใช้ QoL", "Ctrl+Click ไอเทมเพื่อดูราคา");
            btnCardLook.Click += (s, e) =>
            {
                MessageBox.Show(
                    "QoL Commands ที่ใช้ได้:\n\n" +
                    "🛒 ตลาดกลาง — เปิดหน้าค้นหาสินค้าในตลาด\n" +
                    "🌾 Helper — ตั้งค่าและเริ่มฟาร์มอัตโนมัติ\n" +
                    "🎴 การ์ด/รูน — ดูของที่เก็บได้ระหว่างฟาร์ม\n\n" +
                    "💡 Ctrl + Click ไอเทมในกระเป๋า → ดูรายละเอียด + ราคาตลาด\n" +
                    "💡 กด Esc → ปิดแผงที่เปิดอยู่",
                    "QoL Commands",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            };

            lblQoLHint = new Label
            {
                Text = "กำลังรอเช็คสคริป.....",
                AutoSize = true,
                Margin = new Padding(10, 8, 0, 0),
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.Gray
            };

            qolBar.Controls.Add(btnMarket);
            qolBar.Controls.Add(btnAutoFarm);
            qolBar.Controls.Add(btnLoot);
            qolBar.Controls.Add(btnCardLook);
            qolBar.Controls.Add(lblQoLHint);

            lblStats = new Label
            {
                Text = "",
                AutoSize = true,
                Margin = new Padding(14, 8, 0, 0),
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = Color.Gainsboro
            };
            qolBar.Controls.Add(lblStats);

            WebView = new WebView2 { Dock = DockStyle.Fill };
            Controls.Add(WebView);
            Controls.Add(qolBar);
            Controls.Add(topBar);

            refreshTimeoutTimer = new Timer { Interval = RefreshTimeoutMilliseconds };
            refreshTimeoutTimer.Tick += RefreshTimeoutTimer_Tick;
            refreshProgressTimer = new Timer { Interval = RefreshProgressIntervalMilliseconds };
            refreshProgressTimer.Tick += RefreshProgressTimer_Tick;
            diagnosticTimer = new Timer { Interval = DiagnosticIntervalMilliseconds };
            diagnosticTimer.Tick += DiagnosticTimer_Tick;
        }

        private Button CreateTopBarButton(string text, string tooltip)
        {
            var btn = new Button
            {
                Text = text,
                Width = 30,
                Height = 24,
                Dock = DockStyle.Right,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 0;
            var tip = new ToolTip();
            tip.SetToolTip(btn, tooltip);
            return btn;
        }

        private Button CreateQoLButton(string text, string tooltip)
        {
            var btn = new Button
            {
                Text = text,
                Width = 120,
                Height = 28,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.White,
                BackColor = Color.FromArgb(55, 55, 58),
                Cursor = Cursors.Hand,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold)
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(0, 122, 204);
            var tip = new ToolTip();
            tip.SetToolTip(btn, tooltip);
            return btn;
        }

        // =========================================================
        // QoL Actions
        // =========================================================
        private async Task InvokeQoLActionAsync(string action)
        {
            if (isDisposed || WebView == null || WebView.CoreWebView2 == null) return;

            try
            {
                string currentUrl = WebView.CoreWebView2.Source ?? "";
                if (!currentUrl.StartsWith("https://play.nightcamp.app"))
                {
                    MessageBox.Show("กรุณาเข้าเกม Night Camp ก่อนใช้ QoL Commands", "ไม่ใช่หน้าเกม", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                string js = $"window.NCMapMarketLite && NCMapMarketLite.{action}()";
                await WebView.ExecuteScriptAsync(js);
            }
            catch (Exception ex)
            {
                WriteRefreshLog("QoL action error: " + ex.Message);
            }
        }

        // =========================================================
        // WebView Initialization
        // =========================================================
        private async Task InitGameAsync()
        {
            if (isDisposed || WebView == null || isInitializing) return;
            isInitializing = true;
            try
            {
                await WebViewManager.InitializeInstanceAsync(WebView, Profile);

                if (isDisposed || WebView == null || WebView.CoreWebView2 == null) return;

                CoreWebView2 core = WebView.CoreWebView2;


                core.NavigationStarting -= WebView_NavigationStarting; core.NavigationStarting += WebView_NavigationStarting;
                core.NavigationCompleted -= WebView_NavigationCompleted; core.NavigationCompleted += WebView_NavigationCompleted;
                core.ProcessFailed -= WebView_ProcessFailed; core.ProcessFailed += WebView_ProcessFailed;
                core.SourceChanged -= Core_SourceChanged; core.SourceChanged += Core_SourceChanged;
                core.WebMessageReceived += (s, e) =>
                {
                    try
                    {
                        string message = e.TryGetWebMessageAsString();
                        if (string.IsNullOrEmpty(message)) return;

                        using (var doc = JsonDocument.Parse(message))
                        {
                            var root = doc.RootElement;
                            if (root.TryGetProperty("type", out var type))
                            {
                                string typeStr = type.GetString();

                                if (typeStr == "AUTO_FARM_STATUS")
                                {
                                    var status = root.GetProperty("status");
                                    bool running = status.GetProperty("running").GetBoolean();
                                    string action = status.GetProperty("currentAction").GetString();
                                    int retry = status.GetProperty("retryCount").GetInt32();

                                    BeginInvoke(new Action(() =>
                                    {
                                        lblQoLHint.Text = $"🌾 {action} (retry {retry}/3)";
                                        lblQoLHint.ForeColor = running ? Color.LightGreen : Color.Orange;

                                        if (!running && isAutoFarmRunning)
                                        {
                                            isAutoFarmRunning = false;
                                            btnAutoFarm.Text = "🌾 Helper";
                                            btnAutoFarm.BackColor = Color.FromArgb(55, 55, 58);
                                        }
                                    }));
                                }
                                else if (typeStr == "AUTO_FARM_STATS")
                                {
                                    var st = root.GetProperty("stats");
                                    int? hpNow = ReadIntOrNull(st, "hpNow");
                                    int? hpMax = ReadIntOrNull(st, "hpMax");
                                    int? hpPct = ReadIntOrNull(st, "hpPct");
                                    bool sitting = st.TryGetProperty("sitting", out var h4) && h4.ValueKind == JsonValueKind.True;
                                    int? wNow = ReadIntOrNull(st, "weightNow");
                                    int? wMax = ReadIntOrNull(st, "weightMax");
                                    int? wPct = ReadIntOrNull(st, "weightPct");
                                    int? dur = ReadIntOrNull(st, "weaponDurability");
                                    int? durMin = ReadIntOrNull(st, "durMin");
                                    string durLabel = st.TryGetProperty("durLabel", out var dl) && dl.ValueKind == JsonValueKind.String ? dl.GetString() : "";

                                    BeginInvoke(new Action(() =>
                                    {
                                        if (isDisposed || lblStats == null) return;
                                        string hp = hpNow.HasValue && hpMax.HasValue
                                            ? $"❤ HP {hpNow:N0}/{hpMax:N0} ({hpPct}%)" + (sitting ? " 🪑พัก" : "")
                                            : "❤ HP --";
                                        string w = wNow.HasValue && wMax.HasValue
                                            ? $"⚖ น้ำหนัก {wNow:N0}/{wMax:N0} ({wPct}%)"
                                            : "⚖ น้ำหนัก --";
                                        // ความทนทานทุกชิ้น เช่น "อาวุธ 17% · เสื้อ 98% · กางเกง 98%" (ถ้าเกมยังไม่ส่งข้อมูล แสดงเฉพาะอาวุธที่เกมเตือน)
                                        string d = !string.IsNullOrEmpty(durLabel)
                                            ? "🔧 ทน " + durLabel
                                            : (dur.HasValue ? $"🔧 อาวุธ ทน {dur}%" : "🔧 ทน --");
                                        int? durLowest = durMin ?? dur;
                                        lblStats.Text = hp + "   " + w + "   " + d;
                                        lblStats.ForeColor = (hpPct ?? 100) <= 30 || (wPct ?? 0) >= 90 ? Color.OrangeRed
                                            : (durLowest.HasValue && durLowest.Value <= 20) ? Color.Orange : Color.Gainsboro;
                                    }));
                                }
                                else if (typeStr == "AUTO_FARM_LOG")
                                {
                                    string msg = root.GetProperty("message").GetString();
                                    WriteRefreshLog("AutoFarm: " + msg);
                                }
                                else if (typeStr == "AUTO_FARM_MAPS")
                                {
                                    var list = new List<JsonElement>();
                                    if (root.TryGetProperty("maps", out var mapsEl) && mapsEl.ValueKind == JsonValueKind.Array)
                                    {
                                        foreach (var item in mapsEl.EnumerateArray())
                                            list.Add(item.Clone());
                                    }

                                    string scanError = root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.String
                                        ? errEl.GetString() : null;

                                    var tcs = pendingScanMapsTcs;
                                    if (tcs != null && !tcs.Task.IsCompleted)
                                    {
                                        if (!string.IsNullOrEmpty(scanError))
                                            tcs.TrySetException(new InvalidOperationException(scanError));
                                        else
                                            tcs.TrySetResult(list);
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                };
                NavigationTcs = new TaskCompletionSource<bool>();

                await core.AddScriptToExecuteOnDocumentCreatedAsync(KeepFocusScript);

                await core.AddScriptToExecuteOnDocumentCreatedAsync(@"
                    (function () {
                        if (window.__lumiDiagInstalled) return;
                        window.__lumiDiagInstalled = true;
                        var frames = 0; var lastMeasure = performance.now(); var currentFps = 0; var enabled = true; var rafRunning = false;
                        function countFrame(now) {
                            rafRunning = false;
                            if (!enabled) { window.__lumiDiagFps = 0; return; }
                            frames++;
                            var elapsed = now - lastMeasure;
                            if (elapsed >= 1000) { currentFps = Math.round(frames * 1000 / elapsed); frames = 0; lastMeasure = now; }
                            window.__lumiDiagFps = currentFps; rafRunning = true; requestAnimationFrame(countFrame);
                        }
                        window.__lumiDiagSetEnabled = function (value) {
                            enabled = !!value;
                            if (!enabled) { currentFps = 0; window.__lumiDiagFps = 0; return; }
                            if (!rafRunning) { frames = 0; lastMeasure = performance.now(); rafRunning = true; requestAnimationFrame(countFrame); }
                        };
                        window.__lumiDiagRead = function () {
                            var heapUsed = null, heapLimit = null;
                            try { if (performance.memory) { heapUsed = performance.memory.usedJSHeapSize; heapLimit = performance.memory.jsHeapSizeLimit; }} catch (e) {}
                            return { fps: window.__lumiDiagFps || 0, fpsSource: 'requestAnimationFrame estimate', visibilityState: document.visibilityState, readyState: document.readyState, domNodes: document.getElementsByTagName('*').length, resourceCount: performance.getEntriesByType('resource').length, jsHeapUsed: heapUsed, jsHeapLimit: heapLimit };
                        };
                        rafRunning = true; requestAnimationFrame(countFrame);
                    })();");

                if (diagnosticTimer != null && isActive) diagnosticTimer.Start();

                if (!string.IsNullOrWhiteSpace(Profile.TargetUrl))
                    WebView.Source = new Uri(Profile.TargetUrl);

                ApplyMuteToWebView();
                WriteRefreshLog($"InitGame completed: _isMuted={_isMuted}, CoreReady={WebView?.CoreWebView2 != null}");
            }
            catch (Exception ex)
            {
                if (!isDisposed) MessageBox.Show("ไม่สามารถเปิด Client ได้\n\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { isInitializing = false; }
        }

        // =========================================================
        // QoL Script Injection
        // =========================================================
        private async Task InjectQoLScriptsAsync(bool forceAll = false)
        {
            if (isDisposed || WebView == null || WebView.CoreWebView2 == null) return;
            if (!forceAll && !QoLEnabled) return;

            try
            {
                bool isReady = await WaitForGameReadyAsync(maxWaitMs: 15000);
                if (!isReady)
                {
                    WriteRefreshLog("QoL inject: game not ready (timeout)");
                    return;
                }

                foreach (string scriptName in QoLScripts)
                {
                    string scriptPath = ResolveScriptPath(scriptName, out bool customScript);
                    if (!File.Exists(scriptPath))
                    {
                        WriteRefreshLog($"QoL inject: '{scriptName}' not found");
                        continue;
                    }

                    string script = File.ReadAllText(scriptPath);
                    string flagName = $"window.__qol_{scriptName.Replace(".js", "").Replace("-", "_")}_installed";

                    if (scriptName == "auto-farm.js")
                    {
                        string hasAutoFarm = await WebView.ExecuteScriptAsync("typeof window.AutoFarm !== 'undefined'");
                        if (hasAutoFarm == "true") continue;
                    }
                    else
                    {
                        string alreadyInstalled = await WebView.ExecuteScriptAsync($"typeof {flagName} !== 'undefined'");
                        if (alreadyInstalled == "true") continue;
                    }

                    await WebView.ExecuteScriptAsync(script);
                    await WebView.ExecuteScriptAsync($"{flagName} = true;");
                    WriteRefreshLog($"QoL inject: '{scriptName}' injected" + (customScript ? " (สคริปต์เฉพาะจอ)" : ""));
                }

                if (!isDisposed)
                {
                    btnMarket.Enabled = true;
                    lblQoLHint.Text = "✅ QoL พร้อมใช้งาน · Ctrl+Click ไอเทมเพื่อดูราคา";
                    lblQoLHint.ForeColor = Color.LightGreen;
                }
            }
            catch (Exception ex)
            {
                WriteRefreshLog("QoL inject error: " + ex.Message);
            }
        }

        private async Task<bool> WaitForGameReadyAsync(int maxWaitMs)
        {
            int elapsed = 0;
            const int step = 500;

            while (elapsed < maxWaitMs)
            {
                try
                {
                    string check = await WebView.ExecuteScriptAsync(
                        "(document.querySelector('button.mbtn[data-panel=\"bigmap\"]') || document.querySelector('.cframe') || (typeof window.NC !== 'undefined' && window.NC.game)) ? 'ready' : 'waiting'");
                    if (check == "\"ready\"" || check == "ready")
                        return true;
                }
                catch { }
                await Task.Delay(step);
                elapsed += step;
            }
            return false;
        }

        // =========================================================
        // Navigation Events
        // =========================================================
        private void Core_SourceChanged(object sender, CoreWebView2SourceChangedEventArgs e)
        {
            if (isDisposed) return;
            try
            {
                string newUrl = WebView.Source != null ? WebView.Source.ToString() : "";
                UrlChanged?.Invoke(Profile.ProfileId, newUrl);
            }
            catch { }
        }

        private void WebView_NavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (!isDisposed)
            {
                navigationTimers[e.NavigationId] = Stopwatch.StartNew();
                btnMarket.Enabled = false;
            }
        }

        private async void WebView_NavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (isDisposed) return;

            if (NavigationTcs != null && !NavigationTcs.Task.IsCompleted)
                NavigationTcs.TrySetResult(true);

            IsPageFullyLoaded = false;
            _ = MonitorPageLoadCompletionAsync();

            Stopwatch navTimer;
            if (navigationTimers.TryGetValue(e.NavigationId, out navTimer)) navigationTimers.Remove(e.NavigationId);

            ApplyMuteToWebView();

            await InjectQoLScriptsAsync();

            if (!isRefreshing) return;
            FinishRefresh();
        }

        private async Task MonitorPageLoadCompletionAsync()
        {
            if (isDisposed || WebView == null || WebView.CoreWebView2 == null) return;

            try
            {
                string checkScript = @"
            (function() {
                var res = performance.getEntriesByType('resource');
                var lastRes = res.length > 0 ? res[res.length - 1] : null;
                return JSON.stringify({
                    ready: document.readyState === 'complete',
                    resources: res.length,
                    domNodes: document.getElementsByTagName('*').length,
                    lastResourceTime: lastRes ? lastRes.responseEnd : 0,
                    now: performance.now()
                });
            })();";

                int stableCount = 0;
                int lastResourceCount = -1;
                int lastDomNodes = -1;
                int totalWaitSeconds = 0;
                const int MaxWaitSeconds = 60;

                while (!isDisposed && totalWaitSeconds < MaxWaitSeconds)
                {
                    await Task.Delay(1000);
                    totalWaitSeconds++;

                    if (isDisposed || WebView == null || WebView.IsDisposed || WebView.CoreWebView2 == null) return;

                    string result = await WebView.ExecuteScriptAsync(checkScript);

                    if (!string.IsNullOrEmpty(result) && result != "null")
                    {
                        try
                        {
                            int resCount = ExtractIntFromJson(result, "resources");
                            int domCount = ExtractIntFromJson(result, "domNodes");
                            double resTime = ExtractDoubleFromJson(result, "lastResourceTime");
                            double nowTime = ExtractDoubleFromJson(result, "now");

                            bool resourceStable = (resCount == lastResourceCount);
                            bool domStable = (domCount == lastDomNodes);
                            bool noRecentRequest = (nowTime - resTime) > 2000;

                            if (resourceStable && domStable && noRecentRequest)
                            {
                                stableCount++;
                                if (stableCount >= 5)
                                {
                                    IsPageFullyLoaded = true;
                                    WriteRefreshLog("Page fully loaded and stable.");
                                    return;
                                }
                            }
                            else { stableCount = 0; }

                            lastResourceCount = resCount;
                            lastDomNodes = domCount;
                        }
                        catch { }
                    }
                }
            }
            catch { }
            finally { IsPageFullyLoaded = true; }
        }

        private int ExtractIntFromJson(string json, string key)
        {
            try
            {
                Match m = Regex.Match(json, "\"" + key + "\":(\\d+)");
                if (m.Success && int.TryParse(m.Groups[1].Value, out int val)) return val;
            }
            catch { }
            return -1;
        }

        private double ExtractDoubleFromJson(string json, string key)
        {
            try
            {
                Match m = Regex.Match(json, "\"" + key + "\":([\\d\\.]+)");
                if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double val))
                    return val;
            }
            catch { }
            return 0;
        }

        private void WriteRefreshLog(string message)
        {
            WebViewManager.WriteDiagnosticLog(Profile.ProfileId, message);
        }

        // =========================================================
        // Refresh Logic
        // =========================================================
        private void BtnRefresh_Click(object sender, EventArgs e) { TriggerRefresh("Manual button click"); }

        private void TriggerRefresh(string reason)
        {
            if (isDisposed || WebView == null || WebView.CoreWebView2 == null || isRefreshing) return;
            try
            {
                isRefreshing = true;
                consecutiveLowFpsCount = 0;
                refreshTimer.Reset();
                refreshTimer.Start();
                btnRefresh.Enabled = false;
                btnRefresh.Text = "...";
                refreshTimeoutTimer.Stop();
                refreshTimeoutTimer.Start();
                refreshProgressTimer.Stop();
                refreshProgressTimer.Start();
                WebView.CoreWebView2.Reload();
            }
            catch { FinishRefresh(); }
        }

        private void RefreshProgressTimer_Tick(object sender, EventArgs e) { }

        private void RefreshTimeoutTimer_Tick(object sender, EventArgs e)
        {
            if (isDisposed || !isRefreshing) return;
            FinishRefresh();
        }

        private void FinishRefresh()
        {
            if (refreshTimeoutTimer != null) refreshTimeoutTimer.Stop();
            if (refreshProgressTimer != null) refreshProgressTimer.Stop();
            if (refreshTimer.IsRunning) refreshTimer.Stop();
            isRefreshing = false;
            if (!isDisposed && btnRefresh != null && !btnRefresh.IsDisposed) { btnRefresh.Enabled = true; btnRefresh.Text = "⟳"; }
        }

        // =========================================================
        // Mute
        // =========================================================
        private void ApplyMuteToWebView()
        {
            if (WebView != null && WebView.CoreWebView2 != null)
            {
                try
                {
                    WebView.CoreWebView2.IsMuted = _isMuted;
                    UpdateMuteButton();
                    WriteRefreshLog($"ApplyMute: _isMuted={_isMuted}, CoreReady=true");
                }
                catch (Exception ex)
                {
                    WriteRefreshLog($"ApplyMute failed: {ex.Message}");
                }
            }
            else
            {
                WriteRefreshLog($"ApplyMute: skipped (WebView={WebView != null}, Core={WebView?.CoreWebView2 != null})");
            }
        }

        private void BtnMute_Click(object sender, EventArgs e)
        {
            if (isDisposed) return;
            IsMuted = !IsMuted;
        }

        private void UpdateMuteButton()
        {
            if (btnMute == null) return;
            try { btnMute.Text = _isMuted ? "🔇" : "🔊"; } catch { }
        }

        // =========================================================
        // Diagnostics
        // =========================================================
        private async void DiagnosticTimer_Tick(object sender, EventArgs e)
        {
            if (isDisposed || isCollectingDiagnostic || WebView == null || WebView.IsDisposed || WebView.CoreWebView2 == null) return;
            isCollectingDiagnostic = true;
            try
            {
                string stats = await WebView.ExecuteScriptAsync("window.__lumiDiagRead ? window.__lumiDiagRead() : null;");
                if (isDisposed) return;
                if (AutoRefreshEnabled && !isRefreshing && !string.IsNullOrEmpty(stats) && stats != "null") EvaluateAutoRefreshCondition(stats);
            }
            catch { }
            finally { isCollectingDiagnostic = false; }
        }

        private void EvaluateAutoRefreshCondition(string statsJson)
        {
            try
            {
                Match fpsMatch = Regex.Match(statsJson, "\"fps\":(\\d+)");
                Match heapUsedMatch = Regex.Match(statsJson, "\"jsHeapUsed\":(\\d+)");
                Match heapLimitMatch = Regex.Match(statsJson, "\"jsHeapLimit\":(\\d+)");

                if (fpsMatch.Success && int.TryParse(fpsMatch.Groups[1].Value, out int fps))
                {
                    if (fps > 0 && fps < LowFpsThreshold)
                    {
                        consecutiveLowFpsCount++;
                        if (consecutiveLowFpsCount >= MaxConsecutiveLowFpsChecks) TriggerRefresh("Auto-refresh (low FPS)");
                    }
                    else if (fps >= LowFpsThreshold) consecutiveLowFpsCount = 0;
                }
                if (heapUsedMatch.Success && heapLimitMatch.Success && long.TryParse(heapUsedMatch.Groups[1].Value, out long heapUsed) && long.TryParse(heapLimitMatch.Groups[1].Value, out long heapLimit) && heapLimit > 0)
                {
                    if ((double)heapUsed / heapLimit >= MaxHeapUsageRatio) TriggerRefresh("Auto-refresh (high heap)");
                }
            }
            catch { }
        }

        private async void WebView_ProcessFailed(object sender, CoreWebView2ProcessFailedEventArgs e)
        {
            if (isDisposed) return;
            if (!AutoRefreshEnabled) { if (!isDisposed && btnRefresh != null && !btnRefresh.IsDisposed) btnRefresh.Text = "!"; return; }
            await Task.Delay(2000);
            if (!isDisposed && WebView != null && WebView.CoreWebView2 != null)
                try { TriggerRefresh("ProcessFailed auto-recovery"); } catch { }
        }

        // =========================================================
        // Dispose
        // =========================================================
        protected override void Dispose(bool disposing)
        {
            if (isDisposed) { base.Dispose(disposing); return; }
            isDisposed = true;

            if (disposing)
            {
                try { if (refreshTimeoutTimer != null) { refreshTimeoutTimer.Stop(); refreshTimeoutTimer.Tick -= RefreshTimeoutTimer_Tick; refreshTimeoutTimer.Dispose(); refreshTimeoutTimer = null; } } catch { }
                try { refreshTimer.Stop(); } catch { }
                try { if (refreshProgressTimer != null) { refreshProgressTimer.Stop(); refreshProgressTimer.Tick -= RefreshProgressTimer_Tick; refreshProgressTimer.Dispose(); refreshProgressTimer = null; } } catch { }
                try { if (diagnosticTimer != null) { diagnosticTimer.Stop(); diagnosticTimer.Tick -= DiagnosticTimer_Tick; diagnosticTimer.Dispose(); diagnosticTimer = null; } } catch { }
                try { if (WebView != null) WebViewManager.SetMemoryLow(WebView); } catch { }
                try
                {
                    if (WebView != null)
                    {
                        if (WebView.CoreWebView2 != null)
                        {
                            WebView.CoreWebView2.NavigationStarting -= WebView_NavigationStarting;
                            WebView.CoreWebView2.NavigationCompleted -= WebView_NavigationCompleted;
                            WebView.CoreWebView2.ProcessFailed -= WebView_ProcessFailed;
                            WebView.CoreWebView2.SourceChanged -= Core_SourceChanged;
                        }
                        WebView.Dispose(); WebView = null;
                    }
                }
                catch { }
                try { if (btnMute != null) btnMute.Click -= BtnMute_Click; if (btnRefresh != null) btnRefresh.Click -= BtnRefresh_Click; } catch { }
            }
            base.Dispose(disposing);
        }

        // =========================================================
        // Auto Farm Integration
        // =========================================================
        // อ่านตัวเลขจาก JSON เป็น int แบบไม่โยน error (GetInt32 โยน FormatException ถ้าเป็นทศนิยมหรือใหญ่เกิน)
        private static int? ReadIntOrNull(JsonElement obj, string name)
        {
            if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) &&
                v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) &&
                !double.IsNaN(d) && !double.IsInfinity(d))
            {
                return (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, Math.Round(d)));
            }
            return null;
        }

        // อ่านประวัติการ์ด/รูนจากสคริปต์ในเกม · คืน null ถ้าสคริปต์ยังไม่พร้อม
        public async Task<List<JsonElement>> GetLootAsync()
        {
            if (isDisposed || WebView == null || WebView.CoreWebView2 == null) return null;

            string has = await WebView.ExecuteScriptAsync("typeof window.AutoFarm !== 'undefined' && typeof window.AutoFarm.getLoot === 'function'");
            if (has != "true") return null;

            string json = await WebView.ExecuteScriptAsync("window.AutoFarm.getLoot()");
            if (string.IsNullOrEmpty(json) || json == "null") return null;

            using (var doc = JsonDocument.Parse(json))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
                var list = new List<JsonElement>();
                foreach (var item in doc.RootElement.EnumerateArray())
                    list.Add(item.Clone());
                return list;
            }
        }

        public async Task<bool> ClearLootAsync()
        {
            if (isDisposed || WebView == null || WebView.CoreWebView2 == null) return false;
            string result = await WebView.ExecuteScriptAsync("window.AutoFarm && window.AutoFarm.clearLoot ? window.AutoFarm.clearLoot() : false");
            return result == "true";
        }

        private async Task ShowLootHistoryAsync()
        {
            if (lootDialog != null && !lootDialog.IsDisposed)
            {
                lootDialog.Activate();
                return;
            }

            try { await InjectQoLScriptsAsync(forceAll: true); }
            catch { }

            Form ownerForm = this.FindForm();
            lootDialog = new LootHistoryForm(GetLootAsync, ClearLootAsync);
            lootDialog.FormClosed += (s, e) => lootDialog = null;
            if (ownerForm != null)
                lootDialog.Owner = ownerForm;
            lootDialog.Show(ownerForm);
        }

        private async Task ShowAutoFarmDialogAsync()
        {
            if (isDisposed || WebView == null || WebView.CoreWebView2 == null) return;

            if (isAutoFarmRunning)
            {
                await WebView.ExecuteScriptAsync("window.AutoFarm && window.AutoFarm.stop()");
                isAutoFarmRunning = false;
                btnAutoFarm.Text = "🌾 Helper";
                btnAutoFarm.BackColor = Color.FromArgb(55, 55, 58);
                return;
            }

            await InjectQoLScriptsAsync(forceAll: true);

            // เปิดแบบ modeless (Show) แทน ShowDialog เพื่อไม่ให้หน้าต่างหลัก/WebView ของเกมถูกปิดการใช้งาน
            // ระหว่างที่หน้าต่างตั้งค่าเปิดอยู่ (ShowDialog จะ Disable หน้าต่างเจ้าของทั้งหน้าต่าง)
            if (autoFarmDialog != null && !autoFarmDialog.IsDisposed)
            {
                autoFarmDialog.Activate();
                return;
            }

            Form ownerForm = this.FindForm();
            var dialog = new AutoFarmSettingsForm(this);
            autoFarmDialog = dialog;
            if (ownerForm != null)
                dialog.Owner = ownerForm;

            var closed = new TaskCompletionSource<DialogResult>();
            dialog.FormClosed += (s, e) => closed.TrySetResult(dialog.DialogResult);
            dialog.Show(ownerForm);

            DialogResult result = await closed.Task;
            string selectedMap = dialog.SelectedMap;
            string selectedJson = dialog.SelectedEntryJson;
            int sellPct = dialog.SellAtWeightPct;
            int repairPct = dialog.RepairAtDurabilityPct;
            int lowHpPct = dialog.LowHpPct;
            int standUpPct = dialog.StandUpHpPct;
            autoFarmDialog = null;
            dialog.Dispose();

            if (result == DialogResult.OK && !isDisposed)
                await StartAutoFarmAsync(selectedMap, selectedJson, sellPct, repairPct, lowHpPct, standUpPct);
        }

        private async Task StartAutoFarmAsync(string mapName, string entryJson, int sellWeight, int repairDur, int lowHp, int standUpHp)
        {
            if (isDisposed || WebView == null || WebView.CoreWebView2 == null) return;

            if (string.IsNullOrWhiteSpace(entryJson))
            {
                MessageBox.Show("ไม่มีข้อมูลแมพที่เลือก กรุณากด 'โหลดแมพ' แล้วเลือกใหม่", "Helper", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                await InjectQoLScriptsAsync(forceAll: true);
                await WebView.ExecuteScriptAsync(KeepFocusScript);

                // entryJson คือ JSON ของแมพจากผลสแกน (name, mapId, regionId, path ...) ใช้เป็น object literal ได้เลย
                string script = $@"
                    (function () {{
                        if (!window.AutoFarm) return false;
                        window.AutoFarm.setConfig({{
                            sellAtWeightPct: {sellWeight},
                            repairAtDurabilityPct: {repairDur},
                            lowHpPct: {lowHp},
                            standUpHpPct: {standUpHp},
                            requirePotions: false,
                            skipHpManaCheck: true
                        }});
                        return window.AutoFarm.start({entryJson});
                    }})()";

                string started = await WebView.ExecuteScriptAsync(script);
                if (started != "true")
                {
                    WriteRefreshLog("AutoFarm start refused: " + started);
                    MessageBox.Show("เริ่ม Helper ไม่ได้ (สคริปต์ยังไม่พร้อม หรือกำลังทำงานอยู่แล้ว) ดู log สำหรับรายละเอียด",
                        "Helper", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                isAutoFarmRunning = true;
                btnAutoFarm.Text = "⏹ หยุด Farm";
                btnAutoFarm.BackColor = Color.FromArgb(204, 51, 51);
                WriteRefreshLog($"AutoFarm started: {mapName} (sell@{sellWeight}%, repair@{repairDur}%, lowHp<{lowHp}%, standUp@{standUpHp}%, no-potion)");
            }
            catch (Exception ex)
            {
                MessageBox.Show("ไม่สามารถเริ่ม Auto Farm ได้:\n\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // อัปเดตสถานะวาร์ป/ทางลัดของรายชื่อแมพที่เก็บไว้ จากสถานะเกมโดยตรง (เร็วมาก ไม่เปิดแผนที่)
        // คืน null ถ้าเกมยังไม่พร้อม (เช่นยังไม่เข้าเกม) ให้ผู้เรียกใช้รายการเดิมต่อ
        public async Task<List<JsonElement>> RefreshMapsLiveAsync(IReadOnlyList<JsonElement> maps)
        {
            if (isDisposed || WebView == null || WebView.CoreWebView2 == null || maps == null || maps.Count == 0)
                return null;

            string hasAutoFarm = await WebView.ExecuteScriptAsync("typeof window.AutoFarm !== 'undefined' && typeof window.AutoFarm.refreshMaps === 'function'");
            if (hasAutoFarm != "true")
                return null;

            string json = "[" + string.Join(",", maps.Select(m => m.GetRawText())) + "]";
            string result = await WebView.ExecuteScriptAsync("window.AutoFarm.refreshMaps(" + json + ")");
            if (string.IsNullOrEmpty(result) || result == "null")
                return null;

            using (var doc = JsonDocument.Parse(result))
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True ||
                    !root.TryGetProperty("maps", out var arr) || arr.ValueKind != JsonValueKind.Array)
                    return null;

                var list = new List<JsonElement>();
                foreach (var item in arr.EnumerateArray())
                    list.Add(item.Clone());

                if (list.Count == 0) return null;

                // เขียนไฟล์แคชเฉพาะเมื่อข้อมูลเปลี่ยนจริง (ฟังก์ชันนี้ถูกเรียกซ้ำทุก 5 วินาทีขณะเปิดหน้าต่างตั้งค่า)
                string before = string.Join("|", maps.Select(m => m.GetRawText()));
                string after = string.Join("|", list.Select(m => m.GetRawText()));
                if (before != after)
                    SaveMapCache(list);
                return list;
            }
        }

        // full = false: สแกนเร็ว (เฉพาะแมพที่เลเวลใกล้ตัวละคร และยังไม่เคยอ่านที่เลเวลนี้) · full = true: สแกนทุกแมพ
        // ส่งผลสแกนเดิมของจอนี้ให้สคริปต์ใช้ข้ามแมพที่ไม่ต้องอ่านซ้ำ ถ้ายังไม่มีผลเดิมสคริปต์จะสแกนทุกแมพเอง
        public async Task<List<JsonElement>> ScanMapsAsync(bool full = false)
        {
            if (isDisposed || WebView == null || WebView.CoreWebView2 == null)
                throw new InvalidOperationException("WebView ยังไม่พร้อม");

            WriteRefreshLog("ScanMaps: start (inject scripts)");
            await InjectQoLScriptsAsync(forceAll: true);
            await WebView.ExecuteScriptAsync(KeepFocusScript);
            WriteRefreshLog("ScanMaps: scripts ready, sending scanMaps()");

            string hasAutoFarm = await WebView.ExecuteScriptAsync("typeof window.AutoFarm !== 'undefined'");
            if (hasAutoFarm != "true")
                throw new InvalidOperationException(
                    "ไม่พบ window.AutoFarm - ตรวจว่าเข้าหน้าเกมแล้ว และไฟล์ Scripts\\auto-farm.js อยู่ข้างไฟล์ .exe");

            // ผลสแกนส่งกลับทาง postMessage('AUTO_FARM_MAPS') -> รอผ่าน TaskCompletionSource
            // (ห้ามใส่ await ภายใน ExecuteScriptAsync เพราะ top-level await ใช้ไม่ได้ในสคริปต์ที่ถูกรัน)
            var tcs = new TaskCompletionSource<List<JsonElement>>(TaskCreationOptions.RunContinuationsAsynchronously);
            pendingScanMapsTcs = tcs;
            try
            {
                string cachedJson = "[" + string.Join(",", CachedMaps.Select(m => m.GetRawText())) + "]";
                await WebView.ExecuteScriptAsync(
                    "void window.AutoFarm.scanMaps({ full: " + (full ? "true" : "false") + ", cached: " + cachedJson + " });");
                WriteRefreshLog("ScanMaps: scanMaps() sent, waiting for result");

                Task finished = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromMinutes(3)));
                if (finished != tcs.Task)
                    throw new TimeoutException("สแกนแมพนานเกิน 3 นาที (ไม่ได้รับผลจากเกม)");

                var result = await tcs.Task;
                SaveMapCache(result);
                return result;
            }
            catch (Exception ex)
            {
                WriteRefreshLog("ScanMaps error: " + ex.Message);
                throw;
            }
            finally
            {
                if (ReferenceEquals(pendingScanMapsTcs, tcs))
                    pendingScanMapsTcs = null;
            }
        }
    }
}