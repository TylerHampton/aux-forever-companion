using System;
using System.Net;
using System.Threading;
using System.Windows;
using AuxForeverCompanion.Core;

namespace AuxForeverCompanion.App
{
    public partial class App : Application
    {
        public const string AppVersion = "1.0.0";
        private const string SingleInstanceMutexName = @"Local\auxForeverCompanion_GUI_v1";
        private const string ShowWindowEventName = @"Local\auxForeverCompanion_ShowWindow_v1";

        private Mutex _instanceMutex;
        private EventWaitHandle _showEvent;
        private RegisteredWaitHandle _waitHandle;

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

            bool createdNew;
            _instanceMutex = new Mutex(true, SingleInstanceMutexName, out createdNew);
            if (!createdNew)
            {
                // Another GUI instance is already open (likely minimized in System Tray): bring it to the front.
                try
                {
                    using (var existing = EventWaitHandle.OpenExisting(ShowWindowEventName))
                    {
                        existing.Set();
                    }
                }
                catch { }
                Shutdown(0);
                return;
            }

            var mainWindow = new MainWindow();
            MainWindow = mainWindow;
            mainWindow.Show();

            try
            {
                _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
                _waitHandle = ThreadPool.RegisterWaitForSingleObject(_showEvent, (state, timedOut) =>
                {
                    if (timedOut) return;
                    Dispatcher.BeginInvoke(new Action(() => mainWindow.RestoreFromTray()));
                }, null, Timeout.Infinite, executeOnlyOnce: false);
            }
            catch { }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                if (_waitHandle != null) _waitHandle.Unregister(null);
                if (_showEvent != null) _showEvent.Dispose();
                if (_instanceMutex != null) _instanceMutex.Dispose();
            }
            catch { }
            base.OnExit(e);
        }
    }
}
