// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Drawing;

internal static class Win
{
    [DllImport("user32.dll")]
    internal static extern uint GetCaretBlinkTime();
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetCaretBlinkTime(uint value);
    internal static bool SetBlink(uint value)
    {
        return value != 0 && SetCaretBlinkTime(value) && GetCaretBlinkTime() == value;
    }
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    static extern bool GetOption(uint action, uint ui, out uint value, uint flags);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    static extern bool SetOption(uint action, uint ui, IntPtr value, uint flags);
    internal static int CaretWidth()
    {
        uint value;
        return GetOption(0x2006, 0, out value, 0) ? (int)Math.Max(1u, Math.Min(20u, value)) : 1;
    }
    internal static bool SetWidth(int n)
    {
        return n >= 1 && n <= 5 && SetOption(0x2007, 0, (IntPtr)n, 3) && CaretWidth() == n;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int L, T, R, B;
        public int Height
        {
            get {
                return B - T;
            }
        }
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Gui
    {
        public int size, flags;
        public IntPtr active, focus, capture, menu, move, caret;
        public Rect box;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Input
    {
        public int size;
        public uint time;
    }
    [DllImport("user32.dll")]
    internal static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")]
    internal static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")]
    internal static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    internal static extern bool LogicalToPhysicalPointForPerMonitorDPI(IntPtr hwnd, ref Point p);
    [DllImport("user32.dll")]
    internal static extern bool GetGUIThreadInfo(uint thread, ref Gui g);
    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    internal static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")]
    internal static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]
    internal static extern bool GetWindowRect(IntPtr hwnd, out Rect r);
    [DllImport("user32.dll")]
    internal static extern bool ClientToScreen(IntPtr hwnd, ref Point p);
    [DllImport("user32.dll")]
    internal static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")]
    internal static extern IntPtr GetAncestor(IntPtr hwnd, uint type);
    [DllImport("user32.dll")]
    internal static extern int GetWindowLong(IntPtr hwnd, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetClassName(IntPtr hwnd, StringBuilder b, int n);
    [DllImport("user32.dll")]
    internal static extern bool GetLastInputInfo(ref Input info);
    [DllImport("oleacc.dll")]
    internal static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint id, ref Guid iid, [
        MarshalAs(UnmanagedType.Interface)
    ] out Accessibility.IAccessible obj);
    internal static string Class(IntPtr h)
    {
        var b = new StringBuilder(160);
        GetClassName(h, b, b.Capacity);
        return b.ToString();
    }
    internal static Gui Current()
    {
        Gui g = new Gui();
        g.size = Marshal.SizeOf(typeof(Gui));
        GetGUIThreadInfo(0, ref g);
        return g;
    }

    [DllImport("user32.dll")]
    internal static extern bool IsHungAppWindow(IntPtr hwnd);
    internal delegate void EventCallback(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread,
                                         uint time);
    [DllImport("user32.dll")]
    internal static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr dll, EventCallback callback,
                                                  uint pid, uint thread, uint flags);
    [DllImport("user32.dll")]
    internal static extern bool UnhookWinEvent(IntPtr hook);
}
