using PhotoGallery.Core.ExifTool;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Metadata;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>
/// Photos whose XMP details are broken (Lasse 2026-12-08: "XMP format error (no closing tag for x:xmpmeta)"): ExifTool
/// reads none of their tags, rating or people and refuses to save. Repair mends them (see <see cref="XmpMend"/>).
/// </summary>
public sealed partial class MainViewModel
{
    // Paths noted with when, so a banner long after the failed save doesn't offer Repair for it.
    private readonly Dictionary<string, DateTime> _brokenDetails = new(StringComparer.OrdinalIgnoreCase);

    // Called on a background thread when a save was refused for broken details.
    private void NoteBrokenDetails(string path)
    {
        lock (_brokenDetails)
            _brokenDetails[path] = DateTime.UtcNow;
    }

    // The photos found with broken details since the last error banner, for that banner's Repair button.
    private List<string> TakeBrokenDetails()
    {
        lock (_brokenDetails)
        {
            var paths = _brokenDetails.Where(b => DateTime.UtcNow - b.Value < TimeSpan.FromMinutes(5)).Select(b => b.Key).ToList();
            _brokenDetails.Clear();
            return paths;
        }
    }

    /// <summary>Those of <paramref name="items"/> the file check found with broken details (and not changed since).</summary>
    public async Task<List<PhotoItemViewModel>> BrokenDetailsAmongAsync(IReadOnlyList<PhotoItemViewModel> items)
    {
        if (items.Count == 0)
            return [];
        var paths = items.Select(i => i.Path).ToList();
        var broken = await Task.Run(() => paths.Where(p => _index.GetHealth(p) == FileHealth.BrokenDetails).ToHashSet(StringComparer.OrdinalIgnoreCase));
        return items.Where(i => broken.Contains(i.Path)).ToList();
    }

    /// <summary>
    /// Whether the photo's details are really broken as far as ExifTool goes. The file check is stricter than ExifTool
    /// about some oddities, so a photo it flagged that ExifTool reads fine is noted as whole again.
    /// </summary>
    private async Task<FileHealth> ConfirmBrokenDetailsAsync(string path, FileHealth health)
    {
        if (health != FileHealth.BrokenDetails || _metadata is null)
            return health;
        try
        {
            if (await _metadata.HasBrokenXmpAsync(path))
                return health;
            await Task.Run(() => _index.SaveCheck(path, FileHealth.Whole, File.GetLastWriteTimeUtc(path), preview: PreviewCheck.Check(path)));
            HealthChanged?.Invoke();
            return FileHealth.Whole;
        }
        catch (Exception ex) when (ex is ExifToolException or IOException or UnauthorizedAccessException)
        {
            return health;
        }
    }

    /// <summary>
    /// Mends the broken details of the photos: every tag, rating, caption and person that can still be read is kept,
    /// the picture isn't touched, and each photo as it was is kept as an earlier version. Says how it went on one banner.
    /// </summary>
    public async Task MendDetailsAsync(IReadOnlyList<string> paths)
    {
        if (_metadata is null || _indexer is null || paths.Count == 0)
            return;
        await WaitForSavesAsync();
        IsBusy = true;
        var mended = new List<string>();
        var failures = new List<string>();
        try
        {
            foreach (var path in paths)
            {
                StatusText = Tr("Mending the details of {0}…", Path.GetFileName(path));
                try
                {
                    await _metadata.MendXmpAsync(path);
                    if (await _indexer.RefreshFileAsync(path) is { } updated &&
                        Photos.FirstOrDefault(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase)) is { } item)
                        item.Photo = updated;
                    mended.Add(path);
                }
                catch (Exception ex) when (ex is ExifToolException or IOException or UnauthorizedAccessException)
                {
                    failures.Add(FailureLine(Path.GetFileName(path), ex));
                }
                await NoteHealthAsync(path, brokenDetails: !mended.Contains(path));
            }
        }
        finally
        {
            IsBusy = false;
            StatusText = _countText;
        }
        DamagedCount = await Task.Run(_index.CountDamaged);
        HealthChanged?.Invoke();
        if (DamagedOnly)
            await SearchAsync();
        if (Editor.Items.Count > 0)
            Editor.Load(Editor.Items.ToList());

        // One banner for the whole action: the worst news wins.
        if (failures.Count > 0)
            ErrorMessage = Tr("Some details could not be mended.") + " " + string.Join(" ", failures.Take(3));
        else if (mended.Count == 1)
            Inform(Tr("Mended the details of {0}. Everything that could still be read is kept; you can save changes to it again.", Path.GetFileName(mended[0])));
        else if (mended.Count > 1)
            Inform(Tr("Mended the details of {0} photos. Everything that could still be read is kept; you can save changes to them again.", mended.Count));
    }
}
