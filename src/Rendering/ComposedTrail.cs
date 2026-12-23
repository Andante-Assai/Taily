// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Minimal bindings for the Windows SDK IDCompositionDevice, Target, Visual,
// Surface and ID3D11DeviceContext. All COM calls and releases run on the UI thread.
internal sealed class ComposedTrail : NativeWindow, IDisposable
{
    [DllImport("dxgi.dll")]
    static extern int CreateDXGIFactory1(ref Guid id, out IntPtr factory);
    [DllImport("user32.dll")]
    internal static extern IntPtr MonitorFromPoint(Point p, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int Item(IntPtr self, uint index, out IntPtr ptr);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int Desc(IntPtr self, IntPtr info);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct OutputDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        public int L, T, R, B, Attached, Rotation;
        public IntPtr Monitor;
    }
    public string AdapterName { get; private set; }
    public IntPtr Monitor { get; private set; }
    // The adapter with an output on the target monitor avoids a cross-GPU
    // surface copy on hybrid laptops.
    static IntPtr FindAdapter(IntPtr monitor, out string name)
    {
        name = "D3D11";
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        IntPtr factory;
        Check(CreateDXGIFactory1(ref iid, out factory));
        IntPtr info = Marshal.AllocHGlobal(512);
        try
        {
            var enumerate = Fn<Item>(factory, 12);
            for (uint index = 0; index < 32; index++)
            {
                IntPtr adapter;
                if (enumerate(factory, index, out adapter) < 0)
                    break;
                try
                {
                    Check(Fn<Desc>(adapter, 8)(adapter, info));
                    string description = Marshal.PtrToStringUni(info, 128).TrimEnd('\0');
                    if (description.IndexOf("Basic Render", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;
                    bool match = false;
                    {
                        var outputs = Fn<Item>(adapter, 7);
                        for (uint i = 0; i < 32; i++)
                        {
                            IntPtr output;
                            if (outputs(adapter, i, out output) < 0)
                                break;
                            try
                            {
                                if (Fn<Desc>(output, 7)(output, info) >= 0)
                                {
                                    var desc = (OutputDesc)Marshal.PtrToStructure(info, typeof(OutputDesc));
                                    if (desc.Attached != 0 && desc.Monitor == monitor)
                                    {
                                        match = true;
                                        break;
                                    }
                                }
                            }
                            finally
                            {
                                Release(ref output);
                            }
                        }
                    }
                    if (match)
                    {
                        name = description;
                        Marshal.AddRef(adapter);
                        return adapter;
                    }
                }
                finally
                {
                    Release(ref adapter);
                }
            }
            return IntPtr.Zero;
        }
        finally
        {
            Marshal.FreeHGlobal(info);
            Release(ref factory);
        }
    }
    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(IntPtr adapter, int type, IntPtr module, uint flags, IntPtr levels,
                                        uint count, uint version, out IntPtr device, out int level,
                                        out IntPtr context);
    [DllImport("dcomp.dll")]
    static extern int DCompositionCreateDevice(IntPtr dxgi, ref Guid iid, out IntPtr device);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
    [DllImport("user32.dll")]
    static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte opacity, uint flags);
    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr h, int mode);
    [StructLayout(LayoutKind.Sequential)]
    struct Matrix
    {
        internal float xx, xy, yx, yy, x, y;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Box
    {
        internal int x, y, z, r, b, d;
    }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int Op(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int CreateTarget(IntPtr self, IntPtr hwnd, int topmost, out IntPtr target);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int CreateObj(IntPtr self, out IntPtr result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int SetMode(IntPtr self, int mode);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int SetObj(IntPtr self, IntPtr arg);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int AddChild(IntPtr self, IntPtr child, int above, IntPtr relative);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int SetMatrix(IntPtr self, ref Matrix matrix);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int Surface(IntPtr self, int w, int h, int fmt, int mode, out IntPtr surface);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int Begin(IntPtr self, IntPtr rect, ref Guid id, out IntPtr texture, out Point offset);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate void Upload(IntPtr self, IntPtr res, uint index, ref Box box, IntPtr data, uint pitch,
                         uint depth);
    static T Fn<T>(IntPtr p, int slot)
        where T : class
    {
        IntPtr fp = Marshal.ReadIntPtr(Marshal.ReadIntPtr(p), slot * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer(fp, typeof(T)) as T;
    }
    static void Check(int hr)
    {
        if (hr < 0)
            Marshal.ThrowExceptionForHR(hr);
    }
    static void Release(ref IntPtr p)
    {
        if (p != IntPtr.Zero)
        {
            Marshal.Release(p);
            p = IntPtr.Zero;
        }
    }
    static IntPtr Query(IntPtr p, string iid)
    {
        Guid id = new Guid(iid);
        IntPtr result;
        Check(Marshal.QueryInterface(p, ref id, out result));
        return result;
    }
    IntPtr dev, context, comp, target, root, visual, bar;
    readonly IntPtr[] surfaces = new IntPtr[3];
    IntPtr lastTrail, lastBar;
    IntPtr capA, capB, lastCap;
    Rectangle capBox;
    public bool GuardedColumn;
    SetObj content;
    Matrix barMatrix;
    Op commit;
    SetMatrix matrix;
    const int N = 8;
    public const int PatchSize = 128;
    IntPtr patch;
    Begin beginSurface;
    Op endSurface;
    Upload updatePixels;
    readonly uint[] pixels = new uint[N * N];
    int accent;
    public bool Showing;
    Rectangle area;
    public void Init(IntPtr monitor = default(IntPtr))
    {
        CreateHandle(new CreateParams { Caption = "Taily.Composed", Style = unchecked((int)0x80000000),
                                        ExStyle = 0x082800A8, Width = 1, Height = 1 });
        if (!SetLayeredWindowAttributes(Handle, 0, 255, 2))
            throw new InvalidOperationException("Layered attributes");
        Monitor = monitor == IntPtr.Zero ? MonitorFromPoint(Point.Empty, 1) : monitor;
        string name;
        IntPtr adapter = FindAdapter(Monitor, out name);
        int level;
        try
        {
            Check(D3D11CreateDevice(adapter, adapter == IntPtr.Zero ? 1 : 0, IntPtr.Zero, 32, IntPtr.Zero, 0,
                                    7, out dev, out level, out context));
        }
        finally
        {
            Release(ref adapter);
        }
        AdapterName = name;
        IntPtr dxgi = Query(dev, "54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        try
        {
            var id = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3");
            Check(DCompositionCreateDevice(dxgi, ref id, out comp));
        }
        finally
        {
            Release(ref dxgi);
        }
        Check(Fn<CreateTarget>(comp, 6)(comp, Handle, 1, out target));
        var make = Fn<CreateObj>(comp, 7);
        Check(make(comp, out root));
        Check(make(comp, out visual));
        Check(make(comp, out bar));
        var add = Fn<AddChild>(root, 16);
        Check(add(root, visual, 0, IntPtr.Zero));
        Check(add(root, bar, 1, visual));
        Check(make(comp, out capA));
        Check(make(comp, out capB));
        Check(add(root, capA, 1, bar));
        Check(add(root, capB, 1, capA));
        var allocate = Fn<Surface>(comp, 8);
        for (int i = 0; i < 3; i++)
            Check(allocate(comp, N, N, 87, 1, out surfaces[i]));
        Check(allocate(comp, PatchSize, PatchSize, 87, 1, out patch));
        beginSurface = Fn<Begin>(patch, 3);
        endSurface = Fn<Op>(patch, 4);
        updatePixels = Fn<Upload>(context, 48);
        commit = Fn<Op>(comp, 3);
        matrix = Fn<SetMatrix>(visual, 8);
        content = Fn<SetObj>(visual, 15);
        // Linear filtering and soft geometry edges apply only to the sloped quad.
        Check(Fn<SetMode>(visual, 11)(visual, 1));
        Check(Fn<SetMode>(visual, 12)(visual, 0));
        Check(Fn<SetMode>(bar, 12)(bar, 1));
        Check(Fn<SetMode>(capA, 12)(capA, 1));
        Check(Fn<SetMode>(capB, 12)(capB, 1));
        Check(Fn<SetObj>(target, 3)(target, root));
        Fill(surfaces[0], Color.White);
        Fill(surfaces[1], Color.Black);
        Check(commit(comp));
    }
    IntPtr Tile(Color color)
    {
        int value = color.ToArgb();
        if (value == -1)
            return surfaces[0];
        if (value == unchecked((int)0xff000000))
            return surfaces[1];
        if (value != accent)
        {
            Fill(surfaces[2], color);
            accent = value;
        }
        return surfaces[2];
    }
    unsafe void Fill(IntPtr surface, Color color)
    {
        int next = color.ToArgb();
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = unchecked((uint)next);
        IntPtr update, tex = IntPtr.Zero;
        var id = new Guid("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");
        Point pt;
        Check(Fn<Begin>(surface, 3)(surface, IntPtr.Zero, ref id, out update, out pt));
        try
        {
            tex = Query(update, "6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            var b = new Box { x = pt.X, y = pt.Y, r = pt.X + N, b = pt.Y + N, d = 1 };
            fixed(uint *p = pixels) Fn<Upload>(context, 48)(context, tex, 0, ref b, (IntPtr)p, N * 4, 0);
        }
        finally
        {
            Release(ref tex);
            Release(ref update);
            Check(Fn<Op>(surface, 4)(surface));
        }
    }
    void SubmitPatch(IntPtr data, int pitch)
    {
        IntPtr update, tex = IntPtr.Zero;
        var id = new Guid("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");
        Point pt;
        Check(beginSurface(patch, IntPtr.Zero, ref id, out update, out pt));
        try
        {
            tex = Query(update, "6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            var b = new Box { x = pt.X, y = pt.Y, r = pt.X + PatchSize, b = pt.Y + PatchSize, d = 1 };
            updatePixels(context, tex, 0, ref b, data, (uint)pitch, 0);
        }
        finally
        {
            Release(ref tex);
            Release(ref update);
            Check(endSurface(patch));
        }
    }
    public void Draw(Rectangle rect, double[] sx, double[] sy, Color color,
                     Rectangle core = default(Rectangle), Color coreColor = default(Color),
                     IntPtr patchData = default(IntPtr), int pitch = 0, Point origin = default(Point))
    {
        var tail = patchData != IntPtr.Zero ? patch : (sx == null ? IntPtr.Zero : Tile(color));
        if (tail != lastTrail)
        {
            Check(content(visual, tail));
            lastTrail = tail;
        }
        if (patchData != IntPtr.Zero)
        {
            SubmitPatch(patchData, pitch);
            var m = new Matrix { xx = 1, yy = 1, x = origin.X - rect.Left, y = origin.Y - rect.Top };
            Check(matrix(visual, ref m));
        }
        else if (tail != IntPtr.Zero)
        {
            var m = new Matrix { xx = (float)((sx[0] - sx[3]) / N), xy = (float)((sy[0] - sy[3]) / N),
                                 yx = (float)((sx[2] - sx[3]) / N), yy = (float)((sy[2] - sy[3]) / N),
                                 x = (float)(sx[3] - rect.Left),    y = (float)(sy[3] - rect.Top) };
            Check(matrix(visual, ref m));
        }
        var tip = core.IsEmpty ? IntPtr.Zero : Tile(coreColor);
        // Keep only the two centre pixels of the Weixin reference column
        // unobscured, so native blinking can't toggle the whole visible edge.
        var cap = GuardedColumn && core.Height >= 10 ? tip : IntPtr.Zero;
        if (cap != lastCap)
        {
            Check(content(capA, cap));
            Check(content(capB, cap));
            lastCap = cap;
        }
        if (cap != IntPtr.Zero)
        {
            var bounds = new Rectangle(core.X - 1 - rect.X, core.Y - rect.Y, 1, core.Height);
            if (bounds != capBox)
            {
                int half = bounds.Height / 2;
                var a = new Matrix { xx = 1f / N, yy = (float)(half - 1) / N, x = bounds.X, y = bounds.Y };
                var b = new Matrix { xx = 1f / N, yy = (float)(bounds.Height - half - 1) / N, x = bounds.X,
                                     y = bounds.Y + half + 1 };
                Check(matrix(capA, ref a));
                Check(matrix(capB, ref b));
                capBox = bounds;
            }
        }
        if (tip != lastBar)
        {
            Check(content(bar, tip));
            lastBar = tip;
        }
        if (tip != IntPtr.Zero)
        {
            var m = new Matrix { xx = (float)core.Width / N, yy = (float)core.Height / N,
                                 x = core.Left - rect.Left, y = core.Top - rect.Top };
            if (m.xx != barMatrix.xx || m.yy != barMatrix.yy || m.x != barMatrix.x || m.y != barMatrix.y)
            {
                Check(matrix(bar, ref m));
                barMatrix = m;
            }
        }
        Check(commit(comp));
        if (!Showing || area != rect)
        {
            if (!SetWindowPos(Handle, (IntPtr)(-1), rect.X, rect.Y, rect.Width, rect.Height, 0x0050))
                throw new InvalidOperationException("Position");
            area = rect;
            Showing = true;
        }
    }
    public void Hide()
    {
        if (Showing)
            ShowWindow(Handle, 0);
        Showing = false;
    }
    public void Dispose()
    {
        Hide();
        for (int i = 0; i < surfaces.Length; i++)
            Release(ref surfaces[i]);
        Release(ref patch);
        Release(ref capB);
        Release(ref capA);
        Release(ref bar);
        Release(ref visual);
        Release(ref root);
        Release(ref target);
        Release(ref comp);
        Release(ref context);
        Release(ref dev);
        if (Handle != IntPtr.Zero)
            DestroyHandle();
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
