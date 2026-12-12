using System.Runtime.InteropServices;

namespace PhotoGallery.App.Native;

/// <summary>
/// Keeps the screen on and Windows awake while a slideshow runs, so the screen saver or sleep don't cut in. Called
/// on the UI thread: the request belongs to the thread that made it, and the UI thread lives as long as the app.
/// </summary>
internal static class KeepScreenOn
{
    private const uint EsContinuous = 0x80000000, EsSystemRequired = 0x00000001, EsDisplayRequired = 0x00000002;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    public static void Set(bool on)
    {
        try
        {
            SetThreadExecutionState(on ? EsContinuous | EsSystemRequired | EsDisplayRequired : EsContinuous);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            App.Trace($"keep screen on: {ex.Message}");
        }
    }
}
