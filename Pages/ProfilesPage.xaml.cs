using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MessageBox = System.Windows.MessageBox;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;

namespace Warden
{
    /// <summary>Sonar sayfası: varsayılan preset, oyun başına preset kuralları, tarama ve elle ekleme.</summary>
    public partial class ProfilesPage : PageBase
    {
        public ProfilesPage() => InitializeComponent();

        private bool _suppressPresetSave = false;

        /// <summary>Sonar'dan gelen preset listesiyle varsayılan preset kutusunu doldurur.</summary>
        internal void FillDefaultPresets()
        {
            // Listeyi yeniden doldururken SelectionChanged → SaveConfig/ReloadConfig zinciri tetiklenmesin
            _suppressPresetSave = true;
            try
            {
                cbDefaultPreset.Items.Clear();

                foreach (var preset in _host.SonarPresets)
                {
                    if (preset.virtualAudioDevice == "game")
                    {
                        cbDefaultPreset.Items.Add(new PresetComboBoxItem { Text = preset.name, Value = preset.id });
                    }
                }

                if (!string.IsNullOrEmpty(_context.Config.DefaultPresetId))
                    SelectComboBoxByValue(cbDefaultPreset, _context.Config.DefaultPresetId);
            }
            finally
            {
                _suppressPresetSave = false;
            }
        }

        /// <summary>Varsayılan preset seçimini config'den yeniden okur.</summary>
        internal void SelectDefaultPreset()
        {
            _suppressPresetSave = true;
            try
            {
                if (!string.IsNullOrEmpty(_context.Config.DefaultPresetId))
                    SelectComboBoxByValue(cbDefaultPreset, _context.Config.DefaultPresetId);
                else
                    cbDefaultPreset.SelectedIndex = -1;
            }
            finally
            {
                _suppressPresetSave = false;
            }
        }

        private bool? _sonarOn;

        /// <summary>Sonar modülü kapalıyken yalnızca Sonar profili seçimleri kapanır; oyunların diğer ayarları kullanılabilir.</summary>
        internal void ApplySonarState()
        {
            if (_sonarOn == _context.Config.ModuleSonar) return;
            _sonarOn = _context.Config.ModuleSonar;
            cbDefaultPreset.IsEnabled = _context.Config.ModuleSonar;
            RenderRulesList();
        }

        internal void RenderRulesList()
        {
            spRules.Children.Clear();

            foreach (var rule in _context.Config.Rules)
            {
                spRules.Children.Add(BuildRuleItem(rule.Key, rule.Value));
            }
            foreach (var game in _context.Config.GameProfiles.Keys.Where(g => !_context.Config.Rules.ContainsKey(g)).ToList())
                spRules.Children.Add(BuildRuleItem(game, ""));

            // Empty row for adding a new rule
            spRules.Children.Add(BuildAddRow());
        }

        private List<string> GetKnownExeNames()
        {
            var list = new List<string>();
            foreach (var exe in _context.Config.DiscoveredGames)
            {
                if (_context.Config.DiscoveredGameNames.TryGetValue(exe, out string? name) && !string.IsNullOrEmpty(name))
                    list.Add($"{name} ({exe})");
                else
                    list.Add(exe);
            }
            return list.OrderBy(x => x).ToList();
        }

