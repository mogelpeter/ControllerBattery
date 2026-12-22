using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ControllerBattery;

static class Tests
{
    static int failed, passed;

    static void Eq<T>(T expected, T actual, string what)
    {
        if (EqualityComparer<T>.Default.Equals(expected, actual)) { passed++; return; }
        failed++;
        Console.WriteLine("FAIL " + what + ": expected " + expected + ", got " + actual);
    }

    class MemoryStore : Dictionary<string, int>, IStore
    {
        public int? Get(string n) { return TryGetValue(n, out int v) ? v : null; }
        public void Set(string n, int v) { this[n] = v; }
    }

    class FakePad : IFeatureIo
    {
        public byte[] Sent; public int Mv, NotReady; public bool Ignore;
        public bool SetFeature(byte[] b) { Sent = (byte[])b.Clone(); return true; }
        public bool GetFeature(byte[] b)
        {
            if (Ignore || NotReady-- > 0) return true;
            b[1] = Sent[1]; b[2] = Sent[2]; b[3] = 2; b[4] = (byte)Mv; b[5] = (byte)(Mv >> 8);
            return true;
        }
    }

    static List<Reading> One(int pct, ChargeState st, int mv = -1)
    {
        return new List<Reading> { new Reading { Key = "k", Name = "Pad", Link = "x", Percent = pct, State = st, Millivolts = mv } };
    }

    static void Sony()
    {
        Eq(0xCBF43926u, SonyProtocol.Crc32((byte)'1', Encoding.ASCII.GetBytes("23456789"), 8), "crc32 check value");

        foreach (var (status, pct, state, note) in new[] {
            ((byte)0x07, 75, ChargeState.Discharging, false), ((byte)0x0A, 100, ChargeState.Discharging, false),
            ((byte)0x13, 35, ChargeState.Charging, false), ((byte)0x2A, 100, ChargeState.Full, false),
            ((byte)0xA5, -1, ChargeState.Unknown, true), ((byte)0xB5, -1, ChargeState.Unknown, true), ((byte)0xF5, -1, ChargeState.Unknown, true) })
        {
            var r = new Reading(); SonyProtocol.ParseDualSense(r, status);
            Eq((pct, state, note), (r.Percent, r.State, r.Note != null), "DualSense status " + status.ToString("X2"));
        }
        foreach (var (status, pct, state, note) in new[] {
            ((byte)0x04, 45, ChargeState.Discharging, false), ((byte)0x0A, 100, ChargeState.Discharging, false),
            ((byte)0x19, 95, ChargeState.Charging, false), ((byte)0x1A, 100, ChargeState.Charging, false),
            ((byte)0x1B, 100, ChargeState.Full, false), ((byte)0x1E, -1, ChargeState.Unknown, true), ((byte)0x1F, -1, ChargeState.Unknown, true) })
        {
            var r = new Reading(); SonyProtocol.ParseDualShock4(r, status);
            Eq((pct, state, note), (r.Percent, r.State, r.Note != null), "DualShock 4 status " + status.ToString("X2"));
        }

        foreach (var (pid, bt, id, off) in new[] { (0x0CE6, true, 0x31, 54), (0x0CE6, false, 0x01, 53), (0x09CC, true, 0x11, 32), (0x09CC, false, 0x01, 30) })
        {
            var buf = new byte[78]; buf[0] = (byte)id; buf[off] = 0x06;
            BitConverter.GetBytes(SonyProtocol.Crc32(0xA1, buf, 74)).CopyTo(buf, 74);
            var r = new Reading();
            Eq(ParseResult.Ok, SonyProtocol.ParseInput(r, buf, bt ? 78 : 64, pid, bt), "report " + pid.ToString("X4") + " bt=" + bt);
            Eq(65, r.Percent, "report percent " + pid.ToString("X4") + " bt=" + bt);
            buf[5] ^= 1;
            Eq(bt ? ParseResult.BadChecksum : ParseResult.Ok, SonyProtocol.ParseInput(r, buf, bt ? 78 : 64, pid, bt), "damaged report bt=" + bt);
            Eq(ParseResult.OtherReport, SonyProtocol.ParseInput(r, buf, 10, pid, bt), "short report");
        }
        var dongle = new byte[64]; dongle[0] = 1; dongle[31] = 4;
        Eq(ParseResult.NoController, SonyProtocol.ParseInput(new Reading(), dongle, 64, 0x0BA0, false), "empty dongle");
    }

