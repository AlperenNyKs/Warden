using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Warden
{
    /// <summary>
    /// Desteklenen her kablosuz cihaz için ayrı bir tepsi ikonu: içinde pil yüzdesi yazar.
    /// Dongle takılı değilse ikon gösterilmez; cihaz kapalı/uykudaysa son bilinen değer gri gösterilir.
    /// Sorgu arka planda; ikonlar UI thread'inde (Start'ı çağıran thread) güncellenir.
    /// </summary>
    public sealed class BatteryTrayIcons : IDisposable
    {
        private static readonly TimeSpan FirstPollDelay = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

        private readonly System.Windows.Threading.Dispatcher _dispatcher;
        private readonly Action<string> _log;
        private readonly Dictionary<BatteryDeviceKind, Entry> _entries = new();
        private System.Threading.Timer? _timer;
        private int _polling;

        private sealed class Entry
        {
            public required NotifyIcon Icon;
            public IntPtr HIcon;
            public int? LastPercent;
            public bool LastCharging;
        }

        public BatteryTrayIcons(System.Windows.Threading.Dispatcher dispatcher, Action<string> log)
        {
            _dispatcher = dispatcher;
            _log = log;
        }

        public bool IsRunning => _timer != null;

        public void Start()
        {
            if (_timer != null) return;
            _timer = new System.Threading.Timer(_ => Poll(), null, FirstPollDelay, PollInterval);
        }

        /// <summary>Sorguyu durdurur ve tüm pil ikonlarını kaldırır.</summary>
        public void Stop()
        {
            _timer?.Dispose();
            _timer = null;
            foreach (var kind in new List<BatteryDeviceKind>(_entries.Keys)) Remove(kind);
        }

        private async void Poll()
        {
            if (Interlocked.Exchange(ref _polling, 1) == 1) return;
            try
            {
                var readings = await DeviceBatteryService.ReadAllAsync().ConfigureAwait(false);
                await _dispatcher.BeginInvoke(new Action(() => { if (_timer != null) Apply(readings); }));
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
            var seen = new HashSet<BatteryDeviceKind>();
            // Sıra sabit (kulaklık, fare): ikonlar tepside hep aynı düzende oluşur
            readings.Sort((a, b) => a.Kind.CompareTo(b.Kind));
            foreach (var r in readings)
            {
                seen.Add(r.Kind);
                if (!_entries.TryGetValue(r.Kind, out var e))
                {
                    e = new Entry { Icon = new NotifyIcon() };
                    _entries[r.Kind] = e;
                }
                if (r.Percent != null)
                {
                    e.LastPercent = r.Percent;
                    e.LastCharging = r.Charging;
                }

                var level = DeviceBattery.Classify(r.Percent, r.Charging);
                SetIcon(e, Render(e.LastPercent?.ToString() ?? "–", level));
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

        /// <summary>Yüzdeyi ikon boyutuna sığdırır; "100" yatayda sıkıştırılır.</summary>
        private static Bitmap Render(string text, BatteryLevel level)
        {
            int size = SystemInformation.SmallIconSize.Width;
            var bmp = new Bitmap(size, size);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            using var path = new GraphicsPath();
            float digitH;
            using (var family = new FontFamily("Segoe UI"))
            {
                path.AddString(text, family, (int)FontStyle.Bold, 100f, PointF.Empty, StringFormat.GenericTypographic);
                // Ölçek rakam yüksekliğinden: "–" gibi kısa karakterler kare olana kadar büyümesin
                using var digit = new GraphicsPath();
                digit.AddString("0", family, (int)FontStyle.Bold, 100f, PointF.Empty, StringFormat.GenericTypographic);
                digitH = digit.GetBounds().Height;
            }
            var b = path.GetBounds();
            if (b.Width <= 0 || b.Height <= 0 || digitH <= 0) return bmp;

            float targetH = size * 0.78f;
            float sy = targetH / digitH;
            float sx = Math.Min(sy, size / b.Width);
            using var m = new Matrix();
            m.Translate((size - b.Width * sx) / 2f, (size - b.Height * sy) / 2f);
            m.Scale(sx, sy);
            m.Translate(-b.X, -b.Y);
            path.Transform(m);

            using var brush = new SolidBrush(ColorFor(level));
            g.FillPath(brush, path);
            return bmp;
        }

        private static Color ColorFor(BatteryLevel level) => level switch
        {
            BatteryLevel.Charging => Color.FromArgb(0x22, 0xC5, 0x5E),
            BatteryLevel.Critical => Color.FromArgb(0xEF, 0x44, 0x44),
            BatteryLevel.Low      => Color.FromArgb(0xF5, 0x9E, 0x0B),
            BatteryLevel.Unknown  => Color.FromArgb(0x9C, 0xA3, 0xAF),
            _ => TaskbarIsLight() ? Color.FromArgb(0x1F, 0x1F, 0x1F) : Color.White
        };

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
