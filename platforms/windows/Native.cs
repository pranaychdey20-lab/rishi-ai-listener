using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Interop;

namespace Margin
{
    internal sealed class StartupActivation : IDisposable
    {
        private const string ReceiverName = "Margin.Desktop.OpenWorkspace.v1";
        private const int OpenMessage = 0x8001;
        private static readonly IntPtr MessageOnlyParent = new IntPtr(-3);
        private readonly HwndSource receiver;
        private readonly Action open;

        public StartupActivation(Action open)
        {
            this.open = open;
            receiver = new HwndSource(new HwndSourceParameters(ReceiverName) { ParentWindow = MessageOnlyParent, WindowStyle = 0 });
            receiver.AddHook(Receive);
        }

        private IntPtr Receive(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == OpenMessage)
            {
                handled = true;
                open();
            }
            return IntPtr.Zero;
        }

        public static bool OpenRunningWindow()
        {
            var elapsed = Stopwatch.StartNew();
            do
            {
                IntPtr window = FindWindowEx(MessageOnlyParent, IntPtr.Zero, null, ReceiverName);
                if (window != IntPtr.Zero)
                {
                    uint pid;
                    GetWindowThreadProcessId(window, out pid);
                    if (pid != 0) AllowSetForegroundWindow(pid);
                    if (PostMessage(window, OpenMessage, IntPtr.Zero, IntPtr.Zero)) return true;
                }
                Thread.Sleep(50);
            } while (elapsed.ElapsedMilliseconds < 1500);
            return false;
        }

        public void Dispose() { receiver.Dispose(); }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string type, string name);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint pid);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    }

    internal static class Native
    {
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("dwmapi.dll")] internal static extern int DwmFlush();
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);

        public static bool ApplyCapturePreference(Window window, bool enabled)
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return false;
            uint desired = enabled ? 0x11u : 0u;
            uint actual;
            return SetWindowDisplayAffinity(handle, desired) && GetWindowDisplayAffinity(handle, out actual) && actual == desired;
        }

        public static bool RoundFrame(IntPtr handle)
        {
            const int round = 2;
            int preference = round;
            return DwmSetWindowAttribute(handle, 33, ref preference, sizeof(int)) >= 0;
        }

        public static void ColorFrame(IntPtr handle, System.Windows.Media.Color color)
        {
            int rgb = color.R | color.G << 8 | color.B << 16;
            DwmSetWindowAttribute(handle, 34, ref rgb, sizeof(int));
        }
    }

    internal sealed class TapTracker
    {
        private readonly HashSet<int> held = new HashSet<int>();
        private string candidate;
        private uint pressedAt;
        private bool releasing;

        public string Key(int key, bool down, uint time)
        {
            if (down)
            {
                if (!held.Add(key)) return null;
                if (releasing) { candidate = null; return null; }
                bool altGr = key == 165 && held.Count == 2 && held.Contains(162) && unchecked(time - pressedAt) < 40;
                candidate = altGr ? "165" : RishiShortcuts.Chord(held);
                pressedAt = time;
                return null;
            }
            if (!held.Remove(key)) return null;
            releasing = true;
            if (held.Count != 0) return null;
            string previous = candidate;
            candidate = null;
            releasing = false;
            return unchecked(time - pressedAt) <= 1500 ? previous : null;
        }
    }

    internal sealed class GlobalKeys : IDisposable
    {
        private readonly KeyProc callback;
        private readonly Action<string> onTap;
        private readonly TapTracker tracker = new TapTracker();
        private IntPtr hook;
        public bool Active { get { return hook != IntPtr.Zero; } }

        public GlobalKeys(Action<string> onTap)
        {
            this.onTap = onTap;
            callback = OnKey;
            hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
        }

        private IntPtr OnKey(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0)
            {
                int kind = message.ToInt32();
                var key = (KeyData)Marshal.PtrToStructure(data, typeof(KeyData));
                if ((key.Flags & 0x10) == 0 && (kind == 0x100 || kind == 0x104 || kind == 0x101 || kind == 0x105))
                {
                    string tap = tracker.Key((int)key.Key, kind == 0x100 || kind == 0x104, key.Time);
                    if (tap != null) onTap(tap);
                }
            }
            return CallNextHookEx(hook, code, message, data);
        }

        public void Dispose()
        {
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KeyData { public uint Key, Scan, Flags, Time; public UIntPtr Extra; }
        private delegate IntPtr KeyProc(int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int type, KeyProc function, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string module);
    }
}
