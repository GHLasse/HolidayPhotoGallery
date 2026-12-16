using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace PhotoGallery.App;

/// <summary>
/// The window frame in full screen (slideshow, F11). The app draws its own title bar (content extended into the title bar):
/// in full screen that left a thin light line at the very top of the screen through a whole slideshow (Lasse 2026-12-16),
/// the top edge of the window frame that the extended title bar keeps for itself. So while the window is full screen the
/// title bar is the system's again (which full screen hides completely), the frame border has no colour, and the app's title
/// bar is taken away; all of it comes back before the window leaves full screen. The sizes of window, client area and
/// display are written to activity.log ("full screen frame ..."), to tell from a log where a line comes from.
/// </summary>
public sealed partial class MainWindow
{
    private bool _frameHidden;
    private Visibility _titleBarBeforeFullScreen = Visibility.Visible;

    /// <summary>Call right after the window went full screen.</summary>
    private void HideFrameForFullScreen()
    {
        if (_frameHidden)
            return;
        _frameHidden = true;
        LogFrame("before");
        _titleBarBeforeFullScreen = AppTitleBar.Visibility;
        AppTitleBar.Visibility = Visibility.Collapsed;
        try
        {
            ExtendsContentIntoTitleBar = false;
        }
        catch (Exception ex)
        {
            App.Trace("full screen frame: " + ex.Message);
        }
        SetBorderColour(DwmColourNone);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            await Task.Delay(600);
            LogFrame("after");
        });
    }

    /// <summary>Call right before the window leaves full screen (while it still is, so the system's title bar never shows).</summary>
    private void RestoreFrameAfterFullScreen()
    {
        if (!_frameHidden)
            return;
        _frameHidden = false;
        SetBorderColour(DwmColourDefault);
        try
        {
            var theme = AppWindow.TitleBar.PreferredTheme;
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
            AppWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Tall;
            AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            AppWindow.TitleBar.PreferredTheme = theme;
        }
        catch (Exception ex)
        {
            App.Trace("full screen frame: " + ex.Message);
        }
        AppTitleBar.Visibility = _titleBarBeforeFullScreen;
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
            App.Trace($"full screen frame {when}: presenter {AppWindow.Presenter.Kind}, extended {ExtendsContentIntoTitleBar}, " +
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
