using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SensorType = LibreHardwareMonitor.Hardware.SensorType;
using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;

namespace Warden
{
    /// <summary>Panel: aktif oyun, CPU ve GPU göstergeleri, son 60 saniyenin sıcaklığı.</summary>
    public partial class OverviewPage : PageBase
    {
        public OverviewPage() => InitializeComponent();

        internal override void OnShown()
        {
            RenderOverviewGame();
            if (_context.LastSnapshot != null) RenderOverview(_context.LastSnapshot);
        }

        private TelemetrySnapshot? _lastOverviewSnapshot;

        internal void RenderOverview(TelemetrySnapshot snapshot)
        {
            _lastOverviewSnapshot = snapshot;
            var all = snapshot.AllSensors;
            var game = _context.Config.ProfileOf(_context.ActiveGame);   // oyunun kendi sınırı varsa o geçerli

            int cpuLimit = game?.CpuTempLimit ?? _context.Config.CpuTempLimit, gpuLimit = game?.GpuTempLimit ?? _context.Config.GpuTempLimit;

            gaugeCpu.Set(snapshot.CpuTemperature, cpuLimit);
            txtOvCpuName.Text = all.FirstOrDefault(x => x.Category == "CPU")?.HardwareName ?? "–";
            txtOvCpuLoad.Text = FormatSensor(all, "CPU", SensorType.Load);
            txtOvCpuClock.Text = FormatSensor(all, "CPU", SensorType.Clock);
            txtOvCpuPower.Text = FormatSensor(all, "CPU", SensorType.Power);
            txtOvCpuLimit.Text = $"{cpuLimit} °C";

            var gpu = snapshot.PrimaryGpu;
            gaugeGpu.Set(gpu?.TemperatureCelsius, gpuLimit);
            txtOvGpuName.Text = gpu?.Name ?? (snapshot.HardwareReady ? Loc.Get("GpuNotFound") : Loc.Get("GpuDetecting"));
            txtOvGpuLoad.Text = gpu != null ? $"{gpu.UsagePercentage} %" : "–";
            txtOvGpuClock.Text = gpu != null ? $"{Math.Round(gpu.CoreClockMhz)} MHz" : "–";
            txtOvGpuPower.Text = FormatSensor(all, "GPU", SensorType.Power);
            txtOvGpuLimit.Text = $"{gpuLimit} °C";

            // Kısa değerler
            txtOvTileRam.Text = FormatSensor(all, "Memory", SensorType.Load);
            var hotSpot = all.FirstOrDefault(x => x.Category == "GPU" && x.SensorType == SensorType.Temperature &&
                                                  (x.RawName.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase) ||
                                                   x.RawName.Contains("Hotspot", StringComparison.OrdinalIgnoreCase)));
            txtOvTileHotSpot.Text = hotSpot?.FormattedValue ?? "–";
            var fan = all.Where(x => x.SensorType == SensorType.Fan).OrderByDescending(x => x.Value).FirstOrDefault();
            txtOvTileFan.Text = fan?.FormattedValue ?? "–";
            tileOvPing.Visibility = _context.Config.ModuleNetwork ? Visibility.Visible : Visibility.Collapsed;
            if (_context.Config.ModuleNetwork)
                txtOvTilePing.Text = _context.Network.History.LastOrDefault(x => x.Internet != null)?.Internet is PingResult ping
                    ? ping.Ms is double ms ? $"{ms:0} ms" : Loc.Get("NetNoReply")
                    : "–";

            DrawOverviewChart(snapshot);
            RenderOverviewGame();
        }

        private static string FormatSensor(List<TelemetrySensorItem> all, string category, SensorType type)
            => all.FirstOrDefault(x => x.Category == category && x.SensorType == type)?.FormattedValue ?? "–";

        /// <summary>Üst alan: tepsinin takip ettiği oyun oturumu, uygulanan Sonar ve GPU profili.</summary>
        internal void RenderOverviewGame()
        {
            string? game = _context.ActiveGame;
            bool playing = game != null;
            var stateBrush = (Brush)FindResource(playing ? "Accent" : "TxtSecond");
            txtOvGameState.Text = Loc.Get(playing ? "OvInGame" : "OvDesktop");
            txtOvGameState.Foreground = stateBrush;
            dotOvGame.Fill = stateBrush;
            heroOv.Background = playing ? HeroBrush : (Brush)FindResource("BgCard");
            heroOv.BorderBrush = (Brush)FindResource(playing ? "BorderGlow" : "Border");
            heroOv.MinHeight = playing ? 150 : 0;
            pnlOvSession.Visibility = playing ? Visibility.Visible : Visibility.Collapsed;
            txtOvGame.Visibility = playing ? Visibility.Visible : Visibility.Collapsed;

            if (!playing)
            {
                txtOvGameInfo.Text = Loc.Get("OvDesktopHint");
                return;
            }

            var cfg = _context.Config;
            txtOvGame.Text = cfg.DiscoveredGameNames.TryGetValue(game!, out var name) && !string.IsNullOrEmpty(name) ? name : game;
            var info = new List<string>();
            if (cfg.ModuleSonar && !string.IsNullOrEmpty(_host.LastPresetName)) info.Add(Loc.Format("OvSonarProfile", _host.LastPresetName));
            if (cfg.ModuleGpuProfile && cfg.ProfileOf(game)?.GpuProfile is int gpuProfile) info.Add(Loc.Format("OvGpuProfile", gpuProfile));
            txtOvGameInfo.Text = string.Join("   ", info);

            var elapsed = DateTime.Now - (_context.ActiveGameSince ?? DateTime.Now);
            txtOvSession.Text = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
            lblOvSession.Text = Loc.Get("OvSession");
        }

