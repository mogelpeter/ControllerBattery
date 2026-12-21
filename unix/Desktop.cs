// Settings, autostart, notifications and single-instance lock for Linux and macOS.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ControllerBattery
{
    // name=value lines in <config>/ControllerBattery/state
    class FileStore : IStore
    {
        readonly string file;
        readonly Dictionary<string, int> values = new Dictionary<string, int>();

        public FileStore(string file)
        {
            this.file = file;
            try
            {
                foreach (string line in File.ReadAllLines(file))
                {
                    int eq = line.LastIndexOf('='), v; // names may contain '='
                    if (eq > 0 && int.TryParse(line.Substring(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
                        values[line.Substring(0, eq)] = v;
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        public int? Get(string name) { lock (values) return values.TryGetValue(name, out int v) ? v : null; }

        public void Set(string name, int value)
        {
            lock (values)
            {
                values[name] = value;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    File.WriteAllLines(file + ".tmp", values.Select(p => p.Key + "=" + p.Value.ToString(CultureInfo.InvariantCulture)));
                    File.Move(file + ".tmp", file, true);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            }
        }
    }

    static class Desktop
    {
        static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // ~/.config on Linux ($XDG_CONFIG_HOME), ~/Library/Application Support on macOS
        static string Config => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        public static string ConfigDir => Path.Combine(Config, "ControllerBattery");

        static string AutostartFile => OperatingSystem.IsMacOS()
            ? Path.Combine(Home, "Library/LaunchAgents/com.mogelpeter.controllerbattery.plist")
            : Path.Combine(Config, "autostart/controllerbattery.desktop");

        public static bool Autostart
        {
            get => File.Exists(AutostartFile);
            set
            {
                if (!value) { File.Delete(AutostartFile); return; }
                string exe = Environment.ProcessPath;
                Directory.CreateDirectory(Path.GetDirectoryName(AutostartFile));
                File.WriteAllText(AutostartFile, OperatingSystem.IsMacOS() ? LaunchAgent(exe) : DesktopEntry(exe, IconFile()));
            }
        }

        // The app icon as a file for notifications and the autostart entry; null if it can't be written.
        static string IconFile()
        {
            string file = Path.Combine(ConfigDir, "icon.png");
            try
            {
                if (File.Exists(file)) return file;
                using var src = typeof(Desktop).Assembly.GetManifestResourceStream("icon.png");
                if (src == null) return null;
                Directory.CreateDirectory(ConfigDir);
                using var dst = File.Create(file);
                src.CopyTo(dst);
                return file;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return null; }
        }

        public static string DesktopEntry(string exe, string icon = null)
        {
            // Exec quoting per the Desktop Entry spec: \ " ` $ escaped inside quotes, the string escape doubles the
            // backslashes, and % starts a field code.
            string q = exe.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$")
                .Replace("\\", "\\\\").Replace("%", "%%");
            return "[Desktop Entry]\nType=Application\nName=ControllerBattery\nComment=Game controller battery level\nExec=\""
                + q + "\"\n" + (icon == null ? "" : "Icon=" + icon.Replace("\\", "\\\\") + "\n") + "Terminal=false\nX-GNOME-Autostart-enabled=true\n";
        }

        public static string LaunchAgent(string exe)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                + "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n"
                + "<plist version=\"1.0\"><dict>\n<key>Label</key><string>com.mogelpeter.controllerbattery</string>\n"
                + "<key>ProgramArguments</key><array><string>" + System.Security.SecurityElement.Escape(exe) + "</string></array>\n"
                + "<key>RunAtLoad</key><true/>\n<key>LimitLoadToSessionType</key><string>Aqua</string>\n</dict></plist>\n";
        }

        // Full path of a helper program, from the absolute PATH entries only; null if not installed. Process.Start with a
        // bare name would also run a file of that name from the app's folder or the current directory.
        public static string FindProgram(string name)
        {
            return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Where(Path.IsPathFullyQualified).Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
        }

        static void Start(string program, params string[] args)
        {
            program = FindProgram(program);
            if (program == null) return;
            try
            {
                var psi = new ProcessStartInfo(program);
                foreach (string a in args) psi.ArgumentList.Add(a);
                Process.Start(psi)?.Dispose();
            }
            catch (System.ComponentModel.Win32Exception) { } // not executable
        }

        public static void Notify(string title, string text, bool warning)
        {
            if (OperatingSystem.IsMacOS())
                Start("osascript", "-e", "on run argv", "-e", "display notification (item 1 of argv) with title (item 2 of argv)",
                    "-e", "end run", "--", text, title); // "--": device names may start with "-"
            else
                Start("notify-send", "-a", "ControllerBattery", "-i", warning ? "battery-caution" : IconFile() ?? "input-gaming", "--", title, EscapeMarkup(text));
        }

        // Linux notification bodies may contain markup; device names must not.
        public static string EscapeMarkup(string s) { return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;"); }

        public static void OpenUrl(string url) { Start(OperatingSystem.IsMacOS() ? "open" : "xdg-open", url); }

        // Null if another instance holds the lock. Keep the returned stream open.
        public static FileStream Lock()
        {
            Directory.CreateDirectory(ConfigDir);
            try { return new FileStream(Path.Combine(ConfigDir, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { return null; }
        }
    }
}
