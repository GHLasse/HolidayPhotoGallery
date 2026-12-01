namespace PhotoGallery.Core.Editing;

/// <summary>The face restoration models "Scale up" can use (Settings › Editing).</summary>
public enum FaceRestoreKind
{
    /// <summary>GFPGAN 1.4: crisp, smooths skin a little. The default.</summary>
    Gfpgan,

    /// <summary>RestoreFormer++: often keeps skin and features more natural.</summary>
    RestoreFormer,
}

/// <summary>
/// The models behind the face step of "Scale up": GFPGAN 1.4 (Apache 2.0 licence; Xintao Wang and others, Tencent ARC)
/// and RestoreFormer++ (Apache 2.0 licence; Zhouxia Wang and others), in the ONNX versions FaceFusion publishes on
/// GitHub. The one in use is downloaded once (about 340 or 294 MB) into the app's data folder; after that it works
/// offline and no photo ever leaves the PC. Each takes one face, lined up on a 512 × 512 square (RGB from −1 to 1), and
/// gives back the same face with its detail drawn again (the first output).
/// </summary>
public static class FaceRestoreModel
{
    private const string Release = "https://github.com/facefusion/facefusion-assets/releases/download/models-3.0.0/";

    private sealed record Model(string Name, ModelFile File, long DownloadSize);

    private static Model Of(FaceRestoreKind kind) => kind switch
    {
        FaceRestoreKind.RestoreFormer => new("restoreformer_plus_plus",
            new("restoreformer_plus_plus.onnx", Release + "restoreformer_plus_plus.onnx",
                "164818b70d1745da4108a45c9263b05452236d14ac0ffab2202af0ac4a438195"),
            294_264_232),
        _ => new("gfpgan_1.4",
            new("gfpgan_1.4.onnx", Release + "gfpgan_1.4.onnx",
                "accc4757b26bdb89b32b4d3500d4f79c9dff97c1dd7c7104bf9dcb95e3311385"),
            340_299_087),
    };

    /// <summary>About how much is downloaded, to tell the user before they agree.</summary>
    public static long DownloadSize(FaceRestoreKind kind = FaceRestoreKind.Gfpgan) => Of(kind).DownloadSize;

    public static string DefaultFolder(string dataFolder, FaceRestoreKind kind = FaceRestoreKind.Gfpgan) =>
        Path.Combine(dataFolder, "Models", Of(kind).Name);

    public static string ModelPath(string folder, FaceRestoreKind kind = FaceRestoreKind.Gfpgan) => Path.Combine(folder, Of(kind).File.File);

    public static bool IsInstalled(string folder, FaceRestoreKind kind = FaceRestoreKind.Gfpgan) => ModelDownloader.IsInstalled(folder, [Of(kind).File]);

    /// <summary>Downloads the model; progress is a fraction from 0 to 1.</summary>
    /// <exception cref="HttpRequestException">No connection, the server refused, or the file is not the expected one.</exception>
    public static Task DownloadAsync(string folder, FaceRestoreKind kind = FaceRestoreKind.Gfpgan, IProgress<double>? progress = null,
                                     HttpMessageHandler? handler = null, CancellationToken cancellationToken = default) =>
        IsInstalled(folder, kind) ? Task.CompletedTask
            : ModelDownloader.DownloadAsync(folder, [Of(kind).File], Of(kind).DownloadSize, progress, handler, cancellationToken);
}
