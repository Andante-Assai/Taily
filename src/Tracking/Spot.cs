// SPDX-License-Identifier: GPL-3.0-only
using System;

internal struct Spot
{
    public IntPtr Window, Focus;
    public int X, Y, H, W, Field;
    // 0: normal overlay. Positive: native pixels the overlay must leave
    // visible. Negative: historical position only; never draw a core here.
    public int NativeWidth;
    public string Source;
    public bool Light;
    public bool Valid
    {
        get {
            return Window != IntPtr.Zero && H > 0;
        }
    }
    public bool Same(Spot b)
    {
        return Window == b.Window && Focus == b.Focus && Field == b.Field && X == b.X && Y == b.Y &&
               H == b.H && W == b.W && Light == b.Light && NativeWidth == b.NativeWidth;
    }
}
