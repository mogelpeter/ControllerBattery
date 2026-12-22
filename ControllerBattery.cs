// ControllerBattery (Windows) - tray icons showing game controller battery levels. Shared logic: Core.cs.
// Sources (auto-detected, polled every 30 s and on device changes):
//   * Sony DualSense / DualSense Edge / DualShock 4 (USB + Bluetooth) - raw HID input report, 10% steps
//   * Bluetooth controllers that report battery to Windows (e.g. Xbox over BT) - exact %
//   * XInput wireless controllers (Xbox wireless adapter / dongle) - 4 coarse levels
// Build: build.bat (uses the .NET Framework csc, C# 5).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace ControllerBattery
{
    static class Native
    {
        public const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        const uint FILE_SHARE_RW = 3, OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;

        [StructLayout(LayoutKind.Sequential)]
        public struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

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
        public struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        public struct DEVPROPKEY { public Guid fmtid; public int pid; public DEVPROPKEY(string g, int p) { fmtid = new Guid(g); pid = p; } }

        [StructLayout(LayoutKind.Sequential)]
        public struct XINPUT_STATE { public uint PacketNumber; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }

        [StructLayout(LayoutKind.Sequential)]
        public struct XINPUT_BATTERY_INFORMATION { public byte BatteryType; public byte BatteryLevel; }

        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
        [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr pd);
        [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr pd);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr pd, out HIDP_CAPS caps);
        [DllImport("hid.dll")] public static extern bool HidD_GetSerialNumberString(SafeFileHandle h, byte[] buf, int len);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevs(ref Guid g, string enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, int idx, ref SP_DEVICE_INTERFACE_DATA d);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int required, IntPtr devInfo);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List_Size(out int len, string filter, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List(string filter, char[] buf, int len, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] public static extern int CM_Locate_DevNode(out int inst, string id, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_Property(int inst, ref DEVPROPKEY key, out int type, byte[] buf, ref int size, int flags);

        [DllImport("xinput1_4.dll")] public static extern int XInputGetState(int idx, out XINPUT_STATE s);
        [DllImport("xinput1_4.dll")] public static extern int XInputGetBatteryInformation(int idx, byte devType, out XINPUT_BATTERY_INFORMATION b);
        // Undocumented XInputGetCapabilitiesEx (also used by SDL): 32-byte struct, vendor ID at 20, product ID at 22.
        [DllImport("xinput1_4.dll", EntryPoint = "#108")] public static extern int XInputGetCapabilitiesEx(int one, int idx, int flags, byte[] caps);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, IntPtr buf, int len, IntPtr read, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr ov, out int n, bool wait);
        [DllImport("kernel32.dll")] static extern bool CancelIoEx(SafeFileHandle h, IntPtr ov);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateEvent(IntPtr sa, bool manual, bool initial, string name);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, int ms);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("kernel32.dll")] public static extern IntPtr GetStdHandle(int n);
        [DllImport("kernel32.dll")] public static extern bool AttachConsole(int pid);

        public static SafeFileHandle Open(string path, uint access)
        {
            return CreateFile(path, access, FILE_SHARE_RW, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        }

        public static List<string> HidPaths()
        {
            var list = new List<string>();
            Guid g;
            HidD_GetHidGuid(out g);
            IntPtr set = SetupDiGetClassDevs(ref g, null, IntPtr.Zero, 0x2 | 0x10); // DIGCF_PRESENT | DIGCF_DEVICEINTERFACE
            if (set == new IntPtr(-1)) return list;
            try
            {
                var d = new SP_DEVICE_INTERFACE_DATA();
                d.cbSize = Marshal.SizeOf(d);
                for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d); i++)
                {
                    int req;
                    SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out req, IntPtr.Zero);
                    if (req <= 0) continue;
                    IntPtr buf = Marshal.AllocHGlobal(req);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(set, ref d, buf, req, out req, IntPtr.Zero))
                            list.Add(Marshal.PtrToStringUni(buf + 4));
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return list;
        }

        public static bool GetCaps(SafeFileHandle h, out HIDP_CAPS caps)
        {
            caps = new HIDP_CAPS();
            IntPtr pd;
            if (!HidD_GetPreparsedData(h, out pd)) return false;
            try { return HidP_GetCaps(pd, out caps) == 0x110000; }
            finally { HidD_FreePreparsedData(pd); }
        }

        public static string GetSerial(SafeFileHandle h)
        {
            var buf = new byte[256];
            if (!HidD_GetSerialNumberString(h, buf, buf.Length)) return null;
            string s = Encoding.Unicode.GetString(buf);
            int z = s.IndexOf('\0');
            if (z >= 0) s = s.Substring(0, z);
            return s.Length > 0 ? s : null;
        }

        // Returns bytes read, 0 on timeout, -1 on error.
        public static int ReadReport(SafeFileHandle h, byte[] dest, int timeoutMs)
        {
            int len = dest.Length;
            int ovSize = IntPtr.Size * 3 + 8;
            IntPtr buf = Marshal.AllocHGlobal(len);
            IntPtr ov = Marshal.AllocHGlobal(ovSize);
            IntPtr ev = CreateEvent(IntPtr.Zero, true, false, null);
            try
            {
                for (int i = 0; i < ovSize; i++) Marshal.WriteByte(ov, i, 0);
                Marshal.WriteIntPtr(ov, IntPtr.Size * 2 + 8, ev);
                int n;
                if (!ReadFile(h, buf, len, IntPtr.Zero, ov))
                {
                    if (Marshal.GetLastWin32Error() != 997) return -1; // ERROR_IO_PENDING
                    if (WaitForSingleObject(ev, timeoutMs) != 0)
                    {
                        CancelIoEx(h, ov);
                        GetOverlappedResult(h, ov, out n, true);
                        return 0;
                    }
                }
                if (!GetOverlappedResult(h, ov, out n, false)) return -1;
                Marshal.Copy(buf, dest, 0, Math.Min(n, len));
                return n;
            }
            finally
            {
                CloseHandle(ev);
                Marshal.FreeHGlobal(ov);
                Marshal.FreeHGlobal(buf);
            }
        }

        public static List<string> DeviceIds(string enumerator)
        {
            const int flags = 0x1 | 0x100; // CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT
            int len;
            if (CM_Get_Device_ID_List_Size(out len, enumerator, flags) != 0 || len <= 1) return new List<string>();
            var buf = new char[len];
            if (CM_Get_Device_ID_List(enumerator, buf, len, flags) != 0) return new List<string>();
            return new string(buf).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        public static byte[] GetProp(int inst, DEVPROPKEY key)
        {
            int type, size = 0;
            CM_Get_DevNode_Property(inst, ref key, out type, null, ref size, 0);
            if (size <= 0) return null;
            var b = new byte[size];
            return CM_Get_DevNode_Property(inst, ref key, out type, b, ref size, 0) == 0 ? b : null;
        }

        public static string GetPropString(int inst, DEVPROPKEY key)
        {
            byte[] b = GetProp(inst, key);
            return b == null ? null : Encoding.Unicode.GetString(b).TrimEnd('\0');
        }
    }

    // DualSense, DualSense Edge, DualShock 4 via raw HID.
    static class Sony
    {
        const string BtHidGuid = "00001124-0000-1000-8000-00805f9b34fb";
        // BT controllers send short reports without battery until a feature report is read; done once per connection.
        static readonly HashSet<string> primed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        class FeatureIo : IFeatureIo
        {
            readonly SafeFileHandle h;
            public FeatureIo(SafeFileHandle h) { this.h = h; }
            public bool SetFeature(byte[] b) { return Native.HidD_SetFeature(h, b, b.Length); }
            public bool GetFeature(byte[] b) { return Native.HidD_GetFeature(h, b, b.Length); }
        }

        public static void Poll(List<Reading> list, bool precise)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in Native.HidPaths())
            {
                if (path.IndexOf("054c", StringComparison.OrdinalIgnoreCase) < 0) continue;
                ushort pid;
                string serial;
                using (var h0 = Native.Open(path, 0))
                {
                    if (h0.IsInvalid) continue;
                    var a = new Native.HIDD_ATTRIBUTES();
                    a.Size = Marshal.SizeOf(a);
                    if (!Native.HidD_GetAttributes(h0, ref a) || a.VendorID != 0x054C) continue;
                    pid = a.ProductID;
                    serial = Native.GetSerial(h0); // works even while another app has the controller exclusively
                }
                if (!SonyProtocol.IsDualSense(pid) && !SonyProtocol.IsDualShock4(pid)) continue;
                seen.Add(path);
                Reading r = ReadOne(path, serial, pid, path.IndexOf(BtHidGuid, StringComparison.OrdinalIgnoreCase) >= 0, precise);
                if (r != null) list.Add(r);
            }
            primed.IntersectWith(seen);
        }

        // Reading the calibration report switches a Bluetooth controller to full reports.
        static void Prime(SafeFileHandle h, string path, int featureLength)
        {
            if (featureLength <= 0) return;
            var f = new byte[featureLength];
            f[0] = 0x05;
            if (Native.HidD_GetFeature(h, f, f.Length)) primed.Add(path);
        }

        static Reading ReadOne(string path, string serial, ushort pid, bool bt, bool precise)
        {
            var r = new Reading();
            r.Key = serial != null ? "sony:" + serial : path;
            r.Name = SonyProtocol.NameOf(pid);
            r.Link = bt ? "Bluetooth" : (SonyProtocol.IsDongle(pid) ? "Wireless adapter" : "USB");

            SafeFileHandle h = Native.Open(path, Native.GENERIC_READ | Native.GENERIC_WRITE);
            if (h.IsInvalid) { h.Dispose(); h = Native.Open(path, Native.GENERIC_READ); }
            if (h.IsInvalid) { h.Dispose(); r.Note = "in use exclusively by another app"; return r; }
            using (h)
            {
                Native.HIDP_CAPS caps;
                if (!Native.GetCaps(h, out caps)) { r.Note = "unreadable"; return r; }
                if (bt && !primed.Contains(path)) Prime(h, path, caps.FeatureReportByteLength);

                var buf = new byte[Math.Max((int)caps.InputReportByteLength, SonyProtocol.BtReportLength)];
                bool fallback = false, silent = true, retried = false;
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (timer.ElapsedMilliseconds < 1500)
                {
                    int n = Native.ReadReport(h, buf, 500);
                    if (n < 0) break;
                    if (n > 0) silent = false;
                    ParseResult p = SonyProtocol.ParseInput(r, buf, n, pid, bt);
                    if (p == ParseResult.NoController) return null;
                    // Dongle with no controller paired: sticks read 0 instead of centred.
                    if (p == ParseResult.Ok && SonyProtocol.IsDongle(pid) && buf[1] == 0 && buf[2] == 0 && buf[3] == 0 && buf[4] == 0) return null;
                    if (p == ParseResult.BadChecksum) { fallback = true; continue; } // damaged in transit, or a clone without CRC
                    if (p != ParseResult.Ok)
                    {
                        // Short report although already primed: the controller has reconnected since the last poll.
                        if (bt && n > 0 && !retried) { retried = true; Prime(h, path, caps.FeatureReportByteLength); }
                        continue;
                    }
                    if (precise && SonyProtocol.IsDualSense(pid) && r.State == ChargeState.Discharging)
                        r.Millivolts = SonyProtocol.ReadMillivolts(new FeatureIo(h), bt, caps.FeatureReportByteLength);
                    return r;
                }
                if (fallback) return r;
                primed.Remove(path);
                if (bt && silent) return null; // switched off, Windows just hasn't removed the device yet
                r.Note = "no battery data";
                return r;
            }
        }
    }

    // Bluetooth devices whose battery level Windows knows (Xbox controllers over BT, some others).
    static class BluetoothProps
    {
        static Native.DEVPROPKEY BatteryKey = new Native.DEVPROPKEY("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
        static Native.DEVPROPKEY ConnectedKey = new Native.DEVPROPKEY("83DA6326-97A6-4088-9453-A1923F573B29", 15);
        static Native.DEVPROPKEY FriendlyNameKey = new Native.DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
        static Native.DEVPROPKEY DeviceDescKey = new Native.DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 2);

        class Cached
        {
            public int Value = -1, Fails;
            public bool Settling; // just connected, the live value isn't plausible yet
            public System.Diagnostics.Stopwatch Age;
            public System.Diagnostics.Stopwatch Joined; // time since connecting, null if connected before the app started
        }
        const int LiveMaxAgeMs = 60000; // the level changes over minutes; don't wake the radio on every poll
        static readonly Dictionary<string, Cached> live = new Dictionary<string, Cached>();

        // Connected controllers with the time since they connected; null before the first look.
        static Dictionary<string, System.Diagnostics.Stopwatch> joined;
        static readonly object joinedLock = new object();

        static void Track(ICollection<string> ids)
        {
            lock (joinedLock)
            {
                bool first = joined == null;
                if (first) joined = new Dictionary<string, System.Diagnostics.Stopwatch>();
                foreach (string gone in joined.Keys.Where(k => !ids.Contains(k)).ToList()) joined.Remove(gone);
                foreach (string id in ids)
                    if (!joined.ContainsKey(id)) joined[id] = first ? null : System.Diagnostics.Stopwatch.StartNew();
            }
        }

        // Failed reads (common right after connecting) are not cached but retried on the next poll.
        static Cached Live(string id, int known, bool force)
        {
            System.Diagnostics.Stopwatch since;
            lock (joinedLock) joined.TryGetValue(id, out since);
            Cached c;
            if (!live.TryGetValue(id, out c) || c.Joined != since) live[id] = c = new Cached { Joined = since };
            if (!force && c.Value >= 0 && c.Age.ElapsedMilliseconds < LiveMaxAgeMs) return c;
            c.Value = Gatt.ReadBattery(id);
            c.Fails = c.Value >= 0 ? 0 : c.Fails + 1;
            c.Settling = c.Value >= 0 && since != null && !FreshConnection.Trust(c.Value, known, since.ElapsedMilliseconds);
            if (c.Settling) c.Value = -1;
            c.Age = System.Diagnostics.Stopwatch.StartNew();
            return c;
        }

        // Connected Bluetooth controllers as one string, to notice changes. Only asks Windows, no radio traffic.
        public static string ConnectedIds()
        {
            List<string> ids = FindConnected();
            Track(ids);
            return string.Join("|", ids);
        }

        static List<string> FindConnected()
        {
            var ids = new List<string>();
            foreach (string en in new[] { "BTHLE", "BTHENUM" })
                foreach (string id in Native.DeviceIds(en))
                {
                    int inst;
                    if (Native.CM_Locate_DevNode(out inst, id, 0) != 0) continue;
                    byte[] con = Native.GetProp(inst, ConnectedKey);
                    if (con == null || con.Length < 1 || con[0] == 0) continue;
                    if (GamepadNames.Matches(Native.GetPropString(inst, FriendlyNameKey) ?? Native.GetPropString(inst, DeviceDescKey))) ids.Add(id);
                }
            return ids;
        }

        public static void Poll(List<Reading> list, bool force)
        {
            Track(FindConnected());
            var seen = new HashSet<string>();
            foreach (string en in new[] { "BTHLE", "BTHENUM" })
                foreach (string id in Native.DeviceIds(en))
                {
                    int inst;
                    if (Native.CM_Locate_DevNode(out inst, id, 0) != 0) continue;
                    byte[] bat = Native.GetProp(inst, BatteryKey);
                    if (bat == null || bat.Length < 1) continue;
                    byte[] con = Native.GetProp(inst, ConnectedKey);
                    if (con == null || con.Length < 1 || con[0] == 0) continue;
                    string name = Native.GetPropString(inst, FriendlyNameKey) ?? Native.GetPropString(inst, DeviceDescKey);
                    if (!GamepadNames.Matches(name)) continue;
                    var r = new Reading();
                    r.Key = "bt:" + id;
                    r.Name = name;
                    r.Link = "Bluetooth";
                    // Windows' property is a cached copy; ask the controller itself when it's a BLE device.
                    Cached now = en == "BTHLE" ? Live(id, bat[0], force) : null;
                    r.Percent = Math.Min(now != null && now.Value >= 0 ? now.Value : (int)bat[0], 100);
                    r.Provisional = now != null && (now.Settling || now.Fails > 0 && now.Fails <= 3); // Windows' copy may be from the last session
                    seen.Add(id);
                    list.Add(r);
                }
            foreach (string gone in live.Keys.Where(k => !seen.Contains(k)).ToList()) live.Remove(gone); // read fresh after a reconnect
        }
    }

    // Direct, uncached read of the BLE Battery Service (0x180F / 0x2A19).
    static class Gatt
    {
        static readonly Regex Addr = new Regex(@"DEV_([0-9A-F]{12})", RegexOptions.IgnoreCase);

        static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            var t = op.AsTask();
            if (!t.Wait(3000)) throw new TimeoutException();
            return t.Result;
        }

        public static int ReadBattery(string deviceId)
        {
            try
            {
                Match m = Addr.Match(deviceId);
                if (!m.Success) return -1;
                ulong address = Convert.ToUInt64(m.Groups[1].Value, 16);
                using (var dev = Wait(Windows.Devices.Bluetooth.BluetoothLEDevice.FromBluetoothAddressAsync(address)))
                {
                    if (dev == null) return -1;
                    var sr = Wait(dev.GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Cached));
                    if (sr.Status != GattCommunicationStatus.Success) return -1;
                    int result = -1;
                    foreach (var svc in sr.Services)
                        using (svc)
                        {
                            if (result >= 0) continue;
                            var cr = Wait(svc.GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel, BluetoothCacheMode.Cached));
                            if (cr.Status != GattCommunicationStatus.Success || cr.Characteristics.Count == 0) continue;
                            var rv = Wait(cr.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached));
                            if (rv.Status != GattCommunicationStatus.Success) continue;
                            byte[] b = rv.Value.ToArray();
                            if (b.Length > 0 && b[0] <= 100) result = b[0];
                        }
                    return result;
                }
            }
            catch { return -1; }
        }
    }

    class RegistryStore : IStore
    {
        const string Root = @"Software\ControllerBattery";
        readonly string path;
        public RegistryStore(string sub) { path = sub == null ? Root : Root + "\\" + sub; }

        public int? Get(string name)
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(path)) return k == null ? null : k.GetValue(name.Replace('\\', '/')) as int?; }
            catch { return null; }
        }

        public void Set(string name, int value)
        {
            try { using (var k = Registry.CurrentUser.CreateSubKey(path)) k.SetValue(name.Replace('\\', '/'), value, RegistryValueKind.DWord); }
            catch { }
        }
    }

    static class Settings
    {
        static readonly RegistryStore store = new RegistryStore(null);
        // Refine the DualSense level with its cell voltage (see VoltageEstimator). Off by default: it uses a factory command.
        public static bool Precise
        {
            get { return store.Get("PreciseDualSense") == 1; }
            set { store.Set("PreciseDualSense", value ? 1 : 0); }
        }
    }

    // XInput wireless controllers (coarse 4-level battery).
    static class XInput
    {
        public static void Poll(List<Reading> list)
        {
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    Native.XINPUT_STATE st;
                    if (Native.XInputGetState(i, out st) != 0) continue;
                    Native.XINPUT_BATTERY_INFORMATION b;
                    if (Native.XInputGetBatteryInformation(i, 0, out b) != 0) continue;
                    if (b.BatteryType == 0 || b.BatteryType == 1) continue; // disconnected / wired (incl. virtual pads)
                    var r = new Reading();
                    r.Key = "xinput:" + i;
                    r.Name = "Xbox controller " + (i + 1);
                    r.Link = "Wireless";
                    r.Level = Math.Min((int)b.BatteryLevel, 3);
                    r.ProductId = ProductId(i);
                    list.Add(r);
                }
                catch (DllNotFoundException) { return; }
                catch (EntryPointNotFoundException) { return; }
            }
        }

        static int ProductId(int idx)
        {
            try
            {
                var caps = new byte[32];
                return Native.XInputGetCapabilitiesEx(1, idx, 0, caps) == 0 && BitConverter.ToUInt16(caps, 20) == 0x045E
                    ? BitConverter.ToUInt16(caps, 22) : 0;
            }
            catch (EntryPointNotFoundException) { return 0; }
        }
    }

    static class Collector
    {
        static readonly Smoother smoother = new Smoother(new RegistryStore("LastLevel"));
        static readonly VoltageEstimator voltage = new VoltageEstimator(new RegistryStore("Voltage"));
        static readonly int[] XboxBtPids = { 0x02E0, 0x02FD, 0x0B05, 0x0B0C, 0x0B13, 0x0B20, 0x0B21, 0x0B22 };

        static readonly Dictionary<string, System.Diagnostics.Stopwatch> xinputSeen = new Dictionary<string, System.Diagnostics.Stopwatch>();

        // force: ignore cached values (user asked for a refresh).
        public static List<Reading> Collect(bool precise, bool force)
        {
            var sony = new List<Reading>();
            var bt = new List<Reading>();
            var xi = new List<Reading>();
            try { Sony.Poll(sony, precise); } catch { }
            try { BluetoothProps.Poll(bt, force); } catch { }
            try { XInput.Poll(xi); } catch { }

            // Xbox controllers on Bluetooth can also show up in XInput; keep the exact BT value instead. Match by
            // product ID so a controller on the wireless adapter isn't dropped; unknown IDs are matched by count.
            int xboxBt = bt.Count(r => r.Name.IndexOf("xbox", StringComparison.OrdinalIgnoreCase) >= 0);
            var twins = xi.Where(r => XboxBtPids.Contains(r.ProductId)).Concat(xi.Where(r => r.ProductId == 0).Reverse());
            foreach (var r in twins.Take(xboxBt).ToList()) xi.Remove(r);
            // Bluetooth controllers whose exact reading isn't there yet; if it never comes, the XInput level counts.
            foreach (string gone in xinputSeen.Keys.Where(k => !xi.Any(r => r.Key == k)).ToList()) xinputSeen.Remove(gone);
            foreach (var r in xi)
            {
                System.Diagnostics.Stopwatch since;
                if (!xinputSeen.TryGetValue(r.Key, out since)) xinputSeen[r.Key] = since = System.Diagnostics.Stopwatch.StartNew();
                r.Provisional = XboxBtPids.Contains(r.ProductId) && since.ElapsedMilliseconds < FreshConnection.SettleMs;
            }

            var all = new List<Reading>();
            var keys = new HashSet<string>();
            foreach (var r in sony.Concat(bt).Concat(xi))
                if (keys.Add(r.Key)) all.Add(r);
            smoother.Apply(all);
            voltage.Apply(all, precise);
            return all;
        }
    }

    static class Autostart
    {
        public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", ValueName = "ControllerBattery";

        public static bool IsEnabled
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(ValueName) != null; }
        }

        public static void Set(bool on, string path = null)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(ValueName, "\"" + (path ?? Application.ExecutablePath) + "\"");
                else k.DeleteValue(ValueName, false);
            }
        }
    }

    class DeviceWatcher : NativeWindow
    {
        readonly Action onChange;
        public DeviceWatcher(Action onChange) { this.onChange = onChange; CreateHandle(new CreateParams()); }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0219) onChange(); // WM_DEVICECHANGE
            base.WndProc(ref m);
        }
    }

    // Self-update from the newest GitHub release (asset: ControllerBattery.exe). The running exe is renamed to
    // ControllerBattery.exe.old (kept for rollback), the new one takes its place and is started with --after <pid>.
    static class Updater
    {
        public static ReleaseInfo Latest; // set when a newer release exists

        static HttpWebRequest Req(string url)
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "ControllerBattery";
            r.Timeout = 15000;
            return r;
        }

        // Returns true if a newer version is available (Latest filled in). Null on network failure.
        public static bool? Check()
        {
            try
            {
                string json;
                using (var resp = Req(ReleaseInfo.ApiUrl).GetResponse())
                using (var rd = new StreamReader(resp.GetResponseStream())) json = rd.ReadToEnd();
                ReleaseInfo info = ReleaseInfo.Parse(json);
                Latest = info != null && info.Url != null && info.IsNewer ? info : null;
                return Latest != null;
            }
            catch { return null; }
        }

        static string Sha256(string file)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var f = File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        }

        // Downloads and swaps the exe, then starts the new one. Returns an error text or null on success.
        public static string Install(ReleaseInfo release)
        {
            string exe = Application.ExecutablePath, nw = exe + ".new", old = exe + ".old";
            try
            {
                using (var resp = Req(release.Url).GetResponse())
                using (var src = resp.GetResponseStream())
                using (var dst = File.Create(nw)) src.CopyTo(dst);
                if (new FileInfo(nw).Length < 50000) throw new IOException("download looks incomplete");
                if (release.Sha256 != null && Sha256(nw) != release.Sha256) throw new IOException("checksum mismatch");
                if (File.Exists(old)) File.Delete(old);
                File.Move(exe, old); // a running exe can be renamed
                try { File.Move(nw, exe); }
                catch { File.Move(old, exe); throw; }
                System.Diagnostics.Process.Start(exe, "--after " + System.Diagnostics.Process.GetCurrentProcess().Id);
                return null;
            }
            catch (Exception e)
            {
                try { if (File.Exists(nw)) File.Delete(nw); } catch { }
                return e.Message;
            }
        }
    }

    // First-run install check: the exe can be started from anywhere (Downloads...). If it is not the installed copy,
    // offer to install it, or to update/start the already installed one. Returns true if this process should exit.
    static class Installer
    {
        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\ControllerBattery"); } }
        public static string Exe { get { return Path.Combine(Dir, "ControllerBattery.exe"); } }

        static Version VersionOf(string path)
        {
            try { var v = new Version(System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion); return new Version(v.Major, v.Minor, Math.Max(v.Build, 0)); }
            catch { return new Version(0, 0, 0); }
        }

        static void StopInstalled()
        {
            int self = System.Diagnostics.Process.GetCurrentProcess().Id;
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("ControllerBattery"))
            {
                try
                {
                    if (p.Id == self) continue;
                    if (string.Equals(p.MainModule.FileName, Exe, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(5000); }
                }
                catch { }
            }
        }

        static void Copy(string from)
        {
            Directory.CreateDirectory(Dir);
            File.Copy(from, Exe, true);
        }

        public static bool Run()
        {
            string me = Application.ExecutablePath;
            if (string.Equals(Path.GetFullPath(me), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase)) return false;
            const string T = "ControllerBattery";
            Version mine = ReleaseInfo.Current;
            try
            {
                if (!File.Exists(Exe))
                {
                    if (MessageBox.Show("ControllerBattery is not installed yet.\nInstall version " + mine + " for your user and start it with Windows?\n\n(No = just run it from here.)",
                        T, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
                    Copy(me); Autostart.Set(true, Exe);
                    System.Diagnostics.Process.Start(Exe);
                    return true;
                }
                Version have = VersionOf(Exe);
                if (mine > have)
                {
                    if (MessageBox.Show("ControllerBattery " + have + " is installed. Update it to " + mine + "?\nThe old version is kept as ControllerBattery.exe.old.",
                        T, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
                    StopInstalled();
                    string old = Exe + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(Exe, old);
                    try { Copy(me); }
                    catch { File.Move(old, Exe); throw; }
                    if (Autostart.IsEnabled) Autostart.Set(true, Exe); // repoint to the installed copy
                    System.Diagnostics.Process.Start(Exe);
                    return true;
                }
                string msg = mine == have ? "ControllerBattery " + have + " is already installed." : "A newer version (" + have + ") is already installed; this one is " + mine + ".";
                if (MessageBox.Show(msg + "\nStart the installed one?\n\n(No = run this copy.)", T, MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return false;
                System.Diagnostics.Process.Start(Exe);
                return true;
            }
            catch (Exception e)
            {
                MessageBox.Show("Install failed: " + e.Message + "\nRunning from here instead.", T, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
    }

    // Copies from before the installer can sit in any folder and be started by a scheduled task, a shortcut or the Run
    // key. An old one that is running holds the single-instance mutex, so the installed copy would quit silently.
    static class OldCopies
    {
        // Stops copies running from elsewhere. Returns false if one could not be stopped (e.g. it runs as administrator).
        public static bool Stop(string installedExe)
        {
            bool ok = true;
            var self = System.Diagnostics.Process.GetCurrentProcess();
            foreach (var p in System.Diagnostics.Process.GetProcesses())
                using (p)
                {
                    try
                    {
                        if (p.Id == self.Id || p.SessionId != self.SessionId) continue;
                        if (!p.ProcessName.StartsWith("ControllerBattery", StringComparison.OrdinalIgnoreCase)) continue;
                    }
                    catch { continue; }
                    try
                    {
                        if (string.Equals(p.MainModule.FileName, installedExe, StringComparison.OrdinalIgnoreCase)) continue;
                        p.Kill();
                        if (!p.WaitForExit(5000)) ok = false;
                    }
                    catch
                    {
                        try { if (!p.HasExited) ok = false; }
                        catch { ok = false; }
                    }
                }
            return ok;
        }

        // Removes their autostart entries; the files stay. Returns how many entries were changed.
        public static int RemoveAutostart(string installedExe)
        {
            int n = 0;
            try { n += CleanRunKey(installedExe); } catch { }
            try { n += CleanStartupFolder(installedExe); } catch { }
            try
            {
                dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                service.Connect();
                n += CleanTasks(service.GetFolder("\\"), installedExe);
            }
            catch { }
            return n;
        }

        static bool IsOld(string command, string installedExe)
        {
            return OldCopy.IsStartedBy(Environment.ExpandEnvironmentVariables(command ?? ""), installedExe);
        }

        static int CleanRunKey(string installedExe)
        {
            int n = 0;
            using (var k = Registry.CurrentUser.OpenSubKey(Autostart.RunKey, true))
            {
                if (k == null) return 0;
                foreach (string name in k.GetValueNames())
                {
                    if (!IsOld(k.GetValue(name) as string, installedExe)) continue;
                    if (name == Autostart.ValueName) Autostart.Set(true, installedExe);
                    else k.DeleteValue(name, false);
                    n++;
                }
            }
            return n;
        }

        static int CleanStartupFolder(string installedExe)
        {
            int n = 0;
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            foreach (string lnk in Directory.GetFiles(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "*.lnk"))
            {
                try
                {
                    string target = shell.CreateShortcut(lnk).TargetPath;
                    if (!IsOld("\"" + target + "\"", installedExe)) continue;
                    File.Delete(lnk);
                    n++;
                }
                catch { }
            }
            return n;
        }

        static int CleanTasks(dynamic folder, string installedExe)
        {
            int n = 0;
            foreach (dynamic task in folder.GetTasks(1)) // 1 = include hidden tasks
            {
                try
                {
                    dynamic actions = task.Definition.Actions;
                    if (actions.Count != 1 || actions[1].Type != 0) continue; // 0 = start a program
                    string path = actions[1].Path;
                    if (!IsOld("\"" + (path ?? "").Trim('"', ' ') + "\"", installedExe)) continue;
                    folder.DeleteTask(task.Name, 0);
                    n++;
                }
                catch { } // created by an administrator: stays, but Stop() still ends what it starts
            }
            foreach (dynamic sub in folder.GetFolders(0))
            {
                try { n += CleanTasks(sub, installedExe); } catch { }
            }
            return n;
        }
    }

    // Windows notifications under the app's own name and icon. All methods return false if Windows refuses.
    static class Toast
    {
        const string AppId = "mogelpeter.ControllerBattery";
        static bool registered;

        // An app without installer/package only needs this per-user key to be a notification sender.
        static void Register()
        {
            if (registered) return;
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ControllerBattery");
            string icon = Path.Combine(dir, "icon.png");
            Directory.CreateDirectory(dir);
            using (var src = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.png"))
                if (!File.Exists(icon) || new FileInfo(icon).Length != src.Length)
                    using (var dst = File.Create(icon)) src.CopyTo(dst);
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppId))
            {
                k.SetValue("DisplayName", "ControllerBattery");
                k.SetValue("IconUri", icon);
            }
            registered = true;
        }

        static string Esc(string s) { return System.Security.SecurityElement.Escape(s); }

        public static bool Show(Notice n)
        {
            Reading r = n.Reading;
            string body;
            if (r.EffectivePercent < 0) body = "<text>" + Esc(n.Text) + "</text>";
            else
            {
                string status = r.State == ChargeState.Charging ? "Charging" : r.State == ChargeState.Full ? "Fully charged" : "Battery";
                string value = r.Percent >= 0 ? r.Percent + "%" : r.BatteryText();
                body = "<progress value=\"" + (r.EffectivePercent / 100.0).ToString(System.Globalization.CultureInfo.InvariantCulture) +
                    "\" valueStringOverride=\"" + Esc(value) + "\" status=\"" + status + "\"/>";
            }
            // The level is soon outdated, so it doesn't stay in the notification centre for long.
            return Send(n.Title, body, ((uint)r.Key.GetHashCode()).ToString("x8"), TimeSpan.FromMinutes(n.Low ? 60 : 5));
        }

        public static bool Show(string title, string text) { return Send(title, "<text>" + Esc(text) + "</text>", "update", null); }

        // A notification replaces the previous one with the same tag.
        static bool Send(string title, string body, string tag, TimeSpan? lifetime)
        {
            try
            {
                Register();
                var xml = new XmlDocument();
                xml.LoadXml("<toast><visual><binding template=\"ToastGeneric\"><text>" + Esc(title) + "</text>" + body + "</binding></visual></toast>");
                var toast = new ToastNotification(xml);
                toast.Tag = tag;
                if (lifetime.HasValue) toast.ExpirationTime = DateTimeOffset.Now + lifetime.Value;
                ToastNotificationManager.CreateToastNotifier(AppId).Show(toast);
                return true;
            }
            catch { return false; }
        }
    }

    class TrayApp : ApplicationContext
    {
        const int SlotCount = 4;
        readonly NotifyIcon[] slots = new NotifyIcon[SlotCount];
        readonly string[] sigs = new string[SlotCount];
        readonly IntPtr[] hicons = new IntPtr[SlotCount];
        readonly List<string> order = new List<string>();
        readonly LowBatteryAlert alert = new LowBatteryAlert();
        readonly ConnectWatcher connects = new ConnectWatcher();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly Control invoker = new Control();
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer btCheck = new System.Windows.Forms.Timer();
        readonly DeviceWatcher watcher;
        List<Reading> current = new List<Reading>();
        int busy;
        bool again; // a device change arrived during a poll
        int followUps; // extra polls after a device change: Windows may mark a device as disconnected only later
        bool updating;
        readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer();
        bool updateNotified;

        public TrayApp()
        {
            invoker.CreateControl();
            menu.Opening += delegate { BuildMenu(); };
            // Icons are created once in fixed order so Windows remembers each slot's "show in taskbar" setting.
            for (int i = 0; i < SlotCount; i++)
            {
                var ni = new NotifyIcon();
                ni.ContextMenuStrip = menu;
                ni.MouseClick += OnClick;
                slots[i] = ni;
            }
            Apply(new List<Reading>());

            updateTimer.Interval = 24 * 3600 * 1000;
            updateTimer.Tick += delegate { CheckUpdate(false); };
            updateTimer.Start();
            CheckUpdate(false);

            poll.Interval = 30000;
            poll.Tick += delegate { Refresh(false); };
            poll.Start();
            debounce.Interval = 1500;
            debounce.Tick += delegate { debounce.Stop(); if (followUps > 0 && --followUps > 0) debounce.Start(); Refresh(false); };
            watcher = new DeviceWatcher(DevicesChanged);
            // Windows sends no device change when a Bluetooth controller is off for only a few seconds.
            string connected = BluetoothProps.ConnectedIds();
            btCheck.Interval = 2000;
            btCheck.Tick += delegate
            {
                string now = BluetoothProps.ConnectedIds();
                if (now == connected) return;
                connected = now;
                DevicesChanged();
            };
            btCheck.Start();
            SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
            Refresh(false);
        }

        void DevicesChanged() { followUps = 4; debounce.Stop(); debounce.Start(); }

        void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.VisualStyle)
                invoker.BeginInvoke((MethodInvoker)delegate { Apply(new List<Reading>(current)); });
        }

        // Windows 11 puts new tray icons into the overflow flyout; pin ours to the taskbar the first time
        // Explorer registers them. Entries the user has already toggled carry IsPromoted and are left alone.
        static void PromoteNewIcons()
        {
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings"))
                {
                    if (root == null) return;
                    foreach (string name in root.GetSubKeyNames())
                        using (var k = root.OpenSubKey(name, true))
                        {
                            if (k == null || k.GetValue("IsPromoted") != null) continue;
                            string exe = k.GetValue("ExecutablePath") as string;
                            if (exe != null && exe.EndsWith(@"\ControllerBattery.exe", StringComparison.OrdinalIgnoreCase))
                                k.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                        }
                }
            }
            catch { }
        }

        void OnClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            MethodInfo show = typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic);
            if (show != null) show.Invoke(sender, null);
        }

        // Runs a on the UI thread; false if the app is shutting down.
        bool Post(Action a)
        {
            try { invoker.BeginInvoke(a); return true; }
            catch (InvalidOperationException) { return false; }
        }

        void Refresh(bool force)
        {
            if (Interlocked.Exchange(ref busy, 1) == 1) { again = true; return; }
            again = false;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Reading> res = null;
                try { res = Collector.Collect(Settings.Precise, force); } catch { }
                Post(delegate
                {
                    busy = 0;
                    if (res == null) { if (again) { debounce.Stop(); debounce.Start(); } return; }
                    Apply(res);
                    foreach (var n in Notice.Collect(res, connects, alert))
                        if (!Toast.Show(n)) slots[0].ShowBalloonTip(5000, n.Title, n.Text, n.Low ? ToolTipIcon.Warning : ToolTipIcon.None);
                    if (connects.Waiting || again) { debounce.Stop(); debounce.Start(); }
                });
            });
        }

        void Apply(List<Reading> list)
        {
            var keys = new HashSet<string>(list.Select(r => r.Key));
            order.RemoveAll(k => !keys.Contains(k));
            foreach (var r in list) if (!order.Contains(r.Key)) order.Add(r.Key);
            list.Sort((a, b) => order.IndexOf(a.Key).CompareTo(order.IndexOf(b.Key)));
            current = list;

            for (int i = 0; i < SlotCount; i++)
            {
                Reading r = i < list.Count ? list[i] : null;
                if (r == null && i > 0) { slots[i].Visible = false; continue; }
                SetIcon(i, r);
                string tip = r == null ? "No controller connected" : r.Describe();
                slots[i].Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
                slots[i].Visible = true;
            }
            PromoteNewIcons();
        }

        // Background check; manual = user asked (always reports a result).
        void CheckUpdate(bool manual)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool? r = Updater.Check();
                Post(delegate
                {
                    if (r == true)
                    {
                        if (manual) AskUpdate();
                        else if (!updateNotified)
                        {
                            updateNotified = true;
                            string title = "Version " + Updater.Latest.Version + " is available", text = "Right-click the tray icon to update.";
                            if (!Toast.Show(title, text)) slots[0].ShowBalloonTip(8000, title, text, ToolTipIcon.Info);
                        }
                    }
                    else if (manual)
                        MessageBox.Show(r == null ? "Could not reach GitHub." : "You have the newest version (" + ReleaseInfo.Current + ").", "ControllerBattery", MessageBoxButtons.OK, r == null ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                });
            });
        }

        void AskUpdate()
        {
            ReleaseInfo release = Updater.Latest;
            if (release == null || updating) return;
            if (MessageBox.Show("Update ControllerBattery from " + ReleaseInfo.Current + " to " + release.Version + "?\nThe app restarts; the old version is kept as ControllerBattery.exe.old.",
                "ControllerBattery update", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            updating = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err = Updater.Install(release);
                Post(delegate
                {
                    updating = false;
                    if (err != null) MessageBox.Show("Update failed: " + err, "ControllerBattery", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    else ExitThread();
                });
            });
        }

        void BuildMenu()
        {
            menu.Items.Clear();
            if (current.Count == 0) menu.Items.Add("No controller connected").Enabled = false;
            foreach (var r in current) menu.Items.Add(r.Describe() + (r.Millivolts > 0 ? " [" + (r.Millivolts / 1000.0).ToString("0.00") + " V]" : ""));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Refresh now", null, delegate { Refresh(true); });
            var auto = new ToolStripMenuItem("Start with Windows");
            auto.Checked = Autostart.IsEnabled;
            auto.Click += delegate { Autostart.Set(!auto.Checked); };
            menu.Items.Add(auto);
            var precise = new ToolStripMenuItem("Precise DualSense level (experimental)");
            precise.ToolTipText = "Also reads the battery voltage and learns to tell the 1 % steps apart. Gets better after a discharge.";
            precise.Checked = Settings.Precise;
            precise.Click += delegate { Settings.Precise = !precise.Checked; Refresh(true); };
            menu.Items.Add(precise);
            if (Updater.Latest != null)
                menu.Items.Add("Update to " + Updater.Latest.Version, null, delegate { AskUpdate(); });
            menu.Items.Add("Check for updates (" + ReleaseInfo.Current + ")", null, delegate { CheckUpdate(true); });
            menu.Items.Add("Exit", null, delegate { ExitThread(); });
        }

        protected override void ExitThreadCore()
        {
            SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
            poll.Stop();
            btCheck.Stop();
            updateTimer.Stop();
            debounce.Stop();
            watcher.DestroyHandle();
            for (int i = 0; i < SlotCount; i++)
            {
                slots[i].Visible = false;
                slots[i].Dispose();
                if (hicons[i] != IntPtr.Zero) Native.DestroyIcon(hicons[i]);
            }
            base.ExitThreadCore();
        }

        void SetIcon(int i, Reading r)
        {
            int size = SystemInformation.SmallIconSize.Width;
            bool light = LightTaskbar();
            string sig = size + "|" + light + "|" + (r == null ? "none" : r.Percent + "|" + r.Level + "|" + r.State + "|" + (r.Note != null));
            if (sig == sigs[i]) return;
            sigs[i] = sig;
            using (Bitmap bmp = Render(r, size, light))
            {
                IntPtr h = bmp.GetHicon();
                Icon old = slots[i].Icon;
                IntPtr oldH = hicons[i];
                slots[i].Icon = Icon.FromHandle(h);
                hicons[i] = h;
                if (old != null) old.Dispose();
                if (oldH != IntPtr.Zero) Native.DestroyIcon(oldH);
            }
        }

        static readonly FontFamily DigitFont = PickFont("Bahnschrift SemiBold SemiConden", "Bahnschrift", "Segoe UI");

        static FontFamily PickFont(params string[] names)
        {
            foreach (string n in names)
                try { return new FontFamily(n); } catch (ArgumentException) { }
            return FontFamily.GenericSansSerif;
        }

        public static bool LightTaskbar()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            {
                object v = k == null ? null : k.GetValue("SystemUsesLightTheme");
                return v is int && (int)v != 0;
            }
        }

        static Color LevelColor(Reading r, int pct)
        {
            if (r.State == ChargeState.Charging) return Color.FromArgb(64, 169, 255);
            if (pct >= 50 || r.State == ChargeState.Full) return Color.FromArgb(70, 200, 105);
            if (pct >= 20) return Color.FromArgb(255, 170, 30);
            return Color.FromArgb(255, 72, 60);
        }

        // Native-looking glyph: big digits in the taskbar text colour, coloured level bar underneath.
        static Bitmap Render(Reading r, int size, bool light)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                Color fg = light ? Color.FromArgb(25, 25, 25) : Color.White;
                Color track = Color.FromArgb(light ? 55 : 75, fg);
                int pct = r == null ? -1 : r.EffectivePercent;

                int barH = Math.Max(3, (int)Math.Round(size / 5.5f));
                float barY = size - barH;
                var text = new RectangleF(0, 0, size, barY - Math.Max(1, size / 16));

                using (var p = RoundRect(new RectangleF(0, barY, size, barH), barH / 2f))
                using (var b = new SolidBrush(track))
                    g.FillPath(b, p);

                if (pct < 0)
                {
                    DrawText(g, text, r == null ? "–" : "?", Color.FromArgb(light ? 120 : 150, fg));
                    return bmp;
                }

                Color c = LevelColor(r, pct);
                float fillW = Math.Max(barH, size * pct / 100f);
                using (var p = RoundRect(new RectangleF(0, barY, fillW, barH), barH / 2f))
                using (var b = new SolidBrush(c))
                    g.FillPath(b, p);

                bool low = pct < 20 && r.State != ChargeState.Charging && r.State != ChargeState.Full;
                Color ink = low ? c : fg;
                if (r.Percent < 0) DrawBars(g, text, r.Level, ink, track);
                else if (pct >= 100) DrawCheck(g, text, r.State == ChargeState.Charging ? c : fg);
                else DrawText(g, text, pct.ToString(), ink);
            }
            return bmp;
        }

        // Text scaled from its real glyph outline so the digits fill the available area.
        static void DrawText(Graphics g, RectangleF area, string s, Color color)
        {
            using (var fmt = new StringFormat(StringFormat.GenericTypographic))
            using (var path = new GraphicsPath(FillMode.Winding)) // variable fonts have overlapping contours
            {
                path.AddString(s, DigitFont, (int)FontStyle.Regular, 100f, PointF.Empty, fmt);
                RectangleF b = path.GetBounds();
                if (b.Width <= 0 || b.Height <= 0) return;
                // Size by digit height so glyphs like "-" or "?" stay digit-sized; centre vertically on the digit box.
                float boxH = Math.Max(DigitHeight(fmt), b.Height);
                float scale = Math.Min(area.Width / b.Width, area.Height / boxH);
                float top = area.Bottom - (boxH + b.Height) / 2f * scale;
                using (var m = new Matrix())
                {
                    m.Translate(area.X + (area.Width - b.Width * scale) / 2f, top);
                    m.Scale(scale, scale);
                    m.Translate(-b.X, -b.Y);
                    path.Transform(m);
                }
                using (var br = new SolidBrush(color))
                    g.FillPath(br, path);
            }
        }

        static float DigitHeight(StringFormat fmt)
        {
            using (var p = new GraphicsPath())
            {
                p.AddString("0", DigitFont, (int)FontStyle.Regular, 100f, PointF.Empty, fmt);
                return p.GetBounds().Height;
            }
        }

        static void DrawCheck(Graphics g, RectangleF a, Color color)
        {
            float w = Math.Max(2f, a.Height / 4.5f);
            using (var pen = new Pen(color, w))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                float h = a.Height - w, x0 = (a.Width - h * 1.35f) / 2f, y0 = a.Y + w / 2f;
                g.DrawLines(pen, new[] {
                    new PointF(x0, y0 + h * 0.55f),
                    new PointF(x0 + h * 0.45f, y0 + h),
                    new PointF(x0 + h * 1.35f, y0) });
            }
        }

        static void DrawBars(Graphics g, RectangleF a, int level, Color on, Color off)
        {
            float gap = Math.Max(1f, a.Width / 10f), w = (a.Width - 2 * gap) / 3f;
            using (var bOn = new SolidBrush(on))
            using (var bOff = new SolidBrush(off))
                for (int i = 0; i < 3; i++)
                {
                    float h = a.Height * (0.45f + 0.275f * i);
                    g.FillRectangle(i < level ? bOn : bOff, a.X + i * (w + gap), a.Bottom - h, w, h);
                }
        }

        static GraphicsPath RoundRect(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Native.SetProcessDPIAware();
            if (args.Length > 0 && args[0] == "--once") // [--precise]: also read the DualSense cell voltage
            {
                if (Native.GetStdHandle(-11) == IntPtr.Zero) Native.AttachConsole(-1); // GUI app started from a console
                List<Reading> list = Collector.Collect(args.Contains("--precise") || Settings.Precise, true);
                if (list.Count == 0) Console.WriteLine("No controller connected");
                foreach (var r in list) Console.WriteLine(r.Describe() + (r.Millivolts > 0 ? " [" + r.Millivolts + " mV]" : ""));
                return 0;
            }
            if (args.Length > 1 && args[0] == "--autostart")
            {
                Autostart.Set(args[1] == "on");
                return 0;
            }

            if (args.Length > 1 && args[0] == "--after") // started by an update: wait for the old instance
            {
                try { int pid; if (int.TryParse(args[1], out pid)) System.Diagnostics.Process.GetProcessById(pid).WaitForExit(30000); } catch { }
            }
            try { File.Delete(Application.ExecutablePath + ".new"); } catch { }

            if (args.Length == 0 && Installer.Run()) return 0;

            if (string.Equals(Application.ExecutablePath, Installer.Exe, StringComparison.OrdinalIgnoreCase))
            {
                OldCopies.RemoveAutostart(Installer.Exe);
                if (!OldCopies.Stop(Installer.Exe))
                    MessageBox.Show("Another copy of ControllerBattery is running and could not be stopped, probably because it runs as administrator.\n\n" +
                        "End it in Task Manager and remove its entry in Task Scheduler, then start ControllerBattery again.",
                        "ControllerBattery", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            bool created;
            using (new Mutex(true, @"Local\ControllerBattery", out created))
            {
                if (!created) return 0;
                Application.EnableVisualStyles();
                Application.Run(new TrayApp());
            }
            return 0;
        }
    }
}
