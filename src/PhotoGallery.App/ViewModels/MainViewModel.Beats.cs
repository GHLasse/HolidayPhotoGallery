using PhotoGallery.Core;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Music;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>
/// The beats of the user's own songs: the beat model (downloaded once when the user agrees) and the quiet background
/// job that finds each song's beats and bar starts, so slideshows can change photos in the song's rhythm.
/// </summary>
public sealed partial class MainViewModel
{
    // a property, not a field: static fields of the parts of this class start in file order, and DataFolder must exist first
    private static string BeatModelFolder => BeatModel.DefaultFolder(DataFolder);
    private bool _findingBeats;
    private bool _findBeatsAgain;
    private int _beatsDone;
    private int _beatsToDo;

    public static bool IsBeatModelInstalled => BeatModel.IsInstalled(BeatModelFolder);

    /// <summary>Downloads the beat model once (about 83 MB); progress is a fraction from 0 to 1. The search for beats starts when it is there.</summary>
    public async Task<bool> DownloadBeatModelAsync(IProgress<double>? shown = null, CancellationToken cancel = default)
    {
        try
        {
            await BeatModel.DownloadAsync(BeatModelFolder, shown, cancellationToken: cancel);
            _ = FindBeatsAsync();
            return true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return false; // stopped with Cancel: nothing went wrong
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            ErrorMessage = Tr("The AI model could not be downloaded ({0}). Check the internet connection and try again.", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Finds the beats of the songs in the music index that don't have them yet, quietly and one song at a time among
    /// the other background jobs. Does nothing until the beat model is installed.
    /// </summary>
    public async Task FindBeatsAsync()
    {
        if (!IsBeatModelInstalled || !MusicIndexHasFiles())
            return;
        if (_findingBeats)
        {
            _findBeatsAgain = true;
            return;
        }
        _findingBeats = true;
        try
        {
            do
            {
                _findBeatsAgain = false;
                if (await Task.Run(() => MusicIndex.GetWithoutBeats().Count) == 0)
                    break;
                // Loaded now, so a broken model shows before the first song; then held only for each song, so a job waiting
                // for its turn doesn't keep it in memory (MemoryPolicy).
                BeatFinder Load() => BeatFinder.Load(BeatModel.ModelPath(BeatModelFolder), ModelThreads.ForBackground);
                await Task.Run(() => _beatFinder.Use(Load).Dispose());
                await BeatScanner.ScanAsync(MusicIndex, (samples, token) =>
                    {
                        using var finder = _beatFinder.Use(Load);
                        return finder.Model.Analyze(samples, token);
                    }, new WindowsAudioDecoder(),
                    async () => await BackgroundTurnAsync(),
                    (n, total) =>
                    {
                        _beatsDone = n;
                        _beatsToDo = total;
                        ShowBackground("beats", ProgressLabel.Of(Tr("Finding beats"), n, total));
                    });
            }
            while (_findBeatsAgain);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException
                                       or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or OperationCanceledException)
        {
            App.Trace($"beats: {ex.Message}");
        }
        finally
        {
            _beatsDone = _beatsToDo = 0;
            ShowBackground("beats", null);
            _findingBeats = false;
        }
    }

    /// <summary>The line under the music folders: whether the beat finder is there and how many songs have their beats.</summary>
    public async Task<string> BeatStatusTextAsync()
    {
        if (!IsBeatModelInstalled)
            return Tr("Photos follow the beat of your own songs once the beat finder is installed.");
        if (_findingBeats && _beatsToDo > 0)
            return ProgressLabel.Of(Tr("Finding beats"), _beatsDone, _beatsToDo);
        var left = await Task.Run(() => MusicIndex.GetWithoutBeats().Count);
        return left == 0 ? Tr("Photos follow the beat of your songs.") : Tr("{0:N0} songs wait for their beats to be found.", left);
    }
}
