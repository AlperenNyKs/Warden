using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Warden
{
    /// <summary>
    /// Kablosuz kulaklık/fare pil seviyesini dongle'a doğrudan HID raporu göndererek okur (NGENUITY / ATK yazılımı gerekmez).
    /// Desteklenen protokoller Core/DeviceBattery içinde.
    /// </summary>
    public static class DeviceBatteryService
    {
        private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(1);

        /// <summary>Takılı desteklenen cihazları sorgular. Dongle yoksa cihaz listede olmaz; varsa ama yanıt yoksa Percent null.</summary>
        public static async Task<List<BatteryReading>> ReadAllAsync()
        {
            var result = new List<BatteryReading>();
            var hyperX = new List<HidInterface>();
            var atk = new List<HidInterface>();
            foreach (var hid in HidInterface.Enumerate())
            {
                if (hid.VendorId == DeviceBattery.HyperXVendorId &&
                    Array.IndexOf(DeviceBattery.HyperXCloud3SProductIds, hid.ProductId) >= 0 &&
                    hid.UsagePage == DeviceBattery.HyperXUsagePage && hid.Usage == DeviceBattery.HyperXUsage)
                    hyperX.Add(hid);
                else if (hid.VendorId == DeviceBattery.AtkVendorId &&
                         hid.UsagePage == DeviceBattery.AtkUsagePage && hid.Usage == DeviceBattery.AtkUsage)
                    atk.Add(hid);
            }

            if (hyperX.Count > 0) result.Add(await ReadHyperXAsync(hyperX[0]).ConfigureAwait(false));

            // ATK fare kabloyla takılıyken kendisi de ayrı bir PID ile görünür: yanıt veren ilk arayüz yeterli
            if (atk.Count > 0)
            {
                BatteryReading? mouse = null;
                foreach (var hid in atk)
                {
                    mouse = await ReadAtkAsync(hid).ConfigureAwait(false);
                    if (mouse.Percent != null) break;
                }
                result.Add(mouse!);
            }
            return result;
        }

        /// <summary>
        /// Software replug of the HyperX dongle: it sometimes stops answering until it is replugged. The result is null
        /// on success, otherwise the reason it failed. Audio drops for a second or two while the dongle comes back.
        /// </summary>
        public static string? ResetHyperXDongle()
        {
            foreach (var hid in HidInterface.Enumerate())
            {
                if (hid.VendorId != DeviceBattery.HyperXVendorId ||
                    Array.IndexOf(DeviceBattery.HyperXCloud3SProductIds, hid.ProductId) < 0) continue;
                return UsbPortCycler.CycleDeviceOf(hid.Path, $@"USB\VID_{hid.VendorId:X4}&PID_{hid.ProductId:X4}\");
            }
            return "dongle not found";
        }

        private static async Task<BatteryReading> ReadHyperXAsync(HidInterface hid)
        {
            string name = hid.ProductName ?? "HyperX Cloud III S Wireless";
            using var dev = HidDeviceStream.TryOpen(hid.Path);
            if (dev == null) return new BatteryReading(BatteryDeviceKind.Headset, name, null, false);

            int? level = await dev.QueryAsync(DeviceBattery.HyperXRequest(DeviceBattery.HyperXCmdBattery),
                r => DeviceBattery.ParseHyperXReply(r, DeviceBattery.HyperXCmdBattery)).ConfigureAwait(false);
            if (level is null or > 100)   // 0xFF: kulaklık kapalı / bağlı değil
                return new BatteryReading(BatteryDeviceKind.Headset, name, null, false);

            int? state = await dev.QueryAsync(DeviceBattery.HyperXRequest(DeviceBattery.HyperXCmdCharging),
                r => DeviceBattery.ParseHyperXReply(r, DeviceBattery.HyperXCmdCharging)).ConfigureAwait(false);
            return new BatteryReading(BatteryDeviceKind.Headset, name, level, state is 1 or 2); // 2 = dolu (kablo takılı)
        }

        private static async Task<BatteryReading> ReadAtkAsync(HidInterface hid)
        {
            // Dongle'ın ürün adı genel ("Wireless mouse 8k dongle-H"): marka adını göster
            string name = Loc.Get("BatteryAtkMouse");
            using var dev = HidDeviceStream.TryOpen(hid.Path);
            if (dev == null) return new BatteryReading(BatteryDeviceKind.Mouse, name, null, false);

            var reply = await dev.QueryAsync(DeviceBattery.AtkRequest(DeviceBattery.AtkCmdBattery),
                r => DeviceBattery.ParseAtkBattery(r)).ConfigureAwait(false);
            return new BatteryReading(BatteryDeviceKind.Mouse, name, reply?.Percent, reply?.Charging ?? false);
        }

        // ── HID erişimi ──────────────────────────────────────────────────────────

        private sealed class HidDeviceStream : IDisposable
        {
            private readonly SafeFileHandle _handle;
            private readonly FileStream _stream;
            private readonly int _inputLength;

            private HidDeviceStream(SafeFileHandle handle, int inputLength)
            {
                _handle = handle;
                _inputLength = inputLength;
                _stream = new FileStream(handle, FileAccess.ReadWrite, 0, isAsync: true);
            }

            public static HidDeviceStream? TryOpen(string path)
            {
                var h = Native.CreateFile(path, Native.GENERIC_READ | Native.GENERIC_WRITE, Native.FILE_SHARE_READ_WRITE,
                    IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                if (h.IsInvalid) { h.Dispose(); return null; }
                var caps = Native.GetCaps(h);
                if (caps == null || caps.Value.InputReportByteLength == 0) { h.Dispose(); return null; }
                return new HidDeviceStream(h, caps.Value.InputReportByteLength);
            }

            /// <summary>İsteği output raporu olarak gönderir, parse null olmayan bir değer döndürene kadar (en çok 1 sn) okur.</summary>
            public async Task<T?> QueryAsync<T>(byte[] request, Func<byte[], T?> parse)
            {
                using var cts = new CancellationTokenSource(ReplyTimeout);
                var buf = new byte[_inputLength];
                try
                {
                    // Senkron HidD_SetOutputReport yerine overlapped yazma: kulaklık bağlanırken/uyanırken
                    // dongle isteği bekletirse zaman aşımıyla iptal edilir, sorgu takılı kalmaz.
                    await _stream.WriteAsync(request.AsMemory(), cts.Token).ConfigureAwait(false);
                    while (true)
                    {
                        int n = await _stream.ReadAsync(buf.AsMemory(), cts.Token).ConfigureAwait(false);
                        if (n <= 0) return default;
                        var value = parse(buf);
                        if (value != null) return value;
                    }
                }
                catch (OperationCanceledException) { return default; }
                catch (IOException) { return default; }   // cihaz sorgu sırasında çıkarıldı
            }

            public void Dispose()
            {
                _stream.Dispose();
                _handle.Dispose();
            }
        }

        private sealed record HidInterface(string Path, ushort VendorId, ushort ProductId, ushort UsagePage, ushort Usage, string? ProductName)
        {
            public static List<HidInterface> Enumerate()
            {
                var list = new List<HidInterface>();
                foreach (var path in Native.EnumerateHidPaths())
                {
                    // Önce yoldan VID'i ele: ilgisiz cihazları (klavye, touchpad...) hiç açma
                    string lower = path.ToLowerInvariant();
                    if (!lower.Contains("vid_03f0") && !lower.Contains("vid_373b")) continue;

                    // Erişim hakkı istemeden açmak öznitelik/caps okumaya yeter (fare/klavye koleksiyonları dahil)
                    using var h = Native.CreateFile(path, 0, Native.FILE_SHARE_READ_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
                    if (h.IsInvalid) continue;
                    var attr = new Native.HIDD_ATTRIBUTES { Size = Marshal.SizeOf<Native.HIDD_ATTRIBUTES>() };
                    if (!Native.HidD_GetAttributes(h, ref attr)) continue;
                    var caps = Native.GetCaps(h);
                    if (caps == null) continue;
                    list.Add(new HidInterface(path, attr.VendorID, attr.ProductID, caps.Value.UsagePage, caps.Value.Usage,
                        Native.GetProductString(h)));
                }
                return list;
            }
        }

        private static class Native
        {
            public const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
            public const uint FILE_SHARE_READ_WRITE = 3, OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;

            [StructLayout(LayoutKind.Sequential)]
            public struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID, ProductID, VersionNumber; }

            [StructLayout(LayoutKind.Sequential)]
            public struct HIDP_CAPS
            {
                public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
                [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
                public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                    NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
                    NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

            [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
            [DllImport("hid.dll")] public static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES attr);
            [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
            [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr data);
            [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, out HIDP_CAPS caps);
            [DllImport("hid.dll")] private static extern bool HidD_GetProductString(SafeFileHandle h, byte[] buffer, int length);

            [DllImport("setupapi.dll", SetLastError = true)]
            private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr parent, int flags);
            [DllImport("setupapi.dll", SetLastError = true)]
            private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid classGuid, int index, ref SP_DEVICE_INTERFACE_DATA data);
            [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr devInfo);
            [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

            private const int DIGCF_PRESENT = 0x02, DIGCF_DEVICEINTERFACE = 0x10;
            private static readonly IntPtr InvalidSet = new(-1);

            public static List<string> EnumerateHidPaths()
            {
                var paths = new List<string>();
                HidD_GetHidGuid(out var guid);
                var set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
                if (set == InvalidSet) return paths;
                try
                {
                    var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                    for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
                    {
                        SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int required, IntPtr.Zero);
                        if (required <= 0) continue;
                        var detail = Marshal.AllocHGlobal(required);
                        try
                        {
                            // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize: 64 bit'te 8 (DWORD + hizalama), 32 bit'te 6
                            Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                            if (SetupDiGetDeviceInterfaceDetail(set, ref data, detail, required, out _, IntPtr.Zero))
                            {
                                var path = Marshal.PtrToStringUni(detail + 4);
                                if (!string.IsNullOrEmpty(path)) paths.Add(path);
                            }
                        }
                        finally { Marshal.FreeHGlobal(detail); }
                    }
                }
                finally { SetupDiDestroyDeviceInfoList(set); }
                return paths;
            }

            public static HIDP_CAPS? GetCaps(SafeFileHandle h)
            {
                if (!HidD_GetPreparsedData(h, out var data)) return null;
                try { return HidP_GetCaps(data, out var caps) == 0x00110000 ? caps : null; } // HIDP_STATUS_SUCCESS
                finally { HidD_FreePreparsedData(data); }
            }

            public static string? GetProductString(SafeFileHandle h)
            {
                var buf = new byte[256];
                if (!HidD_GetProductString(h, buf, buf.Length)) return null;
                var s = System.Text.Encoding.Unicode.GetString(buf).TrimEnd('\0').Trim();
                return s.Length > 0 ? s : null;
            }
        }
    }
}
