using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MessageBox = System.Windows.MessageBox;
using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;

namespace Warden
{
    /// <summary>
    /// Pencerenin çatısı: başlık çubuğu, sol menü, sayfa geçişi, kapalı modül kartı, Sonar bağlantısı ve pencere ömrü.
    /// Sayfaların içeriği Pages/ altındadır; tepsinin sayfalara ilettikleri buradan geçer.
    /// </summary>
    public partial class MainWindow : Window, IPageHost
    {
        // ── State ──────────────────────────────────────────────────────
        private readonly SteelSeriesClient _client;
        private readonly TrayApplicationContext _context;
        private HardwareMonitorService Telemetry => _context.Telemetry;
        private string _currentPage = "overview";
        private bool _isPopulatingControls = false;   // Kontroller config'den doldurulurken kaydetme olaylarını yok say

        // Sonar durumu: birden çok sayfa okur (IPageHost), yalnızca pencere değiştirir
        private List<SonarConfig> _availablePresets = new();
        private bool _isLoadingPresets = false;
        private bool _presetsLoaded = false;
        private bool _sonarConnected;
        private string _lastPresetName = "";

        private PageBase[] Pages => new PageBase[]
        {
            pageOverview, pageProfiles, pageDeviceManager, pageGpuMonitor, pageTelemetry,
            pageHistory, pageBenchmark, pageNetwork, pageNotify, pageStatus, pageSettings
        };

        // ── IPageHost ──────────────────────────────────────────────────
        TrayApplicationContext IPageHost.Context => _context;
        SteelSeriesClient IPageHost.Client => _client;
        string IPageHost.CurrentPage => _currentPage;
        bool IPageHost.IsPopulatingControls => _isPopulatingControls;
        IReadOnlyList<SonarConfig> IPageHost.SonarPresets => _availablePresets;
        bool IPageHost.SonarConnected => _sonarConnected;
        string IPageHost.LastPresetName => _lastPresetName;
        IReadOnlyList<(string Key, string Label)> IPageHost.NavEntries => HideablePages.Select(p => (p, Loc.Get(PageLabels[p]))).ToList();
        void IPageHost.ShowPage(string page) => ShowPage(page);
        void IPageHost.ApplyLanguage() => ApplyLanguage();

        void IPageHost.ToggleRecording()
        {
            if (_context.Recorder.IsRecording) _context.Recorder.Stop();
            else _context.StartManualRecording();
            UpdateRecordingState();
        }

        void IPageHost.ScanGames()
        {
            ShowPage("profiles");
            pageProfiles.StartScan();
        }

        void IPageHost.OnSettingsSaved()
        {
            if (_context.Config.ModuleSonar) RefreshPresetsIfNeeded();
            else ShowSonarModuleOff();
            ApplyModuleState();
        }

        void IPageHost.RefreshDynamicTexts()
        {
            pageProfiles.RenderRulesList();
            pageTelemetry.InvalidateRows();
            _context.UpdateTrayMenu();
        }

        // ── Init ───────────────────────────────────────────────────────
        public MainWindow(TrayApplicationContext context, SteelSeriesClient client)
        {
            InitializeComponent();
            _context = context;
            _client = client;
            foreach (var page in Pages) page.Attach(this);

            // Load window size
            if (_context.Config.WindowWidth >= MinWidth) this.Width = _context.Config.WindowWidth;
            if (_context.Config.WindowHeight >= MinHeight) this.Height = _context.Config.WindowHeight;
            this.SizeChanged += MainWindow_SizeChanged;

            // Donanım telemetrisi tepsiye aittir (pencere kapalıyken de alarm / GPU profili / kayıt çalışır).
            // Pencere yalnızca görünen sayfanın ihtiyacını bildirir; tepsi hız ve kapsamı buna göre ayarlar.
            Telemetry.TelemetryUpdated += OnTelemetryUpdated;
            _context.Network.Updated += OnNetworkUpdated;

            this.IsVisibleChanged += (s, e) =>
            {
                ApplyPageTelemetryDemand();

                // GG açılışta kapalıysa preset listesi boş kalıyordu; pencere her açıldığında tekrar dene
                if (this.IsVisible)
                {
                    RefreshPresetsIfNeeded();
                    CheckAfterburner();
                    RenderSystemState();
                    if (_context.LastSnapshot != null) UpdateGpuData(_context.LastSnapshot);
                }
            };

            LoadInitialConfig();
            _ = LoadSonarPresetsAsync();
            ShowPage(HideablePages.FirstOrDefault(p => !_context.Config.HiddenNavPages.Contains(p)) ?? "settings");

        }

