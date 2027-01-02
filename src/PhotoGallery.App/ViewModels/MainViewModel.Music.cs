using PhotoGallery.Core.Library;
using PhotoGallery.Core.Music;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>
/// The user's own music for slideshows: the folders chosen in Settings › App and the music index a quiet
/// background job keeps up to date. Music files are only read, never changed; the index is a cache that can be
/// deleted at any time.
/// </summary>
public sealed partial class MainViewModel
{
    private static readonly string MusicIndexPath = Path.Combine(DataFolder, "music.db");
    private MusicIndex? _musicIndex;
    private bool _scanningMusic;
    private bool _scanMusicAgain;
    private bool _measuringLoudness;
    private bool _measureLoudnessAgain;
    private int _musicRead;
    private int _musicToRead;

    /// <summary>The music index, opened the first time it is needed.</summary>
    internal MusicIndex MusicIndex => _musicIndex ??= new MusicIndex(MusicIndexPath);

    /// <summary>The slideshow music from the user's folders, for the player and the choice of songs.</summary>
    public IMusicSource MusicLibrary => new MusicLibrarySource(MusicIndex);

    public IReadOnlyList<string> MusicFolders => _settings.MusicFolders;

    /// <summary>Adds a folder with music and scans it. Returns false when it is already chosen (or lies inside a chosen one).</summary>
    public bool AddMusicFolder(string folder)
    {
        folder = Path.GetFullPath(folder).TrimEnd('\\', '/');
        if (_settings.MusicFolders.Any(f => IsMusicFolderInside(folder, f)))
            return false;
        // A chosen folder inside the new one is covered by it now.
        _settings.MusicFolders.RemoveAll(f => IsMusicFolderInside(f, folder));
        _settings.MusicFolders.Add(folder);
        _settings.Save(SettingsPath);
        _ = ScanMusicAsync();
        return true;
    }

    /// <summary>Stops using a folder: its songs leave the index at once, the files stay where they are.</summary>
    public void RemoveMusicFolder(string folder)
    {
        if (_settings.MusicFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)) == 0)
            return;
        _settings.Save(SettingsPath);
        _ = ScanMusicAsync();
    }

    private static bool IsMusicFolderInside(string folder, string parent) =>
        string.Equals(folder, parent, StringComparison.OrdinalIgnoreCase)
        || folder.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Measures how loud the user's new songs are, silently and one at a time among the other background jobs.</summary>
    private async Task MeasureLoudnessAsync()
    {
        if (_measuringLoudness)
        {
            _measureLoudnessAgain = true;
            return;
        }
        _measuringLoudness = true;
        try
        {
            do
            {
                _measureLoudnessAgain = false;
                await LoudnessScanner.ScanAsync(MusicIndex, Video.PcmDecoder.DecodeAsync, async () => await BackgroundTurnAsync());
            }
            while (_measureLoudnessAgain);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            App.Trace($"music loudness: {ex.Message}");
        }
        finally
        {
            _measuringLoudness = false;
        }
    }

    /// <summary>
    /// Brings the music index in line with the chosen folders, quietly and one file at a time among the other
    /// background jobs. Called after folders change, from "Scan now" and with the other background jobs.
    /// </summary>
    public async Task ScanMusicAsync()
    {
        if (_scanningMusic)
        {
            _scanMusicAgain = true; // folders changed while scanning: once more when done
            return;
        }
        _scanningMusic = true;
        try
        {
            do
            {
                _scanMusicAgain = false;
                var roots = _settings.MusicFolders.ToList();
                if (roots.Count == 0 && !MusicIndexHasFiles())
                    break;
                await MusicScanner.ScanAsync(MusicIndex, roots,
                    async () => await BackgroundTurnAsync(),
                    (n, total) =>
                    {
                        _musicRead = n;
                        _musicToRead = total;
                        ShowBackground("music", ProgressLabel.Of(Tr("Reading music"), n, total));
                    });
            }
            while (_scanMusicAgain);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            App.Trace($"music scan: {ex.Message}");
        }
        finally
        {
            _musicRead = _musicToRead = 0;
            ShowBackground("music", null);
            _scanningMusic = false;
        }
        _ = MeasureLoudnessAsync(); // how loud new songs are
        _ = FindBeatsAsync(); // the beats of new songs, once the beat finder is installed
        _ = FindMoodsAsync(); // and their moods, once the mood model is installed
    }

    private bool MusicIndexHasFiles() => File.Exists(MusicIndexPath) && MusicIndex.GetCounts().Total > 0;

    /// <summary>The status line in Settings: how far the scan has got, or how many songs there are.</summary>
    public async Task<string> MusicStatusTextAsync()
    {
        if (_settings.MusicFolders.Count == 0)
            return Tr("No music folder chosen yet.");
        if (_scanningMusic && _musicToRead > 0)
            return ProgressLabel.Of(Tr("Reading music"), _musicRead, _musicToRead);
        var done = await Task.Run(() => MusicIndex.GetCounts());
        return done.LeftOut == 0
            ? Tr("{0:N0} songs found.", done.Usable)
            : Tr("{0:N0} songs found. {1:N0} files left out (podcasts, audiobooks, very short or long files, one-star songs).", done.Usable, done.LeftOut);
    }
}
