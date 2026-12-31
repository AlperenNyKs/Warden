using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MessageBox = System.Windows.MessageBox;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace Warden
{
    /// <summary>Benchmark sayfası: kayıt, kayıt listesi ve karşılaştırma.</summary>
    public partial class BenchmarkPage : PageBase
    {
        public BenchmarkPage() => InitializeComponent();

        internal override void OnShown()
        {
            RenderBenchmarks();
            _benchmarkTimer.Start();
        }

        internal override void OnHidden() => _benchmarkTimer.Stop();

        internal override void LoadConfig()
        {
            var cfg = _context.Config;
            cbBenchmarkEfficiency.Items.Clear();
            foreach (var (basis, key) in new[] { (EfficiencyBasis.Gpu, "EffGpu"), (EfficiencyBasis.Cpu, "EffCpu"), (EfficiencyBasis.Total, "EffTotal") })
            {
                var item = new ComboBoxItem { Content = Loc.Get(key), Tag = basis };
                cbBenchmarkEfficiency.Items.Add(item);
                if (basis == cfg.BenchmarkEfficiency) cbBenchmarkEfficiency.SelectedItem = item;
            }
        }

        // Sayfa açıkken saniyede bir: canlı durum (geçen süre, FPS)
        private readonly System.Windows.Threading.DispatcherTimer _benchmarkTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        private bool _benchmarkTimerHooked;

        internal void RenderBenchmarks()
        {
            if (!_benchmarkTimerHooked)
            {
                _benchmarkTimer.Tick += (s, e) => UpdateBenchmarkStatus();
                _benchmarkTimerHooked = true;
            }
            if (txtBenchmarkLabel.Text != _context.NextBenchmarkLabel) txtBenchmarkLabel.Text = _context.NextBenchmarkLabel;
            UpdateBenchmarkStatus();

            var basis = _context.Config.BenchmarkEfficiency;
            int warmup = _context.Config.BenchmarkWarmupSeconds;
            spBenchmarkRuns.Children.Clear();
            var runs = _context.Benchmarks.LoadAll();
            _benchmarkRuns = runs.SelectMany(BenchmarkLaps.Expand).ToList();   // turlu kayıtlar tur tur karşılaştırılır
            _benchmarkSelected.IntersectWith(runs.Select(r => r.Id));   // silinen kayıtlar seçimden düşer
            RenderBenchmarkCompare();
            if (runs.Count == 0)
            {
                spBenchmarkRuns.Children.Add(new TextBlock
                {
                    Text = Loc.Get("BenchmarkNoRuns"),
                    Foreground = (Brush)FindResource("TxtSecond"),
                    Margin = new Thickness(0, 12, 0, 12)
                });
                return;
            }
            for (int i = 0; i < runs.Count; i++)
                spBenchmarkRuns.Children.Add(BuildBenchmarkRow(runs[i], BenchmarkStats.Compute(runs[i], warmup), basis, first: i == 0));
        }

        private void UpdateBenchmarkStatus()
        {
            string hotkey = "Ctrl+Shift+" + _context.Config.BenchmarkHotkey;
            var live = _context.Benchmark.Live;
            lblBenchmarkToggle.Text = Loc.Get(live != null ? "BenchmarkStop" : "BenchmarkStart");
            // Kısayol başka bir uygulamada kayıtlıysa çalışmayan bir tuşu önermesin
            lblBenchmarkToggleHotkey.Text = _context.HotkeyRegistered == true ? hotkey : "";
            txtBenchmarkHint.Text = Loc.Format("BenchmarkHint", _context.Config.BenchmarkWarmupSeconds);

            if (live is (string app, var fps, TimeSpan elapsed))
            {
                txtBenchmarkStatus.Text = Loc.Format("BenchmarkRecording", elapsed.ToString(@"mm\:ss"),
                    string.IsNullOrEmpty(app) ? "–" : app, fps is double f ? Math.Round(f).ToString() : "–");
                txtBenchmarkStatus.Foreground = (Brush)FindResource("Accent");
            }
            else if (RtssReader.ReadApps().Count == 0)
            {
                txtBenchmarkStatus.Text = Loc.Get("BenchmarkNoRtss");
                txtBenchmarkStatus.Foreground = (Brush)FindResource("AccentRed");
            }
            else
            {
                txtBenchmarkStatus.Text = Loc.Format("BenchmarkReady", hotkey);
                txtBenchmarkStatus.Foreground = (Brush)FindResource("TxtPrimary");
            }
        }

        private void TxtBenchmarkLabel_TextChanged(object sender, TextChangedEventArgs e)
            => _context.NextBenchmarkLabel = txtBenchmarkLabel.Text;

        private void BtnBenchmarkToggle_Click(object sender, RoutedEventArgs e)
        {
            _context.ToggleBenchmark();
            UpdateBenchmarkStatus();
        }

        private void CbBenchmarkEfficiency_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_host.IsPopulatingControls || cbBenchmarkEfficiency.SelectedItem is not ComboBoxItem { Tag: EfficiencyBasis basis }) return;
            if (basis == _context.Config.BenchmarkEfficiency) return;
            _context.Config.BenchmarkEfficiency = basis;
            _context.SaveConfig();
            RenderBenchmarks();   // listedeki FPS/W satırları ve karşılaştırma tablosu
        }

        private static string Num(double? v, string format = "0") => v is double d ? d.ToString(format) : "–";

        private static string BasisName(EfficiencyBasis basis)
            => Loc.Get(basis switch { EfficiencyBasis.Gpu => "EffGpu", EfficiencyBasis.Cpu => "EffCpu", _ => "EffTotal" });

        // ── Karşılaştırma ───────────────────────────────────────────────

        private readonly HashSet<string> _benchmarkSelected = new();
        private List<BenchmarkRun> _benchmarkRuns = new();
        private List<CompareGroup> _compareGroups = new();          // ekrandaki sırayla
        private CompareGroup? _compareBaseline;
        private readonly List<string> _compareOrder = new();        // sürükle-bırak ile verilen sıra (etiketler)
        private string? _compareBaselineLabel;                      // "Temel yap" ile seçilen
        private readonly Dictionary<string, int> _compareColorSlots = new(StringComparer.CurrentCultureIgnoreCase);
        private BenchmarkChart? _fpsChart, _metricChart;

        // Kategorik palet (koyu mod, kart zemini #13131A üzerinde doğrulandı)
        private static readonly string[] SeriesColors = { "#3987e5", "#d95926", "#199e70", "#c98500" };
        private const string BetterColor = "#5FD6A0";

        private string MetricName(string key)
            => key == "FpsPerWatt" ? Loc.Format("CmpFpsPerWatt", BasisName(_context.Config.BenchmarkEfficiency)) : Loc.Get("Cmp" + key);

        // Renk gruba bağlıdır, sıraya değil: sütun sürüklenince grubun rengi değişmez. Yeni gruba ilk boş renk verilir.
        private string GroupColor(CompareGroup g) => SeriesColors[_compareColorSlots[g.Label]];

        private void AssignColorSlots(IReadOnlyList<CompareGroup> groups)
        {
            var labels = groups.Select(g => g.Label).ToList();
            foreach (var stale in _compareColorSlots.Keys.Where(k => !labels.Contains(k, StringComparer.CurrentCultureIgnoreCase)).ToList())
                _compareColorSlots.Remove(stale);
            foreach (var label in labels.Where(l => !_compareColorSlots.ContainsKey(l)))
                _compareColorSlots[label] = Enumerable.Range(0, SeriesColors.Length).First(i => !_compareColorSlots.ContainsValue(i));
        }

        private void RenderBenchmarkCompare()
        {
            int warmup = _context.Config.BenchmarkWarmupSeconds;
            var groups = BenchmarkCompare.Group(_benchmarkRuns.Where(r => _benchmarkSelected.Contains(r.Id)), warmup);
            bool trimmed = groups.Count > BenchmarkCompare.MaxGroups;
            groups = groups.Take(BenchmarkCompare.MaxGroups).ToList();

            bool ready = groups.Count >= 2;
            pnlBenchmarkCompare.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
            btnBenchmarkExport.IsEnabled = ready;
            if (!ready)
            {
                _compareGroups = groups;
                _compareBaseline = null;
                txtBenchmarkCompareHint.Text = Loc.Get("BenchmarkCompareHint");
                return;
            }

            AssignColorSlots(groups);
            var (ordered, baseline) = BenchmarkCompare.Arrange(groups, _compareOrder, _compareBaselineLabel);
            _compareGroups = ordered;
            _compareBaseline = baseline;

            txtBenchmarkCompareHint.Text = Loc.Format("BenchmarkCompareBaseline", baseline.Label) +
                                           (trimmed ? " " + Loc.Format("BenchmarkCompareMax", BenchmarkCompare.MaxGroups) : "");
            BuildCompareHeadline();
            BuildCompareWarnings();
            BuildCompareTable();
            RenderBenchmarkCharts();
        }

        /// <summary>"+2,8%" / "+6,0 °C"; anlamsız farkın başında "~".</summary>
        private static string DiffText(CompareMetric m, Comparison c)
        {
            if (c.Diff is not double d) return "";
            string sign = d >= 0 ? "+" : "";
            string text = m.Absolute ? $"{sign}{d:0.0} °C" : $"{sign}{d:0.0}%";
            return c.Verdict == DiffVerdict.NotSignificant ? "~" + text : text;
        }

        private Brush DiffBrush(Comparison c) => c.Verdict switch
        {
            DiffVerdict.Better => BrushFrom(BetterColor),
            DiffVerdict.Worse => (Brush)FindResource("AccentRed"),
            _ => (Brush)FindResource("TxtMuted")
        };

        /// <summary>Temel dışındaki her grup için tek satır: FPS, %1 low, kararlı GPU sıcaklığı, GPU gücü.</summary>
        private void BuildCompareHeadline()
        {
            spBenchmarkHeadline.Children.Clear();
            var basis = _context.Config.BenchmarkEfficiency;
            var keys = new[] { ("AvgFps", "FPS"), ("Low1Fps", Loc.Get("HeadlineLow1")), ("GpuTempSteady", Loc.Get("HeadlineGpuTemp")),
                               ("GpuPower", Loc.Get("HeadlineGpuPower")) };

            foreach (var g in _compareGroups.Where(g => g != _compareBaseline))
            {
                var line = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
                line.Children.Add(Swatch(GroupColor(g)));
                line.Children.Add(new TextBlock
                {
                    Text = g.Label + ":", FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("TxtPrimary"),
                    Margin = new Thickness(0, 0, 8, 0)
                });
                foreach (var (key, name) in keys)
                {
                    var m = BenchmarkCompare.Metric(key);
                    var c = BenchmarkCompare.Compare(m, _compareBaseline!, g, basis);
                    if (c.Diff == null) continue;
                    line.Children.Add(new TextBlock { Text = name + " ", Foreground = (Brush)FindResource("TxtSecond") });
                    line.Children.Add(new TextBlock { Text = DiffText(m, c), Foreground = DiffBrush(c), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 14, 0) });
                }
                spBenchmarkHeadline.Children.Add(line);
            }
        }

        private void BuildCompareWarnings()
        {
            var notes = new List<string>();
            if (BenchmarkCompare.DurationMismatch(_compareGroups)) notes.Add(Loc.Get("BenchmarkDurationMismatch"));
            notes.Add(_compareGroups.Any(g => g.Runs.Count < 2) ? Loc.Get("BenchmarkSingleRunNote") : Loc.Get("BenchmarkSignificanceNote"));

            spBenchmarkWarnings.Children.Clear();
            foreach (var note in notes)
                spBenchmarkWarnings.Children.Add(new TextBlock
                {
                    Text = "• " + note, Foreground = (Brush)FindResource("TxtMuted"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                });
        }

        private static System.Windows.Shapes.Rectangle Swatch(string color) => new()
        {
            Width = 12, Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = BrushFrom(color),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        };

        /// <summary>
        /// Ölçüler satırda, gruplar sütunda (sabit genişlik). Başlıklar sürüklenerek yer değiştirir; "Temel yap" farkların
        /// hangi gruba göre hesaplanacağını seçer.
        /// </summary>
        private void BuildCompareTable()
        {
            var basis = _context.Config.BenchmarkEfficiency;
            var g = grdBenchmarkCompare;
            g.Children.Clear();
            g.RowDefinitions.Clear();
            g.ColumnDefinitions.Clear();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
            foreach (var _ in _compareGroups) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });

            void Add(UIElement e, int row, int col)
            {
                Grid.SetRow(e, row);
                Grid.SetColumn(e, col);
                g.Children.Add(e);
            }

            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < _compareGroups.Count; i++)
                Add(BuildCompareHeader(_compareGroups[i]), 0, i + 1);

            int r = 1;
            foreach (var m in BenchmarkCompare.Metrics)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var line = new Border { BorderBrush = (Brush)FindResource("Border"), BorderThickness = new Thickness(0, 1, 0, 0) };
                Grid.SetColumnSpan(line, _compareGroups.Count + 1);
                Add(line, r, 0);
                Add(new TextBlock
                {
                    Text = MetricName(m.Key), Foreground = (Brush)FindResource("TxtSecond"), FontSize = 12.5,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 8, 6), TextWrapping = TextWrapping.Wrap
                }, r, 0);

                for (int i = 0; i < _compareGroups.Count; i++)
                {
                    var group = _compareGroups[i];
                    var cell = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 8, 6) };
                    cell.Children.Add(new TextBlock { Text = Num(group.Value(m, basis), m.Format), Foreground = (Brush)FindResource("TxtPrimary"), FontWeight = FontWeights.SemiBold });
                    if (group != _compareBaseline)
                    {
                        var c = BenchmarkCompare.Compare(m, _compareBaseline!, group, basis);
                        cell.Children.Add(new TextBlock
                        {
                            Text = "  " + DiffText(m, c), FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                            Foreground = DiffBrush(c),
                            ToolTip = c.Verdict == DiffVerdict.NotSignificant ? Loc.Get("BenchmarkNotSignificantTip") : null
                        });
                    }
                    Add(cell, r, i + 1);
                }
                r++;
            }
        }

        private UIElement BuildCompareHeader(CompareGroup group)
        {
            bool isBaseline = group == _compareBaseline;
            var head = new StackPanel();
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            title.Children.Add(Swatch(GroupColor(group)));
            title.Children.Add(new TextBlock
            {
                Text = group.Label, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("TxtPrimary"),
                TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 140
            });
            head.Children.Add(title);

            var sub = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            sub.Children.Add(new TextBlock { Text = Loc.Format("BenchmarkRunsCount", group.Runs.Count) + " · ", Foreground = (Brush)FindResource("TxtMuted"), FontSize = 12.5 });
            if (isBaseline)
            {
                sub.Children.Add(new TextBlock { Text = Loc.Get("BenchmarkBaseline"), Foreground = (Brush)FindResource("Accent"), FontSize = 12.5, FontWeight = FontWeights.SemiBold });
            }
            else
            {
                var make = new TextBlock
                {
                    Text = Loc.Get("BenchmarkMakeBaseline"), Foreground = (Brush)FindResource("TxtSecond"), FontSize = 12.5,
                    TextDecorations = TextDecorations.Underline, Cursor = Cursors.Hand
                };
                make.MouseLeftButtonUp += (s, e) => { _compareBaselineLabel = group.Label; RenderBenchmarkCompare(); e.Handled = true; };
                sub.Children.Add(make);
            }
            head.Children.Add(sub);

            // Sürükle-bırak: başlığı tutup başka bir başlığın üstüne bırakınca o sıraya geçer
            var border = new Border
            {
                Child = head, Padding = new Thickness(6, 4, 6, 6), Margin = new Thickness(-6, 0, 8, 6), CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent, AllowDrop = true, Cursor = Cursors.SizeAll, ToolTip = Loc.Get("BenchmarkDragTip")
            };
            border.MouseMove += (s, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed)
                    DragDrop.DoDragDrop(border, group.Label, System.Windows.DragDropEffects.Move);
            };
            border.DragEnter += (s, e) => border.Background = (Brush)FindResource("BgHover");
            border.DragLeave += (s, e) => border.Background = Brushes.Transparent;
            border.Drop += (s, e) =>
            {
                border.Background = Brushes.Transparent;
                if (e.Data.GetData(typeof(string)) is not string dragged) return;
                var order = _compareGroups.Select(x => x.Label).ToList();
                int from = order.FindIndex(x => string.Equals(x, dragged, StringComparison.CurrentCultureIgnoreCase));
                int to = order.FindIndex(x => string.Equals(x, group.Label, StringComparison.CurrentCultureIgnoreCase));
                if (from < 0 || to < 0 || from == to) return;
                order.RemoveAt(from);
                order.Insert(to, dragged);
                _compareOrder.Clear();
                _compareOrder.AddRange(order);
                RenderBenchmarkCompare();
            };
            return border;
        }

        /// <summary>Üstte FPS, altta seçilen ölçü (varsayılan GPU sıcaklığı); iki ayrı ölçekte, alt alta.</summary>
        private void RenderBenchmarkCharts()
        {
            _fpsChart ??= new BenchmarkChart(this, cvsBenchmarkFps, cvsBenchmarkFpsHover);
            _metricChart ??= new BenchmarkChart(this, cvsBenchmarkChart, cvsBenchmarkHover);

            if (cbBenchmarkChartMetric.Items.Count == 0)
            {
                foreach (var m in BenchmarkCompare.ChartMetrics.Where(m => m.Key != "Fps"))
                    cbBenchmarkChartMetric.Items.Add(new ComboBoxItem { Content = Loc.Get("Chart" + m.Key), Tag = m });
                cbBenchmarkChartMetric.SelectedIndex = 0;   // GPU sıcaklığı
            }

            // Lejant (2+ seri): renk işareti + etiket metin renginde
            spBenchmarkLegend.Children.Clear();
            foreach (var g in _compareGroups)
            {
                var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 0) };
                item.Children.Add(Swatch(GroupColor(g)));
                item.Children.Add(new TextBlock { Text = g.Label, Foreground = (Brush)FindResource("TxtSecond"), FontSize = 12.5 });
                spBenchmarkLegend.Children.Add(item);
            }

            int warmup = _context.Config.BenchmarkWarmupSeconds;
            List<(string, List<(double, double)>, string)> Series(ChartMetric m)
                => _compareGroups.Select(g => (g.Label, BenchmarkCompare.Series(g, m, warmup), GroupColor(g))).ToList();

            var fps = BenchmarkCompare.ChartMetrics.Single(m => m.Key == "Fps");
            _fpsChart.Render(Series(fps), fps.Unit);
            if (cbBenchmarkChartMetric.SelectedItem is ComboBoxItem { Tag: ChartMetric metric })
                _metricChart.Render(Series(metric), metric.Unit);
        }

        private void CbBenchmarkChartMetric_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_compareGroups.Count >= 2) RenderBenchmarkCharts();
        }

        /// <summary>
        /// Yalnızca yatay kaydıran tablo ScrollViewer'ı tekerleği yutmasın; olay sayfanın dikey kaydırıcısına gitsin.
        /// </summary>
        private void HorizontalOnlyScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || sender is not UIElement element) return;
            e.Handled = true;
            if (VisualTreeHelper.GetParent(element) is UIElement parent)
                parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                {
                    RoutedEvent = UIElement.MouseWheelEvent,
                    Source = element
                });
        }

        /// <summary>Karşılaştırma tablosu + saniyelik veriler; bölge ayarına göre ayırıcı (Excel'de doğrudan açılır).</summary>
        private async void BtnBenchmarkExport_Click(object sender, RoutedEventArgs e)
        {
            if (_compareGroups.Count < 2 || _compareBaseline == null) return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CSV (*.csv)|*.csv",
                FileName = $"benchmark-{DateTime.Now:yyyyMMdd-HHmm}.csv"
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                var culture = System.Globalization.CultureInfo.CurrentCulture;
                var utf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
                string summary = BenchmarkCompare.SummaryCsv(_compareGroups, _compareBaseline, _context.Config.BenchmarkEfficiency,
                                                             key => key == "Metric" ? Loc.Get("CmpMetric") : MetricName(key), culture);
                System.IO.File.WriteAllText(dialog.FileName, summary, utf8);

                string samplesPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(dialog.FileName) ?? "",
                    System.IO.Path.GetFileNameWithoutExtension(dialog.FileName) + Loc.Get("CsvSamplesSuffix") + ".csv");
                System.IO.File.WriteAllText(samplesPath, BenchmarkCompare.SamplesCsv(_compareGroups, culture), utf8);

                lblBenchmarkExport.Text = Loc.Get("BenchmarkExported");
                await Task.Delay(2000);
                lblBenchmarkExport.Text = Loc.Get("BenchmarkExport");
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Warden", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private UIElement BuildBenchmarkRow(BenchmarkRun run, BenchmarkSummary sum, EfficiencyBasis basis, bool first)
        {
            var secondary = (Brush)FindResource("TxtSecond");
            var panel = new StackPanel();
            bool hasLaps = run.Segments is { Count: > 0 };

            // Etiket: yerinde düzenlenir (Enter veya odak kaybı kaydeder)
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            var label = EditableLabel(run.Label, 13, text => _context.Benchmarks.Rename(run, text));
            header.Children.Add(label);

            string meta = string.Join(" · ", new[]
            {
                run.Game, run.StartUtc.ToLocalTime().ToString("g"), Loc.Duration(TimeSpan.FromSeconds(run.DurationSeconds)),
                hasLaps ? Loc.Format("BenchmarkLapCount", run.Segments!.Count) : ""
            }.Where(x => !string.IsNullOrEmpty(x)));
            header.Children.Add(new TextBlock { Text = "  " + meta, Foreground = secondary, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(header);

            if (!hasLaps)
            {
                AddSummaryLines(panel, sum, basis);
            }
            else
            {
                // Her tur ayrı karşılaştırma birimi: kendi seçim kutusu, etiketi ve özeti
                int warmup = _context.Config.BenchmarkWarmupSeconds;
                for (int i = 0; i < run.Segments!.Count; i++)
                {
                    var seg = run.Segments[i];
                    var lap = BenchmarkLaps.Slice(run, seg, i + 1);
                    var lapPanel = new StackPanel();
                    var lapHeader = new StackPanel { Orientation = Orientation.Horizontal };
                    lapHeader.Children.Add(new TextBlock { Text = $"{i + 1}. ", Foreground = secondary, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                    lapHeader.Children.Add(EditableLabel(seg.Label, 12.5, text =>
                    {
                        seg.Label = text;
                        seg.LabelEdited = true;
                        _context.Benchmarks.UpdateInfo(run);
                        Dispatcher.BeginInvoke(new Action(RenderBenchmarks));   // aynı etiketli turlar yeniden gruplansın
                    }));
                    lapHeader.Children.Add(new TextBlock
                    {
                        Text = $"  {FormatClock(seg.Start)}–{FormatClock(seg.End)} · {Loc.Duration(TimeSpan.FromSeconds(seg.Duration))}",
                        Foreground = secondary, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center
                    });
                    lapPanel.Children.Add(lapHeader);
                    AddSummaryLines(lapPanel, BenchmarkStats.Compute(lap, warmup), basis);

                    var lapGrid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
                    lapGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    lapGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    lapGrid.Children.Add(SelectBox(lap.Id));
                    Grid.SetColumn(lapPanel, 1);
                    lapGrid.Children.Add(lapPanel);
                    panel.Children.Add(lapGrid);
                }
            }

            // Turlara böl (otomatik) / Turları düzenle (zaman çizelgesi) / Sil
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            Button Action(string content, string tip, string style)
                => new() { Content = content, Style = (Style)FindResource(style), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(6, 0, 0, 0), Cursor = Cursors.Hand, ToolTip = tip };

            if (!hasLaps)
            {
                var split = Action(Loc.Get("BenchmarkSplit"), Loc.Get("BenchmarkSplitTip"), "FlatButton");
                split.Click += (s, e) => AutoSplitRun(run);
                actions.Children.Add(split);
            }
            var edit = Action(Loc.Get("BenchmarkEditLaps"), Loc.Get("BenchmarkEditLapsTip"), "FlatButton");
            edit.Click += (s, e) =>
            {
                var editor = new LapEditorWindow(Window.GetWindow(this)!, run, _context.Config.BenchmarkWarmupSeconds);
                if (editor.ShowDialog() != true) return;
                _context.Benchmarks.UpdateInfo(run);
                RenderBenchmarks();
            };
            actions.Children.Add(edit);

            var delete = Action("🗑", Loc.Get("BenchmarkDelete"), "DangerButton");
            delete.Click += (s, e) =>
            {
                if (MessageBox.Show(Loc.Format("BenchmarkDeleteConfirm", run.Label), "Warden",
                                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                _context.Benchmarks.Delete(run.Id);
                RenderBenchmarks();
            };
            actions.Children.Add(delete);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (!hasLaps) grid.Children.Add(SelectBox(run.Id));   // turlu kayıtta seçim turlarda
            Grid.SetColumn(panel, 1);
            grid.Children.Add(panel);
            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);

            return new Border
            {
                BorderBrush = (Brush)FindResource("Border"),
                BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0),
                Padding = new Thickness(0, 12, 0, 12),
                Child = grid
            };
        }

        private static string FormatClock(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

        // "Nasıl test yapılır?": numaralı adımlar; başlığa tıklayınca açılır / kapanır
        private static readonly string[] HowToSteps = { "HowToScene", "HowToWarmup", "HowToStockTwice", "HowToMenu", "HowToAlternate", "HowToLength" };

        private void BtnBenchmarkHowTo_Click(object sender, RoutedEventArgs e)
        {
            bool open = pnlBenchmarkHowTo.Visibility != Visibility.Visible;
            pnlBenchmarkHowTo.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            UpdateHowTo();
        }

        private void UpdateHowTo()
        {
            bool open = pnlBenchmarkHowTo.Visibility == Visibility.Visible;
            lblBenchmarkHowTo.Text = (open ? "▾ " : "▸ ") + Loc.Get("HowToTitle");
            pnlBenchmarkHowTo.Children.Clear();
            for (int i = 0; i < HowToSteps.Length; i++)
            {
                var row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new TextBlock { Text = $"{i + 1}.", Foreground = (Brush)FindResource("Accent"), FontWeight = FontWeights.SemiBold });
                var text = new TextBlock { Text = Loc.Get(HowToSteps[i]), Foreground = (Brush)FindResource("TxtSecond"), TextWrapping = TextWrapping.Wrap, FontSize = 12 };
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                pnlBenchmarkHowTo.Children.Add(row);
            }
        }

        /// <summary>Yerinde düzenlenen etiket: Enter veya odak kaybı kaydeder; boş bırakılırsa eski hâline döner.</summary>
        private System.Windows.Controls.TextBox EditableLabel(string text, double size, Action<string> save)
        {
            var box = new System.Windows.Controls.TextBox
            {
                Text = text, FontWeight = FontWeights.SemiBold, FontSize = size,
                Foreground = (Brush)FindResource("TxtPrimary"), Background = Brushes.Transparent,
                BorderThickness = new Thickness(0), Padding = new Thickness(0), MinWidth = 60,
                ToolTip = Loc.Get("BenchmarkRenameTip")
            };
            string current = text;
            void Commit()
            {
                string value = box.Text.Trim();
                if (value.Length == 0) { box.Text = current; return; }
                if (value == current) return;
                current = value;
                save(value);
            }
            box.LostFocus += (s, e) => Commit();
            box.KeyDown += (s, e) => { if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); } };
            return box;
        }

        private System.Windows.Controls.CheckBox SelectBox(string id)
        {
            var box = new System.Windows.Controls.CheckBox
            {
                IsChecked = _benchmarkSelected.Contains(id),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 14, 0),
                ToolTip = Loc.Get("BenchmarkSelectTip")
            };
            box.Checked += (s, e) => { _benchmarkSelected.Add(id); RenderBenchmarkCompare(); };
            box.Unchecked += (s, e) => { _benchmarkSelected.Remove(id); RenderBenchmarkCompare(); };
            return box;
        }

        private void AddSummaryLines(StackPanel panel, BenchmarkSummary sum, EfficiencyBasis basis)
        {
            var secondary = (Brush)FindResource("TxtSecond");
            TextBlock Line(string text, Brush? brush = null, double size = 12) => new()
            {
                Text = text, Foreground = brush ?? secondary, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0)
            };

            if (sum.MeasuredSeconds <= 0)
            {
                panel.Children.Add(Line(Loc.Get("BenchmarkRunShort")));
                return;
            }
            string low = (sum.Low1Approximate ? "≈ " : "") + Num(sum.Low1Fps);
            panel.Children.Add(Line(Loc.Format("BenchmarkRunFps", Num(sum.AvgFps), low), (Brush)FindResource("TxtPrimary"), 13));
            panel.Children.Add(Line(Loc.Format("BenchmarkRunDevice", "GPU", Num(sum.AvgGpuClock), Num(sum.MinGpuClock), Num(sum.MaxGpuClock),
                                               Num(sum.AvgGpuTemp), Num(sum.P95GpuTemp), Num(sum.AvgGpuPower, "0.0"), Num(sum.AvgGpuLoad))));
            panel.Children.Add(Line(Loc.Format("BenchmarkRunDevice", "CPU", Num(sum.AvgCpuClock), Num(sum.MinCpuClock), Num(sum.MaxCpuClock),
                                               Num(sum.AvgCpuTemp), Num(sum.P95CpuTemp), Num(sum.AvgCpuPower, "0.0"), Num(sum.AvgCpuLoad))));
            panel.Children.Add(Line(Loc.Format("BenchmarkRunEfficiency", Num(sum.FpsPerWatt(basis), "0.00"), BasisName(basis)),
                                    (Brush)FindResource("Accent")));
        }

        /// <summary>"Turlara böl": GPU yükünün düştüğü yerlerden otomatik; her tura frekans/watt'tan etiket önerilir.</summary>
        private void AutoSplitRun(BenchmarkRun run)
        {
            int warmup = _context.Config.BenchmarkWarmupSeconds;
            var laps = BenchmarkLaps.AutoSplit(run);
            if (laps.Count < 2)
            {
                MessageBox.Show(Loc.Get("BenchmarkNoLapsFound"), "Warden", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            foreach (var lap in laps) lap.Label = LapLabels.Suggest(run, lap, warmup);
            run.Segments = laps;
            _context.Benchmarks.UpdateInfo(run);
            RenderBenchmarks();
        }

        internal override void ApplyLanguage()
        {
            lblBenchmarkHeader.Text         = Loc.Get("BenchmarkHeader");
            lblBenchmarkDesc.Text           = Loc.Get("BenchmarkDesc");
            lblBenchmarkLabel.Text          = Loc.Get("BenchmarkLabelCaption");
            lblBenchmarkRunsSection.Text    = Loc.Get("BenchmarkRunsSection");
            lblBenchmarkEfficiency.Text     = Loc.Get("BenchmarkEfficiency");
            lblBenchmarkCompareSection.Text = Loc.Get("BenchmarkCompareSection");
            lblBenchmarkExport.Text         = Loc.Get("BenchmarkExport");
            lblBenchmarkMetricChart.Text    = Loc.Get("BenchmarkMetricChart");
            UpdateHowTo();
        }
    }
}
