using System.Runtime.InteropServices;

namespace PhotoGallery.App.Native;

/// <summary>
/// Windows' own thumbnail cache (the one Explorer uses). <see cref="RenewAsync"/> makes Windows make a file's thumbnail
/// afresh from the file, instead of answering from the cache, which can hold a failed or outdated one. The file
/// itself isn't touched.
/// </summary>
internal static class ThumbnailCache
{
    /// <summary>True when Windows made a thumbnail; false when it can't (it then shows the file-type icon).</summary>
    public static Task<bool> RenewAsync(string path, uint size)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                done.SetResult(Renew(path, size));
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        }) { IsBackground = true, Name = "Thumbnail cache" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbnailId
    {
        public Guid Value;
    }

    [ComImport, Guid("F676C15D-596A-4ce2-8234-33996F445DB1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IThumbnailCache
    {
        // The item is an IShellItem; the thumbnail comes back as an ISharedBitmap, released at once.
        [PreserveSig]
        int GetThumbnail([MarshalAs(UnmanagedType.Interface)] object item, uint size, int flags, out IntPtr bitmap, out int cacheFlags, out ThumbnailId id);

        [PreserveSig]
        int GetThumbnailByID(ThumbnailId id, uint size, out IntPtr bitmap, out int cacheFlags);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    [return: MarshalAs(UnmanagedType.Interface)]
    private static extern object SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid);
}
