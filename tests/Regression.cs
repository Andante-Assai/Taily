// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
class Verify
{
    static Spot S(int x, int y)
    {
        return new Spot { Window = (IntPtr)1, Focus = (IntPtr)2, X = x, Y = y, H = 36, W = 1 };
    }
    [STAThread]
    static void Main()
    {
        try
        {
            Run();
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL " + ex.Message);
            Environment.ExitCode = 1;
        }
    }
    static void Run()
    {
        Win.SetProcessDpiAwarenessContext((IntPtr)(-4));
        using (var fx = new Ribbon())
        {
            fx.SystemWidth = 4;
            fx.MoveTo(S(90, 80), 0);
            using (var bm = new Bitmap(800, 400)) using (var g = Graphics.FromImage(bm))
            {
                fx.MoveTo(S(390, 80), 100);
                fx.Render(100, g);
                fx.Render(100 + 100 - 1000.0 / 165 - 50, g);
                fx.Render(100 + 100 - 1000.0 / 165, g);
                Console.WriteLine(
                    "100 ms remaining leading={0:F5}, trailing={1:F5}, target ratios=1/1024 and 1/sqrt(32)",
                    (394 - fx.X[0]) / 300, (390 - fx.X[3]) / 300);
                if (Math.Abs((394 - fx.X[0]) / 300 - 1.0 / 1024) > .00001 ||
                    Math.Abs((390 - fx.X[3]) / 300 - 1 / Math.Sqrt(32)) > .00001)
                    throw new Exception("decay");
                for (int x = 390; x < 394; x++)
                    if (bm.GetPixel(x, 96).ToArgb() != Color.White.ToArgb())
                        throw new Exception("moving core");
                double[] old = (double[])fx.X.Clone();
                fx.MoveTo(S(240, 170), 201);
                for (int i = 0; i < 4; i++)
                    if (old[i] != fx.X[i])
                        throw new Exception("retarget");
                for (int i = 1; i < 100; i++)
                    fx.Render(201 + i * 6, g);
                if (fx.Moving || fx.Animating)
                    throw new Exception("settle");
                var s = S(710, 120);
                s.Window = (IntPtr)3;
                fx.Depart(810);
                fx.MoveTo(s, 900);
                fx.Render(900, g);
                if (!fx.Moving || !fx.Parallel())
                    throw new Exception("switch failed");
                fx.Depart(920);
                fx.MoveTo(S(201, 92), 3500);
                fx.Render(3500, g);
                if (!fx.IsFlying)
                    throw new Exception("delayed switch");
                fx.SwitchTrail = false;
                fx.MoveTo(s, 3600);
                fx.Render(3600, g);
                fx.SwitchTrail = true;
                if (fx.Moving || fx.X[2] != 710)
                    throw new Exception("focus");
                Console.WriteLine("moving core OK, retarget OK, idle OK, delayed switch and opt-out OK");
                Spot wx = S(690, 240);
                wx.Window = (IntPtr)41;
                wx.Source = "Weixin line";
                wx.Field = 45;
                wx.H = 28;
                Spot qq = S(180, 180);
                qq.Window = (IntPtr)42;
                qq.Source = "MSAA";
                qq.Field = 46;
                qq.H = 30;
                qq.Light = true;
                fx.Clear();
                fx.MoveTo(wx, 0);
                fx.Render(0, g);
                fx.Depart(75);
                fx.Depart(1950);
                fx.Depart(3000);
                fx.MoveTo(qq, 5300);
                fx.Render(5300, g);
                if (!fx.IsFlying)
                    throw new Exception("Weixin to QQ");
                qq.Y--;
                qq.H = 28;
                fx.MoveTo(qq, 5310);
                fx.Render(5330, g);
                if (!fx.IsFlying || fx.TravelWidth < 24)
                    throw new Exception("QQ correction cancelled flight");
                fx.Depart(5340);
                fx.MoveTo(qq, 5420);
                fx.Render(5460, g);
                if (!fx.IsFlying)
                    throw new Exception("QQ focus jitter");
                for (int j = 1; j <= 90; j++)
                    fx.Render(5460 + j * 6, g);
                var arrival = fx.Target;
                if (fx.IsFlying || arrival.Window != qq.Window)
                    throw new Exception("arrival");
                fx.MoveTo(wx, 6100);
                fx.Render(6120, g);
                if (!fx.IsFlying)
                    throw new Exception("QQ return");
                for (int j = 1; j <= 95; j++)
                    fx.Render(6120 + j * 6, g);
                Spot second = wx;
                second.X -= 270;
                second.Field++;
                fx.MoveTo(second, 6800);
                fx.Render(6820, g);
                if (!fx.IsFlying)
                    throw new Exception("same HWND / different UIA controls");
                for (int j = 1; j <= 88; j++)
                    fx.Render(6820 + j * 6, g);
                second.Focus = (IntPtr)999;
                second.X += 190;
                fx.MoveTo(second, 7400);
                fx.Render(7410, g);
                if (!fx.IsFlying)
                    throw new Exception("same window / different HWND");
                fx.Clear();
                fx.MoveTo(qq, 8000);
                fx.Render(8000, g);
                if (fx.IsFlying)
                    throw new Exception("clear retained previous editor");
                fx.Clear();
                fx.MoveTo(S(90, 80), 0);
                var remote = S(390, 80);
                remote.Window = (IntPtr)20;
                fx.Depart(25);
                fx.MoveTo(remote, 100);
                for (int i = 1; i <= 10; i++)
                    fx.Render(100 + 10 * i - 1000.0 / 165, g);
                double lead = (394 - fx.X[0]) / 300, crossLag = (390 - fx.X[3]) / 300;
                if (Math.Abs(lead - 1.0 / 1024) > 1e-6 || Math.Abs(crossLag - 1 / Math.Sqrt(32)) > 1e-6)
                    throw new Exception("cross decay");
                Console.WriteLine("Cross 100ms remaining: {0:F6} / {1:F6}", lead, crossLag);
                var before = (double[])fx.X.Clone();
                remote.X += 65;
                fx.MoveTo(remote, 201);
                for (int k = 0; k < 4; k++)
                    if (fx.X[k] != before[k])
                        throw new Exception("cross retarget");
                fx.Depart(202);
                fx.MoveTo(S(230, 110), 209);
                for (int k = 0; k < 4; k++)
                    if (fx.X[k] != before[k])
                        throw new Exception("cross reversal");
                // The desktop loop stops calling Render the instant Animating clears.
                // Feeding a fixed frame count would hide a first-frame stall.
                fx.Clear();
                fx.MoveTo(wx, 0);
                fx.Render(0, g);
                fx.Depart(20);
                fx.MoveTo(qq, 6000);
                int frames = 0, peak = 0;
                double low = double.MaxValue, high = double.MinValue;
                while (fx.Animating && frames < 100)
                {
                    fx.Render(6000 + frames * 1000.0 / 165, g);
                    if (fx.IsFlying)
                    {
                        peak = Math.Max(peak, fx.TravelWidth);
                        double center = .5 * (fx.X[0] + fx.X[2]);
                        low = Math.Min(low, center);
                        high = Math.Max(high, center);
                    }
                    frames++;
                }
                Console.WriteLine("self-driven frames=" + frames + " peak width=" + peak +
                                  " travel=" + (high - low).ToString("F1"));
                if (frames < 20 || frames >= 100 || peak < 115 || high - low < 365 || fx.IsFlying ||
                    fx.Animating)
                    throw new Exception("desktop loop stopped before arrival");
                Console.WriteLine("routing: Weixin/QQ synthetic both directions, 5s gap, corrected point, " +
                                  "focus jitter, UIA and HWND changes OK");
                fx.Clear();
                var field = S(108, 80);
                field.Field = 1;
                field.Source = "MSAA";
                fx.MoveTo(field, 0);
                fx.Render(0, g);
                for (int turn = 1; turn <= 16; turn++)
                {
                    int when = turn * 600;
                    field.X = turn % 2 == 1 ? 549 : 108;
                    fx.MoveTo(field, when);
                    fx.Render(when, g);
                    field.Field = 3 - field.Field;
                    fx.MoveTo(field, when + 8);
                    fx.Render(when + 8, g);
                    if (!fx.Animating || !fx.IsFlying)
                        throw new Exception("late UIA reset " + turn);
                    int highWater = 0;
                    for (int f = 2; f < 95 && fx.Animating; f++)
                    {
                        fx.Render(when + f * 6, g);
                        highWater = Math.Max(highWater, fx.TravelWidth);
                    }
                    if (highWater < 110 || fx.Animating)
                        throw new Exception("round trip " + turn);
                }
                Console.WriteLine("16 delayed-identity transfers OK");
                int landingChecks = 0;
                foreach (var dir in new[] { new Point(0, -72), new Point(0, 72), new Point(71, 95),
                                            new Point(-71, 95), new Point(71, -95), new Point(-71, -95),
                                            new Point(95, 3), new Point(-95, -3) })
                {
                    fx.Clear();
                    fx.MoveTo(S(400 - dir.X, 160 - dir.Y), 0);
                    fx.MoveTo(S(400, 160), 80);
                    for (int f = 0; f <= 115 && fx.Animating; f++)
                    {
                        fx.Render(80 + 6 * f, g);
                        double error = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            double x = fx.X[k] - (k < 2 ? 404 : 400),
                                   y = fx.Y[k] - ((k == 1 || k == 2) ? 196 : 160);
                            error = Math.Max(error, Math.Sqrt(x * x + y * y));
                        }
                        if (error < 12 && fx.Moving)
                        {
                            fx.Quad(1, 0, 0);
                            if (fx.LandingError() > error + .00001)
                                throw new Exception("landing outside live corner envelope");
                            landingChecks++;
                        }
                    }
                }
                if (landingChecks < 80)
                    throw new Exception("landing coverage");
                Console.WriteLine("eight approach angles; bounded near-target frames=" + landingChecks);
                foreach (int speed in new[] { 1, 3 })
                {
                    fx.Speed = speed;
                    fx.Clear();
                    fx.MoveTo(S(100, 80), 0);
                    fx.MoveTo(S(110, 80), 100);
                    int end = 0;
                    for (int j = 1; j < 160; j++)
                    {
                        g.Clear(Color.Transparent);
                        fx.Render(100 + (j - 1) * 1000.0 / 165, g);
                        if (j == 17)
                        {
                            double lag = 110 - fx.X[3];
                            Console.WriteLine("speed={0} time={1:F1} ms lag={2:F2}px", speed,
                                              j * 1000.0 / 165, lag);
                            if (speed == 3 && lag < 5)
                                throw new Exception("short movement lag");
                        }
                        if (j == 8)
                        {
                            Color p = bm.GetPixel(109, 96);
                            if (p.R != p.G || p.G != p.B || p.A == 0)
                                throw new Exception("white");
                        }
                        if (!fx.Moving)
                        {
                            end = j;
                            break;
                        }
                    }
                    Console.WriteLine("10px rest threshold reached at {0:F1} ms", end * 1000.0 / 165);
                    if (end == 0)
                        throw new Exception("timeout");
                }
                fx.Clear();
                fx.MoveTo(S(100, 80), 0);
                fx.MoveTo(S(101, 80), 10);
                fx.Render(10, g);
                if (!fx.Moving)
                    throw new Exception("1px movement ignored");
                Console.WriteLine("1px move OK");
                // Reject transient browser origin reports, but honor a sustained Home.
                var guard = new EditorContinuity();
                var bounds = new Rectangle(100, 80, 700, 100);
                for (int k = 0; k < 25; k++)
                {
                    var prevSpot = S(140 + k * 14, 84);
                    if (!guard.WaitForConfirmation(S(102, 84), prevSpot, bounds, k * 70) ||
                        !guard.WaitForConfirmation(S(102, 84), prevSpot, bounds, k * 70 + 12) ||
                        guard.WaitForConfirmation(S(prevSpot.X + 14, 84), prevSpot, bounds, k * 70 + 20))
                        throw new Exception("transient browser start");
                }
                if (!guard.WaitForConfirmation(S(102, 84), S(490, 84), bounds, 2000) ||
                    !guard.WaitForConfirmation(S(102, 84), new Spot(), bounds, 2065) ||
                    guard.WaitForConfirmation(S(504, 84), S(490, 84), bounds, 2070))
                    throw new Exception("Chrome start after provider loss");
                if (!guard.WaitForConfirmation(S(102, 84), S(504, 84), bounds, 2800) ||
                    guard.WaitForConfirmation(S(102, 84), S(504, 84), bounds, 2840) ||
                    guard.WaitForConfirmation(S(102, 120), S(504, 84), bounds, 2850))
                    throw new Exception("Home or wrap");
                if (guard.WaitForConfirmation(S(518, 84), S(504, 84), bounds, 2900) ||
                    !guard.WaitForConfirmation(S(102, 84), S(518, 84), bounds, 2910) ||
                    guard.WaitForConfirmation(S(102, 84), S(518, 84), bounds, 3005))
                    throw new Exception("sustained Home");
                fx.Clear();
                fx.MoveTo(S(100, 80), 0);
                double worst = 0;
                for (int k = 1; k <= 30; k++)
                {
                    double time = k * 1000.0 / 30;
                    fx.MoveTo(S(100 + 14 * k, 80), time);
                    for (int j = 0; j < 4; j++)
                    {
                        fx.Render(time + j * 1000.0 / 120, g);
                        if (k > 4)
                            worst = Math.Max(worst, 100 + 14 * k - fx.X[3]);
                    }
                }
                Console.WriteLine(
                    "transient Chrome origin x25, Home and wrap OK; repeated-key max lag {0:F2} px", worst);
                if (worst > 34)
                    throw new Exception("typing lag");
                foreach (Color background in new[] { Color.White, Color.Black })
                {
                    foreach (int width in new[] { 1, 2, 3, 4, 5 })
                    {
                        fx.SystemWidth = width;
                        var spot = S(100, 80);
                        spot.Light = background == Color.White;
                        fx.Clear();
                        fx.MoveTo(spot, 0);
                        g.Clear(background);
                        g.FillRectangle(Brushes.Black, 100, 80, width, 36);
                        fx.Render(850, g);
                        if (fx.Animating)
                            throw new Exception("idle refresh");
                        for (int x = 100; x < 100 + width; x++)
                            for (int y = 80; y < 116; y++)
                                if (bm.GetPixel(x, y).R != (spot.Light ? 0 : 255))
                                    throw new Exception("core color");
                        int left = bm.GetPixel(99, 96).R, next = bm.GetPixel(98, 96).R;
                        if (left != background.R || next != background.R ||
                            bm.GetPixel(100 + width, 96).R != background.R ||
                            bm.GetPixel(100, 79).R != background.R || bm.GetPixel(100, 116).R != background.R)
                            throw new Exception("rim");
                    }
                }
                fx.SystemWidth = 4;
                g.Clear(Color.Black);
                fx.Clear();
                fx.MoveTo(S(100, 80), 0);
                fx.Render(850, g);
                if (bm.GetPixel(103, 96).R != 255)
                    throw new Exception("core without glow");
                fx.MatchCore = false;
                g.Clear(Color.Transparent);
                fx.Clear();
                fx.MoveTo(S(100, 80), 0);
                fx.Render(850, g);
                if (bm.GetPixel(100, 96).A != 0)
                    throw new Exception("optional native mode");
                fx.MatchCore = true;
                Console.WriteLine("light/dark 1-5px, no rim, no-glow and native mode OK");
                foreach (bool light in new[] { false, true })
                {
                    var start = S(100, 80);
                    var finish = S(400, 80);
                    start.Light = finish.Light = light;
                    fx.Clear();
                    fx.MoveTo(start, 0);
                    fx.MoveTo(finish, 100);
                    g.Clear(Color.Transparent);
                    fx.Render(100, g);
                    g.Clear(Color.Transparent);
                    fx.Render(118, g);
                    var halo = bm.GetPixel(245, 80);
                    var far = bm.GetPixel(245, 75);
                    Console.WriteLine("light={0} near-edge alpha={1}, outside alpha={2}", light, halo.A,
                                      far.A);

                    if (!fx.Parallel() || halo.A != 0 || far.A != 0)
                        throw new Exception("trail edge");
                    var middle = bm.GetPixel(245, 95);
                    if (middle.A != 255 || middle.R != (light ? 0 : 255))
                        throw new Exception("trail color");
                }
                if (!CaretTracker.IsEditorGroup(
                        "ProseMirror ExEditor-qq-msg-editor is-empty ProseMirror-focused") ||
                    CaretTracker.IsEditorGroup("toolbar"))
                    throw new Exception("QQ group");
                using (var fixture = new Bitmap(34, 54)) using (var fg = Graphics.FromImage(fixture))
                {
                    fg.Clear(Color.White);
                    fg.FillRectangle(Brushes.Black, 18, 18, 2, 28);
                    fg.FillRectangle(Brushes.Black, 19, 19, 4, 28);
                    var fit = CaretFit.Locate(fixture, 19, 19, 28);
                    if (fit.X != 18 || fit.Y != 18 || fit.Height != 28)
                        throw new Exception("alignment " + fit);
                    Console.WriteLine("native 2 x 28 at 18,18, 1px offset correction OK");
                }
                foreach (int palette in new[] { 0, 1, 2, 3, 4, 5, 6 })
                {
                    fx.Palette = palette;
                    fx.Clear();
                    fx.MoveTo(S(100, 80), 0);
                    fx.MoveTo(S(400, 80), 100);
                    g.Clear(Color.Transparent);
                    fx.Render(100, g);
                    g.Clear(Color.Transparent);
                    fx.Render(118, g);
                    if (bm.GetPixel(245, 95).ToArgb() != bm.GetPixel(400, 95).ToArgb())
                        throw new Exception("palette " + palette);
                }
                fx.Clear();
                fx.MoveTo(S(70, 40), 0);
                fx.Depart(400);
                Spot app = S(2240, 1380);
                app.Window = (IntPtr)999;
                app.Light = true;
                fx.MoveTo(app, 550);
                var sw = Stopwatch.StartNew();
                fx.Render(550, g);
                if (!fx.Moving || !fx.Parallel())
                    throw new Exception("large switch");
                for (int step = 1; step <= 19; step++)
                    fx.Render(550 + step * 6, g);
                Console.WriteLine("cross-app 2170 x 1340 test, first 20 frames {0:F2} ms",
                                  sw.Elapsed.TotalMilliseconds);
                var prev = S(60, 80);
                prev.Source = "Weixin";
                var again = S(75, 80);
                again.Source = "Weixin line";
                fx.Clear();
                fx.MoveTo(prev, 0);
                fx.Render(0, g);
                fx.Depart(35);
                fx.MoveTo(again, 185);
                fx.Render(185, g);
                if (!fx.Moving)
                    throw new Exception("Weixin transient gap");
                fx.Depart(190);
                fx.MoveTo(prev, 700);
                fx.Render(700, g);
                if (fx.Moving)
                    throw new Exception("Weixin stale position");
                Console.WriteLine("Weixin short gap resume / stale position reset OK");
                fx.Clear();
                fx.SystemWidth = 4;
                var visible = S(170, 96);
                visible.H = 28;
                visible.Source = "Weixin line";
                visible.W = 3;
                visible.NativeWidth = 1;
                fx.MoveTo(visible, 0);
                g.Clear(Color.Transparent);
                fx.Render(0, g);
                if (fx.CoreBounds() != new Rectangle(171, 96, 3, 28) || bm.GetPixel(170, 99).A != 0 ||
                    bm.GetPixel(171, 99).A != 255 || bm.GetPixel(173, 99).A != 255)
                    throw new Exception("native coverage");
                var confirmed = new WeixinTracker.Confirmation();
                if (!confirmed.Fresh(720, 100, false) || confirmed.Fresh(960, 100, false))
                    throw new Exception("blink hold");
                if (confirmed.Fresh(211, 100, true))
                    throw new Exception("stale sample still visible");
                confirmed.Input(140);
                confirmed.Input(170);
                if (!confirmed.Fresh(188, 100, false) || confirmed.Fresh(196, 100, false))
                    throw new Exception("late IME extension");
                confirmed.Seen(166, true);
                if (confirmed.Fresh(210, 166, false))
                    throw new Exception("stale readback");
                confirmed.Seen(220, true);
                if (!confirmed.Fresh(831, 220, false))
                    throw new Exception("blink after commit");
                var expired = visible;
                expired.NativeWidth = -1;
                fx.MoveTo(expired, 146);
                if (fx.Animating || !fx.CoreBounds().IsEmpty)
                    throw new Exception("old extension survived");
                fx.MoveTo(visible, 160);
                g.Clear(Color.Transparent);
                fx.Render(160, g);
                if (bm.GetPixel(173, 99).A == 0 || fx.Moving)
                    throw new Exception("blink restore");
                var committed = visible;
                committed.X += 160;
                fx.MoveTo(committed, 180);
                fx.Render(180, g);
                if (!fx.Animating || fx.CoreBounds().X != 331)
                    throw new Exception("commit target");
                committed.NativeWidth = -1;
                fx.MoveTo(committed, 205);
                if (fx.Animating || !fx.CoreBounds().IsEmpty)
                    throw new Exception("unconfirmed tail retained");
                var resumed = visible;
                resumed.X = 352;
                fx.MoveTo(resumed, 510);
                fx.Render(510, g);
                if (!fx.Moving || fx.CoreBounds().X != 353 || fx.X[2] > 340)
                    throw new Exception("lost IME restart");
                Console.WriteLine(
                    "Weixin hold through blink, drop stale edit in 55ms, preserve next trail OK");
                Console.WriteLine(
                    "Weixin 1 native + 3 solid, freshness, blink, commit and mid-animation removal OK");
                using (var line = new Bitmap(360, 104)) using (var lg = Graphics.FromImage(line))
                {
                    lg.Clear(Color.FromArgb(250, 250, 250));
                    lg.FillRectangle(Brushes.MediumSeaGreen, 52, 18, 3, 28);
                    using (var green = new SolidBrush(Color.FromArgb(7, 195, 96)))
                        lg.FillRectangle(green, 52, 18, 3, 28);
                    if (CaretFit.Find(line, 28, -10, -10) != new Rectangle(52, 18, 3, 28))
                        throw new Exception("light green Weixin caret");
                    lg.FillRectangle(Brushes.Black, 44, 45, 12, 1);
                    using (var green = new SolidBrush(Color.FromArgb(7, 195, 96)))
                        lg.FillRectangle(green, 52, 18, 1, 28);
                    if (WeixinLocator.GreenLine(line, 28, -10, -10).X != 52)
                        throw new Exception("IME underline touching caret");
                    if (!WeixinLocator.GreenLine(line, 28, 52, 18).IsEmpty)
                        throw new Exception("repeated green position");
                    lg.Clear(Color.White);
                    using (var green = new SolidBrush(Color.FromArgb(7, 195, 96)))
                    {
                        lg.FillRectangle(green, 48, 31, 1, 2);
                        lg.FillRectangle(green, 102, 18, 1, 28);
                    }
                    if (WeixinLocator.GreenLine(line, 28, 48, 18) != new Rectangle(102, 18, 1, 28))
                        throw new Exception("thin native preedit");
                    lg.Clear(Color.White);
                    lg.FillRectangle(Brushes.Black, 62, 18, 4, 28);
                    lg.FillRectangle(Brushes.Black, 152, 18, 3, 28);
                    lg.FillRectangle(Brushes.Black, 22, 24, 17, 16);
                    if (!WeixinLocator.GreenLine(line, 28, 152, 18).IsEmpty)
                        throw new Exception("glyph or overlay created false target");
                    using (var green = new SolidBrush(Color.FromArgb(7, 195, 96)))
                    {
                        lg.FillRectangle(green, 210, 18, 3, 28);
                        if (WeixinLocator.GreenLine(line, 28, 152, 18).X != 210)
                            throw new Exception("native run not preferred");
                        lg.Clear(Color.Black);
                        lg.FillRectangle(green, 98, 48, 3, 28);
                        if (WeixinLocator.GreenLine(line, 28, 210, 18).X != 98)
                            throw new Exception("backspace and wrap");
                    }
                    Console.WriteLine("Weixin green-only targeting, no glyph or overlay jumps OK");
                    lg.Clear(Color.White);
                    lg.FillRectangle(Brushes.Black, 52, 18, 3, 28);
                    if (CaretFit.Find(line, 28, -10, -10) != new Rectangle(52, 18, 3, 28))
                        throw new Exception("wx 28");
                    if (!CaretFit.Find(line, 28, 52, 18).IsEmpty)
                        throw new Exception("wx skip");
                    lg.Clear(Color.Black);
                    lg.FillRectangle(Brushes.White, 81, 20, 3, 28);
                    if (CaretFit.Find(line, 28, -10, -10) != new Rectangle(81, 20, 3, 28))
                        throw new Exception("wx dark");
                    lg.Clear(Color.White);
                    lg.FillRectangle(Brushes.Black, 50, 23, 10, 18);
                    lg.FillRectangle(Brushes.Black, 60, 18, 3, 28);
                    if (CaretFit.Find(line, 28, -10, -10) != new Rectangle(60, 18, 3, 28))
                        throw new Exception("wx touching");
                    for (int i = 0; i < 100; i++)
                    {
                        lg.Clear(Color.White);
                        int x = 60 + (i % 23) * 8;
                        int y = 18 + (i % 2) * 38;
                        lg.FillRectangle(Brushes.Black, x, y, 3, 28);
                        if (CaretFit.Find(line, 28, x - 8, y) != new Rectangle(x, y, 3, 28))
                            throw new Exception("wx sequence");
                    }
                    Console.WriteLine("Weixin synthetic light/dark/skip/touching + 100 positions OK");
                }
                if (!BackgroundTone.Light(230, false, false) || BackgroundTone.Light(45, false, true))
                    throw new Exception("tone");
            }
        }
    }
}
