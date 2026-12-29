using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace AgentTerm_App;

internal sealed class TaskbarPreview : IDisposable
{
    private const int ForceIconicRepresentation = 7, HasIconicBitmap = 10;
    private const uint RequestThumbnail = 0x0323, Activate = 6, Close = 0x10, GetIcon = 0x7f, SystemCommand = 0x112;
    private const uint UseAppPeekAlways = 4;
    private WindowsEffectHost.ITaskbarList4? _taskbar;
    private nint _proxy;
    private readonly nint _window;
    private readonly SubclassProc _callback;
    private readonly DispatcherQueueTimer _timer;
    private readonly Action<List<PreviewRow>, DateTimeOffset> _collect;
    private List<PreviewRow> _rows = [];
    private DateTimeOffset _scheduled;
    private bool _active, _thumbnailPending, _disposed, _dark, _details;

    internal TaskbarPreview(nint window, DispatcherQueue dispatcher, Action<List<PreviewRow>, DateTimeOffset> collect)
    {
        _window = window;
        _callback = WindowProc;
        _collect = collect;
        _timer = dispatcher.CreateTimer();
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => Refresh();
    }

    internal void ScheduleRefresh()
    {
        if (_disposed) return;
        ScheduleBy(DateTimeOffset.UtcNow.AddMilliseconds(350));
    }

    private void ScheduleBy(DateTimeOffset when)
    {
        if (_timer.IsRunning && _scheduled <= when) return;
        _scheduled = when;
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, (when - DateTimeOffset.UtcNow).TotalMilliseconds));
        _timer.Start();
    }

    internal void Configure(bool dark, bool details)
    {
        if (_disposed) return;
        _dark = dark;
        _details = details;
        Refresh(force: true);
    }

    private void Refresh(bool force = false)
    {
        _timer.Stop();
        if (_disposed) return;
        var now = DateTimeOffset.UtcNow;
        var rows = new List<PreviewRow>();
        _collect(rows, now);
        rows.Sort(static (a, b) => (a.State, a.Tab, a.Pane).CompareTo((b.State, b.Tab, b.Pane)));
        foreach (var row in rows)
            if (row.ExpiresAt is { } expiry) ScheduleBy(expiry);
        if (!force && _active && _rows.SequenceEqual(rows)) return;
        _rows = rows;
        if (rows.Count == 0)
        {
            Restore();
            return;
        }
        if (_active && _thumbnailPending) return;
        if (!_active && !RegisterTab()) return;
        _thumbnailPending = true;
        if (DwmInvalidateIconicBitmaps(_proxy) < 0) Restore();
    }

    private bool RegisterTab()
    {
        _taskbar ??= WindowsEffectHost.CreateTaskbar();
        if (_taskbar is null || !EnsureProxy() || _taskbar.RegisterTab(_proxy, _window) < 0) return false;
        _active = true;
        if (_taskbar.SetTabProperties(_proxy, UseAppPeekAlways) >= 0 &&
            _taskbar.SetTabOrder(_proxy, 0) >= 0 && _taskbar.SetTabActive(_proxy, _window, 0) >= 0) return true;
        Restore();
        return false;
    }

    // Forcing an iconic bitmap on the real window also replaces full-size Peek.
    // Register a single hidden tab so Peek and activation still use the terminal.
    private bool EnsureProxy()
    {
        if (_proxy != 0) return true;
        const uint popup = 0x80000000, toolWindow = 0x80;
        _proxy = CreateWindowExW(toolWindow, "STATIC", "Agent Term" + App.BuildSuffix, popup, 0, 0, 1, 1, 0, 0, 0, 0);
        if (_proxy == 0) return false;
        int enabled = 1;
        if (DwmSetWindowAttribute(_proxy, HasIconicBitmap, in enabled, sizeof(int)) >= 0 &&
            DwmSetWindowAttribute(_proxy, ForceIconicRepresentation, in enabled, sizeof(int)) >= 0 &&
            SetWindowSubclass(_proxy, _callback, 1, 0)) return true;
        DestroyWindow(_proxy);
        _proxy = 0;
        return false;
    }

    private void Restore()
    {
        if (!_active) return;
        _active = false;
        _taskbar!.UnregisterTab(_proxy);
    }

    private nint WindowProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == GetIcon) return SendMessageW(_window, message, wParam, lParam);
        if (message == Activate && (wParam & 0xffff) != 0)
        {
            WindowsEffectHost.Reveal(_window);
            return 0;
        }
        if (message is Close or SystemCommand)
        {
            PostMessageW(_window, message, wParam, lParam);
            return 0;
        }
        if (message == RequestThumbnail && _active && _rows.Count > 0)
        {
            try
            {
                var maxWidth = (int)(lParam >> 16) & 0xffff;
                var maxHeight = (int)lParam & 0xffff;
                var width = Math.Min(Math.Min(maxWidth, maxHeight * 8 / 5), 1024);
                if (width >= 80 && SupplyBitmap(width, width * 5 / 8))
                {
                    _thumbnailPending = false;
                    return 0;
                }
            }
            catch (Exception error)
            {
                Trace.TraceWarning("Taskbar preview failed: {0}", error);
            }
            Restore();
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private bool SupplyBitmap(int width, int height)
    {
        var theme = Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", null);
        var pixels = TaskbarPreviewRenderer.Draw(_rows, width, height, theme is int light ? light == 0 : _dark, _details);
        var info = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(), Width = width, Height = -height, Planes = 1, Bits = 32
        };
        var bitmap = CreateDIBSection(0, in info, 0, out var bits, 0, 0);
        if (bitmap == 0) return false;
        try
        {
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            return DwmSetIconicThumbnail(_proxy, bitmap, 0) >= 0;
        }
        finally { DeleteObject(bitmap); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        Restore();
        if (_proxy != 0)
        {
            RemoveWindowSubclass(_proxy, _callback, 1);
            DestroyWindow(_proxy);
            _proxy = 0;
        }
        _rows.Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XResolution, YResolution;
        public uint Colors, Important;
    }

    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint hwnd, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint hwnd, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, in int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmInvalidateIconicBitmaps(nint hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmSetIconicThumbnail(nint hwnd, nint bitmap, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, in BitmapInfoHeader info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}