        private async void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (this.WindowState == WindowState.Normal)
            {
                _context.Config.WindowWidth = this.Width;
                _context.Config.WindowHeight = this.Height;
                
                // Debounce disk I/O slightly
                if (!_isSavingSize)
                {
                    _isSavingSize = true;
                    try
                    {
                        await Task.Delay(1000);
                        _context.SaveConfig();
                    }
                    finally
                    {
                        _isSavingSize = false;
                    }
                }
            }
        }
        private bool _isSavingSize = false;

        // ══════════════════════════════════════════════════════════════
        //  Window chrome
        // ══════════════════════════════════════════════════════════════
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            // Windows 11: köşeleri DWM yuvarlasın (eskiden şeffaf pencere + CornerRadius ile yapılıyordu).
            // Windows 10'da çağrı hata döndürür ve köşeler düz kalır.
            try
            {
                IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                int pref = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
            }
            catch { }
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e)
            => Hide();

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            if (WindowState == WindowState.Minimized)
            {
                Hide();
                WindowState = WindowState.Normal;
                return;
            }

            // WindowChrome ile büyütülen pencere, yeniden boyutlandırma kenarı kadar ekran dışına taşar → telafi et
            rootBorder.Margin = WindowState == WindowState.Maximized
                ? SystemParameters.WindowResizeBorderThickness
                : new Thickness(0);
        }

        private void MaximizeButton_Click(object sender, RoutedEventArgs e)
            => WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;

        private void CloseButton_Click(object sender, RoutedEventArgs e)
            => Hide();

        public bool IsExitExplicit = false;

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!IsExitExplicit)
            {
                e.Cancel = true;
                this.Hide();   // IsVisibleChanged telemetri ihtiyacını kaldırır
            }
            else
            {
                Telemetry.TelemetryUpdated -= OnTelemetryUpdated;
            _context.Network.Updated -= OnNetworkUpdated;
                base.OnClosing(e);
            }
        }

        // ══════════════════════════════════════════════════════════════
        //  Sidebar Navigation
        // ══════════════════════════════════════════════════════════════
        // Menü: grup → sayfaları. Birden çok sayfalı grupta sayfalar üstte sekme olur.
        private static readonly (string Label, string Icon, string[] Pages)[] NavGroups =
        {
            ("NavGroupPanel",       "M3,3 H10 V12 H3 Z M14,3 H21 V8 H14 Z M14,12 H21 V21 H14 Z M3,16 H10 V21 H3 Z", new[] { "overview" }),
            ("NavGroupGames",       "M7,7 H17 A5,5 0 0 1 21.6,14 C21,17.500 18,18.500 16.500,15.500 L16,14.500 H8 L7.500,15.500 C6,18.500 3,17.500 2.400,14 A5,5 0 0 1 7,7 M8,9.500 V12.500 M6.500,11 H9.500 M16,11 H16.1", new[] { "profiles", "history" }),
            ("NavGroupPerformance", "M3,12 H7 L10,4 L14,20 L17,12 H21", new[] { "telemetry", "gpu", "benchmark" }),
            ("NavGroupNetwork",     "M7,20 V4 M3,8 L7,4 L11,8 M17,4 V20 M13,16 L17,20 L21,16", new[] { "network" }),
            ("NavGroupAudio",       "M4,9 V15 H8 L13,19 V5 L8,9 Z M17,9 A4,4 0 0 1 17,15", new[] { "devices" }),
            ("NavGroupNotify",      "M6,17 V11 A6,6 0 0 1 18,11 V17 L20,19 H4 Z M10,22 H14", new[] { "notifications" }),
            ("NavGroupSettings",    "M12,9 A3,3 0 1 1 12,15 A3,3 0 1 1 12,9 M12,2 V5 M12,19 V22 M4.2,4.2 L6.3,6.3 M17.7,17.7 L19.8,19.8 M2,12 H5 M19,12 H22 M4.2,19.8 L6.3,17.7 M17.7,6.3 L19.8,4.2", new[] { "settings", "status" })
        };

        private static readonly Dictionary<string, string> PageLabels = new()
        {
            ["overview"] = "NavShortOverview", ["profiles"] = "NavShortSonar", ["history"] = "NavShortHistory",
            ["telemetry"] = "NavShortSensors", ["gpu"] = "NavShortGpu", ["benchmark"] = "NavShortBenchmark",
            ["network"] = "NavShortNetwork", ["devices"] = "NavShortAudio", ["notifications"] = "NavShortNotify",
            ["settings"] = "NavShortSettings", ["status"] = "NavShortStatus"
        };

        // Gizlenebilen sayfalar (Ayarlar hariç: gizlenirse geri dönülemez)
        private static IEnumerable<string> HideablePages => NavGroups.SelectMany(g => g.Pages).Where(p => p != "settings");

        private PageBase PageOf(string page) => page switch
        {
            "overview"  => pageOverview,      "profiles"  => pageProfiles,  "history"  => pageHistory,
            "telemetry" => pageTelemetry,     "gpu"       => pageGpuMonitor, "benchmark" => pageBenchmark,
            "network"   => pageNetwork,       "devices"   => pageDeviceManager, "notifications" => pageNotify,
            "status"    => pageStatus,        _           => pageSettings
        };

        /// <summary>Sol menüyü ve üstteki sekmeleri açık sayfaya, gizlenen sayfalara ve kapalı modüllere göre çizer.</summary>
        private void RenderNav()
        {
            var hidden = _context.Config.HiddenNavPages;
            bool IsOff(string page) => ModuleOfPage(page) is string module && !IsModuleOn(module);

            pnlNav.Children.Clear();
            pnlTabs.Children.Clear();
            foreach (var (label, icon, pages) in NavGroups)
            {
                bool active = pages.Contains(_currentPage);
                var visible = pages.Where(p => !hidden.Contains(p) || p == _currentPage).ToList();
                if (visible.Count == 0) continue;

                var content = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                var button = new Button { Style = (Style)FindResource("NavButton"), Content = content };
                button.Foreground = (Brush)FindResource(active ? "Accent" : "TxtSecond");
                if (active) button.Background = (Brush)FindResource("AccentDim");
                button.Opacity = visible.All(IsOff) ? 0.5 : 1;
                content.Children.Add(new Viewbox
                {
                    Width = 18, Height = 18, Margin = new Thickness(0, 0, 12, 0),
                    Child = new Canvas
                    {
                        Width = 24, Height = 24,
                        Children =
                        {
                            new System.Windows.Shapes.Path
                            {
                                Data = Geometry.Parse(icon), Stroke = button.Foreground, StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round,
                                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
                            }
                        }
                    }
                });
                content.Children.Add(new TextBlock { Text = Loc.Get(label), VerticalAlignment = VerticalAlignment.Center });
                System.Windows.Automation.AutomationProperties.SetName(button, Loc.Get(label));
                string target = visible[0];
                button.Click += (s, e) => ShowPage(target);
                pnlNav.Children.Add(button);

                if (!active || visible.Count < 2) continue;
                foreach (string page in visible)
                {
                    bool current = page == _currentPage;
                    var tab = new Button
                    {
                        Style = (Style)FindResource("TabButton"), Content = Loc.Get(PageLabels[page]), Opacity = IsOff(page) ? 0.5 : 1
                    };
                    if (current)
                    {
                        tab.Foreground = (Brush)FindResource("TxtPrimary");
                        tab.BorderBrush = (Brush)FindResource("Accent");
                    }
                    tab.Click += (s, e) => ShowPage(page);
                    pnlTabs.Children.Add(tab);
                }
            }
            pnlTabs.Visibility = pnlTabs.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ── Sol alttaki durum satırları ──
        private string _connectionText = "", _activePresetText = "";
        private bool _afterburnerChecked, _afterburnerFound;

        private void RenderSystemState()
        {
            var cfg = _context.Config;
            void Line(TextBlock value, string text, string brush)
            {
                value.Text = text;
                value.Foreground = (Brush)FindResource(brush);
            }
            if (!cfg.ModuleSonar) Line(txtStateSonar, Loc.Get("OvOff"), "TxtMuted");
            else if (_isLoadingPresets && !_sonarConnected) Line(txtStateSonar, "…", "TxtMuted");
            else Line(txtStateSonar, Loc.Get(_sonarConnected ? "OvConnected" : "OvDisconnected"), _sonarConnected ? "Green" : "Amber");

            if (!cfg.ModuleGpuProfile) Line(txtStateAfterburner, Loc.Get("OvOff"), "TxtMuted");
            else if (!_afterburnerChecked) Line(txtStateAfterburner, "…", "TxtMuted");
            else Line(txtStateAfterburner, Loc.Get(_afterburnerFound ? "OvReady" : "OvMissing"), _afterburnerFound ? "Green" : "Amber");

            bool alarm = cfg.ModuleHardware && cfg.TempAlarmEnabled;
            Line(txtStateAlarm, alarm ? $"{cfg.CpuTempLimit}° / {cfg.GpuTempLimit}°" : Loc.Get("OvOff"), alarm ? "TxtPrimary" : "TxtMuted");

            bool update = _context.LastUpdateResult is { Status: UpdateCheckStatus.UpdateAvailable };
            lblStateUpdate.Visibility = txtStateUpdate.Visibility = update ? Visibility.Visible : Visibility.Collapsed;
            if (update) Line(txtStateUpdate, _context.LastUpdateResult!.Update?.Tag ?? "", "Accent");
        }

        private async void CheckAfterburner()
        {
            if (_afterburnerChecked) return;
            _afterburnerFound = await Task.Run(() => _context.AfterburnerPath != null);
            _afterburnerChecked = true;
            RenderSystemState();
        }

        private void SystemState_ToolTipOpening(object sender, System.Windows.Controls.ToolTipEventArgs e)
        {
            string preset = string.IsNullOrWhiteSpace(_activePresetText) ? "" : "\n" + _activePresetText;
            btnSystemState.ToolTip = $"{_connectionText}{preset}\n{Loc.Get("SonarWidgetHint")}";
        }

        private void SystemState_Click(object sender, RoutedEventArgs e) => ShowPage("status");

        /// <summary>İlk açılışta tepsi çağırır: durum sayfasını göster.</summary>
        public void ShowStatusPage() => ShowPage("status");

        // ══════════════════════════════════════════════════════════════
        //  Modules
        // ══════════════════════════════════════════════════════════════

        // Sayfa → onu kontrol eden modül (null: her zaman açık sayfa)
        private static string? ModuleOfPage(string page) => page switch
        {
            "devices"   => "devices",
            "gpu"       => "gpu",
            "telemetry" => "hardware",
            "benchmark" => "benchmark",
            "network"   => "network",
            _           => null
        };

        private bool IsModuleOn(string module) => module switch
        {
            "devices"  => _context.Config.ModuleAudioDevices,
            "hardware" => _context.Config.ModuleHardware,
            "gpu"      => _context.Config.GpuProfileActive,
            "benchmark" => _context.Config.ModuleBenchmark,
            "network"  => _context.Config.ModuleNetwork,
            _          => true
        };

        /// <summary>Kapalı modüllerin menüsünü ve sayfasını soluklaştırır; açık sayfa kapalıysa kartı gösterir.</summary>
        private void ApplyModuleState()
        {
            pageProfiles.ApplySonarState();   // oyun ayarları Sonar kapalıyken de kullanılır
            foreach (string key in HideablePages)
            {
                if (ModuleOfPage(key) is not string module) continue;
                bool on = IsModuleOn(module);
                PageOf(key).IsEnabled = on;
                PageOf(key).Opacity = on ? 1 : 0.35;
            }
            RenderNav();
            RenderSystemState();

            string? current = ModuleOfPage(_currentPage);
            if (current != null && !IsModuleOn(current))
            {
                txtModuleOffDesc.Text = current == "gpu" && !_context.Config.ModuleHardware
                    ? Loc.Get("ModuleGpuNeedsHardware")
                    : Loc.Get("ModuleOffDesc");
                moduleOffOverlay.Visibility = Visibility.Visible;
            }
            else
            {
                moduleOffOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private void BtnModuleEnable_Click(object sender, RoutedEventArgs e)
        {
            var cfg = _context.Config;
            switch (ModuleOfPage(_currentPage))
            {
                case "devices":  cfg.ModuleAudioDevices = true; break;
                case "hardware": cfg.ModuleHardware = true; break;
                case "gpu":      cfg.ModuleGpuProfile = true; cfg.ModuleHardware = true; break;
                case "benchmark": cfg.ModuleBenchmark = true; break;
                case "network":  cfg.ModuleNetwork = true; break;
                default: return;
            }
            _context.SaveConfig();
            _context.ReloadConfig();
            LoadInitialConfig();   // ayarlar sayfasındaki modül kutularını güncelle
            ShowPage(_currentPage);
        }

        /// <summary>Sonar modülü kapalıyken bağlantı göstergesi; açılınca preset listesi yeniden yüklensin.</summary>
        private void ShowSonarModuleOff()
        {
            _connectionText = Loc.Get("SonarModuleOff");
            _sonarConnected = false;
            _presetsLoaded = false;
            RenderSystemState();
        }

        void IPageHost.SetNavHidden(string key, bool hidden)
        {
            var list = _context.Config.HiddenNavPages;
            list.RemoveAll(k => k == key);
            if (hidden) list.Add(key);
            _context.SaveConfig();
            RenderNav();
        }

        /// <summary>Oyun taraması bildirimine tıklanınca tepsi çağırır.</summary>
        public void ShowProfilesPage() => ShowPage("profiles");

        private void ShowPage(string page)
        {
            _currentPage = page;

            var shown = PageOf(page);
            foreach (var p in Pages) p.Visibility = p == shown ? Visibility.Visible : Visibility.Collapsed;
            ApplyModuleState();
            foreach (var p in Pages.Where(p => p != shown)) p.OnHidden();
            shown.OnShown();
            if (page == "devices") pageDeviceManager.LoadAudioDevices();

            ApplyPageTelemetryDemand();
        }

        // ══════════════════════════════════════════════════════════════
        //  Data Loading
        // ══════════════════════════════════════════════════════════════
        private void LoadInitialConfig()
        {
            _isPopulatingControls = true;
            try
            {
                foreach (var page in Pages) page.LoadConfig();
                ApplyLanguage();
                pageProfiles.RenderRulesList();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Config load error: {ex.Message}");
            }
            finally
            {
                _isPopulatingControls = false;
            }
        }

        private async Task LoadSonarPresetsAsync()
        {
            if (_isLoadingPresets) return;
            if (!_context.Config.ModuleSonar)
            {
                ShowSonarModuleOff();
                return;
            }
            _isLoadingPresets = true;

            _connectionText = Loc.Get("Connecting");
            RenderSystemState();

            try
            {
                string address = await _client.GetSonarAddressAsync();
                _connectionText = Loc.Format("SonarConnectedAt", address.Replace("http://", "").Replace("https://", ""));
                _sonarConnected = true;

                _availablePresets = await _client.GetConfigsAsync();

                pageProfiles.FillDefaultPresets();

                _presetsLoaded = true;
                pageProfiles.RenderRulesList();
            }
            catch (Exception ex)
            {
                _connectionText = Loc.Get("ConnFailed");
                _sonarConnected = false;
                _activePresetText = ex.Message;
            }
            finally
            {
                _isLoadingPresets = false;
                RenderSystemState();
            }
        }

        /// <summary>Preset listesi henüz yüklenemediyse (GG kapalıydı vb.) yeniden dener.</summary>
        public void RefreshPresetsIfNeeded()
        {
            if (_presetsLoaded || _isLoadingPresets) return;
            _client.ResetAddress();
            _ = LoadSonarPresetsAsync();
        }

        /// <summary>"Windows ile başlat" kutusunu, kaydetme olaylarını tetiklemeden günceller.</summary>
        public void SetStartupChecked(bool isChecked)
        {
            _isPopulatingControls = true;
            try { pageSettings.SetStartupChecked(isChecked); }
            finally { _isPopulatingControls = false; }
        }

        /// <summary>Tray'den "Reload Config" sonrası arayüzü yeni config ile yeniden doldurur.</summary>
        public void ReloadFromConfig()
        {
            LoadInitialConfig();
            pageProfiles.SelectDefaultPreset();
            ApplyPageTelemetryDemand();
        }

        // ══════════════════════════════════════════════════════════════
        //  Tepsiden gelen bildirimler → ilgili sayfa
        // ══════════════════════════════════════════════════════════════
        /// <summary>Bir oyun oturumu geçmişe yazılınca tepsi çağırır; sayfa açıksa yeniden çizilir.</summary>
        public void RefreshHistory()
        {
            if (_currentPage == "history") pageHistory.RenderHistory();
        }

        /// <summary>Kayıt başlayınca / bitince tepsi çağırır.</summary>
        public void RefreshBenchmarks()
        {
            if (_currentPage == "benchmark") pageBenchmark.RenderBenchmarks();
        }

        /// <summary>Arka plan taraması oyun listesini/kuralları değiştirince tepsi çağırır.</summary>
        public void RefreshGameList() => pageProfiles.RenderRulesList();

        /// <summary>Tepsi oyun oturumu değiştiğinde çağırır (UI thread).</summary>
        public void OnGameSessionChanged()
        {
            if (_currentPage == "overview" && IsVisible) pageOverview.RenderOverviewGame();
        }

        /// <summary>Kayıt düğmelerini ve kartını tepsideki kaydedicinin durumuna göre günceller.</summary>
        public void UpdateRecordingState()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(UpdateRecordingState));
                return;
            }

            pageTelemetry.UpdateRecordingState();
            pageOverview.UpdateRecordingState();
        }

        /// <summary>Kontrol sonucunu ayarlar sayfasında gösterir. null = kontrol sürüyor. Her thread'den çağrılabilir.</summary>
        public void ShowUpdateStatus(UpdateCheckResult? result, bool fromLanguageChange = false)
        {
            pageSettings.ShowUpdateStatus(result, fromLanguageChange);
            Dispatcher.BeginInvoke(new Action(RenderSystemState));
        }

        /// <summary>İndirme/kurulum ilerlemesini gösterir; busy iken butonlar kilitlenir. Her thread'den çağrılabilir.</summary>
        public void ShowUpdateMessage(string message, bool busy) => pageSettings.ShowUpdateMessage(message, busy);

        /// <summary>GPU sayfasını birincil GPU ile günceller (NVIDIA, AMD veya Intel). Her thread'den çağrılabilir.</summary>
        public void UpdateGpuData(TelemetrySnapshot snapshot)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => UpdateGpuData(snapshot)));
                return;
            }
            // Pencere tepsideyken görünmeyen metinleri güncelleme; gösterilince son veri basılır
            if (!IsVisible) return;

            pageGpuMonitor.UpdateGpuData(snapshot);
        }

        public void UpdateActivePreset(string ruleName, string presetName)
        {
            if (!Dispatcher.CheckAccess())
            { Dispatcher.BeginInvoke(new Action<string, string>(UpdateActivePreset), ruleName, presetName); return; }

            bool isGame = ruleName != "Desktop";
            _lastPresetName = presetName;
            if (_currentPage == "overview" && IsVisible) pageOverview.RenderOverviewGame();
            _activePresetText = isGame ? $"{ruleName}  →  {presetName}" : $"{Loc.Get("Desktop")} ({presetName})";
        }

        // ══════════════════════════════════════════════════════════════
        //  Localization
        // ══════════════════════════════════════════════════════════════
        private void ApplyLanguage()
        {
            txtVersionBadge.Text     = "v" + UpdateService.CurrentVersion.ToString(3);
            btnMinimizeTitle.ToolTip = Loc.Get("ToolTipMinimize");
            btnMaximizeTitle.ToolTip = Loc.Get("ToolTipMaximize");
            btnCloseTitle.ToolTip    = Loc.Get("ToolTipClose");
            txtModuleOffTitle.Text   = Loc.Get("ModuleOffTitle");
            lblModuleEnable.Text     = Loc.Get("ModuleEnable");

            lblStateAlarm.Text       = Loc.Get("NotifyAlarmShort");
            lblStateUpdate.Text      = Loc.Get("OvChipUpdate");
            RenderNav();
            RenderSystemState();

            foreach (var page in Pages) page.ApplyLanguage();
            UpdateRecordingState();
        }

        // ══════════════════════════════════════════════════════════════
        //  Hardware telemetry & network
        // ══════════════════════════════════════════════════════════════
        /// <summary>Görünen sayfaya göre tepsiye telemetri ihtiyacını bildirir.</summary>
        private void ApplyPageTelemetryDemand()
        {
            bool visible = IsVisible;
            _context.SetUiTelemetryDemand("ui-telemetry", visible && _currentPage == "telemetry");
            _context.SetUiTelemetryDemand("ui-overview", visible && _currentPage == "overview");
            _context.SetUiTelemetryDemand("ui-gpu", visible && _currentPage == "gpu");
            _context.SetUiTelemetryDemand("ui-status", visible && _currentPage == "status");

            if (visible && _currentPage == "telemetry")
            {
                pageTelemetry.RefreshPawnIoHint();
                UpdateRecordingState();
            }
        }

        private void OnTelemetryUpdated(object? sender, TelemetrySnapshot snapshot)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<object?, TelemetrySnapshot>(OnTelemetryUpdated), sender, snapshot);
                return;
            }

            if (!IsVisible) return;
            if (_currentPage == "overview") pageOverview.RenderOverview(snapshot);
            else if (_currentPage == "telemetry") pageTelemetry.Render(snapshot);
        }

        // Ölçüm thread'inden saniyede bir; sayfa görünmüyorsa hiçbir şey çizilmez
        private void OnNetworkUpdated() => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_currentPage == "network" && IsVisible) pageNetwork.RenderNetwork();
        }));
    }
}
