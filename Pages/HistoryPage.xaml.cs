using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;

namespace Warden
{
    /// <summary>Geçmiş sayfası: oyun süreleri, son oturumlar ve disk kullanımı.</summary>
    public partial class HistoryPage : PageBase
    {
        public HistoryPage() => InitializeComponent();

        internal override void OnShown() => RenderHistory();

        private const int HistoryRecentCount = 25;

        internal void RenderHistory()
        {
            var sessions = _context.History.Sessions;
            _ = RenderDiskUsageAsync(sessions);   // oturum olmasa da kurulu oyunlar gösterilir

            bool empty = sessions.Count == 0;
            pnlHistoryEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            pnlHistoryContent.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            if (empty) return;

            // Oyun başına: toplam süre, oturum, son oynama, sıcaklık (ortalama / en yüksek)
            double[] gameCols = { 90, 60, 100, 100, 100 };
            spHistoryGames.Children.Clear();
            spHistoryGames.Children.Add(BuildTableRow(new[]
            {
                Loc.Get("HistoryColGame"), Loc.Get("HistoryColTotal"), Loc.Get("HistoryColSessions"),
                Loc.Get("HistoryColLastPlayed"), Loc.Get("HistoryColCpu"), Loc.Get("HistoryColGpu")
            }, gameCols, header: true, first: true));
            foreach (var g in GameHistory.Aggregate(sessions))
            {
                spHistoryGames.Children.Add(BuildTableRow(new[]
                {
                    g.Name, Loc.Duration(g.TotalTime), g.Sessions.ToString(),
                    g.LastPlayedUtc.ToLocalTime().ToString("d"),
                    FormatTempPair(g.AvgCpuTemp, g.MaxCpuTemp), FormatTempPair(g.AvgGpuTemp, g.MaxGpuTemp)
                }, gameCols, header: false, first: false));
            }

            // Son oturumlar, en yeni önce
            double[] sessionCols = { 130, 80, 90, 90 };
            spHistorySessions.Children.Clear();
            spHistorySessions.Children.Add(BuildTableRow(new[]
            {
                Loc.Get("HistoryColGame"), Loc.Get("HistoryColDate"), Loc.Get("HistoryColDuration"),
                Loc.Get("HistoryColCpuMax"), Loc.Get("HistoryColGpuMax")
            }, sessionCols, header: true, first: true));
            foreach (var s in sessions.OrderByDescending(x => x.StartUtc).Take(HistoryRecentCount))
            {
                spHistorySessions.Children.Add(BuildTableRow(new[]
                {
                    s.DisplayName, s.StartUtc.ToLocalTime().ToString("g"), Loc.Duration(s.Duration),
                    FormatTemp(s.MaxCpuTemp), FormatTemp(s.MaxGpuTemp)
                }, sessionCols, header: false, first: false));
            }
        }

        private int _diskRenderId;

        /// <summary>
        /// Kurulu oyunlar: boyut, son oynama, sürücü. Steam boyutları hemen; diğerleri klasör sayılınca gelir.
        /// </summary>
        private async Task RenderDiskUsageAsync(IReadOnlyList<GameSession> sessions)
        {
            int renderId = ++_diskRenderId;
            var games = await _context.GetInstalledGamesAsync();
            if (renderId != _diskRenderId) return;

            var known = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            FillDiskUsage(games, sessions, known, sizesPending: games.Any(g => g.SizeBytes == null));

            var sizes = await _context.GetFolderSizesAsync(games);
            if (renderId != _diskRenderId) return;
            FillDiskUsage(games, sessions, sizes, sizesPending: false);
        }

        private void FillDiskUsage(IReadOnlyList<DiscoveredGame> games, IReadOnlyList<GameSession> sessions,
                                   IReadOnlyDictionary<string, long> folderSizes, bool sizesPending)
        {
            var now = DateTime.UtcNow;
            var rows = DiskUsage.Build(games, sessions, folderSizes, now);

            double[] cols = { 90, 150, 60 };
            spHistoryDisk.Children.Clear();
            spHistoryDisk.Children.Add(BuildTableRow(new[]
            {
                Loc.Get("HistoryColGame"), Loc.Get("HistoryColSize"), Loc.Get("HistoryColLastPlayed"), Loc.Get("HistoryColDrive")
            }, cols, header: true, first: true));

            foreach (var r in rows)
            {
                string size = r.SizeBytes is long b ? TrayApplicationContext.FormatBytes(b) : (sizesPending ? "…" : "–");
                string last = r.LastPlayedKind switch
                {
                    LastPlayedKind.Never => Loc.Get("NeverPlayed"),
                    LastPlayedKind.Unknown => Loc.Get("LastPlayedUnknown"),
                    _ => FormatDaysAgo(now - r.LastPlayedUtc!.Value)
                };
                var row = (Border)BuildTableRow(new[] { r.Name, size, last, r.Drive.TrimEnd('\\') }, cols, header: false, first: false);
                if (r.Unused && row.Child is Grid g && g.Children[2] is TextBlock lastText)
                    lastText.Foreground = (Brush)FindResource("Accent");   // uzun süredir oynanmıyor
                spHistoryDisk.Children.Add(row);
            }

            // Sürücülerin boş alanı; dolmak üzere olan kırmızı
            spHistoryDrives.Children.Clear();
            foreach (var d in DiskUsage.Drives(games.Select(x => x.InstallPath)))
            {
                spHistoryDrives.Children.Add(new TextBlock
                {
                    Text = Loc.Format(d.IsLow ? "DriveSpaceLow" : "DriveSpace", d.Drive.TrimEnd('\\'),
                                      TrayApplicationContext.FormatBytes(d.FreeBytes),
                                      TrayApplicationContext.FormatBytes(d.TotalBytes), Math.Round(d.FreeRatio * 100)),
                    Foreground = (Brush)FindResource(d.IsLow ? "AccentRed" : "TxtSecond"),
                    FontSize = 11.5,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }
        }

        // "bugün" / "12 gün önce"
        private static string FormatDaysAgo(TimeSpan ago)
            => ago.TotalDays < 1 ? Loc.Get("Today") : Loc.Format("DaysAgo", (int)ago.TotalDays);

        private static string FormatTemp(float? t) => t is float v ? $"{Math.Round(v)} °C" : "–";

        // "72 / 88 °C" (ortalama / en yüksek); sıcaklık okunamadıysa "–"
        private static string FormatTempPair(float? avg, float? max)
            => avg is float a && max is float m ? $"{Math.Round(a)} / {Math.Round(m)} °C" : "–";

        internal override void ApplyLanguage()
        {
            lblHistoryHeader.Text          = Loc.Get("HistoryHeader");
            lblHistoryDesc.Text            = Loc.Get("HistoryDesc");
            txtHistoryEmpty.Text           = Loc.Get("HistoryEmpty");
            lblHistoryGamesSection.Text    = Loc.Get("HistoryGamesSection");
            lblHistorySessionsSection.Text = Loc.Get("HistorySessionsSection");
            lblHistoryDiskSection.Text     = Loc.Get("HistoryDiskSection");
            lblHistoryDiskDesc.Text        = Loc.Get("HistoryDiskDesc");
        }
    }
}
