using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using LumivaraMultiClient.Models;

namespace LumivaraMultiClient.Services
{
    public static class WebViewManager
    {
        public static readonly string BaseDataPath =
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data");

        private static readonly string WebViewDataPath =
            Path.Combine(BaseDataPath, "WebViewData");

        private static readonly string DiagnosticLogPath =
            Path.Combine(BaseDataPath, "GameengineLog.txt");

        private static readonly string NetworkLogPath =
            Path.Combine(BaseDataPath, "NetworkLog.txt");

        private static readonly string DatabaseLogPath =
            Path.Combine(BaseDataPath, "DatabaseLog.txt");

        private static readonly string DiagnosticLogBackupPath = DiagnosticLogPath + ".old";
        private static readonly string NetworkLogBackupPath = NetworkLogPath + ".old";
        private static readonly string DatabaseLogBackupPath = DatabaseLogPath + ".old";

        private const long MaxDiagnosticLogBytes = 2 * 1024 * 1024;
        private const long MaxNetworkLogBytes = 5 * 1024 * 1024;
        private const long MaxDatabaseLogBytes = 10 * 1024 * 1024;

        private static readonly object logLock = new object();
        private static readonly object netLogLock = new object();
        private static readonly object dbLogLock = new object();

        public static bool DiagnosticLoggingEnabled { get; set; } = true;
        public static bool NetworkLoggingEnabled { get; set; } = true;
        public static bool DatabaseLoggingEnabled { get; set; } = true;

        // =========================================================
        // Diagnostic Log (GameengineLog)
        // =========================================================
        public static void WriteDiagnosticLog(string profileId, string message)
        {
            if (!DiagnosticLoggingEnabled) return;
            try
            {
                if (!Directory.Exists(BaseDataPath)) Directory.CreateDirectory(BaseDataPath);
                string safeProfileId = string.IsNullOrWhiteSpace(profileId) ? "System" : profileId;
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " | " + safeProfileId + " | " + (message ?? string.Empty) + Environment.NewLine;
                byte[] bytes = Encoding.UTF8.GetBytes(line);
                lock (logLock)
                {
                    RotateLogIfNeeded(DiagnosticLogPath, DiagnosticLogBackupPath, bytes.Length, MaxDiagnosticLogBytes);
                    using (FileStream stream = new FileStream(DiagnosticLogPath, FileMode.Append, FileAccess.Write, FileShare.Read))
                        stream.Write(bytes, 0, bytes.Length);
                }
            }
            catch { }
        }

        // =========================================================
        // Network Log (NetworkLog) — Request/Response
        // =========================================================
        public static void WriteNetworkLog(string profileId, string direction, string method, string url, int statusCode = 0, long durationMs = 0)
        {
            if (!NetworkLoggingEnabled) return;
            try
            {
                if (!Directory.Exists(BaseDataPath)) Directory.CreateDirectory(BaseDataPath);
                string safeProfileId = string.IsNullOrWhiteSpace(profileId) ? "System" : profileId;
                string status = statusCode > 0 ? $" [{statusCode}]" : "";
                string dur = durationMs > 0 ? $" ({durationMs}ms)" : "";
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " | " + safeProfileId + " | " + direction + " | " + method + " | " + status + " | " + dur + " | " + (url ?? string.Empty) + Environment.NewLine;
                byte[] bytes = Encoding.UTF8.GetBytes(line);
                lock (netLogLock)
                {
                    RotateLogIfNeeded(NetworkLogPath, NetworkLogBackupPath, bytes.Length, MaxNetworkLogBytes);
                    using (FileStream stream = new FileStream(NetworkLogPath, FileMode.Append, FileAccess.Write, FileShare.Read))
                        stream.Write(bytes, 0, bytes.Length);
                }
            }
            catch { }
        }

        // =========================================================
        // Database Log (DatabaseLog) — IndexedDB + localStorage
        // =========================================================
        public static void WriteDatabaseLog(string profileId, string operation, string key, string value)
        {
            if (!DatabaseLoggingEnabled) return;
            try
            {
                if (!Directory.Exists(BaseDataPath)) Directory.CreateDirectory(BaseDataPath);
                string safeProfileId = string.IsNullOrWhiteSpace(profileId) ? "System" : profileId;
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " | " + safeProfileId + " | " + operation + " | " + (key ?? "") + " | " + (value ?? "") + Environment.NewLine;
                byte[] bytes = Encoding.UTF8.GetBytes(line);
                lock (dbLogLock)
                {
                    RotateLogIfNeeded(DatabaseLogPath, DatabaseLogBackupPath, bytes.Length, MaxDatabaseLogBytes);
                    using (FileStream stream = new FileStream(DatabaseLogPath, FileMode.Append, FileAccess.Write, FileShare.Read))
                        stream.Write(bytes, 0, bytes.Length);
                }
            }
            catch { }
        }

