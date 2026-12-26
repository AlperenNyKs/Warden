using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace Warden
{
    public enum NetworkAppKind { App, Service, System }

    /// <summary>Bir uygulama / hizmetin son ölçümdeki hızı (bayt/sn) ve modül açıldığından beri toplamı.</summary>
    public sealed record NetworkAppUsage(string Key, string Name, string Exe, NetworkAppKind Kind,
                                         double DownPerSec, double UpPerSec, long TotalDown, long TotalUp,
                                         double RecentPerSec);

    public sealed record NetworkTopApp(string Name, double DownPerSec, double UpPerSec);

    /// <summary>Tek ping sonucu: Ms null ise cevap gelmedi.</summary>
    public readonly record struct PingResult(double? Ms)
    {
        public bool Lost => Ms == null;
    }

    /// <summary>
    /// Bir saniyelik ölçüm. Down/Up ağ kartının sayacından (başlıklar dahil gerçek hat kullanımı),
    /// AppDown/AppUp uygulamalara atanan veriden gelir. Ping alanı null: o saniye ölçüm yok.
    /// </summary>
    public sealed record NetworkSample(DateTime TimeUtc, double DownPerSec, double UpPerSec,
                                       double AppDownPerSec, double AppUpPerSec,
                                       PingResult? Internet, PingResult? Gateway,
                                       IReadOnlyList<NetworkTopApp> Top);

    /// <summary>Çekirdeğin ağ olayının (Microsoft-Windows-Kernel-Network) çözümü.</summary>
    public static class NetworkEvent
    {
        // TCPv4 gönder/al, TCPv6 gönder/al, UDPv4 gönder/al, UDPv6 gönder/al
        public static readonly ushort[] Ids = { 10, 11, 26, 27, 42, 43, 58, 59 };

        /// <summary>Olay sayılacaksa true. Bilgisayarın kendi içindeki (loopback) trafik internete çıkmaz, sayılmaz.</summary>
        public static bool TryParse(ushort id, ReadOnlySpan<byte> data, out uint pid, out uint size, out bool send)
        {
            pid = size = 0;
            send = id is 10 or 26 or 42 or 58;
            int addr = id switch { 10 or 11 or 42 or 43 => 4, 26 or 27 or 58 or 59 => 16, _ => 0 };
            if (addr == 0 || data.Length < 8 + addr * 2) return false;

            var a = data.Slice(8, addr);
            var b = data.Slice(8 + addr, addr);
            if (a.SequenceEqual(b) || IsLoopback(a) || IsLoopback(b)) return false;

            pid = BinaryPrimitives.ReadUInt32LittleEndian(data);
            size = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            return size > 0;
        }

        private static bool IsLoopback(ReadOnlySpan<byte> address)
            => address.Length == 4 ? address[0] == 127 : address[15] == 1 && !address[..15].ContainsAnyExcept((byte)0);
    }

    public enum PingCause { AppTraffic, LocalNetwork, Upstream }

    /// <summary>Ping sıçraması: ne kadar sürdü, o sırada hattı kim kullanıyordu.</summary>
    public sealed class PingIncident
    {
        public DateTime StartUtc { get; init; }
        public DateTime EndUtc { get; internal set; }
        public bool Ongoing { get; internal set; } = true;
        public double BaselineMs { get; init; }
        public double PeakMs { get; internal set; }
        public int Lost { get; internal set; }
        public int Samples { get; internal set; }
        public double DownPerSec { get; internal set; }
        public double UpPerSec { get; internal set; }
        public IReadOnlyList<NetworkTopApp> Top { get; internal set; } = Array.Empty<NetworkTopApp>();
        public PingCause Cause { get; internal set; }
    }

    /// <summary>
    /// Saniyelik örneklerden ping sıçramalarını yakalar. Normal ping = son iyi ölçümlerin ortancası; art arda iki
    /// kötü örnek sıçramayı başlatır, üç iyi örnek bitirir (tek bir geç paket olay sayılmaz).
    /// </summary>
    public sealed class PingSpikeTracker
    {
        private const int BaselineSize = 60, MinBaseline = 10, StartAfter = 2, EndAfter = 3, LeadIn = 2;
        // Bu hızın altındaki trafik suçlanmaz (bayt/sn): 1 Mbps indirme, 0,3 Mbps yükleme. Kalanı hattın kendisine göre.
        internal const double MinHeavyDown = 1e6 / 8, MinHeavyUp = 0.3e6 / 8;

        private readonly Queue<double> _good = new(), _goodGateway = new(), _goodDown = new(), _goodUp = new();
        private readonly List<NetworkSample> _window = new();   // olay öncesi birkaç örnek + olayın kendisi
        private int _bad, _ok;
        private double _maxGoodDown, _maxGoodUp;
        private PingIncident? _current;

        /// <summary>Örneği işler; yeni bir olay başladıysa onu döndürür (nesne olay sürdükçe güncellenir).</summary>
        public PingIncident? Add(NetworkSample sample)
        {
            if (_window.Count > 0 && (sample.TimeUtc - _window[^1].TimeUtc).TotalSeconds > 10) Break();   // uyku

            _window.Add(sample);

            if (sample.Internet is not PingResult ping)
            {
                Trim();
                return null;
            }

            double? baseline = _good.Count >= MinBaseline ? Median(_good) : null;
            bool bad = baseline != null && (ping.Lost || ping.Ms > Limit(baseline.Value));

            if (!bad)
            {
                _bad = 0;
                if (ping.Ms is double ms) Push(_good, ms);
                if (sample.Gateway?.Ms is double gw) Push(_goodGateway, gw);
                Push(_goodDown, sample.DownPerSec);
                Push(_goodUp, sample.UpPerSec);
                _maxGoodDown = Math.Max(_maxGoodDown, sample.DownPerSec);
                _maxGoodUp = Math.Max(_maxGoodUp, sample.UpPerSec);
                if (_current != null)
                {
                    if (++_ok >= EndAfter) { _current.Ongoing = false; _current = null; }
                }
                Trim();
                return null;
            }

            _ok = 0;
            _bad++;
            PingIncident? started = null;
            if (_current == null)
            {
                if (_bad < StartAfter) return null;
                var first = _window[Math.Max(0, _window.Count - StartAfter)];
                started = _current = new PingIncident { StartUtc = first.TimeUtc, BaselineMs = baseline!.Value };
                Update(_current);
            }
            else
            {
                if (_window.Count > 600) _window.RemoveRange(0, _window.Count - 600);   // çok uzun kesinti
                Update(_current);
            }
            return started;
        }

        private static double Limit(double baseline) => Math.Max(baseline * 1.5, baseline + 30);

        private void Update(PingIncident incident)
        {
            var during = _window.Where(s => s.TimeUtc >= incident.StartUtc).ToList();
            incident.EndUtc = during[^1].TimeUtc;
            incident.Samples = during.Count(s => s.Internet != null);
            incident.Lost = during.Count(s => s.Internet?.Lost == true);
            incident.PeakMs = Math.Max(incident.PeakMs, during.Max(s => s.Internet?.Ms ?? 0));
            incident.DownPerSec = _window.Average(s => s.DownPerSec);
            incident.UpPerSec = _window.Average(s => s.UpPerSec);
            incident.Top = _window.SelectMany(s => s.Top)
                .GroupBy(t => t.Name)
                .Select(g => new NetworkTopApp(g.Key, g.Sum(t => t.DownPerSec) / _window.Count, g.Sum(t => t.UpPerSec) / _window.Count))
                .OrderByDescending(t => t.DownPerSec + t.UpPerSec)
                .Take(3).ToList();
            incident.Cause = FindCause(incident, during);
        }

        private PingCause FindCause(PingIncident incident, List<NetworkSample> during)
        {
            // Hattı dolduran trafik modem pingini de yükseltebilir → önce trafiğe bak
            if (IsHeavy(incident.DownPerSec, _goodDown, _maxGoodDown, MinHeavyDown) ||
                IsHeavy(incident.UpPerSec, _goodUp, _maxGoodUp, MinHeavyUp)) return PingCause.AppTraffic;

            // Modem normalde cevap veriyorsa ve şimdi o da yavaş / cevapsızsa sorun evin içinde
            if (_goodGateway.Count >= MinBaseline)
            {
                double limit = Median(_goodGateway) + 20;
                int bad = during.Count(s => s.Gateway is PingResult g && (g.Lost || g.Ms > limit));
                if (bad * 2 >= during.Count) return PingCause.LocalNetwork;
            }
            return PingCause.Upstream;
        }

        /// <summary>
        /// Hat hızı bilinmez; ping iyiyken görülenle karşılaştırılır: trafik olağanın çok üstüne çıktıysa ve hat
        /// bunun iki katını ping bozulmadan taşıdığını göstermediyse neden olarak kabul edilir.
        /// </summary>
        private static bool IsHeavy(double rate, Queue<double> usual, double maxGood, double floor)
            => rate >= floor && rate >= Median(usual) * 3 && rate >= maxGood * 0.5;

        private void Trim()
        {
            if (_current == null && _window.Count > LeadIn) _window.RemoveRange(0, _window.Count - LeadIn);
        }

        private void Break()
        {
            if (_current != null) _current.Ongoing = false;
            _current = null;
            _window.Clear();
            _bad = _ok = 0;
        }

        private static void Push(Queue<double> queue, double value)
        {
            queue.Enqueue(value);
            if (queue.Count > BaselineSize) queue.Dequeue();
        }

        private static double Median(IEnumerable<double> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            return sorted[sorted.Count / 2];
        }
    }
}
