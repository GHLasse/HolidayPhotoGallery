using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace PhotoGallery.App;

/// <summary>
/// Full screen (slideshow, F11). The system's full screen presenter left a one-pixel gap at the top of the window with the
/// app's own title bar (content extended into the title bar): Lasse saw it as a thin white line through a whole slideshow
/// (2026-12-16). His log showed the window, its frame and its client area all 3840x2160 but the app's content only 2159 px
/// high, also with the title bar given back to the system, so the gap is inside the window and no frame setting removes it.
/// So full screen is now a window without border and title bar, square corners and no frame colour, laid over the whole
/// display and two pixels beyond it on every side: the frame line Windows 11 draws round such a window (a white line on
/// every edge, Lasse 2026-12-16) and the row the content holds back at the top lie outside the screen. Windows treats a window that
/// covers the whole display as full screen (no task bar). Sizes are written to activity.log ("full screen frame ...").
/// </summary>
public sealed partial class MainWindow
{
    private bool _fullScreen;
    private AppWindowPresenter? _presenterBeforeFullScreen;
    private Windows.Graphics.RectInt32 _boundsBeforeFullScreen;
    private Visibility _titleBarBeforeFullScreen = Visibility.Visible;

    /// <summary>Whether the window is full screen (the app's own way, or the system's).</summary>
    private bool IsFullScreen => _fullScreen || AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;

