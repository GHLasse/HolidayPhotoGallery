using PhotoGallery.Core.Editing;
using PhotoGallery.Core.Faces;
using PhotoGallery.Core.Music;
using PhotoGallery.Core.Tagging;

namespace PhotoGallery.Core.Setup;

/// <summary>Which models each <see cref="AiLevel"/> downloads ahead of use.</summary>
public static class ModelPlan
{
    /// <param name="ownMusic">The user's own music is used in slideshows: its beat and mood models are needed too.</param>
    public static IReadOnlyList<ModelDownload> For(AiLevel level, bool ownMusic, string dataFolder)
    {
        if (level == AiLevel.Off)
        {
            return [];
        }

        var faces = FaceModel.DefaultFolder(dataFolder);
        var people = new ModelDownload(FaceModel.Name, FaceModel.DownloadSize, () => FaceModel.IsInstalled(faces),
            (progress, cancel) => FaceModel.DownloadAsync(faces, progress, cancellationToken: cancel));
        if (level == AiLevel.Light)
        {
            return [people];
        }

        var tags = TagModel.DefaultFolder(dataFolder);
        var restore = FaceRestoreModel.DefaultFolder(dataFolder);
        var erase = EraseModel.DefaultFolder(dataFolder);
        var deblur = DeblurModel.DefaultFolder(dataFolder);
        var denoise = DenoiseModel.DefaultFolder(dataFolder);
        List<ModelDownload> models =
        [
            people,
            new(TagModel.Name, TagModel.DownloadSize, () => TagModel.IsInstalled(tags),
                (progress, cancel) => TagModel.DownloadAsync(tags, progress, cancellationToken: cancel)),
            new("face-restore", FaceRestoreModel.DownloadSize(), () => FaceRestoreModel.IsInstalled(restore),
                (progress, cancel) => FaceRestoreModel.DownloadAsync(restore, progress: progress, cancellationToken: cancel)),
            new(EraseModel.Name, EraseModel.DownloadSize, () => EraseModel.IsInstalled(erase),
                (progress, cancel) => EraseModel.DownloadAsync(erase, progress, cancellationToken: cancel)),
            new(DeblurModel.Name, DeblurModel.DownloadSize, () => DeblurModel.IsInstalled(deblur),
                (progress, cancel) => DeblurModel.DownloadAsync(deblur, progress, cancellationToken: cancel)),
            new(DenoiseModel.Name, DenoiseModel.DownloadSize, () => DenoiseModel.IsInstalled(denoise),
                (progress, cancel) => DenoiseModel.DownloadAsync(denoise, progress, cancellationToken: cancel)),
            Upscaler(UpscaleQuality.Detail, dataFolder),
            Upscaler(UpscaleQuality.Best, dataFolder),
        ];

        if (ownMusic)
        {
            var beat = BeatModel.DefaultFolder(dataFolder);
            var clap = ClapModel.DefaultFolder(dataFolder);
            models.Add(new(BeatModel.Name, BeatModel.DownloadSize, () => BeatModel.IsInstalled(beat),
                (progress, cancel) => BeatModel.DownloadAsync(beat, progress, cancellationToken: cancel)));
            models.Add(new(ClapModel.Name, ClapModel.DownloadSize, () => ClapModel.IsInstalled(clap),
                (progress, cancel) => ClapModel.DownloadAsync(clap, progress, cancellationToken: cancel)));
        }

        return models;
    }

    private static ModelDownload Upscaler(UpscaleQuality quality, string dataFolder)
    {
        var folder = UpscaleModel.DefaultFolder(dataFolder, quality);
        return new("upscale-" + quality, UpscaleModel.DownloadSize(quality), () => UpscaleModel.IsInstalled(folder, quality),
            (progress, cancel) => UpscaleModel.DownloadAsync(folder, quality, progress, cancellationToken: cancel));
    }
}
