using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Warden
{
    /// <summary>Bildirimler sayfası: oyundayken davranış, görünüm ve tür başına aç/kapa ile önem.</summary>
    public partial class NotificationsPage : PageBase
    {
        public NotificationsPage() => InitializeComponent();

        private static readonly (string Group, NotifyKind[] Kinds)[] Groups =
        {
            ("NotifyGroupGame",       new[] { NotifyKind.SessionSummary, NotifyKind.PresetSwitched, NotifyKind.Benchmark }),
            ("NotifyGroupHardware",   new[] { NotifyKind.TempAlarm, NotifyKind.GpuProfile, NotifyKind.Battery }),
            ("NotifyGroupConnection", new[] { NotifyKind.PingSpike, NotifyKind.SonarConnection }),
            ("NotifyGroupSystem",     new[] { NotifyKind.GameScan, NotifyKind.LowDiskSpace, NotifyKind.Update })
        };

        internal override void OnShown() => Render();   // modüller başka sayfada açılıp kapanmış olabilir

        internal override void ApplyLanguage()
        {
            lblNotifyHeader.Text = Loc.Get("NotifyHeader");
            lblNotifyDesc.Text   = Loc.Get("NotifyDesc");
            lblNotifySample.Text = Loc.Get("NotifyShowSample");
            Render();
        }

        private void BtnNotifySample_Click(object sender, RoutedEventArgs e) => _context.ShowSampleNotification();

        private void Save()
        {
            _context.SaveConfig();
            _context.ReloadConfig();
        }

        private void Render()
        {
            var cfg = _context.Config;
            pnlNotify.Children.Clear();

            var options = new WrapPanel();
            void Option<T>(string label, string keyPrefix, T current, Action<T> set) where T : struct, Enum
            {
                var item = new StackPanel { Margin = new Thickness(0, 0, 20, 0) };
                item.Children.Add(Text(Loc.Get(label), "TxtSecond", 12, new Thickness(0, 0, 0, 6)));
                item.Children.Add(Choice(keyPrefix, current, 230, v => { set(v); Save(); }));
                options.Children.Add(item);
            }
            Option("NotifyInGame", "NotifyInGame_", cfg.NotifyInGame, v => cfg.NotifyInGame = v);
            Option("NotifyStyle", "NotifyStyle_", cfg.NotifyStyle, v => { cfg.NotifyStyle = v; Dispatcher.BeginInvoke(new Action(Render)); });
            if (cfg.NotifyStyle == NotifyStyle.Card)
                Option("NotifyCorner", "NotifyCorner_", cfg.NotifyCorner, v => cfg.NotifyCorner = v);
            var top = new StackPanel();
            top.Children.Add(options);
            top.Children.Add(Text(Loc.Get(cfg.NotifyStyle == NotifyStyle.Card ? "NotifyCardHint" : "NotifyWindowsHint"),
                                  "TxtSecond", 12, new Thickness(0, 10, 0, 0)));
            pnlNotify.Children.Add(Card(top));

            foreach (var (group, kinds) in Groups)
            {
                var rows = new StackPanel();
                rows.Children.Add(Text(Loc.Get(group), "TxtPrimary", 15, new Thickness(0, 0, 0, 6), FontWeights.SemiBold));
                foreach (var kind in kinds) rows.Children.Add(BuildRow(kind));
                pnlNotify.Children.Add(Card(rows));
            }
        }

        private UIElement BuildRow(NotifyKind kind)
        {
            var cfg = _context.Config;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            text.Children.Add(Text(Loc.Get("Notify_" + kind), "TxtPrimary", 13, default));
            text.Children.Add(Text(Loc.Get(ModuleOff(kind) ? "NotifyModuleOff" : "Notify_" + kind + "Desc"), "TxtSecond", 12, new Thickness(0, 2, 0, 0)));
            grid.Children.Add(text);

            var level = Choice("NotifyLevel_", cfg.LevelOf(kind), 140, v => { cfg.SetNotification(kind, cfg.IsNotifyOn(kind), v); Save(); });
            Grid.SetColumn(level, 1);
            grid.Children.Add(level);

            var toggle = new CheckBox
            {
                IsChecked = cfg.IsNotifyOn(kind), VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right
            };
            System.Windows.Automation.AutomationProperties.SetName(toggle, Loc.Get("Notify_" + kind));
            Grid.SetColumn(toggle, 2);
            grid.Children.Add(toggle);

            var row = new StackPanel();
            row.Children.Add(grid);
            var limits = kind == NotifyKind.TempAlarm ? BuildLimits() : null;
            if (limits != null) row.Children.Add(limits);

            void ShowState()
            {
                bool on = cfg.IsNotifyOn(kind);
                level.Visibility = on ? Visibility.Visible : Visibility.Hidden;
                if (limits != null) limits.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            }
            ShowState();
            void Toggle(object s, RoutedEventArgs e) { cfg.SetNotification(kind, toggle.IsChecked == true, cfg.LevelOf(kind)); Save(); ShowState(); }
            toggle.Checked += Toggle;
            toggle.Unchecked += Toggle;

            return new Border
            {
                BorderBrush = (Brush)FindResource("Border"), BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 10, 0, 10), Child = row
            };
        }

        /// <summary>Genel CPU / GPU sıcaklık sınırları (oyuna özel sınırlar Oyunlar sayfasındadır).</summary>
        private FrameworkElement BuildLimits()
        {
            var cfg = _context.Config;
            var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            void Limit(string label, Func<int> get, Action<int> set)
            {
                var caption = Text(Loc.Get(label), "TxtSecond", 12, new Thickness(0, 0, 10, 0));
                caption.VerticalAlignment = VerticalAlignment.Center;
                panel.Children.Add(caption);
                var box = new TextBox
                {
                    Width = 70, Height = 34, Text = get().ToString(), Margin = new Thickness(0, 0, 24, 0),
                    HorizontalContentAlignment = System.Windows.HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
                };
                void Commit()
                {
                    int value = int.TryParse(box.Text, out int v) ? Math.Clamp(v, AppConfig.MinTempLimit, AppConfig.MaxTempLimit) : get();
                    box.Text = value.ToString();
                    if (value == get()) return;
                    set(value);
                    Save();
                }
                box.LostKeyboardFocus += (s, e) => Commit();
                box.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) Commit(); };
                panel.Children.Add(box);
            }
            Limit("CpuTempLimit", () => cfg.CpuTempLimit, v => cfg.CpuTempLimit = v);
            Limit("GpuTempLimit", () => cfg.GpuTempLimit, v => cfg.GpuTempLimit = v);
            return panel;
        }

        private bool ModuleOff(NotifyKind kind)
        {
            var cfg = _context.Config;
            return kind switch
            {
                NotifyKind.PresetSwitched or NotifyKind.SonarConnection => !cfg.ModuleSonar,
                NotifyKind.SessionSummary or NotifyKind.TempAlarm       => !cfg.ModuleHardware,
                NotifyKind.GpuProfile                                   => !cfg.ModuleGpuProfile,
                NotifyKind.Benchmark                                    => !cfg.ModuleBenchmark,
                NotifyKind.Battery                                      => !cfg.ModuleDeviceBattery,
                NotifyKind.PingSpike                                    => !cfg.ModuleNetwork,
                _ => false
            };
        }

        /// <summary>Enum değerleri için açılır liste; metinler "önek + değer adı" anahtarından gelir.</summary>
        private static ComboBox Choice<T>(string keyPrefix, T current, double width, Action<T> set) where T : struct, Enum
        {
            var values = Enum.GetValues<T>();
            var box = new ComboBox { Width = width, VerticalAlignment = VerticalAlignment.Center };
            foreach (var v in values) box.Items.Add(Loc.Get(keyPrefix + v));
            box.SelectedIndex = Array.IndexOf(values, current);
            box.SelectionChanged += (s, e) => { if (box.SelectedIndex >= 0) set(values[box.SelectedIndex]); };
            return box;
        }

        private Border Card(UIElement child) => new()
        {
            Background = (Brush)FindResource("BgCard"), BorderBrush = (Brush)FindResource("Border"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(0, 0, 0, 12), Child = child
        };

        private TextBlock Text(string text, string brush, double size, Thickness margin, FontWeight? weight = null) => new()
        {
            Text = text, Foreground = (Brush)FindResource(brush), FontSize = size, Margin = margin,
            FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap
        };
    }
}