    static void Voltage()
    {
        var pad = new FakePad { Mv = 3812, NotReady = 2 };
        Eq(3812, SonyProtocol.ReadMillivolts(pad, true, 64), "voltage");
        Eq("80-02-06", BitConverter.ToString(pad.Sent, 0, 3), "only the read-only voltage command is sent");
        Eq(SonyProtocol.Crc32(0x53, pad.Sent, 60), BitConverter.ToUInt32(pad.Sent, 60), "BT feature checksum");
        SonyProtocol.ReadMillivolts(pad, false, 64);
        Eq(0u, BitConverter.ToUInt32(pad.Sent, 60), "no checksum on USB");
        Eq(-1, SonyProtocol.ReadMillivolts(new FakePad { Ignore = true }, true, 64), "unsupported command");
        Eq(-1, SonyProtocol.ReadMillivolts(new FakePad { Mv = 9000 }, true, 64), "implausible voltage");

        // A full discharge at 1 mV per sample, the controller switching steps every 40 mV from 4100 (step 9).
        var store = new MemoryStore();
        Func<int, int> stepAt = mv => Math.Max(0, 9 - (4100 - mv) / 40);
        var est = new VoltageEstimator(store);
        for (int mv = 4100; mv > 3700; mv--)
        {
            var l = One(SonyProtocol.StepToPercent(stepAt(mv)), ChargeState.Discharging, mv); est.Apply(l, true);
            Eq(stepAt(mv) * 10 + 5, l[0].Percent, "first discharge shows step middles at " + mv);
        }
        est = new VoltageEstimator(store); // second discharge, after a restart
        int last = 100, worst = 0; bool inStep = true;
        for (int mv = 4059; mv > 3780; mv--)
        {
            var l = One(SonyProtocol.StepToPercent(stepAt(mv)), ChargeState.Discharging, mv); est.Apply(l, true);
            if (mv > 4055) { Eq(85, l[0].Percent, "step middle until the window is full"); continue; }
            inStep &= l[0].Percent / 10 == stepAt(mv);
            worst = Math.Max(worst, Math.Abs(l[0].Percent - (int)((mv - 3700) / 4.0)));
            if (l[0].Percent > last) worst = 99;
            last = l[0].Percent;
        }
        Eq(true, inStep, "refined value stays in the reported step");
        Eq(true, worst <= 2, "refined value within 2 points and monotonic (worst " + worst + ")");

        // Learned edges: step 7 from 4020 down to 3980 mV.
        est = new VoltageEstimator(store);
        Func<int, int, bool, int> feed = (pct, mv, on) => { var l = One(pct, ChargeState.Discharging, mv); est.Apply(l, on); return l[0].Percent; };
        Eq(75, feed(75, 3950, true), "sagging first sample is not trusted");
        for (int i = 0; i < 4; i++) feed(75, 4015, true);
        Eq(true, feed(75, 4015, true) >= 77, "recovers from a sagging sample");
        Eq(feed(75, 4015, true), feed(75, -1, true), "failed read keeps the last value");
        int edge = store["edge:k:6"];
        Eq(75, feed(75, 4015, false), "switched off shows the step middle");
        for (int i = 0; i < 6; i++) feed(65, 3950, true);
        Eq(edge, store["edge:k:6"], "no edge learned across an off period");
        for (int i = 0; i < 6; i++) feed(75, 4015, true);
        feed(65, -1, true);
        for (int i = 0; i < 6; i++) feed(65, 3950, true);
        Eq(edge, store["edge:k:6"], "no edge learned across a failed read");
    }

