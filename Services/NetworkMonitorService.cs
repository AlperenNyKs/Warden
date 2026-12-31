using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Warden
{
    /// <summary>
    /// Ağ modülü: saniyede bir uygulama / hizmet başına internet kullanımı, hattın toplamı, modem ve internet pingi.
    /// Pencere kapalıyken de çalışır; oyundayken olan ping sıçraması sonradan görülebilsin.
    /// </summary>
    public sealed class NetworkMonitorService : IDisposable
    {
        public const string PingTarget = "1.1.1.1";
        public const int HistorySeconds = 300;
        private const int MaxIncidents = 50;
        private const int PingTimeoutMs = 1000;

        private readonly Action<string> _log;
        private readonly object _stateLock = new();       // aşağıdaki sonuçlar
        private readonly object _lifecycleLock = new();
        private CancellationTokenSource? _cts;
        private Task _loop = Task.CompletedTask;

        private readonly Dictionary<string, AppTotals> _apps = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<NetworkSample> _history = new();
        private readonly List<PingIncident> _incidents = new();
        private PingSpikeTracker _spikes = new();
        private PingIncident? _openIncident;   // bitince IncidentEnded ile bildirilecek
        private volatile PingPair? _latestPing;
        private volatile IPAddress? _gateway;

        private readonly ProcessNames _names = new();

        public NetworkMonitorService(Action<string> log) => _log = log;

        /// <summary>Her ölçümden sonra (arka plan thread'inden).</summary>
        public event Action? Updated;
        /// <summary>Bir ping sıçraması bittiğinde (süresi ve nedeni kesinleşince), arka plan thread'inden.</summary>
        public event Action<PingIncident>? IncidentEnded;

        public bool IsRunning => _cts != null;
        /// <summary>Ölçüm başlatılamadıysa nedeni.</summary>
        public string? Error { get; private set; }
        public long EventsLost { get; private set; }

        public void Start()
        {
            lock (_lifecycleLock)
            {
                if (_cts != null) return;
                lock (_stateLock)
                {
                    _apps.Clear();
                    _history.Clear();
                    _incidents.Clear();
                    _spikes = new PingSpikeTracker();
                }
                Error = null;
                EventsLost = 0;
                _latestPing = null;
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _loop = Task.WhenAll(Task.Run(() => MeasureLoop(token)), Task.Run(() => PingLoop(token)));
                _log("[Network] Monitoring started.");
            }
        }

        public void Stop()
        {
            lock (_lifecycleLock)
            {
                if (_cts == null) return;
                _cts.Cancel();
                try { _loop.Wait(4000); } catch { }
                _cts = null;
                _log("[Network] Monitoring stopped.");
            }
        }

        public void Dispose() => Stop();

        public IReadOnlyList<NetworkSample> History { get { lock (_stateLock) return _history.ToList(); } }
        /// <summary>En yeni önce.</summary>
        public IReadOnlyList<PingIncident> Incidents { get { lock (_stateLock) return Enumerable.Reverse(_incidents).ToList(); } }

        /// <summary>Son saniyelerde en çok kullanan önce. Sıra kısa ortalamaya göredir (satırlar zıplamasın), hızlar anlıktır.</summary>
        public IReadOnlyList<NetworkAppUsage> Apps
        {
            get
            {
                lock (_stateLock)
                    return _apps.Select(kv => new NetworkAppUsage(kv.Key, kv.Value.Name, kv.Value.Exe, kv.Value.Kind,
                                                                  kv.Value.Down, kv.Value.Up, kv.Value.TotalDown, kv.Value.TotalUp,
                                                                  kv.Value.Recent))
                        .OrderByDescending(a => a.RecentPerSec >= 1 ? a.RecentPerSec : 0)
                        .ThenByDescending(a => a.TotalDown + a.TotalUp)
                        .ToList();
            }
        }

        // ── Ölçüm ───────────────────────────────────────────────────────

        private async Task MeasureLoop(CancellationToken token)
        {
            NetworkTraceSession? trace = null;
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                long last = Stopwatch.GetTimestamp();
                var adapters = AdapterCounters.Read();
                do
                {
                    try
                    {
                        if (trace is not { IsRunning: true })
                        {
                            trace?.Dispose();
                            trace = null;
                            trace = new NetworkTraceSession();
                            Error = null;
                            last = Stopwatch.GetTimestamp();
                            adapters = AdapterCounters.Read();
                            continue;   // ilk ölçüm bir saniye sonra
                        }

                        long ticks = Stopwatch.GetTimestamp();
                        var now = AdapterCounters.Read();
                        var counts = await trace.TakeUntilAsync(ticks, token);
                        double seconds = Math.Max(0.001, Stopwatch.GetElapsedTime(last, ticks).TotalSeconds);
                        last = ticks;
                        EventsLost = trace.EventsLost;

                        var (down, up) = AdapterCounters.Delta(adapters, now);
                        adapters = now;
                        Record(counts, down / seconds, up / seconds, seconds);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        if (Error != ex.Message) _log($"[Network] Measurement failed: {ex.Message}");
                        Error = ex.Message;
                    }
                    Updated?.Invoke();
                }
                while (await timer.WaitForNextTickAsync(token));
            }
            catch (OperationCanceledException) { }
            finally { trace?.Dispose(); }
        }

        private void Record(Dictionary<uint, (long Down, long Up)> counts, double down, double up, double seconds)
        {
            // Ad çözümü kilit dışında: süreç / hizmet sorguları UI'ı bekletmesin
            var resolved = counts.Select(c => (App: _names.Resolve(c.Key), c.Value.Down, c.Value.Up)).ToList();
            var ping = Interlocked.Exchange(ref _latestPing, null);

            PingIncident? ended = null;
            lock (_stateLock)
            {
                foreach (var a in _apps.Values) a.Down = a.Up = 0;
                foreach (var (app, d, u) in resolved)
                {
                    if (!_apps.TryGetValue(app.Key, out var t))
                        _apps[app.Key] = t = new AppTotals { Name = app.Name, Exe = app.Exe, Kind = app.Kind };
                    t.Down += d / seconds;
                    t.Up += u / seconds;
                    t.TotalDown += d;
                    t.TotalUp += u;
                }
                foreach (var a in _apps.Values) a.Recent = a.Recent * 0.7 + (a.Down + a.Up) * 0.3;

                var top = _apps.Values.Where(a => a.Down + a.Up > 0)
                    .OrderByDescending(a => a.Down + a.Up).Take(5)
                    .Select(a => new NetworkTopApp(a.Name, a.Down, a.Up)).ToList();
                var sample = new NetworkSample(DateTime.UtcNow, down, up, _apps.Values.Sum(a => a.Down), _apps.Values.Sum(a => a.Up),
                                               ping?.Internet, ping?.Gateway, top);
                _history.Add(sample);
                if (_history.Count > HistorySeconds) _history.RemoveAt(0);

                if (_spikes.Add(sample) is PingIncident incident)
                {
                    _incidents.Add(incident);
                    if (_incidents.Count > MaxIncidents) _incidents.RemoveAt(0);
                    _openIncident = incident;
                }
                if (_openIncident is { Ongoing: false }) (ended, _openIncident) = (_openIncident, null);
            }
            if (ended != null) IncidentEnded?.Invoke(ended);
        }

        private sealed class AppTotals
        {
            public string Name = "", Exe = "";
            public NetworkAppKind Kind;
            public double Down, Up, Recent;
            public long TotalDown, TotalUp;
        }

        // ── Ping ────────────────────────────────────────────────────────

        private sealed record PingPair(PingResult Internet, PingResult? Gateway);

        private async Task PingLoop(CancellationToken token)
        {
            var target = IPAddress.Parse(PingTarget);
            using var internetPing = new Ping();
            using var gatewayPing = new Ping();
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            int round = 0;
            try
            {
                do
                {
                    if (round++ % 15 == 0) _gateway = FindGateway();
                    var gateway = _gateway;
                    var internet = SendAsync(internetPing, target, token);
                    var local = gateway != null ? SendAsync(gatewayPing, gateway, token) : null;
                    var result = await internet;
                    _latestPing = new PingPair(result, local != null ? await local : null);
                }
                while (await timer.WaitForNextTickAsync(token));
            }
            catch (OperationCanceledException) { }
        }

        private static async Task<PingResult> SendAsync(Ping ping, IPAddress address, CancellationToken token)
        {
            try
            {
                var reply = await ping.SendPingAsync(address, TimeSpan.FromMilliseconds(PingTimeoutMs), cancellationToken: token);
                return new PingResult(reply.Status == IPStatus.Success ? reply.RoundtripTime : null);
            }
            catch (PingException) { return new PingResult(null); }   // ağ yok
        }

        /// <summary>Modemin adresi: gerçek ağ kartının ağ geçidi (VPN tünelininki değil).</summary>
        private static IPAddress? FindGateway()
        {
            try
            {
                var hardware = AdapterCounters.Read();
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                Guid.TryParse(n.Id, out var id) && hardware.ContainsKey(id))
                    .SelectMany(n => n.GetIPProperties().GatewayAddresses)
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            }
            catch (NetworkInformationException) { return null; }
        }

        // ── Ağ kartı sayaçları ──────────────────────────────────────────

        /// <summary>Bağlı fiziksel ağ kartlarının bayt sayaçları (VPN / sanal kartlar aynı trafiği iki kez saydırır).</summary>
        internal static class AdapterCounters
        {
            public static Dictionary<Guid, (ulong In, ulong Out)> Read()
            {
                var result = new Dictionary<Guid, (ulong, ulong)>();
                if (GetIfTable2(out IntPtr table) != 0) return result;
                try
                {
                    int count = Marshal.ReadInt32(table);
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr row = table + 8 + i * 1352;               // MIB_IF_ROW2
                        int flags = Marshal.ReadByte(row, 1152);
                        bool hardware = (flags & 1) != 0 && (flags & 2) == 0;   // HardwareInterface, FilterInterface değil
                        if (!hardware || Marshal.ReadInt32(row, 1156) != 1) continue;   // IfOperStatusUp
                        result[Marshal.PtrToStructure<Guid>(row + 12)] =
                            ((ulong)Marshal.ReadInt64(row, 1208), (ulong)Marshal.ReadInt64(row, 1280));
                    }
                }
                finally { FreeMibTable(table); }
                return result;
            }

            public static (double In, double Out) Delta(Dictionary<Guid, (ulong In, ulong Out)> before,
                                                        Dictionary<Guid, (ulong In, ulong Out)> after)
            {
                double down = 0, up = 0;
                foreach (var (id, now) in after)
                {
                    // Yeni bağlanan ya da sayacı sıfırlanan kart bu turda sayılmaz
                    if (!before.TryGetValue(id, out var old) || now.In < old.In || now.Out < old.Out) continue;
                    down += now.In - old.In;
                    up += now.Out - old.Out;
                }
                return (down, up);
            }

            [DllImport("iphlpapi.dll")] private static extern int GetIfTable2(out IntPtr table);
            [DllImport("iphlpapi.dll")] private static extern void FreeMibTable(IntPtr table);
        }

        // ── Süreç / hizmet adları ───────────────────────────────────────

        internal sealed record AppIdentity(string Key, string Name, string Exe, NetworkAppKind Kind);

        internal sealed class ProcessNames
        {
            private readonly Dictionary<uint, (long Started, AppIdentity App)> _byPid = new();
            private readonly Dictionary<string, string> _descriptions = new(StringComparer.OrdinalIgnoreCase);
            private Dictionary<uint, List<string>> _services = new();
            private long _servicesRead;

            public AppIdentity Resolve(uint pid)
            {
                if (pid is 0 or 4) return new AppIdentity("system", "Windows (System)", "System", NetworkAppKind.System);

                IntPtr process = OpenProcess(0x1000, false, pid);   // QUERY_LIMITED_INFORMATION
                if (process == IntPtr.Zero)                         // kapandı: biliniyorsa adı korunur
                    return _byPid.TryGetValue(pid, out var known)
                        ? known.App
                        : new AppIdentity("closed", Loc.Get("NetClosedProcess"), $"PID {pid}", NetworkAppKind.App);
                try
                {
                    // Windows PID'leri yeniden kullanır; başlangıç zamanı farklıysa başka bir süreçtir
                    GetProcessTimes(process, out long started, out _, out _, out _);
                    if (_byPid.TryGetValue(pid, out var cached) && cached.Started == started) return cached.App;

                    var path = new StringBuilder(1024);
                    int size = path.Capacity;
                    string full = QueryFullProcessImageNameW(process, 0, path, ref size) ? path.ToString() : "";
                    var app = Identify(pid, full);
                    if (_byPid.Count > 2000) _byPid.Clear();
                    _byPid[pid] = (started, app);
                    return app;
                }
                finally { CloseHandle(process); }
            }

            private AppIdentity Identify(uint pid, string path)
            {
                string exe = path.Length > 0 ? Path.GetFileName(path) : $"PID {pid}";
                var services = ServicesOf(pid);
                // svchost onlarca hizmeti barındırır: hangi hizmet olduğu yazılmazsa satır bir şey anlatmaz
                if (services.Count > 0)
                {
                    string names = string.Join(", ", services);
                    return new AppIdentity("svc:" + names, names, exe, NetworkAppKind.Service);
                }
                // Aynı uygulamanın farklı süreçleri ve sürüm klasörleri tek satır
                string name = Describe(path, exe);
                return new AppIdentity($"{name}|{exe}", name, exe, NetworkAppKind.App);
            }

            private string Describe(string path, string exe)
            {
                if (path.Length == 0) return exe;
                if (_descriptions.TryGetValue(path, out var name)) return name;
                name = null;
                try { name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); } catch { }
                return _descriptions[path] = string.IsNullOrEmpty(name) ? Path.GetFileNameWithoutExtension(exe) : name;
            }

            private List<string> ServicesOf(uint pid)
            {
                // Yalnızca yeni bir süreç görülünce sorulur; art arda yeni süreçlerde en çok saniyede bir
                if (_servicesRead == 0 || Stopwatch.GetElapsedTime(_servicesRead).TotalSeconds > 0.9)
                {
                    _services = ReadServices();
                    _servicesRead = Stopwatch.GetTimestamp();
                }
                return _services.TryGetValue(pid, out var list) ? list : new List<string>();
            }

            private static Dictionary<uint, List<string>> ReadServices()
            {
                var result = new Dictionary<uint, List<string>>();
                IntPtr manager = OpenSCManagerW(null, null, 0x4);   // SC_MANAGER_ENUMERATE_SERVICE
                if (manager == IntPtr.Zero) return result;
                IntPtr buffer = IntPtr.Zero;
                try
                {
                    uint resume = 0;
                    EnumServicesStatusExW(manager, 0, 0x30, 1, IntPtr.Zero, 0, out uint needed, out _, ref resume, null);
                    uint size = needed + 8192;                      // arada yeni hizmet başlarsa yer kalsın
                    buffer = Marshal.AllocHGlobal((int)size);
                    resume = 0;
                    if (!EnumServicesStatusExW(manager, 0, 0x30, 1, buffer, size, out _, out uint count, ref resume, null))
                        return result;
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr row = buffer + i * 56;               // ENUM_SERVICE_STATUS_PROCESSW (x64)
                        uint pid = (uint)Marshal.ReadInt32(row, 44);
                        string? name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(row, 8));
                        if (pid == 0 || string.IsNullOrEmpty(name)) continue;
                        if (!result.TryGetValue(pid, out var list)) result[pid] = list = new List<string>();
                        list.Add(name);
                    }
                }
                finally
                {
                    if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                    CloseServiceHandle(manager);
                }
                return result;
            }

            [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
            [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
            [DllImport("kernel32.dll")]
            private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
            private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref int size);
            [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
            private static extern IntPtr OpenSCManagerW(string? machine, string? database, uint access);
            [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(IntPtr handle);
            [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
            private static extern bool EnumServicesStatusExW(IntPtr manager, int level, uint type, uint state, IntPtr buffer, uint size,
                                                             out uint needed, out uint returned, ref uint resume, string? group);
        }
    }
}
