using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LumivaraMultiClient.Models;

namespace LumivaraMultiClient.Services
{
    public static class ConfigManager
    {
        public static string BaseDataPath = WebViewManager.BaseDataPath;
        public static string ConfigFilePath => Path.Combine(BaseDataPath, "config.txt");

        public static void Save(int maxClients, bool diagnosticLog, bool networkLog, bool databaseLog, bool isGlobalMute,
                        Dictionary<string, AccountProfile> profiles,
                        Dictionary<string, Controls.GameTabControl> runningClients,
                        string defaultUrl)
        {
            try
            {
                if (!Directory.Exists(BaseDataPath)) Directory.CreateDirectory(BaseDataPath);

                List<string> configLines = new List<string>();
                configLines.Add("MaxClients=" + maxClients);
                configLines.Add("DiagnosticLogging=" + diagnosticLog);
                configLines.Add("NetworkLogging=" + networkLog);
                configLines.Add("DatabaseLogging=" + databaseLog);
                configLines.Add("isGlobalMute=" + isGlobalMute);

                foreach (var p in profiles.Values)
                {
                    if (p == null) continue;

                    string prefix = "Online_Web_Browser";
                    string numStr = p.ProfileId.StartsWith(prefix) ? p.ProfileId.Substring(prefix.Length) : "0";
                    int.TryParse(numStr, out int num);

                    string defaultTitle = "Client " + num;
                    bool titleChanged = p.Title != defaultTitle;
                    bool urlChanged = p.TargetUrl != defaultUrl;

                    if (!titleChanged && !urlChanged) continue;

                    configLines.Add($"Profile={p.ProfileId}|{p.Title}|{p.TargetUrl}");
                }

                foreach (var id in runningClients.Keys)
                    configLines.Add("Running=" + id);

                string tempPath = ConfigFilePath + ".tmp";
                File.WriteAllLines(tempPath, configLines.ToArray(), Encoding.UTF8);
                if (File.Exists(ConfigFilePath)) File.Delete(ConfigFilePath);
                File.Move(tempPath, ConfigFilePath);
            }
            catch { }
        }

        public static void Load(Dictionary<string, AccountProfile> profiles,
                                out int maxClients, out bool diagnosticLog, out bool networkLog, out bool isGlobalMute,
                                out List<string> activeProfiles, out bool databaseLog)
        {
            maxClients = 3;
            diagnosticLog = true;
            networkLog = true;
            isGlobalMute = false;
            databaseLog = true;
            activeProfiles = new List<string>();

            if (!File.Exists(ConfigFilePath)) return;

            try
            {
                foreach (string line in File.ReadAllLines(ConfigFilePath))
                {
                    string value = line.Trim();
                    if (string.IsNullOrEmpty(value)) continue;

                    if (value.StartsWith("MaxClients="))
                    {
                        if (int.TryParse(value.Substring(11), out int count) && count >= 1 && count <= 100)
                            maxClients = count;
                    }
                    else if (value.StartsWith("DiagnosticLogging="))
                    {
                        if (bool.TryParse(value.Substring(18), out bool enabled))
                            diagnosticLog = enabled;
                    }
                    else if (value.StartsWith("NetworkLogging="))
                    {
                        if (bool.TryParse(value.Substring(15), out bool enabled))
                            networkLog = enabled;
                    }
                    else if (value.StartsWith("DatabaseLogging="))
                    {
                        if (bool.TryParse(value.Substring("DatabaseLogging=".Length), out bool enabled))
                            databaseLog = enabled;
                    }
                    else if (value.StartsWith("isGlobalMute="))
                    {
                        // เดิมใช้ Substring(14) ซึ่งตัดตัวอักษรแรกของค่าทิ้ง ("True" -> "rue") ทำให้ parse ไม่ผ่านเสมอ
                        if (bool.TryParse(value.Substring("isGlobalMute=".Length), out bool muted))
                            isGlobalMute = muted;
                    }
                    else if (value.StartsWith("Profile="))
                    {
                        string[] parts = value.Substring(8).Split('|');
                        if (parts.Length >= 1 && profiles.ContainsKey(parts[0]))
                        {
                            var p = profiles[parts[0]];
                            if (parts.Length >= 2) p.Title = parts[1];
                            if (parts.Length >= 3) p.TargetUrl = parts[2];
                        }
                    }
                    else if (value.StartsWith("Running="))
                    {
                        string id = value.Substring(8);
                        if (!string.IsNullOrEmpty(id) && !activeProfiles.Contains(id))
                            activeProfiles.Add(id);
                    }
                }
            }
            catch { }
        }
    }
}