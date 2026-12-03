using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Warden
{
    /// <summary>
    /// A USB device's port on its hub is power-cycled from software, which is the same as unplugging the device and
    /// plugging it back in. The HyperX dongle sometimes stops answering battery queries (seen after a PC boot and after
    /// the headset is switched off and on) until it is replugged. This needs administrator rights, which Warden has.
    /// </summary>
    public static class UsbPortCycler
    {
        private static readonly Guid UsbHubInterface = new("f18a0e88-c30c-11d0-8815-00a0c906bed8");
        private const uint IOCTL_USB_HUB_CYCLE_PORT = 0x220444;

        /// <summary>
        /// Walks up from a HID interface path to the USB device whose instance ID starts with <paramref name="usbIdPrefix"/>
        /// (e.g. "USB\VID_03F0&amp;PID_06BE\"), then cycles that device's port. The result is null on success, or the reason it failed.
        /// </summary>
        public static string? CycleDeviceOf(string hidInterfacePath, string usbIdPrefix)
        {
            string? hidId = InterfaceInstanceId(hidInterfacePath);
            if (hidId == null) return "instance id not found";
            if (CM_Locate_DevNodeW(out uint node, hidId, 0) != 0) return "devnode not found";

            // HID collection → USB interface (MI_xx) → composite USB device
            uint device = 0;
            for (int i = 0; i < 4 && CM_Get_Parent(out uint parent, node, 0) == 0; i++)
            {
                node = parent;
                if (DeviceId(node)?.StartsWith(usbIdPrefix, StringComparison.OrdinalIgnoreCase) == true) { device = node; break; }
            }
            if (device == 0) return "USB device not found";

            uint? port = DevNodeUInt32(device, DevpkeyDeviceAddress);
            if (port is null or 0) return "port number not found";
            if (CM_Get_Parent(out uint hub, device, 0) != 0) return "hub not found";
            string? hubPath = HubInterfacePath(DeviceId(hub));
            if (hubPath == null) return "hub interface not found";

            using var h = CreateFile(hubPath, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) return $"hub open failed ({Marshal.GetLastWin32Error()})";
            var buf = new byte[8];   // USB_CYCLE_PORT_PARAMS { ULONG ConnectionIndex; ULONG StatusReturned; }
            BitConverter.GetBytes(port.Value).CopyTo(buf, 0);
            if (!DeviceIoControl(h, IOCTL_USB_HUB_CYCLE_PORT, buf, buf.Length, buf, buf.Length, out _, IntPtr.Zero))
                return $"cycle failed ({Marshal.GetLastWin32Error()})";
            return null;
        }

        // ── CfgMgr32 ────────────────────────────────────────────────────────────

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVPROPKEY { public Guid fmtid; public uint pid; }

        private static readonly DEVPROPKEY DevpkeyInstanceId = new() { fmtid = new("78c34fc8-104a-4aca-9ea4-524d52996e57"), pid = 256 };
        private static readonly DEVPROPKEY DevpkeyDeviceAddress = new() { fmtid = new("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 30 };

        private static string? InterfaceInstanceId(string interfacePath)
        {
            var key = DevpkeyInstanceId;
            uint size = 0;
            CM_Get_Device_Interface_PropertyW(interfacePath, ref key, out _, null, ref size, 0);
            if (size == 0) return null;
            var buf = new byte[size];
            if (CM_Get_Device_Interface_PropertyW(interfacePath, ref key, out _, buf, ref size, 0) != 0) return null;
            return System.Text.Encoding.Unicode.GetString(buf).TrimEnd('\0');
        }

        private static string? DeviceId(uint node)
        {
            var buf = new char[512];
            return CM_Get_Device_IDW(node, buf, buf.Length, 0) == 0 ? new string(buf).TrimEnd('\0') : null;
        }

        private static uint? DevNodeUInt32(uint node, DEVPROPKEY key)
        {
            var buf = new byte[4];
            uint size = 4;
            return CM_Get_DevNode_PropertyW(node, ref key, out _, buf, ref size, 0) == 0 && size == 4
                ? BitConverter.ToUInt32(buf, 0) : null;
        }

        private static string? HubInterfacePath(string? hubId)
        {
            if (hubId == null) return null;
            var guid = UsbHubInterface;
            if (CM_Get_Device_Interface_List_SizeW(out uint len, ref guid, hubId, 0) != 0 || len <= 1) return null;
            var buf = new char[len];
            if (CM_Get_Device_Interface_ListW(ref guid, hubId, buf, len, 0) != 0) return null;
            string first = new string(buf).Split('\0')[0];
            return first.Length > 0 ? first : null;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_PropertyW(string path, ref DEVPROPKEY key, out uint type, byte[]? buf, ref uint size, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_Parent(out uint parent, uint node, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_IDW(uint node, char[] buf, int len, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_DevNode_PropertyW(uint node, ref DEVPROPKEY key, out uint type, byte[] buf, ref uint size, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_List_SizeW(out uint len, ref Guid guid, string deviceId, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string deviceId, char[] buf, uint len, uint flags);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inLen, byte[] outBuf, int outLen, out int returned, IntPtr overlapped);
    }
}
