// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Drawing;

// Chromium can briefly report the start of an editor while its accessibility
// tree is being rebuilt. Hold an unexpected backward jump for confirmation.
internal sealed class EditorContinuity
{
    Spot pending, stable, origin;
    long since, confirmedAt, forwardAt = -10000;
    bool pendingStart;
    internal void Reset()
    {
        pending = stable = origin = new Spot();
        forwardAt = -10000;
    }
    internal bool WaitForConfirmation(Spot next, Spot prev, Rectangle bounds, long now)
    {
        if (!next.Valid)
        {
            pending = new Spot();
            return false;
        }
        // Keep an independent last-good position when a page briefly removes
        // and recreates its accessible editor or changes its child HWND.
        if (!prev.Valid && stable.Valid && stable.Window == next.Window && now - confirmedAt < 900)
            prev = stable;
        bool same = prev.Valid && next.Window == prev.Window;
        if (!same)
        {
            Reset();
            origin = next;
        }
        bool nearLeft =
            !bounds.IsEmpty && next.X >= bounds.Left - 4 && next.X <= bounds.Left + Math.Max(20, next.H * 2);
        bool first = origin.Valid && Math.Abs(origin.X - next.X) <= 3 && Math.Abs(origin.Y - next.Y) <= 4;
        int dx = prev.X - next.X, dy = prev.Y - next.Y;
        bool sameRow = Math.Abs(dy) <= Math.Max(4, next.H / 2);
        bool toStart = nearLeft || first;
        bool backwards = same && ((dy > Math.Max(4, next.H / 2) && (toStart || dx > next.H)) ||
                                  (sameRow && (dx > Math.Max(36, next.H * 2) || (toStart && dx > 4))));
        if (backwards)
        {
            bool waiting = pending.Valid && pending.Window == next.Window;
            bool changes = waiting && (Math.Abs(pending.X - next.X) > 3 || Math.Abs(pending.Y - next.Y) > 3);
            bool held = changes && now - since < 110 &&
                        ((next.X < pending.X - 3 && Math.Abs(next.Y - pending.Y) < 4 && !pendingStart) ||
                         next.Y < pending.Y - next.H / 2);
            if (!held)
            {
                if (!waiting || changes)
                {
                    pending = next;
                    pendingStart = toStart;
                    since = now;
                    return true;
                }
                int delay = pendingStart && now - forwardAt < 480 ? 88 : pendingStart ? 38 : 22;
                if (now - since < delay)
                    return true;
            }
        }
        if (same && sameRow && dx < -3)
            forwardAt = now;
        pending = new Spot();
        stable = next;
        confirmedAt = now;
        return false;
    }
}
