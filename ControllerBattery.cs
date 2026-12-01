// ControllerBattery - tray icons showing game controller battery levels.
// Sources (auto-detected, polled every 10 s and on device changes):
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

[assembly: AssemblyVersion("1.1.0.0")]

namespace ControllerBattery
{
    enum ChargeState { Unknown, Discharging, Charging, Full }

    class Reading
    {
        public string Key;
        public string Name;
        public string Link;
        public int Percent = -1;   // 0-100, -1 if unknown
        public int Level = -1;     // 0-3 coarse level (XInput), -1 if unknown
        public ChargeState State = ChargeState.Unknown;
        public string Note;        // reason when no value is available
    }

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

        public static void Poll(List<Reading> list)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in Native.HidPaths())
            {
                if (path.IndexOf("054c", StringComparison.OrdinalIgnoreCase) < 0) continue;
                ushort pid;
                using (var h0 = Native.Open(path, 0))
                {
                    if (h0.IsInvalid) continue;
                    var a = new Native.HIDD_ATTRIBUTES();
                    a.Size = Marshal.SizeOf(a);
                    if (!Native.HidD_GetAttributes(h0, ref a) || a.VendorID != 0x054C) continue;
                    pid = a.ProductID;
                }
                bool ds5 = pid == 0x0CE6 || pid == 0x0DF2;
                bool ds4 = pid == 0x05C4 || pid == 0x09CC || pid == 0x0BA0;
                if (!ds5 && !ds4) continue;
                seen.Add(path);
                Reading r = ReadOne(path, pid, ds5, path.ToLowerInvariant().Contains(BtHidGuid));
                if (r != null) list.Add(r);
            }
            primed.IntersectWith(seen);
        }

        static Reading ReadOne(string path, ushort pid, bool ds5, bool bt)
        {
            var r = new Reading();
            r.Key = path;
            r.Name = ds5 ? (pid == 0x0DF2 ? "DualSense Edge" : "DualSense") : "DualShock 4";
            r.Link = bt ? "Bluetooth" : (pid == 0x0BA0 ? "Wireless adapter" : "USB");

            SafeFileHandle h = Native.Open(path, Native.GENERIC_READ | Native.GENERIC_WRITE);
            if (h.IsInvalid) { h.Dispose(); h = Native.Open(path, Native.GENERIC_READ); }
            if (h.IsInvalid) { h.Dispose(); r.Note = "in use exclusively by another app"; return r; }
            using (h)
            {
                string serial = Native.GetSerial(h);
                if (serial != null) r.Key = "sony:" + serial;

                Native.HIDP_CAPS caps;
                if (!Native.GetCaps(h, out caps)) { r.Note = "unreadable"; return r; }
                if (bt && !primed.Contains(path) && caps.FeatureReportByteLength > 0)
                {
                    var f = new byte[caps.FeatureReportByteLength];
                    f[0] = 0x05; // calibration report - switches the controller to full reports
                    Native.HidD_GetFeature(h, f, f.Length);
                    primed.Add(path);
                }

                byte want = bt ? (ds5 ? (byte)0x31 : (byte)0x11) : (byte)0x01;
                int off = ds5 ? (bt ? 54 : 53) : (bt ? 32 : 30);
                var buf = new byte[Math.Max((int)caps.InputReportByteLength, off + 1)];
                DateTime end = DateTime.UtcNow.AddMilliseconds(1500);
                while (DateTime.UtcNow < end)
                {
                    int n = Native.ReadReport(h, buf, 500);
                    if (n < 0) break;
                    if (n <= off || buf[0] != want) continue;
                    // Dongle with no controller paired: sticks read 0 instead of centred.
                    if (pid == 0x0BA0 && buf[1] == 0 && buf[2] == 0 && buf[3] == 0 && buf[4] == 0) return null;
                    if (ds5) ParseDualSense(r, buf[off]); else ParseDualShock4(r, buf[off]);
                    return r;
                }
                r.Note = "no battery data";
                return r;
            }
        }

        static void ParseDualSense(Reading r, byte s)
        {
            int level = s & 0x0F, state = s >> 4;
            if (state == 0) { r.Percent = Math.Min(level * 10 + 5, 100); r.State = ChargeState.Discharging; }
            else if (state == 1) { r.Percent = Math.Min(level * 10 + 5, 100); r.State = ChargeState.Charging; }
            else if (state == 2) { r.Percent = 100; r.State = ChargeState.Full; }
            else r.Note = "charging error";
        }

        static void ParseDualShock4(Reading r, byte s)
        {
            int level = s & 0x0F;
            bool cable = (s & 0x10) != 0;
            if (cable)
            {
                if (level < 10) { r.Percent = level * 10 + 5; r.State = ChargeState.Charging; }
                else { r.Percent = 100; r.State = ChargeState.Full; }
            }
            else
            {
                r.Percent = level < 10 ? level * 10 + 5 : 100;
                r.State = ChargeState.Discharging;
            }
        }
    }

    // Bluetooth devices whose battery level Windows knows (Xbox controllers over BT, some others).
    static class BluetoothProps
    {
        static readonly Regex NameFilter = new Regex(@"controller|gamepad|joy-?con|joystick|8bitdo", RegexOptions.IgnoreCase);
        static Native.DEVPROPKEY BatteryKey = new Native.DEVPROPKEY("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
        static Native.DEVPROPKEY ConnectedKey = new Native.DEVPROPKEY("83DA6326-97A6-4088-9453-A1923F573B29", 15);
        static Native.DEVPROPKEY FriendlyNameKey = new Native.DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
        static Native.DEVPROPKEY DeviceDescKey = new Native.DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 2);

        public static void Poll(List<Reading> list)
        {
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
                    if (name == null || !NameFilter.IsMatch(name)) continue;
                    var r = new Reading();
                    r.Key = "bt:" + id;
                    r.Name = name;
                    r.Link = "Bluetooth";
                    // Windows' property is a cached copy; ask the controller itself when it's a BLE device.
                    int live = en == "BTHLE" ? Gatt.ReadBattery(id) : -1;
                    r.Percent = Math.Min(live >= 0 ? live : (int)bat[0], 100);
                    list.Add(r);
                }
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

    // Controllers on AA batteries (Xbox) report a slightly higher level after resting, so the value
    // creeps back up (65 -> 70 the next morning). While a device isn't charging, ignore small rises;
    // a jump of RiseThreshold or more counts as new/recharged batteries. Last value persists across restarts.
    static class Smoother
    {
        const int RiseThreshold = 15;
        const string Key = @"Software\ControllerBattery\LastLevel";

        public static void Apply(List<Reading> list)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Key))
                    foreach (var r in list)
                    {
                        if (r.Percent < 0 || r.State != ChargeState.Unknown) continue; // only sources without charge info
                        string name = r.Key.Replace('\\', '/');
                        object prev = k.GetValue(name);
                        if (prev is int && r.Percent > (int)prev && r.Percent - (int)prev < RiseThreshold)
                            r.Percent = (int)prev;
                        else
                            k.SetValue(name, r.Percent, RegistryValueKind.DWord);
                    }
            }
            catch { }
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
                    list.Add(r);
                }
                catch (DllNotFoundException) { return; }
                catch (EntryPointNotFoundException) { return; }
            }
        }
    }

    static class Collector
    {
        public static List<Reading> Collect()
        {
            var sony = new List<Reading>();
            var bt = new List<Reading>();
            var xi = new List<Reading>();
            try { Sony.Poll(sony); } catch { }
            try { BluetoothProps.Poll(bt); } catch { }
            try { XInput.Poll(xi); } catch { }

            // Xbox controllers on Bluetooth also show up in XInput; keep the exact BT value instead.
            int xboxBt = bt.Count(r => r.Name.IndexOf("xbox", StringComparison.OrdinalIgnoreCase) >= 0);
            int drop = Math.Min(xboxBt, xi.Count);
            xi.RemoveRange(xi.Count - drop, drop);
            Smoother.Apply(bt);

            var all = new List<Reading>();
            var keys = new HashSet<string>();
            foreach (var r in sony.Concat(bt).Concat(xi))
                if (keys.Add(r.Key)) all.Add(r);
            return all;
        }
    }

    static class Autostart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", ValueName = "ControllerBattery";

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
        const string Repo = "mogelpeter/ControllerBattery";
        public static string Latest, Url; // set when a newer release exists

        public static Version Current { get { return Assembly.GetExecutingAssembly().GetName().Version; } }
        public static string CurrentText { get { Version v = Current; return v.Major + "." + v.Minor + "." + v.Build; } }

        static HttpWebRequest Req(string url)
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "ControllerBattery";
            r.Timeout = 15000;
            return r;
        }

        // Returns true if a newer version is available (Latest/Url filled in). Null on network failure.
        public static bool? Check()
        {
            try
            {
                string json;
                using (var resp = Req("https://api.github.com/repos/" + Repo + "/releases/latest").GetResponse())
                using (var rd = new StreamReader(resp.GetResponseStream())) json = rd.ReadToEnd();
                Match tag = Regex.Match(json, @"""tag_name""\s*:\s*""v?([0-9][0-9.]*)""");
                Match url = Regex.Match(json, @"""browser_download_url""\s*:\s*""([^""]*ControllerBattery\.exe)""");
                if (!tag.Success || !url.Success) return false;
                Version v = new Version(tag.Groups[1].Value);
                if (v.Build < 0) v = new Version(v.Major, v.Minor, 0);
                Latest = tag.Groups[1].Value; Url = url.Groups[1].Value;
                Version cur = new Version(Current.Major, Current.Minor, Current.Build);
                return v > cur;
            }
            catch { return null; }
        }

        // Downloads and swaps the exe, then starts the new one. Returns an error text or null on success.
        public static string Install()
        {
            string exe = Application.ExecutablePath, nw = exe + ".new", old = exe + ".old";
            try
            {
                using (var resp = Req(Url).GetResponse())
                using (var src = resp.GetResponseStream())
                using (var dst = File.Create(nw)) src.CopyTo(dst);
                if (new FileInfo(nw).Length < 50000) throw new IOException("download looks incomplete");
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
            Version mine = Updater.Current; mine = new Version(mine.Major, mine.Minor, mine.Build);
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

    class TrayApp : ApplicationContext
    {
        const int SlotCount = 4;
        readonly NotifyIcon[] slots = new NotifyIcon[SlotCount];
        readonly string[] sigs = new string[SlotCount];
        readonly IntPtr[] hicons = new IntPtr[SlotCount];
        readonly List<string> order = new List<string>();
        readonly Dictionary<string, int> warned = new Dictionary<string, int>();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly Control invoker = new Control();
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer();
        readonly DeviceWatcher watcher;
        List<Reading> current = new List<Reading>();
        int busy;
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

            poll.Interval = 10000;
            poll.Tick += delegate { Refresh(); };
            poll.Start();
            debounce.Interval = 1500;
            debounce.Tick += delegate { debounce.Stop(); Refresh(); };
            watcher = new DeviceWatcher(delegate { debounce.Stop(); debounce.Start(); });
            SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
            Refresh();
        }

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

        void Refresh()
        {
            if (Interlocked.Exchange(ref busy, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Reading> res = null;
                try { res = Collector.Collect(); } catch { }
                try
                {
                    invoker.BeginInvoke((MethodInvoker)delegate
                    {
                        busy = 0;
                        if (res != null) Apply(res);
                    });
                }
                catch { busy = 0; }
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
                string tip = r == null ? "No controller connected" : Describe(r);
                slots[i].Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
                slots[i].Visible = true;
            }
            CheckWarnings(list);
            PromoteNewIcons();
        }

        void CheckWarnings(List<Reading> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                Reading r = list[i];
                int pct = r.Percent >= 0 ? r.Percent : r.Level == 0 ? 5 : r.Level == 1 ? 20 : r.Level >= 2 ? 100 : -1;
                if (pct < 0) continue;
                if (r.State == ChargeState.Charging || r.State == ChargeState.Full || pct > 30) { warned.Remove(r.Key); continue; }
                int threshold = pct <= 10 ? 10 : pct <= 20 ? 20 : 101;
                int already = warned.ContainsKey(r.Key) ? warned[r.Key] : 101;
                if (threshold >= already) continue;
                warned[r.Key] = threshold;
                slots[i < SlotCount ? i : 0].ShowBalloonTip(8000, "Controller battery low", Describe(r), ToolTipIcon.Warning);
            }
        }

        // Background check; manual = user asked (always reports a result).
        void CheckUpdate(bool manual)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool? r = Updater.Check();
                invoker.BeginInvoke((MethodInvoker)delegate
                {
                    if (r == true)
                    {
                        if (manual) AskUpdate();
                        else if (!updateNotified)
                        {
                            updateNotified = true;
                            slots[0].ShowBalloonTip(8000, "ControllerBattery update", "Version " + Updater.Latest + " is available (you have " + Updater.CurrentText + "). Right-click the tray icon to update.", ToolTipIcon.Info);
                        }
                    }
                    else if (manual)
                        MessageBox.Show(r == null ? "Could not reach GitHub." : "You have the newest version (" + Updater.CurrentText + ").", "ControllerBattery", MessageBoxButtons.OK, r == null ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                });
            });
        }

        void AskUpdate()
        {
            if (MessageBox.Show("Update ControllerBattery from " + Updater.CurrentText + " to " + Updater.Latest + "?\nThe app restarts; the old version is kept as ControllerBattery.exe.old.",
                "ControllerBattery update", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            string err = Updater.Install();
            if (err != null) MessageBox.Show("Update failed: " + err, "ControllerBattery", MessageBoxButtons.OK, MessageBoxIcon.Error);
            else ExitThread();
        }

        void BuildMenu()
        {
            menu.Items.Clear();
            if (current.Count == 0) menu.Items.Add("No controller connected").Enabled = false;
            foreach (var r in current) menu.Items.Add(Describe(r));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Refresh now", null, delegate { Refresh(); });
            var auto = new ToolStripMenuItem("Start with Windows");
            auto.Checked = Autostart.IsEnabled;
            auto.Click += delegate { Autostart.Set(!auto.Checked); };
            menu.Items.Add(auto);
            if (Updater.Latest != null && new Version(Updater.Latest + (Updater.Latest.Split('.').Length < 3 ? ".0" : "")) > new Version(Updater.Current.Major, Updater.Current.Minor, Updater.Current.Build))
                menu.Items.Add("Update to " + Updater.Latest, null, delegate { AskUpdate(); });
            menu.Items.Add("Check for updates (" + Updater.CurrentText + ")", null, delegate { CheckUpdate(true); });
            menu.Items.Add("Exit", null, delegate { ExitThread(); });
        }

        protected override void ExitThreadCore()
        {
            SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
            poll.Stop();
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

        public static string Describe(Reading r)
        {
            string v;
            if (r.Percent >= 0) v = r.Percent + "%";
            else if (r.Level >= 0) v = new[] { "empty", "low", "medium", "full" }[r.Level];
            else v = r.Note ?? "unknown";
            if (r.State == ChargeState.Charging) v += ", charging";
            else if (r.State == ChargeState.Full) v += ", fully charged";
            return r.Name + " (" + r.Link + "): " + v;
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

        static int EffectivePercent(Reading r)
        {
            if (r == null) return -1;
            if (r.Percent >= 0) return r.Percent;
            return r.Level >= 0 ? new[] { 5, 25, 60, 100 }[r.Level] : -1;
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
                int pct = EffectivePercent(r);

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
            if (args.Length > 0 && args[0] == "--once")
            {
                List<Reading> list = Collector.Collect();
                if (list.Count == 0) Console.WriteLine("No controller connected");
                foreach (var r in list) Console.WriteLine(TrayApp.Describe(r));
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
