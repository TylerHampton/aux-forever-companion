using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AuxForeverCompanion.Core;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using MediaColor = System.Windows.Media.Color;

namespace AuxForeverCompanion.App
{
    public partial class MainWindow : Window
    {
        private static readonly ManifestMarket[] DefaultMarkets =
        {
            new ManifestMarket { Slug = "normal-alliance", Label = "Normal - Alliance" },
            new ManifestMarket { Slug = "normal-horde",    Label = "Normal - Horde" },
            new ManifestMarket { Slug = "pvp-alliance",    Label = "PvP - Alliance" },
            new ManifestMarket { Slug = "pvp-horde",       Label = "PvP - Horde" },
            new ManifestMarket { Slug = "rp-alliance",     Label = "RP - Alliance" },
            new ManifestMarket { Slug = "rp-horde",        Label = "RP - Horde" },
            new ManifestMarket { Slug = "rppvp-alliance",  Label = "RP-PvP - Alliance" },
            new ManifestMarket { Slug = "rppvp-horde",     Label = "RP-PvP - Horde" },
            new ManifestMarket { Slug = "normal-neutral",  Label = "Normal - Blackwater" },
            new ManifestMarket { Slug = "pvp-neutral",     Label = "PvP - Blackwater" }
        };

        private readonly PriceFetcher _fetcher = new PriceFetcher();
        private readonly SyncEngine _engine;
        private readonly DispatcherTimer _meterTimer;
        private readonly DispatcherTimer _trayHourlyTimer;

        private AppConfig _config;
        private ManifestData _manifest;
        private bool _isLoadingUi = true;
        private bool _initialized;
        private bool _disposed;
        private bool _isSyncing;
        private bool _forceQuit;
        private string _availableUpdateVersion;
        private DateTime _lastManifestFetchUtc = DateTime.MinValue;

        private DateTime _lastCpuSampleTime = DateTime.UtcNow;
        private TimeSpan _lastCpuTotalTime = TimeSpan.Zero;
        private Forms.NotifyIcon _trayIcon;
        private Drawing.Icon _generatedIcon;

        public MainWindow()
        {
            InitializeComponent();
            VersionBadge.Text = "v" + App.AppVersion;

            _engine = new SyncEngine(_fetcher, App.AppVersion);
            _config = AppConfig.Load();

            try
            {
                _lastCpuTotalTime = Process.GetCurrentProcess().TotalProcessorTime;
            }
            catch { }

            _meterTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _meterTimer.Tick += MeterTimer_Tick;

            _trayHourlyTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
            _trayHourlyTimer.Tick += async (s, e) => await RunUpdateAsync(forceRefresh: false);

            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
            Closed += MainWindow_Closed;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_initialized)
                await InitializeRuntimeAsync(syncImmediately: false);
            _meterTimer.Start();
            UpdateProcessMeter();
        }

        public async Task StartInTrayAsync()
        {
            // If the user is no longer in Tray mode, open the window normally instead of hiding in tray.
            if (RunModes.Normalize(_config.RunMode) != RunModes.Tray)
            {
                Show();
                return;
            }
            ShowInTaskbar = false;
            await InitializeRuntimeAsync(syncImmediately: true);
        }

        private async Task InitializeRuntimeAsync(bool syncImmediately)
        {
            if (_initialized) return;
            _initialized = true;
            ApplyConfigToUi();
            _isLoadingUi = false;
            if (RunModes.Normalize(_config.RunMode) != RunModes.Manual)
                await LoadManifestQuietlyAsync();
            if (syncImmediately && AppConfig.IsValidWowForeverFolder(_config.WowForeverFolder))
            {
                await RunUpdateAsync(forceRefresh: false);
            }
        }

        private void ApplyConfigToUi()
        {
            WowFolderBox.Text = string.IsNullOrEmpty(_config.WowForeverFolder)
                ? "(Not found yet - click Browse...)"
                : _config.WowForeverFolder;
            RefreshFolderStatus();

            SelectRegionInCombo(_config.Region);
            RenderMarketChips();
            ApplyRunModeVisuals(_config.RunMode, applySystemSideEffect: false);
            RefreshLastSyncSummaries();
            RefreshLogBox();
        }

        private void RefreshFolderStatus()
        {
            if (AppConfig.IsValidWowForeverFolder(_config.WowForeverFolder))
            {
                FolderStatusText.Text = "WoW Forever folder found";
                FolderStatusText.Foreground = new SolidColorBrush(MediaColor.FromRgb(0x4D, 0xCC, 0x66));
            }
            else
            {
                FolderStatusText.Text = "Select your _forever_ folder";
                FolderStatusText.Foreground = new SolidColorBrush(MediaColor.FromRgb(0xF0, 0x94, 0x3C));
            }
        }

