using System.IO.Compression;

namespace PhotoGallery.Core.Editing;

/// <summary>The models for scaling a picture up 4×.</summary>
public enum UpscaleQuality
{
    /// <summary>realesr-general-x4v3: small (about 5 MB) and quick, a little softer.</summary>
    Fast,

    /// <summary>RealESRGAN_x4plus: about 62 MB and roughly ten times slower, the sharpest result.</summary>
    Best,

    /// <summary>
    /// 4xNomosWebPhoto (RealPLKSR, about 30 MB): trained on photos, keeps skin, hair and grass looking real where
    /// Real-ESRGAN paints them smooth, but sharpens the flaws of an already blurry or heavily compressed picture;
    /// see <see cref="ScaleUp.NeedsCleanup"/>. Scale up's faster model.
    /// </summary>
    Photo,

    /// <summary>
    /// 4xNomos8kSCSRFormer (SRFormer, about 100 MB, roughly three times slower than <see cref="Photo"/>): trained on
    /// sharp photos, keeps pores, freckles and fine lines on skin and turns night noise into fine grain where the
    /// others paint it smooth or into blotches. Scale up's model for sharp photos (Lasse, 2026-12-03); like
    /// <see cref="Photo"/>, it sharpens the flaws of a blurry or heavily compressed picture.
    /// </summary>
    Detail,
}

/// <summary>
/// The Real-ESRGAN models (BSD 3-clause licence), converted to ONNX by Qualcomm AI Hub, and 4xNomosWebPhoto by
/// 4xNomos8kSCSRFormer by Philip Hofmann (CC BY 4.0, credited in Settings › Info and the README) from his GitHub releases. They are downloaded
/// once into the app's data folder, the fast one when it is first needed and the best one only when the user
/// asks for it; after that, upscaling works offline and no photo ever leaves the PC. Both take 128 × 128
/// pixel tiles (RGB from 0 to 1) and give back 512 × 512.
/// </summary>
public static class UpscaleModel
{
    // A fixed release, so the files always match their checksums.
    private const string BaseUrl = "https://qaihub-public-assets.s3.us-west-2.amazonaws.com/qai-hub-models/models/";
    private const string Release = "/releases/v0.64.0/";

    public const int Tile = 128;
    public const int Scale = 4;

    // Zipped: the Real-ESRGAN models come as a zip of the model and its weights (".data"); the Nomos ones are one plain file.
    private sealed record Model(string Name, ModelFile Zip, long DownloadSize, bool Zipped = true);

    private static Model Of(UpscaleQuality quality) => quality switch
    {
        UpscaleQuality.Detail => new("4xNomos8kSCSRFormer",
            new("4xNomos8kSCSRFormer.onnx",
                "https://github.com/Phhofm/models/releases/download/4xNomos8kSCSRFormer/4xNomos8kSCSRFormer_fp32_opset17.onnx",
                "1ed916556ecdadaec96b15e7e23be43b33c1644c762c749eb796c7f23f526f49"),
            100_008_680, Zipped: false),
        UpscaleQuality.Photo => new("4xNomosWebPhoto_RealPLKSR",
            new("4xNomosWebPhoto_RealPLKSR.onnx",
                "https://github.com/Phhofm/models/releases/download/4xNomosWebPhoto_RealPLKSR/4xNomosWebPhoto_RealPLKSR_fp32_opset17.onnx",
                "146669e66cd3b22a4b97b0cf83f9bb2bcf20cd4ffd51fe76f91b95a4a8002df6"),
            29_805_849, Zipped: false),
        UpscaleQuality.Best => new("real_esrgan_x4plus",
            new("real_esrgan_x4plus.zip", BaseUrl + "real_esrgan_x4plus" + Release + "real_esrgan_x4plus-onnx-float.zip",
                "05aa31323c6a7e831493171cac970e398697709cae7e7ae8e0760e6da4d64ca4"),
            62_174_027),
        _ => new("real_esrgan_general_x4v3",
            new("real_esrgan_general_x4v3.zip", BaseUrl + "real_esrgan_general_x4v3" + Release + "real_esrgan_general_x4v3-onnx-float.zip",
                "fc094329b24a00c936ebc1cc4c51bc59633e7dc36f4a553344342171cbd3c7cf"),
            4_540_895),
    };

    /// <summary>About how much is downloaded, to tell the user before they agree.</summary>
    public static long DownloadSize(UpscaleQuality quality) => Of(quality).DownloadSize;

    public static string DefaultFolder(string dataFolder, UpscaleQuality quality) => Path.Combine(dataFolder, "Models", Of(quality).Name);

    /// <summary>The model file in <paramref name="folder"/>; a Real-ESRGAN model's weights are in a ".data" file next to it.</summary>
    public static string ModelPath(string folder, UpscaleQuality quality) => Path.Combine(folder, Of(quality).Name + ".onnx");

    public static bool IsInstalled(string folder, UpscaleQuality quality)
    {
        var model = ModelPath(folder, quality);
        return File.Exists(model) && (!Of(quality).Zipped || File.Exists(Path.ChangeExtension(model, ".data")));
    }

    /// <summary>Downloads the model and unpacks it; progress is a fraction from 0 to 1.</summary>
    /// <exception cref="HttpRequestException">No connection, the server refused, or the file is not the expected one.</exception>
    public static async Task DownloadAsync(string folder, UpscaleQuality quality, IProgress<double>? progress = null,
                                           HttpMessageHandler? handler = null, CancellationToken cancellationToken = default)
    {
        if (IsInstalled(folder, quality))
            return;
        var model = Of(quality);
        await ModelDownloader.DownloadAsync(folder, [model.Zip], model.DownloadSize, progress, handler, cancellationToken).ConfigureAwait(false);
        if (!model.Zipped)
            return;
        var zipPath = Path.Combine(folder, model.Zip.File);
        Unpack(zipPath, folder);
        File.Delete(zipPath);
    }

    // The zip holds one folder with the model, its weights and a description; only the first two are kept.
    private static void Unpack(string zipPath, string folder)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (Path.GetExtension(entry.Name) is not (".onnx" or ".data"))
                continue;
            var target = Path.Combine(folder, entry.Name);
            entry.ExtractToFile(target + ".part", overwrite: true);
            File.Move(target + ".part", target, overwrite: true);
        }
    }
}
