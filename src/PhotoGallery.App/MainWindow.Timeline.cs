using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Library;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

/// <summary>The photos of one month (or of one level of match, for a search by meaning), under a header in the grid.</summary>
public sealed class PhotoGroup(DateTime? month, IEnumerable<PhotoItemViewModel> photos, string? title = null) : List<PhotoItemViewModel>(photos)
{
    public DateTime? Month { get; } = month;

    public string Title { get; } = title ?? (month is { } m ? Capitalized(m.ToString("MMMM yyyy", CultureInfo.CurrentCulture)) : Tr("No date"));

    public string CountText => Count == 1 ? Tr("1 photo") : Tr("{0:N0} photos", Count);

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
}

/// <summary>
/// The grid sorted by date shows a header per month, and a timeline along its right edge with the years:
/// click or drag on it to jump, like the scrubber in Windows Photos.
/// </summary>
public sealed partial class MainWindow
{
    private const double TimelineWidth = 44;
    private const double ScrollBarWidth = 16;

    private List<PhotoGroup> _photoGroups = [];
    private readonly CollectionViewSource _photoGroupsSource = new() { IsSourceGrouped = true };
    private bool _scrubbing;
    private double _gridBottomPadding = 8;

    private void SetUpTimeline()
    {
        TimelineRail.PointerPressed += (_, e) =>
        {
            _scrubbing = TimelineRail.CapturePointer(e.Pointer);
            ScrubTo(e.GetCurrentPoint(TimelineRail).Position.Y, jump: true);
        };
        TimelineRail.PointerMoved += (_, e) => ScrubTo(e.GetCurrentPoint(TimelineRail).Position.Y, jump: _scrubbing);
        TimelineRail.PointerReleased += (_, e) => EndScrub(e);
        TimelineRail.PointerCaptureLost += (_, e) => EndScrub(e);
        TimelineRail.PointerExited += (_, _) =>
        {
            if (!_scrubbing)
                TimelineBubble.Visibility = Visibility.Collapsed;
        };
        TimelineRail.SizeChanged += (_, _) => DrawTimeline();
        PhotoGrid.SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) >= 1 && _anchorItem is not null)
            {
                _restoreAnchor = true;
                _anchorRetries = 0;
            }
            ApplyTileSize();
        };
        PhotoGrid.LayoutUpdated += (_, _) => RestoreAnchor();
        PhotoGrid.Loaded += (_, _) =>
        {
            if (_gridScroller is not null)
                return;
            _gridScroller = Descendants(PhotoGrid).OfType<ScrollViewer>().FirstOrDefault();
            if (_gridScroller is not null)
                _gridScroller.ViewChanged += (_, e) =>
                {
                    if (!e.IsIntermediate && !_restoreAnchor)
                        RememberAnchor(null);
                };
        };
    }

    // ---- Keeping the place while the grid reflows ----

    // A photo and how far from the top of the visible grid it was; when the grid gets narrower or wider
    // (a pane slides in or out, the window is resized), the scroll position follows so it stays there.
    private ScrollViewer? _gridScroller;
    private PhotoItemViewModel? _anchorItem;
    private double _anchorY;
    private bool _restoreAnchor;
    private int _anchorRetries;

    /// <summary>Notes the photo to keep in place: the one given if it is on screen, else the first one fully shown.</summary>
    private void RememberAnchor(PhotoItemViewModel? preferred)
    {
        if (_gridScroller is not { } scroller || scroller.ViewportHeight <= 0)
            return;
        _anchorItem = null;
        IEnumerable<PhotoItemViewModel> candidates = preferred is null ? PhotoGrid.SelectedItems.OfType<PhotoItemViewModel>().Reverse() : (PhotoItemViewModel[])[preferred];
        foreach (var item in candidates)
        {
            if (TopInGrid(item) is { } y && y > -ViewModel.TileSize && y < scroller.ViewportHeight)
            {
                (_anchorItem, _anchorY) = (item, y);
                break;
            }
        }
        if (_anchorItem is null && PhotoGrid.ItemsPanelRoot is { } panel)
        {
            foreach (var container in panel.Children.OfType<GridViewItem>())
            {
                if (container.Content is PhotoItemViewModel item && TopInGrid(item) is { } y && y >= 0 && (_anchorItem is null || y < _anchorY))
                    (_anchorItem, _anchorY) = (item, y);
            }
        }
        _anchorRetries = 0;
    }

    /// <summary>
    /// The grid has just come back (from the Map or People page): the last selected photo is kept where it is if it is
    /// on screen, else scrolled to the middle of the view. The grid may have reflowed or lost its place while hidden,
    /// and a photo picked on the map could not be scrolled to then (Lasse 2026-11-08).
    /// </summary>
    private void RevealSelectionInGrid()
    {
        if (PhotoGrid.SelectedItems.OfType<PhotoItemViewModel>().LastOrDefault() is not { } item)
            return;
        // Nothing else may put the grid back where it was before the selected photo is placed.
        _anchorItem = item;
        _restoreAnchor = false;
        // After the layout pass that gives the grid its size again.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (PhotoArea.Visibility != Visibility.Visible || PhotoGrid.Visibility != Visibility.Visible ||
                !PhotoGrid.SelectedItems.Contains(item) || _gridScroller is not { } scroller || scroller.ViewportHeight <= 0)
                return;
            var y = TopInGrid(item);
            _anchorItem = item;
            _anchorY = y is { } top && top >= 0 && top + ViewModel.TileSize <= scroller.ViewportHeight
                ? top
                : Math.Max(0, (scroller.ViewportHeight - ViewModel.TileSize) / 2);
            _anchorRetries = 0;
            _restoreAnchor = true;
            RestoreAnchor();
        });
    }

    private bool _carryingSelection;

    /// <summary>
    /// Before new search results replace the grid (a filter set or cleared): the selected photos, and where the
    /// last selected one is on screen if it is.
    /// </summary>
    private (List<string> Paths, string? Anchor, double Y, List<string> Neighbours) NoteSelectionPlace()
    {
        var selected = PhotoGrid.SelectedItems.OfType<PhotoItemViewModel>().ToList();
        string? anchor = null;
        double y = 0;
        if (_gridScroller is { } scroller && selected.Count > 0)
        {
            // Only the tiles the grid has made can be on screen: asking each of thousands of selected photos
            // for its tile took seconds when none of them was in view.
            var onScreen = new Dictionary<PhotoItemViewModel, double>();
            foreach (var container in PhotoGrid.ItemsPanelRoot?.Children ?? Enumerable.Empty<UIElement>())
            {
                if (PhotoGrid.ItemFromContainer(container) is PhotoItemViewModel item && TopInGrid(item) is { } top &&
                    top > -ViewModel.TileSize && top < scroller.ViewportHeight)
                    onScreen[item] = top;
            }
            if (onScreen.Count > 0)
            {
                foreach (var item in Enumerable.Reverse(selected))
                {
                    if (onScreen.TryGetValue(item, out var top))
                    {
                        (anchor, y) = (item.Path, top);
                        break;
                    }
                }
            }
        }
        // The photos around the last selected one, next ones first: if a change takes the selected photos out
        // of the filter, the next photo still shown takes their place instead of the view jumping to the top.
        var neighbours = new List<string>();
        if (selected.Count > 0)
        {
            var shown = PhotoGrid.Items.OfType<PhotoItemViewModel>().ToList();
            var at = shown.IndexOf(selected[^1]);
            if (at >= 0)
            {
                var chosen = selected.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                neighbours.AddRange(shown.Skip(at + 1).Take(50).Select(i => i.Path).Where(p => !chosen.Contains(p)));
                neighbours.AddRange(shown.Take(at).Reverse().Take(50).Select(i => i.Path).Where(p => !chosen.Contains(p)));
            }
        }
        return (selected.Select(i => i.Path).ToList(), anchor, y, neighbours);
    }

    /// <summary>
    /// After new search results: the photos that were selected and are still shown stay selected, and the
    /// grid scrolls so the one that was on screen stays at the same height, instead of the view jumping back
    /// to the top of a much longer list.
    /// </summary>
    private void KeepSelectionPlace((List<string> Paths, string? Anchor, double Y, List<string> Neighbours) place)
    {
        if (place.Paths.Count == 0)
            return;
        var byPath = new Dictionary<string, PhotoItemViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in ViewModel.Photos)
            byPath.TryAdd(item.Path, item);
        var kept = place.Paths.Select(p => byPath.GetValueOrDefault(p)).OfType<PhotoItemViewModel>().ToList();
        if (kept.Count == 0)
        {
            // The selected photos left the filter (rated, flagged, tagged…): the next one still shown (else the
            // one before) is selected and put where they were.
            if (place.Neighbours.Select(p => byPath.GetValueOrDefault(p)).FirstOrDefault(i => i is not null) is not { } next)
                return;
            kept = [next];
            place = (place.Paths, place.Anchor is null ? null : next.Path, place.Y, place.Neighbours);
            if (place.Anchor is null)
                DispatcherQueue.TryEnqueue(() => PhotoGrid.ScrollIntoView(next));
        }
        SelectPhotos(kept);
        if (place.Anchor is { } anchor && byPath.GetValueOrDefault(anchor) is { } anchorItem)
        {
            (_anchorItem, _anchorY) = (anchorItem, place.Y);
            _anchorRetries = 0;
            _restoreAnchor = true;
        }
    }

    /// <summary>
    /// Selects these photos in the grid, in place of the selection there was. Neighbouring photos are selected
    /// as one run, and the info pane, the selection bar and the map follow once at the end: one by one, the grid
    /// reported every photo and the info pane reloaded the growing selection each time, which froze the app when
    /// a filter kept thousands of selected photos.
    /// </summary>
    private void SelectPhotos(IReadOnlyCollection<PhotoItemViewModel> photos)
    {
        var wanted = photos.ToHashSet();
        var positions = new List<int>(wanted.Count);
        var at = 0;
        foreach (var shown in PhotoGrid.Items)
        {
            if (shown is PhotoItemViewModel item && wanted.Contains(item))
                positions.Add(at);
            at++;
        }
        _carryingSelection = true;
        try
        {
            PhotoGrid.SelectedItems.Clear();
            foreach (var (start, length) in IndexRuns.Of(positions))
                PhotoGrid.SelectRange(new ItemIndexRange(start, (uint)length));
        }
        finally
        {
            _carryingSelection = false;
        }
        _ = FollowSelectionAsync();
    }

    private double? TopInGrid(PhotoItemViewModel item) =>
        _gridScroller is { } scroller && PhotoGrid.ContainerFromItem(item) is UIElement container
            ? container.TransformToVisual(scroller).TransformPoint(new Windows.Foundation.Point(0, 0)).Y
            : null;

    private void RestoreAnchor()
    {
        if (!_restoreAnchor || _gridScroller is not { } scroller || _anchorItem is not { } item)
            return;
        if (TopInGrid(item) is not { } y)
        {
            // Scrolled out of the realised range by the reflow (likely in a big folder): bring it back once,
            // then wait for the grid to realise its tile and place it exactly.
            if (_anchorRetries == 0)
                PhotoGrid.ScrollIntoView(item);
            if (_anchorRetries++ > 40)
                GiveUpAnchor(item);
            return;
        }
        var delta = y - _anchorY;
        if (Math.Abs(delta) < 1)
        {
            _restoreAnchor = false;
            return;
        }
        scroller.ChangeView(null, Math.Max(0, scroller.VerticalOffset + delta), null, disableAnimation: true);
        // At the very top or bottom the photo can't be moved further; give up rather than try forever.
        if (_anchorRetries++ > 40)
            GiveUpAnchor(item);
    }

    // Not back in its old place, but at least on screen.
    private void GiveUpAnchor(PhotoItemViewModel item)
    {
        _restoreAnchor = false;
        if (_gridScroller is not { } scroller || TopInGrid(item) is not { } y || y < 0 || y + ViewModel.TileSize > scroller.ViewportHeight)
            PhotoGrid.ScrollIntoView(item);
    }

    private void EndScrub(PointerRoutedEventArgs e)
    {
        _scrubbing = false;
        TimelineRail.ReleasePointerCapture(e.Pointer);
        TimelineBubble.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Called when the photos change: grouped by month when sorted by date, a plain list otherwise. Photos
    /// found by meaning are in order of how well they match, so they are grouped by that instead (95–100 %,
    /// 90–95 % …), after the ones whose words match.
    /// </summary>
    private void ShowPhotoGroups()
    {
        var byDate = PhotoSort.All[ViewModel.SortIndex].Key is PhotoSort.Oldest or PhotoSort.Newest;
        _byMatch = ViewModel.MatchShares is not null;
        _photoGroups = ViewModel.MatchShares is { } shares
            ? MatchGroups(shares)
            : byDate
                ? MonthGroups.Split(ViewModel.Photos, p => p.Photo.DateTaken?.Local).Select(g => new PhotoGroup(g.Month, g.Items)).ToList()
                : [];
        if (_photoGroups.Count > 0)
        {
            _photoGroupsSource.Source = _photoGroups;
            PhotoGrid.ItemsSource = _photoGroupsSource.View;
        }
        else
        {
            PhotoGrid.ItemsSource = ViewModel.Photos;
        }
        // The rail shows years, which match groups don't have.
        TimelineRail.Visibility = _photoGroups.Count > 1 && !_byMatch ? Visibility.Visible : Visibility.Collapsed;
        ApplyGridPadding();
        DrawTimeline();
    }

    private bool _byMatch;

    // Consecutive photos of the same level of match, in the order found.
    private List<PhotoGroup> MatchGroups(IReadOnlyDictionary<string, double> shares)
    {
        var groups = new List<PhotoGroup>();
        var run = new List<PhotoItemViewModel>();
        int? runKey = null;
        void Close()
        {
            if (run.Count == 0)
                return;
            var title = runKey is { } low ? Tr("{0}–{1} % match", low, low + 5) : Tr("Matching words");
            groups.Add(new PhotoGroup(null, run, title));
            run = [];
        }
        foreach (var item in ViewModel.Photos)
        {
            // Photos whose words match (tags, caption, place, name) have no share: -1, before the rest.
            int? key = shares.TryGetValue(item.Path, out var share) ? PhotoGallery.Core.Tagging.MeaningSearch.Bucket(share) : null;
            if (run.Count > 0 && key != runKey)
                Close();
            runKey = key;
            run.Add(item);
        }
        Close();
        return groups;
    }

    private bool TimelineShown => TimelineRail.Visibility == Visibility.Visible;

    private void ApplyGridPadding(double? bottom = null)
    {
        _gridBottomPadding = bottom ?? _gridBottomPadding;
        PhotoGrid.Padding = new Thickness(0, 0, TimelineShown ? TimelineWidth : 0, _gridBottomPadding);
        ApplyTileSize();
    }

    /// <summary>
    /// Sizes the grid's slots so the columns fill the width: as many as fit at the chosen size, then each
    /// stretched a little. The tiles stretch to fill their slot, which keeps the 4-pixel gap between tiles.
    /// </summary>
    private void ApplyTileSize()
    {
        if (PhotoGrid.ItemsPanelRoot is not ItemsWrapGrid panel)
            return;
        // While a pane opens the tiles can briefly be wider than the room left for them; the grid then takes the
        // tiles' width instead of the room's, and Root grows past the window. Measuring the tiles from that width
        // (less the scroll bar) made them 1 px smaller, the grid 16 px narrower, and so on, then a column fewer
        // made them big again: an endless loop that WinUI ended with a layout cycle error, after which the grid
        // stopped showing changes (Lasse 2026-11-09). So the part of the grid that lies outside the window is
        // left out, and the width the tiles were made for is never taken as the room for them.
        var overflow = Root.XamlRoot is { } root && root.Size.Width > 0 ? Math.Max(0, Root.ActualWidth - root.Size.Width) : 0;
        var width = PhotoGrid.ActualWidth - overflow - PhotoGrid.Padding.Left - PhotoGrid.Padding.Right - ScrollBarWidth;
        if (!TileSizeSettled())
            return;
        var wanted = ViewModel.TileSize + 4;
        var slot = wanted;
        if (width > wanted)
        {
            var columns = Math.Max(1, Math.Floor(width / wanted));
            slot = Math.Floor(width / columns);
        }
        if (Math.Abs(panel.ItemWidth - slot) >= 0.5 || double.IsNaN(panel.ItemWidth))
        {
            _tileSizeChanges.Enqueue(Environment.TickCount64);
            panel.ItemWidth = slot;
            panel.ItemHeight = slot;
        }
    }

    // A last guard against any other loop between the grid's width and its tiles: at most 40 changes in 2 s (the loop
    // above made about 18 a second; dragging the window's edge makes fewer for that long). Past that the size is kept,
    // and set again once the changes have stopped.
    private readonly Queue<long> _tileSizeChanges = new();
    private bool _tileSizeRetryQueued;

    private bool TileSizeSettled()
    {
        var now = Environment.TickCount64;
        while (_tileSizeChanges.Count > 0 && now - _tileSizeChanges.Peek() > 2000)
            _tileSizeChanges.Dequeue();
        if (_tileSizeChanges.Count < 40)
            return true;
        if (!_tileSizeRetryQueued)
        {
            _tileSizeRetryQueued = true;
            App.Trace("tile size kept for now: the grid kept changing its width");
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
            {
                await Task.Delay(2100);
                _tileSizeRetryQueued = false;
                ApplyTileSize();
            });
        }
        return false;
    }

    // ---- Timeline ----

    /// <summary>Where each month starts along the rail, from 0 to 1, by how many photos come before it.</summary>
    private IEnumerable<(PhotoGroup Group, double Start)> GroupStarts()
    {
        var total = (double)Math.Max(1, ViewModel.Photos.Count);
        var before = 0;
        foreach (var group in _photoGroups)
        {
            yield return (group, before / total);
            before += group.Count;
        }
    }

    private void DrawTimeline()
    {
        TimelineMarks.Children.Clear();
        var height = TimelineRail.ActualHeight;
        if (!TimelineShown || height <= 0)
            return;
        var secondary = ThemeBrush("TextFillColorSecondaryBrush");
        var tertiary = ThemeBrush("TextFillColorTertiaryBrush");
        double lastLabel = double.NegativeInfinity, lastTick = double.NegativeInfinity;
        int? lastYear = null;
        foreach (var (group, start) in GroupStarts())
        {
            var y = start * height;
            if (y - lastTick >= 3)
            {
                var tick = new Rectangle { Width = 6, Height = 2, RadiusX = 1, RadiusY = 1, Fill = tertiary };
                Canvas.SetLeft(tick, TimelineWidth - 10);
                Canvas.SetTop(tick, y);
                TimelineMarks.Children.Add(tick);
                lastTick = y;
            }
            var year = group.Month?.Year;
            if (year != lastYear && y - lastLabel >= 18)
            {
                var label = new TextBlock
                {
                    Text = year?.ToString(CultureInfo.CurrentCulture) ?? "–",
                    FontSize = 11,
                    Foreground = secondary,
                };
                Canvas.SetLeft(label, 2);
                Canvas.SetTop(label, Math.Max(0, y - 6));
                TimelineMarks.Children.Add(label);
                lastLabel = y;
            }
            lastYear = year;
        }
    }

    private void ScrubTo(double y, bool jump)
    {
        var height = TimelineRail.ActualHeight;
        if (height <= 0 || _photoGroups.Count == 0)
            return;
        var fraction = Math.Clamp(y / height, 0, 1);
        var group = GroupStarts().LastOrDefault(g => g.Start <= fraction).Group ?? _photoGroups[0];
        TimelineBubbleText.Text = group.Title;
        TimelineBubble.Visibility = Visibility.Visible;
        TimelineBubble.Margin = new Thickness(0, Math.Clamp(y - 14, 0, Math.Max(0, height - 28)), TimelineWidth + 4, 0);
        if (jump && group.Count > 0)
            PhotoGrid.ScrollIntoView(group[0], ScrollIntoViewAlignment.Leading);
    }
}
