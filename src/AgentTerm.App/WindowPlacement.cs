using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace AgentTerm_App;

/// <summary>Reopens a window where it was last left, and remembers where it goes.</summary>
internal sealed partial class WindowPlacement
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);
    private readonly AppWindow _window;
    private readonly nint _handle;
    private readonly WindowStateStore _store;
    private SavedWindow? _latest;

    private WindowPlacement(Window window, WindowStateStore store)
    {
        _window = window.AppWindow;
        _handle = Win32Interop.GetWindowFromWindowId(_window.Id);
        _store = store;
    }

    /// <summary>Gives a new window its default size on the screen Windows chose for it.</summary>
    public static void ApplyDefault(AppWindow window)
    {
        var scale = GetDpiForWindow(Win32Interop.GetWindowFromWindowId(window.Id)) / 96.0;
        var area = DisplayArea.GetFromWindowId(window.Id, DisplayAreaFallback.Nearest).WorkArea;
        var bounds = WindowPlacementPolicy.Default(window.Position.X, window.Position.Y,
            new Display(new PixelRect(area.X, area.Y, area.Width, area.Height), scale));
        window.MoveAndResize(new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
    }

    /// <summary>Call before the window is first shown, so it never appears at its default bounds.</summary>
    public static void Attach(Window window, WindowStateStore store)
    {
        var placement = new WindowPlacement(window, store);
        placement.Restore();
        placement.Track(window);
    }

    private void Restore()
    {
        if (_store.Load() is not { } saved) return;
        var displays = ReadDisplays();
        if (displays.Count == 0) return;
        var bounds = WindowPlacementPolicy.Resolve(saved, displays, ReadOtherWindows());
        var target = new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        _window.MoveAndResize(target);
        // Entering a screen with another scale makes Windows resize the window, so set the bounds again from there.
        if (_window.Size != new SizeInt32(target.Width, target.Height)) _window.MoveAndResize(target);
        if (saved.Maximized && _window.Presenter is OverlappedPresenter presenter) presenter.Maximize();
    }

    private void Track(Window window)
    {
        Capture();
        var timer = window.DispatcherQueue.CreateTimer();
        timer.Interval = SaveDelay;
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Save();
        _window.Changed += (_, args) =>
        {
            if (!args.DidPositionChange && !args.DidSizeChange && !args.DidPresenterChange) return;
            Capture();
            timer.Stop();
            timer.Start();
        };
        // Closing comes before the shells shut down, which can take a while. Closing the last tab raises only Closed.
        _window.Closing += (_, _) => Save();
        window.Closed += (_, _) =>
        {
            timer.Stop();
            Save();
        };
    }

    private void Save()
    {
        if (_latest is not null) _store.Save(_latest);
    }

    /// <summary>Notes the current bounds. A minimized window keeps the ones it had before.</summary>
    private void Capture()
    {
        if (_window.Presenter is not OverlappedPresenter { State: var state } || state == OverlappedPresenterState.Minimized) return;
        var maximized = state == OverlappedPresenterState.Maximized;
        if ((maximized ? ReadRestoreBounds() : ReadBounds(_handle)) is not { } bounds) return;
        var scale = GetDpiForWindow(_handle) / 96.0;
        _latest = new SavedWindow(bounds.X, bounds.Y, bounds.Width / scale, bounds.Height / scale, scale, maximized);
    }

    /// <summary>
    /// The bounds a maximized window returns to. Only valid while maximized: for a snapped window, Windows reports the
    /// bounds from before the snap.
    /// </summary>
    private PixelRect? ReadRestoreBounds()
    {
        var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(_handle, ref placement)) return null;
        // Windows reports these relative to the work area, which a taskbar on the top or left moves.
        var display = DisplayArea.GetFromWindowId(_window.Id, DisplayAreaFallback.Nearest);
        var bounds = placement.NormalPosition.ToPixelRect();
        return bounds with
        {
            X = bounds.X + display.WorkArea.X - display.OuterBounds.X,
            Y = bounds.Y + display.WorkArea.Y - display.OuterBounds.Y
        };
    }

    private static PixelRect? ReadBounds(nint handle) => GetWindowRect(handle, out var rect) ? rect.ToPixelRect() : null;

    private static List<Display> ReadDisplays()
    {
        var areas = DisplayArea.FindAll();
        var displays = new List<Display>(areas.Count);
        // Enumerating this list with foreach throws InvalidCastException in the Windows App SDK.
        for (var i = 0; i < areas.Count; i++)
        {
            // A screen can be unplugged between listing and reading it.
            if (GetDpiForMonitor(Win32Interop.GetMonitorFromDisplayId(areas[i].DisplayId), 0, out var dpi, out _) < 0) continue;
            var area = areas[i].WorkArea;
            displays.Add(new Display(new PixelRect(area.X, area.Y, area.Width, area.Height), dpi / 96.0));
        }
        return displays;
    }

    private static List<PixelRect> ReadOtherWindows()
    {
        var windows = new List<PixelRect>();
        for (nint handle = 0; (handle = FindWindowExW(0, handle, "WinUIDesktopWin32WindowClass", null)) != 0;)
        {
            _ = GetWindowThreadProcessId(handle, out var processId);
            if (processId != Environment.ProcessId && IsAgentTerm(processId) && ReadBounds(handle) is { } bounds) windows.Add(bounds);
        }
        return windows;
    }

    private static bool IsAgentTerm(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.ProcessName == Path.GetFileNameWithoutExtension(Environment.ProcessPath);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return false; // It has exited.
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
        public readonly PixelRect ToPixelRect() => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Placement
    {
        public int Length, Flags, ShowCommand;
        public int MinimizedX, MinimizedY, MaximizedX, MaximizedY;
        public Rect NormalPosition;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowPlacement(nint window, ref Placement placement);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out Rect rect);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowExW(nint parent, nint after, string className, string? title);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out int processId);
}
