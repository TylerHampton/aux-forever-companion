using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AuxForeverCompanion.Core
{
    public sealed class SyncOutcome
    {
        public bool Success { get; set; }
        public bool AllNotModified { get; set; }
        public int TotalBytesSent { get; set; }
        public int TotalBytesReceived { get; set; }
        public int TotalItems { get; set; }
        public long NewestSnapshotUnix { get; set; }
        public long ElapsedMs { get; set; }
        public string WrittenPath { get; set; }
        public string CombinedRequestText { get; set; }
        public List<string> LogLines { get; set; }
        public string ErrorMessage { get; set; }
    }

    /// <summary>
    /// Orchestrates one download, strict integer validation, and atomic prices.lua write.
    /// Shared identically by the GUI button and headless `--once` Task Scheduler mode.
    /// </summary>
    public sealed class SyncEngine
    {
        private readonly PriceFetcher _fetcher;
        private readonly string _appVersion;
        private readonly string _dataDir;

        public SyncEngine(PriceFetcher fetcher, string appVersion = "1.0.0", string dataDir = null)
        {
            _fetcher = fetcher ?? throw new ArgumentNullException("fetcher");
            _appVersion = appVersion;
            _dataDir = dataDir ?? AppConfig.GetDefaultDataDirectory();
        }

        public async Task<ManifestData> FetchManifestAsync(CancellationToken ct = default(CancellationToken))
        {
            return await FetchManifestAsync(null, ct).ConfigureAwait(false);
        }

        public async Task<ManifestData> FetchManifestAsync(AppConfig config, CancellationToken ct = default(CancellationToken))
        {
            string url = PriceFetcher.BuildManifestUrl();
            var receipt = await _fetcher.GetAsync(url, null, ct).ConfigureAwait(false);
            var manifest = StrictJson.ParseManifest(receipt.Body);

            string ts = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            var logs = new List<string>
            {
                "[" + ts + "] GET " + url + " (sent " + receipt.BytesSent + " B, recv " + FormatBytes(receipt.BytesReceived) + ") [market list]"
            };
            try { AppConfig.AppendActivityLog(_dataDir, logs); } catch { }

            if (config != null && config.LastBytesSent == 0 && string.IsNullOrEmpty(config.LastRequestText))
            {
                config.LastBytesSent = receipt.BytesSent;
                config.LastRequestText = receipt.RawRequestText.TrimEnd('\r', '\n') + "\n\n(empty body)\n";
                try { config.Save(_dataDir); } catch { }
            }

            return manifest;
        }

        public async Task<SyncOutcome> SyncOnceAsync(
            AppConfig config,
            bool forceRefresh = false,
            Action<int, string> progress = null,
            CancellationToken ct = default(CancellationToken))
        {
            var sw = Stopwatch.StartNew();
            var logs = new List<string>();
            var reqBuilder = new StringBuilder();
            string ts = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

            if (config == null)
                throw new ArgumentNullException("config");
            if (string.IsNullOrWhiteSpace(config.WowForeverFolder))
                return Fail(logs, sw, "Select your WoW Forever folder first.");
            if (config.Markets == null || config.Markets.Count == 0)
                return Fail(logs, sw, "Select at least one auction house market.");

            try
            {
                // Verify target directory is safe and looks like a WoW Forever folder before making any network call.
                string targetAddonDir = LuaWriter.ResolveTargetAddonDirectory(config.WowForeverFolder);
                if (!AppConfig.IsValidWowForeverFolder(config.WowForeverFolder))
                    return Fail(logs, sw, "Selected folder does not look like a WoW Forever folder (_forever_ or containing Interface\\AddOns).");
                string expectedPricesFile = Path.Combine(targetAddonDir, LuaWriter.PricesFileName);
                bool pricesFileExists = File.Exists(expectedPricesFile);

                int totalSent = 0;
                int totalRecv = 0;
                int unchangedCount = 0;
                var snapshots = new List<MarketSnapshot>();
                var newETags = new Dictionary<string, string>(config.MarketETags, StringComparer.Ordinal);

                string currentMarketsKey = config.GetCurrentMarketsKey();
                bool sameMarketsWritten = string.Equals(config.LastWrittenMarketsKey, currentMarketsKey, StringComparison.Ordinal);

                // Only use 304 Not Modified when prices.lua already holds this exact single market;
                // switching regions or markets always downloads and rewrites prices.lua cleanly.
                bool useETags = !forceRefresh && pricesFileExists && sameMarketsWritten && config.Markets.Count == 1;

                for (int i = 0; i < config.Markets.Count; i++)
                {
                    string slug = config.Markets[i];
                    string url = PriceFetcher.BuildMarketUrl(config.Region, slug);
                    string cacheKey = config.Region + "/" + slug;
                    string etag = null;
                    if (useETags)
                        config.MarketETags.TryGetValue(cacheKey, out etag);

                    int pct = 10 + (int)(50.0 * i / Math.Max(1, config.Markets.Count));
                    if (progress != null)
                        progress(pct, "GET " + config.Region + "/" + slug + ".json...");

                    var receipt = await _fetcher.GetAsync(url, etag, ct).ConfigureAwait(false);
                    totalSent += receipt.BytesSent;
                    totalRecv += receipt.BytesReceived;

                    if (reqBuilder.Length > 0)
                        reqBuilder.Append("---\n");
                    reqBuilder.Append(receipt.RawRequestText.TrimEnd('\r', '\n')).Append('\n');
                    reqBuilder.Append("\n(empty body)\n");

                    if (receipt.NotModified)
                    {
                        unchangedCount++;
                        logs.Add("[" + ts + "] GET " + url + " (sent " + receipt.BytesSent + " B, 304 unchanged)");
                        continue;
                    }

                    logs.Add("[" + ts + "] GET " + url + " (sent " + receipt.BytesSent + " B, recv " + FormatBytes(receipt.BytesReceived) + ")");

                    if (progress != null)
                        progress(65, "Validating numeric fields for " + slug + "...");

                    var snap = StrictJson.ParseMarketSnapshot(receipt.Body, config.Region, slug);
                    snapshots.Add(snap);
                    if (!string.IsNullOrEmpty(receipt.ETag))
                        newETags[cacheKey] = receipt.ETag;

                    logs.Add("[" + ts + "] VALID " + snap.ItemCount.ToString("N0", CultureInfo.InvariantCulture) + " items parsed (all integers verified)");
                }

                if (unchangedCount == config.Markets.Count && pricesFileExists && sameMarketsWritten)
                {
                    sw.Stop();
                    logs.Add("[" + ts + "] DONE Prices already match latest hourly snapshot (" + FormatSeconds(sw.ElapsedMilliseconds) + ")");
                    config.LastBytesSent = totalSent;
                    config.LastBytesReceived = 0;
                    config.LastRequestText = reqBuilder.ToString();
                    config.Save(_dataDir);
                    AppConfig.AppendActivityLog(_dataDir, logs);

                    return new SyncOutcome
                    {
                        Success = true,
                        AllNotModified = true,
                        TotalBytesSent = totalSent,
                        TotalBytesReceived = 0,
                        TotalItems = config.LastItemCount,
                        NewestSnapshotUnix = config.LastUpdatedUnix,
                        ElapsedMs = sw.ElapsedMilliseconds,
                        WrittenPath = expectedPricesFile,
                        CombinedRequestText = reqBuilder.ToString(),
                        LogLines = logs
                    };
                }

                if (progress != null)
                    progress(85, "Writing " + LuaWriter.AddonFolderName + "\\" + LuaWriter.PricesFileName + "...");

                var writeRes = LuaWriter.WriteAddonFiles(config.WowForeverFolder, config.Region, snapshots, _appVersion);

                long newest = 0;
                for (int i = 0; i < snapshots.Count; i++)
                {
                    if (snapshots[i].UpdatedUnix > newest)
                        newest = snapshots[i].UpdatedUnix;
                }

                sw.Stop();
                logs.Add("[" + ts + "] WRITE " + writeRes.PricesPath + " (" + FormatBytes((int)Math.Min(int.MaxValue, writeRes.BytesWritten)) + ")");
                logs.Add("[" + ts + "] DONE " + FormatSeconds(sw.ElapsedMilliseconds));

                config.MarketETags = newETags;
                config.LastUpdatedUnix = newest > 0 ? newest : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                config.LastItemCount = writeRes.TotalItems;
                config.LastBytesSent = totalSent;
                config.LastBytesReceived = totalRecv;
                config.LastRequestText = reqBuilder.ToString();
                config.LastWrittenPath = writeRes.PricesPath;
                config.LastWrittenMarketsKey = currentMarketsKey;
                config.Save(_dataDir);
                AppConfig.AppendActivityLog(_dataDir, logs);

                if (progress != null)
                    progress(100, "Done.");

                return new SyncOutcome
                {
                    Success = true,
                    AllNotModified = false,
                    TotalBytesSent = totalSent,
                    TotalBytesReceived = totalRecv,
                    TotalItems = writeRes.TotalItems,
                    NewestSnapshotUnix = config.LastUpdatedUnix,
                    ElapsedMs = sw.ElapsedMilliseconds,
                    WrittenPath = writeRes.PricesPath,
                    CombinedRequestText = reqBuilder.ToString(),
                    LogLines = logs
                };
            }
            catch (Exception ex)
            {
                return Fail(logs, sw, ex.Message);
            }
        }

        private SyncOutcome Fail(List<string> logs, Stopwatch sw, string message)
        {
            sw.Stop();
            string ts = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            logs.Add("[" + ts + "] ERROR " + message);
            try { AppConfig.AppendActivityLog(_dataDir, logs); } catch { }
            return new SyncOutcome
            {
                Success = false,
                ElapsedMs = sw.ElapsedMilliseconds,
                LogLines = logs,
                ErrorMessage = message
            };
        }

        public static string FormatBytes(int bytes)
        {
            if (bytes < 1024)
                return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024.0)
                return kb.ToString("F0", CultureInfo.InvariantCulture) + " KB";
            return (kb / 1024.0).ToString("F1", CultureInfo.InvariantCulture) + " MB";
        }

        private static string FormatSeconds(long ms)
        {
            return (ms / 1000.0).ToString("F2", CultureInfo.InvariantCulture) + "s";
        }
    }
}
