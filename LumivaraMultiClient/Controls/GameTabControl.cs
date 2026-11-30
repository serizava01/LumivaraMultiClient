using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using LumivaraMultiClient.Models;
using LumivaraMultiClient.Services;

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

        public bool IsMuted
        {
            get
            {
                if (WebView != null && WebView.CoreWebView2 != null)
                    return WebView.CoreWebView2.IsMuted;
                return false;
            }
            set
            {
                if (WebView != null && WebView.CoreWebView2 != null)
                {
                    try
                    {
                        WebView.CoreWebView2.IsMuted = value;
                        UpdateMuteButton();
                    }
                    catch { }
                }
            }
        }

        // =========================================================
        // Private Fields
        // =========================================================
        private Panel topBar;
        private Button btnMute;
        private Button btnRefresh;
        private CheckBox chkAutoRefresh;
        private Label lblTitle;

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
                    {
                        WebView.Source = uri;
                    }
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

            topBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 32,
                BackColor = Color.FromArgb(50, 50, 50),
                Padding = new Padding(5, 0, 5, 0)
            };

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

            btnRefresh = new Button { Text = "⟳", Width = 30, Height = 24, Dock = DockStyle.Right, FlatStyle = FlatStyle.Flat, ForeColor = Color.White, Cursor = Cursors.Hand };
            btnRefresh.FlatAppearance.BorderSize = 0;
            btnRefresh.Click += BtnRefresh_Click;

            btnMute = new Button { Text = "🔊", Width = 30, Height = 24, Dock = DockStyle.Right, FlatStyle = FlatStyle.Flat, ForeColor = Color.White, Cursor = Cursors.Hand };
            btnMute.FlatAppearance.BorderSize = 0;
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

            Button btnMaximize = new Button { Text = "⛶", Width = 30, Height = 24, Dock = DockStyle.Right, FlatStyle = FlatStyle.Flat, ForeColor = Color.White, Cursor = Cursors.Hand };
            btnMaximize.FlatAppearance.BorderSize = 0;
            btnMaximize.Click += (s, e) =>
            {
                if (ToggleMaximizeRequested != null) ToggleMaximizeRequested(Profile.ProfileId);
            };

            Button btnClose = new Button { Text = "✕", Width = 30, Height = 24, Dock = DockStyle.Right, FlatStyle = FlatStyle.Flat, ForeColor = Color.White, Cursor = Cursors.Hand };
            btnClose.FlatAppearance.BorderSize = 0;
            btnClose.Click += (s, e) =>
            {
                if (CloseRequested != null) CloseRequested(Profile.ProfileId);
            };

            topBar.Controls.Add(lblTitle);
            topBar.Controls.Add(btnClose);
            topBar.Controls.Add(btnMaximize);
            topBar.Controls.Add(btnRefresh);
            topBar.Controls.Add(btnMute);
            topBar.Controls.Add(chkAutoRefresh);

            WebView = new WebView2 { Dock = DockStyle.Fill };
            Controls.Add(WebView);
            Controls.Add(topBar);

            refreshTimeoutTimer = new Timer { Interval = RefreshTimeoutMilliseconds };
            refreshTimeoutTimer.Tick += RefreshTimeoutTimer_Tick;
            refreshProgressTimer = new Timer { Interval = RefreshProgressIntervalMilliseconds };
            refreshProgressTimer.Tick += RefreshProgressTimer_Tick;
            diagnosticTimer = new Timer { Interval = DiagnosticIntervalMilliseconds };
            diagnosticTimer.Tick += DiagnosticTimer_Tick;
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

                // ผูก Events ครั้งเดียว (ไม่ต้อง unsubscribe ซ้ำ)
                core.NavigationStarting -= WebView_NavigationStarting;
                core.NavigationStarting += WebView_NavigationStarting;

                core.NavigationCompleted -= WebView_NavigationCompleted;
                core.NavigationCompleted += WebView_NavigationCompleted;

                core.ProcessFailed -= WebView_ProcessFailed;
                core.ProcessFailed += WebView_ProcessFailed;

                core.SourceChanged -= Core_SourceChanged;
                core.SourceChanged += Core_SourceChanged;

                // สร้าง TCS ใหม่ก่อนเริ่ม Navigation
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
                {
                    WebView.Source = new Uri(Profile.TargetUrl);
                }

                UpdateMuteButton();
            }
            catch (Exception ex)
            {
                if (!isDisposed) MessageBox.Show("ไม่สามารถเปิด Client ได้\n\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { isInitializing = false; }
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
                if (UrlChanged != null) UrlChanged(Profile.ProfileId, newUrl);
            }
            catch { }
        }

        private void WebView_NavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (!isDisposed) navigationTimers[e.NavigationId] = Stopwatch.StartNew();
        }

        private void WebView_NavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (isDisposed) return;

            if (NavigationTcs != null && !NavigationTcs.Task.IsCompleted)
            {
                NavigationTcs.TrySetResult(true);
            }

            IsPageFullyLoaded = false;
            _ = MonitorPageLoadCompletionAsync();

            Stopwatch navTimer;
            if (navigationTimers.TryGetValue(e.NavigationId, out navTimer)) navigationTimers.Remove(e.NavigationId);

            if (!isRefreshing) return;
            FinishRefresh();
        }

        // =========================================================
        // Page Load Monitor (รอให้ SSD หยุดวิ่ง)
        // =========================================================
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
                double lastResourceTime = -1;
                int totalWaitSeconds = 0;
                const int MaxWaitSeconds = 60; // เพิ่มเป็น 60 วิ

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

                            // ✅ เงื่อนไขใหม่: ถือว่าโหลดเสร็จเมื่อ:
                            // 1. จำนวน Resource ไม่เปลี่ยน
                            // 2. จำนวน DOM ไม่เปลี่ยน  
                            // 3. ไม่มี Request ใหม่เข้ามาใน 2 วินาทีล่าสุด
                            bool resourceStable = (resCount == lastResourceCount);
                            bool domStable = (domCount == lastDomNodes);
                            bool noRecentRequest = (nowTime - resTime) > 2000; // ไม่มี request ใน 2 วิ

                            if (resourceStable && domStable && noRecentRequest)
                            {
                                stableCount++;
                                WriteRefreshLog($"Stable check {stableCount}/5 (no request for {((nowTime - resTime) / 1000):F1}s)");

                                if (stableCount >= 5) // นิ่งติดกัน 5 วินาที
                                {
                                    IsPageFullyLoaded = true;
                                    WriteRefreshLog("Page fully loaded and stable (SSD idle).");
                                    return;
                                }
                            }
                            else
                            {
                                stableCount = 0;
                            }

                            lastResourceCount = resCount;
                            lastDomNodes = domCount;
                            lastResourceTime = resTime;
                        }
                        catch { }
                    }
                }
            }
            catch { }
            finally
            {
                IsPageFullyLoaded = true; // Fallback
            }
        }

        // Helper: ดึงค่าตัวเลขจาก JSON string
        private int ExtractIntFromJson(string json, string key)
        {
            try
            {
                Match m = Regex.Match(json, "\"" + key + "\":(\\d+)");
                if (m.Success)
                {
                    int val;
                    if (int.TryParse(m.Groups[1].Value, out val)) return val;
                }
            }
            catch { }
            return -1;
        }
        private double ExtractDoubleFromJson(string json, string key)
        {
            try
            {
                Match m = Regex.Match(json, "\"" + key + "\":([\\d\\.]+)");
                if (m.Success)
                {
                    double val;
                    if (double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out val))
                        return val;
                }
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
        // Mute Logic
        // =========================================================
        private void BtnMute_Click(object sender, EventArgs e)
        {
            if (isDisposed || WebView == null || WebView.CoreWebView2 == null) return;
            try { WebView.CoreWebView2.IsMuted = !WebView.CoreWebView2.IsMuted; UpdateMuteButton(); } catch { }
        }

        private void UpdateMuteButton()
        {
            if (btnMute == null || WebView == null || WebView.CoreWebView2 == null) return;
            try { btnMute.Text = WebView.CoreWebView2.IsMuted ? "🔇" : "🔊"; } catch { }
        }

        // =========================================================
        // Diagnostics (Auto-Refresh based on FPS/Heap)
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

        // =========================================================
        // Process Failed
        // =========================================================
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
    }
}