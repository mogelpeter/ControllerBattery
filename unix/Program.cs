// ControllerBattery for Linux and macOS: tray icons showing game controller battery levels. Shared logic: ../Core.cs.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;

namespace ControllerBattery
{
    static class Collector
    {
        static readonly IStore store = new FileStore(Path.Combine(Desktop.ConfigDir, "state"));
        static readonly Smoother smoother = new Smoother(store);
        static readonly VoltageEstimator voltage = new VoltageEstimator(store);

        static readonly Dictionary<string, System.Diagnostics.Stopwatch> seen = new Dictionary<string, System.Diagnostics.Stopwatch>();

        public static bool Precise
        {
            get { return store.Get("precise") == 1; }
            set { store.Set("precise", value ? 1 : 0); }
        }

        // On macOS this must run on the main thread.
        public static List<Reading> Collect(bool precise)
        {
            var list = OperatingSystem.IsMacOS() ? MacSource.Collect() : LinuxSource.Collect(precise);
            foreach (string gone in seen.Keys.Where(k => !list.Any(r => r.Key == k)).ToList()) seen.Remove(gone);
            foreach (var r in list)
            {
                if (!seen.TryGetValue(r.Key, out var since)) seen[r.Key] = since = System.Diagnostics.Stopwatch.StartNew();
                if (FreshConnection.IsPlaceholder(r, since.ElapsedMilliseconds)) r.Provisional = true;
            }
            smoother.Apply(list);
            voltage.Apply(list, precise);
            return list;
        }
    }

    class App : Application
    {
        const int SlotCount = 4;
        readonly TrayIcon[] slots = new TrayIcon[SlotCount];
        readonly string[] sigs = new string[SlotCount];
        readonly List<string> order = new List<string>();
        readonly LowBatteryAlert alert = new LowBatteryAlert();
        readonly ConnectWatcher connects = new ConnectWatcher();
        readonly DispatcherTimer poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(OperatingSystem.IsMacOS() ? 5 : 15) };
        readonly DispatcherTimer updateTimer = new DispatcherTimer { Interval = TimeSpan.FromDays(1) };
        List<Reading> current = new List<Reading>();
        readonly DispatcherTimer debounce = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        FileSystemWatcher devices; // Linux: notices connected and removed controllers at once
        ReleaseInfo update;
        string menuSig;
        bool busy, again, updateNotified; // again: a device change arrived during a poll

        public override void OnFrameworkInitializationCompleted()
        {
            var icons = new TrayIcons();
            for (int i = 0; i < SlotCount; i++) icons.Add(slots[i] = new TrayIcon { IsVisible = false, Menu = new NativeMenu() });
            TrayIcon.SetIcons(this, icons);
            Apply(current);
            poll.Tick += (s, e) => Refresh();
            poll.Start();
            debounce.Tick += (s, e) => { debounce.Stop(); Refresh(); };
            if (OperatingSystem.IsLinux()) WatchDevices();
            updateTimer.Tick += (s, e) => CheckUpdate(false);
            updateTimer.Start();
            if (PlatformSettings != null) PlatformSettings.ColorValuesChanged += (s, e) => Apply(current);
            // macOS announces controllers through the run loop, which only starts after this method.
            if (OperatingSystem.IsMacOS()) RefreshSoon(); else Refresh();
            CheckUpdate(false);
            base.OnFrameworkInitializationCompleted();
        }

        void WatchDevices()
        {
            try
            {
                devices = new FileSystemWatcher("/dev/input") { NotifyFilter = NotifyFilters.FileName };
                devices.Created += (s, e) => Dispatcher.UIThread.Post(RefreshSoon);
                devices.Deleted += (s, e) => Dispatcher.UIThread.Post(RefreshSoon);
                devices.EnableRaisingEvents = true;
            }
            catch (Exception e) when (e is IOException || e is ArgumentException) { } // polling still finds them
        }

        void RefreshSoon() { debounce.Stop(); debounce.Start(); }

        async void Refresh()
        {
            if (busy) { again = true; return; }
            busy = true;
            again = false;
            try
            {
                bool precise = Collector.Precise;
                var list = OperatingSystem.IsMacOS() ? Collector.Collect(precise) : await Task.Run(() => Collector.Collect(precise));
                Apply(list);
                foreach (var n in Notice.Collect(list, connects, alert)) Desktop.Notify(n.Title, n.Text, n.Low);
            }
            catch (Exception e) { Console.Error.WriteLine("Refresh failed: " + e.Message); } // keep the tray alive, retry on the next tick
            finally { busy = false; }
            if (connects.Waiting || again) RefreshSoon();
        }

