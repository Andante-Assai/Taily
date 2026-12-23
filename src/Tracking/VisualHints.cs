// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

// Single producer and a single replaceable request. Desktop readbacks must
// never block native/UIA position updates or publish obsolete coordinates.
internal sealed class VisualHints : IDisposable
{
    struct Value
    {
        public Spot raw;
        public bool light;
        public int dx, dy, dh;
        public long at;
        public bool fit, tone;
    }
    readonly object gate = new object();
    readonly Value[] cache = new Value[16];
    int current;
    readonly AutoResetEvent ready = new AutoResetEvent(false);
    readonly AutoResetEvent wake;
    readonly Thread worker;
    volatile bool stop;
    long requestedAt = -5000;
    Spot requested;
    bool useFit, useTone, isDesktopComposer;
    int epoch;
    public VisualHints(AutoResetEvent trackerWake)
    {
        wake = trackerWake;
        worker = new Thread(Loop) { IsBackground = true, Name = "Taily local contrast" };
        worker.Start();
    }
    public void Dispose()
    {
        stop = true;
        ready.Set();
    }
    public void Cancel()
    {
        lock (gate)
        {
            epoch++;
            requested = new Spot();
            requestedAt = -5000;
        }
    }
    static bool SameInput(Spot a, Spot b)
    {
        return a.Valid && a.Window == b.Window && a.Focus == b.Focus && a.Field == b.Field &&
               a.Source == b.Source;
    }
    public Spot Apply(Spot s, bool align, bool auto, bool desktopComposer, bool lightFallback, long now,
                      bool moving)
    {
        lock (gate)
        {
            Value v = new Value();
            int slot = -1;
            for (int i = 0; i < cache.Length; i++)
            {
                if (SameInput(cache[i].raw, s) && cache[i].at >= v.at)
                {
                    v = cache[i];
                    slot = i;
                }
            }
            bool same = slot >= 0;
            bool calibrated = same && v.fit && v.raw.H == s.H;
            bool zone =
                same && Math.Abs(v.raw.Y - s.Y) <= Math.Max(s.H * 3, 88) && Math.Abs(v.raw.X - s.X) < 700;
            long age = now - v.at;
            bool needFit = align && (!calibrated || (!zone && age > 850));
            bool needColor = auto && (!same || !v.tone || (!zone && age > 210) || (!moving && age > 1500));
            if ((needFit || needColor) && (!SameInput(requested, s) || now - requestedAt >= 220))
            {
                requested = s;
                requestedAt = now;
                useTone = auto;
                useFit = needFit;
                isDesktopComposer = desktopComposer;
                ready.Set();
            }
            if (auto)
                s.Light = same && v.tone ? v.light : lightFallback;
            if (align)
            {
                if (calibrated)
                {
                    s.X += v.dx;
                    s.Y += v.dy;
                    s.H += v.dh;
                }
                else if (desktopComposer && s.H == 28 && Win.GetDpiForWindow(s.Window) == 144)
                {
                    s.X--;
                    s.Y--;
                }
            }
            return s;
        }
    }
    void Loop()
    {
        using (var tone = new BackgroundTone()) using (var fit = new CaretFit())
        {
            while (true)
            {
                ready.WaitOne();
                if (stop)
                    return;
                Spot s;
                long stamp;
                int seq;
                bool color, align, desktopComposer;
                lock (gate)
                {
                    s = requested;
                    stamp = requestedAt;
                    seq = epoch;
                    color = useTone;
                    align = useFit;
                    desktopComposer = isDesktopComposer;
                }
                if (!s.Valid || Win.GetForegroundWindow() != s.Window)
                    continue;
                try
                {
                    var value = new Value { raw = s, at = stamp };
                    if (align)
                    {
                        var p = fit.Align(s, desktopComposer, new Spot(), stamp);
                        value.dx = p.X - s.X;
                        value.dy = p.Y - s.Y;
                        value.dh = p.H - s.H;
                        value.fit = true;
                    }
                    if (color)
                    {
                        value.light = tone.Read(s, stamp);
                        value.tone = true;
                    }
                    if (stop || s.Window != Win.GetForegroundWindow())
                        continue;
                    lock (gate)
                    {
                        if (seq != epoch || !SameInput(requested, s))
                            continue;
                        int slot = -1;
                        for (int i = 0; i < cache.Length; i++)
                            if (SameInput(cache[i].raw, s))
                            {
                                slot = i;
                                break;
                            }
                        if (slot < 0)
                            slot = current++ % cache.Length;
                        var old = cache[slot];
                        if (!align && SameInput(old.raw, s) && old.raw.H == s.H && old.fit)
                        {
                            value.dx = old.dx;
                            value.dy = old.dy;
                            value.dh = old.dh;
                            value.fit = true;
                        }
                        cache[slot] = value;
                    }
                    wake.Set();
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
