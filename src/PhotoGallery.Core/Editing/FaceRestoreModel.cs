namespace PhotoGallery.Core.Editing;

/// <summary>
/// The model behind the face step of "Scale up": GFPGAN 1.4 (Apache 2.0 licence; Xintao Wang and others, Tencent ARC),
/// in the ONNX version FaceFusion publishes on GitHub. It is downloaded once (about 340 MB) into the app's data folder
/// when Scale up first restores faces; after that it works offline and no photo ever leaves the PC. It takes one face,
/// lined up on a 512 × 512 square (RGB from −1 to 1), and gives back the same face with its detail drawn again.
/// </summary>
public static class FaceRestoreModel
{
    public const string Name = "gfpgan_1.4";

    private const string File = "gfpgan_1.4.onnx";

    private static readonly ModelFile[] Files =
    [
        new(File, "https://github.com/facefusion/facefusion-assets/releases/download/models-3.0.0/" + File,
            "accc4757b26bdb89b32b4d3500d4f79c9dff97c1dd7c7104bf9dcb95e3311385"),
    ];

    /// <summary>About how much is downloaded, to tell the user before they agree.</summary>
    public const long DownloadSize = 340_299_087;

    public static string DefaultFolder(string dataFolder) => Path.Combine(dataFolder, "Models", Name);

    public static string ModelPath(string folder) => Path.Combine(folder, File);

    public static bool IsInstalled(string folder) => ModelDownloader.IsInstalled(folder, Files);

    /// <summary>Downloads the model; progress is a fraction from 0 to 1.</summary>
    /// <exception cref="HttpRequestException">No connection, the server refused, or the file is not the expected one.</exception>
    public static Task DownloadAsync(string folder, IProgress<double>? progress = null,
                                     HttpMessageHandler? handler = null, CancellationToken cancellationToken = default) =>
        IsInstalled(folder) ? Task.CompletedTask
            : ModelDownloader.DownloadAsync(folder, Files, DownloadSize, progress, handler, cancellationToken);
}
