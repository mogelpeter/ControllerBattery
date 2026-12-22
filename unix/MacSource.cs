// macOS battery source: Apple's GameController framework (GCController.battery, macOS 11+). It covers DualSense,
// DualShock 4, Xbox (Bluetooth) and Nintendo controllers without any permission prompt. Main thread only.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace ControllerBattery
{
    static class MacSource
    {
        const string ObjC = "/usr/lib/libobjc.A.dylib";
        const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        [DllImport(ObjC)] static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC)] static extern IntPtr objc_autoreleasePoolPush();
        [DllImport(ObjC)] static extern void objc_autoreleasePoolPop(IntPtr pool);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Send(IntPtr obj, IntPtr sel);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr SendIndex(IntPtr obj, IntPtr sel, nint index);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern float SendFloat(IntPtr obj, IntPtr sel);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern void SendBool(IntPtr obj, IntPtr sel, byte value);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern byte SendResponds(IntPtr obj, IntPtr sel, IntPtr arg);
        [DllImport(CoreFoundation)] static extern int CFRunLoopRunInMode(IntPtr mode, double seconds, byte returnAfterSource);

        static IntPtr controllerClass;
        static Dictionary<IntPtr, int> ids = new Dictionary<IntPtr, int>(); // controller object -> number, while connected
        static int lastId;

        static IntPtr Sel(string name) { return sel_registerName(name); }
        static bool Responds(IntPtr obj, string sel) { return SendResponds(obj, Sel("respondsToSelector:"), Sel(sel)) != 0; }
        static string Str(IntPtr s) { return s == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Send(s, Sel("UTF8String"))); }

        static bool Init()
        {
            if (controllerClass != IntPtr.Zero) return true;
            if (!NativeLibrary.TryLoad("/System/Library/Frameworks/GameController.framework/GameController", out _)) return false;
            controllerClass = objc_getClass("GCController");
            if (controllerClass == IntPtr.Zero) return false;
            // We never have the focus; without this, macOS 11.3+ stops updating controllers for us.
            if (Responds(controllerClass, "setShouldMonitorBackgroundEvents:"))
                SendBool(controllerClass, Sel("setShouldMonitorBackgroundEvents:"), 1);
            return true;
        }

        // Controllers are announced through the run loop; the command line mode has none, so spin it for a moment.
        public static void WaitForControllers(double seconds)
        {
            if (!Init()) return;
            Send(controllerClass, Sel("controllers"));
            IntPtr cf = NativeLibrary.Load(CoreFoundation);
            IntPtr mode = Marshal.ReadIntPtr(NativeLibrary.GetExport(cf, "kCFRunLoopDefaultMode"));
            var t = System.Diagnostics.Stopwatch.StartNew();
            while (t.Elapsed.TotalSeconds < seconds)
            {
                CFRunLoopRunInMode(mode, 0.1, 0);
                System.Threading.Thread.Sleep(10); // returns at once while the loop has no sources
            }
        }

        public static List<Reading> Collect()
        {
            var list = new List<Reading>();
            if (!Init()) return list;
            IntPtr pool = objc_autoreleasePoolPush();
            try
            {
                IntPtr array = Send(controllerClass, Sel("controllers"));
                nint count = Send(array, Sel("count"));
                var present = new Dictionary<IntPtr, int>();
                for (nint i = 0; i < count; i++)
                {
                    IntPtr c = SendIndex(array, Sel("objectAtIndex:"), i);
                    int id = present[c] = ids.TryGetValue(c, out int known) ? known : ++lastId;
                    if (!Responds(c, "battery")) continue;
                    IntPtr battery = Send(c, Sel("battery"));
                    if (battery == IntPtr.Zero) continue; // wired without battery
                    string name = Str(Send(c, Sel("vendorName"))) ?? "Controller";
                    var r = new Reading { Key = "gc:" + id, SessionKey = true, Name = name, Link = "macOS" };
                    float level = SendFloat(battery, Sel("batteryLevel"));
                    long state = Send(battery, Sel("batteryState")); // -1 unknown, 0 discharging, 1 charging, 2 full
                    r.State = state == 0 ? ChargeState.Discharging : state == 1 ? ChargeState.Charging
                        : state == 2 ? ChargeState.Full : ChargeState.Unknown;
                    if (r.State == ChargeState.Unknown && level <= 0) r.Note = "no battery data";
                    else r.Percent = Math.Clamp((int)Math.Round(level * 100), 0, 100);
                    list.Add(r);
                }
                ids = present;
            }
            finally { objc_autoreleasePoolPop(pool); }
            return list;
        }
    }
}
