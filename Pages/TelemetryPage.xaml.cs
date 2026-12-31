using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;
using Button = System.Windows.Controls.Button;
using Point = System.Windows.Point;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace Warden
{
    /// <summary>Sensörler sayfası: favoriler, canlı grafik, kategoriler ve CSV kaydı.</summary>
    public partial class TelemetryPage : PageBase
    {
        public TelemetryPage() => InitializeComponent();

        private HardwareMonitorService Telemetry => _context.Telemetry;

        private TelemetrySnapshot? _lastTelemetrySnapshot;
        private readonly Dictionary<string, (TextBlock txtVal, Button btnStar, Button btnGraph)> _categoryRowControls = new();
        private readonly Dictionary<string, TextBlock> _favoriteValControls = new();
        private string _lastCategoryStructureKey = "";
        private string _lastFavoritesKey = "";

        internal override void LoadConfig()
            => chkAutoRecord.IsChecked = _context.Config.AutoRecordGameSessions;

        /// <summary>Sayfa görünür olunca: PawnIO uyarısı ve kayıt kartı güncel dursun.</summary>
        internal void RefreshPawnIoHint()
            => pnlPawnIoHint.Visibility = HardwareMonitorService.IsPawnIoInstalled ? Visibility.Collapsed : Visibility.Visible;

        internal void Render(TelemetrySnapshot snapshot)
        {
            _lastTelemetrySnapshot = snapshot;
            RenderFavorites(snapshot.Favorites);
            RenderGraph(snapshot.GraphSensors);
            RenderCategories(snapshot.Categories);
        }

        /// <summary>Dil değişince satırlar yeni adlarla baştan kurulsun.</summary>
        internal void InvalidateRows()
        {
            _lastCategoryStructureKey = "";
            _lastFavoritesKey = "";
        }

        private void LnkPawnIo_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            // Warden yönetici olarak çalışır; tarayıcıyı doğrudan başlatmak onu da yönetici yapar.
            // explorer.exe isteği mevcut (yükseltilmemiş) kabuğa devreder.
            try
            {
                using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{e.Uri.AbsoluteUri}\"",
                    UseShellExecute = false
                });
            }
            catch { }
            e.Handled = true;
        }

        private void RenderFavorites(List<TelemetrySensorItem> favorites)
        {
            if (favorites.Count == 0)
            {
                pnlFavoritesContainer.Visibility = Visibility.Collapsed;
                _lastFavoritesKey = "";
                _favoriteValControls.Clear();
                return;
            }

            pnlFavoritesContainer.Visibility = Visibility.Visible;

            string currentKey = string.Join(",", favorites.Select(f => f.Id));
            if (currentKey == _lastFavoritesKey && _favoriteValControls.Count == favorites.Count)
            {
                foreach (var item in favorites)
                {
                    if (_favoriteValControls.TryGetValue(item.Id, out var txt))
                    {
                        txt.Text = item.FormattedValue;
                    }
                }
                return;
            }

            _lastFavoritesKey = currentKey;
            _favoriteValControls.Clear();
            wpFavorites.Children.Clear();

            foreach (var item in favorites)
            {
                var card = new Border
                {
                    Background = BrushFrom("#14171E"),
                    BorderBrush = BrushFrom("#2A2F3A"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 10, 10),
                    MinWidth = 150
                };

                var sp = new StackPanel();

                var topGrid = new Grid();
                topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var badgeBorder = new Border
                {
                    Background = BrushFrom("#2A1C10"),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 1, 5, 1),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                var badgeText = new TextBlock
                {
                    Text = item.Category,
                    Foreground = (Brush)FindResource("Accent"),
                    FontSize = 12,
                    FontWeight = FontWeights.Bold
                };
                badgeBorder.Child = badgeText;
                Grid.SetColumn(badgeBorder, 0);
                topGrid.Children.Add(badgeBorder);

                var btnStar = new Button
                {
                    Content = "★",
                    Foreground = BrushFrom("#FFC857"),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    FontSize = 13,
                    ToolTip = Loc.Get("UnpinFromFavorites"),
                    Padding = new Thickness(0),
                    Tag = item.Id
                };
                btnStar.Click += (s, e) =>
                {
                    if (s is Button b && b.Tag is string id)
                    {
                        ToggleFavorite(id);
                    }
                };
                Grid.SetColumn(btnStar, 1);
                topGrid.Children.Add(btnStar);
                sp.Children.Add(topGrid);

                var txtName = new TextBlock
                {
                    Text = item.Name,
                    Foreground = (Brush)FindResource("TxtSecond"),
                    FontSize = 12,
                    Margin = new Thickness(0, 4, 0, 2),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                sp.Children.Add(txtName);

                var txtVal = new TextBlock
                {
                    Text = item.FormattedValue,
                    Foreground = (Brush)FindResource("TxtPrimary"),
                    FontSize = 16,
                    FontWeight = FontWeights.Bold
                };
                sp.Children.Add(txtVal);
                _favoriteValControls[item.Id] = txtVal;

                card.Child = sp;
                wpFavorites.Children.Add(card);
            }
        }

        // Grafik legend'ı ve çizgileri her saniye sıfırdan kurulmaz: sensör kümesi değişmedikçe mevcut
        // kontroller güncellenir. Eskiden ✕ butonu her tick'te yok edilip yeniden oluşturulduğu için
        // tıklama, yenilemeye denk gelince boşa gidiyordu.
        private readonly Dictionary<string, (TextBlock Text, System.Windows.Shapes.Rectangle Dot)> _legendControls = new();
        private readonly Dictionary<string, (System.Windows.Shapes.Polyline Line, System.Windows.Shapes.Ellipse Dot)> _chartShapes = new();
        private string _lastLegendKey = "";

        private void RenderGraph(List<TelemetrySensorItem> graphSensors)
        {
            if (graphSensors.Count == 0)
            {
                txtNoGraphHint.Visibility = Visibility.Visible;
                wpGraphLegend.Children.Clear();
                cvsChart.Children.Clear();
                _legendControls.Clear();
                _chartShapes.Clear();
                _lastLegendKey = "";
                return;
            }

            txtNoGraphHint.Visibility = Visibility.Collapsed;

            string key = string.Join(",", graphSensors.Select(s => s.Id));
            if (key != _lastLegendKey || _legendControls.Count != graphSensors.Count)
            {
                _lastLegendKey = key;
                RebuildLegend(graphSensors);
            }
            else
            {
                foreach (var s in graphSensors)
                {
                    if (!_legendControls.TryGetValue(s.Id, out var c)) continue;
                    c.Text.Text = $"{s.Name}: {s.FormattedValue}";
                    c.Dot.Fill = BrushFrom(s.GraphColor);
                }
            }

            DrawChartLines(graphSensors);
        }

        private void RebuildLegend(List<TelemetrySensorItem> graphSensors)
        {
            wpGraphLegend.Children.Clear();
            _legendControls.Clear();

            foreach (var s in graphSensors)
            {
                var badge = new Border
                {
                    Background = BrushFrom("#14171E"),
                    BorderBrush = BrushFrom("#2A2F3A"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(0, 0, 8, 4)
                };

                var sp = new StackPanel { Orientation = Orientation.Horizontal };

                var colorDot = new System.Windows.Shapes.Rectangle
                {
                    Width = 8,
                    Height = 8,
                    RadiusX = 2,
                    RadiusY = 2,
                    Margin = new Thickness(0, 0, 6, 0),
                    Fill = BrushFrom(s.GraphColor),
                    VerticalAlignment = VerticalAlignment.Center
                };
                sp.Children.Add(colorDot);

                var txt = new TextBlock
                {
                    Text = $"{s.Name}: {s.FormattedValue}",
                    Foreground = BrushFrom("#EEF0F4"),
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                sp.Children.Add(txt);

                var btnRemove = new Button
                {
                    Content = "✕",
                    Foreground = BrushFrom("#737A8A"),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Margin = new Thickness(6, 0, 0, 0),
                    Cursor = Cursors.Hand,
                    FontSize = 12,
                    Tag = s.Id,
                    VerticalAlignment = VerticalAlignment.Center
                };
                btnRemove.Click += (sender, e) =>
                {
                    if (sender is Button b && b.Tag is string id)
                    {
                        ToggleGraph(id);
                    }
                };
                sp.Children.Add(btnRemove);

                badge.Child = sp;
                wpGraphLegend.Children.Add(badge);
                _legendControls[s.Id] = (txt, colorDot);
            }
        }

        private void DrawChartLines(List<TelemetrySensorItem> graphSensors)
        {
            double width = cvsChart.ActualWidth;
            double height = cvsChart.ActualHeight;
            if (width <= 20 || height <= 20) return;

            // Grafikten çıkarılan sensörlerin şekillerini kaldır
            var activeIds = new HashSet<string>(graphSensors.Select(s => s.Id));
            foreach (var staleId in _chartShapes.Keys.Where(id => !activeIds.Contains(id)).ToList())
            {
                cvsChart.Children.Remove(_chartShapes[staleId].Line);
                cvsChart.Children.Remove(_chartShapes[staleId].Dot);
                _chartShapes.Remove(staleId);
            }

            // Her birim (°C, MHz, W, % ...) kendi ölçeğinde çizilir. Eskiden tek ortak eksen vardı:
            // grafiğe 4500 MHz eklenince 60 °C'lik sıcaklık çizgisi tabana yapışıyordu.
            var unitRange = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var s in graphSensors)
            {
                // Yüzde ve sıcaklık için en az 0-100 aralığı: küçük dalgalanmalar abartılı görünmesin
                float max = s.Unit is "%" or "°C" ? 100f : 1f;
                foreach (var v in s.History)
                {
                    if (v > max) max = v;
                }
                unitRange[s.Unit] = unitRange.TryGetValue(s.Unit, out float existing) ? Math.Max(existing, max) : max;
            }
            foreach (var unit in unitRange.Keys.ToList())
            {
                float max = unitRange[unit] * 1.1f;
                float step = max > 1000 ? 100f : max > 100 ? 10f : 1f;
                unitRange[unit] = Math.Max(1f, (float)Math.Ceiling(max / step) * step);
            }

            const float minVal = 0f;
            double stepX = width / 59.0;

            foreach (var s in graphSensors)
            {
                if (!_chartShapes.TryGetValue(s.Id, out var shapes))
                {
                    shapes = (
                        new System.Windows.Shapes.Polyline { StrokeThickness = 2.0, StrokeLineJoin = PenLineJoin.Round },
                        new System.Windows.Shapes.Ellipse { Width = 6, Height = 6 });
                    cvsChart.Children.Add(shapes.Line);
                    cvsChart.Children.Add(shapes.Dot);
                    _chartShapes[s.Id] = shapes;
                }

                int count = s.History.Count;
                if (count < 2)
                {
                    shapes.Line.Visibility = Visibility.Collapsed;
                    shapes.Dot.Visibility = Visibility.Collapsed;
                    continue;
                }

                float range = unitRange[s.Unit] - minVal;
                var strokeBrush = BrushFrom(s.GraphColor);
                var points = new PointCollection(count);
                Point lastPoint = new Point();
                for (int i = 0; i < count; i++)
                {
                    float val = s.History[i];
                    double x = width - (count - 1 - i) * stepX;
                    double y = height - ((val - minVal) / range) * (height - 16) - 8;
                    if (y < 4) y = 4;
                    if (y > height - 4) y = height - 4;

                    lastPoint = new Point(x, y);
                    points.Add(lastPoint);
                }
                points.Freeze();

                shapes.Line.Points = points;
                shapes.Line.Stroke = strokeBrush;
                shapes.Line.Visibility = Visibility.Visible;

                shapes.Dot.Fill = strokeBrush;
                shapes.Dot.Visibility = Visibility.Visible;
                Canvas.SetLeft(shapes.Dot, lastPoint.X - 3);
                Canvas.SetTop(shapes.Dot, lastPoint.Y - 3);
            }
        }

        private void RenderCategories(Dictionary<string, List<TelemetrySensorItem>> categories)
        {
            string currentKey = string.Join(";", categories.Select(kv => kv.Key + ":" + string.Join(",", kv.Value.Select(i => i.Id))));
            if (currentKey == _lastCategoryStructureKey && _categoryRowControls.Count > 0)
            {
                foreach (var kv in categories)
                {
                    foreach (var item in kv.Value)
                    {
                        if (_categoryRowControls.TryGetValue(item.Id, out var row))
                        {
                            row.txtVal.Text = item.FormattedValue;
                            row.btnStar.Content = item.IsFavorite ? "★" : "☆";
                            row.btnStar.Foreground = BrushFrom(item.IsFavorite ? "#FFC857" : "#596070");
                            row.btnStar.ToolTip = item.IsFavorite ? Loc.Get("UnpinFromFavorites") : Loc.Get("PinToFavorites");
                            row.btnGraph.Foreground = BrushFrom(item.IsOnGraph ? item.GraphColor : "#596070");
                            row.btnGraph.ToolTip = item.IsOnGraph ? Loc.Get("RemoveFromGraph") : Loc.Get("PlotOnGraph");
                        }
                    }
                }
                return;
            }

            _lastCategoryStructureKey = currentKey;
            _categoryRowControls.Clear();
            pnlCategoriesContainer.Children.Clear();

            string[] catOrder = { "CPU", "GPU", "Fans", "Motherboard", "Memory" };
            foreach (var catKey in catOrder)
            {
                if (!categories.TryGetValue(catKey, out var items) || items.Count == 0)
                    continue;

                string catTitle = catKey switch
                {
                    "CPU" => $"💻 {Loc.Get("CategoryCpu")} — {items.FirstOrDefault()?.HardwareName ?? ""}",
                    "GPU" => $"🎮 {Loc.Get("CategoryGpu")} — {items.FirstOrDefault()?.HardwareName ?? ""}",
                    "Fans" => $"🌀 {Loc.Get("CategoryFans")}",
                    "Motherboard" => $"⚡ {Loc.Get("CategoryMotherboard")}",
                    "Memory" => $"💾 {Loc.Get("CategoryMemory")}",
                    _ => catKey
                };

                var card = new Border
                {
                    Background = (Brush)FindResource("BgCard"),
                    BorderBrush = (Brush)FindResource("BorderLight"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(16, 12, 16, 12),
                    Margin = new Thickness(0, 0, 0, 14)
                };

                var sp = new StackPanel();

                // Category Header
                var headerText = new TextBlock
                {
                    Text = catTitle,
                    Foreground = (Brush)FindResource("TxtPrimary"),
                    FontWeight = FontWeights.Bold,
                    FontSize = 13,
                    Margin = new Thickness(0, 0, 0, 10)
                };
                sp.Children.Add(headerText);

                // Sensor Rows
                foreach (var item in items)
                {
                    var rowGrid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    // Sensor Name
                    var txtName = new TextBlock
                    {
                        Text = item.Name,
                        Foreground = (Brush)FindResource("TxtSecond"),
                        FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(txtName, 0);
                    rowGrid.Children.Add(txtName);

                    // Formatted Value
                    var txtVal = new TextBlock
                    {
                        Text = item.FormattedValue,
                        Foreground = (Brush)FindResource("TxtPrimary"),
                        FontWeight = FontWeights.SemiBold,
                        FontSize = 13,
                        Margin = new Thickness(12, 0, 16, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(txtVal, 1);
                    rowGrid.Children.Add(txtVal);

                    // Actions Panel (Star + Graph)
                    var actionsSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

                    // Star Button
                    var btnStar = new Button
                    {
                        Content = item.IsFavorite ? "★" : "☆",
                        Foreground = item.IsFavorite 
                            ? BrushFrom("#FFC857") 
                            : BrushFrom("#596070"),
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Cursor = Cursors.Hand,
                        FontSize = 14,
                        Margin = new Thickness(0, 0, 8, 0),
                        ToolTip = item.IsFavorite ? Loc.Get("UnpinFromFavorites") : Loc.Get("PinToFavorites"),
                        Tag = item.Id
                    };
                    btnStar.Click += (s, e) =>
                    {
                        if (s is Button b && b.Tag is string id)
                        {
                            ToggleFavorite(id);
                        }
                    };
                    actionsSp.Children.Add(btnStar);

                    // Graph Button
                    var btnGraph = new Button
                    {
                        Content = "📈",
                        Foreground = item.IsOnGraph
                            ? BrushFrom(item.GraphColor)
                            : BrushFrom("#596070"),
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Cursor = Cursors.Hand,
                        FontSize = 13,
                        ToolTip = item.IsOnGraph ? Loc.Get("RemoveFromGraph") : Loc.Get("PlotOnGraph"),
                        Tag = item.Id
                    };
                    btnGraph.Click += (s, e) =>
                    {
                        if (s is Button b && b.Tag is string id)
                        {
                            ToggleGraph(id);
                        }
                    };
                    actionsSp.Children.Add(btnGraph);

                    Grid.SetColumn(actionsSp, 2);
                    rowGrid.Children.Add(actionsSp);

                    sp.Children.Add(rowGrid);
                }

                card.Child = sp;
                pnlCategoriesContainer.Children.Add(card);
            }
        }

        private void ToggleFavorite(string sensorId)
        {
            Telemetry.ToggleFavorite(sensorId);

            _context.Config.TelemetryFavorites = Telemetry.GetFavoriteIds();
            _context.SaveConfig();
        }

        private void ToggleGraph(string sensorId)
        {
            Telemetry.ToggleGraph(sensorId);

            _context.Config.TelemetryGraphSensors = Telemetry.GetGraphSensorIds();
            _context.SaveConfig();
        }

        private void CvsChart_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            DrawChartGrid();
            if (_lastTelemetrySnapshot != null && _host.CurrentPage == "telemetry")
            {
                DrawChartLines(_lastTelemetrySnapshot.GraphSensors);
            }
        }

        private void DrawChartGrid()
        {
            double width = cvsChartGrid.ActualWidth;
            double height = cvsChartGrid.ActualHeight;
            if (width <= 10 || height <= 10) return;

            cvsChartGrid.Children.Clear();

            for (int i = 1; i <= 3; i++)
            {
                double y = height * (i / 4.0);
                var line = new System.Windows.Shapes.Line
                {
                    X1 = 0,
                    Y1 = y,
                    X2 = width,
                    Y2 = y,
                    Stroke = BrushFrom("#1F232C"),
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 3, 3 }
                };
                cvsChartGrid.Children.Add(line);
            }
        }

        /// <summary>Kayıt kartını tepsideki kaydedicinin durumuna göre günceller.</summary>
        internal void UpdateRecordingState()
        {
            var rec = _context.Recorder;
            if (rec.IsRecording)
            {
                string kind = rec.IsAutomatic ? Loc.Get("RecordKindAuto") : Loc.Get("RecordKindManual");
                txtRecordingStatus.Text = Loc.Format("RecordActive", rec.Label ?? "", kind,
                                                     System.IO.Path.GetFileName(rec.CurrentFile ?? ""));
                dotRecording.Fill = (Brush)FindResource("Red");
                lblRecordBtn.Text = Loc.Get("RecordStop");
                btnRecord.Style = (Style)FindResource("DangerButton");
            }
            else
            {
                txtRecordingStatus.Text = Loc.Get("RecordIdle");
                dotRecording.Fill = (Brush)FindResource("TxtMuted");
                lblRecordBtn.Text = Loc.Get("RecordStart");
                btnRecord.Style = (Style)FindResource("AccentButton");
            }
        }

        private void BtnRecord_Click(object sender, RoutedEventArgs e) => _host.ToggleRecording();

        private void BtnOpenSessions_Click(object sender, RoutedEventArgs e) => _context.OpenSessionsFolder();

        private void ChkAutoRecord_Changed(object sender, RoutedEventArgs e)
        {
            if (!_host.IsLoaded || _host.IsPopulatingControls) return;
            _context.Config.AutoRecordGameSessions = chkAutoRecord.IsChecked == true;
            // Kapatılırsa süren otomatik kayıt da biter (elle başlatılana dokunulmaz)
            if (!_context.Config.AutoRecordGameSessions && _context.Recorder.IsRecording && _context.Recorder.IsAutomatic)
                _context.Recorder.Stop();
            _context.SaveConfig();
        }

        internal override void ApplyLanguage()
        {
            lblAutoRecord.Text      = Loc.Get("RecordAuto");
            lblOpenSessions.Text    = Loc.Get("RecordOpenFolder");
            lblTelemetryHeader.Text = Loc.Get("TelemetryHeader");
            lblTelemetryDesc.Text   = Loc.Get("TelemetryDesc");
            lblFavoritesTitle.Text  = Loc.Get("FavoritesTitle");
            lblLiveGraphTitle.Text  = Loc.Get("LiveGraphTitle");
            txtNoGraphHint.Text     = Loc.Get("NoGraphSensorsHint");
            lblGraphNow.Text        = Loc.Get("GraphNow");
            runPawnIoHint.Text      = Loc.Get("PawnIoMissing") + " ";
        }
    }
}
