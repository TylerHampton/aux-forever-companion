using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AuxForeverCompanion.Core
{
    public static class RunModes
    {
        public const string Tray = "tray";
        public const string Manual = "manual";
        public const string Scheduler = "scheduler";

        public static string Normalize(string mode)
        {
            if (string.Equals(mode, Manual, StringComparison.OrdinalIgnoreCase)) return Manual;
            if (string.Equals(mode, Scheduler, StringComparison.OrdinalIgnoreCase)) return Scheduler;
            return Tray;
        }
    }

    public sealed class AppConfig
    {
        public string WowForeverFolder { get; set; }
        public string Region { get; set; }
        public List<string> Markets { get; set; }
        public string RunMode { get; set; }
        public Dictionary<string, string> MarketETags { get; set; }
        public long LastUpdatedUnix { get; set; }
        public int LastItemCount { get; set; }
        public int LastBytesSent { get; set; }
        public int LastBytesReceived { get; set; }
        public string LastRequestText { get; set; }
        public string LastWrittenPath { get; set; }
        public string LastWrittenMarketsKey { get; set; }
        public bool TaskRegistered { get; set; }
        public bool StartWithWindows { get; set; }

        public AppConfig()
        {
            WowForeverFolder = string.Empty;
            Region = "us";
            Markets = new List<string> { "normal-alliance" };
            RunMode = RunModes.Tray;
            MarketETags = new Dictionary<string, string>(StringComparer.Ordinal);
            LastRequestText = string.Empty;
            LastWrittenPath = string.Empty;
            LastWrittenMarketsKey = string.Empty;
            TaskRegistered = false;
            StartWithWindows = false;
        }

        public string GetCurrentMarketsKey()
        {
            var sorted = new List<string>(Markets ?? new List<string>());
            sorted.Sort(StringComparer.Ordinal);
            return (Region ?? "us") + ":" + string.Join(",", sorted.ToArray());
        }

        public static string GetDefaultDataDirectory()
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(localApp))
                localApp = Path.GetTempPath();
            return Path.Combine(localApp, "auxForeverCompanion");
        }

        public static string DetectWowForeverFolder()
        {
            string[] candidates =
            {
                @"C:\Program Files (x86)\World of Warcraft\_forever_",
                @"C:\Program Files\World of Warcraft\_forever_",
                @"C:\World of Warcraft\_forever_",
                @"D:\World of Warcraft\_forever_",
                @"D:\Games\World of Warcraft\_forever_",
                @"E:\World of Warcraft\_forever_",
                @"E:\Games\World of Warcraft\_forever_"
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (Directory.Exists(candidates[i]))
                    return candidates[i];
            }
            return string.Empty;
        }

        public static bool IsValidWowForeverFolder(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;
            try
            {
                string full = Path.GetFullPath(path.Trim());
                if (!Directory.Exists(full))
                    return false;
                // Accept either _forever_ directly or a folder containing Interface\AddOns.
                string name = Path.GetFileName(full.TrimEnd('\\', '/'));
                if (string.Equals(name, "_forever_", StringComparison.OrdinalIgnoreCase))
                    return true;
                return Directory.Exists(Path.Combine(Path.Combine(full, "Interface"), "AddOns"));
            }
            catch
            {
                return false;
            }
        }

        public static AppConfig Load(string dataDir = null)
        {
            string dir = dataDir ?? GetDefaultDataDirectory();
            string path = Path.Combine(dir, "settings.ini");
            var cfg = new AppConfig();

            if (!File.Exists(path))
            {
                cfg.WowForeverFolder = DetectWowForeverFolder();
                return cfg;
            }

            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();

                if (key == "wow_folder") cfg.WowForeverFolder = val;
                else if (key == "region" && StrictJson.IsSafeRegion(val)) cfg.Region = val;
                else if (key == "run_mode") cfg.RunMode = RunModes.Normalize(val);
                else if (key == "markets")
                {
                    var list = new List<string>();
                    string[] parts = val.Split(',');
                    for (int p = 0; p < parts.Length; p++)
                    {
                        string slug = parts[p].Trim();
                        if (StrictJson.IsSafeSlug(slug) && !list.Contains(slug))
                            list.Add(slug);
                    }
                    if (list.Count > 0) cfg.Markets = list;
                }
                else if (key == "last_updated")
                {
                    long v; if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) cfg.LastUpdatedUnix = v;
                }
                else if (key == "last_items")
                {
                    int v; if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) cfg.LastItemCount = v;
                }
                else if (key == "last_sent")
                {
                    int v; if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) cfg.LastBytesSent = v;
                }
                else if (key == "last_recv")
                {
                    int v; if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) cfg.LastBytesReceived = v;
                }
                else if (key == "last_written")
                {
                    cfg.LastWrittenPath = val;
                }
                else if (key == "last_markets_key")
                {
                    cfg.LastWrittenMarketsKey = val;
                }
                else if (key == "task_installed")
                {
                    cfg.TaskRegistered = (val == "1" || string.Equals(val, "true", StringComparison.OrdinalIgnoreCase));
                }
                else if (key == "start_with_windows")
                {
                    cfg.StartWithWindows = (val == "1" || string.Equals(val, "true", StringComparison.OrdinalIgnoreCase));
                }
                else if (key.StartsWith("etag.", StringComparison.Ordinal))
                {
                    string mKey = key.Substring(5);
                    if (!string.IsNullOrEmpty(mKey) && !string.IsNullOrEmpty(val))
                        cfg.MarketETags[mKey] = val;
                }
            }

            string reqPath = Path.Combine(dir, "last-request.txt");
            if (File.Exists(reqPath))
                cfg.LastRequestText = File.ReadAllText(reqPath, Encoding.UTF8);

            if (string.IsNullOrEmpty(cfg.WowForeverFolder))
                cfg.WowForeverFolder = DetectWowForeverFolder();

            return cfg;
        }

        public void Save(string dataDir = null)
        {
            string dir = dataDir ?? GetDefaultDataDirectory();
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "settings.ini");

            var sb = new StringBuilder();
            sb.Append("wow_folder=").Append(WowForeverFolder ?? string.Empty).Append('\n');
            sb.Append("region=").Append(StrictJson.IsSafeRegion(Region) ? Region : "us").Append('\n');
            sb.Append("run_mode=").Append(RunModes.Normalize(RunMode)).Append('\n');
            sb.Append("markets=").Append(string.Join(",", Markets.ToArray())).Append('\n');
            sb.Append("last_updated=").Append(LastUpdatedUnix.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("last_items=").Append(LastItemCount.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("last_sent=").Append(LastBytesSent.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("last_recv=").Append(LastBytesReceived.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("last_written=").Append(LastWrittenPath ?? string.Empty).Append('\n');
            sb.Append("last_markets_key=").Append(LastWrittenMarketsKey ?? string.Empty).Append('\n');
            sb.Append("task_installed=").Append(TaskRegistered ? "1" : "0").Append('\n');
            sb.Append("start_with_windows=").Append(StartWithWindows ? "1" : "0").Append('\n');

            foreach (var kv in MarketETags)
            {
                if (!string.IsNullOrEmpty(kv.Value))
                    sb.Append("etag.").Append(kv.Key).Append('=').Append(kv.Value).Append('\n');
            }

            var utf8NoBom = new UTF8Encoding(false);
            File.WriteAllText(path, sb.ToString(), utf8NoBom);

            if (!string.IsNullOrEmpty(LastRequestText))
                File.WriteAllText(Path.Combine(dir, "last-request.txt"), LastRequestText, utf8NoBom);
        }

        public static void AppendActivityLog(string dataDir, IList<string> lines, int maxKeep = 80)
        {
            string dir = dataDir ?? GetDefaultDataDirectory();
            Directory.CreateDirectory(dir);
            string logPath = Path.Combine(dir, "activity.log");

            var all = new List<string>();
            if (lines != null)
            {
                for (int i = 0; i < lines.Count; i++)
                    all.Add(lines[i]);
            }
            if (File.Exists(logPath))
            {
                string[] existing = File.ReadAllLines(logPath, Encoding.UTF8);
                for (int i = 0; i < existing.Length && all.Count < maxKeep; i++)
                    all.Add(existing[i]);
            }
            File.WriteAllLines(logPath, all.ToArray(), new UTF8Encoding(false));
        }

        public static string[] ReadActivityLog(string dataDir = null)
        {
            string dir = dataDir ?? GetDefaultDataDirectory();
            string logPath = Path.Combine(dir, "activity.log");
            if (!File.Exists(logPath))
                return new string[0];
            return File.ReadAllLines(logPath, Encoding.UTF8);
        }
    }
}
