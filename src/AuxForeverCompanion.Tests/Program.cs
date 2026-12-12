using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AuxForeverCompanion.Core;

namespace AuxForeverCompanion.Tests
{
    internal sealed class FakeHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; }
        public List<HttpRequestMessage> Seen { get; private set; }

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            Responder = responder;
            Seen = new List<HttpRequestMessage>();
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add(request);
            return Task.FromResult(Responder(request));
        }
    }

    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static void Assert(bool condition, string message)
        {
            if (!condition)
                throw new Exception("Assertion failed: " + message);
        }

        private static void AssertThrows<TEx>(Action action, string message) where TEx : Exception
        {
            try
            {
                action();
            }
            catch (TEx)
            {
                return;
            }
            throw new Exception("Expected " + typeof(TEx).Name + ": " + message);
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("  PASS  " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("  FAIL  " + name + " -> " + ex.Message);
            }
        }

        public static int Main()
        {
            Console.WriteLine("Running AuxForeverCompanion.Core security and unit tests...");

            Run("StrictJson parses valid market snapshot", () =>
            {
                string json = "{\"v\":1,\"r\":\"us\",\"m\":\"normal-alliance\",\"h\":111,\"u\":1796026500,\"n\":2,\"i\":{\"2589\":[23,22,24,14820,14],\"2770\":[48,45,51,8940,7]}}";
                var snap = StrictJson.ParseMarketSnapshot(json, "us", "normal-alliance");
                Assert(snap.ItemCount == 2, "item count");
                Assert(snap.Items[0].ItemId == 2589 && snap.Items[0].MarketCopper == 23 && snap.Items[0].HistoryDays == 14, "first item");
                Assert(snap.Items[1].ItemId == 2770 && snap.Items[1].UsualCopper == 51, "second item");
            });

            Run("StrictJson rejects Lua injection strings in prices", () =>
            {
                string malicious = "{\"v\":1,\"r\":\"us\",\"m\":\"normal-alliance\",\"h\":111,\"u\":1796026500,\"n\":1,\"i\":{\"2589\":[\"SendMail('thief')\",22,24,10,1]}}";
                AssertThrows<InvalidDataException>(() => StrictJson.ParseMarketSnapshot(malicious, "us", "normal-alliance"), "lua string in price array");
            });

            Run("StrictJson rejects unsafe market slug injection", () =>
            {
                string malicious = "{\"v\":1,\"r\":\"us\",\"m\":\"x\\\"]=nil;SendMail();[\\\"y\",\"h\":111,\"u\":1796026500,\"n\":0,\"i\":{}}";
                AssertThrows<InvalidDataException>(() => StrictJson.ParseMarketSnapshot(malicious, "us", null), "malicious market slug");
            });

            Run("StrictJson rejects floats, negative prices, and count mismatch", () =>
            {
                string badFloat = "{\"v\":1,\"r\":\"us\",\"m\":\"normal-alliance\",\"h\":111,\"u\":1796026500,\"n\":1,\"i\":{\"2589\":[23.5,22,24,10,1]}}";
                AssertThrows<InvalidDataException>(() => StrictJson.ParseMarketSnapshot(badFloat, "us", "normal-alliance"), "float");

                string badNeg = "{\"v\":1,\"r\":\"us\",\"m\":\"normal-alliance\",\"h\":111,\"u\":1796026500,\"n\":1,\"i\":{\"2589\":[-5,22,24,10,1]}}";
                AssertThrows<InvalidDataException>(() => StrictJson.ParseMarketSnapshot(badNeg, "us", "normal-alliance"), "negative price");

                string badCount = "{\"v\":1,\"r\":\"us\",\"m\":\"normal-alliance\",\"h\":111,\"u\":1796026500,\"n\":99,\"i\":{\"2589\":[23,22,24,10,1]}}";
                AssertThrows<InvalidDataException>(() => StrictJson.ParseMarketSnapshot(badCount, "us", "normal-alliance"), "count mismatch");
            });

            Run("StrictJson parses manifest with multiple regions", () =>
            {
                string manifest = "{\"v\":1,\"u\":1796026500,\"regions\":{\"us\":{\"normal-alliance\":{\"label\":\"Normal - Alliance\",\"ruleset\":\"normal\",\"faction\":\"alliance\",\"house\":111,\"u\":1796026500,\"n\":100}},\"eu\":{\"pvp-horde\":{\"label\":\"PvP - Horde\",\"ruleset\":\"pvp\",\"faction\":\"horde\",\"house\":113,\"u\":1796026500,\"n\":200}}}}";
                var parsed = StrictJson.ParseManifest(manifest);
                Assert(parsed.Regions.Count == 2, "2 regions");
                Assert(parsed.Regions["us"][0].Slug == "normal-alliance", "us market");
                Assert(parsed.Regions["eu"][0].HouseId == 113, "eu house");
            });

            Run("PriceFetcher enforces strict host and prefix allowlist", () =>
            {
                PriceFetcher.ValidateUrl(PriceFetcher.BuildManifestUrl());
                PriceFetcher.ValidateUrl(PriceFetcher.BuildMarketUrl("us", "normal-alliance"));

                AssertThrows<InvalidOperationException>(() => PriceFetcher.ValidateUrl("https://evil.example.com/us/normal-alliance.json"), "evil host");
                AssertThrows<InvalidOperationException>(() => PriceFetcher.ValidateUrl("http://raw.githubusercontent.com/TylerHampton/aux-forever-companion/data/index.json"), "plain http");
                AssertThrows<InvalidOperationException>(() => PriceFetcher.ValidateUrl(PriceFetcher.AllowedPrefix + "../main/README.md"), "path traversal");
                AssertThrows<InvalidOperationException>(() => PriceFetcher.ValidateUrl(PriceFetcher.AllowedPrefix + "index.json?leak=secret"), "query string");
            });

            Run("PriceFetcher blocks HTTP redirects and records exact GET bytes", () =>
            {
                var redirectHandler = new FakeHandler(req => new HttpResponseMessage(HttpStatusCode.Found));
                using (var fetcher = new PriceFetcher(redirectHandler))
                {
                    AssertThrows<InvalidOperationException>(() =>
                        fetcher.GetAsync(PriceFetcher.BuildManifestUrl()).GetAwaiter().GetResult(),
                        "redirect must throw");
                }

                var okHandler = new FakeHandler(req =>
                {
                    Assert(req.Method == HttpMethod.Get, "GET only");
                    var msg = new HttpResponseMessage(HttpStatusCode.OK);
                    msg.Content = new StringContent("{\"v\":1}", Encoding.UTF8, "application/json");
                    msg.Headers.ETag = new EntityTagHeaderValue("\"abc123\"");
                    return msg;
                });
                using (var fetcher = new PriceFetcher(okHandler))
                {
                    var r = fetcher.GetAsync(PriceFetcher.BuildMarketUrl("us", "normal-alliance"), "\"old\"").GetAwaiter().GetResult();
                    Assert(r.BytesSent > 100 && r.BytesSent < 400, "reasonable GET header size");
                    Assert(r.RawRequestText.StartsWith("GET /TylerHampton/aux-forever-companion/data/us/normal-alliance.json HTTP/1.1", StringComparison.Ordinal), "exact GET line");
                    Assert(r.RawRequestText.IndexOf("If-None-Match: \"old\"", StringComparison.Ordinal) >= 0, "ETag header captured");
                    Assert(r.ETag == "\"abc123\"", "returned ETag");
                }
            });

            Run("LuaWriter refuses WTF and SavedVariables paths", () =>
            {
                AssertThrows<InvalidOperationException>(() => LuaWriter.ResolveTargetAddonDirectory(@"C:\Games\WoW\_forever_\WTF"), "WTF rejected");
                AssertThrows<InvalidOperationException>(() => LuaWriter.ResolveTargetAddonDirectory(@"C:\Games\WoW\_forever_\WTF\Account\123\SavedVariables"), "SavedVariables rejected");
            });

            Run("SyncEngine writes valid prices.lua, handles 304, and persists logs", () =>
            {
                string tmpRoot = Path.Combine(Path.GetTempPath(), "aux_comp_test_" + Guid.NewGuid().ToString("N"));
                string wowDir = Path.Combine(tmpRoot, "_forever_");
                string dataDir = Path.Combine(tmpRoot, "appdata");
                Directory.CreateDirectory(wowDir);

                try
                {
                    string sampleJson = "{\"v\":1,\"r\":\"us\",\"m\":\"normal-alliance\",\"h\":111,\"u\":1796026500,\"n\":2,\"i\":{\"2589\":[23,22,24,14820,14],\"2770\":[48,45,51,8940,7]}}";
                    int calls = 0;
                    var handler = new FakeHandler(req =>
                    {
                        calls++;
                        if (calls == 2)
                        {
                            return new HttpResponseMessage(HttpStatusCode.NotModified);
                        }
                        var msg = new HttpResponseMessage(HttpStatusCode.OK);
                        msg.Content = new StringContent(sampleJson, Encoding.UTF8, "application/json");
                        msg.Headers.ETag = new EntityTagHeaderValue("\"snap1\"");
                        return msg;
                    });

                    using (var fetcher = new PriceFetcher(handler))
                    {
                        var engine = new SyncEngine(fetcher, "1.0.0", dataDir);
                        var cfg = new AppConfig
                        {
                            WowForeverFolder = wowDir,
                            Region = "us",
                            Markets = new List<string> { "normal-alliance" },
                            RunMode = RunModes.Scheduler
                        };

                        var res1 = engine.SyncOnceAsync(cfg).GetAwaiter().GetResult();
                        Assert(res1.Success && !res1.AllNotModified, "first sync succeeds");
                        Assert(res1.TotalItems == 2, "2 items written");
                        Assert(File.Exists(res1.WrittenPath), "prices.lua exists");

                        string tocPath = Path.Combine(Path.GetDirectoryName(res1.WrittenPath), LuaWriter.TocFileName);
                        Assert(File.Exists(tocPath), "toc exists");
                        string lua = File.ReadAllText(res1.WrittenPath, Encoding.UTF8);
                        Assert(lua.IndexOf("AUX_COMPANION_DATA = {", StringComparison.Ordinal) >= 0, "lua table root");
                        Assert(lua.IndexOf("[2589] = { 23, 22, 24, 14820, 14 },", StringComparison.Ordinal) >= 0, "linen cloth line");

                        // Second run gets HTTP 304 Not Modified -> 0 bytes received, still succeeds.
                        var reloaded = AppConfig.Load(dataDir);
                        Assert(reloaded.MarketETags["us/normal-alliance"] == "\"snap1\"", "ETag persisted");
                        Assert(reloaded.LastWrittenMarketsKey == "us:normal-alliance", "LastWrittenMarketsKey persisted");
                        var res2 = engine.SyncOnceAsync(reloaded).GetAwaiter().GetResult();
                        Assert(res2.Success && res2.AllNotModified && res2.TotalBytesReceived == 0, "304 handled cleanly");

                        // Switching to another market and back must NOT skip via stale ETag when prices.lua holds a different market.
                        reloaded.LastWrittenMarketsKey = "us:pvp-horde";
                        var res3 = engine.SyncOnceAsync(reloaded).GetAwaiter().GetResult();
                        Assert(res3.Success && !res3.AllNotModified, "market switch bypasses stale 304 and rewrites prices.lua");
                        Assert(reloaded.LastWrittenMarketsKey == "us:normal-alliance", "LastWrittenMarketsKey restored after rewrite");

                        string[] logLines = AppConfig.ReadActivityLog(dataDir);
                        Assert(logLines.Length >= 4, "activity log persisted");
                    }
                }
                finally
                {
                    if (Directory.Exists(tmpRoot))
                        Directory.Delete(tmpRoot, true);
                }
            });

            Run("SelfVerifier computes known SHA-256", () =>
            {
                string tmpFile = Path.Combine(Path.GetTempPath(), "aux_sha_" + Guid.NewGuid().ToString("N") + ".txt");
                try
                {
                    File.WriteAllBytes(tmpFile, new byte[0]);
                    string hash = SelfVerifier.ComputeFileSha256(tmpFile);
                    Assert(hash == "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", "empty file sha256");
                    Assert(SelfVerifier.BuildVirusTotalUrl(hash).EndsWith(hash, StringComparison.Ordinal), "vt url");
                }
                finally
                {
                    if (File.Exists(tmpFile)) File.Delete(tmpFile);
                }
            });

            Run("AppConfig defaults to System Tray and never defaults to Windows Task Scheduler", () =>
            {
                var fresh = new AppConfig();
                Assert(fresh.RunMode == RunModes.Tray, "default run mode is tray");
                Assert(RunModes.Normalize(null) == RunModes.Tray, "null normalizes to tray");
                Assert(RunModes.Normalize("unknown") == RunModes.Tray, "unknown normalizes to tray");
                Assert(RunModes.Normalize("manual") == RunModes.Manual, "manual preserved");
                Assert(RunModes.Normalize("scheduler") == RunModes.Scheduler, "opt-in scheduler preserved");
            });

            Run("TaskSchedulerHelper never requests elevated privileges", () =>
            {
                string args = TaskSchedulerHelper.BuildCreateArguments(@"C:\Tools\auxForeverCompanion.exe");
                Assert(args.IndexOf("/RL HIGHEST", StringComparison.OrdinalIgnoreCase) < 0, "never uses highest privileges");
                Assert(args.IndexOf("--once", StringComparison.Ordinal) >= 0, "runs headless --once");
                Assert(args.IndexOf(TaskSchedulerHelper.TaskName, StringComparison.Ordinal) >= 0, "task name present");
                Assert(TaskSchedulerHelper.BuildDeleteArguments().IndexOf(TaskSchedulerHelper.TaskName, StringComparison.Ordinal) >= 0, "delete args reference task name");
            });

            Run("StartupHelper builds quoted --minimized user-level command and rejects unsafe paths", () =>
            {
                string exe = @"C:\Users\Player\Documents\auxForeverCompanion.exe";
                string cmd = StartupHelper.BuildStartupCommand(exe);
                Assert(cmd == "\"C:\\Users\\Player\\Documents\\auxForeverCompanion.exe\" --minimized", "quoted command with --minimized");
                Assert(StartupHelper.MatchesStartupCommand(cmd, exe), "exact match");
                Assert(StartupHelper.MatchesStartupCommand(cmd.ToUpperInvariant(), exe), "case-insensitive path match");
                Assert(!StartupHelper.MatchesStartupCommand(cmd, @"D:\Other\auxForeverCompanion.exe"), "detects moved executable");

                string remove = StartupHelper.BuildManualRemoveCommand();
                Assert(remove.IndexOf("HKCU\\", StringComparison.OrdinalIgnoreCase) >= 0, "strictly user-level HKCU");
                Assert(remove.IndexOf("HKLM\\", StringComparison.OrdinalIgnoreCase) < 0, "never touches HKLM");
                Assert(remove.IndexOf(StartupHelper.RegistryValueName, StringComparison.Ordinal) >= 0, "names registry value");

                AssertThrows<ArgumentException>(() => StartupHelper.BuildStartupCommand(""), "empty path rejected");
                AssertThrows<ArgumentException>(() => StartupHelper.BuildStartupCommand("C:\\bad\"quote.exe"), "embedded quote rejected");
                AssertThrows<ArgumentException>(() => StartupHelper.BuildStartupCommand("C:\\bad\nline.exe"), "newline rejected");

                Assert(StartupHelper.IsMinimizedArg(new[] { "--minimized" }), "detects --minimized");
                Assert(StartupHelper.IsMinimizedArg(new[] { "--MINIMIZED" }), "case-insensitive --minimized");
                Assert(!StartupHelper.IsMinimizedArg(new[] { "--once" }), "--once is not --minimized");
                Assert(StartupHelper.IsOnceArg(new[] { "--once" }), "detects --once");
                Assert(!StartupHelper.IsOnceArg(null), "handles null args");
            });

            Run("AppConfig defaults StartWithWindows to false and persists changes", () =>
            {
                var fresh = new AppConfig();
                Assert(!fresh.StartWithWindows, "StartWithWindows must default to false (opt-in)");

                string tmpDir = Path.Combine(Path.GetTempPath(), "aux_cfg_startup_" + Guid.NewGuid().ToString("N"));
                try
                {
                    fresh.StartWithWindows = true;
                    fresh.Save(tmpDir);
                    var loaded = AppConfig.Load(tmpDir);
                    Assert(loaded.StartWithWindows, "StartWithWindows=true persisted");

                    loaded.StartWithWindows = false;
                    loaded.Save(tmpDir);
                    var reloaded = AppConfig.Load(tmpDir);
                    Assert(!reloaded.StartWithWindows, "StartWithWindows=false persisted");
                }
                finally
                {
                    if (Directory.Exists(tmpDir))
                        Directory.Delete(tmpDir, true);
                }
            });

            Run("SystemPaths resolves System32 executables and rejects unsafe names", () =>
            {
                string resolved = SystemPaths.ResolveSystem32Exe("schtasks.exe", @"C:\Windows\System32");
                Assert(resolved == Path.Combine(@"C:\Windows\System32", "schtasks.exe"), "resolves under System32");
                AssertThrows<ArgumentException>(() => SystemPaths.ResolveSystem32Exe(""), "empty name rejected");
                AssertThrows<ArgumentException>(() => SystemPaths.ResolveSystem32Exe(@"..\schtasks.exe"), "traversal rejected");
                AssertThrows<ArgumentException>(() => SystemPaths.ResolveSystem32Exe(@"C:\evil\schtasks.exe"), "full path rejected");
                AssertThrows<ArgumentException>(() => SystemPaths.ResolveSystem32Exe("script.bat"), "non-exe rejected");
            });

            Run("TaskSchedulerHelper rejects quotes, newlines, and overly long paths", () =>
            {
                AssertThrows<ArgumentException>(() => TaskSchedulerHelper.BuildCreateArguments("C:\\bad\"quote.exe"), "quote rejected");
                AssertThrows<ArgumentException>(() => TaskSchedulerHelper.BuildCreateArguments("C:\\bad\nline.exe"), "newline rejected");
                AssertThrows<ArgumentException>(() => TaskSchedulerHelper.BuildCreateArguments("C:\\bad\rline.exe"), "cr rejected");
                string tooLong = "C:\\" + new string('a', 260) + ".exe";
                AssertThrows<ArgumentException>(() => TaskSchedulerHelper.BuildCreateArguments(tooLong), "over 261 chars rejected");
                var res = TaskSchedulerHelper.EnableHourlyTask(tooLong);
                Assert(!res.Ok, "EnableHourlyTask returns failure on invalid path");
            });

            Run("SelfVerifier builds literal single-quoted PowerShell command and enforces URL allowlist", () =>
            {
                string trickyPath = @"C:\Users\O'Brien\Test$(calc)\[1]\auxForeverCompanion.exe";
                string cmd = SelfVerifier.BuildPowerShellHashCommand(trickyPath);
                Assert(cmd.IndexOf("-LiteralPath '", StringComparison.Ordinal) >= 0, "uses single-quoted -LiteralPath");
                Assert(cmd.IndexOf("O''Brien", StringComparison.Ordinal) >= 0, "escapes embedded single quote");
                Assert(cmd.IndexOf('"') < 0, "never uses double quotes that expand $()");

                Assert(SelfVerifier.IsSafeExternalUrl(SelfVerifier.RepoUrl), "github repo allowed");
                Assert(SelfVerifier.IsSafeExternalUrl(SelfVerifier.BuildVirusTotalUrl("abcdef")), "virustotal allowed");
                Assert(!SelfVerifier.IsSafeExternalUrl("http://github.com/TylerHampton/aux-forever-companion"), "http blocked");
                Assert(!SelfVerifier.IsSafeExternalUrl("file:///C:/Windows/System32/calc.exe"), "file scheme blocked");
                Assert(!SelfVerifier.IsSafeExternalUrl("https://evil.example/aux"), "unknown host blocked");
                Assert(!SelfVerifier.IsSafeExternalUrl("https://github.com@evil.example/aux"), "userinfo blocked");
                Assert(!SelfVerifier.IsSafeExternalUrl("https://github.com:8443/aux"), "custom port blocked");
            });

            Run("LuaWriter validates prices.lua path and allows unrelated WTF prefixes", () =>
            {
                string validPath = Path.Combine(Path.Combine(Path.Combine(Path.Combine(Path.GetTempPath(), "_forever_"), "Interface"), "AddOns"), Path.Combine("auxForever_AppData", "prices.lua"));
                Assert(LuaWriter.IsSafePricesFilePath(validPath), "valid prices.lua path accepted");
                Assert(!LuaWriter.IsSafePricesFilePath(Path.Combine(Path.GetTempPath(), "win.ini")), "unrelated file rejected");
                Assert(!LuaWriter.IsSafePricesFilePath(Path.Combine(Path.Combine(Path.Combine(Path.GetTempPath(), "WTF"), "Interface"), Path.Combine("AddOns", Path.Combine("auxForever_AppData", "prices.lua")))), "WTF path rejected");
                Assert(!LuaWriter.IsSafePricesFilePath(validPath + "\" /p"), "quote in path rejected");

                // Folder whose username happens to start with WTF must not be falsely blocked.
                string okUserDir = Path.Combine(Path.Combine(Path.GetTempPath(), "WTFPlayer"), "_forever_");
                string target = LuaWriter.ResolveTargetAddonDirectory(okUserDir);
                Assert(target.EndsWith("auxForever_AppData", StringComparison.Ordinal), "WTFPlayer prefix allowed");
            });

            Run("SyncEngine logs manifest fetch and rejects non-WoW target folders before network calls", () =>
            {
                string tmpRoot = Path.Combine(Path.GetTempPath(), "aux_comp_sec_" + Guid.NewGuid().ToString("N"));
                string badFolder = Path.Combine(tmpRoot, "NotWowFolder");
                string dataDir = Path.Combine(tmpRoot, "appdata");
                Directory.CreateDirectory(badFolder);

                try
                {
                    int httpCalls = 0;
                    string manifestJson = "{\"v\":1,\"u\":1796026500,\"regions\":{\"us\":{\"normal-alliance\":{\"label\":\"Normal - Alliance\",\"ruleset\":\"normal\",\"faction\":\"alliance\",\"house\":111,\"u\":1796026500,\"n\":100}}}}";
                    var handler = new FakeHandler(req =>
                    {
                        httpCalls++;
                        var msg = new HttpResponseMessage(HttpStatusCode.OK);
                        msg.Content = new StringContent(manifestJson, Encoding.UTF8, "application/json");
                        return msg;
                    });

                    using (var fetcher = new PriceFetcher(handler))
                    {
                        var engine = new SyncEngine(fetcher, "1.0.2", dataDir);
                        var badCfg = new AppConfig
                        {
                            WowForeverFolder = badFolder,
                            Region = "us",
                            Markets = new List<string> { "normal-alliance" }
                        };

                        var failRes = engine.SyncOnceAsync(badCfg).GetAwaiter().GetResult();
                        Assert(!failRes.Success, "non-WoW folder rejected");
                        Assert(httpCalls == 0, "no network request made for invalid folder");

                        // Manifest fetch must be logged in ActivityLog and recorded in LastRequestText when empty.
                        var manifest = engine.FetchManifestAsync(badCfg).GetAwaiter().GetResult();
                        Assert(manifest.Regions.ContainsKey("us"), "manifest parsed");
                        Assert(badCfg.LastBytesSent > 0, "manifest request bytes recorded");
                        Assert(badCfg.LastRequestText.IndexOf("/index.json", StringComparison.Ordinal) >= 0, "manifest request captured");
                        string[] logLines = AppConfig.ReadActivityLog(dataDir);
                        bool foundManifestLog = false;
                        for (int i = 0; i < logLines.Length; i++)
                        {
                            if (logLines[i].IndexOf("index.json", StringComparison.Ordinal) >= 0 &&
                                logLines[i].IndexOf("[market list]", StringComparison.Ordinal) >= 0)
                                foundManifestLog = true;
                        }
                        Assert(foundManifestLog, "manifest GET recorded in activity log");
                    }
                }
                finally
                {
                    if (Directory.Exists(tmpRoot))
                        Directory.Delete(tmpRoot, true);
                }
            });

            Run("StrictJson validates SemVer, compares versions, and parses optional app_version cleanly", () =>
            {
                Assert(StrictJson.IsSafeSemVer("1.0.3"), "valid semver accepted");
                Assert(!StrictJson.IsSafeSemVer("v1.0.3"), "leading v rejected by strict IsSafeSemVer");
                Assert(!StrictJson.IsSafeSemVer("1.0.3-evil"), "suffix rejected");
                Assert(!StrictJson.IsSafeSemVer("1.0"), "two-part version rejected");
                Assert(!StrictJson.IsSafeSemVer(null), "null rejected");

                Assert(StrictJson.IsNewerVersion("1.0.2", "1.0.3"), "patch bump is newer");
                Assert(StrictJson.IsNewerVersion("1.0.2", "1.0.10"), "numeric patch 10 > 2");
                Assert(StrictJson.IsNewerVersion("1.0.9", "1.1.0"), "minor bump is newer");
                Assert(StrictJson.IsNewerVersion("1.9.9", "2.0.0"), "major bump is newer");
                Assert(!StrictJson.IsNewerVersion("1.0.3", "1.0.3"), "same version not newer");
                Assert(!StrictJson.IsNewerVersion("1.0.3", "1.0.2"), "older version not newer");
                Assert(!StrictJson.IsNewerVersion("1.0.3", "bad"), "invalid candidate ignored");

                string withVer = "{\"v\":1,\"u\":1796026500,\"app_version\":\"1.0.4\",\"regions\":{}}";
                var parsedWith = StrictJson.ParseManifest(withVer);
                Assert(parsedWith.LatestAppVersion == "1.0.4", "optional app_version parsed");

                string withoutVer = "{\"v\":1,\"u\":1796026500,\"regions\":{}}";
                var parsedWithout = StrictJson.ParseManifest(withoutVer);
                Assert(parsedWithout.LatestAppVersion == null, "missing app_version leaves null");

                string badVer = "{\"v\":1,\"u\":1796026500,\"app_version\":\"1.0.4; calc.exe\",\"regions\":{}}";
                var parsedBad = StrictJson.ParseManifest(badVer);
                Assert(parsedBad.LatestAppVersion == null, "malformed app_version ignored cleanly without failing sync");
            });

            Run("SelfVerifier.BuildReleaseTagUrl builds allowlisted release links with fallback", () =>
            {
                string tagUrl = SelfVerifier.BuildReleaseTagUrl("1.0.4");
                Assert(tagUrl == "https://github.com/TylerHampton/aux-forever-companion/releases/tag/v1.0.4", "exact tag url");
                Assert(SelfVerifier.IsSafeExternalUrl(tagUrl), "tag url passes external allowlist");

                string fallback = SelfVerifier.BuildReleaseTagUrl("bad/../../url");
                Assert(fallback == SelfVerifier.ReleasesUrl, "unsafe version falls back to releases page");
                Assert(SelfVerifier.IsSafeExternalUrl(fallback), "fallback url passes allowlist");

                Assert(StrictJson.IsNewerVersion("1.0.4", "1.0.5"), "1.0.5 is newer than 1.0.4");
                Assert(!StrictJson.IsNewerVersion("1.0.4", "1.0.4"), "same 1.0.4 version not newer");
                Assert(!StrictJson.IsNewerVersion("1.0.4", "1.0.3"), "1.0.3 not newer than 1.0.4");
            });

            Console.WriteLine("Done: " + _passed + " passed, " + _failed + " failed.");
            return _failed == 0 ? 0 : 1;
        }
    }
}
