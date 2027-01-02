using System.Buffers;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace PhotoGallery.App.Imaging;

/// <summary>
/// Loads thumbnails and full-size images through Windows' own codecs (WIC). HEIC needs the
/// free "HEIF Image Extensions" from the Microsoft Store, which most Windows 11 PCs already have.
/// The file and codec calls run on a background thread: started from the UI thread, Windows' storage
/// code makes blocking cross-process calls that let WinUI handle messages re-entrantly, and WinUI then
/// ends the app (stowed exception 0xc000027b). Only the image source is made on the UI thread.
/// </summary>
public static class ImageLoader
{
    // Windows' thumbnail cache answers from another process, and while the PC is short of memory it can stop
    // answering altogether. Without a limit, a few such calls held every thumbnail loader for good, and no tile
    // showed a picture again even after the memory was back; with it, the call is given up and tried again later.
    private static readonly TimeSpan ShellTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DecodeTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The thumbnail Windows Explorer would show. Fast, because Windows caches it and can use the
    /// small preview embedded in most camera files. When Windows can't make one it gives the file-type icon
    /// instead; that is fine for a program's icon or a video without a codec, but not for a photo (see
    /// <see cref="LoadPhotoThumbnailAsync"/>).
    /// </summary>
    public static async Task<ImageSource?> LoadShellThumbnailAsync(string path, uint size)
    {
        var bitmap = await Task.Run(() => ReadShellThumbnailAsync(path, size, iconOk: true)).WaitAsync(ShellTimeout);
        return bitmap is null ? null : await ToImageSourceAsync(bitmap);
    }

    /// <summary>A photo's thumbnail for the grid, and whether Windows had none of its own (only the file-type icon).</summary>
    public sealed record PhotoThumbnail(ImageSource Image, bool NoWindowsThumbnail);

    /// <summary>
    /// A photo's thumbnail for the grid: Windows' cached one, unless its shape shows it is turned the wrong way
    /// (landscape for a portrait photo or the other way round), then the file itself is decoded. Windows can hold
    /// a thumbnail from before a rotation, and a photo turned by another program can carry an embedded preview
    /// that was never turned with it. When Windows has no thumbnail (it gives only the file-type icon), the file is
    /// decoded too, and <see cref="PhotoThumbnail.NoWindowsThumbnail"/> says so, for Repair.
    /// </summary>
    /// <param name="width">The photo's stored width from the index, before its orientation.</param>
    /// <param name="height">The photo's stored height from the index, before its orientation.</param>
    public static async Task<PhotoThumbnail> LoadPhotoThumbnailAsync(string path, uint size, int? width, int? height, int orientation)
    {
        var (bitmap, none) = await Task.Run(async () =>
        {
            var shell = await ReadShellThumbnailAsync(path, size).WaitAsync(ShellTimeout);
            if (shell is not null && (!PhotoGallery.Core.SupportedFormats.CanRotateLosslessly(path) ||
                !PhotoGallery.Core.Metadata.Orientation.PreviewLooksTurned(shell.PixelWidth, shell.PixelHeight, width, height, orientation)))
                return (shell, false);
            shell?.Dispose();
            return (await DecodeBitmapAsync(path, size), shell is null);
        }).WaitAsync(ShellTimeout + DecodeTimeout);
        return new PhotoThumbnail(await ToImageSourceAsync(bitmap), none);
    }

    /// <summary>
    /// A thumbnail of a file that may be a photo or a video, e.g. an album cover: for a photo Windows has no thumbnail
    /// of, the file is decoded instead of showing the file-type icon.
    /// </summary>
    public static async Task<ImageSource?> LoadAnyThumbnailAsync(string path, uint size) =>
        PhotoGallery.Core.SupportedFormats.IsVideo(path)
            ? await LoadShellThumbnailAsync(path, size)
            : (await LoadPhotoThumbnailAsync(path, size, null, null, 1)).Image;

