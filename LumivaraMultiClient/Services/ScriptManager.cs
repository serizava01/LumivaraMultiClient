using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace LumivaraMultiClient.Services
{
    public static class ScriptManager
    {
        // =========================================================
        // CONFIG (แก้ตรงนี้ถ้าเปลี่ยน Repo)
        // =========================================================
        public const string GitHubOwner = "serizava01";
        public const string GitHubRepo = "LumivaraMultiClient";
        public const string GitHubBranch = "master";
        public const string GitHubScriptsPath = "LumivaraMultiClient/Scripts";

        // =========================================================
        // PATHS
        // =========================================================
        public static string ScriptsLocalDir =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Scripts");

        // =========================================================
        // PUBLIC METHODS
        // =========================================================

        /// <summary>
        /// โหลด Script: ลอง Local ก่อน → ถ้าไม่มีค่อย Sync จาก GitHub
        /// </summary>
        public static async Task<string> LoadScriptAsync(string fileName)
        {
            string localPath = Path.Combine(ScriptsLocalDir, fileName);

            // 1. ลอง Local ก่อน
            if (File.Exists(localPath))
            {
                try
                {
                    return File.ReadAllText(localPath);
                }
                catch (Exception ex)
                {
                    WriteLog($"Failed to read {fileName}: {ex.Message}");
                }
            }

            // 2. ถ้าไม่มี → Sync จาก GitHub
            WriteLog($"'{fileName}' not found locally. Syncing from GitHub...");
            await SyncScriptsAsync();

            // 3. ลองอ่านอีกครั้ง
            if (File.Exists(localPath))
            {
                try
                {
                    return File.ReadAllText(localPath);
                }
                catch { }
            }

            WriteLog($"'{fileName}' still not found after sync.");
            return null;
        }

        /// <summary>
        /// Sync Scripts จาก GitHub (ข้ามไฟล์ที่มีอยู่แล้ว เว้นแต่ force=true)
        /// </summary>
        public static async Task<SyncResult> SyncScriptsAsync(bool forceDownload = false)
        {
            var result = new SyncResult();

            try
            {
                Directory.CreateDirectory(ScriptsLocalDir);

                string apiUrl = $"https://api.github.com/repos/{GitHubOwner}/{GitHubRepo}/contents/{GitHubScriptsPath}?ref={GitHubBranch}";
                string json = await HttpHelper.GetStringAsync(apiUrl);

                using (JsonDocument doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    {
                        WriteLog("GitHub API did not return a list.");
                        return result;
                    }

                    foreach (JsonElement item in doc.RootElement.EnumerateArray())
                    {
                        string type = item.GetProperty("type").GetString();
                        if (type != "file") continue;

                        string fileName = item.GetProperty("name").GetString();
                        if (!fileName.EndsWith(".js", StringComparison.OrdinalIgnoreCase)) continue;

                        string downloadUrl = item.GetProperty("download_url").GetString();
                        string localPath = Path.Combine(ScriptsLocalDir, fileName);

                        // ถ้ามีอยู่แล้ว และไม่ force → ข้าม
                        if (File.Exists(localPath) && !forceDownload)
                        {
                            result.Skipped++;
                            continue;
                        }

                        try
                        {
                            string content = await HttpHelper.GetStringAsync(downloadUrl);
                            File.WriteAllText(localPath, content);
                            result.Downloaded++;
                            WriteLog($"Downloaded: {fileName} ({content.Length} chars)");
                        }
                        catch (Exception ex)
                        {
                            result.Failed++;
                            WriteLog($"Failed to download {fileName}: {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLog("SyncScriptsAsync failed: " + ex.Message);
                result.Error = ex.Message;
            }

            WriteLog($"Sync complete: downloaded={result.Downloaded}, skipped={result.Skipped}, failed={result.Failed}");
            return result;
        }

        /// <summary>
        /// ดึงรายชื่อไฟล์ .js ที่มีในโฟลเดอร์ Local
        /// </summary>
        public static List<string> GetLocalScriptNames()
        {
            var list = new List<string>();
            try
            {
                if (!Directory.Exists(ScriptsLocalDir)) return list;
                foreach (var file in Directory.GetFiles(ScriptsLocalDir, "*.js"))
                    list.Add(Path.GetFileName(file));
            }
            catch { }
            return list;
        }

        // =========================================================
        // PRIVATE HELPERS
        // =========================================================
        private static void WriteLog(string message)
        {
            WebViewManager.WriteDiagnosticLog("ScriptManager", message);
        }

        // =========================================================
        // RESULT CLASS
        // =========================================================
        public class SyncResult
        {
            public int Downloaded { get; set; }
            public int Skipped { get; set; }
            public int Failed { get; set; }
            public string Error { get; set; }

            public bool IsSuccess => string.IsNullOrEmpty(Error);
        }
    }
}