        private void SelectRegionInCombo(string region)
        {
            for (int i = 0; i < RegionCombo.Items.Count; i++)
            {
                var item = RegionCombo.Items[i] as ComboBoxItem;
                if (item != null && string.Equals(item.Tag as string, region, StringComparison.OrdinalIgnoreCase))
                {
                    RegionCombo.SelectedIndex = i;
                    return;
                }
            }
            RegionCombo.SelectedIndex = 0;
        }

        private IList<ManifestMarket> GetMarketsForCurrentRegion()
        {
            if (_manifest != null && _manifest.Regions != null)
            {
                List<ManifestMarket> list;
                if (_manifest.Regions.TryGetValue(_config.Region, out list) && list.Count > 0)
                    return list;
            }
            return DefaultMarkets;
        }

        private void RenderMarketChips()
        {
            MarketsPanel.Children.Clear();
            var available = GetMarketsForCurrentRegion();
            var selected = new HashSet<string>(_config.Markets, StringComparer.Ordinal);

            for (int i = 0; i < available.Count; i++)
            {
                var market = available[i];
                bool isOn = selected.Contains(market.Slug);

                var btn = new Button
                {
                    Content = market.Label,
                    Tag = market.Slug,
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(0, 0, 6, 6),
                    Cursor = Cursors.Hand,
                    FontSize = 11.5,
                    Background = new SolidColorBrush(isOn ? MediaColor.FromRgb(0x2A, 0x23, 0x12) : MediaColor.FromRgb(0x1C, 0x1C, 0x1C)),
                    Foreground = new SolidColorBrush(isOn ? MediaColor.FromRgb(0xF2, 0xD4, 0x8A) : MediaColor.FromRgb(0xA8, 0xA8, 0xA8)),
                    BorderBrush = new SolidColorBrush(isOn ? MediaColor.FromRgb(0xE5, 0xBE, 0x5B) : MediaColor.FromRgb(0x30, 0x30, 0x30)),
                    BorderThickness = new Thickness(1)
                };
                btn.Click += MarketChip_Click;
                MarketsPanel.Children.Add(btn);
            }

            SelectedCountText.Text = _config.Markets.Count + " selected";
        }

