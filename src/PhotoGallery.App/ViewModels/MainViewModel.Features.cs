using PhotoGallery.Core.Setup;

namespace PhotoGallery.App.ViewModels;

// What the AI level and the online services in use allow the window to show (welcome guide, Settings).
public partial class MainViewModel
{
    /// <summary>The AI level or the services changed: the window shows or hides what belongs to them.</summary>
    public event Action? FeaturesChanged;

    public AiLevel AiLevel => _settings.Level();
    public bool AiAllowed => _settings.AiAllowed();
    public bool TaggingAllowed => _settings.TaggingAllowed();
    public bool UsesGooglePhotos => _settings.Uses(OnlineServices.GooglePhotos);
    public bool UsesOneDrive => _settings.Uses(OnlineServices.OneDrive);

    public void SaveAiLevel(AiLevel level)
    {
        if (level == AiLevel)
        {
            return;
        }

        var downloading = _settings.ModelDownloadsPending;
        StopModelDownloads();
        _settings.SetAiLevel(level);
        _settings.Save(SettingsPath);
        FeaturesChanged?.Invoke();
        if (downloading && AiAllowed)
        {
            _ = DownloadModelsAsync();
        }

        StartBackgroundJobs();
    }

    /// <param name="services">Keys of <see cref="OnlineServices"/> the user uses.</param>
    public void SaveServices(IReadOnlyList<string> services)
    {
        _settings.Services = [.. services];
        _settings.Save(SettingsPath);
        FeaturesChanged?.Invoke();
    }
}
