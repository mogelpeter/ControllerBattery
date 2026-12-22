// Platform-independent part, shared by the Windows build (csc, C# 5) and the Linux/macOS build (unix/).
// Keep this file C# 5 compatible.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

[assembly: AssemblyVersion("1.2.1.0")]
[assembly: AssemblyFileVersion("1.2.1.0")]

namespace ControllerBattery
{
    enum ChargeState { Unknown, Discharging, Charging, Full }

    class Reading
    {
        public string Key;
        public string Name;
        public string Link;
        public int Percent = -1;    // 0-100, -1 if unknown
        public int Level = -1;      // 0-3 coarse level (XInput, some Linux drivers), -1 if unknown
        public ChargeState State = ChargeState.Unknown;
        public int Millivolts = -1; // DualSense cell voltage, only read when "precise" is on
        public int ProductId;       // 0 if unknown
        public bool Provisional = false; // a better value is expected soon (Bluetooth controller just connected)
        public bool SessionKey = false;  // Key is only valid while the app runs, don't persist anything under it
        public string Note;         // reason when no value is available

        public bool PluggedIn { get { return State == ChargeState.Charging || State == ChargeState.Full; } }

        // Value for the icon and the low-battery warning; -1 if unknown.
        public int EffectivePercent
        {
            get { return Percent >= 0 ? Percent : Level >= 0 ? new[] { 5, 20, 60, 100 }[Level] : -1; }
        }

        public string BatteryText()
        {
            string v;
            if (Percent >= 0) v = Percent + "%";
            else if (Level >= 0) v = new[] { "empty", "low", "medium", "full" }[Level];
            else v = Note ?? "unknown";
            if (State == ChargeState.Charging) v += ", charging";
            else if (State == ChargeState.Full) v += ", fully charged";
            return v;
        }

        public string Describe() { return Name + " (" + Link + "): " + BatteryText(); }
    }

    // Recognises autostart commands of copies outside the install folder (the first versions had no installer).
    static class OldCopy
    {
        static readonly Regex Program = new Regex(@"^\s*(?:""(?<p>[^""]+)""|(?<p>.+?\.exe)(?=\s|$))", RegexOptions.IgnoreCase);
        static readonly Regex OwnName = new Regex(@"(^|[\\/])ControllerBattery[^\\/]*\.exe$", RegexOptions.IgnoreCase);

        // Only looks at the program that is started, not at its arguments.
        public static bool IsStartedBy(string command, string installedExe)
        {
            Match m = Program.Match(command ?? "");
            if (!m.Success) return false;
            string p = m.Groups["p"].Value;
            return OwnName.IsMatch(p) && !string.Equals(p, installedExe, StringComparison.OrdinalIgnoreCase);
        }
    }

    // Small persistent integer storage (registry on Windows, a text file elsewhere).
    interface IStore
    {
        int? Get(string name);
        void Set(string name, int value);
    }

    interface IFeatureIo
    {
        bool SetFeature(byte[] report);
        bool GetFeature(byte[] report); // report[0] = report ID
    }

    enum ParseResult { OtherReport, BadChecksum, NoController, Ok }

    // DualSense / DualShock 4 report formats. References: Linux hid-playstation.c, SDL SDL_hidapi_ps4/ps5.c.
    static class SonyProtocol
    {
        public const int BtReportLength = 78;
        const byte InputSeed = 0xA1, SetFeatureSeed = 0x53;

        public static bool IsDualSense(int pid) { return pid == 0x0CE6 || pid == 0x0DF2; }
        public static bool IsDualShock4(int pid) { return pid == 0x05C4 || pid == 0x09CC || pid == 0x0BA0; }
        public static bool IsDongle(int pid) { return pid == 0x0BA0; }

        public static string NameOf(int pid)
        {
            return pid == 0x0DF2 ? "DualSense Edge" : IsDualSense(pid) ? "DualSense" : "DualShock 4";
        }

        // Reads battery level and charge state from an input report. r is filled for Ok and BadChecksum.
        public static ParseResult ParseInput(Reading r, byte[] buf, int n, int pid, bool bt)
        {
            bool ds5 = IsDualSense(pid);
            byte want = bt ? (ds5 ? (byte)0x31 : (byte)0x11) : (byte)0x01;
            int off = ds5 ? (bt ? 54 : 53) : (bt ? 32 : 30);
            if (n <= off + 1 || buf[0] != want) return ParseResult.OtherReport;
            if (IsDongle(pid) && (buf[off + 1] & 0x04) != 0) return ParseResult.NoController;
            if (ds5) ParseDualSense(r, buf[off]); else ParseDualShock4(r, buf[off]);
            if (bt && n >= BtReportLength &&
                Crc32(InputSeed, buf, BtReportLength - 4) != BitConverter.ToUInt32(buf, BtReportLength - 4))
                return ParseResult.BadChecksum;
            return ParseResult.Ok;
        }

