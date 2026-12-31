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
        IReadOnlyList<(string Key, string Label)> IPageHost.NavEntries => NavItems.Select(n => (n.Key, n.Label.Text)).ToList();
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

                // Gizli pencerede sonsuz animasyon boşuna çalışmasın
                if (_pulseAnimation != null)
                {
                    if (this.IsVisible) _pulseAnimation.Resume(ledStatus);
                    else _pulseAnimation.Pause(ledStatus);
                }

                // GG açılışta kapalıysa preset listesi boş kalıyordu; pencere her açıldığında tekrar dene
                if (this.IsVisible)
                {
                    RefreshPresetsIfNeeded();
                    if (_context.LastSnapshot != null) UpdateGpuData(_context.LastSnapshot);
                }
            };

            LoadInitialConfig();
            _ = LoadSonarPresetsAsync();
            ShowPage(NavItems.FirstOrDefault(n => !_context.Config.HiddenNavPages.Contains(n.Key)).Key ?? "settings");

            // Status LED pulse animasyonunu başlat (kontrol edilebilir: pencere gizliyken duraklatılır)
            Loaded += (s, e) =>
            {
                _pulseAnimation = (System.Windows.Media.Animation.Storyboard)FindResource("PulseAnimation");
                _pulseAnimation.Begin(ledStatus, isControllable: true);
            };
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
        private System.Windows.Media.Animation.Storyboard? _pulseAnimation;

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
        private void BtnNavHome_Click(object sender, RoutedEventArgs e)
            => ShowPage("profiles");

        private void BtnNavSettings_Click(object sender, RoutedEventArgs e)
            => ShowPage("settings");

        private void BtnNavHistory_Click(object sender, RoutedEventArgs e) => ShowPage("history");
        private void BtnNavBenchmark_Click(object sender, RoutedEventArgs e) => ShowPage("benchmark");
        private void BtnNavNetwork_Click(object sender, RoutedEventArgs e) => ShowPage("network");
        private void BtnNavNotify_Click(object sender, RoutedEventArgs e) => ShowPage("notifications");

        private void BtnNavStatus_Click(object sender, RoutedEventArgs e)
            => ShowPage("status");

        private void BtnNavOverview_Click(object sender, RoutedEventArgs e)
            => ShowPage("overview");

        // ── Sol alttaki Sonar göstergesi ──
        private void SetSonarIndicator(Color color)
        {
            ledStatus.Fill = new SolidColorBrush(color);
            txtSonarLabel.Foreground = new SolidColorBrush(color);
        }

        private void SonarWidget_ToolTipOpening(object sender, System.Windows.Controls.ToolTipEventArgs e)
        {
            string preset = string.IsNullOrWhiteSpace(txtActivePreset.Text) ? "" : "\n" + txtActivePreset.Text;
            sonarWidget.ToolTip = $"{txtConnectionStatus.Text}{preset}\n{Loc.Get("SonarWidgetHint")}";
        }

        private void SonarWidget_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => ShowPage("status");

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

        /// <summary>Kapalı modüllerin menü düğmesini ve sayfasını soluklaştırır; açık sayfa kapalıysa kartı gösterir.</summary>
        private void ApplyModuleState()
        {
            var modulePages = new (Button Nav, FrameworkElement Page, string Module)[]
            {
                (btnNavDevice,    pageDeviceManager, "devices"),
                (btnNavGpu,       pageGpuMonitor,    "gpu"),
                (btnNavTelemetry, pageTelemetry,     "hardware"),
                (btnNavBenchmark, pageBenchmark,     "benchmark"),
                (btnNavNetwork,   pageNetwork,       "network"),
            };
            pageProfiles.ApplySonarState();   // oyun ayarları Sonar kapalıyken de kullanılır
            foreach (var (nav, page, module) in modulePages)
            {
                bool on = IsModuleOn(module);
                nav.Opacity = on ? 1 : 0.45;
                page.IsEnabled = on;
                page.Opacity = on ? 1 : 0.35;
            }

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
            txtConnectionStatus.Text = Loc.Get("SonarModuleOff");
            SetSonarIndicator(Color.FromRgb(120, 120, 160));
            _sonarConnected = false;
            _presetsLoaded = false;
        }

        // Menüden gizlenebilen sekmeler (Ayarlar hariç: gizlenirse geri dönülemez)
        private (string Key, Button Nav, TextBlock Label)[] NavItems => new[]
        {
            ("overview",  btnNavOverview,  lblNavOverview),
            ("profiles",  btnNavHome,      lblNavHome),
            ("devices",   btnNavDevice,    lblNavDevice),
            ("gpu",       btnNavGpu,       lblNavGpu),
            ("telemetry", btnNavTelemetry, lblNavTelemetry),
            ("history",   btnNavHistory,   lblNavHistory),
            ("benchmark", btnNavBenchmark, lblNavBenchmark),
            ("network",   btnNavNetwork,   lblNavNetwork),
            ("notifications", btnNavNotify, lblNavNotify),
            ("status",    btnNavStatus,    lblNavStatus),
        };

        private void ApplyNavVisibility()
        {
            foreach (var (key, nav, _) in NavItems)
                ((FrameworkElement)nav.Parent).Visibility =
                    _context.Config.HiddenNavPages.Contains(key) ? Visibility.Collapsed : Visibility.Visible;
        }

        void IPageHost.SetNavHidden(string key, bool hidden)
        {
            var list = _context.Config.HiddenNavPages;
            list.RemoveAll(k => k == key);
            if (hidden) list.Add(key);
            _context.SaveConfig();
            ApplyNavVisibility();
        }

        /// <summary>Oyun taraması bildirimine tıklanınca tepsi çağırır.</summary>
        public void ShowProfilesPage() => ShowPage("profiles");

        private void BtnNavTelemetry_Click(object sender, RoutedEventArgs e)
            => ShowPage("telemetry");

        private void BtnNavGpu_Click(object sender, RoutedEventArgs e)
            => ShowPage("gpu");

        private void BtnNavDevice_Click(object sender, RoutedEventArgs e)
        {
            ShowPage("devices");
            pageDeviceManager.LoadAudioDevices();
        }

        private void ShowPage(string page)
        {
            _currentPage = page;

            var pages = new (string Key, PageBase Page, UIElement Indicator, Button Nav)[]
            {
                ("overview",  pageOverview,      rectOverviewActive,  btnNavOverview),
                ("profiles",  pageProfiles,      rectHomeActive,      btnNavHome),
                ("devices",   pageDeviceManager, rectDeviceActive,    btnNavDevice),
                ("gpu",       pageGpuMonitor,    rectGpuActive,       btnNavGpu),
                ("telemetry", pageTelemetry,     rectTelemetryActive, btnNavTelemetry),
                ("history",   pageHistory,       rectHistoryActive,   btnNavHistory),
                ("benchmark", pageBenchmark,     rectBenchmarkActive, btnNavBenchmark),
                ("network",   pageNetwork,       rectNetworkActive,   btnNavNetwork),
                ("notifications", pageNotify,    rectNotifyActive,    btnNavNotify),
                ("status",    pageStatus,        rectStatusActive,    btnNavStatus),
                ("settings",  pageSettings,      rectSettingsActive,  btnNavSettings),
            };
            foreach (var (key, pageElement, indicator, nav) in pages)
            {
                bool active = key == page;
                pageElement.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                indicator.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                nav.Foreground = (Brush)FindResource(active ? "Accent" : "TxtSecond");
                nav.Background = active ? (Brush)FindResource("NavActiveBg") : Brushes.Transparent;
            }
            ApplyModuleState();
            ApplyNavVisibility();

            foreach (var (key, pageElement, _, _) in pages)
            {
                if (key == page) pageElement.OnShown();
                else pageElement.OnHidden();
            }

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

            txtConnectionStatus.Text = Loc.Get("Connecting");
            SetSonarIndicator(Color.FromRgb(120, 120, 160));

            try
            {
                string address = await _client.GetSonarAddressAsync();
                txtConnectionStatus.Text = Loc.Format("SonarConnectedAt", address.Replace("http://", "").Replace("https://", ""));
                SetSonarIndicator(Color.FromRgb(78, 201, 126));
                _sonarConnected = true;

                _availablePresets = await _client.GetConfigsAsync();

                pageProfiles.FillDefaultPresets();

                _presetsLoaded = true;
                pageProfiles.RenderRulesList();
            }
            catch (Exception ex)
            {
                txtConnectionStatus.Text = Loc.Get("ConnFailed");
                SetSonarIndicator(Color.FromRgb(224, 85, 85));
                _sonarConnected = false;
                txtActivePreset.Text = ex.Message;
            }
            finally
            {
                _isLoadingPresets = false;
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

            if (_currentPage == "overview") pageOverview.RenderOverviewChips();
            pageTelemetry.UpdateRecordingState();
            pageOverview.UpdateRecordingState();
        }

        /// <summary>Kontrol sonucunu ayarlar sayfasında gösterir. null = kontrol sürüyor. Her thread'den çağrılabilir.</summary>
        public void ShowUpdateStatus(UpdateCheckResult? result, bool fromLanguageChange = false)
            => pageSettings.ShowUpdateStatus(result, fromLanguageChange);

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
            string label = isGame
                ? $"{ruleName}  →  {presetName}"
                : $"{Loc.Get("Desktop")} ({presetName})";

            txtActivePreset.Text       = label;
            txtActivePreset.Foreground = isGame
                ? new SolidColorBrush(Color.FromRgb(78, 201, 126))
                : new SolidColorBrush(Color.FromRgb(120, 120, 160));
            ledActive.Fill = isGame
                ? new SolidColorBrush(Color.FromRgb(78, 201, 126))
                : new SolidColorBrush(Color.FromRgb(120, 120, 160));
        }

        // ══════════════════════════════════════════════════════════════
        //  Localization
        // ══════════════════════════════════════════════════════════════
        private void ApplyLanguage()
        {
            txtOnlineBadge.Text      = Loc.Get("Online");
            txtVersionBadge.Text     = "v" + UpdateService.CurrentVersion.ToString(3);
            btnMinimizeTitle.ToolTip = Loc.Get("ToolTipMinimize");
            btnMaximizeTitle.ToolTip = Loc.Get("ToolTipMaximize");
            btnCloseTitle.ToolTip    = Loc.Get("ToolTipClose");
            btnNavOverview.ToolTip   = Loc.Get("NavOverview");
            btnNavHome.ToolTip       = Loc.Get("NavHome");
            lblNavOverview.Text      = Loc.Get("NavShortOverview");
            lblNavHome.Text          = Loc.Get("NavShortSonar");
            lblNavDevice.Text        = Loc.Get("NavShortAudio");
            lblNavGpu.Text           = Loc.Get("NavShortGpu");
            lblNavTelemetry.Text     = Loc.Get("NavShortSensors");
            lblNavStatus.Text        = Loc.Get("NavShortStatus");
            lblNavHistory.Text       = Loc.Get("NavShortHistory");
            lblNavBenchmark.Text     = Loc.Get("NavShortBenchmark");
            lblNavNetwork.Text       = Loc.Get("NavShortNetwork");
            lblNavNotify.Text        = Loc.Get("NavShortNotify");
            lblNavSettings.Text      = Loc.Get("NavShortSettings");
            btnNavDevice.ToolTip     = Loc.Get("NavDeviceManager");
            btnNavGpu.ToolTip        = Loc.Get("NavGpuMonitor");
            btnNavTelemetry.ToolTip  = Loc.Get("NavTelemetry");
            btnNavSettings.ToolTip   = Loc.Get("NavSettings");
            btnNavStatus.ToolTip     = Loc.Get("NavStatus");
            txtModuleOffTitle.Text   = Loc.Get("ModuleOffTitle");
            lblModuleEnable.Text     = Loc.Get("ModuleEnable");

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
