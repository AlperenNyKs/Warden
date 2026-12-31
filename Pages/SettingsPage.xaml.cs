using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace Warden
{
    /// <summary>Ayarlar sayfası: modüller, menü, genel ayarlar ve güncellemeler.</summary>
    public partial class SettingsPage : PageBase
    {
        public SettingsPage()
        {
            InitializeComponent();
            ShowSettingsTab("features");
        }

        internal override void LoadConfig()
        {
            PopulateIntervalChoices(_context.Config.CheckIntervalMilliseconds);
            chkStartup.IsChecked = _context.Config.StartWithWindows;
            chkAutoUpdate.IsChecked = _context.Config.AutoCheckUpdates;
            chkAutoScan.IsChecked = _context.Config.AutoScanGames;
            chkAutoAssign.IsChecked = _context.Config.AutoAssignGgPresets;
            chkModuleSonar.IsChecked = _context.Config.ModuleSonar;
            chkModuleAudioDevices.IsChecked = _context.Config.ModuleAudioDevices;
            chkModuleHardware.IsChecked = _context.Config.ModuleHardware;
            chkModuleGpuProfile.IsChecked = _context.Config.ModuleGpuProfile;
            chkModuleBenchmark.IsChecked = _context.Config.ModuleBenchmark;
            chkModuleDeviceBattery.IsChecked = _context.Config.ModuleDeviceBattery;
            chkModuleNetwork.IsChecked = _context.Config.ModuleNetwork;
            chkBatteryShowHeadset.IsChecked = _context.Config.BatteryShowHeadset;
            chkBatteryShowMouse.IsChecked = _context.Config.BatteryShowMouse;
            txtBatteryLowPercent.Text = _context.Config.BatteryLowPercent.ToString();
            txtBatteryCriticalPercent.Text = _context.Config.BatteryCriticalPercent.ToString();
            UpdateBatteryColorSwatches();
            PopulateBenchmarkSettings();
            chkTempAlarm.IsChecked = _context.Config.TempAlarmEnabled;
            chkSessionSummary.IsChecked = _context.Config.SessionSummaryEnabled;
            txtCpuTempLimit.Text = _context.Config.CpuTempLimit.ToString();
            txtGpuTempLimit.Text = _context.Config.GpuTempLimit.ToString();

            foreach (ComboBoxItem item in cbLanguage.Items)
            {
                if (item.Tag?.ToString() == _context.Config.Language)
                { cbLanguage.SelectedItem = item; break; }
            }
        }

        private void BtnSettingsTab_Click(object sender, RoutedEventArgs e)
            => ShowSettingsTab(sender == btnSettingsTabGeneral ? "general" : "features");

        private void ShowSettingsTab(string tab)
        {
            bool features = tab == "features";
            pnlSettingsFeatures.Visibility = features ? Visibility.Visible : Visibility.Collapsed;
            pnlSettingsGeneral.Visibility = features ? Visibility.Collapsed : Visibility.Visible;
            foreach (var (btn, active) in new[] { (btnSettingsTabFeatures, features), (btnSettingsTabGeneral, !features) })
            {
                btn.Foreground = (Brush)FindResource(active ? "Accent" : "TxtSecond");
                btn.BorderBrush = (Brush)FindResource(active ? "BorderGlow" : "Border");
                btn.Background = (Brush)FindResource(active ? "NavActiveBg" : "BgWidget");
            }
        }

        /// <summary>Özellikler sekmesindeki "Menü" kartı: her sol menü sekmesi için bir aç/kapa satırı.</summary>
        private void RenderNavToggles()
        {
            pnlNavToggles.Children.Clear();
            bool first = true;
            foreach (var (key, label) in _host.NavEntries)
            {
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.Children.Add(new TextBlock
                {
                    Text = label,
                    Foreground = (Brush)FindResource("TxtPrimary"),
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var chk = new System.Windows.Controls.CheckBox
                {
                    IsChecked = !_context.Config.HiddenNavPages.Contains(key),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(chk, 1);
                chk.Checked += (s, e) => _host.SetNavHidden(key, false);
                chk.Unchecked += (s, e) => _host.SetNavHidden(key, true);
                grid.Children.Add(chk);

                pnlNavToggles.Children.Add(new Border
                {
                    BorderBrush = (Brush)FindResource("Border"),
                    BorderThickness = first ? new Thickness(0) : new Thickness(0, 1, 0, 0),
                    Padding = first ? new Thickness(0) : new Thickness(0, 12, 0, 0),
                    Margin = first ? new Thickness(0) : new Thickness(0, 12, 0, 0),
                    Child = grid
                });
                first = false;
            }
        }

        private static readonly int[] WarmupChoices = { 0, 5, 10, 15, 30, 60 };

        private void PopulateBenchmarkSettings()
        {
            var cfg = _context.Config;
            cbBenchmarkHotkey.Items.Clear();
            foreach (var key in GlobalHotkey.Choices)
            {
                var item = new ComboBoxItem { Content = "Ctrl+Shift+" + key, Tag = key.ToString() };
                cbBenchmarkHotkey.Items.Add(item);
                if (key.ToString() == cfg.BenchmarkHotkey) cbBenchmarkHotkey.SelectedItem = item;
            }

            cbBenchmarkWarmup.Items.Clear();
            foreach (int sec in WarmupChoices.Union(new[] { cfg.BenchmarkWarmupSeconds }).OrderBy(x => x))
            {
                var item = new ComboBoxItem { Content = Loc.Format("Seconds", sec), Tag = sec };
                cbBenchmarkWarmup.Items.Add(item);
                if (sec == cfg.BenchmarkWarmupSeconds) cbBenchmarkWarmup.SelectedItem = item;
            }
            UpdateBenchmarkHotkeyStatus();
        }

        /// <summary>Kısayol başka bir uygulamada kayıtlıysa ayarlarda kırmızı uyarı.</summary>
        private void UpdateBenchmarkHotkeyStatus()
        {
            bool taken = _context.HotkeyRegistered == false;
            lblBenchmarkHotkeyDesc.Text = taken
                ? Loc.Format("BenchmarkHotkeyTaken", "Ctrl+Shift+" + _context.Config.BenchmarkHotkey)
                : Loc.Get("BenchmarkHotkeyDesc");
            lblBenchmarkHotkeyDesc.Foreground = (Brush)FindResource(taken ? "AccentRed" : "TxtSecond");
        }

        private void AutoSaveSettings()
        {
            if (_context == null || !_host.IsLoaded || _host.IsPopulatingControls) return;
            ApplySettingsFromUi();
        }

        private void ApplySettingsFromUi()
        {
            // 0, negatif veya çok küçük değer watcher Timer'ını bozuyordu (0 = tek sefer, negatif = exception)
            if (cbInterval.SelectedValue is int interval)
                _context.Config.CheckIntervalMilliseconds =
                    Math.Clamp(interval, AppConfig.MinCheckIntervalMs, AppConfig.MaxCheckIntervalMs);

            _context.Config.StartWithWindows = chkStartup.IsChecked == true;
            _context.Config.AutoCheckUpdates = chkAutoUpdate.IsChecked == true;
            _context.Config.AutoScanGames = chkAutoScan.IsChecked == true;
            _context.Config.AutoAssignGgPresets = chkAutoAssign.IsChecked == true;
            _context.Config.ModuleSonar = chkModuleSonar.IsChecked == true;
            _context.Config.ModuleAudioDevices = chkModuleAudioDevices.IsChecked == true;
            _context.Config.ModuleHardware = chkModuleHardware.IsChecked == true;
            _context.Config.ModuleGpuProfile = chkModuleGpuProfile.IsChecked == true;
            _context.Config.ModuleBenchmark = chkModuleBenchmark.IsChecked == true;
            _context.Config.ModuleDeviceBattery = chkModuleDeviceBattery.IsChecked == true;
            _context.Config.ModuleNetwork = chkModuleNetwork.IsChecked == true;
            _context.Config.BatteryShowHeadset = chkBatteryShowHeadset.IsChecked == true;
            _context.Config.BatteryShowMouse = chkBatteryShowMouse.IsChecked == true;
            ApplyBatteryPercentsFromUi();
            if (cbBenchmarkHotkey.SelectedItem is ComboBoxItem hk) _context.Config.BenchmarkHotkey = (string)hk.Tag;
            if (cbBenchmarkWarmup.SelectedItem is ComboBoxItem wu) _context.Config.BenchmarkWarmupSeconds = (int)wu.Tag;
            _context.Config.TempAlarmEnabled = chkTempAlarm.IsChecked == true;
            _context.Config.SessionSummaryEnabled = chkSessionSummary.IsChecked == true;
            ApplyTempLimitsFromUi();

            if (cbLanguage.SelectedItem is ComboBoxItem langItem)
                _context.Config.Language = langItem.Tag?.ToString() ?? "TR";

            _context.SaveConfig();
            _context.ReloadConfig();

            _host.OnSettingsSaved();
            UpdateBenchmarkHotkeyStatus();
        }

        private void Setting_Changed(object sender, RoutedEventArgs e) 
        {
            AutoSaveSettings();
        }

        private void CbInterval_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            AutoSaveSettings();
        }

        // Oyun kontrol sıklığı seçenekleri (ms). Elle config'e yazılmış başka bir değer varsa listeye eklenir.
        private static readonly int[] IntervalChoices = { 500, 1000, 2000, 5000 };

        private void PopulateIntervalChoices(int currentMs)
        {
            var values = IntervalChoices.ToList();
            if (!values.Contains(currentMs)) values.Add(currentMs);
            values.Sort();

            cbInterval.Items.Clear();
            foreach (int ms in values)
            {
                string seconds = (ms / 1000.0).ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
                cbInterval.Items.Add(new IntervalChoice { Text = Loc.Format("IntervalSeconds", seconds), Value = ms });
            }
            cbInterval.SelectedValue = currentMs;
        }

        // WPF bağlaması (DisplayMemberPath/SelectedValuePath) yalnızca public türlerin özelliklerini okuyabilir
        public sealed class IntervalChoice
        {
            public string Text { get; set; } = "";
            public int Value { get; set; }
            public override string ToString() => Text;
        }

        private void BtnGoGpu_Click(object sender, RoutedEventArgs e) => _host.ShowPage("gpu");
        private void BtnGoDevices_Click(object sender, RoutedEventArgs e) => _host.ShowPage("devices");

        private void CbLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_context == null || _host.IsPopulatingControls) return;
            if (cbLanguage.SelectedItem is ComboBoxItem item && item.Tag != null)
            {
                string lang = item.Tag.ToString() ?? "TR";
                bool changed = lang != Loc.CurrentLang;
                Loc.CurrentLang = lang;
                _context.Config.Language = lang;
                _host.ApplyLanguage();
                AutoSaveSettings();

                if (changed && _host.IsLoaded) _host.RefreshDynamicTexts();
            }
        }

        internal void SetStartupChecked(bool isChecked) => chkStartup.IsChecked = isChecked;

        // ══════════════════════════════════════════════════════════════
        //  Temperature alarm settings
        // ══════════════════════════════════════════════════════════════
        private void ApplyTempLimitsFromUi()
        {
            static int Parse(string text, int fallback)
                => int.TryParse(text, out int v) ? Math.Clamp(v, AppConfig.MinTempLimit, AppConfig.MaxTempLimit) : fallback;

            _context.Config.CpuTempLimit = Parse(txtCpuTempLimit.Text, _context.Config.CpuTempLimit);
            _context.Config.GpuTempLimit = Parse(txtGpuTempLimit.Text, _context.Config.GpuTempLimit);
            txtCpuTempLimit.Text = _context.Config.CpuTempLimit.ToString();
            txtGpuTempLimit.Text = _context.Config.GpuTempLimit.ToString();
        }

        private void TxtTempLimit_LostFocus(object sender, RoutedEventArgs e) => AutoSaveSettings();

        // ══════════════════════════════════════════════════════════════
        //  Device battery icon settings
        // ══════════════════════════════════════════════════════════════
        private void ApplyBatteryPercentsFromUi()
        {
            var cfg = _context.Config;
            cfg.BatteryLowPercent = int.TryParse(txtBatteryLowPercent.Text, out int low) ? low : cfg.BatteryLowPercent;
            cfg.BatteryCriticalPercent = int.TryParse(txtBatteryCriticalPercent.Text, out int crit) ? crit : cfg.BatteryCriticalPercent;
            cfg.BatteryLowPercent = Math.Clamp(cfg.BatteryLowPercent, 1, 99);
            cfg.BatteryCriticalPercent = Math.Clamp(cfg.BatteryCriticalPercent, 0, cfg.BatteryLowPercent);
            txtBatteryLowPercent.Text = cfg.BatteryLowPercent.ToString();
            txtBatteryCriticalPercent.Text = cfg.BatteryCriticalPercent.ToString();
        }

        private void TxtBatteryPercent_LostFocus(object sender, RoutedEventArgs e) => AutoSaveSettings();

        private void UpdateBatteryColorSwatches()
        {
            var cfg = _context.Config;
            static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
            swBatteryColorNormal.Background = Brush(cfg.BatteryColorNormal);
            swBatteryColorLow.Background = Brush(cfg.BatteryColorLow);
            swBatteryColorCritical.Background = Brush(cfg.BatteryColorCritical);
            swBatteryColorCharging.Background = Brush(cfg.BatteryColorCharging);
        }

        private void BtnBatteryColor_Click(object sender, RoutedEventArgs e)
        {
            var cfg = _context.Config;
            string which = (string)((FrameworkElement)sender).Tag;
            string current = which switch
            {
                "Low" => cfg.BatteryColorLow,
                "Critical" => cfg.BatteryColorCritical,
                "Charging" => cfg.BatteryColorCharging,
                _ => cfg.BatteryColorNormal,
            };
            using var dlg = new System.Windows.Forms.ColorDialog
            {
                Color = System.Drawing.ColorTranslator.FromHtml(current),
                FullOpen = true,
            };
            if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            string hex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
            switch (which)
            {
                case "Low": cfg.BatteryColorLow = hex; break;
                case "Critical": cfg.BatteryColorCritical = hex; break;
                case "Charging": cfg.BatteryColorCharging = hex; break;
                default: cfg.BatteryColorNormal = hex; break;
            }
            UpdateBatteryColorSwatches();
            AutoSaveSettings();
        }

        private void BtnBatteryColorReset_Click(object sender, RoutedEventArgs e)
        {
            var cfg = _context.Config;
            cfg.BatteryColorNormal = AppConfig.DefaultBatteryColorNormal;
            cfg.BatteryColorLow = AppConfig.DefaultBatteryColorLow;
            cfg.BatteryColorCritical = AppConfig.DefaultBatteryColorCritical;
            cfg.BatteryColorCharging = AppConfig.DefaultBatteryColorCharging;
            UpdateBatteryColorSwatches();
            AutoSaveSettings();
        }

        // ══════════════════════════════════════════════════════════════
        //  Updates
        // ══════════════════════════════════════════════════════════════
        private bool _updateBusy;

        /// <summary>Kontrol sonucunu ayarlar sayfasında gösterir. null = kontrol sürüyor.</summary>
        internal void ShowUpdateStatus(UpdateCheckResult? result, bool fromLanguageChange = false)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => ShowUpdateStatus(result, fromLanguageChange)));
                return;
            }
            if (_updateBusy && fromLanguageChange) return;   // indirme mesajını dil değişimi ezmesin

            var pending = _context.PendingUpdate;
            btnInstallUpdate.Visibility = pending != null ? Visibility.Visible : Visibility.Collapsed;
            if (pending != null) lblInstallUpdate.Text = Loc.Format("BtnInstallUpdate", pending.Tag);

            if (result == null)
            {
                txtUpdateStatus.Text = fromLanguageChange ? "" : Loc.Get("UpdateChecking");
                txtUpdateStatus.Foreground = (Brush)FindResource("TxtSecond");
                return;
            }

            (string text, string brushKey) = result.Status switch
            {
                UpdateCheckStatus.UpdateAvailable when result.Update != null =>
                    (Loc.Format("UpdateAvailable", result.Update.Tag), "Accent"),
                UpdateCheckStatus.UpToDate => (Loc.Get("UpdateUpToDate"), "TxtSecond"),
                UpdateCheckStatus.Unavailable => (Loc.Get("UpdateUnavailable"), "TxtSecond"),
                _ => (Loc.Format("UpdateError", result.Message), "Red")
            };
            txtUpdateStatus.Text = text;
            txtUpdateStatus.Foreground = (Brush)FindResource(brushKey);
        }

        /// <summary>İndirme/kurulum ilerlemesini gösterir; busy iken butonlar kilitlenir.</summary>
        internal void ShowUpdateMessage(string message, bool busy)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => ShowUpdateMessage(message, busy)));
                return;
            }
            _updateBusy = busy;
            txtUpdateStatus.Text = message;
            txtUpdateStatus.Foreground = (Brush)FindResource(busy ? "Accent" : "TxtSecond");
            btnCheckUpdates.IsEnabled = !busy;
            btnInstallUpdate.IsEnabled = !busy;
        }

        private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            btnCheckUpdates.IsEnabled = false;
            try
            {
                await _context.CheckForUpdatesAsync(manual: true);
            }
            finally
            {
                if (!_updateBusy) btnCheckUpdates.IsEnabled = true;
            }
        }

        private async void BtnInstallUpdate_Click(object sender, RoutedEventArgs e)
        {
            await _context.ConfirmAndInstallUpdateAsync();
        }

        internal override void ApplyLanguage()
        {
            lblModuleNetwork.Text           = Loc.Get("ModuleNetwork");
            lblModuleNetworkDesc.Text       = Loc.Get("ModuleNetworkDesc");
            lblModuleBenchmark.Text         = Loc.Get("ModuleBenchmark");
            lblModuleBenchmarkDesc.Text     = Loc.Get("ModuleBenchmarkDesc");
            lblModuleDeviceBattery.Text     = Loc.Get("ModuleDeviceBattery");
            lblModuleDeviceBatteryDesc.Text = Loc.Get("ModuleDeviceBatteryDesc");
            lblBatteryShowHeadset.Text      = Loc.Get("BatteryShowHeadset");
            lblBatteryShowMouse.Text        = Loc.Get("BatteryShowMouse");
            lblBatteryThresholds.Text       = Loc.Get("BatteryThresholds");
            lblBatteryThresholdsDesc.Text   = Loc.Get("BatteryThresholdsDesc");
            lblBatteryLowPercent.Text       = Loc.Get("BatteryLowPercent");
            lblBatteryCriticalPercent.Text  = Loc.Get("BatteryCriticalPercent");
            lblBatteryColors.Text           = Loc.Get("BatteryColors");
            lblBatteryColorsDesc.Text       = Loc.Get("BatteryColorsDesc");
            lblBatteryColorNormal.Text      = Loc.Get("BatteryColorNormal");
            lblBatteryColorLow.Text         = Loc.Get("BatteryColorLow");
            lblBatteryColorCritical.Text    = Loc.Get("BatteryColorCritical");
            lblBatteryColorCharging.Text    = Loc.Get("BatteryColorCharging");
            lblBatteryColorReset.Text       = Loc.Get("BatteryColorReset");
            lblBenchmarkHotkey.Text         = Loc.Get("BenchmarkHotkey");
            lblBenchmarkWarmup.Text         = Loc.Get("BenchmarkWarmup");
            lblBenchmarkWarmupDesc.Text     = Loc.Get("BenchmarkWarmupDesc");
            lblSettingsHeader.Text          = Loc.Get("SettingsHeader");
            lblSettingsDesc.Text            = Loc.Get("SettingsDesc");
            lblGeneralSection.Text          = Loc.Get("GeneralSection");
            lblSettingsTabFeatures.Text     = Loc.Get("SettingsTabFeatures");
            lblSettingsTabGeneral.Text      = Loc.Get("SettingsTabGeneral");
            lblNavMenuSection.Text          = Loc.Get("NavMenuSection");
            lblNavMenuDesc.Text             = Loc.Get("NavMenuDesc");
            lblStartWithWin.Text            = Loc.Get("StartWithWin");
            lblStartWithWinDesc.Text        = Loc.Get("StartWithWinDesc");
            lblLanguage.Text                = Loc.Get("Language");
            lblScanInterval.Text            = Loc.Get("ScanInterval");
            lblScanIntervalDesc.Text        = Loc.Get("ScanIntervalDesc");
            lblAutoSaveHint.Text            = Loc.Get("AutoSaveHint");
            lblTempAlarm.Text               = Loc.Get("TempAlarmTitle");
            lblTempAlarmDesc.Text           = Loc.Get("TempAlarmDesc");
            lblSessionSummary.Text          = Loc.Get("SessionSummary");
            lblSessionSummaryDesc.Text      = Loc.Get("SessionSummaryDesc");
            lblCpuTempLimit.Text            = Loc.Get("CpuTempLimit");
            lblGpuTempLimit.Text            = Loc.Get("GpuTempLimit");
            lblUpdatesSection.Text          = Loc.Get("UpdatesSection");
            lblUpdateAutoCheck.Text         = Loc.Get("UpdateAutoCheck");
            lblUpdateAutoCheckDesc.Text     = Loc.Get("UpdateAutoCheckDesc");
            lblGpuSettingsHint.Text         = Loc.Get("GpuSettingsHint");
            lblGoGpu.Text                   = Loc.Get("GoToGpuPage");
            lblDeviceSettingsHint.Text      = Loc.Get("DeviceSettingsHint");
            lblGoDevices.Text               = Loc.Get("GoToDevicesPage");
            lblAutoScan.Text                = Loc.Get("AutoScan");
            lblAutoScanDesc.Text            = Loc.Get("AutoScanDesc");
            lblAutoAssign.Text              = Loc.Get("AutoAssign");
            lblAutoAssignDesc.Text          = Loc.Get("AutoAssignDesc");
            lblModulesSection.Text          = Loc.Get("ModulesSection");
            lblModuleSonar.Text             = Loc.Get("ModuleSonar");
            lblModuleSonarDesc.Text         = Loc.Get("ModuleSonarDesc");
            lblModuleAudioDevices.Text      = Loc.Get("ModuleAudioDevices");
            lblModuleAudioDevicesDesc.Text  = Loc.Get("ModuleAudioDevicesDesc");
            lblModuleHardware.Text          = Loc.Get("ModuleHardware");
            lblModuleHardwareDesc.Text      = Loc.Get("ModuleHardwareDesc");
            lblModuleGpuProfile.Text        = Loc.Get("ModuleGpuProfile");
            lblModuleGpuProfileDesc.Text    = Loc.Get("ModuleGpuProfileDesc");
            lblCheckUpdates.Text            = Loc.Get("BtnCheckUpdates");
            txtCurrentVersion.Text          = Loc.Format("UpdateCurrentVersion", UpdateService.CurrentVersion.ToString(3));
            ShowUpdateStatus(_context.LastUpdateResult, fromLanguageChange: true);
            RenderNavToggles();   // satır adları menü etiketlerinden gelir
        }
    }
}
