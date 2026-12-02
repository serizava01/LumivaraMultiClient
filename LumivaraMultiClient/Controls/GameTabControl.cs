using LumivaraMultiClient.Forms;
using LumivaraMultiClient.Models;
using LumivaraMultiClient.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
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
        private Button btnTravel;
        private Button btnCardLook;
        private CheckBox chkAutoRefresh;
        private CheckBox chkQoL;
        private Label lblTitle;
        private Label lblQoLHint;
        private Button btnAutoFarm;
        private bool isAutoFarmRunning = false;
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

        private Timer refreshProgressTimer;
        private Timer diagnosticTimer;
        private Timer refreshTimeoutTimer;

        private DateTime lastProcessSampleTime = DateTime.MinValue;
        private TimeSpan lastWebViewCpuTime = TimeSpan.Zero;

        private const int RefreshProgressIntervalMilliseconds = 15000;
        private const int DiagnosticIntervalMilliseconds = 30000;
        private const int RefreshTimeoutMilliseconds = 180000;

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
            btnAutoFarm = CreateQoLButton("🌾 Auto Farm", "เริ่ม/หยุด Auto Farm");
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

            btnTravel = CreateQoLButton("🗺️ เดินทาง", "เปิดแผงเดินทาง");
            btnTravel.Click += async (s, e) => await InvokeQoLActionAsync("toggle");
            btnTravel.Enabled = false;

            btnCardLook = CreateQoLButton("💡 วิธีใช้ QoL", "Ctrl+Click ไอเทมเพื่อดูราคา");
            btnCardLook.Click += (s, e) =>
            {
                MessageBox.Show(
                    "QoL Commands ที่ใช้ได้:\n\n" +
                    "🛒 ตลาดกลาง — เปิดหน้าค้นหาสินค้าในตลาด\n" +
                    "🗺️ เดินทาง — เปิดแผงเดินทางไปแมป\n\n" +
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
            qolBar.Controls.Add(btnTravel);
            qolBar.Controls.Add(btnAutoFarm);
            qolBar.Controls.Add(btnCardLook);
            qolBar.Controls.Add(lblQoLHint);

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
                                            btnAutoFarm.Text = "🌾 Auto Farm";
                                            btnAutoFarm.BackColor = Color.FromArgb(55, 55, 58);
                                        }
                                    }));
                                }
                                else if (typeStr == "AUTO_FARM_LOG")
                                {
                                    string msg = root.GetProperty("message").GetString();
                                    WriteRefreshLog("AutoFarm: " + msg);
                                }
                            }
                        }
                    }
                    catch { }
                };
                NavigationTcs = new TaskCompletionSource<bool>();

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
                    string scriptPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Scripts", scriptName);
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
                    WriteRefreshLog($"QoL inject: '{scriptName}' injected");
                }

                if (!isDisposed)
                {
                    btnMarket.Enabled = true;
                    btnTravel.Enabled = true;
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
                btnTravel.Enabled = false;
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
        private async Task ShowAutoFarmDialogAsync()
        {
            if (isDisposed || WebView == null || WebView.CoreWebView2 == null) return;

            if (isAutoFarmRunning)
            {
                await WebView.ExecuteScriptAsync("window.AutoFarm && window.AutoFarm.stop()");
                isAutoFarmRunning = false;
                btnAutoFarm.Text = "🌾 Auto Farm";
                btnAutoFarm.BackColor = Color.FromArgb(55, 55, 58);
                return;
            }

            await InjectQoLScriptsAsync(forceAll: true);

            Form ownerForm = this.FindForm();
            using (var dialog = new AutoFarmSettingsForm(this))
            {
                if (ownerForm != null)
                    dialog.Owner = ownerForm;

                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    await StartAutoFarmAsync(dialog.SelectedMap, dialog.SellAtWeightPct, dialog.RepairAtDurabilityPct);
                }
            }
        }

        private async Task StartAutoFarmAsync(string mapName, int sellWeight, int repairDur)
        {
            if (isDisposed || WebView == null || WebView.CoreWebView2 == null) return;

            try
            {
                string escapedMap = (mapName ?? "ไร่ฟักทอง").Replace("\\", "\\\\").Replace("'", "\\'");
                string script = $@"
                    if (window.AutoFarm) {{
                        window.AutoFarm.setConfig({{
                            sellAtWeightPct: {sellWeight},
                            repairAtDurabilityPct: {repairDur},
                            requirePotions: false,
                            skipHpManaCheck: true
                        }});
                        window.AutoFarm.start('{escapedMap}');
                    }}";

                await WebView.ExecuteScriptAsync(script);
                isAutoFarmRunning = true;
                btnAutoFarm.Text = "⏹ หยุด Farm";
                btnAutoFarm.BackColor = Color.FromArgb(204, 51, 51);
                WriteRefreshLog($"AutoFarm started: {mapName} (sell@{sellWeight}%, repair@{repairDur}%, no-potion)");
            }
            catch (Exception ex)
            {
                MessageBox.Show("ไม่สามารถเริ่ม Auto Farm ได้:\n\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        public async Task<List<JsonElement>> ScanMapsAsync()
        {
            var list = new List<JsonElement>();
            if (isDisposed || WebView == null || WebView.CoreWebView2 == null)
                return list;

            try
            {
                await InjectQoLScriptsAsync(forceAll: true);

                string raw = await WebView.ExecuteScriptAsync(
                    "window.AutoFarm ? JSON.stringify(await window.AutoFarm.scanMaps()) : '[]'");

                if (string.IsNullOrWhiteSpace(raw) || raw == "null")
                    return list;

                using (var outerDoc = JsonDocument.Parse(raw))
                {
                    string jsonArrayStr = outerDoc.RootElement.ValueKind == JsonValueKind.String
                        ? outerDoc.RootElement.GetString()
                        : outerDoc.RootElement.GetRawText();

                    if (string.IsNullOrWhiteSpace(jsonArrayStr))
                        return list;

                    using (var innerDoc = JsonDocument.Parse(jsonArrayStr))
                    {
                        if (innerDoc.RootElement.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in innerDoc.RootElement.EnumerateArray())
                                list.Add(item.Clone());
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                WriteRefreshLog("ScanMaps error: " + ex.Message);
            }

            return list;
        }
    }
}