    /// <summary>Makes the window cover the whole display, without border, title bar or the gap at the top.</summary>
    private void EnterFullScreen()
    {
        if (_fullScreen)
            return;
        LogFrame("before");
        _fullScreen = true; // set first: the window's own size while full screen is not remembered as its normal size
        _presenterBeforeFullScreen = AppWindow.Presenter;
        _boundsBeforeFullScreen = new Windows.Graphics.RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        _titleBarBeforeFullScreen = AppTitleBar.Visibility;
        AppTitleBar.Visibility = Visibility.Collapsed;
        try
        {
            var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).OuterBounds;
            var bare = OverlappedPresenter.Create();
            bare.SetBorderAndTitleBar(false, false);
            bare.IsResizable = false;
            bare.IsMaximizable = false;
            bare.IsMinimizable = false;
            AppWindow.SetPresenter(bare);
            // Two pixels beyond the display on every side: the frame line that Windows 11 draws round a window without
            // a title bar (a white line on every edge, Lasse 2026-12-16) and the row the content keeps back at the top lie
            // outside the screen.
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(display.X - Overshoot, display.Y - Overshoot, display.Width + 2 * Overshoot, display.Height + 2 * Overshoot));
            FitClientToDisplay(display);
        }
        catch (Exception ex)
        {
            App.Trace("full screen: " + ex.Message + "; the system's full screen instead");
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        SetBorderColour(DwmColourNone);
        SetCorners(DwmCornersSquare);
        PaintWindowBlack(true);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            await Task.Delay(600);
            if (_fullScreen)
            {
                SetBorderColour(DwmColourNone); // again: changing the presenter may have set the frame up anew
                SetCorners(DwmCornersSquare);
                PaintWindowBlack(true);
                FitClientToDisplay(DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).OuterBounds);
            }
            LogFrame("after");
        });
    }

    /// <summary>Puts the window back as it was before full screen (place, size, maximized or not, title bar).</summary>
    private void LeaveFullScreen()
    {
        if (!_fullScreen)
        {
            if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
                AppWindow.SetPresenter(AppWindowPresenterKind.Default);
            return;
        }
        SetBorderColour(DwmColourDefault);
        SetCorners(DwmCornersDefault);
        PaintWindowBlack(false);
        try
        {
            if (_presenterBeforeFullScreen is { } before && before.Kind != AppWindowPresenterKind.FullScreen)
                AppWindow.SetPresenter(before);
            else
                AppWindow.SetPresenter(AppWindowPresenterKind.Default);
            if (AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Maximized })
                AppWindow.MoveAndResize(_boundsBeforeFullScreen);
        }
        catch (Exception ex)
        {
            App.Trace("leave full screen: " + ex.Message);
            AppWindow.SetPresenter(AppWindowPresenterKind.Default);
        }
        AppTitleBar.Visibility = _titleBarBeforeFullScreen;
        _presenterBeforeFullScreen = null;
        _fullScreen = false;
    }

    private const int Overshoot = 2;

    /// <summary>
    /// Even without border and title bar the window keeps a thin frame inside its rectangle (Lasse's log 2026-12-16:
    /// window -2,-2 3844x2164 but its client area at 1,1 3838x2158, i.e. 3 px of frame on every side, a light line on every
    /// edge of the screen). Measures that frame and moves the window so that its client area is exactly the display.
    /// </summary>
    private void FitClientToDisplay(Windows.Graphics.RectInt32 display)
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            for (var round = 0; round < 3; round++)
            {
                GetWindowRect(hwnd, out var window);
                GetClientRect(hwnd, out var client);
                var origin = new NativePoint();
                ClientToScreen(hwnd, ref origin);
                var left = origin.X - window.Left;
                var top = origin.Y - window.Top;
                var right = window.Right - (origin.X + client.Right);
                var bottom = window.Bottom - (origin.Y + client.Bottom);
                if (origin.X == display.X && origin.Y == display.Y && client.Right == display.Width && client.Bottom == display.Height)
                    return;
                App.Trace($"full screen frame: frame inside the window {left},{top},{right},{bottom} px, fitting the client area to the display");
                AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(display.X - left, display.Y - top, display.Width + left + right, display.Height + top + bottom));
            }
        }
        catch (Exception ex)
        {
            App.Trace("full screen fit: " + ex.Message);
        }
    }

    private IntPtr _brushBeforeFullScreen;
    private bool _brushSwapped;

    /// <summary>
    /// The window's own background (what shows where the app's content does not reach) is the light system grey
    /// (240, 240, 240): Lasse's screenshot 2026-12-16 showed exactly one row of it at the top of the screen in a slideshow,
    /// the row WinUI holds back. While full screen it is black, so that row looks like the rest of the show.
    /// </summary>
    private void PaintWindowBlack(bool black)
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (black && !_brushSwapped)
            {
                _brushBeforeFullScreen = SetClassLongPtr(hwnd, ClassBackground, GetStockObject(BlackBrush));
                _brushSwapped = true;
            }
            else if (!black && _brushSwapped)
            {
                SetClassLongPtr(hwnd, ClassBackground, _brushBeforeFullScreen);
                _brushSwapped = false;
            }
            RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, RedrawInvalidate | RedrawErase | RedrawFrame | RedrawAllChildren);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            App.Trace("full screen background: " + ex.Message);
        }
    }

    private const int ClassBackground = -10, BlackBrush = 4;
    private const uint RedrawInvalidate = 0x1, RedrawErase = 0x4, RedrawFrame = 0x400, RedrawAllChildren = 0x80;

    [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW")]
    private static extern IntPtr SetClassLongPtr(IntPtr hwnd, int index, IntPtr value);

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);
    private const int DwmCornerPreference = 33;
    private const uint DwmCornersDefault = 0, DwmCornersSquare = 1;

    private void SetCorners(uint preference)
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            _ = DwmSetWindowAttribute(hwnd, DwmCornerPreference, ref preference, sizeof(uint)); // Windows 11 only; ignored before
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Not there: nothing to change.
        }
    }

    private const uint DwmColourNone = 0xFFFFFFFE, DwmColourDefault = 0xFFFFFFFF;
    private const int DwmBorderColour = 34, DwmExtendedFrameBounds = 9;

    private void SetBorderColour(uint colour)
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            _ = DwmSetWindowAttribute(hwnd, DwmBorderColour, ref colour, sizeof(uint)); // Windows 11 only; ignored before
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Not there: nothing to change.
        }
    }

    /// <summary>Writes where the window, its frame, its client area, the display and the slideshow are, in pixels.</summary>
    private void LogFrame(string when)
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            GetWindowRect(hwnd, out var window);
            GetClientRect(hwnd, out var client);
            var origin = new NativePoint();
            ClientToScreen(hwnd, ref origin);
            var hasFrame = DwmGetWindowAttribute(hwnd, DwmExtendedFrameBounds, out var frame, Marshal.SizeOf<NativeRect>()) == 0;
            var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).OuterBounds;
            var scale = Root.XamlRoot?.RasterizationScale ?? 1;
            App.Trace($"full screen frame {when}: presenter {AppWindow.Presenter.Kind}, own full screen {_fullScreen}, " +
                      $"display {display.X},{display.Y} {display.Width}x{display.Height}, window {window.Left},{window.Top} {window.Right - window.Left}x{window.Bottom - window.Top}, " +
                      (hasFrame ? $"frame {frame.Left},{frame.Top} {frame.Right - frame.Left}x{frame.Bottom - frame.Top}, " : "") +
                      $"client at {origin.X},{origin.Y} {client.Right}x{client.Bottom}, " +
                      $"content {Root.ActualWidth * scale:0}x{Root.ActualHeight * scale:0}, slideshow {SlideshowLayer.ActualWidth * scale:0}x{SlideshowLayer.ActualHeight * scale:0} at {scale:0.##}x");
        }
        catch (Exception ex)
        {
            App.Trace("full screen frame log: " + ex.Message);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref uint value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out NativeRect value, int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);
}