        private UIElement BuildRuleItem(string originalKey, string currentPresetId)
        {
            var rowBorder = new Border
            {
                Background = Brushes.Transparent,
                BorderBrush = (Brush)FindResource("Border"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 12, 0, 12)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Exe
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });                   // Arrow
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Preset
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });                  // Oyuna özel ayarlar
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                      // Delete

            // Exe ComboBox
            string displayKey = originalKey;
            if (_context.Config.DiscoveredGameNames.TryGetValue(originalKey, out string? gameName) && !string.IsNullOrEmpty(gameName))
                displayKey = $"{gameName} ({originalKey})";

            var cbExe = new ComboBox { IsEditable = false };
            var knownExes = GetKnownExeNames();
            // Büyük/küçük harf farkı (ör. "Game.exe" / "game.exe") listede aynı oyunu iki kez göstermesin
            string? existing = knownExes.FirstOrDefault(k => k.Equals(displayKey, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
                knownExes.Insert(0, displayKey);
            else
                displayKey = existing;

            foreach (var exe in knownExes) cbExe.Items.Add(exe);
            cbExe.SelectedItem = displayKey;
            
            Grid.SetColumn(cbExe, 0);
            grid.Children.Add(cbExe);

            // Arrow
            var arrow = new TextBlock
            {
                Text = "→",
                Foreground = (Brush)FindResource("TxtSecond"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(arrow, 1);
            grid.Children.Add(arrow);

            // Preset ComboBox
            var cbPreset = new ComboBox { DisplayMemberPath = "Text", SelectedValuePath = "Value" };
            cbPreset.Items.Add(new PresetComboBoxItem { Text = Loc.Get("GamePresetDefault"), Value = "" });
            foreach (var p in _host.SonarPresets.Where(x => x.virtualAudioDevice == "game"))
            {
                cbPreset.Items.Add(new PresetComboBoxItem { Text = p.name, Value = p.id });
            }
            SelectComboBoxByValue(cbPreset, currentPresetId);
            cbPreset.IsEnabled = _context.Config.ModuleSonar;
            Grid.SetColumn(cbPreset, 2);
            grid.Children.Add(cbPreset);

            // Delete Button
            var btnDel = new Button
            {
                Content = "🗑",
                Style = (Style)FindResource("DangerButton"),
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(12, 0, 0, 0),
                Cursor = Cursors.Hand,
                ToolTip = Loc.Get("BtnDeleteRule")
            };
            btnDel.Click += (s, e) =>
            {
                _context.Config.Rules.Remove(originalKey);
                _context.Config.GameProfiles.Remove(originalKey);
                _context.SaveConfig();
                _context.ReloadConfig();
                RenderRulesList();
            };
            Grid.SetColumn(btnDel, 4);
            grid.Children.Add(btnDel);

            // Save logic
            Action saveRule = () =>
            {
                string newKey = ExeNameHelper.ExtractExeName(cbExe.Text);

                var selectedPreset = cbPreset.SelectedItem as PresetComboBoxItem;

                if (string.IsNullOrEmpty(newKey) || selectedPreset == null) return;

                // Hiçbir şey değişmediyse gereksiz kayıt/reload yapma.
                // Not: karşılaştırma config'deki GÜNCEL değerle yapılır; eskiden satır oluşturulurken yakalanan
                // ilk değerle yapılıyordu ve A→B→A geri dönüşü hiç kaydedilmiyordu.
                bool keyChanged = !newKey.Equals(originalKey, StringComparison.OrdinalIgnoreCase);
                _context.Config.Rules.TryGetValue(originalKey, out string? savedPresetId);
                bool presetChanged = selectedPreset.Value != savedPresetId;
                if (!keyChanged && !presetChanged) return;

                // Başka bir kuralın exe'sine çevrilirse o kural sessizce eziliyordu → engelle ve satırı eski haline getir
                if (keyChanged && _context.Config.Rules.ContainsKey(newKey))
                {
                    MessageBox.Show(Loc.Format("RuleExists", newKey), Loc.Get("Warning"),
                                    MessageBoxButton.OK, MessageBoxImage.Warning);
                    Dispatcher.BeginInvoke(new Action(RenderRulesList));
                    return;
                }

                if (keyChanged)
                {
                    _context.Config.Rules.Remove(originalKey);
                    if (_context.Config.GameProfiles.Remove(originalKey, out var moved))
                        _context.Config.GameProfiles[newKey] = moved;
                    if (!_context.Config.DiscoveredGames.Contains(newKey, StringComparer.OrdinalIgnoreCase))
                        _context.Config.DiscoveredGames.Add(newKey);
                }

                _context.Config.Rules[newKey] = selectedPreset.Value;
                _context.SaveConfig();
                _context.ReloadConfig();

                if (keyChanged)
                {
                    RenderRulesList();
                }
            };

            cbExe.SelectionChanged += (s, e) => saveRule();
            cbPreset.SelectionChanged += (s, e) => saveRule();

            var details = BuildGameSettings(originalKey, out var btnDetails);
            Grid.SetColumn(btnDetails, 3);
            grid.Children.Add(btnDetails);

            var row = new StackPanel();
            row.Children.Add(grid);
            row.Children.Add(details);
            rowBorder.Child = row;
            return rowBorder;
        }

        private string? _openGame;   // ayarları açık oyun; liste yeniden çizilince de açık kalır

        /// <summary>
        /// Oyunun kendi GPU profili ve sıcaklık sınırları. Boş alan genel ayarı kullanır.
        /// <paramref name="toggle"/> satırdaki özet düğmesidir; paneli açıp kapatır.
        /// </summary>
        private UIElement BuildGameSettings(string game, out Button toggle)
        {
            var cfg = _context.Config;
            var saved = cfg.ProfileOf(game);

            var cbGpu = new ComboBox { Width = 150, IsEnabled = cfg.ModuleGpuProfile };
            cbGpu.Items.Add(Loc.Get("GameUseGlobal"));
            for (int i = 1; i <= 5; i++) cbGpu.Items.Add(Loc.Format("GameGpuProfileN", i));
            cbGpu.SelectedIndex = saved?.GpuProfile ?? 0;

            System.Windows.Controls.TextBox LimitBox(int? value) => new()
            {
                Width = 70, Height = 34, VerticalContentAlignment = VerticalAlignment.Center, Text = value?.ToString() ?? "", IsEnabled = cfg.ModuleHardware,
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Center
            };
            var txtCpu = LimitBox(saved?.CpuTempLimit);
            var txtGpu = LimitBox(saved?.GpuTempLimit);

            var button = new Button
            {
                Style = (Style)FindResource("FlatButton"), Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(12, 0, 0, 0), ToolTip = Loc.Get("GameSettingsTip")
            };
            void ShowSummary()
            {
                var p = cfg.ProfileOf(game);
                var parts = new List<string>();
                if (p?.GpuProfile is int g) parts.Add(Loc.Format("GameGpuProfileN", g));
                if (p?.CpuTempLimit is int c) parts.Add($"CPU {c}°");
                if (p?.GpuTempLimit is int t) parts.Add($"GPU {t}°");
                button.Content = new TextBlock
                {
                    Text = parts.Count > 0 ? string.Join(" · ", parts) : Loc.Get("GameSettings"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = (Brush)FindResource(parts.Count > 0 ? "Accent" : "TxtSecond")
                };
            }
            ShowSummary();

            void Save()
            {
                static int? Parse(string text) => int.TryParse(text.Trim(), out int v) ? v : null;
                cfg.SetProfile(game, new GameProfile
                {
                    GpuProfile = cbGpu.SelectedIndex > 0 ? cbGpu.SelectedIndex : null,
                    CpuTempLimit = Parse(txtCpu.Text),
                    GpuTempLimit = Parse(txtGpu.Text)
                });
                // Sınırlanan veya geçersiz değer kutuda da görünsün
                var now = cfg.ProfileOf(game);
                txtCpu.Text = now?.CpuTempLimit?.ToString() ?? "";
                txtGpu.Text = now?.GpuTempLimit?.ToString() ?? "";
                _context.SaveConfig();
                _context.ReloadConfig();
                ShowSummary();
            }
            cbGpu.SelectionChanged += (s, e) => Save();
            foreach (var box in new[] { txtCpu, txtGpu })
            {
                string before = box.Text;
                box.GotKeyboardFocus += (s, e) => before = box.Text;
                box.LostKeyboardFocus += (s, e) => { if (box.Text != before) Save(); };
                box.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter && box.Text != before) { Save(); before = box.Text; } };
            }

            var fields = new WrapPanel();
            void Field(string label, UIElement input)
            {
                var item = new StackPanel { Margin = new Thickness(0, 0, 24, 8) };
                item.Children.Add(new TextBlock { Text = label, Foreground = (Brush)FindResource("TxtSecond"), Margin = new Thickness(0, 0, 0, 5) });
                item.Children.Add(input);
                fields.Children.Add(item);
            }
            Field(Loc.Get("GameGpuProfile"), cbGpu);
            Field(Loc.Format("GameCpuLimit", cfg.CpuTempLimit), txtCpu);
            Field(Loc.Format("GameGpuLimit", cfg.GpuTempLimit), txtGpu);
            ((FrameworkElement)txtCpu).HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            ((FrameworkElement)txtGpu).HorizontalAlignment = System.Windows.HorizontalAlignment.Left;

            var panel = new StackPanel { Margin = new Thickness(0, 14, 0, 0), Visibility = game == _openGame ? Visibility.Visible : Visibility.Collapsed };
            panel.Children.Add(fields);
            panel.Children.Add(new TextBlock
            {
                Text = Loc.Format("GameSettingsHint", cfg.TargetProfile), Foreground = (Brush)FindResource("TxtSecond"),
                FontSize = 12, TextWrapping = TextWrapping.Wrap
            });

            button.Click += (s, e) =>
            {
                bool open = panel.Visibility != Visibility.Visible;
                panel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                _openGame = open ? game : null;
            };
            toggle = button;
            return panel;
        }

        private UIElement BuildAddRow()
        {
            var rowBorder = new Border
            {
                Background = Brushes.Transparent,
                BorderBrush = (Brush)FindResource("Border"),
                BorderThickness = new Thickness(0, 0, 0, 0),
                Padding = new Thickness(0, 12, 0, 12)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cbExe = new ComboBox { IsEditable = false };
            foreach (var exe in GetKnownExeNames()) cbExe.Items.Add(exe);
            Grid.SetColumn(cbExe, 0);
            grid.Children.Add(cbExe);

            var arrow = new TextBlock
            {
                Text = "→",
                Foreground = (Brush)FindResource("TxtSecond"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(arrow, 1);
            grid.Children.Add(arrow);

            var cbPreset = new ComboBox { DisplayMemberPath = "Text", SelectedValuePath = "Value" };
            cbPreset.Items.Add(new PresetComboBoxItem { Text = Loc.Get("GamePresetDefault"), Value = "" });
            foreach (var p in _host.SonarPresets.Where(x => x.virtualAudioDevice == "game"))
            {
                cbPreset.Items.Add(new PresetComboBoxItem { Text = p.name, Value = p.id });
            }
            cbPreset.SelectedIndex = 0;
            cbPreset.IsEnabled = _context.Config.ModuleSonar;
            Grid.SetColumn(cbPreset, 2);
            grid.Children.Add(cbPreset);

            var btnAdd = new Button
            {
                Content = "+ " + Loc.Get("BtnAddManual"),
                Style = (Style)FindResource("AccentButton"),
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(12, 0, 0, 0),
                Cursor = Cursors.Hand,
                ToolTip = Loc.Get("BtnAddRule")
            };

            Action addRule = () =>
            {
                string newKey = ExeNameHelper.ExtractExeName(cbExe.Text);

                var selectedPreset = cbPreset.SelectedItem as PresetComboBoxItem;

                if (string.IsNullOrEmpty(newKey) || selectedPreset == null) return;

                _context.Config.Rules[newKey] = selectedPreset.Value;
                if (!_context.Config.DiscoveredGames.Contains(newKey, StringComparer.OrdinalIgnoreCase))
                    _context.Config.DiscoveredGames.Add(newKey);

                _context.SaveConfig();
                _context.ReloadConfig();
                RenderRulesList(); // Re-render everything to convert this row to a normal rule
            };

            btnAdd.Click += (s, e) => addRule();
            Grid.SetColumn(btnAdd, 3);
            grid.Children.Add(btnAdd);

            rowBorder.Child = grid;
            return rowBorder;
        }

        private void CbDefaultPreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressPresetSave) return;
            if (cbDefaultPreset.SelectedItem is PresetComboBoxItem item &&
                item.Value != _context.Config.DefaultPresetId)
            {
                _context.Config.DefaultPresetId = item.Value;
                _context.SaveConfig();
                _context.ReloadConfig();
            }
        }

        private async void BtnScan_Click(object sender, RoutedEventArgs e)
        {
            lblScanBtn.Text = Loc.Get("Scanning");
            btnScan.IsEnabled = false;
            string scanResult = "";

            try
            {
                // Tarama, kaldırılan oyunların silinmesi ve GG profili ataması açılış taramasıyla ortak
                var result = await _context.SyncGamesAsync();
                if (result == null)
                {
                    scanResult = Loc.Get("ScanBusy");
                }
                else
                {
                    // Sonuç, kimsenin görmediği sol alttaki küçük kutu yerine butonun üzerinde gösterilir
                    scanResult = result.Added.Count > 0 ? Loc.Format("ScanDone", result.Added.Count) : Loc.Get("ScanNone");
                    if (result.Assigned.Count > 0) scanResult += " · " + Loc.Format("ScanMatched", result.Assigned.Count);
                    if (result.Removed.Count > 0) scanResult += " · " + Loc.Format("ScanRemoved", result.Removed.Count);
                }
            }
            catch (Exception ex)
            {
                scanResult = ex.Message;
                MessageBox.Show(ex.Message, "Warden", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                // Hata olsa bile buton tekrar kullanılabilir olmalı (eskiden kalıcı olarak devre dışı kalabiliyordu)
                btnScan.IsEnabled = true;
            }

            lblScanBtn.Text = "✔ " + scanResult;
            await Task.Delay(3000);
            lblScanBtn.Text = Loc.Get("BtnScan");
        }

        private void BtnClearGames_Click(object sender, RoutedEventArgs e)
        {
            _context.Config.DiscoveredGames.Clear();
            _context.Config.DiscoveredGameNames.Clear();
            _context.SaveConfig();
            RenderRulesList();
            MessageBox.Show(Loc.Get("ClearedSuccess"), Loc.Get("ClearedSuccessTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnBrowseExe_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Executable Files|*.exe",
                Title = Loc.Get("ManualAdd") ?? "Select EXE File",
                CheckFileExists = false,
                CheckPathExists = false,
                ValidateNames = false
            };

            if (dialog.ShowDialog() == true)
            {
                txtManualExe.Text = System.IO.Path.GetFileName(dialog.FileName);
                if (string.IsNullOrEmpty(txtManualName.Text))
                {
                    txtManualName.Text = System.IO.Path.GetFileNameWithoutExtension(dialog.FileName);
                }
            }
        }

        private void BtnAddManual_Click(object sender, RoutedEventArgs e)
        {
            string exe = txtManualExe.Text.Trim();
            string name = txtManualName.Text.Trim();

            if (string.IsNullOrEmpty(exe)) return;

            exe = System.IO.Path.GetFileName(exe); // Tam yol yapıştırılırsa yalnızca dosya adını al
            if (string.IsNullOrEmpty(exe)) return;
            if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                exe += ".exe";

            if (!_context.Config.DiscoveredGames.Contains(exe, StringComparer.OrdinalIgnoreCase))
                _context.Config.DiscoveredGames.Add(exe);

            if (!string.IsNullOrEmpty(name))
                _context.Config.DiscoveredGameNames[exe] = name;
            else if (!_context.Config.DiscoveredGameNames.ContainsKey(exe))
                _context.Config.DiscoveredGameNames[exe] = "";

            _context.SaveConfig();
            RenderRulesList();
            
            txtManualExe.Text = "";
            txtManualName.Text = "";
            
            MessageBox.Show(Loc.Get("ManualSuccess"), Loc.Get("Info"), MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private static void SelectComboBoxByValue(ComboBox cb, string value)
        {
            for (int i = 0; i < cb.Items.Count; i++)
            {
                if (cb.Items[i] is PresetComboBoxItem item && item.Value == value)
                { cb.SelectedIndex = i; return; }
            }
        }

        internal void StartScan() => BtnScan_Click(btnScan, new RoutedEventArgs());

        internal override void ApplyLanguage()
        {
            lblPageHeader.Text         = Loc.Get("RulesHeader");
            lblPageDesc.Text           = Loc.Get("RulesDesc");
            lblDefaultConfig.Text      = Loc.Get("DefaultEQ");
            lblDefaultConfigDesc.Text  = Loc.Get("DefaultEQDesc");
            lblPerApp.Text             = Loc.Get("PerAppConfig");
            lblTargetPresetHeader.Text = Loc.Get("TargetSonarConfig");
            lblScanBtn.Text            = Loc.Get("BtnScan");
            lblBtnClear.Text           = Loc.Get("BtnClear");
            lblManualAdd.Text          = Loc.Get("ManualAdd");
            lblBtnAddManual.Text       = Loc.Get("BtnAddManual");
            btnBrowseExe.ToolTip       = Loc.Get("ManualBrowse");
        }
    }

    public class PresetComboBoxItem
    {
        public string Text  { get; set; } = "";
        public string Value { get; set; } = "";
        public override string ToString() => Text;
    }
}
