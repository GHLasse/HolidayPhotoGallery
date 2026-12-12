using CommunityToolkit.Mvvm.ComponentModel;
using PhotoGallery.Core.Metadata;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>
/// The metadata panel. With several photos selected it shows what they have in common, and
/// saving changes only the fields the user edited, so nothing else in those files is touched.
/// </summary>
public sealed class MetadataEditorViewModel : ObservableObject
{
    private IReadOnlyList<PhotoItemViewModel> _items = [];
    private IReadOnlyList<string> _originalTags = [];
    private List<TagBadge> _tags = [];
    // The tag edit as removed and added tags, kept while the badges (_tags) stay the same list.
    private (List<TagBadge> Badges, List<string> Removed, List<string> AddToAll)? _tagEdit;
    private bool _loading;

    private string _caption = "";
    private double _rating = -1;
    private string _dateText = "";
    private List<TimeZoneChoice> _timeZones = TimeZoneChoice.List(null, TimeZoneChoice.Unknown());
    private int _timeZoneIndex;
    private bool _captionChanged, _tagsChanged, _ratingChanged, _dateChanged;
    private string _summary = Tr("No photo selected");
    private string _details = "";
    private string _position = "";
    private string _folder = "";
    private bool _isOneFolder;
    private string? _albumFolder;
    private string _albumText = "";
    private bool _canLookUpPlace;
    private string _captionPlaceholder = Tr("Add a caption");
    private string? _validationError;
    private string? _gpsZoneHint;
    private int _gpsZoneIndex = -1;

    public IReadOnlyList<PhotoItemViewModel> Items => _items;

    public bool HasSelection => _items.Count > 0;

    public bool IsSingle => _items.Count == 1;

    public bool IsDirty => _captionChanged || _tagsChanged || _ratingChanged || _dateChanged;

    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    public string Details { get => _details; private set => SetProperty(ref _details, value); }

    /// <summary>
    /// "GPS 53.34345, -6.28718" (or, for several photos, how many have a position), on its own line so
    /// "Look up place" can sit beside it.
    /// </summary>
    public string Position { get => _position; private set => SetProperty(ref _position, value); }

    public string Folder
    {
        get => _folder;
        private set
        {
            if (SetProperty(ref _folder, value))
                OnPropertyChanged(nameof(FolderCount));
        }
    }

    /// <summary>All selected photos are in one folder, so the folder link can open it with them selected.</summary>
    public bool IsOneFolder
    {
        get => _isOneFolder;
        private set
        {
            if (SetProperty(ref _isOneFolder, value))
                OnPropertyChanged(nameof(FolderCount));
        }
    }

    /// <summary>"In 3 folders" when the photos are in several, shown as plain text instead of the folder link.</summary>
    public string FolderCount => _isOneFolder ? "" : _folder;

    /// <summary>The album all selected photos belong to, or null.</summary>
    public string? AlbumFolder
    {
        get => _albumFolder;
        private set
        {
            if (SetProperty(ref _albumFolder, value))
                OnPropertyChanged(nameof(HasAlbum));
        }
    }

    public bool HasAlbum => _albumFolder is not null;

    /// <summary>"Album: Italy 2024", the link to the album the photos are in.</summary>
    public string AlbumText { get => _albumText; private set => SetProperty(ref _albumText, value); }

    /// <summary>A selected photo with a GPS position but no place names yet.</summary>
    public bool CanLookUpPlace { get => _canLookUpPlace; private set => SetProperty(ref _canLookUpPlace, value); }

    public string CaptionPlaceholder { get => _captionPlaceholder; private set => SetProperty(ref _captionPlaceholder, value); }

    public string? ValidationError { get => _validationError; private set => SetProperty(ref _validationError, value); }

    public string Caption
    {
        get => _caption;
        set
        {
            if (SetProperty(ref _caption, value) && !_loading)
                MarkChanged(ref _captionChanged);
        }
    }

    /// <summary>
    /// The tags of the selected photos as badges: those all of them have, then those only some have
    /// (with how many). Replaced as a whole on every change.
    /// </summary>
    public IReadOnlyList<TagBadge> Tags
    {
        get => _tags;
        private set => SetProperty(ref _tags, [.. value]);
    }

