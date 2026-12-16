using System.Numerics;
using Microsoft.Graphics.Canvas;
using PhotoGallery.Core.Slideshow;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace PhotoGallery.App.Video;

/// <summary>A decoded slide ready to draw: the picture as Win2D has it, and how to turn it upright.</summary>
/// <param name="Bitmap">The pixels as stored in the file (not yet turned).</param>
/// <param name="Upright">Turns the stored picture upright around its centre (the EXIF orientation).</param>
/// <param name="Width">The upright width in pixels of <paramref name="Bitmap"/>.</param>
public sealed record SlideImage(CanvasBitmap Bitmap, Matrix3x2 Upright, float Width, float Height) : IDisposable
{
    public void Dispose() => Bitmap.Dispose();
}

/// <summary>
/// Decodes the slides of a video with Windows' own codecs (the same the app shows photos with: JPEG, HEIC with the
/// extension, PNG, TIFF, …) at no more than the video's size, and keeps the last few so that two frames in a row
/// do not decode twice. A video file in a show is shown as its thumbnail until videos inside shows are supported.
/// </summary>
public sealed class SlideImages(CanvasDevice device, int maxWidth, int maxHeight) : IDisposable
{
    private const int Keep = 4;
    private readonly List<(string Path, SlideImage? Image)> _cache = [];

    public async Task<SlideImage?> GetAsync(Slide slide)
    {
        var at = _cache.FindIndex(c => c.Path == slide.Path);
        if (at >= 0)
        {
            var hit = _cache[at];
            _cache.RemoveAt(at);
            _cache.Add(hit); // the most recent last
            return hit.Image;
        }
        SlideImage? image = null;
        try
        {
            image = slide.IsVideo ? await ThumbnailAsync(slide.Path) : await DecodeAsync(slide.Path);
        }
        catch (Exception ex)
        {
            App.Trace($"video slide {Path.GetFileName(slide.Path)}: {ex.Message}");
        }
        _cache.Add((slide.Path, image));
        while (_cache.Count > Keep)
        {
            _cache[0].Image?.Dispose();
            _cache.RemoveAt(0);
        }
        return image;
    }

    private async Task<SlideImage> DecodeAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var orientation = 1;
        try
        {
            var props = await decoder.BitmapProperties.GetPropertiesAsync(["System.Photo.Orientation"]);
            if (props.TryGetValue("System.Photo.Orientation", out var value) && value.Value is ushort o && o is >= 1 and <= 8)
                orientation = o;
        }
        catch (Exception)
        {
            // no orientation: the picture is upright as stored
        }
        var turned = orientation >= 5;
        var uprightW = turned ? decoder.PixelHeight : decoder.PixelWidth;
        var uprightH = turned ? decoder.PixelWidth : decoder.PixelHeight;
        var scale = Math.Min(1.0, Math.Min(maxWidth / (double)uprightW, maxHeight / (double)uprightH));
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * scale)),
            ScaledHeight = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var software = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                                                                  ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        var bitmap = CanvasBitmap.CreateFromSoftwareBitmap(device, software);
        return new SlideImage(bitmap, UprightMatrix(orientation), turned ? software.PixelHeight : software.PixelWidth, turned ? software.PixelWidth : software.PixelHeight);
    }

    /// <summary>A still of a video file: a real frame from about a second in, else the shell thumbnail.</summary>
    private async Task<SlideImage> ThumbnailAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        try
        {
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(file);
            var props = clip.GetVideoEncodingProperties();
            var scale = Math.Min(1.0, Math.Min(maxWidth / (double)Math.Max(1u, props.Width), maxHeight / (double)Math.Max(1u, props.Height)));
            var w = Math.Max(2, (int)(props.Width * scale));
            var h = Math.Max(2, (int)(props.Height * scale));
            var composition = new Windows.Media.Editing.MediaComposition();
            composition.Clips.Add(clip);
            var at = TimeSpan.FromSeconds(Math.Min(1, clip.OriginalDuration.TotalSeconds / 2));
            using var frame = await composition.GetThumbnailAsync(at, w, h, Windows.Media.Editing.VideoFramePrecision.NearestFrame);
            var poster = await CanvasBitmap.LoadAsync(device, frame);
            return new SlideImage(poster, Matrix3x2.Identity, poster.SizeInPixels.Width, poster.SizeInPixels.Height);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"video still: frame of {path} failed ({ex.Message}), using the thumbnail");
        }
        using var thumb = await file.GetThumbnailAsync(ThumbnailMode.VideosView, (uint)Math.Max(maxWidth, maxHeight), ThumbnailOptions.ResizeThumbnail);
        var bitmap = await CanvasBitmap.LoadAsync(device, thumb);
        return new SlideImage(bitmap, Matrix3x2.Identity, bitmap.SizeInPixels.Width, bitmap.SizeInPixels.Height);
    }

    /// <summary>The turn that makes a picture stored with an EXIF orientation (1 to 8) upright, around its centre.</summary>
    public static Matrix3x2 UprightMatrix(int orientation) => orientation switch
    {
        2 => new Matrix3x2(-1, 0, 0, 1, 0, 0),
        3 => Matrix3x2.CreateRotation(MathF.PI),
        4 => new Matrix3x2(1, 0, 0, -1, 0, 0),
        5 => new Matrix3x2(0, 1, 1, 0, 0, 0),
        6 => Matrix3x2.CreateRotation(MathF.PI / 2),
        7 => new Matrix3x2(0, -1, -1, 0, 0, 0),
        8 => Matrix3x2.CreateRotation(-MathF.PI / 2),
        _ => Matrix3x2.Identity,
    };

    public void Dispose()
    {
        foreach (var (_, image) in _cache)
            image?.Dispose();
        _cache.Clear();
    }
}
