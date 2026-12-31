using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;
using Microsoft.Win32;

namespace Warden
{
    public class TrayApplicationContext
    {
        private readonly NotifyIcon _trayIcon;
        private readonly ToolStripMenuItem _menuOpen, _menuReload, _menuDiscover, _menuExit, _menuUpdate;
        private readonly SteelSeriesClient _client;
        private readonly Application _app;
        private SonarWatcher? _watcher;
        private MainWindow? _mainWindow;
        private readonly string _appDataFolder;
        private readonly string _configPath;
        private readonly string _logPath;
        private readonly object _logLock = new();
        private readonly object _configFileLock = new();
        
        // Donanım telemetrisi: tek örnek, tepsi sahiplenir (pencere kapalıyken de alarm / GPU profili / kayıt çalışır)
        public HardwareMonitorService Telemetry { get; } = new();
        public SessionRecorder Recorder { get; }
        public GameHistory History { get; }

        // Benchmark: kayıt, kayıtlar ve global kısayol tuşu (modül açıkken)
        public BenchmarkRecorder Benchmark { get; }
        public BenchmarkStore Benchmarks { get; }
        private GlobalHotkey? _hotkey;
        private string? _hotkeyKey;

        // Kulaklık/fare pil ikonları (modül açıkken)
        private readonly BatteryTrayIcons _battery;

        /// <summary>Uygulama başına internet kullanımı ve ping (modül açıkken, pencere kapalıyken de).</summary>
        public NetworkMonitorService Network { get; }
        /// <summary>Kısayol kaydedildi mi (başka uygulama almışsa false); modül kapalıysa null.</summary>
        public bool? HotkeyRegistered { get; private set; }
        /// <summary>Benchmark sayfasındaki "sonraki kaydın etiketi"; boşsa "Kayıt N".</summary>
        public string NextBenchmarkLabel { get; set; } = "";
        private bool _benchmarkAutoLabel;   // etiket yazılmadıysa bitişte frekans/watt'tan öneri verilir
        private readonly TempAlarmMonitor _tempAlarm = new(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(10));
        private readonly SessionSummaryTracker _sessionSummary = new();
        private readonly object _telemetryHandlerLock = new();
        private readonly HashSet<string> _uiTelemetryDemand = new(StringComparer.Ordinal);
        private bool _telemetryInitialized;
        public TelemetrySnapshot? LastSnapshot { get; private set; }

        // GPU Monitor
        private readonly AfterburnerService _afterburner = new();
        private readonly GameGpuProfileState _gameGpu = new();
        private readonly object _gameGpuLock = new();
        private DateTime _lastGpuProfileApplied = DateTime.MinValue;
        private bool _gpuProfileApplied;          // Profil uygulandı (ve hedef/profil ayarı değişmedi)
        private bool _gpuDroppedBelowLimit;       // Uygulamadan sonra saat sınırın altına indi mi
        private bool _gpuIneffectiveLogged;       // "Profil işe yaramadı" logu bir kez yazılır
        private bool _afterburnerMissingLogged;   // "Afterburner yok" logu bir kez yazılır
        private (double TargetMhz, int TargetProfile) _gpuAppliedFor;

        // Güncellemeler
        private readonly UpdateService _updateService = new();
        private System.Threading.Timer? _updateTimer;
        private UpdateInfo? _pendingUpdate;
        private Version? _lastNotifiedUpdate;
        private Action? _balloonClick;   // son Windows bildirimine tıklanınca yapılacak iş
        private readonly NotificationRouter _notifications = new();
        private readonly NotificationCards _cards = new();
        private int _updateBusy;                      // kontrol/kurulum aynı anda iki kez çalışmasın
        private static readonly TimeSpan UpdateFirstCheckDelay = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);

        // Oyun taraması: açılışta diske yük bindirmemek ve GG'nin hazır olması için gecikmeli
        private int _gameScanBusy;

        // Son taramanın bulduğu kurulu oyunlar ve klasörden hesaplanan boyutlar (Geçmiş → Disk alanı)
        private volatile IReadOnlyList<DiscoveredGame>? _installedGames;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _folderSizes =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan AutoScanDelay = TimeSpan.FromSeconds(30);

        /// <summary>Son kontrol sonucu (ayarlar sayfası açılınca gösterilir).</summary>
        public UpdateCheckResult? LastUpdateResult { get; private set; }
        public UpdateInfo? PendingUpdate => _pendingUpdate;

        /// <summary>Bulunan MSIAfterburner.exe yolu (yoksa null).</summary>
        public string? AfterburnerPath => _afterburner.FindExecutable();

        // Akıllı ReloadConfig: interval değişmediğinde watcher'ı yeniden başlatmamak için
        private int _lastIntervalMs = 0;

        public AppConfig Config { get; private set; } = new();