        // The controller reports 0 = 0-9 %, 1 = 10-19 %, ... 10 = 100 %; show the middle of the step.
        public static int StepToPercent(int level) { return Math.Min(level * 10 + 5, 100); }

        static void Fill(Reading r, int percent, ChargeState state, string note)
        {
            r.Percent = percent; r.State = state; r.Note = note;
        }

        public static void ParseDualSense(Reading r, byte s)
        {
            int level = s & 0x0F;
            switch (s >> 4)
            {
                case 0x0: Fill(r, StepToPercent(level), ChargeState.Discharging, null); break;
                case 0x1: Fill(r, StepToPercent(level), ChargeState.Charging, null); break;
                case 0x2: Fill(r, 100, ChargeState.Full, null); break;
                case 0xA: Fill(r, -1, ChargeState.Unknown, "not charging: voltage or temperature out of range"); break;
                case 0xB: Fill(r, -1, ChargeState.Unknown, "not charging: temperature error"); break;
                default: Fill(r, -1, ChargeState.Unknown, "charging error"); break;
            }
        }

        public static void ParseDualShock4(Reading r, byte s)
        {
            int level = s & 0x0F;
            if ((s & 0x10) == 0) Fill(r, StepToPercent(level), ChargeState.Discharging, null);
            else if (level <= 10) Fill(r, StepToPercent(level), ChargeState.Charging, null);
            else if (level == 11) Fill(r, 100, ChargeState.Full, null);
            else if (level == 14) Fill(r, -1, ChargeState.Unknown, "not charging: voltage or temperature out of range");
            else Fill(r, -1, ChargeState.Unknown, "charging error");
        }

        // DualSense cell voltage in mV, or -1. Factory test command "battery voltage" (device 2, action 6; read-only):
        // SET 0x80, then poll 0x81 until it echoes the command with status 2 (done). Same exchange as
        // dualshock-tools and daidr/dualsense-tester. Never send other commands here: 0x80 can also write to the NVS.
        public static int ReadMillivolts(IFeatureIo io, bool bt, int featureLength)
        {
            const int reportLength = 64;
            const byte device = 2, action = 6;
            if (featureLength < reportLength) return -1;
            var cmd = new byte[featureLength];
            cmd[0] = 0x80; cmd[1] = device; cmd[2] = action;
            if (bt) BitConverter.GetBytes(Crc32(SetFeatureSeed, cmd, reportLength - 4)).CopyTo(cmd, reportLength - 4);
            if (!io.SetFeature(cmd)) return -1;
            for (int i = 0; i < 5; i++)
            {
                var res = new byte[featureLength];
                res[0] = 0x81;
                if (!io.GetFeature(res)) return -1;
                if (res[1] == device && res[2] == action && res[3] == 2)
                {
                    int mv = res[4] | res[5] << 8;
                    return mv >= 2500 && mv <= 4500 ? mv : -1;
                }
                System.Threading.Thread.Sleep(10);
            }
            return -1;
        }

        static readonly uint[] table = MakeTable();