        // =========================================================
        // Log Rotation
        // =========================================================
        private static void RotateLogIfNeeded(string logPath, string backupPath, int incomingBytes, long maxBytes)
        {
            try
            {
                if (!File.Exists(logPath)) return;
                FileInfo info = new FileInfo(logPath);
                if (info.Length + incomingBytes <= maxBytes) return;
                if (File.Exists(backupPath)) File.Delete(backupPath);
                File.Move(logPath, backupPath);
            }
            catch { }
        }

        // =========================================================
        // Initialize WebView + Network Logging + DB Logging
        // =========================================================
        public static async Task InitializeInstanceAsync(WebView2 webView, AccountProfile profile)
        {
            if (webView == null) throw new ArgumentNullException("webView");
            if (profile == null || string.IsNullOrWhiteSpace(profile.ProfileId))
                throw new ArgumentException("Profile is invalid.", "profile");

            string profileId = profile.ProfileId;
            WriteDiagnosticLog(profileId, "WebView initialization started");

            try
            {
                string userFolder = GetProfilePath(profileId);
                if (!Directory.Exists(userFolder)) Directory.CreateDirectory(userFolder);

                CoreWebView2EnvironmentOptions options = new CoreWebView2EnvironmentOptions();
                options.AdditionalBrowserArguments =
                    "--disable-features=CalculateNativeWinOcclusion,IntensiveWakeUpThrottling "
                    + "--disable-background-timer-throttling "
                    + "--disable-renderer-backgrounding "
                    + "--js-flags=\"--max-old-space-size=4096\"";

                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, userFolder, options);
                await webView.EnsureCoreWebView2Async(env);

                if (webView.CoreWebView2 == null)
                    throw new InvalidOperationException("CoreWebView2 initialization failed.");

                CoreWebView2 core = webView.CoreWebView2;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDevToolsEnabled = false;

                // ✅ ดักจับ window.open()
                core.NewWindowRequested += (s, e) =>
                {
                    e.Handled = true;
                    try
                    {
                        WriteDiagnosticLog(profileId, "NewWindowRequested: " + e.Uri);
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = e.Uri,
                            UseShellExecute = true
                        });
                    }
                    catch (Exception ex) { WriteDiagnosticLog(profileId, "NewWindowRequested error: " + ex.Message); }
                };

                // ✅ Network Logging: Request
                core.WebResourceRequested += (s, e) =>
                {
                    try
                    {
                        var request = e.Request;
                        string method = request.Method ?? "GET";
                        string uri = request.Uri ?? "";
                        if (uri.StartsWith("data:")) return;
                        WriteNetworkLog(profileId, "REQ", method, uri);
                    }
                    catch { }
                };

                // ✅ Network Logging: Response
                core.WebResourceResponseReceived += (s, e) =>
                {
                    try
                    {
                        if (e.Response == null || e.Request == null) return;
                        string method = e.Request.Method ?? "GET";
                        string uri = e.Request.Uri ?? "";
                        int status = (int)e.Response.StatusCode;
                        if (uri.StartsWith("data:")) return;
                        WriteNetworkLog(profileId, "RES", method, uri, status);
                    }
                    catch { }
                };

                // ✅ Navigation Logging
                core.NavigationStarting += (s, e) => { WriteDiagnosticLog(profileId, $"NAV_START: {e.Uri}"); };
                core.NavigationCompleted += (s, e) => { string result = e.IsSuccess ? "SUCCESS" : "FAILED (" + e.WebErrorStatus + ")"; WriteDiagnosticLog(profileId, $"NAV_DONE: {result}"); };

