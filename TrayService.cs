using System.Runtime.InteropServices;

namespace ProdKeeper;

internal sealed class TrayService : IDisposable
{
    private const uint WM_APP = 0x8000;
    private const uint WM_TRAY = WM_APP + 1;
    private const uint WM_COMMAND = 0x0111;
    private const uint WM_NULL = 0;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_CONTEXTMENU = 0x007B;
    private const uint NIN_BALLOONUSERCLICK = 0x0405;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10;
    private const uint NIIF_INFO = 0x1, NIIF_WARNING = 0x2;
    private const uint MF_STRING = 0x0, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2, TPM_RETURNCMD = 0x100;
    private const uint SW_RESTORE = 9;
    private const uint IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10;
    private const int SM_CXSMICON = 49;

    private readonly Action open, lockApp, quit;
    private readonly WndProcDelegate procedure;
    private readonly IntPtr instance;
    private readonly IntPtr window;
    private readonly uint taskbarCreated;
    private readonly IntPtr[] icons = [];
    private string tip = "ProdKeeper";
    private int level;
    private bool disposed;

    public TrayService(Action open, Action lockApp, Action quit)
    {
        this.open = open;
        this.lockApp = lockApp;
        this.quit = quit;
        instance = GetModuleHandleW(null);
        procedure = WndProc;
        var windowClass = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(procedure),
            hInstance = instance,
            lpszClassName = "ProdKeeperTrayWindow"
        };
        RegisterClassExW(ref windowClass);
        window = CreateWindowExW(0, windowClass.lpszClassName, "ProdKeeperTray", 0, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (window == IntPtr.Zero)
            throw new InvalidOperationException("The tray window could not be created.");
        try
        {
            taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            icons =
            [
                CreateStatusIcon(0x3E, 0xCF, 0x8E),
                CreateStatusIcon(0xE8, 0xA2, 0x3A),
                CreateStatusIcon(0xF0, 0x52, 0x5F)
            ];
            if (icons.Any(icon => icon == IntPtr.Zero))
                throw new InvalidOperationException("The tray icons could not be created.");
            AddIcon();
        }
        catch
        {
            DestroyWindow(window);
            UnregisterClassW("ProdKeeperTrayWindow", instance);
            foreach (var icon in icons)
                if (icon != IntPtr.Zero)
                    DestroyIcon(icon);
            throw;
        }
    }

    internal static void Activate(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
            return;
        ShowWindow(handle, SW_RESTORE);
        SetForegroundWindow(handle);
    }

    public void SetStatus(int bad, int warn)
    {
        if (disposed || window == IntPtr.Zero)
            return;
        level = bad > 0 ? 2 : warn > 0 ? 1 : 0;
        tip = Truncate(bad > 0 || warn > 0 ? $"ProdKeeper — {bad} critical, {warn} warnings" : "ProdKeeper — all healthy", 127);
        var data = CreateData(NIF_ICON | NIF_TIP);
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    public void Notify(string title, string body, bool critical)
    {
        if (disposed || window == IntPtr.Zero)
            return;
        var data = CreateData(NIF_INFO);
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(body.Replace("\r", "").Replace("\n", " · "), 255);
        data.dwInfoFlags = critical ? NIIF_WARNING : NIIF_INFO;
        data.uVersion = 10000;
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        if (window != IntPtr.Zero)
        {
            var data = CreateData(0);
            Shell_NotifyIconW(NIM_DELETE, ref data);
            DestroyWindow(window);
            UnregisterClassW("ProdKeeperTrayWindow", instance);
        }
        foreach (var icon in icons)
            if (icon != IntPtr.Zero)
                DestroyIcon(icon);
    }

    private void AddIcon()
    {
        var data = CreateData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        data.uCallbackMessage = WM_TRAY;
        Shell_NotifyIconW(NIM_ADD, ref data);
    }

    private NOTIFYICONDATAW CreateData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = window,
        uID = 1,
        uFlags = flags,
        hIcon = icons[level],
        szTip = tip,
        szInfo = "",
        szInfoTitle = "",
        guidItem = Guid.Empty
    };

    private IntPtr WndProc(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (message == WM_TRAY)
            {
                var evt = (uint)(lParam.ToInt64() & 0xFFFF);
                if (evt == WM_LBUTTONUP || evt == WM_LBUTTONDBLCLK || evt == NIN_BALLOONUSERCLICK)
                    open();
                else if (evt == WM_RBUTTONUP || evt == WM_CONTEXTMENU)
                    ShowMenu();
                return IntPtr.Zero;
            }
            if (message == WM_COMMAND)
            {
                switch ((int)(wParam.ToInt64() & 0xFFFF))
                {
                    case 1: open(); break;
                    case 2: lockApp(); break;
                    case 3: quit(); break;
                }
                return IntPtr.Zero;
            }
            if (taskbarCreated != 0 && message == taskbarCreated)
            {
                AddIcon();
                return IntPtr.Zero;
            }
        }
        catch { }
        return DefWindowProcW(handle, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
            return;
        AppendMenuW(menu, MF_STRING, (UIntPtr)1, "Open ProdKeeper");
        AppendMenuW(menu, MF_STRING, (UIntPtr)2, "Lock");
        AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
        AppendMenuW(menu, MF_STRING, (UIntPtr)3, "Quit");
        GetCursorPos(out var point);
        SetForegroundWindow(window);
        var command = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD, point.X, point.Y, window, IntPtr.Zero);
        DestroyMenu(menu);
        PostMessageW(window, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        switch (command)
        {
            case 1: open(); break;
            case 2: lockApp(); break;
            case 3: quit(); break;
        }
    }

