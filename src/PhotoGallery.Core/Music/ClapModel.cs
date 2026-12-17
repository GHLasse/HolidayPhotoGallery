namespace PhotoGallery.Core.Music;

/// <summary>
/// The model that tells what mood a song has: the audio half of LAION's CLAP music model (CC0 licence; Wu, Chen et al.),
/// exported to ONNX with 8-bit weights (about 80 MB). Downloaded once into the app's data folder when the user agrees;
/// after that it runs on this PC and no music ever leaves it. It takes 10 seconds of mono 48 kHz sound and gives a
/// 512-number fingerprint that is compared with the fingerprints of mood phrases (<see cref="MoodSet"/>).
/// </summary>
public static class ClapModel
{
    public const string Name = "clap_music_audio_int8";

    /// <summary>The GitHub release that holds the model (uploaded by the project owner).</summary>
    public const string Url = "https://github.com/GHLasse/HolidayPhotoGallery/releases/download/clap-model-1/clap_music_audio_int8.onnx";

    public const string Sha256 = "c55e8c9a5c3c73fa4b534eb219ea939af31221a9faf9bb9f8f0cfe3490f1d074";

    public const long DownloadSize = 80_053_560;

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
