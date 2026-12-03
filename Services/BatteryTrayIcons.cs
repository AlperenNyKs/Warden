using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Warden
{
    /// <summary>
    /// Desteklenen her kablosuz cihaz için ayrı bir tepsi ikonu: cihaz simgesi pil seviyesine göre alttan dolar,
    /// tam yüzde ipucunda yazar.
    /// Dongle takılı değilse ikon gösterilmez; cihaz kapalı/uykudaysa son bilinen değer gri gösterilir.
    /// Sorgu arka planda; ikonlar UI thread'inde (Start'ı çağıran thread) güncellenir.
    /// </summary>
    public sealed class BatteryTrayIcons : IDisposable
    {
        private static readonly TimeSpan FirstPollDelay = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan ResumePollDelay = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan ReplugPollDelay = TimeSpan.FromSeconds(8);
        private const int AutoResetAfterMisses = 3;   // about 3 minutes without an answer

        private readonly System.Windows.Threading.Dispatcher _dispatcher;
        private readonly Func<AppConfig> _config;
        private readonly Action<string> _log;
        private readonly Dictionary<BatteryDeviceKind, Entry> _entries = new();
        private System.Threading.Timer? _timer;
        private int _polling;
        private int _headsetMisses;   // consecutive polls where the dongle is plugged in but the headset gives no answer
        private List<BatteryReading>? _lastReadings;   // ayar değişince sorgu beklemeden yeniden çizmek için

        private sealed class Entry
        {
            public required NotifyIcon Icon;
            public IntPtr HIcon;
            public int? LastPercent;
            public bool LastCharging;
            public bool? Online;
        }

        public BatteryTrayIcons(System.Windows.Threading.Dispatcher dispatcher, Func<AppConfig> config, Action<string> log)
        {
            _dispatcher = dispatcher;
            _config = config;
            _log = log;
        }

        /// <summary>Son okumayı güncel ayarlarla (renk, eşik, cihaz seçimi) yeniden çizer. UI thread'inden çağrılır.</summary>
        public void Refresh()
        {
            if (_timer != null && _lastReadings != null) Apply(_lastReadings);
        }

        public bool IsRunning => _timer != null;

        public void Start()
        {
            if (_timer != null) return;
            _timer = new System.Threading.Timer(_ => Poll(), null, FirstPollDelay, PollInterval);
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        // Uykudan çıkınca dongle/cihazlar yeniden bağlanır: bir dakika beklemeden kısa süre sonra oku
        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume) return;
            _log("[Battery] Resumed from sleep, polling soon.");
            try { _timer?.Change(ResumePollDelay, PollInterval); }
            catch (ObjectDisposedException) { }
        }

        /// <summary>Software replug of the headset dongle, then a quick re-read. Safe from any thread.</summary>
        private void ResetHeadsetDongle(string reason)
        {
            string? error = DeviceBatteryService.ResetHyperXDongle();
            _log(error == null ? $"[Battery] Headset dongle replugged by software ({reason})."
                               : $"[Battery] Headset dongle replug failed ({reason}): {error}");
            if (error != null) return;
            try { _timer?.Change(ReplugPollDelay, PollInterval); }
            catch (ObjectDisposedException) { }
        }

        private void OnReconnectClicked()
        {
            _headsetMisses = 0;
            System.Threading.Tasks.Task.Run(() => ResetHeadsetDongle("requested from the tray menu"));
        }

        /// <summary>Sorguyu durdurur ve tüm pil ikonlarını kaldırır.</summary>
        public void Stop()
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _timer?.Dispose();
            _timer = null;
            _lastReadings = null;
            foreach (var kind in new List<BatteryDeviceKind>(_entries.Keys)) Remove(kind);
        }

        private async void Poll()
        {
            if (Interlocked.Exchange(ref _polling, 1) == 1) return;
            try
            {
                // Okuma bir şekilde takılırsa bayrak bırakılır: sonraki sorgular durmaz
                var readings = await DeviceBatteryService.ReadAllAsync().WaitAsync(PollTimeout).ConfigureAwait(false);
                await _dispatcher.BeginInvoke(new Action(() => { if (_timer != null) Apply(readings); }));

                // The dongle sometimes stops answering until it is replugged. A headset that is simply off
                // also gets no answer, so only one automatic replug is tried per silent stretch.
                var headset = readings.Find(r => r.Kind == BatteryDeviceKind.Headset);
                if (headset == null || headset.Percent != null) _headsetMisses = 0;
                else if (++_headsetMisses == AutoResetAfterMisses) ResetHeadsetDongle("no answer for " + _headsetMisses + " polls");
            }
            catch (Exception ex)
            {
                _log($"[Battery] Read failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _polling, 0);
            }
        }

        private void Apply(List<BatteryReading> readings)
        {
            _lastReadings = readings;
            var cfg = _config();
            var seen = new HashSet<BatteryDeviceKind>();
            // Sıra sabit (kulaklık, fare): ikonlar tepside hep aynı düzende oluşur
            readings.Sort((a, b) => a.Kind.CompareTo(b.Kind));
            foreach (var r in readings)
            {
                bool shown = r.Kind == BatteryDeviceKind.Headset ? cfg.BatteryShowHeadset : cfg.BatteryShowMouse;
                if (!shown) continue;   // gizlenen cihazın ikonu aşağıda kaldırılır
                seen.Add(r.Kind);
                if (!_entries.TryGetValue(r.Kind, out var e))
                {
                    e = new Entry { Icon = new NotifyIcon() };
                    if (r.Kind == BatteryDeviceKind.Headset)
                    {
                        var menu = new ContextMenuStrip();
                        menu.Items.Add(Loc.Get("BatteryReconnect"), null, (_, _) => OnReconnectClicked());
                        e.Icon.ContextMenuStrip = menu;
                    }
                    _entries[r.Kind] = e;
                }
                // Bağlantı değişimlerini logla: bir dahaki "değer gelmiyor" şikâyetinde ne olduğu görünsün
                bool online = r.Percent != null;
                if (online != e.Online)
                {
                    _log(online ? $"[Battery] {r.Kind} online: {r.Percent}%{(r.Charging ? " (charging)" : "")}"
                                : $"[Battery] {r.Kind} not answering (off, asleep or out of range).");
                    e.Online = online;
                }
                if (r.Percent != null)
                {
                    e.LastPercent = r.Percent;
                    e.LastCharging = r.Charging;
                }

                var level = DeviceBattery.Classify(r.Percent, r.Charging, cfg.BatteryLowPercent, cfg.BatteryCriticalPercent);
                SetIcon(e, Render(r.Kind, e.LastPercent, level));
                e.Icon.Text = Truncate(r.Percent != null
                    ? Loc.Format(r.Charging ? "BatteryTipCharging" : "BatteryTip", r.Name, r.Percent)
                    : e.LastPercent != null
                        ? Loc.Format("BatteryTipOffLast", r.Name, e.LastPercent)
                        : Loc.Format("BatteryTipOff", r.Name));
                e.Icon.Visible = true;
            }

            foreach (var kind in new List<BatteryDeviceKind>(_entries.Keys))
                if (!seen.Contains(kind)) Remove(kind);   // dongle çıkarıldı
        }

        private void Remove(BatteryDeviceKind kind)
        {
            if (!_entries.Remove(kind, out var e)) return;
            e.Icon.Visible = false;
            e.Icon.Icon?.Dispose();
            e.Icon.ContextMenuStrip?.Dispose();
            e.Icon.Dispose();
            if (e.HIcon != IntPtr.Zero) DestroyIcon(e.HIcon);
        }

        private static void SetIcon(Entry e, Bitmap bmp)
        {
            using (bmp)
            {
                IntPtr h = bmp.GetHicon();
                var old = e.Icon.Icon;
                IntPtr oldH = e.HIcon;
                e.Icon.Icon = Icon.FromHandle(h);   // FromHandle handle'ın sahibi değil: eskisi elle yok edilir
                e.HIcon = h;
                old?.Dispose();
                if (oldH != IntPtr.Zero) DestroyIcon(oldH);
            }
        }

        // 16x16 piksel çizimler ('#' = kontur). Bulanık ölçeklenmesin diye tam sayı katla büyütülür.
        private static readonly string[] HeadsetGlyph =
        {
            "...######...",
            "..#......#..",
            ".#........#.",
            "#..........#",
            "#..........#",
            "#..........#",
            "###......###",
            "####....####",
            "####....####",
            "####....####",
            "####....####",
            ".##......##.",
        };
        private static readonly string[] MouseGlyph =
        {
            "..######..",
            ".#..##..#.",
            "#...##...#",
            "#...##...#",
            "#...##...#",
            "##########",
            "#........#",
            "#........#",
            "#........#",
            "#........#",
            ".#......#.",
            "..######..",
        };

        /// <summary>
        /// Cihaz simgesini alttan yüzde kadar renkle doldurur: kontur dolu kısımda seviye renginde,
        /// gövde içi yarı saydam. Cihaz kapalıysa son bilinen seviye gri tonlarda çizilir.
        /// </summary>
        private Bitmap Render(BatteryDeviceKind kind, int? percent, BatteryLevel level)
        {
            const int Art = 16;
            var glyph = kind == BatteryDeviceKind.Headset ? HeadsetGlyph : MouseGlyph;
            int gw = glyph[0].Length, gh = glyph.Length;
            int x0 = (Art - gw) / 2, y0 = (Art - gh) / 2;
            int firstFilled = gh - DeviceBattery.FilledRows(percent ?? 0, gh);

            bool light = TaskbarIsLight();
            Color outline, fill;
            if (level == BatteryLevel.Unknown)
            {
                outline = Color.FromArgb(0x6B, 0x72, 0x80);
                fill = Color.FromArgb(0x9C, 0xA3, 0xAF);
            }
            else
            {
                outline = light ? Color.FromArgb(0x1F, 0x1F, 0x1F) : Color.White;
                fill = ColorFor(level);
            }
            var inner = Color.FromArgb(150, fill);

            int size = SystemInformation.SmallIconSize.Width;
            int scale = Math.Max(1, size / Art);
            int off = (size - Art * scale) / 2;
            var bmp = new Bitmap(size, size);
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.Transparent);
            for (int r = 0; r < gh; r++)
            {
                string row = glyph[r];
                int first = row.IndexOf('#'), last = row.LastIndexOf('#');
                bool filled = r >= firstFilled;
                for (int k = first; k >= 0 && k <= last; k++)
                {
                    Color? c = row[k] == '#' ? (filled ? fill : outline)
                             : filled && kind == BatteryDeviceKind.Mouse ? inner   // kulaklığın içi boşluk
                             : null;
                    if (c == null) continue;
                    using var brush = new SolidBrush(c.Value);
                    g.FillRectangle(brush, off + (x0 + k) * scale, off + (y0 + r) * scale, scale, scale);
                }
            }
            return bmp;
        }

        private Color ColorFor(BatteryLevel level)
        {
            var cfg = _config();
            string hex = level switch
            {
                BatteryLevel.Charging => cfg.BatteryColorCharging,
                BatteryLevel.Critical => cfg.BatteryColorCritical,
                BatteryLevel.Low      => cfg.BatteryColorLow,
                _                     => cfg.BatteryColorNormal,
            };
            try { return ColorTranslator.FromHtml(hex); }
            catch { return Color.White; }
        }

        private static bool TaskbarIsLight()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("SystemUsesLightTheme") is int v && v == 1;
            }
            catch { return false; }
        }

        private static string Truncate(string s) => s.Length <= 127 ? s : s[..127];

        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);

        public void Dispose() => Stop();
    }
}
