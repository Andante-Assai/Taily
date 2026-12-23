// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Threading;
using System.IO;

internal static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string klass, string caption);
    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr h, int msg, IntPtr wp, IntPtr lp);
    static readonly Stopwatch clock = Stopwatch.StartNew();
    static Ribbon fx;
    static NotifyIcon icon;
    static CaretTracker tracker;
    static ToolStripMenuItem pause, trail, rate, palette, blur, width, matchCore, cross, wxMode, accel,
        steady;
    static bool wxEnabled = true, accelEnabled = true;
    static readonly string config =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Taily",
                     "preferences.txt");
    static Control dispatch;
    static bool paused, quitting;
    static double Now
    {
        get {
            return clock.Elapsed.TotalMilliseconds;
        }
    }
    // The UI never waits for the compositor. Wake it just for the next frame.
    [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW",
               CharSet = CharSet.Unicode)] static extern IntPtr CreateFrameTimer(IntPtr attr, string name,
                                                                                 uint flags, uint access);
    [DllImport("kernel32.dll", EntryPoint = "SetWaitableTimer")]
    static extern bool ArmFrame(IntPtr h, ref long due, int period, IntPtr cb, IntPtr state, bool resume);
    [DllImport("kernel32.dll", EntryPoint = "WaitForSingleObject")]
    static extern uint WaitFrame(IntPtr h, uint ms);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
    [StructLayout(LayoutKind.Sequential, Pack = 1, Size = 292)]
    struct Timing
    {
        public uint size, numerator, denominator;
    }
    [DllImport("dwmapi.dll")]
    static extern int DwmGetCompositionTimingInfo(IntPtr h, ref Timing info);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfo
    {
        public int size;
        public Win.Rect screen, work;
        public int flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string name;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetMonitorInfo(IntPtr h, ref MonitorInfo info);
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    struct DisplayMode
    {
        [FieldOffset(68)]
        public ushort size;
        [FieldOffset(184)]
        public int frequency;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplaySettings(string name, int index, ref DisplayMode mode);
    static IntPtr frameHandle, clockMonitor;
    static double frameMs = 1000.0 / 120, nextCheck, deadline, lastPaint;
    static volatile bool closing;
    static bool armed;
    static Thread pacer;
    static readonly AutoResetEvent schedule = new AutoResetEvent(false);
    static void StartFrames()
    {
        frameHandle = fx.Handle;
        fx.FrameRequested = Pulse;
        pacer = new Thread(Pace) { IsBackground = true, Name = "Taily frame timer" };
        pacer.Start();
    }
    static void StopFrames()
    {
        closing = true;
        schedule.Set();
        pacer.Join(180);
    }
    static void Pace()
    {
        IntPtr timer = CreateFrameTimer(IntPtr.Zero, null, 2, 0x100002);
        try
        {
            while (true)
            {
                schedule.WaitOne();
                if (closing)
                    return;
                double remain = deadline - Now;
                if (remain > .05)
                {
                    long due = -(long)(remain * 10000);
                    if (timer != IntPtr.Zero && ArmFrame(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
                        WaitFrame(timer, 40);
                    else
                        Thread.Sleep(Math.Max(1, (int)Math.Round(remain)));
                }
                if (closing)
                    return;
                if (!PostMessage(frameHandle, 0x8043, IntPtr.Zero, IntPtr.Zero))
                {
                    try
                    {
                        dispatch.BeginInvoke((Action)Pulse);
                    }
                    catch (InvalidOperationException)
                    {
                        return;
                    }
                }
            }
        }
        finally
        {
            if (timer != IntPtr.Zero)
                CloseHandle(timer);
        }
    }
    static void Pulse()
    {
        armed = false;
        if (closing || paused || quitting || !fx.Animating)
            return;
        double now = Now;
        if (now - lastPaint < frameMs * .12)
        {
            ScheduleFrame(now);
            return;
        }
        // Smooth small wake-up jitter without delaying the insertion point.
        double skew = now - deadline;
        PaintAt(Math.Abs(skew) < frameMs * .35 ? deadline + .2 * skew : now);
    }
    static void ScheduleFrame(double start)
    {
        if (armed || closing || !fx.Animating)
            return;
        var position = fx.Target;
        if (start >= nextCheck || clockMonitor == IntPtr.Zero)
        {
            var h = ComposedTrail.MonitorFromPoint(new Point(position.X, position.Y), 2);
            clockMonitor = h;
            var info = new Timing { size = 292 };
            double hz = 120;
            if (DwmGetCompositionTimingInfo(IntPtr.Zero, ref info) == 0 && info.denominator > 0 &&
                info.numerator > 0)
                hz = (double)info.numerator / info.denominator;
            var monitor = new MonitorInfo { size = Marshal.SizeOf(typeof(MonitorInfo)) };
            var mode = new DisplayMode { size = 220 };
            if (GetMonitorInfo(h, ref monitor) && EnumDisplaySettings(monitor.name, -1, ref mode) &&
                mode.frequency > 1)
            {
                double physical = mode.frequency;
                if (Math.Abs(physical - hz) > 1)
                    hz = physical;
            }
            frameMs = 1000 / Math.Min(240, Math.Max(48, hz));
            nextCheck = start + 3500;
        }
        if (deadline <= 0 || start - deadline > frameMs)
            deadline = start;
        deadline += frameMs;
        if (deadline < Now)
            deadline = Now + .2;
        armed = true;
        schedule.Set();
    }
    static void PaintAt(double start)
    {
        lastPaint = start;
        fx.Render(start, null);
        if (fx.Animating)
            ScheduleFrame(start);
    }
    static readonly object gate = new object();
    static bool posted;
    static Spot pending;
    static void Deliver()
    {
        Spot s;
        lock (gate)
        {
            s = pending;
            posted = false;
        }
        if (paused || quitting)
            return;
        if (s.Valid)
        {
            if (Win.GetForegroundWindow() != s.Window)
            {
                tracker.Resync();
                return;
            }
            if (ComposedTrail.MonitorFromPoint(new Point(s.X, s.Y), 2) != clockMonitor)
                nextCheck = 0;
        }
        if (!fx.Animating && !armed)
            deadline = 0;
        fx.MoveTo(s, Now);
        if (fx.Animating)
            PaintAt(Now);
    }
    static void Publish(Spot s)
    {
        if (quitting || closing)
            return;
        lock (gate)
        {
            pending = s;
            if (posted)
                return;
            posted = true;
        }
        try
        {
            dispatch.BeginInvoke((Action)Deliver);
        }
        catch (InvalidOperationException)
        {
        }
    }

    static void Load()
    {
        try
        {
            string[] a = File.ReadAllText(config).Trim().Split(' ');
            if (a.Length != 8)
                return;
            fx.Palette = Math.Max(0, Math.Min(Ribbon.Adaptive, int.Parse(a[0])));
            fx.Speed = Math.Max(0, Math.Min(3, int.Parse(a[1])));
            fx.Trail = a[2] == "1";
            fx.Blur = a[3] == "1";
            fx.MatchCore = a[4] == "1";
            fx.SwitchTrail = a[5] == "1";
            wxEnabled = a[6] == "1";
            accelEnabled = a[7] == "1";
        }
        catch
        {
        }
    }
    static void Changed()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(config));
            File.WriteAllText(config,
                              string.Format("{0} {1} {2} {3} {4} {5} {6} {7}", fx.Palette, fx.Speed,
                                            fx.Trail ? 1 : 0, fx.Blur ? 1 : 0, fx.MatchCore ? 1 : 0,
                                            fx.SwitchTrail ? 1 : 0, wxEnabled ? 1 : 0, accelEnabled ? 1 : 0));
        }
        catch
        {
            icon.ShowBalloonTip(2400, "Taily", "设置已应用，本次未能保存。", ToolTipIcon.Info);
        }
        fx.Clear();
        tracker.SampleBackground = fx.Palette == Ribbon.Adaptive;
        tracker.WxFallback = wxEnabled;
        tracker.Pause(paused);
        Sync();
    }
    static ToolStripMenuItem Pick(string name, string[] choices, Action<int> select)
    {
        var m = new ToolStripMenuItem(name);
        for (int i = 0; i < choices.Length; i++)
        {
            int n = i;
            m.DropDownItems.Add(choices[i], null, delegate {
                select(n);
                Changed();
            });
        }
        return m;
    }
    static void Select(ToolStripMenuItem m, int n)
    {
        for (int i = 0; i < m.DropDownItems.Count; i++)
            ((ToolStripMenuItem)m.DropDownItems[i]).Checked = i == n;
    }
    static void Sync()
    {
        accel.Checked = fx.Accelerated;
        accel.ToolTipText = fx.Accelerated ? fx.Adapter : "";
        accel.Text = fx.Accelerated ? "GPU 加速（抗锯齿）"
                     : accelEnabled ? "GPU 加速（已回退，点击重试）"
                                    : "GPU 加速";
        pause.Text = paused ? "恢复效果" : "暂停效果";
        icon.Text = paused ? "Taily · 已暂停" : "Taily · 文字光标";
        steady.Checked = BlinkPreference.IsSteady;
        steady.Text = steady.Checked ? "系统光标常亮（点击恢复闪烁）" : "系统光标常亮（微信推荐）";
        Select(palette, fx.Palette);
        Select(rate, fx.Speed);
        trail.Checked = fx.Trail;
        blur.Checked = fx.Blur;
        matchCore.Checked = fx.MatchCore;
        wxMode.Checked = wxEnabled;
        cross.Checked = fx.SwitchTrail;
        cross.Enabled = fx.Trail;
        blur.Enabled = rate.Enabled = fx.Trail;
    }
    static void ShowMenu()
    {
        if (icon != null)
            icon.ContextMenuStrip.Show(Cursor.Position);
    }
    static void ChangeBlink()
    {
        try
        {
            BlinkPreference.SetSteady(!BlinkPreference.IsSteady);
        }
        catch (Exception e)
        {
            MessageBox.Show(e.Message, "Taily", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        Sync();
    }
    static void Tray()
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
        menu.Items.Add(new ToolStripMenuItem("Taily") { Enabled = false });
        pause = new ToolStripMenuItem("暂停效果", null, delegate {
            paused = !paused;
            tracker.Pause(paused);
            fx.Clear();
            Sync();
        });
        menu.Items.Add(pause);
        menu.Items.Add(new ToolStripSeparator());
        palette =
            Pick("配色",
                 new[] { "樱粉", "兰紫", "薄荷绿", "琥珀橙", "冰蓝", "固定白色", "自动黑白（跟随输入区）" },
                 n => fx.Palette = n);
        rate = Pick("拖尾速度", new[] { "轻快", "Kitty 默认", "舒缓", "单字增强" }, n => fx.Speed = n);
        width =
            Pick("Windows 文字光标宽度",
                 new[] { "1 像素（系统默认）", "2 像素", "3 像素", "4 像素", "5 像素" }, delegate(int n) {
                     if (!Win.SetWidth(n + 1))
                         icon.ShowBalloonTip(2400, "Taily", "系统光标宽度未能更新。", ToolTipIcon.Warning);
                     fx.SystemWidth = Win.CaretWidth();
                 });
        matchCore = new ToolStripMenuItem("光标与拖尾同色（常亮）", null, delegate {
            fx.MatchCore = !fx.MatchCore;
            Changed();
        });
        steady = new ToolStripMenuItem("系统光标常亮", null, delegate { ChangeBlink(); });
        steady.ToolTipText = "影响当前用户的 Windows 文字光标，退出后仍有效。切换输入框后生效。";
        width.DropDownOpening += delegate
        {
            Select(width, Win.CaretWidth() - 1);
        };
        trail = new ToolStripMenuItem("四角拖尾", null, delegate {
            fx.Trail = !fx.Trail;
            Changed();
        });
        wxMode = new ToolStripMenuItem("微信备用定位（局部像素）", null, delegate {
            wxEnabled = !wxEnabled;
            Changed();
        });
        cross = new ToolStripMenuItem("跨应用拖尾", null, delegate {
            fx.SwitchTrail = !fx.SwitchTrail;
            Changed();
        });
        blur = new ToolStripMenuItem("运动模糊", null, delegate {
            fx.Blur = !fx.Blur;
            Changed();
        });
        accel = new ToolStripMenuItem("GPU 加速", null, delegate {
            accelEnabled = !fx.Accelerated;
            fx.Clear();
            fx.SetAcceleration(accelEnabled);
            Changed();
        });
        menu.Opening += delegate
        {
            Sync();
        };
        menu.Items.AddRange(new ToolStripItem[] { palette, matchCore, width, steady, wxMode,
                                                  new ToolStripSeparator(), trail, cross, rate, blur, accel,
                                                  new ToolStripSeparator() });
        menu.Items.Add("恢复默认动画", null, delegate {
            fx.Palette = Ribbon.Adaptive;
            fx.Speed = 3;
            fx.Blur = fx.Trail = fx.MatchCore = fx.SwitchTrail = true;
            Changed();
        });
        menu.Items.Add("退出 Taily", null, delegate { Quit(); });
        icon = new NotifyIcon { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath),
                                ContextMenuStrip = menu, Visible = true };
        icon.MouseClick += delegate(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
                ShowMenu();
        };
        Sync();
    }
    static void Quit()
    {
        quitting = true;
        Application.ExitThread();
    }
    [STAThread]
    static void Main(string[] args)
    {
        Win.SetProcessDpiAwarenessContext((IntPtr)(-4));
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string arg = args.Length > 0 ? args[0] : "";
        bool first;
        using (var m = new Mutex(true, @"Local\Taily.Instance", out first))
        {
            if (!first || arg == "--exit")
            {
                var h = FindWindow(null, "Taily.Overlay");
                if (h != IntPtr.Zero)
                    PostMessage(h, arg == "--exit" ? 0x8041 : 0x8042, IntPtr.Zero, IntPtr.Zero);
                return;
            }
            using (dispatch = new Control()) using (fx = new Ribbon())
            {
                IntPtr handle = dispatch.Handle;
                fx.ExitRequested = Quit;
                fx.MenuRequested = ShowMenu;
                Load();
                fx.SetAcceleration(accelEnabled);
                Tray();
                StartFrames();
                using (tracker = new CaretTracker(Publish)) using (
                    var monitor = new System.Windows.Forms.Timer { Interval = 150 })
                {
                    tracker.SampleBackground = fx.Palette == Ribbon.Adaptive;
                    tracker.WxFallback = wxEnabled;
                    int checkWidth = 0;
                    monitor.Tick += delegate
                    {
                        if (++checkWidth >= 7)
                        {
                            checkWidth = 0;
                            fx.RefreshDevice(accelEnabled);
                            int current = Win.CaretWidth();
                            if (current != fx.SystemWidth)
                            {
                                fx.SystemWidth = current;
                                fx.Clear();
                                tracker.Resync();
                            }
                        }
                        var s = fx.Target;
                        if (s.Valid && (Win.GetForegroundWindow() != s.Window ||
                                        unchecked(Environment.TickCount - tracker.LastPoll) > 1300))
                        {
                            fx.Depart(Now);
                            tracker.Resync();
                        }
                        else if (!paused && fx.Animating && Now - lastPaint > 75)
                        {
                            armed = false;
                            deadline = 0;
                            PaintAt(Now);
                        }
                    };
                    monitor.Start();
                    try
                    {
                        Application.Run();
                    }
                    finally
                    {
                        quitting = true;
                        StopFrames();
                        icon.Visible = false;
                        icon.Dispose();
                    }
                }
            }
        }
    }
}
