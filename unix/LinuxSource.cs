// Linux battery sources:
//   * /sys/class/power_supply - kernel drivers (hid-playstation, hid-nintendo, xpadneo, xone, generic HID)
//   * BlueZ Battery1 over D-Bus - Bluetooth LE controllers (Xbox), exact %

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ControllerBattery
{
    static class LinuxSource
    {
        public static List<Reading> Collect(bool precise)
        {
            var kernel = FromSysfs("/sys/class/power_supply", precise);
            var bluez = Directory.Exists("/sys/class/bluetooth") ? FromBlueZ(ManagedObjects()) : new List<Reading>();
            return Merge(kernel, bluez);
        }

        // The same controller can be known to both; keep the one with an exact value, the kernel's first. Only the kernel
        // knows the charge state.
        public static List<Reading> Merge(List<Reading> kernel, List<Reading> bluez)
        {
            return kernel.Concat(bluez).GroupBy(r => r.Key).Select(g =>
            {
                Reading best = g.OrderBy(r => r.Percent >= 0 ? 0 : r.Level >= 0 ? 1 : 2).First();
                if (best.State == ChargeState.Unknown) best.State = g.Select(r => r.State).FirstOrDefault(s => s != ChargeState.Unknown);
                if (best.ProductId == 0) best.ProductId = g.Max(r => r.ProductId);
                return best;
            }).ToList();
        }

        static string Read(string file)
        {
            try { return File.ReadAllText(file).Trim(); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return null; }
        }

        static IEnumerable<string> Dirs(string path, string pattern = "*")
        {
            try { return Directory.GetDirectories(path, pattern); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return Array.Empty<string>(); }
        }

        public static List<Reading> FromSysfs(string root, bool precise)
        {
            var list = new List<Reading>();
            foreach (string dir in Dirs(root).OrderBy(d => d, StringComparer.Ordinal))
            {
                if (Read(dir + "/type") != "Battery" || Read(dir + "/scope") != "Device") continue; // skip the laptop's own battery
                string id = Path.GetFileName(dir), device = dir + "/device";
                var env = (Read(device + "/uevent") ?? "").Split('\n').Select(l => l.Split('=', 2)).Where(p => p.Length == 2)
                    .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[1].Trim());
                string model = env.GetValueOrDefault("HID_NAME") ?? Read(dir + "/model_name");
                bool joystick = Dirs(device + "/input").Any(i => Dirs(i, "js*").Any());
                if (!joystick && !GamepadNames.Matches(model) && !GamepadNames.Matches(id)) continue;

                int bus = 0, vendor = 0, product = 0;
                string[] hid = (env.GetValueOrDefault("HID_ID") ?? "").Split(':'); // bus:vendor:product
                if (hid.Length == 3) { bus = Hex(hid[0]); vendor = Hex(hid[1]); product = Hex(hid[2]); }
                bool sony = vendor == 0x054C && (SonyProtocol.IsDualSense(product) || SonyProtocol.IsDualShock4(product));

                var r = new Reading { ProductId = product };
                string mac = Mac(env.GetValueOrDefault("HID_UNIQ"));
                r.Key = mac != null ? "mac:" + mac : "sysfs:" + id;
                r.Name = sony ? SonyProtocol.NameOf(product) : model ?? id;
                r.Link = bus == 5 ? "Bluetooth" : sony && SonyProtocol.IsDongle(product) ? "Wireless adapter" : bus == 3 ? "USB" : "Wireless";
                // The adapter keeps its battery, with the last level, while no controller is connected to it.
                bool dongle = sony && SonyProtocol.IsDongle(product);
                if (dongle && Hidraw.IsDongleEmpty(device)) continue;
                FillState(r, dir, id, sony);
                if (dongle && r.State == ChargeState.Unknown) continue;
                // xone keeps a battery without level for controllers powered by cable.
                if (!sony && r.EffectivePercent < 0 && Read(dir + "/status") == "Not charging") continue;
                if (precise && r.State == ChargeState.Discharging && sony && SonyProtocol.IsDualSense(product))
                    r.Millivolts = Hidraw.ReadMillivolts(device, bus == 5);
                list.Add(r);
            }
            return list;
        }

        static void FillState(Reading r, string dir, string id, bool sony)
        {
            string status = Read(dir + "/status");
            r.State = status == "Charging" ? ChargeState.Charging : status == "Full" ? ChargeState.Full
                : status == "Discharging" ? ChargeState.Discharging : ChargeState.Unknown;
            // hid-playstation reports 0 % (error) or 100 % (no data yet) together with these states.
            if (sony && r.State == ChargeState.Unknown)
            {
                r.Note = status == "Not charging" ? "not charging: voltage or temperature out of range" : "no battery data";
                return;
            }
            int pct;
            if (int.TryParse(Read(dir + "/capacity"), NumberStyles.Integer, CultureInfo.InvariantCulture, out pct))
                r.Percent = Math.Clamp(pct, 0, 100);
            else
            {
                // xone ("gip0.0") and xpadneo name Xbox's four levels Low, Normal, High, Full; they never use Critical.
                bool xbox = id.StartsWith("gip") || id.StartsWith("xpadneo");
                string level = Read(dir + "/capacity_level");
                if (xbox) level = level == "Low" ? "Critical" : level == "Normal" ? "Low" : level == "High" ? "Normal" : level;
                switch (level)
                {
                    case "Critical": r.Level = 0; break;
                    case "Low": r.Level = 1; break;
                    case "Normal": r.Level = 2; break;
                    case "High": case "Full": r.Level = 3; break;
                    default: r.Note = "no battery data"; break;
                }
            }
        }

        static int Hex(string s)
        {
            int v;
            return int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        static string Mac(string s)
        {
            return s != null && s.Length == 17 && s.Count(c => c == ':') == 5 ? s.ToLowerInvariant() : null;
        }

        // busctl is part of systemd; without it (or without BlueZ) only the kernel's batteries are shown.
        static string ManagedObjects()
        {
            string busctl = Desktop.FindProgram("busctl");
            if (busctl == null) return null;
            try
            {
                var psi = new ProcessStartInfo(busctl) { RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (string a in new[] { "--system", "--json=short", "--timeout=3", "call", "org.bluez", "/",
                    "org.freedesktop.DBus.ObjectManager", "GetManagedObjects" }) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                p.ErrorDataReceived += delegate { };
                p.BeginErrorReadLine();
                string json = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return p.ExitCode == 0 ? json : null;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is IOException) { return null; }
        }

        public static List<Reading> FromBlueZ(string json)
        {
            var list = new List<Reading>();
            if (string.IsNullOrWhiteSpace(json)) return list;
            try
            {
                using var doc = JsonDocument.Parse(json);
                foreach (var obj in doc.RootElement.GetProperty("data")[0].EnumerateObject())
                {
                    if (!obj.Value.TryGetProperty("org.bluez.Device1", out var dev) ||
                        !obj.Value.TryGetProperty("org.bluez.Battery1", out var bat)) continue;
                    var connected = Prop(dev, "Connected");
                    var percent = Prop(bat, "Percentage");
                    if (connected?.ValueKind != JsonValueKind.True || percent == null) continue;
                    string name = Prop(dev, "Alias")?.GetString() ?? Prop(dev, "Name")?.GetString();
                    if (Prop(dev, "Icon")?.GetString() != "input-gaming" && !GamepadNames.Matches(name)) continue;
                    list.Add(new Reading
                    {
                        Key = "mac:" + (Prop(dev, "Address")?.GetString() ?? obj.Name).ToLowerInvariant(),
                        Name = name ?? "Controller",
                        Link = "Bluetooth",
                        Percent = Math.Clamp(percent.Value.GetInt32(), 0, 100)
                    });
                }
            }
            catch (Exception e) when (e is JsonException || e is KeyNotFoundException || e is InvalidOperationException
                || e is IndexOutOfRangeException) { }
            return list;
        }

        static JsonElement? Prop(JsonElement iface, string name)
        {
            return iface.TryGetProperty(name, out var v) && v.TryGetProperty("data", out var d) ? d : null;
        }
    }

    // DualSense feature reports through /dev/hidraw*. Needs access to the device node, which the udev rules of
    // Steam or of most distributions give to the logged-in user; without it the kernel's 10 % steps are used.
    sealed class Hidraw : IFeatureIo
    {
        const int O_RDONLY = 0, O_RDWR = 2, O_NONBLOCK = 0x800, O_CLOEXEC = 0x80000;
        [DllImport("libc", SetLastError = true)] static extern int open(string path, int flags);
        [DllImport("libc")] static extern int close(int fd);
        [DllImport("libc", SetLastError = true)] static extern int ioctl(int fd, nuint request, byte[] data);

        [DllImport("libc", SetLastError = true)] static extern nint read(int fd, byte[] buf, nint count);

        readonly int fd;
        Hidraw(int fd) { this.fd = fd; }

        static nuint Request(int nr, int len) { return (nuint)(3u << 30 | (uint)len << 16 | 'H' << 8 | (uint)nr); }
        public bool SetFeature(byte[] b) { return ioctl(fd, Request(0x06, b.Length), b) >= 0; } // HIDIOCSFEATURE
        public bool GetFeature(byte[] b) { return ioctl(fd, Request(0x07, b.Length), b) >= 0; } // HIDIOCGFEATURE

        static int Open(string device, int flags)
        {
            string node;
            try { node = Directory.GetDirectories(device + "/hidraw", "hidraw*").FirstOrDefault(); }
            catch (IOException) { return -1; }
            return node == null ? -1 : open("/dev/" + Path.GetFileName(node), flags | O_CLOEXEC);
        }

        // False if it can't be told (no access to the device node).
        public static bool IsDongleEmpty(string device)
        {
            int fd = Open(device, O_RDONLY | O_NONBLOCK);
            if (fd < 0) return false;
            try
            {
                var buf = new byte[64];
                for (int i = 0; i < 20; i++) // the adapter sends a report every few ms
                {
                    int n = (int)read(fd, buf, buf.Length);
                    ParseResult p = n > 0 ? SonyProtocol.ParseInput(new Reading(), buf, n, 0x0BA0, false) : ParseResult.OtherReport;
                    if (p != ParseResult.OtherReport) return p == ParseResult.NoController;
                    System.Threading.Thread.Sleep(5);
                }
                return false;
            }
            finally { close(fd); }
        }

        public static int ReadMillivolts(string device, bool bt)
        {
            int fd = Open(device, O_RDWR);
            if (fd < 0) return -1;
            try { return SonyProtocol.ReadMillivolts(new Hidraw(fd), bt, 64); }
            finally { close(fd); }
        }
    }
}
