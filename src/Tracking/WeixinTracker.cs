// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

// A desktop readback can block for a display frame. Track system caret
// updates independently and keep at most one pending Weixin request.
internal sealed class WeixinTracker : IDisposable
{
    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out Point pt);
    Point pointer;
    // Keep a blink allowance for an established stationary bar. While waiting
    // for evidence after an edit, don't let later keystrokes extend a stale bar.
    internal struct Confirmation
    {
        public long first, latest;
        public void Input(long now)
        {
            if (first == 0)
                first = Math.Max(1, now);
            latest = now;
        }
        public void Seen(long sampled, bool moved)
        {
            if (sampled >= latest && (moved || sampled - latest >= 38))
                first = latest = 0;
        }
        public bool Fresh(long now, long seen, bool provisional)
        {
            if (first != 0 && now - first >= 55 && now - seen >= 30)
                return false;
            return now - seen <= (provisional ? 90 : 830);
        }
    }
    Confirmation pending;
    public void Activity(long now)
    {
        Point p;
        if (!GetCursorPos(out p))
            return;
        lock (gate)
        {
            if (pointer == p && latest.Valid && latest.NativeWidth > 0)
            {
                pending.Input(now);
                scheduled = -1000;
            }
            else if (pointer == p && latest.Valid)
            {
                scheduled = -1000;
            }
            pointer = p;
        }
    }
    bool provisional;
    bool Fresh(long now)
    {
        return pending.Fresh(now, lastSeen, provisional);
    }
    readonly object gate = new object();
    readonly AutoResetEvent request = new AutoResetEvent(false), changed;
    readonly Stopwatch clock;
    Thread worker;
    volatile bool stop;
    int epoch, clickId;
    IntPtr window, focus, clickWindow;
    Point click;
    long clickAt, scheduled = -1000, lastDirect = -1000, lastSeen = -1000;
    bool recent, hasAnchor;
    Spot latest, anchor;
    public WeixinTracker(AutoResetEvent changed, Stopwatch clock)
    {
        this.changed = changed;
        this.clock = clock;
    }
    public void Dispose()
    {
        stop = true;
        request.Set();
    }
    public void Forget()
    {
        lock (gate)
        {
            if (window == IntPtr.Zero)
                return;
            epoch++;
            window = focus = IntPtr.Zero;
            latest = anchor = new Spot();
            pending = new Confirmation();
            provisional = hasAnchor = false;
            lastDirect = scheduled = lastSeen = -1000;
        }
    }
    public void ProbeClick(IntPtr hwnd, Point pt, long now)
    {
        lock (gate)
        {
            clickWindow = hwnd;
            clickAt = now;
            click = pt;
            clickId++;
            scheduled = -1000;
            if (window == hwnd && latest.Valid &&
                (Math.Abs(pt.X - latest.X) > latest.H || Math.Abs(pt.Y - latest.Y - latest.H / 2) > latest.H))
                provisional = true;
        }
    }
    public Spot Follow(Spot s, long now, bool active)
    {
        return Poll(s.Window, s.Focus, s, now, active);
    }
    public Spot Search(IntPtr hwnd, IntPtr f, long now, bool active)
    {
        return Poll(hwnd, f, new Spot(), now, active);
    }
    Spot Poll(IntPtr hwnd, IntPtr f, Spot point, long now, bool active)
    {
        lock (gate)
        {
            if (window != hwnd || focus != f)
            {
                epoch++;
                window = hwnd;
                focus = f;
                latest = anchor = new Spot();
                lastDirect = scheduled = lastSeen = -1000;
                pending = new Confirmation();
                GetCursorPos(out pointer);
                provisional = false;
            }
            bool direct = point.Valid && !point.Same(anchor);
            if (direct)
            {
                pending = new Confirmation();
                anchor = latest = point;
                latest.NativeWidth = 1;
                provisional = true;
                lastDirect = lastSeen = now;
                scheduled = -1000;
            }
            hasAnchor = point.Valid;
            recent = active;
            bool inspecting = hwnd == clickWindow && now - clickAt < 450;
            int interval = active || inspecting ? 4 : 50;
            if (!stop && now - scheduled >= interval)
            {
                if (worker == null)
                {
                    worker = new Thread(Loop) { Name = "Taily Weixin visual locator", IsBackground = true };
                    worker.Start();
                }
                scheduled = now;
                request.Set();
            }
            var answer = latest.Valid ? latest : point;
            if (answer.Valid && !Fresh(now))
                answer.NativeWidth = -1;
            return answer;
        }
    }
    void Loop()
    {
        using (var scan = new WeixinLocator())
        {
            int generation = -1, seenClick = -1;
            while (true)
            {
                request.WaitOne();
                if (stop)
                    return;
                IntPtr h, f;
                Spot point;
                long directTime;
                bool active;
                lock (gate)
                {
                    if (window == IntPtr.Zero)
                        continue;
                    if (generation != epoch)
                    {
                        scan.Forget();
                        generation = epoch;
                    }
                    h = window;
                    f = focus;
                    point = anchor;
                    directTime = lastDirect;
                    active = recent;
                    if (seenClick != clickId && clickWindow == window &&
                        clock.ElapsedMilliseconds - clickAt < 450)
                    {
                        scan.ProbeClick(h, click, clickAt);
                        seenClick = clickId;
                    }
                }
                if (Win.GetForegroundWindow() != h)
                    continue;
                try
                {
                    long now = clock.ElapsedMilliseconds;
                    if (point.Valid)
                        scan.Seed(point, directTime);
                    var result = scan.Search(h, f, now, active);
                    if (stop || Win.GetForegroundWindow() != h)
                        continue;
                    lock (gate)
                    {
                        // Never let an older screen sample undo a fresh IME update.
                        if (generation != epoch || directTime != lastDirect || window != h || focus != f ||
                            (clickWindow == h && clickAt > now))
                            continue;
                        long finished = clock.ElapsedMilliseconds;
                        if (result.NativeWidth > 0)
                        {
                            pending.Seen(now, !latest.Valid || latest.X != result.X || latest.Y != result.Y);
                            lastSeen = finished;
                            if (clickWindow != h || now - clickAt >= 55 || latest.X != result.X ||
                                latest.Y != result.Y)
                                provisional = false;
                        }
                        else if (latest.Valid && latest.NativeWidth > 0 && Fresh(finished))
                            continue;
                        if (!result.Valid && hasAnchor)
                        {
                            result = anchor;
                            result.NativeWidth = -1;
                        }
                        if (!result.Same(latest))
                        {
                            latest = result;
                            changed.Set();
                        }
                    }
                }
                catch (ExternalException)
                {
                }
                catch (ArgumentException)
                {
                }
                catch (InvalidOperationException)
                {
                }
            }
        }
    }
}
