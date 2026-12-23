// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Drawing;
using System.Runtime.InteropServices;

// Weixin can hide OBJID_CARET when switching input methods. Recognize a
// narrow vertical bar near the input line; never OCR or retain the pixels.
internal sealed class WeixinLocator : IDisposable
{
    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out Point pt);
    const int W = 600, H = 108;
    Bitmap strip;
    Graphics gr;
    long next, until, lastProbe, anchorAt;
    int phase;
    Point origin;
    Spot last, anchor;
    bool observed;
    IntPtr probeWindow;
    Point probePoint;
    long probeUntil;
    public void ProbeClick(IntPtr window, Point point, long now)
    {
        probeWindow = window;
        probePoint = point;
        probeUntil = now + 450;
        next = 0;
    }
    IntPtr savedWindow;
    Point savedRelative;
    long savedTime;
    int expected;
    public void Dispose()
    {
        if (gr != null)
            gr.Dispose();
        if (strip != null)
            strip.Dispose();
    }
    public void Forget()
    {
        last = anchor = new Spot();
        observed = false;
        next = until = anchorAt = lastProbe = 0;
    }
    void Remember(Spot s, long now)
    {
        Win.Rect r;
        if (!Win.GetWindowRect(s.Window, out r))
            return;
        savedWindow = s.Window;
        savedRelative = new Point(s.X - r.L, r.B - s.Y);
        savedTime = now;
    }

    public void Seed(Spot s, long time)
    {
        if (anchorAt == time && anchor.Same(s))
            return;
        anchor = last = s;
        observed = false;
        anchorAt = time;
        until = time + 1450;
        next = 0;
        Remember(s, time);
    }
    internal static Point MainCenter(Spot pos, int lineHeight)
    {
        // Cover the entire previous and next row (30 px pitch at 144 DPI).
        // A backspace at the start of a row must not wait for a second scan.
        return new Point(pos.X + Math.Min(132, lineHeight * 4), pos.Y + lineHeight / 2);
    }
    // The IME underline can touch the bottom of the bar and a preedit glyph
    // can touch its side. Look for the native green run independently of both
    // edges. Ignore wide UI elements and our two-pixel reference aperture.
    static unsafe bool NativeGreen(byte *p)
    {
        return p[1] - p[2] > 34 && p[1] - p[0] > 14;
    }
    internal static unsafe Rectangle GreenLine(Bitmap image, int h, int oldX, int oldY)
    {
        int w = image.Width, rows = image.Height, tol = Math.Max(2, h / 8);
        if (h < 10 || h > rows)
            return Rectangle.Empty;
        var data = image.LockBits(new Rectangle(0, 0, w, rows), System.Drawing.Imaging.ImageLockMode.ReadOnly,
                                  System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        Rectangle best = Rectangle.Empty;
        int score = int.MaxValue;
        try
        {
            int stride = data.Stride;
            for (int y = 0; y <= rows - h + tol; y++)
            {
                byte *row = (byte *)data.Scan0 + y * stride;
                for (int x = 1; x < w - 1; x++)
                {
                    byte *p = row + 4 * x;
                    if (!NativeGreen(p) || (y > 0 && NativeGreen(p - stride)))
                        continue;
                    int n = 1;
                    while (y + n < rows && n <= h + tol && NativeGreen(p + n * stride))
                        n++;
                    if (Math.Abs(n - h) > tol)
                        continue;
                    int mid = n / 2 * stride;
                    if (NativeGreen(p + mid - 4))
                        continue;
                    int cols = 1;
                    while (cols < 6 && x + cols < w && NativeGreen(p + mid + cols * 4))
                        cols++;
                    if (cols > Math.Max(4, h / 6) || cols > 5 || (cols == 1 && Math.Abs(n - h) > 1))
                        continue;
                    if (Math.Abs(oldX - x) < 4 && Math.Abs(oldY - y) < 4)
                        continue;
                    int cost = 40 * Math.Abs(n - h) + Math.Abs(w / 2 - x) + Math.Abs(rows - n - 2 * y);
                    if (cost < score)
                    {
                        best = new Rectangle(x, y, cols, n);
                        score = cost;
                    }
                }
            }
        }
        finally
        {
            image.UnlockBits(data);
        }
        return best;
    }
    // On Windows 11 the transparent IME popup can own the hit test even
    // directly over the visible green Weixin insertion point.
    internal static bool ImeHit(IntPtr hit, IntPtr root)
    {
        if (hit == IntPtr.Zero || root == IntPtr.Zero)
            return false;
        var cls = Win.Class(hit);
        if (cls == "Windows.UI.Core.CoreWindow" && Win.Class(root) == "ApplicationFrameWindow")
            return true;
        return cls == "IME" || cls == "MSCTFIME UI" || cls == "Microsoft.IME.CandidateWindow.View";
    }
    static bool GreenBar(Bitmap frame, int x, int y, int h)
    {
        if (x < 0 || y < 0 || x >= frame.Width || y + h > frame.Height || h < 10)
            return false;
        var a = frame.GetPixel(x, y + h / 2 - 1);
        var b = frame.GetPixel(x, y + h / 2);
        if (a.G - a.R > 34 && a.G - a.B > 14 && b.G - b.R > 34 && b.G - b.B > 14)
            return true;
        int green = 0;
        for (int i = 0; i < h; i += 2)
        {
            var c = frame.GetPixel(x, y + i);
            if (c.G - c.R > 34 && c.G - c.B > 14)
                green++;
        }
        return green >= (h + 3) / 4;
    }
    static bool Allowed(IntPtr hwnd, Point p)
    {
        var hit = Win.WindowFromPoint(p);
        var root = Win.GetAncestor(hit, 2);
        return root == hwnd || ImeHit(hit, root);
    }
    Spot Scan(IntPtr hwnd, IntPtr focus, Win.Rect box, Point center)
    {
        int width = Math.Min(W, box.R - box.L);
        origin = new Point(Math.Max(box.L, Math.Min(box.R - width, center.X - width / 2)),
                           Math.Max(box.T, Math.Min(box.B - H, center.Y - H / 2)));
        if (Win.GetForegroundWindow() != hwnd)
            return new Spot();
        var topHit = Win.WindowFromPoint(new Point(origin.X + width / 2, origin.Y + H / 2));
        var topRoot = Win.GetAncestor(topHit, 2);
        if (topRoot != hwnd && !ImeHit(topHit, topRoot) &&
            Win.GetAncestor(Win.WindowFromPoint(new Point(origin.X + width / 2, origin.Y + 8)), 2) != hwnd)
            return new Spot();
        if (strip == null || strip.Width != width)
        {
            Dispose();
            strip = new Bitmap(width, H);
            gr = Graphics.FromImage(strip);
        }
        Rectangle candidate;
        try
        {
            gr.CopyFromScreen(origin, Point.Empty, strip.Size);
            int oldX = last.Valid ? last.X - origin.X : -10, oldY = last.Valid ? last.Y - origin.Y : -10;
            bool current = last.Valid && GreenBar(strip, oldX, oldY, last.H);
            if (current && Allowed(hwnd, new Point(last.X, last.Y + last.H / 2)))
                observed = true;
            // Only a native green run can supply a new location. Neither glyphs,
            // old row starts nor a monochrome overlay carry insertion coordinates.
            candidate = GreenLine(strip, expected, current ? oldX : -10, oldY);
        }
        finally
        {
            gr.Clear(Color.Black);
        }
        if (!candidate.IsEmpty)
        {
            int x = candidate.X + origin.X, y = candidate.Y + origin.Y;
            if (Allowed(hwnd, new Point(x, y + candidate.Height / 2)) && Win.GetForegroundWindow() == hwnd)
                return new Spot {
                    Window = hwnd,       Focus = focus,         X = x, Y = y, H = candidate.Height,
                    W = candidate.Width, Source = "Weixin line"
                };
        }
        return new Spot();
    }
    public Spot Search(IntPtr hwnd, IntPtr focus, long now, bool recent)
    {
        if (!recent && now < next)
            return Confirmed();
        observed = false;
        bool inspect = probeWindow == hwnd && now < probeUntil;
        next = now + ((inspect || recent) ? 5 : 48);
        Win.Rect box;
        if (!Win.GetWindowRect(hwnd, out box) || box.R - box.L < 160 || box.B - box.T < H)
            return new Spot();
        int dpi = (int)Win.GetDpiForWindow(hwnd);
        if (dpi < 72)
            dpi = 144;
        expected = (int)Math.Round(28 * dpi / 144.0);
        Point cursor;
        GetCursorPos(out cursor);
        bool nearEntry = cursor.X > box.L + W / 3 && cursor.X < box.R &&
                         cursor.Y > box.B - Math.Min(410, (box.B - box.T) / 2) && cursor.Y < box.B - 25;
        var lineStart = new Point(box.L + (int)(600 * dpi / 144.0), box.B - (int)(195 * dpi / 144.0));
        var center = last.Valid ? MainCenter(last, expected) : lineStart;
        if (!last.Valid && savedWindow == hwnd && now - savedTime < 60000)
            center = new Point(box.L + savedRelative.X, box.B - savedRelative.Y + expected / 2);
        Spot candidate = new Spot();
        if (inspect)
        {
            var search = new Point(lineStart.X, probePoint.Y);
            if (probePoint.X < box.L + (box.R - box.L) / 3)
                search.X = box.L + Math.Min(305, (box.R - box.L) / 4);
            var preferred = ((now / 20) % 2 == 0) ? probePoint : search;
            candidate = Scan(hwnd, focus, box, preferred);
            if (candidate.Valid)
                probeUntil = 0;
        }
        if (!candidate.Valid)
            candidate = Scan(hwnd, focus, box, center);
        bool wrapping = recent && last.Valid && box.R - last.X < Math.Max(460, expected * 19);
        if (!candidate.Valid && (!observed || inspect) &&
            now - lastProbe >= (wrapping ? 12
                                : recent ? 26
                                         : 260))
        {
            lastProbe = now;
            // Reacquire after a wrap, paste, click or Home/End jump.
            var extra =
                nearEntry && (Math.Abs(cursor.X - center.X) > 150 || Math.Abs(cursor.Y - center.Y) > 42)
                    ? cursor
                    : new Point(lineStart.X, last.Valid ? last.Y + expected : lineStart.Y);
            if (last.Valid && !inspect)
            {
                // Commit may wrap to a new line or move by a complete phrase.
                int choice = phase++ % 4;
                if (choice == 0 || choice == 2 || (wrapping && choice == 1))
                    extra = new Point(lineStart.X + W / 4, last.Y + expected * 3 / 2 + 3);
                else if (choice == 1)
                    extra = new Point(Math.Min(box.R - W / 2, last.X + W), last.Y + expected / 2);
                else
                    extra = new Point(last.X - W / 2, last.Y - expected / 2);
            }
            else if (!last.Valid && !inspect && (!nearEntry || (phase++ & 1) == 0))
            {
                // Don't let a saved search-box location or a parked pointer
                // starve the message area. Cover adjacent rows on every probe.
                int room = Math.Max(0, box.R - W / 2 - lineStart.X);
                int steps = (room + W - 41) / (W - 40);
                int probe = (rowProbe++ & 0x7fffffff);
                int part = (probe / 2) % (steps + 1);
                extra = new Point(lineStart.X + Math.Min(room, part * (W - 40)),
                                  lineStart.Y + ((probe & 1) == 0 ? 0 : expected * 2));
            }
            if (Math.Abs(extra.X - center.X) > 135 || Math.Abs(extra.Y - center.Y) > 20)
                candidate = Scan(hwnd, focus, box, extra);
        }
        if (candidate.Valid)
        {
            last = candidate;
            observed = true;
            Remember(candidate, now);
        }
        if (observed)
            until = now + 1450;
        else if (now >= until)
            last = new Spot();
        return Confirmed();
    }
    Spot Confirmed()
    {
        Spot result = last;
        if (result.Valid)
            result.NativeWidth = observed ? 1 : -1;
        return result;
    }
    int rowProbe;
}
