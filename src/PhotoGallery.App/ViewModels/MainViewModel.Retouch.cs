using PhotoGallery.App.Imaging;
using PhotoGallery.Core.Housekeeping;
using PhotoGallery.Core.Editing;
using PhotoGallery.Core.Faces;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

// The magic eraser's model (E-11): downloaded once when the eraser is first chosen, loaded when needed and kept until
// it has gone unused for some minutes (MemoryPolicy), on the graphics card unless Settings › Editing says the processor only.
public sealed partial class MainViewModel
{
    private static readonly string EraseModelFolder = EraseModel.DefaultFolder(DataFolder);
    private readonly KeptModel<Eraser> _eraser = new("magic eraser");

    public static bool IsEraseModelInstalled => EraseModel.IsInstalled(EraseModelFolder);

    /// <summary>Downloads the eraser model once (about 210 MB), showing progress in the filter row.</summary>
    public async Task<bool> DownloadEraseModelAsync()
    {
        IsBusy = true;
        try
        {
            var progress = new Progress<double>(p => StatusText = Tr("Downloading the magic eraser… {0:P0}", p));
            await EraseModel.DownloadAsync(EraseModelFolder, progress);
            StatusText = "";
            Inform(Tr("The magic eraser is ready."));
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or TaskCanceledException)
        {
            ErrorMessage = Tr("The AI model could not be downloaded ({0}). Check the internet connection and try again.", ex.Message);
            StatusText = "";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// The eraser, loaded if it isn't (call it off the UI thread: loading takes a moment). It stays loaded until the
    /// lease is disposed.
    /// </summary>
    public KeptModel<Eraser>.Lease UseEraser() =>
        _eraser.Use(() => Eraser.Load(EraseModel.ModelPath(EraseModelFolder), UpscaleOnProcessorOnly));

    // ---- Beauty look (E-10) ----

    private readonly Lock _beautyGate = new();
    private readonly KeptModel<FaceAnalyzer> _beautyAnalyzer = new("faces for edits");

    public BeautyParts BeautyParts => _settings.BeautyParts;

    public IReadOnlyList<string> PinnedLooks => _settings.PinnedLooks;

    public void SavePinnedLooks(IEnumerable<string> keys)
    {
        _settings.PinnedLooks = keys.Distinct().ToList();
        _settings.Save(SettingsPath);
    }

    /// <summary>Whether an Edit pane section was left open or folded away; null when it was never changed.</summary>
    public bool? EditSectionOpen(string key) => _settings.EditSectionsOpen.TryGetValue(key, out var open) ? open : null;

    public void SaveEditSectionOpen(string key, bool open)
    {
        _settings.EditSectionsOpen[key] = open;
        _settings.Save(SettingsPath);
    }

    public void SaveBeautyParts(BeautyParts parts)
    {
        _settings.BeautyParts = parts;
        _settings.Save(SettingsPath);
    }

    /// <summary>
    /// The faces on the shown photo for the Beauty look and Find red eyes, as fractions of the upright photo. With the
    /// face detector's model, the faces the People scan already found are only looked at closely for their eyes and
    /// mouth, which is quick even on a group photo; a photo not scanned yet is searched as a whole. Without the model,
    /// the faces the index knows are used as they are.
    /// </summary>
    public async Task<IReadOnlyList<BeautyFace>> FindBeautyFacesAsync(PhotoItemViewModel item, DecodedImage pixels)
    {
        var orientation = item.Photo.Orientation;
        var known = await GetFacesAsync(item.Path);
        if (IsFaceModelInstalled)
        {
            try
            {
                var found = await Task.Run(() =>
                {
                    if (known.Count > 0)
                    {
                        lock (_beautyGate)
                        {
                            using var analyzer = _beautyAnalyzer.Use(() => FaceAnalyzer.Load(FaceModelFolder));
                            var located = analyzer.Model.Locate(pixels.Pixels, pixels.Width, pixels.Height, known.Select(f => f.Box.ToUpright(orientation)));
                            if (located.Count > 0)
                                return (IReadOnlyList<BeautyFace>)located.Select(f => new BeautyFace(f.Box, f.Points)).ToList();
                        }
                    }
                    var scale = Math.Min(1.0, (double)FaceAnalyzer.ImageSize / Math.Max(pixels.Width, pixels.Height));
                    var (w, h) = (Math.Max(1, (int)Math.Round(pixels.Width * scale)), Math.Max(1, (int)Math.Round(pixels.Height * scale)));
                    var small = scale < 1 ? ImageMath.Resize(pixels.Pixels, pixels.Width, pixels.Height, w, h) : pixels.Pixels;
                    lock (_beautyGate)
                    {
                        using var analyzer = _beautyAnalyzer.Use(() => FaceAnalyzer.Load(FaceModelFolder));
                        return (IReadOnlyList<BeautyFace>)analyzer.Model.Analyze(small, w, h)
                            .Select(f => f.Points.Count == 5 ? new BeautyFace(f.Box, f.Points) : BeautyFace.FromBox(f.Box)).ToList();
                    }
                });
                if (found.Count > 0)
                    return found;
            }
            catch (Exception ex) when (ex is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or IOException)
            {
                // The faces the index knows are used instead.
            }
        }
        return known.Where(f => !f.Ignored).Select(f => BeautyFace.FromBox(f.Box.ToUpright(orientation))).ToList();
    }
}
