using PhotoGallery.Core.Setup;
using Windows.Networking.Connectivity;

namespace PhotoGallery.App.ViewModels;

// The background download of all models, once the user has agreed to it (welcome guide, Settings).
public partial class MainViewModel
{
    private ModelDownloadQueue? _downloads;

    public ModelDownloadQueue Downloads => _downloads ??= new ModelDownloadQueue(IsMeteredConnection);

    /// <summary>
    /// Downloads every model of the chosen AI level that is missing; carries on after a restart until done or stopped.
    /// After a lower level is chosen, stop first so that nothing no longer wanted is fetched.
    /// </summary>
    public Task DownloadModelsAsync()
    {
        _settings.ModelDownloadsPending = true;
        _settings.Save(SettingsPath);
        return RunModelDownloadsAsync();
    }

    public void StopModelDownloads()
    {
        _settings.ModelDownloadsPending = false;
        _settings.Save(SettingsPath);
        Downloads.Stop();
    }

    /// <summary>Carries on a download that did not finish (at start, and with the other background jobs).</summary>
    private Task ResumeModelDownloadsAsync() => _settings.ModelDownloadsPending ? RunModelDownloadsAsync() : Task.CompletedTask;

    private async Task RunModelDownloadsAsync()
    {
        var ownMusic = _settings.SlideshowMusic && _settings.SlideshowOwnMusic > 0 && _settings.MusicFolders.Count > 0;
        Downloads.Add(ModelPlan.For(_settings.Level(), ownMusic, DataFolder));
        try
        {
            if (await Downloads.RunAsync())
            {
                _settings.ModelDownloadsPending = false;
                _settings.Save(SettingsPath);
                _ = TagInBackgroundAsync();
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            // Stays pending: tried again at the next start.
            App.Trace("model download: " + ex.Message);
        }
    }

    private static bool IsMeteredConnection()
    {
        var cost = NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost().NetworkCostType;
        return cost is NetworkCostType.Fixed or NetworkCostType.Variable;
    }
}
