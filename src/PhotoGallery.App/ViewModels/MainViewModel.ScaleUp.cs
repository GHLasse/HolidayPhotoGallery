using PhotoGallery.App.Imaging;
using PhotoGallery.Core.Editing;
using PhotoGallery.Core.Faces;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

// "Scale up" in the Edit pane (Lasse, 2026-12-01): the edited photo is made HD, 4K or 8K (by its long edge) with the
// Real-ESRGAN upscaler the repair wizard uses, and its faces are then drawn again with GFPGAN, as the last step of Save.
public sealed partial class MainViewModel
{
    // Scale up takes a while on any PC, so the user is only asked when it will take really long.
    private static readonly TimeSpan SlowScaleUp = TimeSpan.FromMinutes(2);

    private static string FaceRestoreModelFolder => FaceRestoreModel.DefaultFolder(DataFolder);

    public static bool IsFaceRestoreModelInstalled => FaceRestoreModel.IsInstalled(FaceRestoreModelFolder);

    /// <summary>
    /// The upscaling model Scale up uses: the best one when it is there (or nothing is downloaded yet), the fast one
    /// when only that one is downloaded.
    /// </summary>
    public static UpscaleQuality ScaleUpQuality =>
        !IsUpscaleModelInstalled(UpscaleQuality.Best) && IsUpscaleModelInstalled(UpscaleQuality.Fast) ? UpscaleQuality.Fast : UpscaleQuality.Best;

    /// <summary>
    /// What Scale up still has to download (bytes): the upscaling model, and for the faces the face finder and
    /// GFPGAN. 0 when everything is there.
    /// </summary>
    public static long ScaleUpDownloadSize(UpscaleQuality quality) =>
        (IsUpscaleModelInstalled(quality) ? 0 : UpscaleModel.DownloadSize(quality))
        + (IsFaceModelInstalled ? 0 : FaceModel.DownloadSize)
        + (IsFaceRestoreModelInstalled ? 0 : FaceRestoreModel.DownloadSize);

    /// <summary>
    /// Downloads the models Scale up still needs, one after the other; progress is a fraction of all of them.
    /// False when one failed (the error is shown) or the download was cancelled.
    /// </summary>
    public async Task<bool> DownloadScaleUpModelsAsync(UpscaleQuality quality, IProgress<double>? progress, CancellationToken cancel = default)
    {
        var total = (double)Math.Max(1, ScaleUpDownloadSize(quality));
        var done = 0L;
        IProgress<double> Part(long size)
        {
            var before = done;
            done += size;
            return new Progress<double>(p => progress?.Report((before + p * size) / total));
        }
        try
        {
            if (!IsUpscaleModelInstalled(quality))
            {
                var size = UpscaleModel.DownloadSize(quality);
                await UpscaleModel.DownloadAsync(UpscaleModel.DefaultFolder(DataFolder, quality), quality, Part(size), cancellationToken: cancel);
            }
            if (!IsFaceModelInstalled)
                await FaceModel.DownloadAsync(FaceModelFolder, Part(FaceModel.DownloadSize), cancellationToken: cancel);
            if (!IsFaceRestoreModelInstalled)
                await FaceRestoreModel.DownloadAsync(FaceRestoreModelFolder, Part(FaceRestoreModel.DownloadSize), cancellationToken: cancel);
            return true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException
                                       or InvalidDataException)
        {
            ErrorMessage = Tr("The AI model could not be downloaded ({0}). Check the internet connection and try again.", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// The edited photo scaled up to <paramref name="target"/> with its faces restored (<paramref name="faceStrength"/>
    /// 0 to 100; 0 leaves them as the upscaler drew them), or the photo as it is when it is already that large.
    /// Throws <see cref="SlowUpscaleException"/> before starting when it would take long, unless
    /// <paramref name="evenIfSlow"/>. Runs on the calling thread (call it from a background one).
    /// </summary>
    private DecodedImage ScaleUpPhoto(DecodedImage image, ScaleUpTarget target, UpscaleQuality quality, int faceStrength, bool evenIfSlow,
                                      IProgress<double>? progress, IProgress<double>? faceProgress, CancellationToken cancellationToken = default)
    {
        if (ScaleUp.TargetSize(image.Width, image.Height, target) is not { } size)
            return image;
        byte[] pixels;
        using (var upscaler = Upscaler.Load(UpscaleModel.ModelPath(UpscaleModel.DefaultFolder(DataFolder, quality), quality), UpscaleOnProcessorOnly))
        {
            var tiles = ScaleUp.Bands(image.Width, image.Height).Sum(b => Upscaler.TileCount(image.Width, b.Rows));
            var estimate = upscaler.TimeTile() * tiles;
            if (estimate > SlowScaleUp && !evenIfSlow)
                throw new SlowUpscaleException(estimate, upscaler.OnGraphicsCard);
            pixels = ScaleUp.Apply(image.Pixels, image.Width, image.Height, size.Width, size.Height,
                                   (bgra, width, height, p, token) => upscaler.Upscale(bgra, width, height, p, token),
                                   progress, cancellationToken);
        }

        if (faceStrength > 0 && IsFaceRestoreModelInstalled)
        {
            // The faces are found on the edited photo (made smaller, as the People scan does), where the eyes and
            // mouth are where the upscaler kept them.
            var faces = FindFacePoints(image);
            if (faces.Count > 0)
            {
                var inPixels = faces.Select(f => (IReadOnlyList<(double X, double Y)>)f.Select(p => (p.X * size.Width, p.Y * size.Height)).ToList());
                using var restorer = FaceRestorer.Load(FaceRestoreModel.ModelPath(FaceRestoreModelFolder), UpscaleOnProcessorOnly);
                faceProgress?.Report(0);
                FaceRestore.Apply(pixels, size.Width, size.Height, inPixels, faceStrength, restorer.Restore, faceProgress, cancellationToken);
            }
        }
        return new DecodedImage(pixels, size.Width, size.Height);
    }

    /// <summary>The eyes, nose and mouth corners of each face on the photo, as fractions; none without the face models.</summary>
    private List<IReadOnlyList<(double X, double Y)>> FindFacePoints(DecodedImage image)
    {
        if (!IsFaceModelInstalled)
            return [];
        try
        {
            var scale = Math.Min(1.0, (double)FaceAnalyzer.ImageSize / Math.Max(image.Width, image.Height));
            var (w, h) = (Math.Max(1, (int)Math.Round(image.Width * scale)), Math.Max(1, (int)Math.Round(image.Height * scale)));
            var small = scale < 1 ? ImageMath.Resize(image.Pixels, image.Width, image.Height, w, h) : image.Pixels;
            lock (_beautyGate)
            {
                _beautyAnalyzer ??= FaceAnalyzer.Load(FaceModelFolder);
                return _beautyAnalyzer.Analyze(small, w, h).Where(f => f.Points.Count == 5).Select(f => f.Points).ToList();
            }
        }
        catch (Exception ex) when (ex is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or IOException)
        {
            return []; // the photo is still scaled up, only its faces stay as the upscaler drew them
        }
    }
}
