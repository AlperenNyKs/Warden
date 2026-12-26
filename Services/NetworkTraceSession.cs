using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Warden
{
    /// <summary>
    /// Windows çekirdeğinin ağ olaylarını (ETW, Microsoft-Windows-Kernel-Network) gerçek zamanlı dinler ve her
    /// TCP/UDP gönderme / alma işleminin bayt sayısını süreç başına toplar. Pasiftir: paketlere dokunmaz, sürücü
    /// yüklemez, içerik görmez. Yönetici yetkisi ister.
    /// </summary>
    public sealed class NetworkTraceSession : IDisposable
    {
        private const string SessionName = "Warden-Network";
        private const int DeliveryDelayMs = 150;          // ölçülen en geç teslim ~110 ms
        private static readonly Guid Provider = new("7DD42A49-5329-4832-8DFD-43D979153A88");

        private readonly object _lock = new();
        private Dictionary<uint, (long Down, long Up)> _counts = new(), _next = new();
        private long _cut = long.MaxValue;                // bu andan (QPC) sonraki olaylar sonraki ölçüme yazılır
        private readonly EventRecordCallback _callback;   // native taraf tutuyor: GC toplamasın
        private readonly Thread _thread;
        private readonly ulong _session;
        private readonly ulong _trace;
        private IntPtr _logFile;

        public NetworkTraceSession()
        {
            StopOrphan();   // çökmeden kalan aynı adlı oturum StartTrace'i engeller

            IntPtr props = AllocProperties();
            try
            {
                Marshal.WriteInt32(props, 40, 1);              // Wnode.ClientContext: QPC
                Marshal.WriteInt32(props, 48, 64);             // BufferSize (KB)
                Marshal.WriteInt32(props, 52, 16);             // MinimumBuffers
                Marshal.WriteInt32(props, 56, 128);            // MaximumBuffers: ani yükte olay kaybolmasın (en çok 8 MB)
                Marshal.WriteInt32(props, 64, 0x100 | 0x10 | 0x10000000);   // REAL_TIME | USE_MS_FLUSH_TIMER | NO_PER_PROCESSOR_BUFFERING
                // FlushTimer (ms). Varsayılan ayarla olaylar 1-2 sn geç ve öbek öbek gelir; bu ikiliyle en çok ~110 ms.
                Marshal.WriteInt32(props, 68, 100);
                Check(StartTraceW(out _session, SessionName, props));
            }
            finally { Marshal.FreeHGlobal(props); }

            try
            {
                Enable();
                _callback = OnEvent;
                _logFile = Alloc(448);                         // EVENT_TRACE_LOGFILEW (x64)
                Marshal.WriteIntPtr(_logFile, 8, Marshal.StringToHGlobalUni(SessionName));
                Marshal.WriteInt32(_logFile, 28, 0x100 | 0x1000 | 0x10000000);   // REAL_TIME | RAW_TIMESTAMP (QPC) | EVENT_RECORD
                Marshal.WriteIntPtr(_logFile, 424, Marshal.GetFunctionPointerForDelegate(_callback));
                _trace = OpenTraceW(_logFile);
                if (_trace == ulong.MaxValue) throw new Win32Exception();
            }
            catch
            {
                StopOrphan();
                FreeLogFile();
                throw;
            }

            _thread = new Thread(() => ProcessTrace(new[] { _trace }, 1, IntPtr.Zero, IntPtr.Zero))
            {
                IsBackground = true, Name = "Warden network trace", Priority = ThreadPriority.BelowNormal
            };
            _thread.Start();
        }

        /// <summary>Oturum dışarıdan kapatıldıysa false (servis yeniden kurar).</summary>
        public bool IsRunning => _thread.IsAlive;

        /// <summary>Yoğunlukta Windows'un yazamadığı olay sayısı (0 = ölçüm eksiksiz).</summary>
        public long EventsLost { get; private set; }

        /// <summary>
        /// Son çağrıdan <paramref name="cut"/> anına (Stopwatch zamanı) kadar süreç başına inen / çıkan bayt.
        /// Olaylar kendi zaman damgasına göre ayrılır: teslim gecikmesi trafiği yan saniyeye kaydırmaz.
        /// </summary>
        public async Task<Dictionary<uint, (long Down, long Up)>> TakeUntilAsync(long cut, CancellationToken token)
        {
            lock (_lock) _cut = cut;
            await Task.Delay(DeliveryDelayMs, token);
            QueryLost();
            lock (_lock)
            {
                var taken = _counts;
                _counts = _next;
                _next = new(taken.Count);
                _cut = long.MaxValue;
                return taken;
            }
        }

        private void QueryLost()
        {
            IntPtr props = AllocProperties();
            try
            {
                if (ControlTraceW(_session, null, props, 0) == 0)
                    EventsLost = (uint)Marshal.ReadInt32(props, 88) + (long)(uint)Marshal.ReadInt32(props, 100);
            }
            finally { Marshal.FreeHGlobal(props); }
        }

        private void OnEvent(IntPtr record)
        {
            // EVENT_RECORD (x64): TimeStamp @16, EventDescriptor.Id @40, UserDataLength @86, UserData @96
            ushort id = (ushort)Marshal.ReadInt16(record, 40);
            int length = (ushort)Marshal.ReadInt16(record, 86);
            IntPtr data = Marshal.ReadIntPtr(record, 96);
            if (data == IntPtr.Zero || length < 16) return;

            Span<byte> buffer = stackalloc byte[40];
            length = Math.Min(length, buffer.Length) & ~7;
            for (int i = 0; i < length; i += 8)
                BitConverter.TryWriteBytes(buffer[i..], Marshal.ReadInt64(data, i));

            if (!NetworkEvent.TryParse(id, buffer[..length], out uint pid, out uint size, out bool send)) return;
            long time = Marshal.ReadInt64(record, 16);
            lock (_lock)
            {
                ref var c = ref CollectionsMarshal.GetValueRefOrAddDefault(time < _cut ? _counts : _next, pid, out _);
                if (send) c.Up += size; else c.Down += size;
            }
        }

        private void Enable()
        {
            // Yalnızca gönderme / alma olayları: diğerlerini Windows hiç üretmesin (daha az yük)
            var ids = NetworkEvent.Ids;
            int filterSize = 4 + ids.Length * 2;
            IntPtr filter = Alloc(filterSize), descriptor = Alloc(16), parameters = Alloc(48);
            try
            {
                Marshal.WriteByte(filter, 0, 1);               // FilterIn
                Marshal.WriteInt16(filter, 2, (short)ids.Length);
                for (int i = 0; i < ids.Length; i++) Marshal.WriteInt16(filter, 4 + i * 2, (short)ids[i]);
                Marshal.WriteInt64(descriptor, 0, filter.ToInt64());
                Marshal.WriteInt32(descriptor, 8, filterSize);
                Marshal.WriteInt32(descriptor, 12, unchecked((int)0x80000200));   // EVENT_FILTER_TYPE_EVENT_ID
                Marshal.WriteInt32(parameters, 0, 2);          // ENABLE_TRACE_PARAMETERS_VERSION_2
                Marshal.WriteIntPtr(parameters, 32, descriptor);
                Marshal.WriteInt32(parameters, 40, 1);
                Guid provider = Provider;
                Check(EnableTraceEx2(_session, ref provider, 1, 4, 0x30, 0, 0, parameters));   // IPv4 | IPv6
            }
            finally
            {
                Marshal.FreeHGlobal(parameters);
                Marshal.FreeHGlobal(descriptor);
                Marshal.FreeHGlobal(filter);
            }
        }

        /// <summary>Warden çökerse oturum Windows'ta açık kalır; modül kapalı olsa da açılışta temizlenir.</summary>
        public static void StopOrphan()
        {
            IntPtr props = AllocProperties();
            try { ControlTraceW(0, SessionName, props, 1); }
            finally { Marshal.FreeHGlobal(props); }
        }

        public void Dispose()
        {
            if (_logFile == IntPtr.Zero) return;
            StopOrphan();
            CloseTrace(_trace);
            if (_thread.Join(3000)) FreeLogFile();   // hâlâ çalışıyorsa belleği elinden alma
            _logFile = IntPtr.Zero;
        }

        private void FreeLogFile()
        {
            if (_logFile == IntPtr.Zero) return;
            Marshal.FreeHGlobal(Marshal.ReadIntPtr(_logFile, 8));
            Marshal.FreeHGlobal(_logFile);
            _logFile = IntPtr.Zero;
        }

        // EVENT_TRACE_PROPERTIES (120 bayt) + oturum ve dosya adı için yer
        private static IntPtr AllocProperties()
        {
            const int size = 120 + 2 * 2 * 1024;
            IntPtr props = Alloc(size);
            Marshal.WriteInt32(props, 0, size);
            Marshal.WriteInt32(props, 44, 0x20000);            // WNODE_FLAG_TRACED_GUID
            Marshal.WriteInt32(props, 112, 120 + 2 * 1024);    // LogFileNameOffset
            Marshal.WriteInt32(props, 116, 120);               // LoggerNameOffset
            return props;
        }

        private static IntPtr Alloc(int size)
        {
            IntPtr p = Marshal.AllocHGlobal(size);
            Marshal.Copy(new byte[size], 0, p, size);
            return p;
        }

        private static void Check(int error)
        {
            if (error != 0) throw new Win32Exception(error);
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void EventRecordCallback(IntPtr record);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int StartTraceW(out ulong session, string name, IntPtr properties);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int ControlTraceW(ulong session, string? name, IntPtr properties, uint control);
        [DllImport("advapi32.dll")]
        private static extern int EnableTraceEx2(ulong session, ref Guid provider, uint control, byte level,
                                                 ulong matchAny, ulong matchAll, uint timeout, IntPtr parameters);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern ulong OpenTraceW(IntPtr logFile);
        [DllImport("advapi32.dll")]
        private static extern int ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")]
        private static extern int CloseTrace(ulong handle);
    }
}