    static void Smoothing()
    {
        var store = new MemoryStore();
        Func<Smoother, int, ChargeState, int> run = (s, p, st) => { var l = One(p, st); s.Apply(l); return l[0].Percent; };
        var a = new Smoother(store);
        Eq(65, run(a, 65, ChargeState.Unknown), "first value");
        Eq(65, run(new Smoother(store), 70, ChargeState.Unknown), "rebound ignored after restart");
        Eq(90, run(a, 90, ChargeState.Unknown), "new batteries");
        a = new Smoother(store = new MemoryStore());
        var stale = One(60, ChargeState.Unknown); stale[0].Provisional = true; a.Apply(stale);
        Eq(70, run(a, 70, ChargeState.Unknown), "a provisional value doesn't hold back the real one");
        var session = One(60, ChargeState.Unknown); session[0].SessionKey = true; store.Clear(); a.Apply(session);
        Eq(0, store.Count, "session keys are not persisted");
        a = new Smoother(store = new MemoryStore());
        Eq(75, run(a, 75, ChargeState.Discharging), "step");
        Eq(65, run(a, 65, ChargeState.Discharging), "step down");
        Eq(65, run(a, 75, ChargeState.Discharging), "step flicker ignored");
        Eq(75, run(a, 75, ChargeState.Charging), "charging passes through");
        Eq(75, run(a, 75, ChargeState.Discharging), "after charging");
        Eq(0, store.Count, "charge-aware sources are not persisted");
        a.Apply(new List<Reading>());
        Eq(85, run(a, 85, ChargeState.Discharging), "reconnect starts fresh");

        var alert = new LowBatteryAlert();
        Eq("0,1,0,1,0,0,1", string.Join(",", new[] { 25, 20, 15, 10, 5, 50, 15 }.Select(p => alert.ShouldWarn(One(p, ChargeState.Discharging)[0]) ? 1 : 0)), "warnings");
        Eq(false, new LowBatteryAlert().ShouldWarn(One(5, ChargeState.Charging)[0]), "no warning while charging");
    }

    static void Connecting()
    {
        var w = new ConnectWatcher();
        Func<Reading[], string> run = l => string.Join("|", Notice.Collect(l.ToList(), w, new LowBatteryAlert()).Where(n => n.Connected).Select(n => n.Title + ": " + n.Text));
        Func<string, int, Reading> pad = (key, pct) => new Reading { Key = key, Name = "DualSense", Link = "Bluetooth", Percent = pct };
        Eq("", run(new[] { pad("a", 50) }), "already connected at start");
        Eq("DualSense connected: 75%", run(new[] { pad("a", 50), pad("b", 75) }), "new controller");
        Eq("", run(new[] { pad("a", 50), pad("b", 65) }), "reported once");
        run(new Reading[0]);
        Eq("", run(new[] { pad("a", -1) }), "waits for a value");
        Eq(true, w.Waiting, "waiting");
        Eq("DualSense connected: 45%", run(new[] { pad("a", 45) }), "reconnect, value arrived");
        Eq(false, w.Waiting, "done waiting");
        var twin = pad("xinput:0", 60); twin.Provisional = true;
        Eq("", run(new[] { pad("a", 45), twin }), "XInput copy is held back");
        Eq("DualSense connected: 69%", run(new[] { pad("a", 45), pad("bt", 69) }), "only the Bluetooth reading is reported");
        for (int i = 0; i < 3; i++) Eq("", run(new[] { pad("c", -1) }), "no value " + i);
        Eq("DualSense connected: Battery level unknown", run(new[] { pad("c", -1) }), "gives up waiting");

        var w2 = new ConnectWatcher(); var alert = new LowBatteryAlert();
        Func<Reading[], string> all = l => string.Join("|", Notice.Collect(l.ToList(), w2, alert).Select(n => n.Title));
        Eq("", all(new Reading[0]), "nothing there");
        var early = pad("x", 15); early.Provisional = true;
        for (int i = 0; i < 9; i++) Eq("", all(new[] { early }), "provisional value is held back, no low warning " + i);
        Eq("DualSense connected, battery low", all(new[] { pad("x", 15) }), "connected and low in one notification");
        Eq("DualSense battery low", all(new[] { pad("x", 10) }), "low later on");
        Eq("", all(new[] { pad("x", 10) }), "nothing new");

        Eq(false, FreshConnection.Trust(50, 73, 0), "Xbox placeholder right after connecting");
        Eq(true, FreshConnection.Trust(74, 73, 5000), "real value");
        Eq(true, FreshConnection.Trust(100, 20, FreshConnection.SettleMs), "new batteries, settled");
        var merged = LinuxSource.Merge(
            new List<Reading> { new Reading { Key = "m", Level = 0, State = ChargeState.Charging, ProductId = 7 } },
            new List<Reading> { new Reading { Key = "m", Percent = 15 } });
        Eq("1 15 Charging 7", merged.Count + " " + merged[0].Percent + " " + merged[0].State + " " + merged[0].ProductId, "BlueZ level with kernel charge state");
        var xbox = new Reading { Name = "Xbox Wireless Controller", Percent = 50 };
        Eq(true, FreshConnection.IsPlaceholder(xbox, 1000), "placeholder without known level");
        Eq(false, FreshConnection.IsPlaceholder(xbox, FreshConnection.SettleMs), "really 50 %");
        Eq(false, FreshConnection.IsPlaceholder(pad("y", 50), 0), "not an Xbox controller");
    }

