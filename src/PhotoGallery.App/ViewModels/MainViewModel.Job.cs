using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>
    /// Runs a long job as the app's one background job: the progress details show its text and their Stop button cancels
    /// it (through the token). Nothing else long runs meanwhile. Returns false without running when another job is on.
    /// </summary>
    public async Task<bool> RunJobAsync(Func<Action<string>, CancellationToken, Task> job)
    {
        if (IsBusy)
        {
            Warn(Tr("Another job is still running. Try again when it is done."));
            return false;
        }
        IsBusy = true;
        using var cancel = new CancellationTokenSource();
        var watcher = Task.Run(async () =>
        {
            while (!cancel.IsCancellationRequested)
            {
                if (_stopRequested)
                    cancel.Cancel();
                await Task.Delay(200);
            }
        });
        try
        {
            await job(text => StatusText = text, cancel.Token);
        }
        finally
        {
            cancel.Cancel();
            await watcher;
            IsBusy = false;
            StatusText = _countText;
        }
        return true;
    }
}
