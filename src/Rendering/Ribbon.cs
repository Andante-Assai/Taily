// SPDX-License-Identifier: GPL-3.0-only
// Motion adapted to C# on Windows from kitty by Kovid Goyal and contributors.
// https://github.com/kovidgoyal/kitty/blob/master/kitty/cursor_trail.c
// https://github.com/kovidgoyal/kitty/blob/master/kitty/shaders/custom/cursor-trail-motion-blur.slang
// CPU span rasterization, target filtering and presentation are local adaptations.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class Ribbon : NativeWindow, IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo
    {
        public int size, w, h;
        public ushort planes, bpp;
        public int compression, bytes, xppm, yppm, used, important;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Blend
    {
        public byte op, flags, alpha, format;
    }
    [DllImport("gdi32.dll")]
    static extern IntPtr CreateCompatibleDC(IntPtr h);
    [DllImport("gdi32.dll")]
    static extern bool DeleteDC(IntPtr h);
    [DllImport("gdi32.dll")]
    static extern IntPtr SelectObject(IntPtr h, IntPtr o);
    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")]
    static extern IntPtr CreateDIBSection(IntPtr h, ref BitmapInfo info, int usage, out IntPtr ptr,
                                          IntPtr section, int offset);
    [DllImport("user32.dll")]
    static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dest, ref Point pos, ref Size sz, IntPtr src,
                                           ref Point org, int key, ref Blend blend, int flags);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr h, int mode);
    IntPtr dc, bmp, original, bits;
    int stride, rows;
    bool shown;
    public static readonly Color[] Heads = { Color.FromArgb(255, 149, 215), Color.FromArgb(182, 151, 255),
                                             Color.FromArgb(59, 247, 184),  Color.FromArgb(255, 182, 83),
                                             Color.FromArgb(39, 222, 255),  Color.White };
    internal Color Tint
    {
        get {
            return Palette == Adaptive ? (Target.Light ? Color.Black : Color.White) : Heads[Palette];
        }
    }
    // The destination stays in a small layer while the connecting shape
    // travels in its own tightly cropped layer. Both reuse the same DIB.
    sealed class TravelWindow : NativeWindow
    {
        internal TravelWindow()
        {
            CreateHandle(new CreateParams { Caption = "Taily.Travel", Style = unchecked((int)0x80000000),
                                            ExStyle = 0x080800A8 });
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84)
            {
                m.Result = (IntPtr)(-1);
                return;
            }
            if (m.Msg == 0x21)
            {
                m.Result = (IntPtr)3;
                return;
            }
            base.WndProc(ref m);
        }
    }
    readonly TravelWindow travel = new TravelWindow();
    ComposedTrail gpu;
    Rectangle region;
    IntPtr regionOwner;
    Rectangle editorArea;
    bool displayChanged;
    public bool Accelerated
    {
        get {
            return gpu != null;
        }
    }
    public string Adapter
    {
        get {
            return gpu == null ? "" : gpu.AdapterName;
        }
    }
    IntPtr DesiredMonitor()
    {
        return ComposedTrail.MonitorFromPoint(Target.Valid ? new Point(Target.X, Target.Y) : Point.Empty, 2);
    }
    public void SetAcceleration(bool enabled)
    {
        displayChanged = false;
        if (gpu != null)
        {
            gpu.Dispose();
            gpu = null;
        }
        if (!enabled)
            return;
        var candidate = new ComposedTrail();
        try
        {
            candidate.Init(DesiredMonitor());
            gpu = candidate;
        }
        catch
        {
            candidate.Dispose();
        }
    }
    public void RefreshDevice(bool enabled)
    {
        if (!enabled || Animating)
            return;
        if (displayChanged || (gpu != null && Target.Valid && gpu.Monitor != DesiredMonitor()))
        {
            SetAcceleration(true);
            if (Target.Valid)
                Render(tick, null);
        }
    }
    bool flying, travelShown;

    public bool IsFlying
    {
        get {
            return flying;
        }
    }
    public int TravelWidth { get; private set; }
    public const int Adaptive = 6;
    public int Palette = Adaptive, Speed = 3;
    public bool Trail = true, MatchCore = true, SwitchTrail = true;
    Spot departed, flightFrom;
    bool interrupted;
    double interruptedAt;
    double lostAt;
    public int SystemWidth = Win.CaretWidth();
    public Spot Target;

    public bool Animating;
    public Ribbon()
    {
        CreateHandle(new CreateParams { Caption = "Taily.Overlay", Style = unchecked((int)0x80000000),
                                        ExStyle = 0x080800A8 });
        dc = CreateCompatibleDC(IntPtr.Zero);
    }
    public Action ExitRequested, MenuRequested, FrameRequested;
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x8043 && FrameRequested != null)
        {
            FrameRequested();
            return;
        }
        if (m.Msg == 0x7e)
            displayChanged = true;
        if (m.Msg == 0x8041 && ExitRequested != null)
        {
            ExitRequested();
            return;
        }
        if (m.Msg == 0x8042 && MenuRequested != null)
        {
            MenuRequested();
            return;
        }
        if (m.Msg == 0x84)
        {
            m.Result = (IntPtr)(-1);
            return;
        }
        if (m.Msg == 0x21)
        {
            m.Result = (IntPtr)3;
            return;
        }
        base.WndProc(ref m);
    }
    void Ensure(int w, int h)
    {
        if (stride >= w && rows >= h)
            return;
        stride = Math.Max(stride, (w + 63) & ~63);
        rows = Math.Max(rows, (h + 63) & ~63);
        var bi = new BitmapInfo { size = 40, w = stride, h = -rows, planes = 1, bpp = 32 };
        if (bmp != IntPtr.Zero)
        {
            SelectObject(dc, original);
            DeleteObject(bmp);
        }
        bmp = CreateDIBSection(dc, ref bi, 0, out bits, IntPtr.Zero, 0);
        if (bmp == IntPtr.Zero)
            throw new OutOfMemoryException();
        original = SelectObject(dc, bmp);
    }
    public void Clear()
    {
        departed = Target = flightFrom = new Spot();
        interrupted = false;
        Moving = false;
        Hide();
    }
    public void Depart(double now)
    {
        if (Target.Valid)
        {
            departed = Target;
            lostAt = now;
            interrupted = flying;
            interruptedAt = now;
        }
        Target = new Spot();
        Moving = false;
        Hide();
    }
    void EndTravel()
    {
        flying = false;
        TravelWidth = 0;
        if (travelShown)
            ShowWindow(travel.Handle, 0);
        travelShown = false;
    }
    void Hide()
    {
        EndTravel();
        if (gpu != null)
            gpu.Hide();
        Animating = false;
        if (shown)
            ShowWindow(Handle, 0);
        shown = false;
    }
    public void Dispose()
    {
        Hide();
        SetAcceleration(false);
        if (bmp != IntPtr.Zero)
        {
            SelectObject(dc, original);
            DeleteObject(bmp);
        }
        DeleteDC(dc);
        travel.DestroyHandle();
        DestroyHandle();
    }
    // Corner order: top right, bottom right, bottom left, top left.
    // The geometry follows kitty's cursor_trail.c. The CPU rasterizer integrates
    // spans of the two triangles with subpixel coverage instead of running Slang.
    public readonly double[] X = new double[4], Y = new double[4];
    readonly double[] px = new double[4], py = new double[4], gx = new double[4], gy = new double[4],
                      dot = new double[4];
    readonly double[] sx = new double[4], sy = new double[4];
    double tick, shortMove, previousMove = -1000, flightStart, rangeWeight, flightAge;
    public bool Blur = true;
    public bool Moving;
    static bool DifferentField(Spot a, Spot b)
    {
        return a.Window != b.Window || a.Focus != b.Focus ||
               (a.Field != 0 && b.Field != 0 && a.Field != b.Field);
    }
    // Bind motion to the two insertion points, not the foreground event,
    // which may arrive before the destination has set up an editor.
    void Retarget(Spot s)
    {
        double w = s.W > 0 ? s.W : Math.Max(2, Math.Round(s.H * .086));
        if (MatchCore)
            w = Math.Max(w, SystemWidth);
        for (int k = 0; k < 4; k++)
        {
            double nx = s.X + (k < 2 ? w : 0), ny = s.Y + ((k == 1 || k == 2) ? s.H : 0);
            gx[k] = nx;
            gy[k] = ny;
        }
        Target = s;
        Animating = Moving = flying = true;
    }
    public void MoveTo(Spot s, double now)
    {
        if (!s.Valid)
        {
            Depart(now);
            return;
        }
        if (s.NativeWidth < 0)
        {
            // A search origin is not a visible insertion point. Drop both the
            // extension and the old tail, keeping geometry only for reacquisition.
            if (Target.Valid && Target.Window == s.Window && Target.Focus == s.Focus)
            {
                Target.NativeWidth = -1;
                Moving = false;
                previousMove = -1000;
                for (int k = 0; k < 4; k++)
                {
                    X[k] = gx[k];
                    Y[k] = gy[k];
                }
                Hide();
            }
            else
                Depart(now);
            return;
        }
        if (Target.Valid && Target.Window == s.Window && Target.Focus == s.Focus && Target.X == s.X &&
            Target.Y == s.Y && Target.H == s.H && Target.W == s.W && Target.NativeWidth != s.NativeWidth)
        {
            Target = s;
            Animating = true;
            return;
        }
        Spot origin = Target.Valid ? Target : departed;
        bool gap = !Target.Valid && origin.Valid;
        bool preserve = Moving || (gap && interrupted && now - lostAt < 420);
        // UIA often changes its runtime ID after MSAA has already delivered
        // the new coordinates. A late ID, tint or baseline correction is not
        // another transfer. Keep all four corner positions and the running clock.
        if (Target.Valid && origin.Window == s.Window && Moving && Math.Abs(origin.X - s.X) <= 3 &&
            Math.Abs(origin.Y - s.Y) <= 3 &&
            (origin.Field != s.Field || origin.Focus != s.Focus || origin.H != s.H || origin.W != s.W ||
             origin.Source != s.Source || (s.X == origin.X && s.Y == origin.Y)))
        {
            bool traveling = flying;
            Retarget(s);
            flying = traveling;
            return;
        }
        bool sameDestination =
            origin.Valid && origin.Window == s.Window &&
            (origin.Focus == s.Focus || (Math.Abs(origin.X - s.X) < 12 && Math.Abs(origin.Y - s.Y) < 12));
        if (SwitchTrail && Trail && sameDestination && flightFrom.Valid &&
            (now - flightStart < 105 || (Math.Abs(s.X - origin.X) <= 3 && Math.Abs(s.Y - origin.Y) <= 3)) &&
            (flying || (gap && interrupted && now - interruptedAt < 450)))
        {
            if (!flying)
            {
                tick = now - 1000.0 / 165;
            }
            interrupted = false;
            departed = new Spot();
            Retarget(s);
            return;
        }
        interrupted = false;
        bool changed = origin.Valid && DifferentField(origin, s);
        bool far = origin.Valid && (Math.Abs(s.X - origin.X) > Math.Max(140, s.H * 5) ||
                                    Math.Abs(s.Y - origin.Y) > Math.Max(70, s.H * 2));
        bool switching = SwitchTrail && Trail && origin.Valid &&
                         (changed || far ||
                          (gap && (Math.Abs(s.X - origin.X) > 90 || Math.Abs(s.Y - origin.Y) > s.H * 2)));
        bool resume = gap && !switching && !changed && now - lostAt <= 450;
        departed = new Spot();
        if (switching || resume)
            Target = origin;
        double dx = s.X - Target.X, dy = s.Y - Target.Y;
        if (Target.Valid && Target.Window == s.Window && Target.Focus == s.Focus && dx == 0 && dy == 0 &&
            Target.W == s.W && Target.H == s.H && Target.Light != s.Light)
        {
            Target = s;
            Animating = true;
            return;
        }
        bool jump = !switching &&
                    (!Target.Valid || changed || Math.Abs(s.H - Target.H) > Math.Max(5, Target.H * .5) ||
                     Math.Abs(dx) > 2550 || Math.Abs(dy) > 1300 || Math.Abs(dx * dy) > 1500000);
        if (!resume && !switching && !jump && dx == 0 && dy == 0 && Target.W == s.W && Target.H == s.H)
            return;
        if (flying)
        {
            EndTravel();
            if (!switching)
            {
                // A new local keystroke takes precedence over an unfinished transfer.
                for (int i = 0; i < 4; i++)
                {
                    X[i] = gx[i];
                    Y[i] = gy[i];
                }
                Moving = false;
            }
        }
        if (dx == 0 && dy == 0)
            jump = true;
        double width = s.W > 0 ? s.W : Math.Max(2, Math.Round(s.H * .086));
        if (MatchCore)
            width = Math.Max(width, SystemWidth);
        double distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance > .5)
            approachCorner = Math.Abs(dx) >= Math.Abs(dy) ? (dx > 0 ? 0 : 2) : (dy > 0 ? 1 : 3);
        shortMove = Speed == 3 ? Math.Max(0, Math.Min(1, (3.4 - distance / Math.Max(8, s.H)) / 2.3)) : 0;
        if (!jump && !switching && !gap)
        {
            double elapsed = now - previousMove;
            if (elapsed >= 0 && elapsed < 165)
                shortMove *= Math.Max(0, (elapsed - 55) / 110);
            previousMove = now;
        }
        else
            previousMove = -1000;
        bool carryCorners = switching && preserve;
        if (switching)
        {
            flightFrom = origin;
            flightStart = now;
            Moving = false;
            dy += .5 * (s.H - origin.H);
            shortMove = 0;
            flying = distance >= 8 && distance < 16000;
            rangeWeight = Math.Max(0, Math.Min(1, (distance - 320) / 920));
            flightAge = 0;
        }
        for (int k = 0; k < 4; k++)
        {
            gx[k] = s.X + (k < 2 ? width : 0);
            gy[k] = s.Y + (k == 1 || k == 2 ? s.H : 0);
            if (jump || !Trail)
            {
                X[k] = gx[k];
                Y[k] = gy[k];
            }
            else if ((switching && !carryCorners) || resume)
            {
                X[k] = gx[k] - dx;
                Y[k] = gy[k] - dy;
            }
        }
        if (!Moving || jump)
            tick = now - 1000.0 / 165;
        Target = s;
        Animating = true;
        Moving = Trail && !jump;
    }
    void Step(double now)
    {
        double dt = Math.Min(64, Math.Max(0, now - tick));
        tick = now;
        if (flying && rangeWeight > 0)
        {
            // Integrate the startup rate over the elapsed frame, preserving the
            // four independent decay terms and the same near-target settling.
            double a = flightAge;
            dt = Math.Min(dt, 20);
            flightAge += dt;
            dt -= .94 * rangeWeight * 45 * (Math.Exp(-a / 45) - Math.Exp(-flightAge / 45));
        }
        double cx = (gx[0] + gx[2]) * .5, cy = (gy[0] + gy[2]) * .5;
        double min = 2, max = -2;
        for (int k = 0; k < 4; k++)
        {
            px[k] = X[k];
            py[k] = Y[k];
            double vx = gx[k] - X[k], vy = gy[k] - Y[k];
            double d = Math.Sqrt(vx * vx + vy * vy);
            // Half-diagonal cancels in the min-max normalization below.
            dot[k] = d < .000001 ? 0 : ((gx[k] - cx) * vx + (gy[k] - cy) * vy) / d;
            min = Math.Min(min, dot[k]);
            max = Math.Max(max, dot[k]);
        }
        Moving = false;
        for (int k = 0; k < 4; k++)
        {
            double weight = max - min < 1e-8 ? 0 : (dot[k] - min) / (max - min);
            // Extra separation on single-character moves, with the normal Kitty
            // time constants for long jumps and the explicit Kitty preset.
            double decay = (400 - (300 - (flying ? 60 * rangeWeight : 0)) * weight) * (Speed == 0   ? .68
                                                                                       : Speed == 2 ? 1.48
                                                                                                    : 1);
            decay += shortMove * (755 - 785 * weight);
            double carry = Math.Pow(2, -10 * dt / decay);
            X[k] = gx[k] + (X[k] - gx[k]) * carry;
            Y[k] = gy[k] + (Y[k] - gy[k]) * carry;
            Moving |= Math.Abs(X[k] - gx[k]) >= .5 || Math.Abs(Y[k] - gy[k]) >= .5;
        }
        if (!Moving)
        {
            for (int k = 0; k < 4; k++)
            {
                X[k] = gx[k];
                Y[k] = gy[k];
            }
            if (flying)
                EndTravel();
        }
    }
    float[] mask = new float[0];

    // Kitty stores TR, BR, BL, TL independently. Retain the user-selected oblique
    // strip at distance, then resolve it into those four true desktop corners.
    // Reference: kitty/cursor_trail.c and cursor-trail-motion-blur.slang.
    bool resolving;
    internal double LandingError()
    {
        double error = 0;
        for (int i = 0; i < 4; i++)
            error = Math.Max(error, Math.Max(Math.Abs(sx[i] - gx[i]), Math.Abs(sy[i] - gy[i])));
        return error;
    }
    internal void Quad(double u, int left, int top)
    {
        double near = double.MaxValue, far = -1, ax = 0, ay = 0, bx = 0, by = 0;
        for (int k = 0; k < 4; k++)
        {
            double dx = px[k] + (X[k] - px[k]) * u - gx[k];
            double dy = py[k] + (Y[k] - py[k]) * u - gy[k];
            double d = dx * dx + dy * dy;
            if (d < near)
            {
                near = d;
                ax = dx;
                ay = dy;
            }
            if (d > far)
            {
                far = d;
                bx = dx;
                by = dy;
            }
        }
        double cx = (gx[0] + gx[2]) * .5 - left, cy = (gy[0] + gy[2]) * .5 - top;
        double vx = ax - bx, vy = ay - by, len = Math.Sqrt(vx * vx + vy * vy);
        double ux = vx / Math.Max(.001, len), uy = vy / Math.Max(.001, len);
        double half = (gy[2] - gy[0]) * .46;
        double radius = half * (.22 + .78 * Math.Abs(ux));
        double slant = Math.Min(len * .22, radius * .39);
        double ex = uy * radius + ux * slant, ey = -ux * radius + uy * slant;

        double dist = Math.Sqrt(far);
        double size = Math.Min(38, Math.Max(14, gy[2] - gy[0]));
        double begin = Math.Min(2.55 * size, Math.Max(1.30 * size, 107 - Target.H));
        double blend = Math.Max(0, Math.Min(1, (begin - dist) / (begin - .48 * size)));
        blend = blend * blend * (3 - 2 * blend);
        resolving = blend > 0;
        if (!resolving && Target.NativeWidth > 0 && Math.Abs(ux) > .94)
        {
            if (ux > 0)
                cx = Math.Min(cx, gx[2] - left - .25 - Math.Max(ax, bx) - Math.Abs(ex));
            else
                cx = Math.Max(cx, gx[0] - left + .25 - Math.Min(ax, bx) + Math.Abs(ex));
        }
        // Rotate the index order of the long strip once per motion, so the
        // top-right vertex always returns to the real top-right corner.
        int first = approachCorner;
        for (int j = 0; j < 4; j++)
        {
            int k = (first + j) & 3;
            double sign = (j == 0 || j == 3) ? 1 : -1;
            double stripX = cx + (j < 2 ? ax : bx) + sign * ex, stripY = cy + (j < 2 ? ay : by) + sign * ey;
            double actualX = px[k] + (X[k] - px[k]) * u - left, actualY = py[k] + (Y[k] - py[k]) * u - top;
            sx[k] = stripX + (actualX - stripX) * blend;
            sy[k] = stripY + (actualY - stripY) * blend;
        }
    }
    int approachCorner;
    internal bool Parallel()
    {
        return Math.Abs(sx[0] + sx[2] - sx[1] - sx[3]) < 1e-6 &&
               Math.Abs(sy[0] + sy[2] - sy[1] - sy[3]) < 1e-6;
    }
    int width, height;
    // Add the integral of a horizontal interval using a difference array.
    void Span(int offset, double a, double b)
    {
        if (offset < 0 || offset >= width * height)
            return;
        if (a > b)
        {
            double old = a;
            a = b;
            b = old;
        }
        a = Math.Max(0, a);
        b = Math.Min(width - 2, b);
        if (b <= a)
            return;
        int l = (int)a, r = (int)b;
        mask[offset + l] += (float)(l + 1 - a);
        mask[offset + l + 1] += (float)(a - l);
        mask[offset + r] -= (float)(r + 1 - b);
        mask[offset + r + 1] -= (float)(b - r);
    }
    void Tri(int a, int b, int c)
    {
        if (sy[a] > sy[b])
        {
            int i = a;
            a = b;
            b = i;
        }
        if (sy[b] > sy[c])
        {
            int i = b;
            b = c;
            c = i;
        }
        if (sy[a] > sy[b])
        {
            int i = a;
            a = b;
            b = i;
        }
        double ya = sy[a], yb = sy[b], yc = sy[c];
        if (yc - ya < .00001)
            return;
        double ac = (sx[c] - sx[a]) / (yc - ya), ab = yb == ya ? 0 : (sx[b] - sx[a]) / (yb - ya),
               bc = yc == yb ? 0 : (sx[c] - sx[b]) / (yc - yb);
        int end = (int)Math.Ceiling(yc * 8 - .5);
        for (int row = (int)Math.Ceiling(ya * 8 - .5); row < end; row++)
        {
            double y = (row + .5) / 8;
            Span((row >> 3) * width, sx[a] + ac * (y - ya),
                 y < yb ? sx[a] + ab * (y - ya) : sx[b] + bc * (y - yb));
        }
    }
    [DllImport("kernel32.dll", EntryPoint = "RtlZeroMemory")]
    static extern void Zero(IntPtr ptr, UIntPtr length);
    // A diagonal window change can cover millions of transparent pixels.
    // Shade just a band around the parallelogram and the new caret.
    static bool Clip(double slope, double intercept, double low, double high, ref double lo, ref double hi)
    {
        if (Math.Abs(slope) < 1e-9)
            return intercept >= low && intercept <= high;
        double a = (low - intercept) / slope, b = (high - intercept) / slope;
        lo = Math.Max(lo, Math.Min(a, b));
        hi = Math.Min(hi, Math.Max(a, b));
        return hi > lo;
    }
    static uint BlendEdge(Color c, double a)
    {
        a = Math.Max(0, Math.Min(1, a));
        return (uint)(((int)(a * 255 + .5) << 24) | ((int)(a * c.R + .5) << 16) | ((int)(a * c.G + .5) << 8) |
                      (int)(a * c.B + .5));
    }

    unsafe void LongJump(int left, int top, bool beamOnly = false)
    {
        if (width * 2 >= stride)
            Zero(bits, (UIntPtr)(uint)(stride * height * 4));
        else
            for (int j = 0; j < height; j++)
                Zero(bits + j * stride * 4, (UIntPtr)(uint)(width * 4));
        Quad(Blur ? .88 : 1, left, top);
        if (resolving)
        {
            Paint(left, top);
            return;
        }
        int a0 = approachCorner, a1 = (a0 + 1) & 3, a2 = (a0 + 2) & 3, a3 = (a0 + 3) & 3;
        double hx = (sx[a0] + sx[a1]) * .5, hy = (sy[a0] + sy[a1]) * .5;
        double tx = (sx[a2] + sx[a3]) * .5, ty = (sy[a2] + sy[a3]) * .5;
        double len = Math.Sqrt((hx - tx) * (hx - tx) + (hy - ty) * (hy - ty));
        double ux = (hx - tx) / Math.Max(.001, len), uy = (hy - ty) / Math.Max(.001, len);
        double radius = Math.Abs((sx[a0] - hx) * uy - (sy[a0] - hy) * ux);
        double tilt = ((sx[a0] - hx) * ux + (sy[a0] - hy) * uy) / Math.Max(.001, radius);

        Color head = Tint;
        if (beamOnly && Palette == Adaptive && flightFrom.Light != Target.Light)
        {
            // A dark-to-light (or light-to-dark) switch should remain visible
            // while the trail is still crossing the source editor.
            Point mid = new Point(left + (int)((hx + tx) * .5), top + (int)((hy + ty) * .5));
            if (flightFrom.Window != Target.Window &&
                Win.GetAncestor(Win.WindowFromPoint(mid), 2) == flightFrom.Window)
                head = flightFrom.Light ? Color.Black : Color.White;
        }
        int pad = (int)Math.Ceiling(radius * 1.5 + 9);

        // Eight subpixel scanlines with horizontal pixel area integration.
        // Reuse one row of differences, including on long, shallow diagonals.
        if (mask.Length < width + 2)
            mask = new float[width + 2];
        else
            Array.Clear(mask, 0, width + 2);
        uint solid = unchecked((uint)head.ToArgb());
        double dirX = -uy, dirY = ux;
        double alongX = ux - tilt * uy, alongY = uy + tilt * ux;
        for (int j = Math.Max(0, (int)Math.Min(ty, hy) - pad); j < Math.Min(height, Math.Max(ty, hy) + pad);
             j++)
        {
            int first = width + 1, last = 0;
            for (int k = 0; k < 8; k++)
            {
                double dy = j + (k + .5) / 8 - ty, lo = -tx, hi = width - tx;
                if (!Clip(dirX, dirY * dy, -radius, radius, ref lo, ref hi) ||
                    !Clip(alongX, alongY * dy, 0, len, ref lo, ref hi))
                    continue;
                lo = Math.Max(0, lo + tx);
                hi = Math.Min(width, hi + tx);
                if (hi <= lo)
                    continue;
                Span(0, lo, hi);
                first = Math.Min(first, (int)lo);
                last = Math.Max(last, (int)hi + 1);
            }
            uint *row = (uint *)bits + j * stride;
            float coverage = 0;
            for (int i = first; i <= last; i++)
            {
                coverage += mask[i];
                mask[i] = 0;
                if (i < width && coverage > .003f)
                    row[i] = coverage >= 7.997f ? solid : BlendEdge(head, coverage * .125);
            }
        }
        if (beamOnly)
            return;
        int x = Target.X - left, y = Target.Y - top, w = (int)(gx[0] - gx[2]), h = Target.H;

        const uint core = 0;
        for (int j = y; j < y + h; j++)
        {
            uint *row = (uint *)bits + j * stride;
            for (int i = x; i < x + w; i++)
                row[i] = core;
        }
    }
    unsafe void Paint(int left, int top)
    {
        int count = width * height;
        if (count > mask.Length)
            mask = new float[count + 2048];
        else
            Array.Clear(mask, 0, count);
        int n = Blur ? 16 : 1;
        if (Moving)
        {

            for (int j = 0; j < n; j++)
            {
                double u = Blur ? .76 + .24 * (j + .5) / n : 1;
                Quad(u, left, top);
                Tri(0, 1, 2);
                Tri(0, 2, 3);
            }
            float inv = .125f / n;
            for (int y = 0; y < height; y++)
            {
                float sum = 0;
                for (int i = y * width, end = i + width; i < end; i++)
                {
                    sum += mask[i];
                    mask[i] = Math.Min(1f, Math.Max(0f, sum * inv));
                }
            }
        }

        Color head = Tint;
        const uint core = 0;
        int startX = Target.X - left, startY = Target.Y - top, endX = (int)gx[0] - left,
            endY = (int)gy[2] - top;
        for (int y = 0; y < height; y++)
        {
            uint *row = (uint *)bits + y * stride;
            bool onLine = y >= startY && y < endY;
            for (int x = 0; x < width; x++)
            {
                if (onLine && x >= startX && x < endX)
                {
                    row[x] = core;
                    continue;
                }
                double alpha = mask[y * width + x];
                if (alpha < .003)
                {
                    row[x] = 0;
                    continue;
                }
                int red = (int)(head.R * alpha + .5), green = (int)(head.G * alpha + .5),
                    blue = (int)(head.B * alpha + .5);
                row[x] = (uint)(((int)(255 * alpha + .5) << 24) | (red << 16) | (green << 8) | blue);
            }
        }
    }
    void DrawTravel(Graphics preview)
    {
        Quad(Blur ? .88 : 1, 0, 0);
        double l = sx[0], r = l, t = sy[0], b = t;
        for (int k = 1; k < 4; k++)
        {
            l = Math.Min(l, sx[k]);
            r = Math.Max(r, sx[k]);
            t = Math.Min(t, sy[k]);
            b = Math.Max(b, sy[k]);
        }
        if (resolving)
        {
            for (int i = 0; i < 4; i++)
            {
                l = Math.Min(l, px[i]);
                r = Math.Max(r, px[i]);
                t = Math.Min(t, py[i]);
                b = Math.Max(b, py[i]);
            }
        }
        int left = (int)Math.Floor(l) - 10, top = (int)Math.Floor(t) - 10;
        width = TravelWidth = (int)Math.Ceiling(r) + 10 - left;
        height = (int)Math.Ceiling(b) + 10 - top;
        if ((long)width * height > 3000000 || width > 6000 || height > 4000)
            return;
        Ensure(width, height);
        LongJump(left, top, true);
        if (preview != null)
        {
            using (var bm = new Bitmap(width, height, stride * 4, PixelFormat.Format32bppPArgb, bits))
                preview.DrawImageUnscaled(bm, left, top);
            return;
        }
        var pos = new Point(left, top);
        var zero = Point.Empty;
        var size = new Size(width, height);
        var bf = new Blend { alpha = 255, format = 1 };
        if (!UpdateLayeredWindow(travel.Handle, IntPtr.Zero, ref pos, ref size, dc, ref zero, 0, ref bf, 2))
        {
            return;
        }

        if (!travelShown)
        {
            travelShown = SetWindowPos(travel.Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x0053);
        }
    }
    internal Rectangle CoreBounds()
    {
        if (!MatchCore || !Target.Valid || Target.NativeWidth < 0)
            return Rectangle.Empty;
        int native = Target.NativeWidth;
        int extra = (int)(gx[0] - gx[2]) - native;
        if (extra <= 0)
            return Rectangle.Empty;
        return new Rectangle(Target.X + native, Target.Y, extra, Target.H);
    }
    bool DrawFallback()
    {
        gpu.Hide();
        return false;
    }
    bool Compose()
    {
        if (gpu == null)
            return false;
        try
        {
            Rectangle core = CoreBounds();
            gpu.GuardedColumn = Target.NativeWidth == 1;
            if (!Moving && core.IsEmpty)
            {
                gpu.Hide();
                return true;
            }
            int pad = Math.Max(42, Target.H * 2);
            double l = Target.X, r = gx[0], t = Target.Y, b = t + Target.H;
            if (Moving)
            {
                Quad(Blur ? .88 : 1, 0, 0);
                // Reserve the sweep once, including the previous corner positions.
                for (int i = 0; i < 4; i++)
                {
                    l = Math.Min(l, Math.Min(sx[i], px[i]));
                    r = Math.Max(r, Math.Max(sx[i], px[i]));
                    t = Math.Min(t, Math.Min(sy[i], py[i]));
                    b = Math.Max(b, Math.Max(sy[i], py[i]));
                }
            }
            var required = Rectangle.FromLTRB((int)Math.Floor(l) - 2, (int)Math.Floor(t) - 2,
                                              (int)Math.Ceiling(r) + 2, (int)Math.Ceiling(b) + 2);
            if (regionOwner != Target.Window || !gpu.Showing || !editorArea.Contains(Target.X, Target.Y))
            {
                Win.Rect wr;
                editorArea = Rectangle.Empty;
                regionOwner = Target.Window;
                if (Win.GetWindowRect(regionOwner, out wr) && wr.R > wr.L && wr.B > wr.T &&
                    wr.R - wr.L <= 5120 && wr.B - wr.T <= 3200)
                    editorArea = Rectangle.FromLTRB(wr.L, wr.T, wr.R, wr.B);
            }
            if (!gpu.Showing || !region.Contains(required))
            {
                region = required;
                region.Inflate(pad, pad);
                if (!editorArea.IsEmpty)
                    region = Rectangle.Union(region, editorArea);
            }
            if (region.Width > 9600 || region.Height > 5400)
                throw new InvalidOperationException();
            Color color = Tint;
            if (flying && Palette == Adaptive && flightFrom.Light != Target.Light &&
                flightFrom.Window != Target.Window)
            {
                var mid = new Point((int)((sx[0] + sx[2]) * .5), (int)((sy[0] + sy[2]) * .5));
                if (Win.GetAncestor(Win.WindowFromPoint(mid), 2) == flightFrom.Window)
                    color = flightFrom.Light ? Color.Black : Color.White;
            }
            if (travelShown)
            {
                ShowWindow(travel.Handle, 0);
                travelShown = false;
            }
            if (shown)
            {
                ShowWindow(Handle, 0);
                shown = false;
            }
            if (Moving && resolving && (!Parallel() || Target.NativeWidth > 0 || !MatchCore))
            {
                const int side = ComposedTrail.PatchSize;
                if (required.Width > side - 4 || required.Height > side - 4)
                    return DrawFallback();
                int ox = required.Left - (side - required.Width) / 2,
                    oy = required.Top - (side - required.Height) / 2;
                width = height = side;
                Ensure(side, side);
                Paint(ox, oy);
                gpu.Draw(region, null, null, Tint, core, Tint, bits, stride * 4, new Point(ox, oy));
            }
            else
                gpu.Draw(region, Moving ? sx : null, Moving ? sy : null, color, core, Tint);
            return true;
        }
        catch
        {
            SetAcceleration(false);
            return false;
        }
    }
    int coreX, coreY, coreW, coreH, coreColor;
    // Submit the new insertion point before doing any trail work. The OS retains
    // its surface, so a normal keypress changes just the top-left coordinates.
    unsafe void SnapCore()
    {
        var bar = CoreBounds();
        if (bar.IsEmpty)
        {
            if (shown)
                ShowWindow(Handle, 0);
            shown = false;
            return;
        }
        int x = bar.X, y = bar.Y, w = bar.Width, h = bar.Height, color = Tint.ToArgb();
        if (shown && w == coreW && h == coreH && color == coreColor)
        {
            if (x == coreX && y == coreY)
                return;
            if (SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0, 0x0415))
            {
                coreX = x;
                coreY = y;
                return;
            }
        }
        Ensure(w, h);
        for (int j = 0; j < h; j++)
        {
            uint *row = (uint *)bits + j * stride;
            for (int i = 0; i < w; i++)
                row[i] = unchecked((uint)color);
        }
        var pos = new Point(x, y);
        var zero = Point.Empty;
        var size = new Size(w, h);
        var bf = new Blend { alpha = 255, format = 1 };
        if (!UpdateLayeredWindow(Handle, IntPtr.Zero, ref pos, ref size, dc, ref zero, 0, ref bf, 2))
        {
            if (shown)
                ShowWindow(Handle, 0);
            shown = false;
            return;
        }
        coreX = x;
        coreY = y;
        coreW = w;
        coreH = h;
        coreColor = color;
        if (!shown)
        {
            shown = SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x0053);
        }
    }
    public void Render(double now, Graphics preview)
    {
        if (!Target.Valid)
            return;
        if (preview == null)
        {
            if (Win.GetForegroundWindow() != Target.Window)
            {
                Depart(now);
                return;
            }
            if (gpu == null)
                SnapCore();
        }
        Step(now);
        bool accelerated = preview == null && gpu != null;
        if (accelerated && Compose())
        {
            Animating = Moving || flying;
            return;
        }
        if (accelerated)
            SnapCore();
        if (!Moving)
            EndTravel();
        else
        {
            if (flying)
                DrawTravel(preview);
            else
                RenderLocal(now, preview);
        }
        Animating = Moving || flying;
        if (preview != null && !CoreBounds().IsEmpty)
            using (var brush = new SolidBrush(Tint)) preview.FillRectangle(brush, CoreBounds());
    }

    void RenderLocal(double now, Graphics preview)
    {

        if (!MatchCore && !Moving)
        {
            Hide();
            return;
        }
        double l = gx[2], r = gx[0], t = gy[0], b = gy[2];
        if (Moving)
            for (int k = 0; k < 4; k++)
            {
                l = Math.Min(l, Math.Min(px[k], X[k]));
                r = Math.Max(r, Math.Max(px[k], X[k]));
                t = Math.Min(t, Math.Min(py[k], Y[k]));
                b = Math.Max(b, Math.Max(py[k], Y[k]));
            }
        int pad = Moving ? (int)Math.Ceiling(Target.H * .79 + 6) : 0;
        int left = (int)Math.Floor(l) - pad, top = (int)Math.Floor(t) - pad;
        width = (int)Math.Ceiling(r) + pad - left;
        height = (int)Math.Ceiling(b) + pad - top;
        if ((long)width * height > 7000000 || width > 9600 || height > 5400)
        {
            Moving = false;
            for (int k = 0; k < 4; k++)
            {
                X[k] = gx[k];
                Y[k] = gy[k];
            }
            Render(now, preview);
            return;
        }
        Ensure(width, height);
        if (Moving && (long)width * height > 54000)
            LongJump(left, top);
        else
            Paint(left, top);
        if (preview != null)
        {
            using (var bm = new Bitmap(width, height, stride * 4, PixelFormat.Format32bppPArgb, bits))
                preview.DrawImageUnscaled(bm, left, top);
        }
        else
        {
            Point pos = new Point(left, top), zero = Point.Empty;
            Size sz = new Size(width, height);
            var bf = new Blend { alpha = 255, format = 1 };
            if (UpdateLayeredWindow(travel.Handle, IntPtr.Zero, ref pos, ref sz, dc, ref zero, 0, ref bf, 2))
            {

                if (!travelShown)
                {
                    travelShown = SetWindowPos(travel.Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x0053);
                }
            }
            else
            {
                EndTravel();
                return;
            }
        }
    }
}
