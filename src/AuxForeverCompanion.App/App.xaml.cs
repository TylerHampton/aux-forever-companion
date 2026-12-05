using System;
using System.Net;
using System.Threading;
using System.Windows;
using AuxForeverCompanion.Core;

namespace AuxForeverCompanion.App
{
    public partial class App : Application
    {
        public const string AppVersion = "1.0.2";
        private const string SingleInstanceMutexName = @"Local\auxForeverCompanion_GUI_v1";
        private const string ShowWindowEventName = @"Local\auxForeverCompanion_ShowWindow_v1";

        private Mutex _instanceMutex;
        private EventWaitHandle _showEvent;
        private RegisteredWaitHandle _waitHandle;
        private MainWindow _mainWindow;

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // On .NET Framework 4.8, SystemDefault (0) lets Windows Schannel negotiate TLS 1.2 and TLS 1.3.
            // Only enable TLS 1.2 explicitly if the runtime is not already set to SystemDefault.
            if (ServicePointManager.SecurityProtocol != SecurityProtocolType.SystemDefault)
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            string[] args = e != null ? e.Args : null;
            bool runOnceHeadless = StartupHelper.IsOnceArg(args);
            bool startMinimized = StartupHelper.IsMinimizedArg(args);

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
                // Another GUI instance is already open (likely minimized in System Tray): bring it to the front
                // unless this duplicate launch was an automatic --minimized startup.
                if (!startMinimized)
                {
                    try
                    {
                        using (var existing = EventWaitHandle.OpenExisting(ShowWindowEventName))
                        {
                            existing.Set();
                        }
                    }
                    catch { }
                }
                Shutdown(0);
                return;
            }

            var mainWindow = new MainWindow();
            _mainWindow = mainWindow;
            MainWindow = mainWindow;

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

            if (startMinimized)
            {
                await mainWindow.StartInTrayAsync();
            }
            else
            {
                mainWindow.Show();
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                if (_mainWindow != null) _mainWindow.DisposeResources();
                if (_waitHandle != null) _waitHandle.Unregister(null);
                if (_showEvent != null) _showEvent.Dispose();
                if (_instanceMutex != null) _instanceMutex.Dispose();
            }
            catch { }
            base.OnExit(e);
        }
    }
}
