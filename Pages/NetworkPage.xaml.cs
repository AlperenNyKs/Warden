using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;

namespace Warden
{
    /// <summary>Ağ sayfası: hız, ping, uygulama başına kullanım ve ani yükselmeler.</summary>
    public partial class NetworkPage : PageBase
    {
        public NetworkPage() => InitializeComponent();

        internal override void OnShown() => RenderNetwork();

        private const int NetworkMaxApps = 20;
        private static readonly string NetDownColor = "#38BDF8";
        private IReadOnlyList<NetworkSample> _netHistory = Array.Empty<NetworkSample>();
        private double? _netHoverX;

        internal void RenderNetwork()
        {
            var net = _context.Network;
            _netHistory = net.History;
            var last = _netHistory.Count > 0 ? _netHistory[^1] : null;

            string? warning = net.Error != null ? Loc.Format("NetError", net.Error)
                            : net.EventsLost > 0 ? Loc.Format("NetEventsLost", net.EventsLost) : null;
            txtNetWarning.Text = warning ?? "";
            txtNetWarning.Visibility = warning != null ? Visibility.Visible : Visibility.Collapsed;

            txtNetDown.Text = last != null ? FormatMbps(last.DownPerSec) : "–";
            txtNetUp.Text = last != null ? FormatMbps(last.UpPerSec) : "–";
            txtNetDownSub.Text = last != null ? FormatRate(last.DownPerSec) : "";
            txtNetUpSub.Text = last != null ? FormatRate(last.UpPerSec) : "";

            // O saniye ping ölçümü bitmemişse son bilinen gösterilir
            var recent = _netHistory.Skip(Math.Max(0, _netHistory.Count - 60)).ToList();
            ShowPing(txtNetPing, txtNetPingSub, recent.Where(s => s.Internet != null).Select(s => s.Internet!.Value).ToList());
            ShowPing(txtNetGateway, txtNetGatewaySub, recent.Where(s => s.Gateway != null).Select(s => s.Gateway!.Value).ToList());

            DrawNetworkCharts();
            RenderNetworkApps(net.Apps);
            RenderNetworkIncidents(net.Incidents);
        }

        private void ShowPing(TextBlock value, TextBlock sub, List<PingResult> pings)
        {
            if (pings.Count == 0) { value.Text = "–"; sub.Text = ""; return; }
            value.Text = pings[^1].Ms is double ms ? $"{ms:0} ms" : Loc.Get("NetNoReply");
            value.Foreground = (Brush)FindResource(pings[^1].Lost ? "AccentRed" : "TxtPrimary");
            var ok = pings.Where(p => !p.Lost).Select(p => p.Ms!.Value).ToList();
            sub.Text = Loc.Format("NetPingSub", ok.Count > 0 ? $"{ok.Average():0} ms" : "–",
                                  Math.Round(100.0 * (pings.Count - ok.Count) / pings.Count));
        }

        private void RenderNetworkApps(IReadOnlyList<NetworkAppUsage> apps)
        {
            double[] cols = { 150, 90, 90, 90 };
            spNetApps.Children.Clear();
            spNetApps.Children.Add(BuildTableRow(new[]
            {
                Loc.Get("NetColApp"), Loc.Get("NetColProcess"), "↓ " + Loc.Get("NetDownload"), "↑ " + Loc.Get("NetUpload"), Loc.Get("NetColTotal")
            }, cols, header: true, first: true));
            foreach (var a in apps.Take(NetworkMaxApps))
            {
                var row = (Border)BuildTableRow(new[]
                {
                    a.Name, a.Kind == NetworkAppKind.Service ? Loc.Format("NetService", a.Exe) : a.Exe,
                    FormatRate(a.DownPerSec), FormatRate(a.UpPerSec), FormatDataSize(a.TotalDown + a.TotalUp)
                }, cols, header: false, first: false);
                var cells = ((Grid)row.Child).Children;
                if (a.DownPerSec > 0) ((TextBlock)cells[2]).Foreground = BrushFrom(NetDownColor);
                if (a.UpPerSec > 0) ((TextBlock)cells[3]).Foreground = (Brush)FindResource("Accent");
                spNetApps.Children.Add(row);
            }
        }

