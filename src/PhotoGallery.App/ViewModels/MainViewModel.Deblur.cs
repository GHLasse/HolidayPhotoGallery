using PhotoGallery.App.Imaging;
using PhotoGallery.Core.Housekeeping;
using PhotoGallery.Core.Editing;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>A photo at full size as Save reads it, and the same photo with the model's blur taken out (E-17).</summary>
public sealed record DeblurredPhoto(DecodedImage Blurry, byte[] Sharp);

// Blur removal (E-17), built like noise reduction: the model is downloaded once when "Remove blur" is first moved,
// loaded when needed and kept until it has gone unused for some minutes (MemoryPolicy), on the graphics card unless
// Settings › Editing says the processor only. The model's work on a photo is kept until the edit ends, so the slider,
// the preview and Save all use the one run.
public sealed partial class MainViewModel
{
    private static readonly string DeblurModelFolder = DeblurModel.DefaultFolder(DataFolder);
    private readonly Lock _deblurrerGate = new();
    private readonly KeptModel<Deblurrer> _deblurrer = new("blur removal");
    // A graphics driver can end the app inside DirectML; then the processor does the work from the next start on.
    private static GraphicsCardGuard DeblurGuard => new(Path.Combine(DataFolder, "Models"), DeblurModel.Name);
    private (string Path, DateTime Written, Task<DeblurredPhoto> Work, CancellationTokenSource Cancel)? _deblurring;

    public static bool IsDeblurModelInstalled => DeblurModel.IsInstalled(DeblurModelFolder);

    /// <summary>Downloads the blur removal model once (about 92 MB), showing progress in the filter row.</summary>
    /// <remarks>The Edit pane passes its own progress (shown beside the slider) and a token its Cancel link stops.</remarks>
    public async Task<bool> DownloadDeblurModelAsync(IProgress<double>? shown = null, CancellationToken cancel = default)
    {
        IsBusy = true;
        try
        {
            var progress = shown ?? new Progress<double>(p => StatusText = Tr("Downloading blur removal… {0:P0}", p));
            await DeblurModel.DownloadAsync(DeblurModelFolder, progress, cancellationToken: cancel);
            StatusText = "";
            return true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            StatusText = ""; // stopped with Cancel: nothing went wrong
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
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

    // Loaded if it isn't, and kept until the lease is disposed (then some minutes more, MemoryPolicy).
    private KeptModel<Deblurrer>.Lease UseDeblurrer() => _deblurrer.Use(() =>
    {
        var processorOnly = UpscaleOnProcessorOnly || DeblurGuard.EndedTheAppBefore;
        using (processorOnly ? null : DeblurGuard.Running())
            return Deblurrer.Load(DeblurModel.ModelPath(DeblurModelFolder), processorOnly);
    });

    /// <summary>
    /// The photo with its blur taken out by the model, worked out once per photo (a run already going for it is
    /// joined). It reads the photo the way Save does, in its own colours. Progress is a fraction from 0 to 1.
    /// </summary>
    public Task<DeblurredPhoto> DeblurAsync(string path, IProgress<double>? progress = null)
    {
        var written = File.GetLastWriteTimeUtc(path);
        if (_deblurring is { } running && running.Path == path && running.Written == written && !running.Work.IsFaulted && !running.Work.IsCanceled)
            return running.Work;
        ForgetDeblurred();
        var cancel = new CancellationTokenSource();
        var work = Task.Run(async () =>
        {
            var colourProfile = _photoEditor is null ? false
                : (await _photoEditor.InspectAsync(path, Path.GetExtension(path), cancel.Token)).ColourProfile;
            var blurry = await ImageLoader.DecodePixelsAsync(path, uint.MaxValue, keepColours: colourProfile);
            cancel.Token.ThrowIfCancellationRequested();
            using var deblurrer = UseDeblurrer();
            byte[] sharp;
            // One run at a time: DirectML can't take two at once on one model (a run being stopped ends at its next tile).
            lock (_deblurrerGate)
            {
                using (deblurrer.Model.OnGraphicsCard ? DeblurGuard.Running() : null)
                    sharp = deblurrer.Model.DeblurPhoto(blurry.Pixels, blurry.Width, blurry.Height, progress, cancel.Token);
            }
            return new DeblurredPhoto(blurry, sharp);
        });
        _deblurring = (path, written, work, cancel);
        return work;
    }

    /// <summary>Stops a run still going and lets go of the last one (their pictures are large).</summary>
    public void ForgetDeblurred()
    {
        if (_deblurring is { } old)
            old.Cancel.Cancel();
        _deblurring = null;
    }
}