    static void Release()
    {
        string hash = new string('a', 64), other = new string('b', 64);
        Func<string, string, string> asset = (digest, name) => "{\"name\":\"" + name + "\",\"digest\":" + digest + ",\"browser_download_url\":\"https://x/" + name + "\"}";
        string json = "{\"tag_name\":\"v99.1\",\"assets\":[" + asset("\"sha256:" + other + "\"", "ControllerBattery-linux-x64.tar.gz") + ",";
        var r = ReleaseInfo.Parse(json + asset("\"sha256:" + hash + "\"", "ControllerBattery.exe") + "]}");
        Eq((new Version(99, 1, 0), "https://x/ControllerBattery.exe", hash, true), (r.Version, r.Url, r.Sha256, r.IsNewer), "release");
        Eq(null, ReleaseInfo.Parse(json + asset("null", "ControllerBattery.exe") + "]}").Sha256, "digest of another asset is not used");
        Eq(null, ReleaseInfo.Parse("{}"), "no release");
    }

    static void Battery(string root, string name, string uevent, bool joystick, params string[] files)
    {
        string d = Path.Combine(root, name);
        Directory.CreateDirectory(d + "/device" + (joystick ? "/input/input7/js0" : ""));
        File.WriteAllText(d + "/device/uevent", uevent);
        File.WriteAllText(d + "/type", "Battery\n");
        foreach (string f in files) { var p = f.Split('=', 2); File.WriteAllText(d + "/" + p[0], p[1] + "\n"); }
    }

