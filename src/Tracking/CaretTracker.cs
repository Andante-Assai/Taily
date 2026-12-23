// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using UIAutomationClient;

internal sealed class CaretTracker : IDisposable
{
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int button);
    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out Point position);
    volatile bool captureEdge;
    bool pointerDown;
    long clickUntil, refreshDue;
    Point clickPosition;
    IntPtr clickWindow;
    Spot beforeClick;
    bool ClickActive(long now)
    {
        return now < clickUntil && clickWindow == active;
    }
    void ObserveClick(long now)
    {
        bool down = (GetAsyncKeyState(1) & 0x8000) != 0;
        if (!captureEdge && down == pointerDown)
            return;
        captureEdge = false;
        pointerDown = down;
        Point pt;
        if (!GetCursorPos(out pt))
            return;
        IntPtr root = Win.GetAncestor(Win.WindowFromPoint(pt), 2);
        if (root == IntPtr.Zero)
            return;
        if (root != clickWindow || now >= clickUntil || down)
            beforeClick = previous;
        clickWindow = root;
        clickPosition = pt;
        clickUntil = now + 420;
        acquiring = now + 550;
        refreshDue = now + 35;
        checkedAt = -10000;
        lastBrowserCaret = -10000;
        continuity.Reset();
        wx.ProbeClick(root, pt, now);
    }
    // Keep the focus/caret event wakeup and a short, interruptible deadline.
    // Ordinary WaitOne(7) can round up to an entire Windows clock tick.
    [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", CharSet = CharSet.Unicode)]
    static extern IntPtr MakeDeadline(IntPtr attr, string name, uint flags, uint access);
    [DllImport("kernel32.dll", EntryPoint = "SetWaitableTimer")]
    static extern bool SetDeadline(IntPtr h, ref long due, int repeat, IntPtr cb, IntPtr state, bool resume);
    [DllImport("kernel32.dll")]
    static extern uint WaitForMultipleObjects(uint count, IntPtr[] handles, bool all, uint timeout);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
    IntPtr[] signals;
    void AwaitChange(int ms)
    {
        if (ms <= 12 && signals != null)
        {
            long due = -ms * 10000L;
            if (SetDeadline(signals[1], ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            {
                if (WaitForMultipleObjects(2, signals, false, 30) != uint.MaxValue)
                    return;
            }
        }
        wake.WaitOne(ms);
    }
    readonly EditorContinuity continuity = new EditorContinuity();
    readonly CaretFit fit = new CaretFit();
    readonly WeixinTracker wx;
    long lastWxCheck = -1000;
    public volatile bool WxFallback = true;
    bool recentlyActive;
    readonly VisualHints hints;
    public volatile bool SampleBackground = true;
    readonly Action<Spot> publish;
    readonly AutoResetEvent wake = new AutoResetEvent(false);
    volatile bool stop, paused, reset, refreshFocus;
    bool canRetry;
    int field;
    bool editSurface;
    long acquiring;
    public volatile int LastPoll = Environment.TickCount;
    volatile bool force;
    public void Resync()
    {
        force = true;
        wake.Set();
    }
    readonly Thread worker;
    readonly Win.EventCallback callback;
    readonly IntPtr[] hooks = new IntPtr[7];
    IUIAutomation uia;
    IUIAutomationCacheRequest props;
    long lastBrowserCaret = -10000;
    IUIAutomationElement element;
    Accessibility.IAccessible accessible, rootAccessible;
    Rectangle editorBounds;
    int inputHeight;
    IntPtr active, focus;
    bool denied, canText, chromium, terminal, weixin, desktopComposer, browser, typora;
    long lastMotion;
    long checkedAt;
    string klass;
    readonly Stopwatch clock = Stopwatch.StartNew();
    Spot previous;
    public CaretTracker(Action<Spot> changed)
    {
        publish = changed;
        hints = new VisualHints(wake);
        wx = new WeixinTracker(wake, clock);
        callback = OnEvent;
        uint[] ids = { 3, 0x8005, 0x800B, 0x8014, 0x800E, 8, 9 };
        for (int i = 0; i < ids.Length; i++)
            hooks[i] = Win.SetWinEventHook(ids[i], ids[i], IntPtr.Zero, callback, 0, 0, 0);
        worker = new Thread(Run);
        worker.IsBackground = true;
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }
    public void Pause(bool state)
    {
        paused = state;
        hints.Cancel();
        reset = true;
        wake.Set();
    }
    void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time)
    {
        if (paused || (ev == 0x800B && obj != -8))
            return;
        if ((ev == 0x800E || ev == 0x8014) && hwnd != active && hwnd != focus)
            return;
        if (ev == 3 && hwnd != active)
            reset = true;
        if (ev == 0x8005 || ev == 8 || ev == 9)
            refreshFocus = true;
        if (ev == 8 || ev == 9)
            captureEdge = true;
        wake.Set();
    }
    public void Dispose()
    {
        stop = true;
        foreach (var h in hooks)
            if (h != IntPtr.Zero)
                Win.UnhookWinEvent(h);
        wake.Set();
    }
    static void Release(object o)
    {
        if (o != null && Marshal.IsComObject(o))
            Marshal.ReleaseComObject(o);
    }
    void Clear()
    {
        wx.Forget();
        lastWxCheck = -1000;
        Release(element);
        element = null;
        Release(accessible);
        accessible = null;
        Release(rootAccessible);
        rootAccessible = null;
        editorBounds = Rectangle.Empty;
        inputHeight = 0;
        checkedAt = -10000;
        active = focus = IntPtr.Zero;
        denied = canText = chromium = editSurface = false;
        field = 0;
    }
    void Run()
    {
        IntPtr timer = MakeDeadline(IntPtr.Zero, null, 2, 0x100002);
        if (timer != IntPtr.Zero)
            signals = new[] { wake.SafeWaitHandle.DangerousGetHandle(), timer };
        try
        {
            uia = new CUIAutomation8();
            var u = (IUIAutomation2)uia;
            u.ConnectionTimeout = 250;
            u.TransactionTimeout = 180;
            var cache = uia.CreateCacheRequest();
            foreach (int property in new[] { 30000, 30001, 30003, 30008, 30012, 30019, 30040 })
                cache.AddProperty(property);
            props = cache;
        }
        catch
        {
        }
        var input = new Win.Input { size = 8 };
        uint last = 0;
        long recent = 0, missing = -1;
        while (!stop)
        {
            try
            {
                LastPoll = Environment.TickCount;
                if (force)
                {
                    force = false;
                    previous = new Spot();
                }
                if (reset)
                {
                    reset = false;
                    Clear();
                    missing = -1;
                    if (paused || previous.Window != Win.GetForegroundWindow())
                        Report(new Spot());
                }
                if (refreshFocus)
                {
                    refreshFocus = false;
                    checkedAt = -10000;
                    acquiring = clock.ElapsedMilliseconds + 520;
                    lastBrowserCaret = -10000;
                }
                if (paused)
                {
                    continuity.Reset();
                    Report(new Spot());
                    wake.WaitOne(500);
                    continue;
                }
                Win.GetLastInputInfo(ref input);
                long now = clock.ElapsedMilliseconds;
                ObserveClick(now);
                if (clickWindow != IntPtr.Zero && now >= clickUntil)
                {
                    clickWindow = IntPtr.Zero;
                    beforeClick = new Spot();
                    clickPosition = Point.Empty;
                }
                if (input.time != last)
                {
                    if (weixin && active != IntPtr.Zero && WxFallback)
                        wx.Activity(now);
                    last = input.time;
                    recent = now;
                }
                canRetry = false;
                recentlyActive = now - recent < 600;
                Spot s = Read(now);
                // Direct Win32, MSAA and UIA positions are live, not stale search
                // hints. Do not discard those when pixel fallback is disabled.
                if (weixin && s.Valid && s.NativeWidth == 0)
                    s.NativeWidth = 1;
                if (s.Valid && s.Source != "Win32")
                    s.Field = field;
                if (s.Valid && editSurface && s.H >= 10 && s.H <= 96)
                    inputHeight = s.H;
                bool direct =
                    ClickActive(now) && s.Valid &&
                    (editorBounds.Contains(clickPosition) || Math.Abs(clickPosition.Y - s.Y - s.H / 2) < s.H);
                if (browser && s.Valid && !direct &&
                    (previous.Field == 0 || previous.Field == s.Field || s.Field == 0) &&
                    continuity.WaitForConfirmation(s, previous, editorBounds, now))
                {
                    AwaitChange(4);
                    continue;
                }

                if (s.Valid)
                {
                    bool local = previous.Valid && previous.Window == s.Window && previous.Focus == s.Focus &&
                                 previous.Field == s.Field;
                    bool align = chromium && s.H >= 10 && s.H <= 96;
                    if (align || SampleBackground)
                        s = hints.Apply(s, align, SampleBackground, desktopComposer,
                                        local ? previous.Light : (browser || typora), now,
                                        now - lastMotion < 190);
                    if (typora && local && s.Source == previous.Source && s.Source == "MSAA" &&
                        Math.Abs(s.X - previous.X) <= 1 && Math.Abs(s.Y - previous.Y) <= 1 &&
                        Math.Abs(s.H - previous.H) <= 1)
                    {
                        s.X = previous.X;
                        s.Y = previous.Y;
                        s.H = previous.H;
                    }
                    if (local && (s.X != previous.X || s.Y != previous.Y))
                        lastMotion = now;
                }
                // Preserve history across a short provider gap only for the same control.
                if (!s.Valid && canRetry && previous.Valid && previous.Window == active &&
                    previous.Focus == focus && !reset)
                {
                    if (missing < 0)
                        missing = now;
                    int grace = typora && !ClickActive(now) && previous.Field == field &&
                                        now - lastMotion > 180 && now - recent > 150
                                    ? 720
                                : typora  ? 140
                                : weixin  ? 90
                                : browser ? 185
                                          : 95;
                    if (now - missing < grace)
                    {
                        AwaitChange(now - missing > 160 ? 16 : 5);
                        continue;
                    }
                }
                else
                    missing = -1;
                if (!s.Same(previous))
                    recent = now;
                if (s.Valid && s.NativeWidth >= 0 && direct &&
                    (!beforeClick.Valid || beforeClick.Window != s.Window ||
                     Math.Abs(s.X - beforeClick.X) > 3 || Math.Abs(s.Y - beforeClick.Y) > 3))
                {
                    clickUntil = now;
                    continuity.Reset();
                }
                LastPoll = Environment.TickCount;
                if (reset || (s.Valid && s.Window != Win.GetForegroundWindow()))
                    continue;
                Report(s);
                int wait =
                    now - recent < 470 ? (s.Valid ? (s.Source == "UIA" ? 10 : 7) : 32) : (s.Valid ? 30 : 235);
                if (s.Valid && now - lastMotion < 140 && !weixin)
                    wait = s.Source == "UIA" ? 7 : chromium ? 4 : 3;
                if (!s.Valid && now < acquiring)
                    wait = 9;
                if (ClickActive(now))
                    wait = Math.Min(wait, 4);
                if (weixin && WxFallback)
                    wait = Math.Min(wait, now - recent < 950 ? 4 : 20);
                AwaitChange(wait);
            }
            catch
            {
                Clear();
                Report(new Spot());
                wake.WaitOne(150);
            }
        }
        if (timer != IntPtr.Zero)
            CloseHandle(timer);
        Clear();
        Release(props);
        Release(uia);
        hints.Dispose();
        wx.Dispose();
        fit.Dispose();
    }
    void Report(Spot s)
    {
        if (!previous.Same(s))
        {
            previous = s;
            publish(s);
        }
    }
    bool Refresh(long now)
    {
        var prior = element;
        int oldField = field;
        element = null;
        canText = editSurface = false;
        field = 0;
        editorBounds = Rectangle.Empty;
        Release(rootAccessible);
        rootAccessible = null;
        Release(accessible);
        accessible = null;
        checkedAt = now;
        try
        {
            if (uia == null)
                return true;
            bool cached = props != null;
            if (cached)
                try
                {
                    element = uia.GetFocusedElementBuildCache(props);
                }
                catch
                {
                    cached = false;
                }
            if (!cached)
                element = uia.GetFocusedElement();
            if (element == null)
                return !chromium;
            if ((cached ? element.CachedIsPassword : element.CurrentIsPassword) != 0)
                return false;
            int type = cached ? element.CachedControlType : element.CurrentControlType;
            string cls = cached ? element.CachedClassName : element.CurrentClassName;
            terminal = type == 50020 && cls == "TermControl";
            // A UIA provider can use Group, Custom, Pane or another role for an
            // editor. Prefer actual capabilities over process and class lists.
            try
            {
                var id = cached ? element.GetCachedPropertyValue(30000) as int[] : element.GetRuntimeId();
                if (id != null && id.Length != 0)
                {
                    int key = 17;
                    foreach (int n in id)
                        key = unchecked(key * 31 + n);
                    field = key;
                }
            }
            catch
            {
            }
            bool advertised = false;
            try
            {
                advertised = object.Equals(cached ? element.GetCachedPropertyValue(30040)
                                                  : element.GetCurrentPropertyValue(30040),
                                           true);
            }
            catch
            {
            }
            bool focused = (cached ? element.CachedHasKeyboardFocus : element.CurrentHasKeyboardFocus) != 0;
            editSurface = focused && (type == 50004 || IsEditorGroup(cls));
            if (oldField != field)
                inputHeight = 0;
            if (editSurface)
            {
                try
                {
                    var r = cached ? element.CachedBoundingRectangle : element.CurrentBoundingRectangle;
                    editorBounds = Rectangle.FromLTRB(r.left, r.top, r.right, r.bottom);
                }
                catch
                {
                }
            }
            canText =
                terminal || editSurface ||
                (focused && (advertised || type == 50030 || type == 50025 || type == 50033 || type == 50026));
        }
        catch
        {
            Release(element);
            element = null;
            return !chromium;
        }
        finally
        {
            Release(prior);
        }
        return true;
    }
    internal static bool IsEditorGroup(string css)
    {
        if (string.IsNullOrEmpty(css))
            return false;
        string classes = " " + css + " ";
        return classes.Contains(" ExEditor-qq-msg-editor ") ||
               (classes.Contains(" ProseMirror ") && classes.Contains(" ProseMirror-focused "));
    }
    Spot Read(long now)
    {
        var g = Win.Current();
        var fg = Win.GetForegroundWindow();
        if (fg == IntPtr.Zero || g.active != fg || g.focus == IntPtr.Zero || Win.IsIconic(fg) ||
            (g.flags & 30) != 0)
        {
            Clear();
            return new Spot();
        }
        if (active != fg || focus != g.focus)
        {
            Clear();
            active = fg;
            focus = g.focus;
            klass = Win.Class(focus);
            acquiring = now + 520;
            weixin = false;
            if (klass.StartsWith("Qt", StringComparison.OrdinalIgnoreCase))
            {
                int pid;
                Win.GetWindowThreadProcessId(fg, out pid);
                using (var p = Process.GetProcessById(pid)) weixin =
                    string.Equals(p.ProcessName, "Weixin", StringComparison.OrdinalIgnoreCase);
            }
            chromium = klass.StartsWith("Chrome_", StringComparison.OrdinalIgnoreCase) ||
                       Win.Class(active).StartsWith("Chrome_", StringComparison.OrdinalIgnoreCase);
            desktopComposer = browser = typora = false;
            lastBrowserCaret = -10000;
            if (chromium)
            {
                int pid;
                Win.GetWindowThreadProcessId(fg, out pid);
                using (var proc = Process.GetProcessById(pid))
                {
                    string name = proc.ProcessName;
                    typora = string.Equals(name, "Typora", StringComparison.OrdinalIgnoreCase);
                    browser = string.Equals(name, "chrome", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(name, "msedge", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(name, "brave", StringComparison.OrdinalIgnoreCase);
                    desktopComposer = string.Equals(name, "ChatGPT", StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(name, "Codex", StringComparison.OrdinalIgnoreCase);
                }
            }
        }
        bool edit = klass.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
                    klass.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase);
        if (edit && (Win.GetWindowLong(focus, -16) & 32) != 0)
            return new Spot();
        if (Win.IsHungAppWindow(fg))
            return new Spot();
        bool anchor =
            weixin && g.caret == focus && g.box.Height > 0 && g.box.Height <= 2 && g.box.R - g.box.L <= 2;
        if (g.caret != IntPtr.Zero && (g.box.Height >= 3 || anchor) && Win.IsWindowVisible(g.caret) &&
            !chromium)
        {
            var p = new Point(g.box.L, g.box.T);
            var end = new Point(g.box.L, g.box.B);
            IntPtr old = Win.SetThreadDpiAwarenessContext(Win.GetWindowDpiAwarenessContext(g.caret));
            try
            {
                Win.ClientToScreen(g.caret, ref p);
                Win.ClientToScreen(g.caret, ref end);
            }
            finally
            {
                if (old != IntPtr.Zero)
                    Win.SetThreadDpiAwarenessContext(old);
            }
            Win.LogicalToPhysicalPointForPerMonitorDPI(g.caret, ref p);
            Win.LogicalToPhysicalPointForPerMonitorDPI(g.caret, ref end);
            // Weixin 4.2.1.53 at 144 DPI reports the 2x2 IME anchor at the
            // upper right of its actual blinking 3x28 insertion bar.
            if (anchor)
            {
                int dpi = (int)Win.GetDpiForWindow(focus);
                if (dpi < 72)
                    dpi = 144;
                int bar = Math.Max(1, (int)Math.Round(dpi / 48.0));
                var point = At(p.X - bar, p.Y, (int)Math.Round(dpi * 28.0 / 144), "Weixin", bar);
                if (point.Valid && WxFallback)
                    return wx.Follow(point, now, recentlyActive);
                return point;
            }
            int reportedWidth = g.box.R - g.box.L;
            var s = At(p.X, p.Y, end.Y - p.Y, "Win32",
                       reportedWidth >= 1 && reportedWidth <= 5 ? reportedWidth : Win.CaretWidth());
            if (s.Valid)
                return s;
        }
        if (edit && g.caret == IntPtr.Zero && (Win.GetWindowLong(focus, -16) & 0x800) != 0)
            return new Spot();
        bool reacquire = ClickActive(now) && now >= refreshDue;
        if (reacquire ||
            now - checkedAt > (now < acquiring && (!previous.Valid || denied)
                                   ? 85
                                   : (chromium && previous.Valid && now - lastMotion < 210 ? 2200 : 650)))
        {
            if (reacquire)
                refreshDue = now + 65;
            denied = !Refresh(now);
        }
        if (denied)
        {
            if (browser)
                continuity.Reset();
            if (weixin)
                wx.Forget();
            return new Spot();
        }
        canRetry = true;
        if (weixin && WxFallback && !canText && !editSurface)
        {
            if (!reacquire && now - lastWxCheck < 120)
                return wx.Search(active, focus, now, recentlyActive);
            lastWxCheck = now;
        }
        bool composing = false;
        if (!weixin && previous.Window == active && previous.Focus == focus && previous.Valid &&
            (recentlyActive || previous.Source == "IME") && canText)
        {
            var owner = Win.WindowFromPoint(new Point(previous.X, previous.Y + previous.H / 2));
            var root = Win.GetAncestor(owner, 2);
            composing = previous.Source == "IME" || (root != active && WeixinLocator.ImeHit(owner, root));
        }
        if (composing)
        {
            var pos = CompositionEdge(now);
            if (pos.Valid)
                return pos;
        }
        if (chromium)
        {
            Spot a = Msaa();
            if (a.Valid && now < acquiring && editSurface && !editorBounds.IsEmpty &&
                !editorBounds.IntersectsWith(new Rectangle(a.X - 3, a.Y, 6, a.H)))
            {
                // During field switches Chromium may briefly report the previous
                // control's MSAA rectangle together with the new control's UIA ID.
                a = new Spot();
                lastBrowserCaret = -10000;
                if (now - checkedAt > 40)
                    checkedAt = -10000;
            }
            if (a.Valid)
            {
                if (browser)
                    lastBrowserCaret = now;
                // MSAA can return the bounding height of a multi-line selection.
                if (element != null && canText && (a.H > 54 || (previous.Valid && a.H * 2 > previous.H * 3)))
                {
                    bool selected;
                    Spot checkedSpot = Automation(out selected);
                    if (selected)
                    {
                        canRetry = false;
                        return new Spot();
                    }
                    if (checkedSpot.Valid)
                        return checkedSpot;
                }
                return a;
            }
            if (browser && !composing && !ClickActive(now) && now - lastBrowserCaret < 450)
                return new Spot();
        }
        if (element != null && canText)
        {
            bool selected;
            Spot t = Automation(out selected);
            if (selected)
            {
                var pos = CompositionEdge(now);
                if (pos.Valid)
                    return pos;
                if (!composing)
                {
                    canRetry = false;
                    return new Spot();
                }
            }
            if (t.Valid)
                return t;
        }
        var alt = chromium ? new Spot() : Msaa();
        if (!alt.Valid && chromium && g.caret == focus && g.box.Height >= 4 && g.box.Height <= 240)
        {
            var p = new Point(g.box.L, g.box.T);
            if (Win.ClientToScreen(g.caret, ref p))
                alt = At(p.X, p.Y, g.box.Height, "Win32");
        }
        if (weixin && WxFallback && !denied)
            return alt.Valid ? wx.Follow(alt, now, recentlyActive)
                             : wx.Search(active, focus, now, recentlyActive);
        if (((!browser && !typora) || composing ||
             (ClickActive(now) && editorBounds.Contains(clickPosition))) &&
            !alt.Valid && editSurface && !editorBounds.IsEmpty && element != null && !denied)
        {
            // Limit visual fallback to a confirmed, focused, non-password edit.
            Spot last = previous.Window == active && previous.Focus == focus && previous.Field == field
                            ? previous
                            : new Spot();
            var bar = fit.InField(active, editorBounds, last, inputHeight, now, composing);
            if (!bar.IsEmpty)
                return At(bar.X, bar.Y, bar.Height, "Field bar", bar.Width);
        }
        return alt;
    }
    long nextComposition;
    Spot CompositionEdge(long now)
    {
        if (element == null || !canText || denied || now < nextComposition)
            return new Spot();
        object provider = null;
        IUIAutomationTextRange range = null;
        try
        {
            provider = element.GetCurrentPattern(10032);
            if (provider == null)
            {
                nextComposition = now + 200;
                return new Spot();
            }
            range = ((IUIAutomationTextEditPattern)provider).GetActiveComposition();
            if (range == null)
                return new Spot();
            // Restrict the local range to its active end. No text or keystrokes.
            var r = range.GetBoundingRectangles();
            if (r == null || r.Length < 4 || r.Length % 4 != 0)
                return new Spot();
            int i = r.Length - 4;
            if (r[i + 2] < 0 || r[i + 3] < 3 || r[i + 3] > 144)
                return new Spot();
            return At((int)Math.Round(r[i] + r[i + 2]), (int)Math.Round(r[i + 1]), (int)Math.Round(r[i + 3]),
                      "IME");
        }
        catch
        {
            nextComposition = now + 150;
            return new Spot();
        }
        finally
        {
            Release(range);
            Release(provider);
        }
    }
    Spot Msaa()
    {
        Spot candidate = MsaaFor(focus, ref accessible);
        if (!candidate.Valid && active != focus)
            candidate = MsaaFor(active, ref rootAccessible);
        return candidate;
    }
    Spot MsaaFor(IntPtr hwnd, ref Accessibility.IAccessible accessible)
    {
        try
        {
            if (accessible == null)
            {
                Guid id = typeof(Accessibility.IAccessible).GUID;
                Win.AccessibleObjectFromWindow(hwnd, 0xfffffff8, ref id, out accessible);
            }
            if (accessible != null)
            {
                int x, y, w, h;
                accessible.accLocation(out x, out y, out w, out h, 0);
                if (weixin && h >= 1 && h <= 2 && w <= 2 &&
                    (Convert.ToInt32(accessible.get_accState(0)) & 0x18000) == 0)
                {
                    int dpi = (int)Win.GetDpiForWindow(focus);
                    if (dpi < 72)
                        dpi = 144;
                    int bar = Math.Max(1, (int)Math.Round(dpi / 48.0));
                    return At(x - bar, y, (int)Math.Round(dpi * 28.0 / 144), "Weixin", bar);
                }
                if (h >= 3 && w <= h * 2 && (Convert.ToInt32(accessible.get_accState(0)) & 0x18000) == 0)
                    return At(x, y, h, "MSAA", Math.Max(1, Math.Min(5, w)));
            }
        }
        catch
        {
            Release(accessible);
            accessible = null;
        }
        return new Spot();
    }
    Spot Automation(out bool selected)
    {
        selected = false;
        object pattern = null;
        IUIAutomationTextRange range = null;
        IUIAutomationTextRangeArray sel = null;
        try
        {
            pattern = element.GetCurrentPattern(10024);
            if (pattern != null)
            {
                int live;
                range = ((IUIAutomationTextPattern2)pattern).GetCaretRange(out live);
                if (live == 0)
                    return new Spot();
            }
            else
            {
                pattern = element.GetCurrentPattern(10014);
                if (pattern == null)
                    return new Spot();
                sel = ((IUIAutomationTextPattern)pattern).GetSelection();
                if (sel == null)
                    return new Spot();
                if (sel.Length != 1)
                {
                    selected = sel.Length > 1;
                    return new Spot();
                }
                range = sel.GetElement(0);
                if (range != null && range.CompareEndpoints(0, range, (TextPatternRangeEndpoint)1) != 0)
                {
                    selected = true;
                    return new Spot();
                }
            }
            if (range == null)
                return new Spot();
            var r = range.GetBoundingRectangles();
            if (!browser && !typora && (terminal || editSurface) &&
                (r == null || r.Length == 0 || (r.Length == 4 && r[3] < 3)))
            {
                if (terminal)
                    range.ExpandToEnclosingUnit(0);
                else if (range.MoveEndpointByUnit((TextPatternRangeEndpoint)1, 0, 1) == 0)
                {
                    // A collapsed range at the end of a field has no following cell.
                    if (range.MoveEndpointByUnit(0, 0, -1) == 0)
                        return new Spot();
                    r = range.GetBoundingRectangles();
                    if (r != null && r.Length == 4 && r[3] >= 3)
                        return At((int)Math.Round(r[0] + r[2]), (int)Math.Round(r[1]), (int)Math.Round(r[3]),
                                  "UIA");
                    return new Spot();
                }
                r = range.GetBoundingRectangles();
            }
            if (r != null && r.Length == 4 && r[3] >= 3)
                return At((int)Math.Round(r[0]), (int)Math.Round(r[1]), (int)Math.Round(r[3]), "UIA");
        }
        catch
        {
            checkedAt = -10000;
        }
        finally
        {
            Release(range);
            Release(sel);
            Release(pattern);
        }
        return new Spot();
    }
    Spot At(int x, int y, int height, string source, int width = 1)
    {
        Win.Rect box;
        if (height < 3 || height > 240 || !Win.GetWindowRect(active, out box) || x < box.L || x >= box.R ||
            y < box.T || y + height > box.B)
            return new Spot();
        var top = Win.WindowFromPoint(new Point(x, y + height / 2));
        if (active != Win.GetForegroundWindow())
            return new Spot();
        var root = Win.GetAncestor(top, 2);
        if (root != active)
        {
            if (!WeixinLocator.ImeHit(top, root) || Win.Current().focus != focus || denied)
                return new Spot();
            if (!editorBounds.IsEmpty && !editorBounds.IntersectsWith(new Rectangle(x - 4, y, 9, height)))
                return new Spot();
        }
        return new Spot { Window = active, Focus = focus, X = x,          Y = y,
                          H = height,      W = width,     Source = source };
    }
}