        static uint[] MakeTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                t[i] = c;
            }
            return t;
        }

        // CRC-32 over the Bluetooth HID header byte followed by the report.
        public static uint Crc32(byte seed, byte[] data, int len)
        {
            uint c = 0xFFFFFFFF;
            c = table[(c ^ seed) & 0xFF] ^ (c >> 8);
            for (int i = 0; i < len; i++) c = table[(c ^ data[i]) & 0xFF] ^ (c >> 8);
            return ~c;
        }
    }

    // Refines the DualSense's 10 % steps with the cell voltage. There is no published voltage curve for the
    // controller, so nothing is guessed: the voltage at which the controller itself switches from one step to the
    // next is learned, and later readings are interpolated between the two learned edges of the current step.
    // Until both edges are known, the middle of the step is shown. The result never leaves the reported step.
    class VoltageEstimator
    {
        class Track { public int Step, Shown = -1; public readonly Queue<int> Samples = new Queue<int>(); }

        const int Window = 5, MaxWobble = 3;
        readonly IStore store;
        readonly Dictionary<string, Track> tracks = new Dictionary<string, Track>();

        public VoltageEstimator(IStore store) { this.store = store; }

        // Run after the Smoother: it removes flicker between two steps, which would be learned as wrong edges.
        public void Apply(List<Reading> list, bool enabled)
        {
            if (!enabled) { tracks.Clear(); return; }
            foreach (string gone in tracks.Keys.Where(k => !list.Any(r => r.Key == k)).ToList()) tracks.Remove(gone);
            foreach (var r in list)
            {
                if (r.State != ChargeState.Discharging || r.Percent < 0) { tracks.Remove(r.Key); continue; }
                r.Percent = Refine(r.Key, r.Percent / 10, r.Millivolts);
            }
        }

        static string Edge(string key, int step) { return "edge:" + key + ":" + step; }

        // Edge(step) = voltage at which the controller dropped into that step (its upper end).
        int Refine(string key, int step, int mv)
        {
            Track t;
            if (!tracks.TryGetValue(key, out t)) tracks[key] = t = new Track { Step = step };
            if (mv < 0) // failed read: keep showing the last value of this step
            {
                if (t.Step != step) { t.Step = step; t.Shown = -1; t.Samples.Clear(); }
                return t.Shown >= 0 ? t.Shown : SonyProtocol.StepToPercent(step);
            }
            t.Samples.Enqueue(mv);
            if (t.Samples.Count > Window) t.Samples.Dequeue();
            int median = t.Samples.OrderBy(v => v).ElementAt(t.Samples.Count / 2); // load (rumble) makes it sag briefly

            if (step == t.Step - 1 && t.Samples.Count == Window)
            {
                int? old = store.Get(Edge(key, step));
                store.Set(Edge(key, step), old.HasValue ? (old.Value * 3 + median) / 4 : median);
            }
            if (step != t.Step) { t.Step = step; t.Shown = -1; }
            if (t.Samples.Count < Window) return SonyProtocol.StepToPercent(step); // a single sample may be off

            int? top = store.Get(Edge(key, step)), bottom = store.Get(Edge(key, step - 1));
            if (step < 1 || step > 9 || !top.HasValue || !bottom.HasValue || top.Value - bottom.Value < 10)
                return SonyProtocol.StepToPercent(step);
            double f = (median - bottom.Value) / (double)(top.Value - bottom.Value);
            int pct = step * 10 + (int)Math.Round(9 * Math.Max(0, Math.Min(1, f)));
            if (t.Shown < 0 || pct < t.Shown || pct > t.Shown + MaxWobble) t.Shown = pct; // hide small upward wobble
            return t.Shown;
        }
    }

    // Batteries recover a little after resting, so the reported level creeps back up (65 -> 70 the next morning) or
    // flips between two steps. Small rises are ignored; RiseThreshold or more counts as recharged/new batteries.
    // Sources without charge state (Xbox on AA cells) keep their last value across restarts.
    class Smoother
    {
        const int RiseThreshold = 15;
        readonly IStore store;
        readonly Dictionary<string, int> session = new Dictionary<string, int>();

        public Smoother(IStore store) { this.store = store; }

        public void Apply(List<Reading> list)
        {
            foreach (string gone in session.Keys.Where(k => !list.Any(r => r.Key == k)).ToList()) session.Remove(gone);
            foreach (var r in list)
            {
                if (r.PluggedIn) { session.Remove(r.Key); continue; }
                if (r.Percent < 0 || r.Provisional) continue;
                bool persist = r.State == ChargeState.Unknown && !r.SessionKey;
                int s;
                int? prev = session.TryGetValue(r.Key, out s) ? s : persist ? store.Get(r.Key) : null;
                if (prev.HasValue && r.Percent > prev.Value && r.Percent - prev.Value < RiseThreshold)
                    r.Percent = prev.Value;
                else if (persist && prev != r.Percent)
                    store.Set(r.Key, r.Percent);
                session[r.Key] = r.Percent;
            }
        }
    }

    // Decides when to show a low-battery notification: once at 20 % and once at 10 %, re-armed above 30 % or on charge.
    class LowBatteryAlert
    {
        readonly Dictionary<string, int> warned = new Dictionary<string, int>();

        public bool ShouldWarn(Reading r)
        {
            int pct = r.EffectivePercent;
            if (r.PluggedIn || pct > 30) { warned.Remove(r.Key); return false; }
            if (pct < 0 || pct > 20) return false;
            int threshold = pct <= 10 ? 10 : 20, already;
            if (warned.TryGetValue(r.Key, out already) && already <= threshold) return false;
            warned[r.Key] = threshold;
            return true;
        }
    }

    // Finds newly connected controllers for the "connected" notification. Those already there at the start are not
    // reported. A controller without a battery value yet gets a few more polls to deliver one.
    class ConnectWatcher
    {
        const int MaxWaits = 3, MaxProvisionalWaits = 10; // polls; the latter outlasts FreshConnection.SettleMs
        HashSet<string> known; // null before the first poll
        readonly Dictionary<string, int> waits = new Dictionary<string, int>();

        // True if a new controller is still waiting for its battery value: poll again soon.
        public bool Waiting { get { return waits.Count > 0; } }

        public List<Reading> Update(List<Reading> list)
        {
            var added = new List<Reading>();
            if (known == null) { known = new HashSet<string>(list.Select(r => r.Key)); return added; }
            known.RemoveWhere(k => !list.Any(r => r.Key == k));
            foreach (string gone in waits.Keys.Where(k => !list.Any(r => r.Key == k)).ToList()) waits.Remove(gone);
            foreach (var r in list)
            {
                if (known.Contains(r.Key)) continue;
                int n;
                waits.TryGetValue(r.Key, out n);
                if (r.Provisional ? n < MaxProvisionalWaits : r.EffectivePercent < 0 && n < MaxWaits) { waits[r.Key] = n + 1; continue; }
                waits.Remove(r.Key);
                known.Add(r.Key);
                added.Add(r);
            }
            return added;
        }
    }

    // One notification per controller and poll: connected, battery low, or both in one.
    class Notice
    {
        public Reading Reading;
        public bool Connected, Low;

        public string Title { get { return Reading.Name + (Connected ? Low ? " connected, battery low" : " connected" : " battery low"); } }
        public string Text { get { return Reading.EffectivePercent < 0 ? "Battery level unknown" : Reading.BatteryText(); } }

        public static List<Notice> Collect(List<Reading> list, ConnectWatcher connects, LowBatteryAlert alert)
        {
            List<Reading> added = connects.Update(list);
            var notices = new List<Notice>();
            foreach (var r in list)
            {
                var n = new Notice { Reading = r, Connected = added.Contains(r), Low = !r.Provisional && alert.ShouldWarn(r) };
                if (n.Connected || n.Low) notices.Add(n);
            }
            return notices;
        }
    }

    // Xbox controllers report a placeholder (50 %) for about 5 s after connecting over Bluetooth. Until the connection
    // has settled, a live value only counts if it fits the last level the system knows.
    static class FreshConnection
    {
        public const int SettleMs = 10000;
        const int Tolerance = 5;
        public static bool Trust(int live, int known, long msSinceSeen)
        {
            return msSinceSeen >= SettleMs || Math.Abs(live - known) <= Tolerance;
        }

        // For systems that don't tell the last level: only the placeholder itself is suspicious.
        public static bool IsPlaceholder(Reading r, long msSinceSeen)
        {
            return msSinceSeen < SettleMs && r.Percent == 50 && r.Name.IndexOf("xbox", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    // Newest GitHub release, parsed from the releases/latest API answer.
    class ReleaseInfo
    {
        public const string Repo = "mogelpeter/ControllerBattery";
        public const string ApiUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";

        public Version Version;
        public string Url;    // download of ControllerBattery.exe, null if the release has none
        public string Sha256; // null if GitHub gave no digest

        public static Version Current
        {
            get { Version v = Assembly.GetExecutingAssembly().GetName().Version; return new Version(v.Major, v.Minor, v.Build); }
        }

        public bool IsNewer { get { return Version > Current; } }

        public static ReleaseInfo Parse(string json)
        {
            Match tag = Regex.Match(json, @"""tag_name""\s*:\s*""v?(\d+)\.(\d+)(?:\.(\d+))?""");
            if (!tag.Success) return null;
            var info = new ReleaseInfo();
            info.Version = new Version(int.Parse(tag.Groups[1].Value), int.Parse(tag.Groups[2].Value),
                tag.Groups[3].Success ? int.Parse(tag.Groups[3].Value) : 0);
            Match url = Regex.Match(json, @"""browser_download_url""\s*:\s*""([^""]*/ControllerBattery\.exe)""");
            if (url.Success)
            {
                info.Url = url.Groups[1].Value;
                // "digest" precedes "browser_download_url" within an asset; take the last one before our URL.
                Match d = Regex.Match(json.Substring(0, url.Index), @"""digest""\s*:\s*(?:null|""sha256:([0-9a-fA-F]{64})"")",
                    RegexOptions.RightToLeft);
                if (d.Success && d.Groups[1].Success) info.Sha256 = d.Groups[1].Value.ToLowerInvariant();
            }
            return info;
        }
    }

    static class GamepadNames
    {
        static readonly Regex Filter = new Regex(@"controller|gamepad|joy-?con|joystick|8bitdo|dualsense|dualshock|xpadneo", RegexOptions.IgnoreCase);
        public static bool Matches(string name) { return name != null && Filter.IsMatch(name); }
    }
}
