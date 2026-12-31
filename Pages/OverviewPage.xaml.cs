using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SensorType = LibreHardwareMonitor.Hardware.SensorType;
using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace Warden
{
    /// <summary>Panel: aktif oyun, sıcaklık göstergeleri, son 60 saniye ve sistem durumu.</summary>
    public partial class OverviewPage : PageBase
    {
        public OverviewPage() => InitializeComponent();

        internal override void OnShown()
        {
            RefreshOverviewStatus();
            if (_context.LastSnapshot != null) RenderOverview(_context.LastSnapshot);
        }

        private TelemetrySnapshot? _lastOverviewSnapshot;
        private bool? _afterburnerFound;
        private bool? _pawnIoInstalled;

        private static readonly Color OverviewGpuLineColor = (Color)ColorConverter.ConvertFromString("#38BDF8");

        /// <summary>Telemetriden bağımsız durumları (bağlantılar, alarm, kayıt, güncelleme) yeniler.</summary>
        private async void RefreshOverviewStatus()
        {
            RenderOverviewGame();
            RenderOverviewChips();

            // Kayıt defteri taraması UI thread'inde yapılmasın
            if (_afterburnerFound == null || _pawnIoInstalled == null)
            {
                var (ab, pawn) = await Task.Run(() => (_context.AfterburnerPath != null, HardwareMonitorService.IsPawnIoInstalled));
                _afterburnerFound = ab;
                _pawnIoInstalled = pawn;
                RenderOverviewChips();
            }
        }

        internal void RenderOverview(TelemetrySnapshot snapshot)
        {
            _lastOverviewSnapshot = snapshot;
            var all = snapshot.AllSensors;
            var game = _context.Config.ProfileOf(_context.ActiveGame);   // oyunun kendi sınırı varsa o geçerli

            // CPU
            var cpuTemp = snapshot.CpuTemperature;
            SetGauge(ringCpu, txtOvCpuTemp, cpuTemp, game?.CpuTempLimit ?? _context.Config.CpuTempLimit);
            txtOvCpuName.Text = all.FirstOrDefault(x => x.Category == "CPU")?.HardwareName ?? "–";
            txtOvCpuLoad.Text = Loc.Format("OvLoad", FormatSensor(all, "CPU", SensorType.Load));
            txtOvCpuClock.Text = Loc.Format("OvClock", FormatSensor(all, "CPU", SensorType.Clock));
            txtOvCpuPower.Text = Loc.Format("OvPower", FormatSensor(all, "CPU", SensorType.Power));

            // GPU
            var gpu = snapshot.PrimaryGpu;
            SetGauge(ringGpu, txtOvGpuTemp, gpu is { TemperatureCelsius: > 0 } ? gpu.TemperatureCelsius : null, game?.GpuTempLimit ?? _context.Config.GpuTempLimit);
            txtOvGpuName.Text = gpu?.Name ?? (snapshot.HardwareReady ? Loc.Get("GpuNotFound") : Loc.Get("GpuDetecting"));
            txtOvGpuLoad.Text = Loc.Format("OvLoad", gpu != null ? $"%{gpu.UsagePercentage}" : "–");
            txtOvGpuClock.Text = Loc.Format("OvClock", gpu != null ? $"{Math.Round(gpu.CoreClockMhz)} MHz" : "–");
            txtOvGpuPower.Text = Loc.Format("OvPower", FormatSensor(all, "GPU", SensorType.Power));

            // Mini göstergeler
            txtOvTileRam.Text = FormatSensor(all, "Memory", SensorType.Load);
            var hotSpot = all.FirstOrDefault(x => x.Category == "GPU" && x.SensorType == SensorType.Temperature &&
                                                  (x.RawName.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase) ||
                                                   x.RawName.Contains("Hotspot", StringComparison.OrdinalIgnoreCase)));
            txtOvTileHotSpot.Text = hotSpot?.FormattedValue ?? "–";
            var fan = all.Where(x => x.SensorType == SensorType.Fan).OrderByDescending(x => x.Value).FirstOrDefault();
            txtOvTileFan.Text = fan?.FormattedValue ?? "–";
            txtOvTileCpuPower.Text = FormatSensor(all, "CPU", SensorType.Power);

            DrawOverviewChart(snapshot);
            RenderOverviewGame();
        }

        private static string FormatSensor(List<TelemetrySensorItem> all, string category, SensorType type)
            => all.FirstOrDefault(x => x.Category == category && x.SensorType == type)?.FormattedValue ?? "–";

        /// <summary>Halka göstergesi: 0–100 °C ölçeği, sınıra ulaşınca kırmızı.</summary>
        private void SetGauge(System.Windows.Shapes.Ellipse ring, TextBlock label, float? temperature, int limit)
        {
            if (temperature is not float t || t <= 0)
            {
                ring.Visibility = Visibility.Hidden;
                label.Text = "–";
                return;
            }

            double fraction = Math.Clamp(t / 100.0, 0.01, 1.0);
            double thickness = ring.StrokeThickness;
            double diameter = Math.Max(1, (double.IsNaN(ring.ActualWidth) || ring.ActualWidth <= 0 ? 124 : ring.ActualWidth) - thickness);
            double circumferenceInThickness = Math.PI * diameter / thickness;   // StrokeDashArray kalınlık birimindedir
            ring.StrokeDashArray = new DoubleCollection { fraction * circumferenceInThickness, circumferenceInThickness * 2 };
            ring.Stroke = (Brush)FindResource(t >= limit ? "Red" : "Accent");
            ring.Visibility = Visibility.Visible;
            label.Text = $"{Math.Round(t)}°";
        }

        /// <summary>Aktif oyun kartı: tepsinin takip ettiği oyun oturumu + uygulanan preset.</summary>
        internal void RenderOverviewGame()
        {
            string? game = _context.ActiveGame;
            if (game != null)
            {
                string display = _context.Config.DiscoveredGameNames.TryGetValue(game, out var name) && !string.IsNullOrEmpty(name)
                    ? name : game;
                txtOvGameState.Text = Loc.Get("OvInGame");
                txtOvGameState.Foreground = (Brush)FindResource("Accent");
                dotOvGame.Fill = (Brush)FindResource("Accent");
                runOvGame.Text = display;
                runOvPreset.Text = string.IsNullOrEmpty(_host.LastPresetName) ? "" : "  ·  " + _host.LastPresetName;

                var elapsed = DateTime.Now - (_context.ActiveGameSince ?? DateTime.Now);
                txtOvSession.Text = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
                lblOvSession.Text = Loc.Get("OvSession");
            }
            else
            {
                txtOvGameState.Text = Loc.Get("OvDesktop");
                txtOvGameState.Foreground = (Brush)FindResource("TxtSecond");
                dotOvGame.Fill = (Brush)FindResource("TxtMuted");
                runOvGame.Text = Loc.Get("OvDesktopHint");
                runOvPreset.Text = "";
                txtOvSession.Text = "";
                lblOvSession.Text = "";
            }
        }

        internal void RenderOverviewChips()
        {
            void Chip(TextBlock value, string text, string brushKey)
            {
                value.Text = text;
                value.Foreground = brushKey.StartsWith('#') ? BrushFrom(brushKey) : (Brush)FindResource(brushKey);
            }
            const string Good = "#7EE787", Warn = "#FFD166";

            Chip(txtOvChipSonar, Loc.Get(_host.SonarConnected ? "OvConnected" : "OvDisconnected"), _host.SonarConnected ? Good : Warn);
            Chip(txtOvChipAfterburner,
                 _afterburnerFound == null ? "…" : Loc.Get(_afterburnerFound.Value ? "OvReady" : "OvMissing"),
                 _afterburnerFound == true ? Good : Warn);
            Chip(txtOvChipAlarm,
                 _context.Config.TempAlarmEnabled ? $"{_context.Config.CpuTempLimit}° / {_context.Config.GpuTempLimit}°" : Loc.Get("OvOff"),
                 "TxtPrimary");
            Chip(txtOvChipPawnIo,
                 _pawnIoInstalled == null ? "…" : Loc.Get(_pawnIoInstalled.Value ? "OvReady" : "OvMissing"),
                 _pawnIoInstalled == true ? Good : Warn);
            Chip(txtOvChipRecord, Loc.Get(_context.Recorder.IsRecording ? "OvRecording" : "OvIdle"),
                 _context.Recorder.IsRecording ? "Red" : "TxtPrimary");

            var update = _context.LastUpdateResult;
            if (update is { Status: UpdateCheckStatus.UpdateAvailable, Update: { } pending })
                Chip(txtOvChipUpdate, Loc.Format("OvUpdateAvailable", pending.Tag), "Accent");
            else
                Chip(txtOvChipUpdate, "v" + UpdateService.CurrentVersion.ToString(3), "TxtPrimary");
        }

        private void DrawOverviewChart(TelemetrySnapshot snapshot)
        {
            double width = cvsOverviewChart.ActualWidth, height = cvsOverviewChart.ActualHeight;
            if (width <= 20 || height <= 20) return;
            cvsOverviewChart.Children.Clear();

            for (int i = 1; i <= 3; i++)
            {
                double y = height * i / 4.0;
                cvsOverviewChart.Children.Add(new System.Windows.Shapes.Line
                {
                    X1 = 0, X2 = width, Y1 = y, Y2 = y,
                    Stroke = BrushFrom("#1E1E27"), StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 3, 4 }
                });
            }

            var all = snapshot.AllSensors;
            var cpu = all.FirstOrDefault(x => x.Category == "CPU" && x.SensorType == SensorType.Temperature);
            var gpu = all.FirstOrDefault(x => x.Category == "GPU" && x.SensorType == SensorType.Temperature &&
                                              x.RawName.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))
                      ?? all.FirstOrDefault(x => x.Category == "GPU" && x.SensorType == SensorType.Temperature);

            float max = 100f;
            foreach (var s in new[] { cpu, gpu })
                if (s != null && s.History.Count > 0) max = Math.Max(max, s.History.Max() + 5);

            void DrawLine(TelemetrySensorItem? sensor, Brush brush)
            {
                if (sensor == null || sensor.History.Count < 2) return;
                var points = new PointCollection(sensor.History.Count);
                double step = width / 59.0;
                int count = sensor.History.Count;
                for (int i = 0; i < count; i++)
                {
                    double x = width - (count - 1 - i) * step;
                    double y = height - sensor.History[i] / max * (height - 8) - 4;
                    points.Add(new Point(x, Math.Clamp(y, 2, height - 2)));
                }
                points.Freeze();
                cvsOverviewChart.Children.Add(new System.Windows.Shapes.Polyline
                {
                    Points = points, Stroke = brush, StrokeThickness = 2.2, StrokeLineJoin = PenLineJoin.Round
                });
            }

            DrawLine(gpu, new SolidColorBrush(OverviewGpuLineColor));
            DrawLine(cpu, (Brush)FindResource("Accent"));
        }

        private void CvsOverviewChart_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_lastOverviewSnapshot != null && _host.CurrentPage == "overview") DrawOverviewChart(_lastOverviewSnapshot);
        }

        private void BtnOvScan_Click(object sender, RoutedEventArgs e)
            => _host.ScanGames();   // Tarama sonucu kuralların yanında anlam kazanır: Sonar sayfasına geç ve orada tara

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
                btnOvRecord.Style = (Style)FindResource("AccentButton");
            }
        }

        private void BtnRecord_Click(object sender, RoutedEventArgs e) => _host.ToggleRecording();

        internal override void ApplyLanguage()
        {
            lblOverviewHeader.Text = Loc.Get("OvTitle");
            lblOverviewDesc.Text   = Loc.Get("OvDesc");
            lblOvScan.Text         = Loc.Get("OvScan");
            lblOvGraph.Text        = Loc.Get("OvGraph");
            lblOvTileRam.Text      = Loc.Get("OvTileRam");
            lblOvTileHotSpot.Text  = Loc.Get("OvTileHotSpot");
            lblOvTileFan.Text      = Loc.Get("OvTileFan");
            lblOvTileCpuPower.Text = Loc.Get("OvTileCpuPower");
            lblOvChipRecord.Text   = Loc.Get("OvChipRecord");
            lblOvChipUpdate.Text   = Loc.Get("OvChipUpdate");
        }
    }
}