    private static IntPtr CreateStatusIcon(byte red, byte green, byte blue)
    {
        var size = Math.Clamp(GetSystemMetrics(SM_CXSMICON), 16, 64);
        var pixels = new byte[size * size * 4];
        if (!TryLoadAppIcon(pixels, size))
            return CreateDotIcon(red, green, blue);
        DrawStatusBadge(pixels, size, red, green, blue);
        return CreateIconFromPixels(pixels, size);
    }

    private static bool TryLoadAppIcon(byte[] pixels, int size)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appicon.ico");
        if (!File.Exists(path))
            return false;
        var source = LoadImageW(IntPtr.Zero, path, IMAGE_ICON, size, size, LR_LOADFROMFILE);
        if (source == IntPtr.Zero)
            return false;
        try
        {
            if (!GetIconInfo(source, out var info))
                return false;
            try
            {
                if (info.hbmColor == IntPtr.Zero)
                    return false;
                var header = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        biWidth = size,
                        biHeight = -size,
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0
                    }
                };
                var screen = GetDC(IntPtr.Zero);
                var copied = GetDIBits(screen, info.hbmColor, 0, (uint)size, pixels, ref header, 0);
                ReleaseDC(IntPtr.Zero, screen);
                return copied != 0;
            }
            finally
            {
                if (info.hbmColor != IntPtr.Zero)
                    DeleteObject(info.hbmColor);
                if (info.hbmMask != IntPtr.Zero)
                    DeleteObject(info.hbmMask);
            }
        }
        finally
        {
            DestroyIcon(source);
        }
    }

    private static void DrawStatusBadge(byte[] pixels, int size, byte red, byte green, byte blue)
    {
        var outer = size * 0.235f;
        var inner = size * 0.156f;
        var cx = size - outer - 0.5f;
        var cy = size - outer - 0.5f;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var dx = x - cx;
                var dy = y - cy;
                var distance = MathF.Sqrt(dx * dx + dy * dy);
                if (distance >= outer + 0.5f)
                    continue;
                var cover = Math.Clamp(outer + 0.5f - distance, 0f, 1f);
                var cap = Math.Clamp(inner - distance, 0f, 1f);
                var sr = red * cap + 255f * (1f - cap);
                var sg = green * cap + 255f * (1f - cap);
                var sb = blue * cap + 255f * (1f - cap);
                var offset = (y * size + x) * 4;
                var da = pixels[offset + 3] / 255f;
                var outA = cover + da * (1f - cover);
                if (outA <= 0f)
                    continue;
                pixels[offset] = Mix(sb, pixels[offset], da, cover, outA);
                pixels[offset + 1] = Mix(sg, pixels[offset + 1], da, cover, outA);
                pixels[offset + 2] = Mix(sr, pixels[offset + 2], da, cover, outA);
                pixels[offset + 3] = (byte)MathF.Round(outA * 255f);
            }
        }
    }

    private static byte Mix(float source, byte target, float da, float sa, float outA) =>
        (byte)Math.Clamp(MathF.Round((source * sa + target * da * (1f - sa)) / outA), 0f, 255f);

    private static IntPtr CreateDotIcon(byte red, byte green, byte blue)
    {
        const int size = 16;
        var pixels = new byte[size * size * 4];
        var center = (size - 1) / 2d;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var dx = x - center;
                var dy = y - center;
                if (dx * dx + dy * dy > 6.4 * 6.4)
                    continue;
                var offset = (y * size + x) * 4;
                pixels[offset] = blue;
                pixels[offset + 1] = green;
                pixels[offset + 2] = red;
                pixels[offset + 3] = 255;
            }
        }
        return CreateIconFromPixels(pixels, size);
    }

    private static IntPtr CreateIconFromPixels(byte[] pixels, int size)
    {
        var header = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = size,
                biHeight = -size,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            }
        };
        var screen = GetDC(IntPtr.Zero);
        var color = CreateDIBSection(screen, ref header, 0, out var bits, IntPtr.Zero, 0);
        ReleaseDC(IntPtr.Zero, screen);
        if (color == IntPtr.Zero)
            return IntPtr.Zero;
        Marshal.Copy(pixels, 0, bits, pixels.Length);
        var mask = CreateBitmap(size, size, 1, 1, new byte[size * 2]);
        var info = new ICONINFO { fIcon = true, hbmMask = mask, hbmColor = color };
        var icon = CreateIconIndirect(ref info);
        DeleteObject(mask);
        DeleteObject(color);
        return icon;
    }

    private static string Truncate(string text, int length) =>
        text.Length <= length ? text : text[..length];

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)] public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClassW(string className, IntPtr instance);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr item, string? text);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr parameters);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr handle, uint command);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? name);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr handle, IntPtr deviceContext);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr deviceContext, ref BITMAPINFO info, uint usage,
        out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, byte[] bits);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr instance, string name, uint type, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr icon, out ICONINFO info);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr deviceContext, IntPtr bitmap, uint start, uint lines,
        byte[] pixels, ref BITMAPINFO info, uint usage);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO info);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}
