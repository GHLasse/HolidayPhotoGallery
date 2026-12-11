using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PhotoGallery.App.Native;

/// <summary>
/// Windows' own thumbnail cache (the one Explorer uses). <see cref="RenewAsync"/> makes Windows make a file's thumbnail
/// afresh from the file, instead of answering from the cache, which can hold a failed or outdated one. The file
/// itself isn't touched.
/// </summary>
/// <remarks>
/// Making a thumbnail runs Windows' picture code (and any codec extension) inside the calling process. For the very
/// photos this is asked for, the ones Windows couldn't make a thumbnail of, that code can crash, and a crash in native
/// code ends a .NET app at once, with no exception to catch or log (Lasse, 2026-12-11). So the work runs in a short
/// helper run of the app itself (<see cref="HelperArgument"/>): if Windows' code crashes there, only the helper ends,
/// and the app notes it and carries on.
/// </remarks>
internal static class ThumbnailCache
{
    /// <summary>The command line argument that starts the app as the helper: <c>--renew-thumbnail size path</c>.</summary>
    public const string HelperArgument = "--renew-thumbnail";

    // The helper's exit codes; anything else means it crashed (e.g. 0xC0000005, an access violation in a codec).
    private const int Made = 0, None = 1, Failed = 2;

    private static readonly TimeSpan HelperTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// True when Windows made a thumbnail; false when it can't (it then shows the file-type icon), also when Windows'
    /// own code crashed or hung on the file. Each step goes into activity.log.
    /// </summary>
    public static async Task<bool> RenewAsync(string path, uint size)
    {
        var program = Environment.ProcessPath;
        if (string.IsNullOrEmpty(program))
            return false;
        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        start.ArgumentList.Add(HelperArgument);
        start.ArgumentList.Add(size.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(path);

        App.Trace($"thumbnail: renewing {path}");
        // The helper joins the app's job (ChildProcessGuard), so it can't outlive the app either.
        using var helper = Process.Start(start);
        if (helper is null)
        {
            App.Trace("thumbnail: the helper did not start");
            return false;
        }
        try
        {
            await helper.WaitForExitAsync().WaitAsync(HelperTimeout);
        }
        catch (TimeoutException)
        {
            App.Trace($"thumbnail: Windows took longer than {HelperTimeout.TotalSeconds:0} s; helper stopped");
            try
            {
                helper.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // It ended just now.
            }
            return false;
        }
        var code = helper.ExitCode;
        App.Trace(code switch
        {
            Made => "thumbnail: Windows made it",
            None => "thumbnail: Windows can’t make one",
            Failed => "thumbnail: Windows refused the file",
            _ => $"thumbnail: Windows’ picture code crashed on the file (helper exit code 0x{code:X8}); the app carries on",
        });
        return code == Made;
    }

    /// <summary>
    /// The helper run: called first thing when the app starts. Returns null for a normal start; otherwise it has done
    /// the work and returns the exit code the app must end with at once.
    /// </summary>
    public static int? RunAsHelper()
    {
        var args = Environment.GetCommandLineArgs();
        if (args.Length != 4 || args[1] != HelperArgument)
            return null;
        if (!uint.TryParse(args[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var size))
            return Failed;
        try
        {
            return Renew(args[3], size) ? Made : None;
        }
        catch (Exception)
        {
            return Failed;
        }
    }

    // Runs on the app's main thread, an STA, as Windows' shell objects need.
    private static bool Renew(string path, uint size)
    {
        var itemId = IID_IShellItem;
        var item = SHCreateItemFromParsingName(path, IntPtr.Zero, ref itemId);
        IThumbnailCache? cache = null;
        try
        {
            cache = (IThumbnailCache)new LocalThumbnailCache();
            var result = cache.GetThumbnail(item, size, WTS_FORCEEXTRACTION | WTS_SCALETOREQUESTEDSIZE, out var bitmap, out _, out _);
            if (bitmap != IntPtr.Zero)
                Marshal.Release(bitmap);
            return result >= 0 && bitmap != IntPtr.Zero;
        }
        finally
        {
            if (cache is not null)
                Marshal.ReleaseComObject(cache);
            Marshal.ReleaseComObject(item);
        }
    }

    private const int WTS_FORCEEXTRACTION = 0x4, WTS_SCALETOREQUESTEDSIZE = 0x40;
    private static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    [ComImport, Guid("50EF4544-AC9F-4A8E-B21B-8A26180DB13F")]
    private class LocalThumbnailCache
    {
    }

    // Only used to hand the item on: declared so that the marshaller passes Windows an IShellItem pointer, as
    // GetThumbnail expects, and not the object's IUnknown (which needn't be the same pointer).
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbnailId
    {
        public Guid Value;
    }

    [ComImport, Guid("F676C15D-596A-4ce2-8234-33996F445DB1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IThumbnailCache
    {
        // The thumbnail comes back as an ISharedBitmap, released at once.
        [PreserveSig]
        int GetThumbnail(IShellItem item, uint size, int flags, out IntPtr bitmap, out int cacheFlags, out ThumbnailId id);

        [PreserveSig]
        int GetThumbnailByID(ThumbnailId id, uint size, out IntPtr bitmap, out int cacheFlags);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    [return: MarshalAs(UnmanagedType.Interface)]
    private static extern IShellItem SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid);
}
