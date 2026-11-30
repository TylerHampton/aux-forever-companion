using System;
using System.Net;
using System.Windows;
using AuxForeverCompanion.Core;

namespace AuxForeverCompanion.App
{
    public partial class App : Application
    {
        public const string AppVersion = "1.0.0";

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Ensure modern TLS 1.2 is enabled on Windows 10/11 .NET Framework 4.8.
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            bool runOnceHeadless = false;
            if (e != null && e.Args != null)
            {
                for (int i = 0; i < e.Args.Length; i++)
                {
                    if (string.Equals(e.Args[i], "--once", StringComparison.OrdinalIgnoreCase))
                    {
                        runOnceHeadless = true;
                        break;
                    }
                }
            }

            if (runOnceHeadless)
            {
                int exitCode = 0;
                try
                {
                    var config = AppConfig.Load();
                    using (var fetcher = new PriceFetcher())
                    {
                        var engine = new SyncEngine(fetcher, AppVersion);
                        var res = await engine.SyncOnceAsync(config, forceRefresh: false);
                        exitCode = res.Success ? 0 : 1;
                    }
                }
                catch
                {
                    exitCode = 1;
                }
                Shutdown(exitCode);
                return;
            }

            var mainWindow = new MainWindow();
            MainWindow = mainWindow;
            mainWindow.Show();
        }
    }
}