        private void RenderNetworkIncidents(IReadOnlyList<PingIncident> incidents)
        {
            spNetIncidents.Children.Clear();
            void Add(string text, string brush, double size, Thickness margin) => spNetIncidents.Children.Add(new TextBlock
            {
                Text = text, Foreground = (Brush)FindResource(brush), FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = margin
            });
            if (incidents.Count == 0) Add(Loc.Get("NetNoIncidents"), "TxtSecond", 12, new Thickness(0));

            foreach (var i in incidents)
            {
                string head = Loc.Format("NetIncident", i.StartUtc.ToLocalTime().ToString("T"),
                                         Math.Max(1, Math.Round((i.EndUtc - i.StartUtc).TotalSeconds + 1)),
                                         Math.Round(i.BaselineMs), i.PeakMs > 0 ? $"{i.PeakMs:0} ms" : Loc.Get("NetNoReply"));
                if (i.Lost > 0) head += " · " + Loc.Format("NetIncidentLost", i.Lost, i.Samples);
                if (i.Ongoing) head += " · " + Loc.Get("NetIncidentOngoing");
                Add(head, i.Ongoing ? "AccentRed" : "TxtPrimary", 12, new Thickness(0, 6, 0, 0));

                // En çok kullananın onda birine bile ulaşmayanlar neden değildir
                double most = i.Top.Count > 0 ? i.Top[0].DownPerSec + i.Top[0].UpPerSec : 0;
                string apps = string.Join(", ", i.Top.Where(t => t.DownPerSec + t.UpPerSec >= most / 10).Select(t => $"{t.Name} (↓ {FormatRate(t.DownPerSec)} ↑ {FormatRate(t.UpPerSec)})"));
                Add(i.Cause switch
                {
                    PingCause.AppTraffic   => Loc.Format("NetCauseApp", apps),
                    PingCause.LocalNetwork => Loc.Get("NetCauseLocal"),
                    _                      => Loc.Get("NetCauseUpstream")
                }, "TxtSecond", 11.5, new Thickness(0, 2, 0, 6));
            }
        }

