// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Drawing;
using System.Runtime.InteropServices;

// A small local sample on either side of the insertion point. No text access,
// screenshots on disk or full-window captures. The buffer stays on the MTA.
internal sealed class BackgroundTone : IDisposable
{
    const int Width = 101, Height = 9;
    Bitmap band;
    Graphics graphics;
    readonly int[] histogram = new int[32];
    Spot last;
    long sampled = -1000;
    public void Dispose()
    {
        if (graphics != null)
            graphics.Dispose();
        if (band != null)
            band.Dispose();
    }
    internal static bool Light(int level, bool known, bool prior)
    {
        return level >= (known ? (prior ? 123 : 165) : 144);
    }
    public bool Read(Spot s, long now)
    {
        bool same = s.Window == last.Window && s.Focus == last.Focus;
        int dx = Math.Abs(last.X - s.X), dy = Math.Abs(last.Y - s.Y);
        if (same && dy < s.H && dx < Math.Max(120, s.H * 4) && now - sampled < (dx + dy == 0 ? 460 : 105))
            return last.Light;
        bool result = same && last.Light;
        try
        {
            if (band == null)
            {
                band = new Bitmap(Width, Height);
                graphics = Graphics.FromImage(band);
            }
            Win.Rect box;
            if (!Win.GetWindowRect(s.Window, out box) || s.Window != Win.GetForegroundWindow())
                return result;
            int y = s.Y + Math.Max(0, (s.H - Height) / 5), left = s.X - Width / 2;
            graphics.CopyFromScreen(left, y, 0, 0, band.Size, CopyPixelOperation.SourceCopy);
            Array.Clear(histogram, 0, histogram.Length);
            int gap = Math.Max(12, Math.Min(32, (int)(s.H * .72)));
            for (int x = 0; x < Width; x += 2)
            {
                if (Math.Abs(x - Width / 2) < gap || left + x < box.L + 2 || left + x >= box.R - 2)
                    continue;
                for (int j = 0; j < Height; j += 2)
                {
                    Color c = band.GetPixel(x, j);
                    histogram[(54 * c.R + 183 * c.G + 19 * c.B) >> 11]++;
                }
            }
            int peak = 0, score = 0;
            for (int i = 0; i < histogram.Length; i++)
            {
                int v = histogram[i] * 2 + (i > 0 ? histogram[i - 1] : 0) + (i < 31 ? histogram[i + 1] : 0);
                if (v > score)
                {
                    peak = i;
                    score = v;
                }
            }
            if (score > 0)
                result = Light(peak * 8 + 4, same, last.Light);
        }
        catch (ExternalException)
        {
        }
        finally
        {
            if (graphics != null)
                graphics.Clear(Color.Black);
        }
        sampled = now;
        last = s;
        last.Light = result;
        return result;
    }
}
