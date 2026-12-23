// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Drawing;
using System.Runtime.InteropServices;

// The Chromium accessibility rectangle can be rounded independently from
// the painted bar. Fit its top and left edge on each newly exposed position.
internal sealed class CaretFit : IDisposable
{
    // Test a vertical edge against the pixels above and below it. Text
    // may touch its left edge, especially when entering adjacent CJK glyphs.

    static unsafe int Contrast(byte *a, byte *b)
    {
        return Math.Max(Math.Abs(a[0] - b[0]), Math.Max(Math.Abs(a[1] - b[1]), Math.Abs(a[2] - b[2])));
    }
    internal static unsafe Rectangle Find(Bitmap image, int targetHeight, int skipX, int skipY,
                                          bool allowThin = false)
    {
        int width = image.Width, height = image.Height;
        var data =
            image.LockBits(new Rectangle(0, 0, width, height), System.Drawing.Imaging.ImageLockMode.ReadOnly,
                           System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        Rectangle found = Rectangle.Empty;
        int best = int.MaxValue;
        try
        {
            int stride = data.Stride, tolerance = Math.Max(2, targetHeight / 8);
            for (int y = 1; y < height - targetHeight + tolerance; y++)
            {
                byte *row = (byte *)data.Scan0 + y * stride;
                for (int x = 2; x < width - 6; x++)
                {
                    if (Math.Abs(x - skipX) < 4 && Math.Abs(y - skipY) < 4)
                        continue;
                    byte *p = row + x * 4;
                    if (Contrast(p, p - stride) < 68 || (!allowThin && Contrast(p, p + 4) > 28))
                        continue;
                    if (Contrast(p, p - 4) < 30 && Contrast(p - 4, p - 4 - stride) > 65)
                        continue;
                    int n = 1;
                    while (y + n < height && n <= targetHeight + tolerance &&
                           Contrast(p, p + n * stride) <= 28 &&
                           (allowThin || Contrast(p, p + n * stride + 4) <= 28))
                        n++;
                    if (y + n >= height || Math.Abs(n - targetHeight) > tolerance ||
                        Contrast(p, p + n * stride) < 58)
                        continue;
                    int mid = (n / 2) * stride, cols = allowThin ? 1 : 2;
                    while (cols < 5 && Contrast(p, p + mid + cols * 4) < 32 &&
                           Contrast(p, p + cols * 4) < 32 &&
                           Contrast(p, p + (n - 1) * stride + cols * 4) < 32)
                        cols++;
                    if (cols > 4 || (cols == 1 && Math.Abs(n - targetHeight) > 2))
                        continue;
                    int lr = 0, rr = 0;
                    for (int k = 0; k < n; k += 2)
                    {
                        if (Contrast(p, p + k * stride - 4) > 58)
                            lr++;
                        if (Contrast(p, p + k * stride + cols * 4) > 58)
                            rr++;
                    }
                    if (Math.Max(lr, rr) < n / 3 || Math.Min(lr, rr) < 2)
                        continue;
                    int score = 45 * Math.Abs(n - targetHeight) + Math.Abs(width / 2 - x) +
                                2 * Math.Abs(height / 2 - (y + n / 2)) + 15 * Math.Abs(cols - 3);
                    if (score < best)
                    {
                        best = score;
                        found = new Rectangle(x, y, cols, n);
                    }
                }
            }
        }
        finally
        {
            image.UnlockBits(data);
        }
        return found;
    }

    Bitmap band;
    Graphics g;
    Bitmap inline;
    Graphics reader;
    long nextProbe;
    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out Point p);
    Spot raw, aligned;
    int adjustX, adjustY, adjustH;
    void ReleaseBand()
    {
        if (g != null)
            g.Dispose();
        if (band != null)
            band.Dispose();
        g = null;
        band = null;
    }
    public void Dispose()
    {
        ReleaseBand();
        if (reader != null)
            reader.Dispose();
        if (inline != null)
            inline.Dispose();
    }
    public Rectangle InField(IntPtr hwnd, Rectangle bounds, Spot last, int hint, long now,
                             bool composing = false)
    {
        if (now < nextProbe || bounds.Width < 14 || bounds.Height < 12)
            return Rectangle.Empty;
        nextProbe = now + (composing ? 12 : 75);
        if (Win.GetForegroundWindow() != hwnd)
            return Rectangle.Empty;
        int w = Math.Min(360, bounds.Width), h = Math.Min(96, bounds.Height);
        int typical =
            hint != 0 ? hint : Math.Min(h - 2, (int)Math.Round(28 * Win.GetDpiForWindow(hwnd) / 144.0));
        Point p;
        if (last.Valid)
            p = new Point(last.X, last.Y + last.H / 2);
        else if (!GetCursorPos(out p) || !bounds.Contains(p) || (now / 100) % 2 == 0)
            p = new Point(bounds.Left + w / 2, bounds.Top + h / 2);
        int x = Math.Max(bounds.Left, Math.Min(bounds.Right - w, p.X - w / 2));
        int y = Math.Max(bounds.Top, Math.Min(bounds.Bottom - h, p.Y - h / 2));
        var top = Win.WindowFromPoint(new Point(x + w / 2, y + h / 2));
        var root = Win.GetAncestor(top, 2);
        if (root != hwnd && !WeixinLocator.ImeHit(top, root))
            return Rectangle.Empty;
        if (inline == null || inline.Width != w || inline.Height != h)
        {
            if (reader != null)
                reader.Dispose();
            if (inline != null)
                inline.Dispose();
            inline = new Bitmap(w, h);
            reader = Graphics.FromImage(inline);
        }
        try
        {
            reader.CopyFromScreen(x, y, 0, 0, inline.Size);
            var bar = Find(inline, typical, last.Valid ? last.X - x : -10, last.Valid ? last.Y - y : -10,
                           composing);
            if (!bar.IsEmpty)
                bar.Offset(x, y);
            return bar;
        }
        catch (ExternalException)
        {
            return Rectangle.Empty;
        }
        finally
        {
            reader.Clear(Color.Black);
        }
    }
    internal static Rectangle Locate(Bitmap image, int x, int y, int h)
    {
        int best = int.MaxValue;
        Rectangle match = Rectangle.Empty;
        for (int i = Math.Max(2, x - 3); i <= Math.Min(image.Width - 3, x + 3); i++)
        {
            for (int j = Math.Max(2, y - 3); j <= Math.Min(image.Height - h + 1, y + 3); j++)
            {
                int initial = image.GetPixel(i, j).G;
                if (Math.Abs(image.GetPixel(i, j - 1).G - initial) < 67)
                    continue;
                int bottom = j + 1;
                while (bottom < image.Height && bottom - j <= h + 3 &&
                       Math.Abs(image.GetPixel(i, bottom).G - initial) <= 26)
                    bottom++;
                int height = bottom - j;
                if (bottom >= image.Height || Math.Abs(height - h) > 3 ||
                    Math.Abs(image.GetPixel(i, bottom).G - initial) < 62)
                    continue;
                int lr = 0, rr = 0;
                for (int row = j; row < bottom; row += 3)
                {
                    if (Math.Abs(image.GetPixel(i - 1, row).G - initial) > 48)
                        lr++;
                    if (Math.Abs(image.GetPixel(Math.Min(i + 6, image.Width - 1), row).G - initial) > 48)
                        rr++;
                }
                if (lr < 2 || rr < 2)
                    continue;
                int score = Math.Abs(height - h) * 4 + Math.Abs(j - y) + Math.Abs(i - x);
                if (score < best)
                {
                    match = new Rectangle(i, j, 1, height);
                    best = score;
                }
            }
        }
        return match;
    }
    long calibratedAt = -1000;
    public Spot Align(Spot s, bool desktopComposer, Spot previous, long now)
    {
        bool same = raw.Valid && raw.Window == s.Window && raw.Focus == s.Focus && raw.Field == s.Field &&
                    raw.H == s.H && raw.Source == s.Source;
        if (same && previous.Valid && raw.X == s.X && raw.Y == s.Y && raw.W == s.W)
            return aligned;
        if (!same)
        {
            // Fallback calibrated at 150% in the desktop composer, used only if
            // the native line is currently in the hidden half of its blink.
            bool sample = desktopComposer && Win.GetDpiForWindow(s.Window) == 144 && s.H == 28;
            adjustX = adjustY = sample ? -1 : 0;
            adjustH = 0;
        }
        raw = s;
        bool clearOfOld = !previous.Valid || previous.Window != s.Window || Math.Abs(previous.X - s.X) > 6 ||
                          Math.Abs(previous.Y - s.Y) > s.H;
        if (clearOfOld &&
            (!same || !previous.Valid || (now - calibratedAt >= 550 && Math.Abs(s.Y - previous.Y) > s.H)) &&
            Win.GetForegroundWindow() == s.Window)
        {
            calibratedAt = now;
            try
            {
                if (band == null || band.Height != s.H + 12)
                {
                    ReleaseBand();
                    band = new Bitmap(15, s.H + 12);
                    g = Graphics.FromImage(band);
                }
                g.CopyFromScreen(s.X - 6, s.Y - 6, 0, 0, band.Size);
                Rectangle candidate = Locate(band, 6, 6, s.H);
                if (!candidate.IsEmpty)
                {
                    adjustX = candidate.Left - 6;
                    adjustY = candidate.Top - 6;
                    adjustH = candidate.Height - s.H;
                }
            }
            catch (ExternalException)
            {
            }
            finally
            {
                if (g != null)
                    g.Clear(Color.Black);
            }
        }
        s.X += adjustX;
        s.Y += adjustY;
        s.H += adjustH;
        aligned = s;
        return s;
    }
}
