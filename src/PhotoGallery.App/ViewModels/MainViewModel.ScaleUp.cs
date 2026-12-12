using PhotoGallery.App.Imaging;
using PhotoGallery.Core.Housekeeping;
using PhotoGallery.Core.Editing;
using PhotoGallery.Core.Faces;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

// "Scale up" in the Edit pane (Lasse, 2026-12-01): the edited photo is made HD, 4K or 8K (by its long edge) with the
// photo upscaler 4xNomos8kDAT, or the Real-ESRGAN one the repair wizard uses for a blurry or compressed photo, and its faces are then drawn again with GFPGAN or RestoreFormer++
// (Settings › Editing), as the last step of Save. How much of each restored face is used is up to IdentityCheck.
public sealed partial class MainViewModel
{
    // Scale up takes a while on any PC, so the user is only asked when it will take really long.
    private static readonly TimeSpan SlowScaleUp = TimeSpan.FromMinutes(2);

    /// <summary>The model Scale up draws faces again with.</summary>
    public FaceRestoreKind FaceRestoreKind => _settings.FaceRestoreModel;

    public void SaveFaceRestoreKind(FaceRestoreKind kind)
    {
        _settings.FaceRestoreModel = kind;
        _settings.Save(SettingsPath);
    }

    private static string FaceRestoreModelFolder(FaceRestoreKind kind) => FaceRestoreModel.DefaultFolder(DataFolder, kind);

    public static bool IsFaceRestoreModelInstalled(FaceRestoreKind kind) => FaceRestoreModel.IsInstalled(FaceRestoreModelFolder(kind), kind);

    /// <summary>
    /// The upscaling model Scale up uses: the detail model (4xNomos8kDAT, Lasse, 2026-12-04). Of 14 photo models
    /// tried on portraits, fur, foliage, night shots, buildings and flowers it kept skin, hair and surfaces most real on
    /// all of them, so the kind of photo doesn't pick the model, only its state: a blurry or heavily compressed photo is
    /// done with <see cref="CleanupQuality"/> instead.
    /// </summary>
    public static UpscaleQuality ScaleUpQuality => UpscaleQuality.Detail;

    /// <summary>The model Scale up offers when the photo would take long: the photo model, several times faster.</summary>
    public static UpscaleQuality FasterQuality(UpscaleQuality quality) =>
        quality == UpscaleQuality.Detail ? UpscaleQuality.Photo : UpscaleQuality.Fast;

    /// <summary>
    /// The Real-ESRGAN model Scale up uses for a blurry or heavily compressed photo (<see cref="ScaleUp.NeedsCleanup"/>):
    /// the best one when it is there (or nothing is downloaded yet), the fast one when only that one is downloaded.
    /// </summary>
    private static UpscaleQuality CleanupQuality =>
        !IsUpscaleModelInstalled(UpscaleQuality.Best) && IsUpscaleModelInstalled(UpscaleQuality.Fast) ? UpscaleQuality.Fast : UpscaleQuality.Best;

    // The Nomos models sharpen the flaws of a blurry or heavily compressed photo, so they hand those to Real-ESRGAN.
    private static bool HandsOverRoughPhotos(UpscaleQuality quality) => quality is UpscaleQuality.Photo or UpscaleQuality.Detail;

    // The upscaling models Scale up needs with this model: the photo models also need the one for rough photos.
    private static UpscaleQuality[] UpscaleModelsFor(UpscaleQuality quality) =>
        HandsOverRoughPhotos(quality) ? [quality, CleanupQuality] : [quality];