        private static string CreateAppDataFolder()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string folder = Path.Combine(appData, "Warden");
            Directory.CreateDirectory(Path.Combine(folder, "logs")); // Var olan klasörde no-op
            return folder;
        }

        public TrayApplicationContext(Application app)
        {
            _app = app;

            // Config her zaman %AppData%\Warden altında tutulur. Eskiden önce çalışma dizinindeki
            // "config.json" deneniyordu; Görev Zamanlayıcı ile açılışta (System32) ve elle açılışta (exe klasörü)
            // farklı config dosyaları kullanılabiliyordu.
            _appDataFolder = CreateAppDataFolder();
            _configPath = Path.Combine(_appDataFolder, "config.json");
            _logPath = Path.Combine(_appDataFolder, "logs", "service.log");

            _client = new SteelSeriesClient();
            Recorder = new SessionRecorder(Path.Combine(_appDataFolder, "sessions"));
            History = new GameHistory(Path.Combine(_appDataFolder, "history.json"));
            Benchmark = new BenchmarkRecorder(() => LastSnapshot);
            Benchmarks = new BenchmarkStore(Path.Combine(_appDataFolder, "benchmarks"));
            Recorder.StateChanged += () =>
            {
                UpdateTelemetryDemand();
                _app.Dispatcher.BeginInvoke(new Action(() => _mainWindow?.UpdateRecordingState()));
            };
            Telemetry.TelemetryUpdated += OnTelemetryUpdated;

            _trayIcon = new NotifyIcon
            {
                Icon = LoadIcon(),
                Text = "Warden",
                Visible = true
            };
            Network = new NetworkMonitorService(Log);
            Network.IncidentEnded += OnPingIncidentEnded;
            _battery = new BatteryTrayIcons(_app.Dispatcher, () => Config, Log, text => Notify(NotifyKind.Battery, text, ToolTipIcon.Warning));
            _trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    ShowMainWindow();
            };
            _trayIcon.BalloonTipClicked += (s, e) => _balloonClick?.Invoke();

            // 2. Context Menu (metinler her açılışta seçili dile göre yenilenir)
            // Menü bir kez oluşturulur; dil değişince yalnızca metinler güncellenir (UpdateTrayMenu)
            var contextMenu = new ContextMenuStrip();
            _menuOpen     = new ToolStripMenuItem("", null, (s, e) => ShowMainWindow());
            _menuReload   = new ToolStripMenuItem("", null, (s, e) => ReloadConfigFromDisk());
            _menuDiscover = new ToolStripMenuItem("", null, async (s, e) => await DiscoverFromTray());
            _menuExit     = new ToolStripMenuItem("", null, (s, e) => Exit());
            _menuUpdate   = new ToolStripMenuItem("", null, (s, e) => _ = ConfirmAndInstallUpdateAsync()) { Visible = false };
            contextMenu.Items.Add(_menuUpdate);
            contextMenu.Items.Add(_menuOpen);
            contextMenu.Items.Add(_menuReload);
            contextMenu.Items.Add(_menuDiscover);
            contextMenu.Items.Add(new ToolStripSeparator());
            contextMenu.Items.Add(_menuExit);
            contextMenu.Opening += (s, e) => UpdateTrayMenu();
            _trayIcon.ContextMenuStrip = contextMenu;

            // 3. Load config and start watcher (menü metinleri de burada seçili dile göre ayarlanır)
            LoadConfigAndStart();

            // 4. Güncelleme kontrolü (önceki güncellemeden kalan setup dosyalarını da temizler)
            UpdateService.CleanupOldDownloads();
            ApplyUpdateSchedule();

            // 4b. Yüklü oyunları arka planda tara (yeni / kaldırılan oyunlar, GG profili ataması)
            _ = AutoScanGamesOnStartupAsync();

            // 5. Pre-create MainWindow on background idle dispatcher so opening from tray is instantaneous (0ms)
            _app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                try
                {
                    if (_mainWindow == null)
                    {
                        _mainWindow = new MainWindow(this, _client);
                        _mainWindow.Closed += (s, e) => _mainWindow = null;
                    }

                    // İlk açılış: neyin çalışıp neyin eksik olduğunu gösteren durum sayfasıyla aç
                    if (!Config.FirstRunCompleted)
                    {
                        Config.FirstRunCompleted = true;
                        SaveConfig();
                        _mainWindow.ShowStatusPage();
                        ShowMainWindow();
                    }
                }
                catch (Exception ex)
                {
                    Log($"[Preload] MainWindow creation notice: {ex.Message}");
                }
            }));
        }

        /// <summary>İkonu EmbeddedResource'tan yükler; hata halinde sistem ikonu kullanılır.</summary>
        private static System.Drawing.Icon LoadIcon()
        {
            try
            {
                var asm    = System.Reflection.Assembly.GetExecutingAssembly();
                // Embedded resource adı: <AssemblyName>.<filename> şeklinde oluşur
                string name = asm.GetManifestResourceNames()
                                 .FirstOrDefault(n => n.EndsWith("icon.ico",
                                     System.StringComparison.OrdinalIgnoreCase)) ?? "";
                if (!string.IsNullOrEmpty(name))
                {
                    using var stream = asm.GetManifestResourceStream(name)!;
                    return new System.Drawing.Icon(stream);
                }
            }
            catch { }
            // Fallback: uygulama varsayılan ikonu
            return System.Drawing.SystemIcons.Application;
        }

        /// <summary>Tray menüsü metinlerini seçili dile göre günceller (menü her açılışta da çağırır).</summary>
        public void UpdateTrayMenu()
        {
            _menuOpen.Text     = Loc.Get("TrayOpenSettings");
            _menuReload.Text   = Loc.Get("TrayReloadConfig");
            _menuDiscover.Text = Loc.Get("TrayDiscoverPresets");
            _menuDiscover.Visible = Config.ModuleSonar;   // Sonar kapalıyken GG'ye bağlanan menü öğesi yok
            _menuExit.Text     = Loc.Get("TrayExit");
            _menuUpdate.Visible = _pendingUpdate != null;
            if (_pendingUpdate != null)
                _menuUpdate.Text = Loc.Format("TrayInstallUpdate", _pendingUpdate.Tag);
        }

        /// <summary>
        /// Bellekteki Config değişikliklerini (UI'dan) çalışan servislere uygular. Diskten okumaz.
        /// </summary>
        public void ReloadConfig()
        {
            Config.CheckIntervalMilliseconds = Math.Clamp(Config.CheckIntervalMilliseconds,
                AppConfig.MinCheckIntervalMs, AppConfig.MaxCheckIntervalMs);
            Loc.CurrentLang = Config.Language;
            ApplyStartupIfChanged();
            ApplyUpdateSchedule();
            ApplyModuleChanges();
            UpdateTelemetryDemand();

            // Interval değiştiyse veya watcher hiç oluşturulmadıysa → watcher'ı yeniden oluştur
            if (_watcher == null || Config.CheckIntervalMilliseconds != _lastIntervalMs)
            {
                StartWatcher();
                return;
            }

            // Sadece kural/preset değiştiyse → watcher'ı durdurmadan hot-update.
            // (Eskiden her ayar değişiminde schtasks.exe 3-4 kez senkron çalıştırılıyor ve
            //  cihaz denetim zamanlayıcısı sıfırlanıyordu; artık gerek yok.)
            _watcher.UpdateConfig(Config.DefaultPresetId, Config.WatchedGames());
            _watcher.SetSwitchingEnabled(Config.ModuleSonar);
        }

        /// <summary>
        /// Kapatılan modülün arka plan işini durdurur, açılanı başlatır. Sonar (StartWatcher / hot-update) ve
        /// telemetri (UpdateTelemetryDemand) kendi yerlerinde uygulanır.
        /// </summary>
        private void ApplyModuleChanges()
        {
            if (Config.ModuleAudioDevices != (_deviceEnforceTimer != null))
                StartDeviceEnforcement();

            if (!Config.ModuleHardware && Recorder.IsRecording)
            {
                Recorder.Stop();
                Log("[Recorder] Recording stopped (hardware module off).");
            }

            ApplyGameGpuProfile();   // oyundayken profil değişmiş veya modül kapatılmış olabilir
            ApplyBenchmarkHotkey();
            ApplyDeviceBattery();
            ApplyNetworkMonitor();
        }

        private void ApplyNetworkMonitor()
        {
            if (Config.ModuleNetwork) Network.Start();
            else Network.Stop();
        }

        private void ApplyDeviceBattery()
        {
            if (Config.ModuleDeviceBattery) { _battery.Start(); _battery.Refresh(); }
            else _battery.Stop();
        }

        // ── Benchmark ───────────────────────────────────────────────────

        /// <summary>Modül açıksa Ctrl+Shift+&lt;tuş&gt; kaydedilir; kapanınca bırakılır ve süren kayıt bitirilir.</summary>
        private void ApplyBenchmarkHotkey()
        {
            string? want = Config.ModuleBenchmark ? Config.BenchmarkHotkey : null;
            if (want == _hotkeyKey) return;

            _hotkey?.Dispose();
            _hotkey = null;
            _hotkeyKey = want;
            HotkeyRegistered = null;

            if (want == null)
            {
                if (Benchmark.IsRecording) StopBenchmark();
                return;
            }

            _hotkey = new GlobalHotkey(GlobalHotkey.Parse(want));
            _hotkey.Pressed += ToggleBenchmark;
            HotkeyRegistered = _hotkey.IsRegistered;
            Log(_hotkey.IsRegistered
                ? $"[Benchmark] Hotkey Ctrl+Shift+{want} registered."
                : $"[Benchmark] Hotkey Ctrl+Shift+{want} is taken by another application.");
        }

        public void ToggleBenchmark()
        {
            if (Benchmark.IsRecording) StopBenchmark();
            else StartBenchmark();
        }

        private void StartBenchmark()
        {
            string label = NextBenchmarkLabel.Trim();
            _benchmarkAutoLabel = label.Length == 0;
            if (_benchmarkAutoLabel) label = Loc.Format("BenchmarkAutoLabel", Benchmarks.Count() + 1);
            string game = ActiveGame != null ? GameDisplayName(ActiveGame) : "";

            Benchmark.Start(label, game);
            UpdateTelemetryDemand();   // kayıt boyunca sensörler saniyede bir
            Log($"[Benchmark] Started: {label} ({game})");
            Notify(NotifyKind.Benchmark, Loc.Format("BenchmarkStarted", label, "Ctrl+Shift+" + Config.BenchmarkHotkey));
            _app.Dispatcher.BeginInvoke(new Action(() => _mainWindow?.RefreshBenchmarks()));
        }

        /// <summary>
        /// Kuralı olmayan oyun: RTSS'in exe yolu taramanın bildiği bir kurulum klasörünün içindeyse oyunun adı,
        /// değilse bilinen exe adı, o da yoksa exe dosya adı.
        /// </summary>
        private string BenchmarkGameName(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return "";
            var installed = _installedGames?.FirstOrDefault(g =>
                !string.IsNullOrEmpty(g.InstallPath) &&
                exePath.StartsWith(Path.TrimEndingDirectorySeparator(g.InstallPath) + Path.DirectorySeparatorChar,
                                   StringComparison.OrdinalIgnoreCase));
            return installed?.GameName ?? GameDisplayName(Path.GetFileName(exePath));
        }

        private void StopBenchmark()
        {
            var run = Benchmark.Stop();
            UpdateTelemetryDemand();
            if (run == null) return;
            if (string.IsNullOrEmpty(run.Game)) run.Game = BenchmarkGameName(Benchmark.LastTargetPath);

            // Menü / yükleme aralarından turlara böl; her tura gözlenen GPU frekansı ve watt'tan etiket öner
            int warmup = Config.BenchmarkWarmupSeconds;
            var laps = BenchmarkLaps.AutoSplit(run);
            if (laps.Count >= 2)
            {
                foreach (var lap in laps) lap.Label = LapLabels.Suggest(run, lap, warmup);
                run.Segments = laps;
            }
            if (_benchmarkAutoLabel)
                run.Label = laps.Count >= 2
                    ? Loc.Format("BenchmarkLapCount", laps.Count)
                    : LapLabels.Suggest(run, new BenchmarkSegment { Start = 0, End = run.DurationSeconds }, warmup);

            try { Benchmarks.Save(run); }
            catch (Exception ex) { Log($"[Benchmark] Save failed: {ex.Message}"); }

            var summary = BenchmarkStats.Compute(run, Config.BenchmarkWarmupSeconds);
            string text = Loc.Format("BenchmarkStopped", run.Label, Loc.Duration(TimeSpan.FromSeconds(run.DurationSeconds)));
            if (summary.AvgFps is double fps)
                text += "\n" + Loc.Format("BenchmarkStoppedFps", Math.Round(fps), summary.Low1Fps is double low ? Math.Round(low).ToString() : "–");
            if (run.Segments != null)
                text += "\n" + Loc.Format("BenchmarkSplitInto", run.Segments.Count);
            if (run.DurationSeconds < Config.BenchmarkWarmupSeconds + 5)
                text += "\n" + Loc.Get("BenchmarkTooShort");

            Log($"[Benchmark] Stopped: {run.Label}, {run.DurationSeconds:0}s, {run.Samples.Count} samples, {run.FrameTimesMs.Length} frames, exact={run.FrameTimesExact}");
            Notify(NotifyKind.Benchmark, text);
            _app.Dispatcher.BeginInvoke(new Action(() => _mainWindow?.RefreshBenchmarks()));
        }

        /// <summary>Tray menüsündeki "Reload Config": config.json'ı diskten yeniden okur.</summary>
        private void ReloadConfigFromDisk()
        {
            LoadConfigAndStart();
            _mainWindow?.ReloadFromConfig();
        }

        private void StartWatcher()
        {
            _watcher?.Stop();
            _watcher = new SonarWatcher(
                _client,
                Config.CheckIntervalMilliseconds,
                Config.DefaultPresetId,
                Config.WatchedGames(),
                OnPresetChanged,
                OnActiveWindowChanged,
                Log,
                OnConnectionLost,
                OnConnectionRestored,
                OnGameSessionChanged,
                ActiveGame
            );
            _watcher.SetSwitchingEnabled(Config.ModuleSonar);
            _watcher.Start();
            _lastIntervalMs = Config.CheckIntervalMilliseconds;
        }

        private readonly object _windowLock = new();
        private bool _isOpeningWindow = false;
        private DateTime _lastTrayClickTime = DateTime.MinValue;

        public void ShowMainWindow()
        {
            var now = DateTime.UtcNow;
            lock (_windowLock)
            {
                if ((now - _lastTrayClickTime).TotalMilliseconds < 350)
                {
                    return; // Ignore rapid duplicate clicks within 350ms
                }
                _lastTrayClickTime = now;
            }

            // Run on WPF UI thread
            _app.Dispatcher.Invoke(() =>
            {
                if (_isOpeningWindow) return;
                _isOpeningWindow = true;

                try
                {
                    if (_mainWindow == null)
                    {
                        _mainWindow = new MainWindow(this, _client);
                        _mainWindow.Closed += (s, e) => _mainWindow = null;
                    }

                    // Enforce single-window guarantee across Application.Current.Windows
                    foreach (Window w in _app.Windows)
                    {
                        if (w is MainWindow mw && mw != _mainWindow)
                        {
                            try { mw.Close(); } catch { }
                        }
                    }

                    if (_mainWindow.WindowState == WindowState.Minimized)
                    {
                        _mainWindow.WindowState = WindowState.Normal;
                    }

                    if (!_mainWindow.IsVisible)
                    {
                        _mainWindow.Show();
                    }

                    _mainWindow.Activate();
                    _mainWindow.Topmost = true;
                    _mainWindow.Topmost = false;
                    _mainWindow.Focus();
                }
                catch (Exception ex)
                {
                    Log($"[ShowMainWindow Error] {ex.Message}");
                }
                finally
                {
                    _isOpeningWindow = false;
                }
            });
        }

        private void LoadConfigAndStart()
        {
            try
            {
                Log("Loading configuration...");

                MigrateLegacyConfig();
                Config = ReadConfigFromDisk();

                // Apply Localization
                Loc.CurrentLang = Config.Language;
                UpdateTrayMenu();

                // Apply Startup Registry / Task (arka planda, yalnızca gerekirse)
                ApplyStartupIfChanged();

                StartWatcher();

                // Donanım telemetrisi (GPU profili / sıcaklık alarmı açıksa arka planda çalışır)
                UpdateTelemetryDemand(reinitialize: true);

                // Cihazları otomatik devre dışı bırakma ve sürekli denetimi başlat
                StartDeviceEnforcement();

                ApplyGameGpuProfile();
                ApplyBenchmarkHotkey();
                ApplyDeviceBattery();
                if (!Network.IsRunning) NetworkTraceSession.StopOrphan();   // önceki çökmeden kalan ölçüm oturumu
                ApplyNetworkMonitor();
            }
            catch (Exception ex)
            {
                Log($"Error loading config: {ex}");
                MessageBox.Show($"Error loading config: {ex.Message}", "Warden Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>Eski sürümlerin config dosyalarını (ilk açılışta) AppData'ya taşır.</summary>
        private void MigrateLegacyConfig()
        {
            if (File.Exists(_configPath)) return;

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var candidates = new (string Path, string Label)[]
            {
                (Path.Combine(appData, "PCWarden", "config.json"), "PCWarden"),
                (Path.Combine(appData, "SonarEQChanger", "config.json"), "SonarEQChanger"),
                (Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json"), "application folder"),
                (Path.Combine(Environment.CurrentDirectory, "config.json"), "working directory")
            };

            foreach (var (path, label) in candidates)
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    File.Copy(path, _configPath);
                    Log($"Migrated config.json from {label}: {path}");
                    return;
                }
                catch (Exception ex)
                {
                    Log($"Config migration from {label} failed: {ex.Message}");
                }
            }
        }

        private AppConfig ReadConfigFromDisk()
        {
            if (!File.Exists(_configPath))
            {
                // Yer tutucu ("CHANGE_ME") preset/kural yazılmaz: bunlar GG'ye geçersiz istek gönderip
                // gereksiz hata/bağlantı uyarısı üretiyordu. Kullanıcı arayüzden seçer.
                var fresh = new AppConfig();
                fresh.Normalize();
                Config = fresh;
                SaveConfig();
                Log($"Default config.json created at: {_configPath}");
                return fresh;
            }

            try
            {
                string configJson;
                lock (_configFileLock) configJson = File.ReadAllText(_configPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(configJson) ?? new AppConfig();
                cfg.Normalize();
                return cfg;
            }
            catch (JsonException ex)
            {
                // Bozuk JSON: uygulamayı çalışmaz bırakmak yerine yedekle ve varsayılanla devam et
                string backup = _configPath + $".corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
                try { File.Copy(_configPath, backup, overwrite: true); } catch { }
                Log($"config.json is corrupt ({ex.Message}). Backup: {backup}. Loading defaults.");
                ShowNotification(Loc.Get("ConfigCorrupt"), ToolTipIcon.Warning, NotifyLevel.Important);

                var fresh = new AppConfig();
                fresh.Normalize();
                return fresh;
            }
        }

        private System.Threading.Timer? _deviceEnforceTimer;

        private void StartDeviceEnforcement()
        {
            _deviceEnforceTimer?.Dispose();
            _deviceEnforceTimer = null;
            if (!Config.ModuleAudioDevices) return;

            // İlk çalıştırma gecikmeli (DeviceDisableDelaySeconds), ardından her 30 saniyede bir otomatik denetim
            int initialDelayMs = Math.Max(0, Config.DeviceDisableDelaySeconds) * 1000;
            _deviceEnforceTimer = new System.Threading.Timer(_ =>
            {
                try
                {
                    // UI thread listeleri değiştirebilir → arka planda gezmeden önce kopyala
                    var cfg = Config;
                    var ids = cfg.DisabledDevices.ToList();
                    var names = cfg.DisabledDeviceNames.ToList();
                    if (ids.Count > 0 || names.Count > 0)
                    {
                        AudioDeviceEnforcer.EnforceDisabledDevices(ids, names);
                    }
                }
                catch { }
            }, null, initialDelayMs, 30000); // SteelSeries GG güncellense bile 30 sn içinde tekrar gizler
        }

        private bool? _lastStartupState = null;
        private bool _legacyStartupCleaned = false;
        private readonly object _startupLock = new();     // yalnızca _lastStartupState için (kısa süreli)
        private readonly object _startupRunLock = new();  // schtasks çalıştırmalarını sıraya koyar (arka planda)

        public void SaveConfig()
        {
            try
            {
                string json = JsonSerializer.Serialize(Config, new JsonSerializerOptions { WriteIndented = true });

                // Atomik yazma: önce geçici dosyaya yaz, sonra değiştir. Yazma sırasında çökme/elektrik kesintisi
                // olursa config.json yarım kalıp bozulmaz.
                lock (_configFileLock)
                {
                    string tmp = _configPath + ".tmp";
                    File.WriteAllText(tmp, json);
                    File.Move(tmp, _configPath, overwrite: true);
                }

                // Reapply settings that might have changed
                Loc.CurrentLang = Config.Language;
                ApplyStartupIfChanged();
            }
            catch (Exception ex)
            {
                Log($"Failed to save config: {ex.Message}");
            }
        }

        /// <summary>
        /// Başlangıç görevi yalnızca ayar değiştiğinde (veya ilk açılışta) güncellenir ve schtasks.exe
        /// arka planda çalıştırılır; UI thread'i bloklanmaz.
        /// </summary>
        private void ApplyStartupIfChanged()
        {
            bool enable = Config.StartWithWindows;
            lock (_startupLock)
            {
                if (_lastStartupState == enable) return;
                _lastStartupState = enable;
            }

            Task.Run(() =>
            {
                lock (_startupRunLock)
                {
                    // Arada ayar tekrar değiştiyse eski isteği uygulama
                    bool? latest;
                    lock (_startupLock) latest = _lastStartupState;
                    if (latest != enable) return;
                    SetStartup(enable);
                }
            });
        }

        private static void RunSchtasks(string args)
        {
            using var proc = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow  = true
            });
            if (proc != null && !proc.WaitForExit(10000))
            {
                try { proc.Kill(); } catch { }
            }
        }

        private static void DeleteRunKeyValue(string name)
        {
            try
            {
                using var regKey = Microsoft.Win32.Registry.CurrentUser
                    .OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true);
                if (regKey?.GetValue(name) != null)
                    regKey.DeleteValue(name);
            }
            catch { }
        }

        private void SetStartup(bool enable)
        {
            // Registry Run key, requireAdministrator yetkisindeki uygulamaları başlatamaz.
            // Task Scheduler /rl highest ile UAC olmadan admin yetkisiyle başlatma sağlanır.
            try
            {
                const string taskName = "Warden";

                // Eski task ve registry anahtarlarını temizle (oturum başına bir kez yeterli)
                if (!_legacyStartupCleaned)
                {
                    _legacyStartupCleaned = true;
                    foreach (var oldTask in new[] { "PCWarden", "SonarEQChanger" })
                    {
                        try { RunSchtasks($"/delete /tn \"{oldTask}\" /f"); } catch { }
                        DeleteRunKeyValue(oldTask);
                    }
                }

                if (enable)
                {
                    string exePath = Environment.ProcessPath ?? "";
                    if (string.IsNullOrEmpty(exePath)) return;

                    // Eski Registry kaydını temizle
                    DeleteRunKeyValue(taskName);

                    // Exe klasörü standart kullanıcılarca yazılabiliyorsa yönetici yetkili görev bir yetki yükseltme
                    // kapısıdır (exe/DLL değiştirilip sonraki oturumda admin olarak çalıştırılabilir) → kaydetme, varsa kaldır.
                    if (InstallLocationGuard.IsWritableByNonAdmins(exePath, out string reason))
                    {
                        RunSchtasks($"/delete /tn \"{taskName}\" /f");
                        Log($"Startup task NOT registered (insecure install location): {reason}");
                        _app.Dispatcher.BeginInvoke(new Action(() => OnInsecureStartupLocation(exePath, reason)));
                        return;
                    }

                    // /tr değeri içinde exe yolu her zaman tırnaklanır (iç tırnaklar \" ile kaçırılır)
                    // /it  = yalnızca oturum açık kullanıcı için çalış
                    // /rl highest = en yüksek yetkiyle başlat (UAC bypass)
                    // /f   = varsa üstüne yaz
                    string args = $"/create /tn \"{taskName}\" /tr \"\\\"{exePath}\\\"\" /sc onlogon /rl highest /it /f";
                    RunSchtasks(args);
                    Log($"Startup task registered: {exePath}");
                }
                else
                {
                    RunSchtasks($"/delete /tn \"{taskName}\" /f");
                    DeleteRunKeyValue(taskName);
                }
            }
            catch (Exception ex)
            {
                Log($"SetStartup error: {ex.Message}");
            }
        }

        /// <summary>
        /// Güvensiz kurulum konumunda "Windows ile başlat" kapatılır ve kullanıcıya nedeni anlatılır (UI thread).
        /// </summary>
        private void OnInsecureStartupLocation(string exePath, string reason)
        {
            Config.StartWithWindows = false;
            SaveConfig();
            _mainWindow?.SetStartupChecked(false);

            string folder = Path.GetDirectoryName(exePath) ?? exePath;
            MessageBox.Show(Loc.Format("StartupInsecureBody", folder, reason),
                            Loc.Get("StartupInsecureTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // ── Oyun taraması ───────────────────────────────────────────────

        /// <summary>
        /// Yüklü oyunları tarar ve sonucu config'e işler (UI thread'inde). GG'ye ulaşılamazsa oyunlar yine eklenir,
        /// yalnızca profil ataması yapılmaz. Başka bir tarama sürüyorsa null döner.
        /// </summary>
        public async Task<GameSyncResult?> SyncGamesAsync()
        {
            if (Interlocked.CompareExchange(ref _gameScanBusy, 1, 0) != 0) return null;
            try
            {
                var games = await Task.Run(GameScanner.ScanAllGames);
                _installedGames = games;

                List<SonarConfig>? presets = null;
                if (Config.ModuleSonar)   // Sonar kapalıysa GG'ye istek yok; oyunlar yine listeye eklenir
                {
                    try { presets = await _client.GetConfigsAsync(); }
                    catch (Exception ex) { Log($"[Game scan] GG presets unavailable, skipping profile assignment: {ex.Message}"); }
                }

                GameSyncResult result = null!;
                await _app.Dispatcher.InvokeAsync(() =>
                {
                    result = GameLibrarySync.Apply(Config, games, presets);
                    SaveConfig();
                    if (result.HasChanges) ReloadConfig();
                    _mainWindow?.RefreshGameList();
                });

                Log($"[Game scan] {games.Count} games; added {result.Added.Count}, GG profile assigned {result.Assigned.Count}, removed {result.Removed.Count}.");
                return result;
            }
            finally
            {
                Interlocked.Exchange(ref _gameScanBusy, 0);
            }
        }

        private async Task AutoScanGamesOnStartupAsync()
        {
            try
            {
                await Task.Delay(AutoScanDelay);
                if (!Config.AutoScanGames) return;

                var result = await SyncGamesAsync();
                if (result == null) return;

                var lines = new List<string>();
                if (result.Added.Count > 0)    lines.Add(Loc.Format("AutoScanAdded", JoinNames(result.Added)));
                if (result.Assigned.Count > 0) lines.Add(Loc.Format("AutoScanAssigned", JoinNames(result.Assigned)));
                if (result.Removed.Count > 0)  lines.Add(Loc.Format("AutoScanRemoved", JoinNames(result.Removed)));
                if (lines.Count > 0)
                    Notify(NotifyKind.GameScan, string.Join("\n", lines),
                           onClick: () => { ShowMainWindow(); _mainWindow?.ShowProfilesPage(); });

                // Oyun diski dolmak üzereyse (günde en fazla bir kez)
                if (Config.IsNotifyOn(NotifyKind.LowDiskSpace) && LowDiskSpaceWarning() is string lowSpace)
                    Notify(NotifyKind.LowDiskSpace, lowSpace, ToolTipIcon.Warning);
            }
            catch (Exception ex)
            {
                Log($"[Game scan] Startup scan failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Oyun kurulu bir sürücüde boş alan azsa uyarı metni döndürür; aynı gün ikinci kez uyarmaz.
        /// </summary>
        private string? LowDiskSpaceWarning()
        {
            var games = _installedGames;
            if (games == null) return null;
            var low = DiskUsage.Drives(games.Select(g => g.InstallPath)).Where(d => d.IsLow).ToList();
            if (low.Count == 0 || Config.LastLowSpaceWarningDate == DateTime.Today) return null;

            Config.LastLowSpaceWarningDate = DateTime.Today;
            _app.Dispatcher.Invoke(SaveConfig);
            var d = low[0];
            Log($"[Disk] Low space on {d.Drive}: {d.FreeBytes / (1024 * 1024 * 1024)} GB free");
            return Loc.Format("LowDiskSpace", d.Drive, FormatBytes(d.FreeBytes), Math.Round(d.FreeRatio * 100));
        }

        /// <summary>Son taramanın kurulu oyunları; henüz tarama yapılmadıysa ayarlara dokunmadan bir kez tarar.</summary>
        public async Task<IReadOnlyList<DiscoveredGame>> GetInstalledGamesAsync()
        {
            var games = _installedGames;
            if (games != null) return games;
            games = await Task.Run(GameScanner.ScanAllGames);
            _installedGames = games;
            return games;
        }

        /// <summary>
        /// Mağazanın boyut bilgisi olmayan oyunların klasör boyutlarını arka planda hesaplar (önbellekli).
        /// </summary>
        public async Task<IReadOnlyDictionary<string, long>> GetFolderSizesAsync(IEnumerable<DiscoveredGame> games)
        {
            var missing = games.Where(g => g.SizeBytes == null && !string.IsNullOrEmpty(g.InstallPath) &&
                                           !_folderSizes.ContainsKey(g.InstallPath))
                               .Select(g => g.InstallPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (missing.Count > 0)
            {
                await Task.Run(() =>
                {
                    foreach (var path in missing) _folderSizes[path] = DiskUsage.FolderSize(path);
                });
            }
            return new Dictionary<string, long>(_folderSizes, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>"86,0 GB" / "512 MB"</summary>
        public static string FormatBytes(long bytes)
            => bytes >= 1024L * 1024 * 1024
                ? $"{bytes / (1024.0 * 1024 * 1024):0.0} GB"
                : $"{bytes / (1024.0 * 1024):0} MB";

        // Balon bildirimi metni ~255 karakterle sınırlı: ilk 3 ad + "+N"
        private static string JoinNames(List<string> names)
            => string.Join(", ", names.Take(3)) + (names.Count > 3 ? $" +{names.Count - 3}" : "");

        // ── Güncellemeler ───────────────────────────────────────────────

        /// <summary>Otomatik kontrol ayarına göre zamanlayıcıyı başlatır/durdurur.</summary>
        private void ApplyUpdateSchedule()
        {
            if (Config.AutoCheckUpdates)
            {
                _updateTimer ??= new System.Threading.Timer(
                    async _ => await CheckForUpdatesAsync(manual: false),
                    null, UpdateFirstCheckDelay, UpdateCheckInterval);
            }
            else
            {
                _updateTimer?.Dispose();
                _updateTimer = null;
            }
        }

        /// <summary>GitHub'da yeni sürüm var mı bakar; sonucu ayarlar sayfasına ve (otomatikse) tepsiye bildirir.</summary>
        public async Task<UpdateCheckResult> CheckForUpdatesAsync(bool manual)
        {
            if (Interlocked.CompareExchange(ref _updateBusy, 1, 0) != 0)
                return LastUpdateResult ?? new UpdateCheckResult(UpdateCheckStatus.Error, null, "busy");

            try
            {
                if (manual) PostUpdateStatus(null);   // "kontrol ediliyor"
                var result = await _updateService.CheckAsync().ConfigureAwait(false);

                // Aynı "erişilemedi" durumunu her 6 saatte bir loglamaya gerek yok
                if (result.Status != LastUpdateResult?.Status || result.Status == UpdateCheckStatus.UpdateAvailable)
                    Log($"[Update] {result.Status}: {result.Message} (current {UpdateService.CurrentVersion.ToString(3)})");

                LastUpdateResult = result;
                if (result.Status == UpdateCheckStatus.UpdateAvailable && result.Update != null)
                {
                    _pendingUpdate = result.Update;
                    if (!manual && _lastNotifiedUpdate != result.Update.Version)
                    {
                        _lastNotifiedUpdate = result.Update.Version;
                        Notify(NotifyKind.Update, Loc.Format("UpdateBalloon", result.Update.Tag), onClick: () => _ = ConfirmAndInstallUpdateAsync());
                    }
                }
                else if (result.Status == UpdateCheckStatus.UpToDate)
                {
                    _pendingUpdate = null;
                }

                PostUpdateStatus(result);
                return result;
            }
            finally
            {
                Interlocked.Exchange(ref _updateBusy, 0);
            }
        }

        /// <summary>Kullanıcıya sorar, onaylarsa indirip kurar (UI thread'inden çağrılır).</summary>
        public async Task ConfirmAndInstallUpdateAsync()
        {
            var update = _pendingUpdate;
            if (update == null) return;

            var answer = MessageBox.Show(Loc.Format("UpdateConfirm", update.Tag), Loc.Get("UpdateConfirmTitle"),
                                         MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            if (Interlocked.CompareExchange(ref _updateBusy, 1, 0) != 0) return;
            try
            {
                var progress = new Progress<double>(p =>
                    _mainWindow?.ShowUpdateMessage(Loc.Format("UpdateDownloading", (int)Math.Round(p * 100)), busy: true));

                int exitCode = await _updateService.DownloadAndInstallAsync(update, progress, Log, onInstallerStarted: () =>
                {
                    // Setup başladı: birazdan Warden'ı kapatıp yeni sürümü açacak. Kapanınca tepside
                    // "hayalet" ikon kalmasın diye ikon şimdiden gizlenir.
                    _app.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _mainWindow?.ShowUpdateMessage(Loc.Get("UpdateInstalling"), busy: true);
                        _mainWindow?.Hide();
                        _trayIcon.Visible = false;
                    }));
                });

                // Buraya gelindiyse setup Warden'ı kapatmadan bitti → iptal edildi veya başarısız oldu
                await _app.Dispatcher.InvokeAsync(() =>
                {
                    _trayIcon.Visible = true;
                    _mainWindow?.ShowUpdateMessage(Loc.Get("UpdateCancelled"), busy: false);
                });
                ShowNotification(Loc.Get("UpdateCancelled"), ToolTipIcon.Warning, NotifyLevel.Normal);
                Log($"[Update] Installer exit code {exitCode}");
            }
            catch (Exception ex)
            {
                Log($"[Update] Failed: {ex}");
                string reason = ex is InvalidDataException ? Loc.Get("UpdateHashMismatch") : ex.Message;
                await _app.Dispatcher.InvokeAsync(() =>
                {
                    _trayIcon.Visible = true;
                    _mainWindow?.ShowUpdateMessage(Loc.Format("UpdateFailed", reason), busy: false);
                });
                ShowNotification(Loc.Format("UpdateFailed", reason), ToolTipIcon.Error, NotifyLevel.Normal);
            }
            finally
            {
                Interlocked.Exchange(ref _updateBusy, 0);
            }
        }

        private void PostUpdateStatus(UpdateCheckResult? result)
        {
            _app.Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateTrayMenu();
                _mainWindow?.ShowUpdateStatus(result);
            }));
        }

        private async Task DiscoverFromTray()
        {
            try
            {
                string address = await _client.GetSonarAddressAsync();
                var presets = await _client.GetConfigsAsync();
                
                var sb = new StringBuilder();
                sb.AppendLine("==================================================");
                sb.AppendLine(" Warden - Sonar EQ Preset Discovery Report");
                sb.AppendLine("==================================================");
                sb.AppendLine($"Report Date: {DateTime.Now}");
                sb.AppendLine($"Sonar Web Server: {address}");
                sb.AppendLine("--------------------------------------------------");
                sb.AppendLine();

                foreach (var item in presets)
                {
                    if (item.virtualAudioDevice == "game")
                    {
                        sb.AppendLine($"Name: {item.name,-30} | UUID: {item.id}");
                    }
                }

                sb.AppendLine();
                sb.AppendLine("--------------------------------------------------");
                sb.AppendLine("Copy the UUID of the preset you want and paste it");
                sb.AppendLine("into config.json or configure it inside the GUI.");
                sb.AppendLine("==================================================");

                string outputPath = Path.Combine(_appDataFolder, "presets_list.txt");
                await File.WriteAllTextAsync(outputPath, sb.ToString());

                using var _ = Process.Start(new ProcessStartInfo
                {
                    FileName = "notepad.exe",
                    Arguments = $"\"{outputPath}\"",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Discovery failed: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// NotifyIcon bir WinForms nesnesidir ve thread-safe değildir; watcher/timer thread'lerinden
        /// gelen bildirimler UI thread'ine yönlendirilir.
        /// </summary>
        private void Notify(NotifyKind kind, string text, ToolTipIcon icon = ToolTipIcon.Info, Action? onClick = null)
        {
            if (_notifications.Route(kind, text, Config, ActiveGame != null, DateTime.UtcNow))
                ShowNotification(text, icon, Config.LevelOf(kind), onClick);
        }

        /// <summary>Ayarlardan bağımsız gösterir (yapılandırma ve güncelleme hataları, oyun sonu özeti).</summary>
        private void ShowNotification(string text, ToolTipIcon icon, NotifyLevel level, Action? onClick = null)
        {
            _app.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (Config.NotifyStyle == NotifyStyle.Card)
                    {
                        _cards.Show(text, level, Config.NotifyCorner, onClick ?? ShowMainWindow);
                        return;
                    }
                    _balloonClick = onClick;
                    if (_trayIcon.Visible)
                        _trayIcon.ShowBalloonTip(5000, "Warden", text, icon);   // süreyi Windows kendi belirler
                }
                catch (Exception ex) { Log($"[Notify] {ex.Message}"); }
            }));
        }

        /// <summary>Ayarlar sayfasındaki "Örnek göster".</summary>
        public void ShowSampleNotification()
            => ShowNotification(Loc.Get("NotifySample"), ToolTipIcon.Info, NotifyLevel.Normal);

        private void OnPingIncidentEnded(PingIncident i)
        {
            string text = Loc.Format("NotifyPing", Math.Round(i.BaselineMs), i.PeakMs > 0 ? $"{i.PeakMs:0} ms" : Loc.Get("NetNoReply"));
            text += "\n" + (i.Cause switch
            {
                PingCause.AppTraffic   => Loc.Format("NetCauseApp", i.Top.Count > 0 ? i.Top[0].Name : ""),
                PingCause.LocalNetwork => Loc.Get("NotifyPingLocal"),
                _                      => Loc.Get("NotifyPingUpstream")
            });
            Notify(NotifyKind.PingSpike, text, ToolTipIcon.Warning);
        }

        private void OnPresetChanged(string appName, string presetId, string presetName)
        {
            Log($"Active EQ Preset switched to match process: {appName} (Preset: {presetName})");

            // Only show notification if we are switching to a game (not Desktop)
            if (appName != "Desktop")
            {
                Notify(NotifyKind.PresetSwitched, Loc.Format("PresetSwitched", appName, presetName));
            }

            // Dispatch to UI thread
            _app.Dispatcher.BeginInvoke(new Action(() =>
            {
                _mainWindow?.UpdateActivePreset(appName, presetName);
            }));
        }

        // ── Donanım telemetrisi ─────────────────────────────────────────

        /// <summary>
        /// Telemetrinin çalışıp çalışmayacağına ve hızına karar verir:
        ///  - telemetri sayfası açık → 1 sn, tam tarama
        ///  - kayıt sürüyor → 2 sn, tam tarama
        ///  - GPU profili / sıcaklık alarmı / GPU veya durum sayfası → 2 sn, yalnızca CPU+GPU
        ///  - hiçbiri → durur (LibreHardwareMonitor hiç başlatılmaz)
        /// </summary>
        public void UpdateTelemetryDemand(bool reinitialize = false)
        {
            bool uiTelemetry, anyUi;
            lock (_uiTelemetryDemand)
            {
                // Telemetri ve Panel sayfaları tüm sensörleri saniyede bir gösterir
                uiTelemetry = _uiTelemetryDemand.Contains("ui-telemetry") || _uiTelemetryDemand.Contains("ui-overview");
                anyUi = _uiTelemetryDemand.Count > 0;
            }
            // Donanım izleme kapalı: LibreHardwareMonitor (ve çekirdek sürücüsü) hiç açık tutulmaz
            if (!Config.ModuleHardware)
            {
                if (_telemetryInitialized)
                {
                    _telemetryInitialized = false;
                    Telemetry.Release();
                    LastSnapshot = null;   // Panel eski değerleri canlıymış gibi göstermesin
                }
                return;
            }

            bool recording = Recorder.IsRecording || Benchmark.IsRecording;
            bool background = (Config.GpuProfileActive && Config.TargetMhz > 0) || Config.TempAlarmEnabled ||
                              _sessionSummary.IsActive;   // oyun süresince: özet ve geçmiş için sıcaklıklar

            if (!(anyUi || recording || background))
            {
                Telemetry.Stop();
                return;
            }

            if (!_telemetryInitialized || reinitialize)
            {
                _telemetryInitialized = true;
                Telemetry.Initialize(Config.TelemetryFavorites, Config.TelemetryGraphSensors);
            }

            // Benchmark yalnızca CPU/GPU okur (hafif tarama) ama saniyede bir
            Telemetry.FullScan = uiTelemetry || Recorder.IsRecording;
            Telemetry.Start(uiTelemetry || Benchmark.IsRecording ? 1000 : 2000);
        }

        /// <summary>Pencere sayfaları telemetri ihtiyacını bildirir (ör. "ui-telemetry", "ui-gpu", "ui-status").</summary>
        public void SetUiTelemetryDemand(string key, bool active)
        {
            lock (_uiTelemetryDemand)
            {
                if (active) _uiTelemetryDemand.Add(key);
                else _uiTelemetryDemand.Remove(key);
            }
            UpdateTelemetryDemand();
        }

        private void OnTelemetryUpdated(object? sender, TelemetrySnapshot snapshot)
        {
            // Hem zamanlayıcı thread'inden hem (★/📈 tıklamalarında) UI thread'inden gelebilir → sırala
            lock (_telemetryHandlerLock)
            {
                LastSnapshot = snapshot;
                try
                {
                    if (Config.GpuProfileActive && snapshot.PrimaryGpu != null) HandleGpuProfile(snapshot.PrimaryGpu);
                    HandleTempAlarm(snapshot);
                    _sessionSummary.Observe(snapshot.CpuTemperature, snapshot.PrimaryGpu?.TemperatureCelsius, DateTime.UtcNow);
                    if (Recorder.IsRecording) Recorder.Write(snapshot);
                }
                catch (Exception ex)
                {
                    Log($"[Telemetry] handler error: {ex.Message}");
                }
            }
            _mainWindow?.UpdateGpuData(snapshot);
        }

        private void HandleTempAlarm(TelemetrySnapshot snapshot)
        {
            float? gpuTemp = snapshot.PrimaryGpu is { TemperatureCelsius: > 0 } g ? g.TemperatureCelsius : null;
            var limits = Config.TempLimitsFor(ActiveGame);   // sınır yoksa okuma da verilmez, süre sayacı sıfırlanır
            var alerts = _tempAlarm.Evaluate(DateTime.UtcNow,
                ("CPU", limits.Cpu != null ? snapshot.CpuTemperature : null, limits.Cpu ?? 0),
                ("GPU", limits.Gpu != null ? gpuTemp : null, limits.Gpu ?? 0));

            foreach (var a in alerts)
            {
                string msg = Loc.Format("TempAlarm", a.Source, Math.Round(a.Temperature), a.Limit);
                Log($"[TempAlarm] {msg}");
                Notify(NotifyKind.TempAlarm, msg, ToolTipIcon.Warning);
            }
        }

        // ── Oturum kaydı ────────────────────────────────────────────────

        /// <summary>Ön planda kuralı olan oyun (yoksa null) ve oturumun başlangıcı — Panel sayfası gösterir.</summary>
        public string? ActiveGame { get; private set; }
        public DateTime? ActiveGameSince { get; private set; }

        private void OnGameSessionChanged(string? game)
        {
            // Sınır değişiyorsa önceki oyunun alarm beklemesi yeni sınırın uyarısını susturmasın
            if (Config.TempLimitsFor(ActiveGame) != Config.TempLimitsFor(game))
                lock (_telemetryHandlerLock) _tempAlarm.Reset();

            ActiveGame = game;
            ActiveGameSince = game != null ? DateTime.Now : null;
            ApplyGameGpuProfile();
            _app.Dispatcher.BeginInvoke(new Action(() => _mainWindow?.OnGameSessionChanged()));

            var endLines = new List<string>();   // özet + oyundayken bekletilen bildirimler tek kartta
            var summary = _sessionSummary.OnSessionChanged(game, DateTime.UtcNow);
            if (summary != null)
            {
                string text = FormatSessionSummary(summary);
                Log($"[Session] {text.Replace('\n', ' ')}");
                History.Add(new GameSession
                {
                    Game = summary.Game,
                    Name = GameDisplayName(summary.Game),
                    StartUtc = summary.StartUtc,
                    DurationSeconds = summary.Duration.TotalSeconds,
                    AvgCpuTemp = summary.AvgCpuTemp,
                    MaxCpuTemp = summary.MaxCpuTemp,
                    AvgGpuTemp = summary.AvgGpuTemp,
                    MaxGpuTemp = summary.MaxGpuTemp
                });
                _app.Dispatcher.BeginInvoke(new Action(() => _mainWindow?.RefreshHistory()));

                if (Config.SessionSummaryEnabled && Config.ModuleHardware) endLines.Add(text);
            }
            if (game == null) endLines.AddRange(_notifications.TakeHeld());
            if (endLines.Count > 0)
                ShowNotification(string.Join("\n", endLines), ToolTipIcon.Info, Config.LevelOf(NotifyKind.SessionSummary));
            UpdateTelemetryDemand();   // oyun süresince sensörler özet ve geçmiş için çalışsın, bitince dursun

            if (!Config.AutoRecordGameSessions || !Config.ModuleHardware) return;
            try
            {
                if (game != null)
                {
                    // Elle başlatılmış kayda dokunma; otomatik kayıt aynı oyunsa devam etsin
                    if (Recorder.IsRecording && (!Recorder.IsAutomatic ||
                        string.Equals(Recorder.Label, game, StringComparison.OrdinalIgnoreCase)))
                        return;
                    string file = Recorder.Start(game, automatic: true);
                    Log($"[Recorder] Auto recording started for {game}: {file}");
                }
                else if (Recorder.IsRecording && Recorder.IsAutomatic)
                {
                    Recorder.Stop();
                    Log("[Recorder] Auto recording stopped (game closed).");
                }
            }
            catch (Exception ex)
            {
                Log($"[Recorder] {ex.Message}");
            }
        }

        /// <summary>Kural anahtarı exe adıdır ("aces.exe"); taramanın bulduğu oyun adı varsa onu döndürür.</summary>
        private string GameDisplayName(string game)
            => Config.DiscoveredGameNames.TryGetValue(game, out var n) && !string.IsNullOrEmpty(n)
                ? n
                : System.IO.Path.GetFileNameWithoutExtension(game);

        /// <summary>"War Thunder · 1 sa 42 dk" + (okunabildiyse) en yüksek CPU/GPU sıcaklığı.</summary>
        private string FormatSessionSummary(SessionSummary s)
        {
            string text = Loc.Format("SessionSummaryTitle", GameDisplayName(s.Game), Loc.Duration(s.Duration));
            var temps = new List<string>();
            if (s.MaxCpuTemp is float cpu) temps.Add(Loc.Format("SessionSummaryMaxTemp", "CPU", Math.Round(cpu)));
            if (s.MaxGpuTemp is float gpu) temps.Add(Loc.Format("SessionSummaryMaxTemp", "GPU", Math.Round(gpu)));
            return temps.Count > 0 ? text + "\n" + string.Join(" · ", temps) : text;
        }

        public void StartManualRecording()
        {
            if (!Config.ModuleHardware) return;
            try
            {
                string file = Recorder.Start(Loc.Get("RecordManualLabel"), automatic: false);
                Log($"[Recorder] Manual recording started: {file}");
            }
            catch (Exception ex)
            {
                Log($"[Recorder] {ex.Message}");
                MessageBox.Show(ex.Message, "Warden", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        public void OpenSessionsFolder()
        {
            try
            {
                Directory.CreateDirectory(Recorder.Folder);
                // Yönetici yetkisi Gezgin'e geçmesin diye explorer.exe ile açılır
                using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Recorder.Folder}\"") { UseShellExecute = false });
            }
            catch (Exception ex)
            {
                Log($"[Recorder] open folder failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Oyuna özel Afterburner profilini oyun açılınca uygular, kapanınca genel profile (TargetProfile) döner.
        /// Oturum (watcher), ayar (UI) ve çıkış farklı thread'lerden gelir → sıralanır.
        /// </summary>
        private void ApplyGameGpuProfile(bool exiting = false)
        {
            lock (_gameGpuLock)
            {
                string? game = exiting ? null : ActiveGame;
                int? wanted = Config.ModuleGpuProfile ? Config.ProfileOf(game)?.GpuProfile : null;
                if (_gameGpu.Next(wanted, Config.TargetProfile) is not int profile) return;

                if (!_afterburner.ApplyProfile(profile))
                {
                    Log($"[GPU Monitor] Game profile {profile} could not be applied: MSI Afterburner is not installed or could not be started.");
                    return;
                }
                _gameGpu.Applied(wanted);
                _gpuProfileApplied = false;                  // saat sınırı izlemesi baştan başlasın
                _lastGpuProfileApplied = DateTime.UtcNow;
                Log(wanted != null
                    ? $"[GPU Monitor] {game}: Afterburner profile {profile} applied."
                    : $"[GPU Monitor] Back to default Afterburner profile {profile}.");
                if (wanted != null)
                    Notify(NotifyKind.GpuProfile, Loc.Format("GameGpuProfileApplied", GameDisplayName(game!), profile));
            }
        }

        private void HandleGpuProfile(GpuData gpu)
        {
            if (_gameGpu.Active != null) return;   // oyunun kendi profili varken saat sınırı kuralı araya girmez

            // Hedef MHz 0 (veya altı) ise otomatik profil devre dışı kabul edilir
            if (Config.TargetMhz <= 0) return;

            // Kullanıcı hedefi veya profili değiştirdiyse önceki uygulama durumu geçersizdir
            var settings = (Config.TargetMhz, Config.TargetProfile);
            if (settings != _gpuAppliedFor)
            {
                _gpuAppliedFor = settings;
                _gpuProfileApplied = false;
                _gpuIneffectiveLogged = false;
            }

            if (gpu.CoreClockMhz <= Config.TargetMhz)
            {
                // Profil uygulandıktan sonra saat sınırın altına indi → profil işe yarıyor
                if (_gpuProfileApplied) _gpuDroppedBelowLimit = true;
                return;
            }

            // Saat sınırın üstünde.
            // Profil uygulandı ama saat hiç sınırın altına inmediyse aynı profili tekrar uygulamak işe yaramaz;
            // eskiden her bekleme süresinde Afterburner yeniden başlatılıp bildirim gösteriliyordu.
            if (_gpuProfileApplied && !_gpuDroppedBelowLimit)
            {
                if (!_gpuIneffectiveLogged)
                {
                    _gpuIneffectiveLogged = true;
                    Log($"[GPU Monitor] Profile {Config.TargetProfile} applied but clock is still {Math.Round(gpu.CoreClockMhz)} MHz > {Config.TargetMhz} MHz. Not re-applying.");
                }
                return;
            }

            // Buraya gelindiyse ya hiç uygulanmadı ya da saat düştükten sonra tekrar yükseldi (profil geri alınmış)
            if ((DateTime.UtcNow - _lastGpuProfileApplied).TotalSeconds <= Config.CooldownSeconds) return;

            // Bekleme süresi, başarısız denemede de başlatılır (Afterburner yoksa her 2 sn'de deneme yapılmaz)
            _lastGpuProfileApplied = DateTime.UtcNow;

            if (_afterburner.ApplyProfile(Config.TargetProfile))
            {
                _gpuProfileApplied = true;
                _gpuDroppedBelowLimit = false;
                _gpuIneffectiveLogged = false;
                _afterburnerMissingLogged = false;

                string msg = Loc.Format("GpuProfileApplied", Math.Round(gpu.CoreClockMhz), Config.TargetProfile);
                Log($"[GPU Monitor] {msg}");
                Notify(NotifyKind.GpuProfile, msg, ToolTipIcon.Warning);
            }
            else if (!_afterburnerMissingLogged)
            {
                _afterburnerMissingLogged = true;
                Log($"[GPU Monitor] Clock {Math.Round(gpu.CoreClockMhz)} MHz > limit, but MSI Afterburner is not installed or could not be started.");
            }
        }

        private void OnActiveWindowChanged(string windowName)
        {
            // Reserved for future active window HUD / UI display
        }

        private void OnConnectionLost()
        {
            Log("SteelSeries GG bağlantısı kesildi.");
            Notify(NotifyKind.SonarConnection, Loc.Get("ConnLost"), ToolTipIcon.Warning);
        }

        private void OnConnectionRestored()
        {
            Log("SteelSeries GG bağlantısı yeniden kuruldu.");
            Notify(NotifyKind.SonarConnection, Loc.Get("ConnRestored"));

            // Bağlantı geri geldiğinde preset listesi boş kalmasın
            _app.Dispatcher.BeginInvoke(new Action(() => _mainWindow?.RefreshPresetsIfNeeded()));
        }

        private void Log(string message)
        {
            string logLine = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
            Debug.WriteLine(logLine);

            try
            {
                // Log birden fazla thread'den (watcher, timer, UI) çağrılır; eşzamanlı yazma IOException
                // ile satır kaybına yol açıyordu → kilitle
                lock (_logLock)
                {
                    RotateLogIfNeeded(_logPath, maxBytes: 1024 * 1024); // 1 MB
                    File.AppendAllText(_logPath, logLine + Environment.NewLine);
                }
            }
            catch { }
        }

        /// <summary>
        /// Log dosyası maxBytes'ı aşarsa .bak'a taşır ve yeni bir tane başlatır.
        /// </summary>
        private static void RotateLogIfNeeded(string logPath, long maxBytes)
        {
            try
            {
                if (!File.Exists(logPath)) return;
                if (new FileInfo(logPath).Length <= maxBytes) return;

                string backupPath = logPath + ".bak";
                if (File.Exists(backupPath)) File.Delete(backupPath);
                File.Move(logPath, backupPath);
            }
            catch { }
        }

        private void Exit()
        {
            // Her adım ayrı korunur: birindeki hata (ör. pencere kapatma) uygulamanın kapanmasını engellemesin
            void Safe(Action a) { try { a(); } catch (Exception ex) { Log($"[Exit] {ex.Message}"); } }

            Safe(() => _deviceEnforceTimer?.Dispose());
            Safe(() => _updateTimer?.Dispose());
            Safe(() =>
            {
                // Çıkışta süren benchmark kaybolmasın
                var run = Benchmark.Stop();
                if (run != null) Benchmarks.Save(run);
            });
            Safe(() => _hotkey?.Dispose());
            Safe(() => _battery.Dispose());
            Safe(() => Network.Dispose());
            Safe(() => _watcher?.Stop());
            Safe(() => ApplyGameGpuProfile(exiting: true));   // oyun açıkken çıkılırsa genel GPU profiline dön
            Safe(() => Recorder.Dispose());
            Safe(() => Telemetry.Dispose());
            Safe(() => _app.Dispatcher.Invoke(() =>
            {
                if (_mainWindow != null)
                {
                    _mainWindow.IsExitExplicit = true;
                    _mainWindow.Close();
                }
            }));
            Safe(() => _client.Dispose()); // FileSystemWatcher ve HttpClient'ı temizle
            Safe(() =>
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            });
            _app.Shutdown();
        }
    }
}