    static void Linux()
    {
        string root = Path.Combine(Path.GetTempPath(), "cbtest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Battery(root, "BAT0", "", false, "capacity=50", "status=Discharging");
            Battery(root, "a-ds5", "HID_ID=0005:0000054C:00000CE6\nHID_NAME=DualSense Wireless Controller\nHID_UNIQ=AA:BB:CC:DD:EE:01\n", true, "scope=Device", "capacity=75", "status=Discharging");
            Battery(root, "b-ds5err", "HID_ID=0003:0000054C:00000CE6\n", true, "scope=Device", "capacity=0", "status=Not charging");
            Battery(root, "c-xbox", "HID_ID=0005:0000045E:000002FD\nHID_NAME=Xbox Wireless Controller\nHID_UNIQ=aa:bb:cc:dd:ee:02\n", true, "scope=Device", "capacity_level=Normal", "status=Discharging");
            Battery(root, "d-mouse", "HID_ID=0003:0000046D:00004079\nHID_NAME=Logitech Mouse\n", false, "scope=Device", "capacity=80", "status=Discharging");
            string xb = Path.Combine(root, "xb");
            foreach (var (n, level) in new[] { ("gip0.0", "Low"), ("gip1.0", "Normal"), ("xpadneo_battery_0", "High"), ("xpadneo_battery_1", "Full"), ("nintendo", "Critical"), ("nintendo2", "Low") })
                Battery(xb, n, "", true, "scope=Device", "capacity_level=" + level, "status=Discharging", "model_name=Pad");
            Battery(xb, "gip9.0", "", true, "scope=Device", "capacity_level=Unknown", "status=Not charging", "model_name=Wired");
            Battery(xb, "dongle", "HID_ID=0003:0000054C:00000BA0\n", true, "scope=Device", "capacity=100", "status=Unknown");
            Eq("0,1,0,1,2,3", string.Join(",", LinuxSource.FromSysfs(xb, false).Select(r => r.Level)), "driver levels; wired pad and empty dongle skipped");
            Directory.Delete(xb, true);

            var l = LinuxSource.FromSysfs(root, false);
            Eq("DualSense (Bluetooth): 75%|DualSense (USB): not charging: voltage or temperature out of range|Xbox Wireless Controller (Bluetooth): medium",
                string.Join("|", l.Select(r => r.Describe())), "sysfs");

            Func<string, string, bool, int, string> dev = (mac, name, con, pct) => "\"/org/bluez/hci0/" + mac.Replace(':', '_') + "\":{\"org.bluez.Device1\":{\"Address\":{\"type\":\"s\",\"data\":\"" + mac
                + "\"},\"Alias\":{\"type\":\"s\",\"data\":\"" + name + "\"},\"Connected\":{\"type\":\"b\",\"data\":" + (con ? "true" : "false") + "}},\"org.bluez.Battery1\":{\"Percentage\":{\"type\":\"y\",\"data\":" + pct + "}}}";
            var b = LinuxSource.FromBlueZ("{\"type\":\"a{oa{sa{sv}}}\",\"data\":[{\"/org/bluez\":{}," + dev("AA:BB:CC:DD:EE:02", "Xbox Wireless Controller", true, 69) + ","
                + dev("AA:BB:CC:DD:EE:03", "Xbox Wireless Controller", false, 10) + "," + dev("AA:BB:CC:DD:EE:04", "Headphones", true, 40) + "}]}");
            Eq("Xbox Wireless Controller (Bluetooth): 69%", string.Join("|", b.Select(r => r.Describe())), "bluez");
            Eq("75,-1,69", string.Join(",", LinuxSource.Merge(l, b).Select(r => r.Percent)), "exact value wins over coarse one");
            Eq(0, LinuxSource.FromBlueZ("garbage").Count + LinuxSource.FromBlueZ(null).Count + LinuxSource.FromBlueZ("{\"data\":[]}").Count, "bad bluez output");

            var s = new FileStore(root + "/cfg/state"); s.Set("a=b:c", 5); s.Set("a=b:c", 7);
            Eq(7, new FileStore(root + "/cfg/state").Get("a=b:c"), "file store");
            Eq(true, Desktop.DesktopEntry("/a b/100%$x").Contains("Exec=\"/a b/100%%\\\\$x\"\n"), "desktop entry quoting");
            Eq("&lt;b&gt;A&amp;B", Desktop.EscapeMarkup("<b>A&B"), "notification markup");
            string path = Environment.GetEnvironmentVariable("PATH"), cwd = Directory.GetCurrentDirectory();
            try
            {
                Directory.CreateDirectory(root + "/bin"); File.WriteAllText(root + "/bin/cbhelper", "");
                Directory.SetCurrentDirectory(root + "/bin");
                Environment.SetEnvironmentVariable("PATH", "." + Path.PathSeparator + Path.PathSeparator + root);
                Eq(null, Desktop.FindProgram("cbhelper"), "helper not taken from the current directory");
                Environment.SetEnvironmentVariable("PATH", "." + Path.PathSeparator + root + "/bin");
                Eq(Path.Combine(root + "/bin", "cbhelper"), Desktop.FindProgram("cbhelper"), "helper found in PATH");
            }
            finally { Environment.SetEnvironmentVariable("PATH", path); Directory.SetCurrentDirectory(cwd); }
            Eq(true, Desktop.LaunchAgent("/a&b").Contains("/a&amp;b<"), "plist escaping");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    static void OldCopies()
    {
        const string exe = @"C:\Users\a b\AppData\Local\Programs\ControllerBattery\ControllerBattery.exe";
        Func<string, bool> old = c => OldCopy.IsStartedBy(c, exe);
        Eq(false, old("\"" + exe + "\""), "installed copy");
        Eq(false, old("\"" + exe.ToUpperInvariant() + "\" --x"), "installed copy, other case");
        Eq(false, old(exe), "installed copy, unquoted with space");
        Eq(true, old(@"""C:\Users\a b\source\ControllerBattery\ControllerBattery.exe"""), "old folder");
        Eq(true, old(@"C:\Users\a b\Downloads\ControllerBattery (1).exe"), "download copy, unquoted");
        Eq(true, old("ControllerBattery.exe"), "no folder");
        Eq(false, old(@"""C:\tools\7z.exe"" a x.zip C:\old\ControllerBattery.exe"), "only an argument");
        Eq(false, old(@"C:\ControllerBattery\other.exe"), "other program in our folder");
        Eq(false, old(null) || old("") || old("\"\""), "empty");
    }

    static int Main()
    {
        Sony(); Voltage(); Smoothing(); Connecting(); Release(); OldCopies(); Linux();
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }
}