    /// <summary>
    /// Whether Windows has a real thumbnail of the file (not only its file-type icon). With <paramref name="renew"/>,
    /// Windows is made to make it afresh from the file first, instead of answering from its thumbnail cache.
    /// </summary>
    public static async Task<bool> HasWindowsThumbnailAsync(string path, bool renew)
    {
        if (renew)
            await Native.ThumbnailCache.RenewAsync(path, PhotoGallery.App.ViewModels.PhotoItemViewModel.ThumbnailSize).WaitAsync(ShellTimeout);
        using var bitmap = await Task.Run(() => ReadShellThumbnailAsync(path, PhotoGallery.App.ViewModels.PhotoItemViewModel.ThumbnailSize))
            .WaitAsync(ShellTimeout);
        return bitmap is not null;
    }

    /// <summary>The same thumbnail as a JPEG file's bytes, e.g. for the map's web page; null when Windows has none.</summary>
    public static Task<byte[]?> LoadShellThumbnailJpegAsync(string path, uint size) => Task.Run(async () =>
    {
        using var bitmap = await ReadShellThumbnailAsync(path, size);
        if (bitmap is null)
            return null;
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream);
        encoder.SetSoftwareBitmap(SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore));
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.AsStreamForRead().ReadExactlyAsync(bytes);
        return (byte[]?)bytes;
    }).WaitAsync(ShellTimeout);

    /// <summary>The thumbnail Windows shows, as pixels; for a video it is a frame from it.</summary>
    public static Task<DecodedImage> ShellThumbnailPixelsAsync(string path, uint size) => Task.Run(async () =>
    {
        using var bitmap = await ReadShellThumbnailAsync(path, size) ?? throw new IOException($"Windows has no thumbnail of {Path.GetFileName(path)}.");
        using var straight = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight);
        var pixels = new byte[straight.PixelWidth * straight.PixelHeight * 4];
        straight.CopyToBuffer(pixels.AsBuffer());
        return new DecodedImage(pixels, straight.PixelWidth, straight.PixelHeight);
    }).WaitAsync(ShellTimeout);

    /// <summary>
    /// Like <see cref="ShellThumbnailPixelsAsync"/>, but from the shared pool: dispose it when done.
    /// </summary>
    public static Task<PooledImage> ShellThumbnailPooledPixelsAsync(string path, uint size) => Task.Run(async () =>
    {
        using var bitmap = await ReadShellThumbnailAsync(path, size) ?? throw new IOException($"Windows has no thumbnail of {Path.GetFileName(path)}.");
        using var straight = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight);
        return Pooled(straight);
    }).WaitAsync(ShellTimeout);

    // Null when Windows has no thumbnail. Then it gives the file-type icon instead, which is only wanted with
    // iconOk: as a photo's picture it showed in the grid, and was looked at by duplicates and tagging.
    private static async Task<SoftwareBitmap?> ReadShellThumbnailAsync(string path, uint size, bool iconOk = false)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, size, ThumbnailOptions.ResizeThumbnail);
        if (thumbnail is null || thumbnail.Type == ThumbnailType.Icon && !iconOk)
            return null;

        // Decoded here, completely, before the stream is closed. A BitmapImage given the stream would
        // decode it later on its own, after "using" has closed it, and that crashed the app inside WinUI.
        var decoder = await BitmapDecoder.CreateAsync(thumbnail);
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
    }

    /// <summary>
    /// Decodes the file itself, scaled so its longer side is at most <paramref name="maxSize"/> pixels
    /// and turned upright according to its EXIF orientation. Used for the viewer, and for thumbnails
    /// right after a rotation, when Windows' thumbnail cache may still hold the old picture.
    /// </summary>
    public static async Task<ImageSource> DecodeAsync(string path, uint maxSize) =>
        await ToImageSourceAsync(await Task.Run(() => DecodeBitmapAsync(path, maxSize)).WaitAsync(DecodeTimeout));

    /// <summary>
    /// The photo's upright pixels as 8-bit BGRA with straight alpha, for editing; <paramref name="maxSize"/>
    /// limits the longer side (uint.MaxValue gives full size). Runs on a background thread. With
    /// <paramref name="keepColours"/> the pixels stay in the photo's own colour space (e.g. Display P3) instead of being
    /// converted to sRGB, for saving an edit that keeps the colour profile (E-16).
    /// </summary>
    public static Task<DecodedImage> DecodePixelsAsync(string path, uint maxSize, bool keepColours = false) => Task.Run(async () =>
    {
        using var bitmap = await DecodeBitmapAsync(path, maxSize, BitmapAlphaMode.Straight,
                                                   keepColours ? ColorManagementMode.DoNotColorManage : ColorManagementMode.ColorManageToSRgb);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyToBuffer(pixels.AsBuffer());
        return new DecodedImage(pixels, bitmap.PixelWidth, bitmap.PixelHeight);
    });

    /// <summary>
    /// Like <see cref="DecodePixelsAsync"/>, but the pixels come from a shared pool: dispose it when
    /// done. One photo's pixels are too big for the ordinary heap, so tagging thousands of them in a
    /// row would otherwise leave the app holding gigabytes of waiting-to-be-freed memory.
    /// </summary>
    public static Task<PooledImage> DecodePooledPixelsAsync(string path, uint maxSize) => Task.Run(async () =>
    {
        using var bitmap = await DecodeBitmapAsync(path, maxSize, BitmapAlphaMode.Straight);
        return Pooled(bitmap);
    });

    private static PooledImage Pooled(SoftwareBitmap bitmap)
    {
        var size = bitmap.PixelWidth * bitmap.PixelHeight * 4;
        var pixels = ArrayPool<byte>.Shared.Rent(size);
        bitmap.CopyToBuffer(pixels.AsBuffer(0, size));
        return new PooledImage(pixels, bitmap.PixelWidth, bitmap.PixelHeight);
    }

    /// <summary>
    /// Decodes an encoded picture held in memory (e.g. the preview a camera stores in the photo) as 8-bit BGRA with
    /// straight alpha, the way its pixels are stored: not turned by any orientation tag.
    /// </summary>
    public static Task<DecodedImage> DecodeStoredPixelsAsync(byte[] encoded) => Task.Run(async () =>
    {
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await stream.WriteAsync(encoded.AsBuffer());
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(),
                                                                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyToBuffer(pixels.AsBuffer());
        return new DecodedImage(pixels, bitmap.PixelWidth, bitmap.PixelHeight);
    });

    /// <summary>Shows a small encoded image such as a face thumbnail; call on the UI thread.</summary>
    public static async Task<ImageSource> FromEncodedAsync(byte[] encoded)
    {
        var bitmap = await Task.Run(async () =>
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await stream.WriteAsync(encoded.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        });
        return await ToImageSourceAsync(bitmap);
    }

    /// <summary>Shows an encoded photo made small (at most <paramref name="maxSize"/> on its long side), upright; call on the UI thread.</summary>
    public static async Task<ImageSource> FromEncodedAsync(byte[] encoded, uint maxSize)
    {
        var bitmap = await Task.Run(async () =>
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await stream.WriteAsync(encoded.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var scale = Math.Min(1.0, (double)maxSize / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            var transform = new BitmapTransform
            {
                ScaledWidth = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * scale)),
                ScaledHeight = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * scale)),
                InterpolationMode = BitmapInterpolationMode.Fant,
            };
            return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        }).WaitAsync(DecodeTimeout);
        return await ToImageSourceAsync(bitmap);
    }

    /// <summary>Shows decoded (possibly edited) pixels; call on the UI thread.</summary>
    public static async Task<ImageSource> ToImageSourceAsync(DecodedImage image)
    {
        var bitmap = await Task.Run(() =>
        {
            using var straight = SoftwareBitmap.CreateCopyFromBuffer(image.Pixels.AsBuffer(), BitmapPixelFormat.Bgra8, image.Width, image.Height, BitmapAlphaMode.Straight);
            return SoftwareBitmap.Convert(straight, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        });
        return await ToImageSourceAsync(bitmap);
    }

    private static async Task<SoftwareBitmap> DecodeBitmapAsync(string path, uint maxSize, BitmapAlphaMode alpha = BitmapAlphaMode.Premultiplied,
                                                                ColorManagementMode colours = ColorManagementMode.ColorManageToSRgb)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);

        // The scale is applied before the orientation, so it works on the stored (unrotated) size.
        var width = decoder.PixelWidth;
        var height = decoder.PixelHeight;
        var scale = Math.Min(1.0, (double)maxSize / Math.Max(width, height));
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)Math.Round(width * scale)),
            ScaledHeight = Math.Max(1, (uint)Math.Round(height * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };

        // Not disposed here: the image source keeps using the pixels after SetBitmapAsync.
        return await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            alpha,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            colours);
    }

    // ---- Letting go of pictures ----
    // A picture's pixels lie outside .NET (45 MB for one slide on a 4K display), and .NET sees only a tiny object: with
    // little else going on, no garbage collection came round and the pictures of a whole slideshow or of a long scroll
    // piled up (Lasse 2027-01-02: 4 GB). So .NET is told how much each one really holds, and the big ones are let go of
    // by hand the moment nothing shows them (Release).

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageSource, HeldPicture> s_held = new();
    private static long s_heldBytes;
    private static int s_heldCount;

    /// <summary>The decoded pictures in memory now: how many, and how much they hold.</summary>
    public static (int Count, long Bytes) HeldPictures => (Volatile.Read(ref s_heldCount), Interlocked.Read(ref s_heldBytes));

    /// <summary>Lets go of a picture at once. Only for one that nothing shows any more, or will show again. UI thread.</summary>
    public static void Release(ImageSource? picture)
    {
        if (picture is not SoftwareBitmapSource source)
            return;
        s_held.TryGetValue(source, out var held);
        s_held.Remove(source);
        try
        {
            source.Dispose();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            // Already gone.
        }
        held?.Free();
    }

    private sealed class HeldPicture
    {
        private readonly SoftwareBitmap _bitmap;
        private readonly long _bytes;
        private int _freed;

        public HeldPicture(SoftwareBitmap bitmap)
        {
            _bitmap = bitmap;
            _bytes = Math.Max(1, 4L * bitmap.PixelWidth * bitmap.PixelHeight);
            GC.AddMemoryPressure(_bytes);
            Interlocked.Add(ref s_heldBytes, _bytes);
            Interlocked.Increment(ref s_heldCount);
        }

        // The window may still be drawing its last frame with the pixels, so they go a moment later (not much later:
        // while an edit slider moves, each preview is a new picture).
        public async void Free()
        {
            Forget();
            GC.SuppressFinalize(this);
            await Task.Delay(500).ConfigureAwait(false);
            _bitmap.Dispose();
        }

        private void Forget()
        {
            if (Interlocked.Exchange(ref _freed, 1) != 0)
                return;
            GC.RemoveMemoryPressure(_bytes);
            Interlocked.Add(ref s_heldBytes, -_bytes);
            Interlocked.Decrement(ref s_heldCount);
        }

        ~HeldPicture() => Forget(); // the picture itself was collected
    }

    private static async Task<ImageSource> ToImageSourceAsync(SoftwareBitmap bitmap)
    {
        var source = new SoftwareBitmapSource();
        await source.SetBitmapAsync(bitmap);
        s_held.Add(source, new HeldPicture(bitmap));
        return source;
    }
}

/// <summary>Upright 8-bit BGRA pixels with straight alpha.</summary>
public sealed record DecodedImage(byte[] Pixels, int Width, int Height);

/// <summary>
/// Upright 8-bit BGRA pixels borrowed from a shared pool. <see cref="Pixels"/> may be longer than the
/// picture, so read it through <see cref="Span"/>, and dispose this to hand the memory back.
/// </summary>
public readonly struct PooledImage(byte[] pixels, int width, int height) : IDisposable
{
    public byte[] Pixels { get; } = pixels;
    public int Width { get; } = width;
    public int Height { get; } = height;

    public ReadOnlySpan<byte> Span => Pixels.AsSpan(0, Width * Height * 4);

    public void Dispose() => ArrayPool<byte>.Shared.Return(Pixels);
}