    /// <summary>Adds tags to all selected photos (or gives a tag only some have to all of them).</summary>
    public void AddTags(IEnumerable<string> tags)
    {
        var list = _tags.ToList();
        var changed = false;
        foreach (var tag in TagList.Normalize(tags))
        {
            var at = list.FindIndex(b => b.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase));
            if (at >= 0 && list[at].IsOnAll)
                continue;
            // A tag some photos already have keeps its spelling.
            var name = tag;
            if (at >= 0)
            {
                name = list[at].Tag;
                list.RemoveAt(at);
            }
            // Tags on all photos come first, so the new one goes after the last of them.
            list.Insert(list.FindLastIndex(b => b.IsOnAll) + 1, new TagBadge(name, _items.Count, _items.Count));
            changed = true;
        }
        if (!changed)
            return;
        Tags = list;
        MarkChanged(ref _tagsChanged);
    }

    /// <summary>Removes a tag from all selected photos.</summary>
    public void RemoveTag(string tag)
    {
        var list = _tags.Where(b => !b.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase)).ToList();
        if (list.Count == _tags.Count)
            return;
        Tags = list;
        MarkChanged(ref _tagsChanged);
    }

    /// <summary>RatingControl value: -1 is "not rated / mixed", otherwise 1-5.</summary>
    public double Rating
    {
        get => _rating;
        set
        {
            if (SetProperty(ref _rating, value) && !_loading)
                MarkChanged(ref _ratingChanged);
        }
    }

    /// <summary>Date taken as "yyyy-MM-dd HH:mm:ss" (camera local time). Only editable for one photo.</summary>
    public string DateText
    {
        get => _dateText;
        set
        {
            if (SetProperty(ref _dateText, value) && !_loading)
                MarkChanged(ref _dateChanged);
        }
    }

    /// <summary>The single photo's saved date taken: typing just a time keeps its day, just a day keeps its time.</summary>
    public DateTime? SavedDate { get; private set; }

    /// <summary>What the Date taken box means, in any form <see cref="DateTyping"/> understands, or null.</summary>
    public DateTaken? TypedDate => DateTyping.Interpret(DateText, SavedDate);

    /// <summary>The time zone choices: unknown, the offset saved in the photo (if any), then Windows' time zones.</summary>
    public List<TimeZoneChoice> TimeZones
    {
        get => _timeZones;
        private set => SetProperty(ref _timeZones, value);
    }

    public int TimeZoneIndex
    {
        get => _timeZoneIndex;
        set
        {
            if (value >= 0 && SetProperty(ref _timeZoneIndex, value) && !_loading)
                MarkChanged(ref _dateChanged);
        }
    }

    /// <summary>
    /// "The GPS time gives UTC+02:00. Use it": shown when the one selected photo's GPS time says another time zone
    /// than the one saved, or it has none (D-5). Null when there is nothing to suggest.
    /// </summary>
    public string? GpsZoneHint
    {
        get => _gpsZoneHint;
        private set
        {
            if (SetProperty(ref _gpsZoneHint, value))
                OnPropertyChanged(nameof(HasGpsZoneHint));
        }
    }

    public bool HasGpsZoneHint => _gpsZoneHint is not null;

    /// <summary>
    /// Offers the time zone the photo's GPS time gives (read after <see cref="Load"/>, as it is not in the index):
    /// it goes into the list after the saved one, and <see cref="GpsZoneHint"/> offers to use it.
    /// </summary>
    public void ShowGpsTime(PhotoItemViewModel item, DateTime? gpsUtc)
    {
        if (_items is not [var only] || !ReferenceEquals(only, item) || only.Photo.DateTaken is not { } date || gpsUtc is not { } gps ||
            GpsTime.SuggestOffset(date.Local, gps) is not { } offset || offset == date.Offset || _gpsZoneIndex >= 0)
            return;
        var at = date.Offset is null ? 1 : 2; // after "Unknown" and "as saved in the photo"
        var zones = new List<TimeZoneChoice>(TimeZones);
        zones.Insert(at, TimeZoneChoice.Fixed(offset, Tr("from the GPS time")));
        var index = TimeZoneIndex >= at ? TimeZoneIndex + 1 : TimeZoneIndex;
        var wasLoading = _loading;
        _loading = true;
        try
        {
            TimeZones = zones;
            // Reset first: replacing the list clears the combo box, so the index must be raised again even if unchanged.
            _timeZoneIndex = -1;
            TimeZoneIndex = index;
        }
        finally
        {
            _loading = wasLoading;
        }
        _gpsZoneIndex = at;
        GpsZoneHint = Tr("The GPS time gives UTC{0}. Use it", DateTaken.FormatOffset(offset));
    }

    /// <summary>Picks the time zone the GPS time gives; the date is then saved with it like any other change.</summary>
    public void UseGpsTimeZone()
    {
        if (_gpsZoneIndex < 0 || _gpsZoneIndex >= TimeZones.Count)
            return;
        TimeZoneIndex = _gpsZoneIndex;
        GpsZoneHint = null;
    }

    public void Load(IReadOnlyList<PhotoItemViewModel> items)
    {
        foreach (var old in _items)
            old.PropertyChanged -= Item_PropertyChanged;
        foreach (var item in items)
            item.PropertyChanged += Item_PropertyChanged;

        _loading = true;
        try
        {
            _items = items;
            _captionChanged = _tagsChanged = _ratingChanged = _dateChanged = false;
            ValidationError = null;
            _gpsZoneIndex = -1;
            GpsZoneHint = null;

            var photos = items.Select(i => i.Photo).ToList();
            var counts = TagList.Counts(photos.Select(p => p.Tags).ToList());
            var autoOnly = TagList.AutoOnly(photos.Select(p => (p.Tags, p.AutoTags)));
            _originalTags = counts.Select(c => c.Tag).ToList();
            _tagEdit = null;
            // Tags on every photo first, then the rest, each in the order they appear.
            Tags = counts.Where(c => c.Count == items.Count).Concat(counts.Where(c => c.Count < items.Count))
                         .Select(c => new TagBadge(c.Tag, c.Count, items.Count, autoOnly.Contains(c.Tag))).ToList();

            var captions = photos.Select(p => p.Caption ?? "").Distinct().ToList();
            Caption = captions.Count == 1 ? captions[0] : "";
            CaptionPlaceholder = captions.Count > 1 ? Tr("(different captions)") : Tr("Add a caption");

            var ratings = photos.Select(p => p.Rating).Distinct().ToList();
            Rating = ratings.Count == 1 && ratings[0] > 0 ? ratings[0] : -1;

            var date = items.Count == 1 ? photos[0].DateTaken : null;
            SavedDate = date?.Local;
            DateText = date?.ToDisplayDate() ?? "";
            // Photos only store an offset, not a place, so the saved offset is offered as its own entry.
            TimeZones = date?.Offset is { } saved
                ? TimeZoneChoice.List(date?.Local, TimeZoneChoice.Unknown(), TimeZoneChoice.Fixed(saved, Tr("as saved in the photo")))
                : TimeZoneChoice.List(date?.Local, TimeZoneChoice.Unknown());
            // Reset first: replacing the list clears the combo box, so the index must be raised again even if unchanged.
            _timeZoneIndex = -1;
            TimeZoneIndex = date?.Offset is null ? 0 : 1;

            Summary = items.Count switch
            {
                0 => Tr("No photo selected"),
                1 => photos[0].FileName,
                _ => Tr("{0} photos selected", items.Count),
            };
            Describe(photos);
        }
        finally
        {
            _loading = false;
        }

        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsSingle));
        OnPropertyChanged(nameof(IsDirty));
    }

    /// <summary>Puts the fields back to what the files contain.</summary>
    public void Revert() => Load(_items);

    /// <summary>
    /// Builds the edit for one of the selected photos, or returns false (with <see cref="ValidationError"/> set)
    /// when the date the user typed cannot be understood.
    /// </summary>
    public bool TryBuildChanges(PhotoItemViewModel item, out MetadataChanges changes)
    {
        changes = new MetadataChanges();
        DateTaken? date = null;

        if (_dateChanged && IsSingle)
        {
            if (string.IsNullOrWhiteSpace(DateText))
            {
                ValidationError = Tr("Enter a date such as 2024-07-01 14:30:00.");
                return false;
            }
            if (TypedDate is not { } parsed)
            {
                ValidationError = Tr("\"{0}\" is not a date. Use the form 2024-07-01 14:30:00.", DateText);
                return false;
            }
            var zone = TimeZoneIndex >= 0 && TimeZoneIndex < TimeZones.Count ? TimeZones[TimeZoneIndex] : null;
            var offset = zone?.OffsetFor(parsed.Local);
            date = parsed with { Offset = offset ?? parsed.Offset };
        }

        ValidationError = null;
        IReadOnlyList<string>? tags = null, autoTags = null;
        if (_tagsChanged)
        {
            // Worked out once per save, not once for each of thousands of photos.
            if (_tagEdit?.Badges != _tags)
                _tagEdit = (_tags, _originalTags.Except(_tags.Select(b => b.Tag), StringComparer.OrdinalIgnoreCase).ToList(),
                            _tags.Where(b => b.IsOnAll).Select(b => b.Tag).ToList());
            tags = TagList.ApplyBadges(item.Photo.Tags, removed: _tagEdit.Value.Removed, addToAll: _tagEdit.Value.AddToAll);
            // A tag the user gives the photo is theirs, even if auto-tagging had added it before.
            var had = new HashSet<string>(item.Photo.Tags, StringComparer.OrdinalIgnoreCase);
            var keep = new HashSet<string>(tags, StringComparer.OrdinalIgnoreCase);
            var kept = item.Photo.AutoTags.Where(t => had.Contains(t) && keep.Contains(t)).ToList();
            if (kept.Count != item.Photo.AutoTags.Count)
                autoTags = kept;
        }
        changes = new MetadataChanges
        {
            Caption = _captionChanged ? Caption : null,
            Rating = _ratingChanged ? (Rating < 1 ? 0 : (int)Math.Round(Rating)) : null,
            Tags = tags,
            AutoTags = autoTags,
            DateTaken = date,
        };
        return true;
    }

    // Whenever a shown photo's file changes (rating, rotation, location, place names...), show the new
    // values. Unsaved edits in the panel are kept; then only the details below the title are refreshed.
    // A job over many selected photos (naming a person on 50, place names...) changes them one after another;
    // each change used to load the whole pane again, with its file reads, 50 times over (Lasse 2026-11-27).
    // Now the first change shows at once and the ones close behind it are shown together a moment later.
    // A big selection (25,000 photos) takes a while to show, so the pause grows with it: the pane may take at most
    // a fifth of the time while a save of thousands of files changes the photos one by one (Lasse 2026-12-01).
    private const int ReloadPauseMilliseconds = 400;
    private long _lastReload, _lastReloadCost;
    private bool _reloadWaiting;
    private int _holds;
    private bool _changedWhileHeld;

    private void Item_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PhotoItemViewModel.Photo) || _reloadWaiting)
            return;
        if (_holds > 0)
        {
            _changedWhileHeld = true;
            return;
        }
        var pause = Math.Max(ReloadPauseMilliseconds, _lastReloadCost * 4);
        var since = Environment.TickCount64 - _lastReload;
        if (since >= pause)
        {
            ShowChangedPhotos();
            return;
        }
        _reloadWaiting = true;
        _ = ShowChangedPhotosSoonAsync((int)Math.Min(pause - since, int.MaxValue));
    }

    /// <summary>
    /// Changes to the shown photos while the returned object lives are shown once at its end, e.g. when a save
    /// puts its edit on thousands of photos at once.
    /// </summary>
    public IDisposable HoldReloads()
    {
        _holds++;
        return new Release(this);
    }

    private sealed class Release(MetadataEditorViewModel editor) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done)
                return;
            _done = true;
            if (--editor._holds == 0 && editor._changedWhileHeld)
            {
                editor._changedWhileHeld = false;
                editor.ShowChangedPhotos();
            }
        }
    }

    private async Task ShowChangedPhotosSoonAsync(int delay)
    {
        await Task.Delay(delay);
        _reloadWaiting = false;
        if (_holds > 0)
            _changedWhileHeld = true;
        else
            ShowChangedPhotos();
    }

    private void ShowChangedPhotos()
    {
        var start = Environment.TickCount64;
        if (!IsDirty)
            Load(_items);
        else
            Describe(_items.Select(i => i.Photo).ToList());
        _lastReload = Environment.TickCount64;
        _lastReloadCost = _lastReload - start;
    }

    private void MarkChanged(ref bool flag)
    {
        flag = true;
        OnPropertyChanged(nameof(IsDirty));
    }

    // One photo: its own details. Several: what they have in common (SelectionSummary).
    private void Describe(IReadOnlyList<Core.Library.IndexedPhoto> photos)
    {
        DescribePlace(photos);
        if (photos is [var photo])
        {
            Position = photo.Location is { } at ? Core.Library.SelectionSummary.FormatPosition(at) : "";
            CanLookUpPlace = photo is { Location: not null, Place: null };
            Folder = photo.Folder;
            Details = Describe(photo);
            return;
        }
        var common = Core.Library.SelectionSummary.Describe(photos);
        Position = common.Position;
        CanLookUpPlace = common.CanLookUpPlace;
        Folder = common.Folder;
        Details = common.Details;
    }

    // Which folder and album the photos are in, for the links that open them in the Library (from All photos,
    // a search or a month, the trip a photo belongs to is one click away; Lasse 2026-11-21).
    private void DescribePlace(IReadOnlyList<Core.Library.IndexedPhoto> photos)
    {
        var folders = photos.Select(p => p.Folder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        IsOneFolder = folders.Count == 1;
        AlbumFolder = Core.Albums.AlbumFile.AlbumOfAll(photos.Select(p => p.Path));
        AlbumText = AlbumFolder is { } shown ? Tr("Album: {0}", AlbumName(shown)) : "";
    }

    public static string AlbumName(string folder) =>
        Core.Albums.AlbumFile.Read(folder)?.Name is { Length: > 0 } name ? name : Core.Albums.Album.DefaultName(folder);

    private static string Describe(Core.Library.IndexedPhoto photo)
    {
        // The pixel size is in the resolution badge's tooltip and in More details (U-7).
        var lines = new List<string>();
        lines.Add(Core.Library.ViewSummary.FormatSize(photo.FileSize));
        if (PhotoItemViewModel.FormatDuration(photo.Duration) is { Length: > 0 } duration)
            lines.Add(Tr("Length: {0}", duration));
        if (photo.Place is { } place)
            lines.Add(place.ToString());
        return string.Join(Environment.NewLine, lines);
    }
}