        private void DrawNetworkCharts()
        {
            double maxRate = Math.Max(125_000, _netHistory.Count > 0 ? _netHistory.Max(s => Math.Max(s.DownPerSec, s.UpPerSec)) : 0);
            double maxPing = Math.Max(50, _netHistory.Max(s => (double?)s.Internet?.Ms) ?? 0);
            lblNetSpeedChart.Text = Loc.Format("NetSpeedChart", FormatMbps(maxRate));
            lblNetPingChart.Text = Loc.Format("NetPingChart", $"{maxPing:0} ms");
            cvsNetSpeed.Children.Clear();
            cvsNetPing.Children.Clear();

            void Line(System.Windows.Controls.Canvas canvas, Func<NetworkSample, double?> value, double max, Brush brush)
            {
                double height = canvas.Height;
                var points = new PointCollection();
                for (int i = 0; i < _netHistory.Count; i++)
                    if (value(_netHistory[i]) is double v)
                        points.Add(new Point(NetworkX(i), height - v / max * (height - 6) - 3));
                points.Freeze();
                canvas.Children.Add(new System.Windows.Shapes.Polyline
                {
                    Points = points, Stroke = brush, StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round
                });
            }

            Line(cvsNetSpeed, s => s.DownPerSec, maxRate, BrushFrom(NetDownColor));
            Line(cvsNetSpeed, s => s.UpPerSec, maxRate, (Brush)FindResource("Accent"));
            // Cevapsız pingler kırmızı dikey çizgi
            for (int i = 0; i < _netHistory.Count; i++)
                if (_netHistory[i].Internet?.Lost == true) VerticalLine(cvsNetPing, NetworkX(i), (Brush)FindResource("AccentRed"));
            Line(cvsNetPing, s => s.Internet?.Ms, maxPing, (Brush)FindResource("TxtPrimary"));

            // Grafikte üzerine gelinen saniye: o an hattı kim kullanıyordu
            txtNetHover.Text = Loc.Get("NetHoverHint");
            if (_netHoverX is not double hover || _netHistory.Count == 0 || cvsNetSpeed.ActualWidth < 20) return;
            double step = cvsNetSpeed.ActualWidth / (NetworkMonitorService.HistorySeconds - 1);
            int index = _netHistory.Count - 1 - (int)Math.Round((cvsNetSpeed.ActualWidth - hover) / step);
            if (index < 0 || index >= _netHistory.Count) return;
            VerticalLine(cvsNetSpeed, NetworkX(index), (Brush)FindResource("TxtMuted"));
            VerticalLine(cvsNetPing, NetworkX(index), (Brush)FindResource("TxtMuted"));
            var at = _netHistory[index];
            string ping = at.Internet is PingResult p ? (p.Ms is double ms ? $"{ms:0} ms" : Loc.Get("NetNoReply")) : "–";
            txtNetHover.Text = $"{at.TimeUtc.ToLocalTime():T} · ping {ping} · ↓ {FormatRate(at.DownPerSec)} ↑ {FormatRate(at.UpPerSec)} · " +
                               string.Join(", ", at.Top.Take(3).Select(t => $"{t.Name} {FormatRate(t.DownPerSec + t.UpPerSec)}"));
        }

        private double NetworkX(int index)
            => cvsNetSpeed.ActualWidth - (_netHistory.Count - 1 - index) * cvsNetSpeed.ActualWidth / (NetworkMonitorService.HistorySeconds - 1);

        private static void VerticalLine(System.Windows.Controls.Canvas canvas, double x, Brush brush)
            => canvas.Children.Add(new System.Windows.Shapes.Line { X1 = x, X2 = x, Y1 = 0, Y2 = canvas.Height, Stroke = brush, StrokeThickness = 1 });

        private void PnlNetCharts_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            _netHoverX = e.GetPosition(cvsNetSpeed).X;
            DrawNetworkCharts();
        }

        private void PnlNetCharts_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            _netHoverX = null;
            DrawNetworkCharts();
        }

        private static string FormatMbps(double bytesPerSec)
        {
            double mbps = bytesPerSec * 8 / 1e6;
            return mbps >= 100 ? $"{mbps:0} Mbps" : mbps >= 10 ? $"{mbps:0.0} Mbps" : $"{mbps:0.00} Mbps";
        }

        private static string FormatRate(double bytesPerSec)
            => bytesPerSec < 1 ? "–" : FormatDataSize(bytesPerSec) + Loc.Get("NetPerSecond");

        private static string FormatDataSize(double bytes)
            => bytes >= 1e9 ? $"{bytes / 1e9:0.00} GB" : bytes >= 1e6 ? $"{bytes / 1e6:0.0} MB" : bytes >= 1000 ? $"{bytes / 1000:0} KB" : $"{bytes:0} B";

        internal override void ApplyLanguage()
        {
            lblNetHeader.Text           = Loc.Get("NetTitle");
            lblNetDesc.Text             = Loc.Get("NetDesc");
            lblNetDown.Text             = Loc.Get("NetDownload");
            lblNetUp.Text               = Loc.Get("NetUpload");
            lblNetPing.Text             = Loc.Get("NetPing");
            lblNetGateway.Text          = Loc.Get("NetGateway");
            lblNetAppsSection.Text      = Loc.Get("NetAppsSection");
            lblNetIncidentsSection.Text = Loc.Get("NetIncidentsSection");
        }
    }
}
