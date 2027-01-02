using PhotoGallery.Core.Housekeeping;

namespace PhotoGallery.App.ViewModels;

// ---- Giving memory back when the app is quiet ----
// The AI models used to stay loaded for the whole session once anything had used them: with tagging and faces
// loaded, the app sat at 1 GB or more while the user did nothing and only a finished fingerprint job showed (Lasse
// 2026-12-11). Now each model goes 5 minutes after its last use (Lasse chose 5 minutes: models stay ready through an
// edit or a search session, and the memory comes back soon after). A background job uses its model all the time while it
// works, but it waits while the user browses or watches a slideshow: then its model goes too, and is loaded again when
// its turn comes (before 2027-01-02 a waiting job kept its model for hours). After 5 minutes with no key press or click and no work going on, the thumbnails no tile shows go too, and
// the garbage collector is asked to hand the freed memory back to Windows. Each time, activity.log notes how much
// memory the app used before and after, so Lasse's logs show where it goes.
public sealed partial class MainViewModel
{
    private bool _keepingMemoryTidy;
    private bool _tidiedSinceActivity;
    private long _tidyActivityMark;

    /// <summary>Every 30 s: lets go of models left unused, and of more once the app has been quiet a while. Runs while the app does.</summary>
    public async Task KeepMemoryTidyAsync()
    {
        if (_keepingMemoryTidy)
            return;
        _keepingMemoryTidy = true;
        while (true)
        {
            await Task.Delay(MemoryPolicy.CheckEvery);
            try
            {
                TidyMemory();
                await WatchMemoryAsync();
            }
            catch (Exception ex)
            {
                App.Trace($"memory: tidying up failed: {ex.Message}"); // only a help; nothing depends on it
            }
        }
    }

    private IKeptModel[] KeptModels => [_tagger, _faceAnalyzer, _beatFinder, _moodFinder, _beautyAnalyzer, _eraser, _denoiser, _deblurrer];

    private long _loggedMemory;
    private long _collectedAt = Environment.TickCount64;

    /// <summary>What holds memory right now: the app's own, its helper processes (web pages, ExifTool), and what is loaded.</summary>
    public sealed record MemoryReport(MemoryUse App, int Helpers, long HelperBytes, IReadOnlyList<string> Models, int Thumbnails, int Pictures, long PictureBytes)
    {
        public long Total => App.PrivateBytes + HelperBytes;

        public override string ToString() =>
            $"{App}; {Helpers} helpers {MemoryUse.Mb(HelperBytes)} MB; models: {(Models.Count > 0 ? string.Join(", ", Models) : "none")}; " +
            $"{Pictures:N0} pictures {MemoryUse.Mb(PictureBytes)} MB ({Thumbnails:N0} thumbnails kept)";
    }

    public async Task<MemoryReport> MemoryReportAsync()
    {
        var models = KeptModels.Where(m => m.IsLoaded).Select(m => m.Name).ToList();
        var thumbnails = PhotoItemViewModel.ThumbnailsLoaded;
        return await Task.Run(() =>
        {
            var (helpers, helperBytes) = Native.HelperMemory.Now();
            var (pictures, pictureBytes) = Imaging.ImageLoader.HeldPictures;
            return new MemoryReport(MemoryUse.Now(), helpers, helperBytes, models, thumbnails, pictures, pictureBytes);
        });
    }

    // While the app is in use: a line in activity.log whenever the memory has grown or shrunk a good deal, saying what
    // holds it, and with a lot in use a garbage collection in the background, which frees the pictures no longer shown.
    private async Task WatchMemoryAsync()
    {
        var report = await MemoryReportAsync();
        if (MemoryPolicy.ShouldLog(report.Total, _loggedMemory))
        {
            _loggedMemory = report.Total;
            App.Trace($"memory: now {report}");
        }
        if (MemoryPolicy.TimeToCollect(report.App.PrivateBytes, TimeSpan.FromMilliseconds(Environment.TickCount64 - _collectedAt)))
        {
            _collectedAt = Environment.TickCount64;
            await Task.Run(() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false));
        }
    }

    private void TidyMemory()
    {
        var released = new List<string>();
        foreach (var model in KeptModels)
            if (model.ReleaseIfUnused(MemoryPolicy.KeepModelsFor))
                released.Add(model.Name);

        if (_lastUserActivity != _tidyActivityMark)
        {
            _tidyActivityMark = _lastUserActivity;
            _tidiedSinceActivity = false;
        }
        var quiet = TimeSpan.FromMilliseconds(Environment.TickCount64 - _lastUserActivity);
        var forgotten = 0;
        if (MemoryPolicy.TimeToTidy(quiet, IsBusy || IsWorkingInBackground || HasPendingSaves, _tidiedSinceActivity))
        {
            _tidiedSinceActivity = true;
            forgotten = PhotoItemViewModel.ForgetHidden();
        }
        else if (released.Count == 0)
            return;

        var what = string.Join(", ", released.Select(n => n + " model")
                                             .Concat(forgotten > 0 ? (string[])[$"{forgotten:N0} thumbnails off screen"] : []));
        var before = MemoryUse.Now();
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                // Large pictures and model buffers sit on the large object heap, which only a compacting collection
                // hands back to Windows. The app is idle, so the short pause goes unnoticed.
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                App.Trace($"memory: let go of {(what.Length > 0 ? what : "nothing new")}; before {before}; after {MemoryUse.Now()}");
            }
            catch (Exception)
            {
                // Only a help; nothing depends on it.
            }
        });
    }
}
