using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace SnipSlate.Native;

public sealed class WindowRectInfo
{
    public required IntPtr Handle { get; init; }
    public required string Title { get; init; }
    public required Rectangle Bounds { get; init; }
}

public static class Win32Native
{
    public const int WM_HOTKEY = 0x0312;
    public const int WM_NCHITTEST = 0x0084;
    public const int WM_NCLBUTTONDOWN = 0x00A1;
    public const int WM_NCLBUTTONUP = 0x00A2;
    public const int WM_NCMOUSELEAVE = 0x02A2;
    public const int HTMAXBUTTON = 9;

    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_NOREPEAT = 0x4000;

    public const uint WDA_NONE = 0x00000000;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_CLOAKED = 14;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int SM_CXSIZEFRAME = 32;
    private const int SM_CYSIZEFRAME = 33;
    private const int SM_CXPADDEDBORDER = 92;

    private const uint INPUT_MOUSE = 0;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int lpdwProcessId);

    public static void SetWindowClickThrough(IntPtr hwnd, bool clickThrough)
    {
        if (hwnd == IntPtr.Zero) return;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        if (clickThrough)
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TRANSPARENT);
        else
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle & ~WS_EX_TRANSPARENT);
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteObject(IntPtr hObject);

    public static System.Windows.Thickness GetMaximizedBorderThicknessDip(double dpiScaleX, double dpiScaleY)
    {
        try
        {
            int pad = GetSystemMetrics(SM_CXPADDEDBORDER);
            int frameX = GetSystemMetrics(SM_CXSIZEFRAME) + pad;
            int frameY = GetSystemMetrics(SM_CYSIZEFRAME) + pad;
            double x = frameX / Math.Max(0.5, dpiScaleX);
            double y = frameY / Math.Max(0.5, dpiScaleY);
            return new System.Windows.Thickness(x, y, x, y);
        }
        catch
        {
            return new System.Windows.Thickness(7);
        }
    }

    [Flags]
    private enum SIIGBF : uint
    {
        SIIGBF_RESIZETOFIT = 0x00,
        SIIGBF_BIGGERSIZEOK = 0x01,
        SIIGBF_MEMORYONLY = 0x02,
        SIIGBF_ICONONLY = 0x04,
        SIIGBF_THUMBNAILONLY = 0x08,
        SIIGBF_INCACHEONLY = 0x10
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public ulong uhVal;
        [FieldOffset(8)] public long hVal;
        [FieldOffset(8)] public IntPtr ptr;
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHGetPropertyStoreFromParsingName(
        string pszPath,
        IntPtr pbc,
        int flags,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore ppv);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    private static readonly Guid IidShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
    private static readonly Guid IidPropertyStore = new("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99");
    private static readonly PROPERTYKEY PkeyMediaDuration = new()
    {
        fmtid = new Guid("64440490-4C8B-11D1-8B70-080036B11A03"),
        pid = 3
    };

    /// <summary>
    /// Gets a real video frame thumbnail via Windows Shell IShellItemImageFactory (no FFmpeg required).
    /// Must be called on a Windows thread (prefer STA for Shell handlers). Returns null if unavailable.
    /// </summary>
    public static System.Windows.Media.Imaging.BitmapSource? TryGetShellThumbnail(string filePath, int width, int height)
    {
        IntPtr hBitmap = IntPtr.Zero;
        IShellItemImageFactory? factory = null;
        try
        {
            int hr = SHCreateItemFromParsingName(filePath, IntPtr.Zero, IidShellItemImageFactory, out factory);
            if (hr != 0 || factory is null) return null;

            hr = factory.GetImage(
                new SIZE { cx = Math.Max(16, width), cy = Math.Max(16, height) },
                SIIGBF.SIIGBF_THUMBNAILONLY | SIIGBF.SIIGBF_BIGGERSIZEOK,
                out hBitmap);

            if (hr != 0 || hBitmap == IntPtr.Zero) return null;

            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                System.Windows.Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (factory is not null) Marshal.ReleaseComObject(factory);
        }
    }

    /// <summary>
    /// Reads video duration from the Windows Shell property store (PKEY_Media_Duration).
    /// Returns null if the duration cannot be read.
    /// </summary>
    public static TimeSpan? TryGetShellMediaDuration(string filePath)
    {
        IPropertyStore? store = null;
        PROPVARIANT pv = default;
        try
        {
            // GPS_DEFAULT = 0
            int hr = SHGetPropertyStoreFromParsingName(filePath, IntPtr.Zero, 0, IidPropertyStore, out store);
            if (hr != 0 || store is null) return null;

            var key = PkeyMediaDuration;
            hr = store.GetValue(ref key, out pv);
            if (hr != 0) return null;

            // VT_UI8 = 21, VT_I8 = 20 (100-nanosecond units, same as TimeSpan ticks)
            const ushort VT_I8 = 20;
            const ushort VT_UI8 = 21;
            if (pv.vt == VT_UI8 && pv.uhVal > 0 && pv.uhVal <= long.MaxValue)
            {
                return TimeSpan.FromTicks((long)pv.uhVal);
            }
            if (pv.vt == VT_I8 && pv.hVal > 0)
            {
                return TimeSpan.FromTicks(pv.hVal);
            }
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            try { PropVariantClear(ref pv); } catch { }
            if (store is not null) Marshal.ReleaseComObject(store);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    public static extern int DwmFlush();

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT64
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    private struct SHFILEOPSTRUCT32
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation64(ref SHFILEOPSTRUCT64 lpFileOp);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation32(ref SHFILEOPSTRUCT32 lpFileOp);

    /// <summary>
    /// Sends a file to the Windows Recycle Bin without confirmation UI.
    /// Falls back to permanent delete only if the shell operation fails and the file still exists.
    /// </summary>
    public static void SendFileToRecycleBin(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !System.IO.File.Exists(filePath)) return;

        ushort flags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI;
        string doubleNullPath = filePath + "\0\0";

        try
        {
            int result;
            if (IntPtr.Size == 8)
            {
                var op = new SHFILEOPSTRUCT64
                {
                    wFunc = FO_DELETE,
                    pFrom = doubleNullPath,
                    fFlags = flags
                };
                result = SHFileOperation64(ref op);
            }
            else
            {
                var op = new SHFILEOPSTRUCT32
                {
                    wFunc = FO_DELETE,
                    pFrom = doubleNullPath,
                    fFlags = flags
                };
                result = SHFileOperation32(ref op);
            }

            if (result == 0 || !System.IO.File.Exists(filePath))
            {
                return;
            }
        }
        catch
        {
            // Fall through to File.Delete fallback
        }

        try
        {
            if (System.IO.File.Exists(filePath))
            {
                System.IO.File.Delete(filePath);
            }
        }
        catch
        {
            // Ignore locked file errors during cleanup
        }
    }

    public static void SetWindowTransitionsDisabled(IntPtr hwnd, bool disabled)
    {
        if (hwnd == IntPtr.Zero) return;
        int val = disabled ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref val, sizeof(int));
    }

    public static void EnableDarkTitleBar(System.Windows.Window window)
    {
        EnableDarkTitleBar(window, Services.ThemeService.IsDark);
    }

    public static void EnableDarkTitleBar(System.Windows.Window window, bool isDark)
    {
        static void Apply(System.Windows.Window target, bool dark)
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(target).Handle;
            if (hwnd == IntPtr.Zero) return;
            int val = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref val, sizeof(int));
        }

        var existingHandle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (existingHandle != IntPtr.Zero)
        {
            Apply(window, isDark);
        }
        else
        {
            window.SourceInitialized += (_, _) => Apply(window, Services.ThemeService.IsDark);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    public static Rectangle GetVirtualScreenBounds()
    {
        int left = System.Windows.Forms.SystemInformation.VirtualScreen.Left;
        int top = System.Windows.Forms.SystemInformation.VirtualScreen.Top;
        int width = System.Windows.Forms.SystemInformation.VirtualScreen.Width;
        int height = System.Windows.Forms.SystemInformation.VirtualScreen.Height;
        return new Rectangle(left, top, width, height);
    }

    public static Bitmap CaptureScreenRegion(Rectangle region)
    {
        var bmp = new Bitmap(Math.Max(1, region.Width), Math.Max(1, region.Height), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(region.Left, region.Top, 0, 0, region.Size, CopyPixelOperation.SourceCopy);
        return bmp;
    }

    /// <summary>
    /// Enumerates visible top-level windows in Z-order (topmost first).
    /// </summary>
    public static List<WindowRectInfo> EnumerateVisibleWindows(IntPtr? ignoreWindow = null)
    {
        var results = new List<WindowRectInfo>();
        var shell = GetShellWindow();
        int selfPid = Environment.ProcessId;

        EnumWindows((hWnd, _) =>
        {
            if (hWnd == shell) return true;
            if (ignoreWindow.HasValue && hWnd == ignoreWindow.Value) return true;
            GetWindowThreadProcessId(hWnd, out int pid);
            if (pid == selfPid) return true;
            if (!IsWindowVisible(hWnd) || IsIconic(hWnd)) return true;

            int exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOOLWINDOW) != 0) return true;

            if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                return true;
            }

            Rectangle bounds;
            if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT dwmRect, Marshal.SizeOf<RECT>()) == 0)
            {
                bounds = Rectangle.FromLTRB(dwmRect.Left, dwmRect.Top, dwmRect.Right, dwmRect.Bottom);
            }
            else if (GetWindowRect(hWnd, out RECT rawRect))
            {
                bounds = Rectangle.FromLTRB(rawRect.Left, rawRect.Top, rawRect.Right, rawRect.Bottom);
            }
            else
            {
                return true;
            }

            if (bounds.Width < 20 || bounds.Height < 20) return true;

            int len = GetWindowTextLength(hWnd);
            var sb = new StringBuilder(len + 1);
            if (len > 0) GetWindowText(hWnd, sb, sb.Capacity);
            var title = sb.ToString();
            if (string.IsNullOrWhiteSpace(title)) return true;

            results.Add(new WindowRectInfo
            {
                Handle = hWnd,
                Title = title,
                Bounds = bounds
            });
            return true;
        }, IntPtr.Zero);

        return results;
    }

    public static void SendMouseWheelDown(int screenX, int screenY, int notches = 4)
    {
        SetCursorPos(screenX, screenY);

        var target = WindowFromPoint(new POINT { X = screenX, Y = screenY });
        if (target != IntPtr.Zero)
        {
            var root = GetAncestor(target, 2); // GA_ROOT
            if (root != IntPtr.Zero) SetForegroundWindow(root);
        }

        // Negative delta = scroll down (-120 per notch)
        int delta = -120 * notches;
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            mi = new MOUSEINPUT
            {
                dx = 0,
                dy = 0,
                mouseData = unchecked((uint)delta),
                dwFlags = MOUSEEVENTF_WHEEL,
                time = 0,
                dwExtraInfo = IntPtr.Zero
            }
        };

        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }
}