    /// <summary>
    /// What Scale up still has to download (bytes): the upscaling models, and for the faces the face finder and
    /// the face restoration model chosen in Settings. 0 when everything is there.
    /// </summary>
    public long ScaleUpDownloadSize(UpscaleQuality quality) =>
        UpscaleModelsFor(quality).Where(q => !IsUpscaleModelInstalled(q)).Sum(UpscaleModel.DownloadSize)
        + (IsFaceModelInstalled ? 0 : FaceModel.DownloadSize)
        + (IsFaceRestoreModelInstalled(FaceRestoreKind) ? 0 : FaceRestoreModel.DownloadSize(FaceRestoreKind));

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
            foreach (var model in UpscaleModelsFor(quality).Where(q => !IsUpscaleModelInstalled(q)))
                await UpscaleModel.DownloadAsync(UpscaleModel.DefaultFolder(DataFolder, model), model, Part(UpscaleModel.DownloadSize(model)), cancellationToken: cancel);
            if (!IsFaceModelInstalled)
                await FaceModel.DownloadAsync(FaceModelFolder, Part(FaceModel.DownloadSize), cancellationToken: cancel);
            var kind = FaceRestoreKind;
            if (!IsFaceRestoreModelInstalled(kind))
                await FaceRestoreModel.DownloadAsync(FaceRestoreModelFolder(kind), kind, Part(FaceRestoreModel.DownloadSize(kind)), cancellationToken: cancel);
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
    /// The edited photo scaled up to <paramref name="target"/> with its faces restored, each as much as still looks
    /// like the person (<see cref="IdentityCheck"/>), or the photo as it is when it is already that large.
    /// <paramref name="path"/> is the photo's file, whose own faces in People don't count as the person's other photos.
    /// Throws <see cref="SlowUpscaleException"/> before starting when it would take long, unless
    /// <paramref name="evenIfSlow"/>. Runs on the calling thread (call it from a background one).
    /// </summary>
    private DecodedImage ScaleUpPhoto(string path, DecodedImage image, ScaleUpTarget target, UpscaleQuality quality, bool evenIfSlow,
                                      IProgress<double>? progress, IProgress<double>? faceProgress, CancellationToken cancellationToken = default)
    {
        if (ScaleUp.TargetSize(image.Width, image.Height, target) is not { } size)
            return image;
        // The photo model sharpens the flaws of a blurry or heavily compressed photo; Real-ESRGAN smooths them away.
        if (HandsOverRoughPhotos(quality) && IsUpscaleModelInstalled(CleanupQuality) && ScaleUp.NeedsCleanup(image.Pixels, image.Width, image.Height))
            quality = CleanupQuality;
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

        var kind = FaceRestoreKind;
        if (IsFaceRestoreModelInstalled(kind) && IsFaceModelInstalled)
        {
            // The faces are found on the edited photo (made smaller, as the People scan does), where the eyes and
            // mouth are where the upscaler kept them.
            var faces = FindFacePoints(image);
            if (faces.Count > 0)
            {
                var inPixels = faces.Select(f => (IReadOnlyList<(double X, double Y)>)f.Select(p => (p.X * size.Width, p.Y * size.Height)).ToList());
                // The people named on other photos, to check each restored face still looks like its person.
                var named = _index.GetAllFaces()
                                  .Where(f => f.Person is not null && !string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))
                                  .Select(f => (f.Person!, f.Embedding)).ToList();
                using var restorer = FaceRestorer.Load(FaceRestoreModel.ModelPath(FaceRestoreModelFolder(kind), kind), UpscaleOnProcessorOnly);
                faceProgress?.Report(0);
                FaceRestore.Apply(pixels, size.Width, size.Height, inPixels, (points, preview) =>
                {
                    lock (_beautyGate)
                    {
                        using var analyzer = _beautyAnalyzer.Use(() => FaceAnalyzer.Load(FaceModelFolder));
                        float[] Describe(FaceRestore.FacePatch patch) => analyzer.Model.Describe(patch.Pixels, patch.Width, patch.Height, patch.Points);
                        var before = Describe(preview(0));
                        return IdentityCheck.Choose(before, mix => Describe(preview(mix)), IdentityCheck.ReferencesFor(before, named));
                    }
                }, restorer.Restore, faceProgress, cancellationToken);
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
                using var analyzer = _beautyAnalyzer.Use(() => FaceAnalyzer.Load(FaceModelFolder));
                return analyzer.Model.Analyze(small, w, h).Where(f => f.Points.Count == 5).Select(f => f.Points).ToList();
            }
        }
        catch (Exception ex) when (ex is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or IOException)
        {
            return []; // the photo is still scaled up, only its faces stay as the upscaler drew them
        }
    }
}