                // ✅ Database Logging (IndexedDB + localStorage)
                await core.AddScriptToExecuteOnDocumentCreatedAsync(@"
                    (function() {
                        if (window.__dbLoggerInstalled) return;
                        window.__dbLoggerInstalled = true;

                        // Log localStorage.setItem
                        const origSetItem = Storage.prototype.setItem;
                        Storage.prototype.setItem = function(key, value) {
                            try {
                                window.chrome.webview.postMessage(JSON.stringify({
                                    type: 'DB_LOG',
                                    op: 'SET',
                                    storage: 'localStorage',
                                    key: key,
                                    value: String(value).substring(0, 200)
                                }));
                            } catch(e) {}
                            return origSetItem.apply(this, arguments);
                        };

                        // Log localStorage.removeItem
                        const origRemoveItem = Storage.prototype.removeItem;
                        Storage.prototype.removeItem = function(key) {
                            try {
                                window.chrome.webview.postMessage(JSON.stringify({
                                    type: 'DB_LOG',
                                    op: 'DEL',
                                    storage: 'localStorage',
                                    key: key,
                                    value: ''
                                }));
                            } catch(e) {}
                            return origRemoveItem.apply(this, arguments);
                        };

                        // Log IndexedDB.open
                        const origOpen = indexedDB.open;
                        indexedDB.open = function(name, version) {
                            try {
                                window.chrome.webview.postMessage(JSON.stringify({
                                    type: 'DB_LOG',
                                    op: 'OPEN',
                                    storage: 'IndexedDB',
                                    key: name,
                                    value: 'version=' + (version || 'auto')
                                }));
                            } catch(e) {}
                            return origOpen.apply(this, arguments);
                        };
                    })();
                ");

                // ✅ รับ Log จาก JavaScript
                core.WebMessageReceived += (s, e) =>
                {
                    try
                    {
                        string message = e.TryGetWebMessageAsString();
                        if (string.IsNullOrEmpty(message)) return;

                        // Parse JSON
                        using (var doc = System.Text.Json.JsonDocument.Parse(message))
                        {
                            var root = doc.RootElement;
                            if (root.TryGetProperty("type", out var type) && type.GetString() == "DB_LOG")
                            {
                                string op = root.TryGetProperty("op", out var opEl) ? opEl.GetString() : "";
                                string storage = root.TryGetProperty("storage", out var stEl) ? stEl.GetString() : "";
                                string key = root.TryGetProperty("key", out var kEl) ? kEl.GetString() : "";
                                string value = root.TryGetProperty("value", out var vEl) ? vEl.GetString() : "";

                                WriteDatabaseLog(profileId, $"{storage}.{op}", key, value);
                            }
                        }
                    }
                    catch { }
                };

                // ✅ Script injection (anti-detection)
                await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    @"document.addEventListener('visibilitychange',
                        function(e){ e.stopImmediatePropagation(); }, true);
                      Object.defineProperty(document,'hidden',{configurable:true,get:function(){return false;}});
                      Object.defineProperty(document,'visibilityState',{configurable:true,get:function(){return 'visible';}});");

                await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    @"Element.prototype.requestPointerLock = function(){ console.log('Pointer lock disabled'); };
                      document.exitPointerLock = function(){ console.log('Pointer lock disabled'); };");

                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                WriteDiagnosticLog(profileId, "WebView initialization completed");
            }
            catch (Exception ex)
            {
                WriteDiagnosticLog(profileId, "Initialization failed: " + ex);
                throw;
            }
        }

        // =========================================================
        // Memory
        // =========================================================
        public static void SetMemoryNormal(WebView2 webView) { SetMemoryLevel(webView, CoreWebView2MemoryUsageTargetLevel.Normal); }
        public static void SetMemoryLow(WebView2 webView) { SetMemoryLevel(webView, CoreWebView2MemoryUsageTargetLevel.Low); }

        private static void SetMemoryLevel(WebView2 webView, CoreWebView2MemoryUsageTargetLevel level)
        {
            if (webView == null || webView.IsDisposed) return;
            try
            {
                if (webView.CoreWebView2 == null) return;
                webView.CoreWebView2.MemoryUsageTargetLevel = level;
            }
            catch { }
        }

        public static CoreWebView2MemoryUsageTargetLevel GetMemoryLevel(WebView2 webView)
        {
            if (webView == null || webView.IsDisposed) return CoreWebView2MemoryUsageTargetLevel.Low;
            try
            {
                if (webView.CoreWebView2 == null) return CoreWebView2MemoryUsageTargetLevel.Low;
                return webView.CoreWebView2.MemoryUsageTargetLevel;
            }
            catch { return CoreWebView2MemoryUsageTargetLevel.Low; }
        }

        // =========================================================
        // Paths
        // =========================================================
        public static string DataPath { get { return WebViewDataPath; } }

        public static string GetProfilePath(string profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return null;
            return Path.Combine(WebViewDataPath, profileId);
        }
    }
}