        // Oyundayken üst alanın soldan sağa sönen turuncusu
        private static readonly Brush HeroBrush = CreateHeroBrush();
        private static Brush CreateHeroBrush()
        {
            var brush = new LinearGradientBrush(Color.FromRgb(0x33, 0x1A, 0x0B), Color.FromRgb(0x0E, 0x10, 0x15), new Point(0, 0), new Point(0.8, 0.3));
            brush.Freeze();
            return brush;
        }

        private void DrawOverviewChart(TelemetrySnapshot snapshot)
        {
            double width = cvsOverviewChart.ActualWidth, height = cvsOverviewChart.ActualHeight;
            if (width <= 20 || height <= 20) return;
            cvsOverviewChart.Children.Clear();

            // Boştaki bilgisayar da 100 °C de sığsın; aradaki fark okunur kalsın
            const double Min = 25, Max = 105, LabelWidth = 34;
            double Y(double t) => height - (Math.Clamp(t, Min, Max) - Min) / (Max - Min) * height;
            foreach (int t in new[] { 40, 60, 80, 100 })
            {
                cvsOverviewChart.Children.Add(new System.Windows.Shapes.Line
                {
                    X1 = LabelWidth, X2 = width, Y1 = Y(t), Y2 = Y(t), Stroke = (Brush)FindResource("Border"), StrokeThickness = 1
                });
                var label = new TextBlock { Text = $"{t}°", FontSize = 11, Foreground = (Brush)FindResource("TxtMuted") };
                Canvas.SetTop(label, Y(t) - 8);
                cvsOverviewChart.Children.Add(label);
            }

            var all = snapshot.AllSensors;
            var cpu = all.FirstOrDefault(x => x.Category == "CPU" && x.SensorType == SensorType.Temperature);
            var gpu = all.FirstOrDefault(x => x.Category == "GPU" && x.SensorType == SensorType.Temperature &&
                                              x.RawName.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))
                      ?? all.FirstOrDefault(x => x.Category == "GPU" && x.SensorType == SensorType.Temperature);

            void DrawLine(TelemetrySensorItem? sensor, string brushKey)
            {
                if (sensor == null || sensor.History.Count < 2) return;
                int count = sensor.History.Count;
                double step = (width - LabelWidth) / 59.0;
                var points = new PointCollection(count);
                for (int i = 0; i < count; i++)
                    points.Add(new Point(Math.Max(LabelWidth, width - (count - 1 - i) * step), Y(sensor.History[i])));
                var area = new PointCollection(points) { new Point(width, height), new Point(points[0].X, height) };
                points.Freeze();
                area.Freeze();
                var brush = (Brush)FindResource(brushKey);
                cvsOverviewChart.Children.Add(new System.Windows.Shapes.Polygon { Points = area, Fill = brush, Opacity = 0.08 });
                cvsOverviewChart.Children.Add(new System.Windows.Shapes.Polyline
                {
                    Points = points, Stroke = brush, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round
                });
            }

            DrawLine(gpu, "GpuBlue");
            DrawLine(cpu, "Accent");
        }

        private void CvsOverviewChart_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_lastOverviewSnapshot != null && _host.CurrentPage == "overview") DrawOverviewChart(_lastOverviewSnapshot);
        }

        private void BtnOvScan_Click(object sender, RoutedEventArgs e)
            => _host.ScanGames();   // Tarama sonucu kuralların yanında anlam kazanır: Oyunlar sayfasına geç ve orada tara

        /// <summary>Kayıt düğmesini tepsideki kaydedicinin durumuna göre günceller.</summary>
        internal void UpdateRecordingState()
        {
            if (_context.Recorder.IsRecording)
            {
                lblOvRecord.Text = Loc.Get("OvRecordStop");
                btnOvRecord.Style = (Style)FindResource("DangerButton");
            }
            else
            {
                lblOvRecord.Text = Loc.Get("OvRecordStart");
                btnOvRecord.Style = (Style)FindResource("FlatButton");
            }
        }

        private void BtnRecord_Click(object sender, RoutedEventArgs e) => _host.ToggleRecording();

        internal override void ApplyLanguage()
        {
            lblOvScan.Text        = Loc.Get("OvScan");
            lblOvGraph.Text       = Loc.Get("OvGraph");
            lblOvGraphCpu.Text    = Loc.Get("OvCpuTemp");
            lblOvGraphGpu.Text    = Loc.Get("OvGpuTemp");
            lblOvCpuLoad.Text     = lblOvGpuLoad.Text  = Loc.Get("OvLoad");
            lblOvCpuClock.Text    = lblOvGpuClock.Text = Loc.Get("OvClock");
            lblOvCpuPower.Text    = lblOvGpuPower.Text = Loc.Get("OvPower");
            lblOvCpuLimit.Text    = lblOvGpuLimit.Text = Loc.Get("OvLimit");
            lblOvTileRam.Text     = Loc.Get("OvTileRam");
            lblOvTileHotSpot.Text = Loc.Get("OvTileHotSpot");
            lblOvTileFan.Text     = Loc.Get("OvTileFan");
            lblOvTilePing.Text    = Loc.Get("OvPing");
            RenderOverviewGame();
        }
    }
}