        private void MarketChip_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn == null) return;
            string slug = btn.Tag as string;
            if (string.IsNullOrEmpty(slug)) return;

            if (_config.Markets.Contains(slug))
            {
                if (_config.Markets.Count <= 1)
                    return; // Always keep at least one market selected.
                _config.Markets.Remove(slug);
            }
            else
            {
                _config.Markets.Add(slug);
            }
            _config.Save();
            RenderMarketChips();
        }

        private void RegionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi) return;
            var item = RegionCombo.SelectedItem as ComboBoxItem;
            string region = item != null ? (item.Tag as string) : "us";
            if (!StrictJson.IsSafeRegion(region)) return;

            _config.Region = region;
            // Ensure selected markets still exist in the chosen region if manifest is loaded.
            var available = GetMarketsForCurrentRegion();
            var validSlugs = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < available.Count; i++)
                validSlugs.Add(available[i].Slug);

            var kept = new List<string>();
            for (int i = 0; i < _config.Markets.Count; i++)
            {
                if (validSlugs.Contains(_config.Markets[i]))
                    kept.Add(_config.Markets[i]);
            }
            if (kept.Count == 0 && available.Count > 0)
                kept.Add(available[0].Slug);

            _config.Markets = kept;
            _config.Save();
            RenderMarketChips();
        }

        private void BrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            using (var dlg = new Forms.FolderBrowserDialog())
            {
                dlg.Description = "Select your World of Warcraft\\_forever_ folder";
                if (Directory.Exists(_config.WowForeverFolder))
                    dlg.SelectedPath = _config.WowForeverFolder;

                if (dlg.ShowDialog() == Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                {
                    string picked = dlg.SelectedPath.Trim();
                    // Convenience: if the user picked the parent "World of Warcraft" folder, step into _forever_ automatically.
                    string nestedForever = Path.Combine(picked, "_forever_");
                    if (Directory.Exists(nestedForever))
                        picked = nestedForever;

                    _config.WowForeverFolder = picked;
                    _config.Save();
                    WowFolderBox.Text = picked;
                    RefreshFolderStatus();
                }
            }
        }

        private void ModeScheduler_Click(object sender, MouseButtonEventArgs e)
        {
            if (_config.RunMode == RunModes.Scheduler && TaskSchedulerHelper.IsHourlyTaskEnabled())
                return;

            bool confirmed = false;
            string removeCmd = "schtasks.exe " + TaskSchedulerHelper.BuildDeleteArguments();
            string details =
                "What this creates:\n" +
                "  Task name: " + TaskSchedulerHelper.TaskName + "\n" +
                "  Scope: Current Windows user only (no Administrator rights)\n" +
                "  Schedule: Runs auxForeverCompanion.exe --once every hour (~1s), then exits.\n\n" +
                "How to remove it anytime:\n" +
                "  1. In this app: switch to System Tray or Manual Only, or click Remove Windows Task.\n" +
                "  2. In Windows: open Task Scheduler from the Start menu and delete " + TaskSchedulerHelper.TaskName + ".\n" +
                "  3. Or run in PowerShell / Command Prompt:\n" +
                "     " + removeCmd;

            var dlg = new InfoDialog(
                "Create a Windows Scheduled Task?",
                "This opt-in mode registers a user-level Windows Scheduled Task so prices update hourly even while this window is closed. Nothing is created unless you confirm below.",
                details)
            {
                Owner = this
            };
            dlg.AddActionButton("Create Windows Task", () =>
            {
                confirmed = true;
                dlg.Close();
            }, accent: true);
            dlg.ShowDialog();

            if (!confirmed)
                return;

            ApplyRunModeVisuals(RunModes.Scheduler, applySystemSideEffect: true);
        }

        private void ModeManual_Click(object sender, MouseButtonEventArgs e)
        {
            ApplyRunModeVisuals(RunModes.Manual, applySystemSideEffect: true);
        }

        private void ModeTray_Click(object sender, MouseButtonEventArgs e)
        {
            ApplyRunModeVisuals(RunModes.Tray, applySystemSideEffect: true);
        }

        private void RemoveTask_Click(object sender, RoutedEventArgs e)
        {
            var res = TaskSchedulerHelper.DisableHourlyTask();
            _config.TaskRegistered = false;
            string targetMode = _config.RunMode == RunModes.Scheduler ? RunModes.Tray : _config.RunMode;
            ApplyRunModeVisuals(targetMode, applySystemSideEffect: true);
            if (res.Ok)
            {
                ModeDetailText.Text = "Removed Windows Scheduled Task " + TaskSchedulerHelper.TaskName + ". " + ModeDetailText.Text;
            }
        }

        private void RemoveStartup_Click(object sender, RoutedEventArgs e)
        {
            var res = StartupHelper.DisableStartup();
            _config.StartWithWindows = false;
            ApplyRunModeVisuals(_config.RunMode, applySystemSideEffect: true);
            if (res.Ok)
            {
                ModeDetailText.Text = "Removed Windows Startup entry. " + ModeDetailText.Text;
            }
        }

        private void StartWithWindowsCheck_Click(object sender, RoutedEventArgs e)
        {
            bool wantOn = StartWithWindowsCheck.IsChecked == true;
            if (!wantOn)
            {
                var res = StartupHelper.DisableStartup();
                _config.StartWithWindows = false;
                _config.Save();
                RefreshStartupVisuals();
                ModeDetailText.Text = res.Ok
                    ? "Removed Windows Startup entry. Stays open in your Windows system tray and checks once an hour. Installs nothing in Windows."
                    : ("Could not remove Windows Startup entry (" + res.Message + ").");
                return;
            }

            // Keep checkbox unchecked until the user explicitly confirms in the transparency dialog.
            StartWithWindowsCheck.IsChecked = false;
            string exePath = Assembly.GetExecutingAssembly().Location;
            string cmd = StartupHelper.BuildStartupCommand(exePath);
            string removeCmd = StartupHelper.BuildManualRemoveCommand();

            string details =
                "What this adds:\n" +
                "  Registry key: HKCU\\" + StartupHelper.RegistryKeyPath + "\n" +
                "  Value name:   " + StartupHelper.RegistryValueName + "\n" +
                "  Command:      " + cmd + "\n" +
                "  Scope:        Current Windows user only (no Administrator rights)\n\n" +
                "Tip: Keep auxForeverCompanion.exe in a permanent folder (such as Documents)\n" +
                "rather than your Downloads folder before enabling this.\n\n" +
                "How to remove it anytime:\n" +
                "  1. Uncheck 'Start minimized in tray with Windows' in this app (or switch modes).\n" +
                "  2. Disable it in Windows Task Manager > Startup apps (or Settings > Apps > Startup).\n" +
                "  3. Or run in PowerShell / Command Prompt:\n" +
                "     " + removeCmd;

            bool confirmed = false;
            var dlg = new InfoDialog(
                "Start auxForever Companion with Windows?",
                "This opt-in setting adds one user-level Windows Startup entry so auxForever Companion starts minimized in your system tray when you sign in and updates prices right away. Nothing is added unless you confirm below.",
                details)
            {
                Owner = this
            };
            dlg.AddActionButton("Enable Start with Windows", () =>
            {
                confirmed = true;
                dlg.Close();
            }, accent: true);
            dlg.ShowDialog();

            if (!confirmed)
                return;

            var enableRes = StartupHelper.EnableStartup(exePath);
            RefreshStartupVisuals();
            _config.Save();
            if (enableRes.Ok)
            {
                ModeDetailText.Text = "Stays open in your Windows system tray, launches minimized when you sign in, and checks once an hour. Uncheck below or disable in Task Manager > Startup anytime.";
            }
            else
            {
                ModeDetailText.Text = "Could not add Windows Startup entry (" + enableRes.Message + "). System Tray mode still works normally.";
            }
        }

        private void RefreshStartupVisuals()
        {
            string registered = StartupHelper.GetRegisteredStartupCommand();
            bool startupActive = !string.IsNullOrWhiteSpace(registered);
            _config.StartWithWindows = startupActive;

            bool inTray = _config.RunMode == RunModes.Tray;
            StartupOptionRow.Visibility = inTray ? Visibility.Visible : Visibility.Collapsed;
            RemoveStartupButton.Visibility = (!inTray && startupActive) ? Visibility.Visible : Visibility.Collapsed;
            StartWithWindowsCheck.IsChecked = startupActive;

            if (startupActive)
            {
                string currentExe = Assembly.GetExecutingAssembly().Location;
                if (StartupHelper.MatchesStartupCommand(registered, currentExe))
                {
                    StartupStatusText.Text = "Active (visible in Task Manager > Startup)";
                    StartupStatusText.Foreground = new SolidColorBrush(MediaColor.FromRgb(0x4D, 0xCC, 0x66));
                }
                else
                {
                    StartupStatusText.Text = "Active (different folder: uncheck & re-check to update)";
                    StartupStatusText.Foreground = new SolidColorBrush(MediaColor.FromRgb(0xF0, 0x94, 0x3C));
                }
            }
            else
            {
                StartupStatusText.Text = "Off (installs nothing in Windows)";
                StartupStatusText.Foreground = new SolidColorBrush(MediaColor.FromRgb(0x78, 0x78, 0x78));
            }
        }

        private void QuitApp_Click(object sender, RoutedEventArgs e)
        {
            _forceQuit = true;
            Application.Current.Shutdown();
        }

        private void ApplyRunModeVisuals(string mode, bool applySystemSideEffect)
        {
            mode = RunModes.Normalize(mode);
            _config.RunMode = mode;

            SetCardState(ModeTrayCard, mode == RunModes.Tray);
            SetCardState(ModeManualCard, mode == RunModes.Manual);
            SetCardState(ModeSchedulerCard, mode == RunModes.Scheduler);

            string note;
            bool taskActive;
            if (mode == RunModes.Scheduler)
            {
                if (applySystemSideEffect && (_config.StartWithWindows || StartupHelper.IsStartupEnabled()))
                {
                    StartupHelper.DisableStartup();
                    _config.StartWithWindows = false;
                }
                if (applySystemSideEffect)
                {
                    string exePath = Assembly.GetExecutingAssembly().Location;
                    var res = TaskSchedulerHelper.EnableHourlyTask(exePath);
                    taskActive = res.Ok || TaskSchedulerHelper.IsHourlyTaskEnabled();
                    _config.TaskRegistered = taskActive;
                    note = res.Ok
                        ? "Windows Task '" + TaskSchedulerHelper.TaskName + "' is active (user-level, no Admin). Remove anytime via Remove Windows Task, switching modes, Task Scheduler, or: schtasks /Delete /F /TN " + TaskSchedulerHelper.TaskName
                        : "Could not register Windows Task (" + res.Message + "). You can still use System Tray or Manual Only.";
                }
                else
                {
                    taskActive = TaskSchedulerHelper.IsHourlyTaskEnabled();
                    _config.TaskRegistered = taskActive;
                    note = taskActive
                        ? "Windows Task '" + TaskSchedulerHelper.TaskName + "' is active (user-level, no Admin). Remove anytime via Remove Windows Task, switching modes, Task Scheduler, or: schtasks /Delete /F /TN " + TaskSchedulerHelper.TaskName
                        : "Windows Task is not registered yet. Click the Windows Task card above to review and enable it.";
                }
                CloseNoteText.Text = " (0 MB once closed)";
                QuitAppButton.Visibility = Visibility.Collapsed;
                DisableTrayMode();
            }
            else if (mode == RunModes.Manual)
            {
                if (applySystemSideEffect && _config.TaskRegistered)
                {
                    TaskSchedulerHelper.DisableHourlyTask();
                    _config.TaskRegistered = false;
                }
                if (applySystemSideEffect && (_config.StartWithWindows || StartupHelper.IsStartupEnabled()))
                {
                    StartupHelper.DisableStartup();
                    _config.StartWithWindows = false;
                }
                taskActive = _config.TaskRegistered && TaskSchedulerHelper.IsHourlyTaskEnabled();
                _config.TaskRegistered = taskActive;
                note = "No tray process, no Windows Startup entry, and no Windows Scheduled Task. Closing this window exits completely.";
                CloseNoteText.Text = " (exits completely on close)";
                QuitAppButton.Visibility = Visibility.Collapsed;
                DisableTrayMode();
            }
            else
            {
                if (applySystemSideEffect && _config.TaskRegistered)
                {
                    TaskSchedulerHelper.DisableHourlyTask();
                    _config.TaskRegistered = false;
                }
                taskActive = _config.TaskRegistered && TaskSchedulerHelper.IsHourlyTaskEnabled();
                _config.TaskRegistered = taskActive;
                bool startupOn = StartupHelper.IsStartupEnabled();
                note = startupOn
                    ? "Stays open in your Windows system tray, launches minimized when you sign in, and checks once an hour. Uncheck below or disable in Task Manager > Startup anytime."
                    : "Stays open in your Windows system tray and checks once an hour. Installs nothing in Windows. Right-click the tray icon -> Quit or click Quit App to exit completely.";
                CloseNoteText.Text = " (minimizes to tray)";
                QuitAppButton.Visibility = Visibility.Visible;
                EnableTrayMode();
            }

            RemoveTaskButton.Visibility = taskActive ? Visibility.Visible : Visibility.Collapsed;
            RefreshStartupVisuals();
            ModeDetailText.Text = note;
            if (applySystemSideEffect)
                _config.Save();
        }

        private static void SetCardState(Border card, bool selected)
        {
            card.Background = new SolidColorBrush(selected ? MediaColor.FromRgb(0x2A, 0x23, 0x12) : MediaColor.FromRgb(0x1C, 0x1C, 0x1C));
            card.BorderBrush = new SolidColorBrush(selected ? MediaColor.FromRgb(0xE5, 0xBE, 0x5B) : MediaColor.FromRgb(0x30, 0x30, 0x30));
        }

        private void EnableTrayMode()
        {
            if (_trayIcon == null)
            {
                _generatedIcon = BuildSmallGoldIcon();
                var menu = new Forms.ContextMenuStrip();
                menu.Items.Add("Open auxForever Companion", null, (s, e) => RestoreFromTray());
                menu.Items.Add("Update Prices Now", null, async (s, e) => await RunUpdateAsync(forceRefresh: false));
                menu.Items.Add("-");
                menu.Items.Add("Quit", null, (s, e) =>
                {
                    _forceQuit = true;
                    Application.Current.Shutdown();
                });

                _trayIcon = new Forms.NotifyIcon
                {
                    Icon = _generatedIcon,
                    Text = "auxForever Companion",
                    ContextMenuStrip = menu,
                    Visible = true
                };
                _trayIcon.DoubleClick += (s, e) => RestoreFromTray();
            }
            else
            {
                _trayIcon.Visible = true;
            }
            _trayHourlyTimer.Start();
        }

        private void DisableTrayMode()
        {
            _trayHourlyTimer.Stop();
            if (_trayIcon != null)
                _trayIcon.Visible = false;
        }

        public void RestoreFromTray()
        {
            ShowInTaskbar = true;
            Show();
            WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
            _meterTimer.Start();
            UpdateProcessMeter();
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private static Drawing.Icon BuildSmallGoldIcon()
        {
            using (var bmp = new Drawing.Bitmap(16, 16))
            using (var g = Drawing.Graphics.FromImage(bmp))
            using (var bg = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x27, 0x20, 0x12)))
            using (var border = new Drawing.Pen(Drawing.Color.FromArgb(0xE5, 0xBE, 0x5B)))
            using (var fg = new Drawing.SolidBrush(Drawing.Color.FromArgb(0xE5, 0xBE, 0x5B)))
            using (var font = new Drawing.Font("Segoe UI", 9f, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Point))
            {
                g.FillRectangle(bg, 0, 0, 15, 15);
                g.DrawRectangle(border, 0, 0, 15, 15);
                g.DrawString("a", font, fg, 3f, 0f);
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (var raw = Drawing.Icon.FromHandle(hIcon))
                    {
                        return (Drawing.Icon)raw.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        private async Task LoadManifestQuietlyAsync()
        {
            try
            {
                _manifest = await _engine.FetchManifestAsync(_config);
                _lastManifestFetchUtc = DateTime.UtcNow;
                RenderMarketChips();
                RefreshLastSyncSummaries();
                RefreshUpdateIndicator();
                RefreshLogBox();
            }
            catch
            {
                // Manifest may not exist yet before the first hourly publisher run; default market list remains usable.
            }
        }

        private void RefreshUpdateIndicator()
        {
            if (_manifest != null && StrictJson.IsNewerVersion(App.AppVersion, _manifest.LatestAppVersion))
            {
                _availableUpdateVersion = _manifest.LatestAppVersion;
                UpdateAvailableButton.Content = "Update v" + _availableUpdateVersion;
                UpdateAvailableButton.Visibility = Visibility.Visible;
            }
            else
            {
                _availableUpdateVersion = null;
                UpdateAvailableButton.Visibility = Visibility.Collapsed;
            }
        }

        private async void UpdateNow_Click(object sender, RoutedEventArgs e)
        {
            await RunUpdateAsync(forceRefresh: true);
        }

        private async Task RunUpdateAsync(bool forceRefresh)
        {
            if (_isSyncing) return;
            _isSyncing = true;
            UpdateButton.IsEnabled = false;
            ProgressPanel.Visibility = Visibility.Visible;
            SyncProgressBar.Value = 8;
            ProgressStepText.Text = "Starting GET request...";

            try
            {
                var outcome = await _engine.SyncOnceAsync(_config, forceRefresh, (pct, text) =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        SyncProgressBar.Value = pct;
                        ProgressStepText.Text = text;
                    });
                });

                if (outcome.Success)
                {
                    StatusDot.Fill = new SolidColorBrush(MediaColor.FromRgb(0x4D, 0xCC, 0x66));
                    StatusHeadline.Text = outcome.AllNotModified
                        ? "Prices already match latest hourly snapshot"
                        : "Prices updated just now";
                    StatusSubtitle.Text = outcome.TotalItems.ToString("N0", CultureInfo.InvariantCulture)
                        + " items · Region " + _config.Region.ToUpperInvariant()
                        + " · Type /reload in WoW to load fresh prices";
                }
                else
                {
                    StatusDot.Fill = new SolidColorBrush(MediaColor.FromRgb(0xE8, 0x57, 0x4A));
                    StatusHeadline.Text = "Update failed";
                    StatusSubtitle.Text = outcome.ErrorMessage ?? "Check your internet connection and WoW folder.";
                }

                if (outcome.Success && (_manifest == null || (DateTime.UtcNow - _lastManifestFetchUtc) >= TimeSpan.FromMinutes(55)))
                    await LoadManifestQuietlyAsync();

                RefreshLastSyncSummaries();
                RefreshLogBox();
            }
            finally
            {
                SyncProgressBar.Value = 100;
                ProgressPanel.Visibility = Visibility.Collapsed;
                UpdateButton.IsEnabled = true;
                _isSyncing = false;
                UpdateProcessMeter();
            }
        }

        private void RefreshLastSyncSummaries()
        {
            if (_config.LastBytesSent > 0)
                SentSummaryText.Text = "GET · " + SyncEngine.FormatBytes(_config.LastBytesSent);
            else
                SentSummaryText.Text = "None yet";

            if (_config.LastItemCount > 0)
            {
                string recv = _config.LastBytesReceived > 0 ? SyncEngine.FormatBytes(_config.LastBytesReceived) : "304 cached";
                RecvSummaryText.Text = recv + " · " + _config.LastItemCount.ToString("N0", CultureInfo.InvariantCulture) + " items";
            }
            else
            {
                RecvSummaryText.Text = "None yet";
            }

            if (!string.IsNullOrEmpty(_config.LastWrittenPath))
                FileSummaryText.Text = LuaWriter.AddonFolderName + "\\" + LuaWriter.PricesFileName;

            if (_config.LastUpdatedUnix > 0 && !_isSyncing)
            {
                long ageSec = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - _config.LastUpdatedUnix);
                string ageText = FormatAge(ageSec);
                StatusDot.Fill = new SolidColorBrush(MediaColor.FromRgb(0x4D, 0xCC, 0x66));
                StatusHeadline.Text = "Prices up to date (" + ageText + ")";
                StatusSubtitle.Text = _config.LastItemCount.ToString("N0", CultureInfo.InvariantCulture)
                    + " items · Region " + _config.Region.ToUpperInvariant()
                    + " · Type /reload in WoW to load fresh prices";
            }
        }

        private void RefreshLogBox()
        {
            string[] lines = AppConfig.ReadActivityLog();
            if (lines.Length == 0)
                ActivityLogBox.Text = "No updates run yet. Click Update Prices Now to fetch the latest hourly snapshot.";
            else
                ActivityLogBox.Text = string.Join(Environment.NewLine, lines);
        }

        private static string FormatAge(long seconds)
        {
            if (seconds < 60) return "just now";
            long mins = seconds / 60;
            if (mins < 60) return mins + " min ago";
            long hours = mins / 60;
            if (hours < 24) return hours + (hours == 1 ? " hour ago" : " hours ago");
            long days = hours / 24;
            return days + (days == 1 ? " day ago" : " days ago");
        }

        private void MeterTimer_Tick(object sender, EventArgs e)
        {
            UpdateProcessMeter();
        }

        private void UpdateProcessMeter()
        {
            try
            {
                var proc = Process.GetCurrentProcess();
                proc.Refresh();
                DateTime now = DateTime.UtcNow;
                TimeSpan totalCpu = proc.TotalProcessorTime;
                double elapsedMs = (now - _lastCpuSampleTime).TotalMilliseconds;
                double cpuPct = 0.0;
                if (elapsedMs > 100.0)
                {
                    double cpuMs = (totalCpu - _lastCpuTotalTime).TotalMilliseconds;
                    cpuPct = Math.Max(0.0, Math.Min(100.0, (cpuMs / (elapsedMs * Environment.ProcessorCount)) * 100.0));
                }
                _lastCpuSampleTime = now;
                _lastCpuTotalTime = totalCpu;

                long memMb = Math.Max(1, proc.WorkingSet64 / (1024 * 1024));
                ProcessMeterText.Text = cpuPct.ToString("F1", CultureInfo.InvariantCulture) + "% CPU · " + memMb + " MB RAM";
            }
            catch { }
        }

        private void InspectRequest_Click(object sender, RoutedEventArgs e)
        {
            string req = string.IsNullOrEmpty(_config.LastRequestText)
                ? "No request sent yet. Click Update Prices Now first."
                : _config.LastRequestText;

            var dlg = new InfoDialog(
                "Last Outbound HTTP Request",
                "Every HTTP download sends a small request header naming the file to fetch. This shows the outbound request headers constructed for the last request (no cookies, no auth token, no POST body).",
                req,
                _config.LastBytesSent > 0 ? ("Total request headers sent: " + _config.LastBytesSent + " bytes") : null)
            {
                Owner = this
            };
            dlg.ShowDialog();
        }

        private void OpenLua_Click(object sender, RoutedEventArgs e)
        {
            string path = LuaWriter.IsSafePricesFilePath(_config.LastWrittenPath) ? _config.LastWrittenPath : null;
            if (string.IsNullOrEmpty(path) && AppConfig.IsValidWowForeverFolder(_config.WowForeverFolder))
            {
                try
                {
                    string candidate = Path.Combine(LuaWriter.ResolveTargetAddonDirectory(_config.WowForeverFolder), LuaWriter.PricesFileName);
                    if (LuaWriter.IsSafePricesFilePath(candidate))
                        path = candidate;
                }
                catch { }
            }

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                var dlg = new InfoDialog(
                    "prices.lua Not Written Yet",
                    "Run an update first to generate auxForever_AppData\\prices.lua inside your WoW Forever AddOns folder.",
                    null) { Owner = this };
                dlg.ShowDialog();
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(SystemPaths.ResolveSystem32Exe("notepad.exe"), "\"" + path + "\"") { UseShellExecute = false });
            }
            catch (Exception ex)
            {
                var dlg = new InfoDialog("Could Not Open File", ex.Message, path) { Owner = this };
                dlg.ShowDialog();
            }
        }

        private void VerifyHash_Click(object sender, RoutedEventArgs e)
        {
            string exePath = Assembly.GetExecutingAssembly().Location;
            string sha256;
            try
            {
                sha256 = SelfVerifier.ComputeFileSha256(exePath);
            }
            catch (Exception ex)
            {
                sha256 = "Error: " + ex.Message;
            }

            string psCmd = SelfVerifier.BuildPowerShellHashCommand(exePath);
            string body = "SHA-256 of this .exe:\n" + sha256 + "\n\nVerify yourself in PowerShell:\n" + psCmd;

            var dlg = new InfoDialog(
                "Verify This Executable Independently",
                "Every release is compiled automatically by GitHub Actions from the public MIT source code. Compare this hash against the GitHub Release SHA256SUMS.txt or VirusTotal.",
                body)
            {
                Owner = this
            };
            dlg.AddActionButton("Copy PowerShell command", () =>
            {
                try { Clipboard.SetText(psCmd); } catch { }
            }, accent: true);
            dlg.AddActionButton("Open GitHub Releases", () => OpenUrl(SelfVerifier.ReleasesUrl));
            if (sha256.Length == 64)
                dlg.AddActionButton("Open VirusTotal Report", () => OpenUrl(SelfVerifier.BuildVirusTotalUrl(sha256)));
            dlg.ShowDialog();
        }

        private void OpenResMon_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo(SystemPaths.ResolveSystem32Exe("perfmon.exe"), "/res") { UseShellExecute = true });
            }
            catch { }

            string guide =
                "1. Network tab: check auxForeverCompanion.exe and watch Send (B/sec). " +
                "It stays at 0 except for ~184 bytes once per hour to raw.githubusercontent.com.\n\n" +
                "2. CPU tab: stays at 0% idle in System Tray mode, and disappears completely when you click Quit (or when closed in Manual / Windows Task mode).\n\n" +
                "3. Disk tab: the only WoW file written is prices.lua inside Interface\\AddOns\\auxForever_AppData.";

            var dlg = new InfoDialog(
                "Check Network, CPU & Disk with Windows Itself",
                "Do not take any app's word for what it does. Windows Resource Monitor (perfmon.exe /res) shows the real kernel activity independently:",
                guide)
            {
                Owner = this
            };
            dlg.ShowDialog();
        }

        private void UpdateAvailable_Click(object sender, RoutedEventArgs e)
        {
            string latest = _availableUpdateVersion;
            if (string.IsNullOrEmpty(latest))
                return;

            string body = "Installed version: v" + App.AppVersion
                + "\nLatest release:    v" + latest
                + "\n\nWindows keeps auxForeverCompanion.exe locked while it runs in the System Tray.\n"
                + "Choose \"Open GitHub Releases & Quit\" to exit the tray app so you can drop the new exe straight in.";
            var dlg = new InfoDialog(
                "Update Available (Optional)",
                "A newer release of auxForever Companion is posted on GitHub Releases. Updating is always optional: this app never downloads or runs updates automatically, and your current version keeps syncing prices.",
                body,
                "Verify the SHA-256 checksum on the release page if you decide to replace your executable.")
            {
                Owner = this
            };
            dlg.AddActionButton("Open GitHub Releases & Quit", () =>
            {
                OpenUrl(SelfVerifier.BuildReleaseTagUrl(latest));
                dlg.Close();
                _forceQuit = true;
                Application.Current.Shutdown();
            }, accent: true);
            dlg.AddActionButton("Open GitHub Releases", () => OpenUrl(SelfVerifier.BuildReleaseTagUrl(latest)), accent: false);
            dlg.ShowDialog();
        }

        private void GitHub_Click(object sender, RoutedEventArgs e)
        {
            OpenUrl(SelfVerifier.RepoUrl);
        }

        private static void OpenUrl(string url)
        {
            if (!SelfVerifier.IsSafeExternalUrl(url))
                return;
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
        }

        private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
                DragMove();
        }

        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void MainWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_forceQuit && _config.RunMode == RunModes.Tray && _trayIcon != null && _trayIcon.Visible)
            {
                e.Cancel = true;
                _meterTimer.Stop();
                Hide();
                return;
            }
            Application.Current.Shutdown();
        }

        private void MainWindow_Closed(object sender, EventArgs e)
        {
            DisposeResources();
        }

        public void DisposeResources()
        {
            if (_disposed) return;
            _disposed = true;
            _meterTimer.Stop();
            _trayHourlyTimer.Stop();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_generatedIcon != null)
            {
                _generatedIcon.Dispose();
                _generatedIcon = null;
            }
            _fetcher.Dispose();
        }
    }
}
