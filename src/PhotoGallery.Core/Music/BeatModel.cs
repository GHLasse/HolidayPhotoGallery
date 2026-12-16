namespace PhotoGallery.Core.Music;

/// <summary>
/// The model that finds a song's beats and bar starts: Beat This! (MIT licence; Francesco Foscarin, Jan Schlüter and
/// Gerhard Widmer, JKU Linz, ISMIR 2024), the "final0" weights, exported to ONNX. About 83 MB, downloaded once into
/// the app's data folder when the user agrees; after that it runs on this PC and no music ever leaves it. It takes the
/// log-mel picture of the song (<see cref="LogMelSpectrogram"/>, 50 frames a second) and gives, for every frame, how
/// likely a beat and a bar start are.
/// </summary>
public static class BeatModel
{
    public const string Name = "beat_this";

    /// <summary>The GitHub release that holds the exported model (uploaded by the project owner).</summary>
    public const string Url = "https://github.com/GHLasse/HolidayPhotoGallery/releases/download/beat-model-1/beat_this.onnx";

    public const string Sha256 = "b86cd4eb18bf3a2000c0bc8110912c9d0d82a0be922c464b8545bc8391d2317f";

    public const long DownloadSize = 83_077_774;

    private static readonly ModelFile[] Files = [new(Name + ".onnx", Url, Sha256)];

    public static string DefaultFolder(string dataFolder) => Path.Combine(dataFolder, "Models", Name);

    public static string ModelPath(string folder) => Path.Combine(folder, Files[0].File);

    public static bool IsInstalled(string folder) => ModelDownloader.IsInstalled(folder, Files);

    /// <summary>Downloads the model; progress is a fraction from 0 to 1.</summary>
    /// <exception cref="HttpRequestException">No connection, the server refused, or the file is not the expected one.</exception>
    public static Task DownloadAsync(string folder, IProgress<double>? progress = null,
                                     HttpMessageHandler? handler = null, CancellationToken cancellationToken = default) =>
        IsInstalled(folder) ? Task.CompletedTask
            : ModelDownloader.DownloadAsync(folder, Files, DownloadSize, progress, handler, cancellationToken);
}