        void Apply(List<Reading> list)
        {
            order.RemoveAll(k => !list.Any(r => r.Key == k));
            foreach (var r in list) if (!order.Contains(r.Key)) order.Add(r.Key);
            current = list = list.OrderBy(r => order.IndexOf(r.Key)).ToList();

            bool light = LightPanel();
            for (int i = 0; i < SlotCount; i++)
            {
                Reading r = i < list.Count ? list[i] : null;
                if (r == null && i > 0) { slots[i].IsVisible = false; continue; }
                string sig = light + "|" + (r == null ? "none" : r.Percent + "|" + r.Level + "|" + r.State);
                if (sig != sigs[i]) { slots[i].Icon = TrayRenderer.Render(r, light); sigs[i] = sig; }
                slots[i].ToolTipText = r == null ? "No controller connected" : r.Describe();
                slots[i].IsVisible = true;
            }
            BuildMenus();
        }

        // GNOME's top bar is dark in both themes; elsewhere the panel follows the theme.
        bool LightPanel()
        {
            if ((Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Contains("GNOME", StringComparison.OrdinalIgnoreCase)) return false;
            return PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Light;
        }

        // Rebuilt only on changes, so an open menu isn't replaced under the pointer.
        void BuildMenus()
        {
            var lines = current.Select(r => r.Describe() + (r.Millivolts > 0 ? FormattableString.Invariant($" [{r.Millivolts / 1000.0:0.00} V]") : "")).ToList();
            if (lines.Count == 0) lines.Add("No controller connected");
            bool autostart = Desktop.Autostart, precise = Collector.Precise;
            string sig = string.Join("\n", lines) + autostart + precise + update?.Version;
            if (sig == menuSig) return;
            menuSig = sig;
            foreach (var slot in slots)
            {
                var items = slot.Menu.Items;
                items.Clear();
                foreach (string l in lines) items.Add(new NativeMenuItem(l) { IsEnabled = false });
                items.Add(new NativeMenuItemSeparator());
                items.Add(Item("Refresh now", Refresh));
                items.Add(Check("Start at login", autostart, () => { Desktop.Autostart = !autostart; }));
                if (OperatingSystem.IsLinux())
                    items.Add(Check("Precise DualSense level (experimental)", precise, () => { Collector.Precise = !precise; Refresh(); }));
                if (update != null)
                    items.Add(Item("Download " + update.Version, () => Desktop.OpenUrl("https://github.com/" + ReleaseInfo.Repo + "/releases/latest")));
                items.Add(Item("Check for updates (" + ReleaseInfo.Current + ")", () => CheckUpdate(true)));
                items.Add(Item("Exit", () => { if (ApplicationLifetime is IControlledApplicationLifetime l) l.Shutdown(); }));
            }
        }

        NativeMenuItem Item(string text, Action a)
        {
            var item = new NativeMenuItem(text);
            item.Click += (s, e) =>
            {
                try { a(); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Desktop.Notify("ControllerBattery", ex.Message, true); }
                BuildMenus();
            };
            return item;
        }

        NativeMenuItem Check(string text, bool on, Action a)
        {
            var item = Item(text, a);
            item.ToggleType = MenuItemToggleType.CheckBox;
            item.IsChecked = on;
            return item;
        }

        async void CheckUpdate(bool manual)
        {
            ReleaseInfo info = null;
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("ControllerBattery");
                info = ReleaseInfo.Parse(await http.GetStringAsync(ReleaseInfo.ApiUrl));
            }
            catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException) { }
            if (info != null) update = info.IsNewer ? info : null;
            BuildMenus();
            if (update != null && (manual || !updateNotified))
            {
                updateNotified = true;
                Desktop.Notify("ControllerBattery", "Version " + update.Version + " is available.", false);
            }
            else if (manual)
                Desktop.Notify("ControllerBattery", info == null ? "Could not reach GitHub." : "You have the newest version (" + ReleaseInfo.Current + ").", false);
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            {
                Console.Error.WriteLine("This build is for Linux and macOS. Use build.bat on Windows.");
                return 1;
            }
            if (args.Length > 0 && args[0] == "--once")
            {
                if (OperatingSystem.IsMacOS()) MacSource.WaitForControllers(1.5);
                var list = Collector.Collect(args.Contains("--precise") || Collector.Precise);
                if (list.Count == 0) Console.WriteLine("No controller connected");
                foreach (var r in list) Console.WriteLine(r.Describe() + (r.Millivolts > 0 ? " [" + r.Millivolts + " mV]" : ""));
                return 0;
            }
            if (args.Length > 1 && args[0] == "--autostart")
            {
                Desktop.Autostart = args[1] == "on";
                return 0;
            }

            using var instance = Desktop.Lock();
            if (instance == null) return 0;
            return AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .With(new MacOSPlatformOptions { ShowInDock = false })
                .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
        }
    }
}
