using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PhotoGallery.App.ViewModels;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

/// <summary>
/// The four workspaces in the title bar, like Lightroom's modules: Library (trees, grid and info), Map
/// (the photos shown on a map as wide as the grid), People (everyone named) and Albums.
/// </summary>
public sealed partial class MainWindow
{
    private enum Workspace { Library, Map, People, Albums, Discover }

    private const double PersonFace = 112;

    private Workspace _workspace = Workspace.Library;
    private bool _syncingWorkspace;
    private int _peoplePageVersion;

    private async void ModeBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_syncingWorkspace)
            return;
        var item = sender.SelectedItem;
        var workspace = item == MapTab ? Workspace.Map
                      : item == PeopleTab ? Workspace.People
                      : item == DiscoverTab ? Workspace.Discover
                      : Workspace.Library;
        // The open photo would cover the Map or People page: it closes first, asking about an unsaved edit
        // (Lasse 2026-11-07). Cancel stays with the photo and puts the tab back.
        // The map beside the photo grows into the Map page from where it is (Lasse 2026-12-11: it used to vanish with the
        // photo, the details flashed up beside the grid and slid away, and the big map just appeared). So its place is
        // noted before the photo closes, and closing doesn't put the grid's own pane there in between.
        Windows.Foundation.Point? mapWasAt = null;
        (Windows.Foundation.Point?, Windows.Foundation.Point?) mapControlsWere = default;
        if (IsViewerOpen && workspace == Workspace.Map && _workspace != Workspace.Map && IsMapOpen && MapView.ActualWidth > 0)
        {
            mapWasAt = MapView.TransformToVisual(Root).TransformPoint(default);
            mapControlsWere = MapView.CaptureControls();
        }
        bool left;
        _leavingViewerForMap = mapWasAt is not null;
        try
        {
            left = !(IsViewerOpen && workspace != _workspace) || await LeaveViewerAskingAsync();
        }
        finally
        {
            _leavingViewerForMap = false;
        }
        if (!left)
        {
            _syncingWorkspace = true;
            try
            {
                ModeBar.SelectedItem = _workspace switch { Workspace.Map => MapTab, Workspace.People => PeopleTab, Workspace.Discover => DiscoverTab, _ => LibraryTab };
            }
            finally
            {
                _syncingWorkspace = false;
            }
            return;
        }
        if (mapWasAt is not null && s_animations)
            RaiseMapOverClosingViewer();
        ShowWorkspace(workspace, mapWasAt, mapControlsWere);
    }

    // While the photo closes for the Map page, the map beside it would otherwise vanish under the fading viewer.
    private bool _leavingViewerForMap;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _mapRaiseTimer;

    /// <summary>The map lies over the fading viewer while it grows into the Map page; afterwards back in its layer.</summary>
    private void RaiseMapOverClosingViewer()
    {
        Canvas.SetZIndex(MapView, 1);
        if (_mapRaiseTimer is null)
        {
            _mapRaiseTimer = DispatcherQueue.CreateTimer();
            _mapRaiseTimer.IsRepeating = false;
            _mapRaiseTimer.Interval = TimeSpan.FromMilliseconds(PhotoGallery.App.Controls.MapPanel.MorphMs + 250);
            _mapRaiseTimer.Tick += (_, _) => Canvas.SetZIndex(MapView, 0);
        }
        _mapRaiseTimer.Stop();
        _mapRaiseTimer.Start();
    }

    private async void ShowWorkspace(Workspace workspace, Windows.Foundation.Point? mapWasAtBefore = null,
                                     (Windows.Foundation.Point?, Windows.Foundation.Point?) mapControlsBefore = default)
    {
        if (workspace == Workspace.People && !ViewModel.AiAllowed)
            workspace = Workspace.Library;
        App.Trace($"workspace: {workspace}");
        // Whether the map was on screen before, and where: the panes change at once in ApplyChrome below (and only then
        // slide), so the map's place is noted first; ApplyMapLayoutAsync glides it from there. Leaving the viewer for the
        // Map page, the caller noted it before the photo closed.
        var mapWasOpen = mapWasAtBefore is not null || IsMapOpen;
        var mapWasAt = mapWasAtBefore
                       ?? (mapWasOpen && MapView.ActualWidth > 0 ? MapView.TransformToVisual(Root).TransformPoint(default) : (Windows.Foundation.Point?)null);
        var mapControlsWere = mapWasAtBefore is not null ? mapControlsBefore : mapWasAt is null ? default : MapView.CaptureControls();
        var photosWereHidden = PhotoArea.Visibility != Visibility.Visible;
        _workspace = workspace;
        _syncingWorkspace = true;
        try
        {
            ModeBar.SelectedItem = workspace switch
            {
                Workspace.Map => MapTab,
                Workspace.People => PeopleTab,
                Workspace.Discover => DiscoverTab,
                _ => LibraryTab, // the albums are part of the Library, picked in the left pane
            };
        }
        finally
        {
            _syncingWorkspace = false;
        }

        if (workspace == Workspace.Albums)
        {
            FolderTree.SelectedItem = null;
            ViewModel.IsAlbumView = true;
        }
        else
        {
            ViewModel.IsAlbumView = false;
        }
        var people = workspace == Workspace.People;
        var discover = workspace == Workspace.Discover;
        PeoplePage.Visibility = people ? Visibility.Visible : Visibility.Collapsed;
        DiscoverPage.Visibility = discover ? Visibility.Visible : Visibility.Collapsed;
        PhotoArea.Visibility = people || discover ? Visibility.Collapsed : Visibility.Visible;
        if (!discover)
            StopDiscoverHero();
        SyncSearchBox();
        TipForWorkspace(workspace);
        ApplyChrome(); // the People page has no use for the filter bar
        var mapLayout = ApplyMapLayoutAsync(mapWasOpen, mapWasAt, mapControlsWere);
        // Back on the photos from the Map or People page: the selected photo is in view, even if it was picked on the map
        // while the grid was hidden (Lasse 2026-11-08).
        if (photosWereHidden && PhotoArea.Visibility == Visibility.Visible)
            RevealSelectionInGrid();
        await mapLayout;
        if (people)
            await ShowPeoplePageAsync();
        else if (discover)
            await ShowDiscoverPageAsync();
    }

    /// <summary>Albums sits in the left pane, between All photos and Folders.</summary>
    private void AlbumsNav_Click(object sender, RoutedEventArgs e)
    {
        ClearBrowseTrees();
        ShowWorkspace(Workspace.Albums);
    }

    // Opening an album, or a folder while the albums are shown, goes back to the photos.
    private void OnAlbumViewChanged()
    {
        if (ViewModel.IsAlbumView && _workspace != Workspace.Albums)
            ShowWorkspace(Workspace.Albums);
        else if (!ViewModel.IsAlbumView && _workspace == Workspace.Albums)
            ShowWorkspace(Workspace.Library);
    }

    /// <summary>Picking a folder, date or place from the People or Discover page shows its photos.</summary>
    private void LeavePeopleWorkspace()
    {
        if (_workspace is Workspace.People or Workspace.Discover)
            ShowWorkspace(Workspace.Library);
    }

    /// <summary>
    /// The Map workspace gives the map the grid's whole width; in the Library the Map button (M) still
    /// puts it beside the grid, for placing photos Geosetter-style, as wide as it was last dragged.
    /// </summary>
    private async Task ApplyMapLayoutAsync(bool? mapWasOpen = null, Windows.Foundation.Point? mapWasAt = null,
                                           (Windows.Foundation.Point?, Windows.Foundation.Point?) mapControlsWere = default)
    {
        var full = _workspace == Workspace.Map;
        var open = full || MapBeside;
        // Where the map was, if it was showing: from there it slides into its new place (side pane <-> Map page).
        // Only a map that was on screen moves; one coming back (e.g. People, then Library) just appears in its place.
        var wasAt = mapWasAt ?? ((mapWasOpen ?? IsMapOpen) && MapView.ActualWidth > 0 ? MapView.TransformToVisual(Root).TransformPoint(default) : (Windows.Foundation.Point?)null);
        var controlsWere = mapWasAt is not null ? mapControlsWere : wasAt is null ? default : MapView.CaptureControls();
        // From the Map page back to the photos the big map stays put and draws in from the left onto the pane, uncovering
        // the photos (Lasse 2026-11-07: a small map flying across from the left looked odd).
        MapView.ClearClip(); // a shrink cut short
        _mapShrinking = !full && MapBeside && wasAt is not null && _mapOnPage && s_animations;
        _mapOnPage = full || _mapShrinking;
        // Beside the grid the map sits in the info pane's column (ApplyChrome); in the Map workspace it
        // takes the photo area's place as well.
        if (!_mapShrinking)
        {
            Grid.SetColumn(MapView, full ? 2 : 4);
            Grid.SetColumnSpan(MapView, full ? 3 : 1);
        }
        MapView.CanPlacePhotos = !full;
        if (full)
            PhotoArea.Visibility = Visibility.Collapsed;
        else if (_workspace is not (Workspace.People or Workspace.Discover))
            PhotoArea.Visibility = Visibility.Visible;
        _infoForced = null;
        ApplyChrome(); // the map takes the info pane's place
        // The selection bar sits over the grid; in the Map workspace there is no grid to sit on.
        _selectionBarAllowed = !full && _workspace != Workspace.Albums;
        ShowSelectionBar(PhotoGrid.SelectedItems.Count > 0);
        if (_mapShrinking)
            ShrinkMapOntoPane(controlsWere);
        else if (wasAt is { } from && IsMapOpen)
            SlideMapFrom(from, controlsWere);
        if (!open)
            return;
        await MapView.StartAsync();
        // While shrinking, the selection is fitted once the map has its new size (ShrinkMapOntoPane).
        RefreshMap(fit: !_mapShrinking);
    }

    /// <summary>
    /// The map glides from where it was to where it is now, so going from the map beside the photos to the Map page
    /// reads as the pane opening up rather than a jump.
    /// </summary>
    private void SlideMapFrom(Windows.Foundation.Point from, (Windows.Foundation.Point?, Windows.Foundation.Point?) controlsWere)
    {
        if (!s_animations)
            return;
        // The page keeps the corner both places share (bottom right) still while the map takes its new size.
        MapView.AnchorNextResize();
        Root.UpdateLayout();
        var to = MapView.TransformToVisual(Root).TransformPoint(default);
        var dx = (float)(from.X - to.X);
        var dy = (float)(from.Y - to.Y);
        if (Math.Abs(dx) < 1 && Math.Abs(dy) < 1)
            return;
        // Onto the Map page the map keeps its bottom right corner and its left and top edges sweep open over the photos
        // and the filter bar, the reverse of ShrinkMapOntoPane; its controls glide to their new places.
        if (dx > 0 && dy >= 0)
        {
            MapView.ClipInsets(dx, dy, 0, 0, () => DispatcherQueue.TryEnqueue(() =>
            {
                MapView.ClearClip();
                MapView.Settle(); // the move always ends with the selected photos in sight
            }));
            Root.UpdateLayout();
            MapView.MorphControlsFrom(controlsWere);
            return;
        }
        MapView.TranslationTransition = null;
        MapView.Translation = new System.Numerics.Vector3(dx, dy, 0);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            MapView.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(PhotoGallery.App.Controls.MapPanel.MorphMs) };
            MapView.Translation = System.Numerics.Vector3.Zero;
        });
        SettleMapAfterMove();
    }

    // Once a move has had time to end (the map at its final size): the selected photos back in sight if they are not.
    private void SettleMapAfterMove()
    {
        if (_mapSettleTimer is null)
        {
            _mapSettleTimer = DispatcherQueue.CreateTimer();
            _mapSettleTimer.Interval = TimeSpan.FromMilliseconds(PhotoGallery.App.Controls.MapPanel.MorphMs + 100);
            _mapSettleTimer.IsRepeating = false;
            _mapSettleTimer.Tick += (_, _) =>
            {
                if (IsMapOpen)
                    MapView.Settle();
            };
        }
        _mapSettleTimer.Stop();
        _mapSettleTimer.Start();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _mapSettleTimer;

    // While the big map draws back onto the side pane it keeps the Map page's place (ApplyChrome leaves its column alone).
    private bool _mapShrinking;

    // The map sits in the Map page's place (columns 2 to 4). ShowWorkspace runs ApplyChrome before ApplyMapLayoutAsync,
    // so ApplyChrome leaves the map there until ApplyMapLayoutAsync has decided whether it shrinks onto the pane.
    private bool _mapOnPage;

    /// <summary>
    /// The big map's left edge slides over to the side pane, uncovering the photos beneath; then the map takes the
    /// pane's place for real and fits the selection there.
    /// </summary>
    private void ShrinkMapOntoPane((Windows.Foundation.Point?, Windows.Foundation.Point?) controlsWere)
    {
        // The pane's width depends on the photos' width, which was nothing while the Map page hid them: lay out once with
        // the photos back, so the edge slides to the pane's real width and nothing is resized again afterwards
        // (Lasse 2026-11-07: the map shrank a little too far, then the pane widened).
        Root.UpdateLayout();
        ApplyChrome(animate: false);
        // The big map keeps the Map page's place and reaches up over the filter bar, where its top was, so nothing jumps;
        // its left and top edges then slide to where the pane's map begins.
        Grid.SetRow(MapView, 1);
        Grid.SetRowSpan(MapView, 3);
        Root.UpdateLayout();
        var pane = MapSplitter.TransformToVisual(Root).TransformPoint(default);
        var map = MapView.TransformToVisual(Root).TransformPoint(default);
        var left = (float)Math.Max(0, pane.X - map.X);
        var top = (float)Math.Max(0, pane.Y - map.Y);
        void Done()
        {
            if (!_mapShrinking)
                return;
            _mapShrinking = false;
            _mapOnPage = false;
            // The page keeps the bottom right corner (all that is still showing) where it is as the map takes the pane's size.
            MapView.AnchorNextResize();
            MapView.ClearClip();
            ApplyChrome();
            if (IsMapOpen)
            {
                RefreshMap(fit: true);
                SettleMapAfterMove();
            }
        }
        if (left < 1 && top < 1)
        {
            Done();
            return;
        }
        MapView.ClipInsets(0, 0, left, top, () => DispatcherQueue.TryEnqueue(Done));
        Root.UpdateLayout();
        MapView.MorphControlsFrom(controlsWere);
    }

    // ---- People workspace ----

    private async Task ShowPeoplePageAsync()
    {
        var version = ++_peoplePageVersion;
        var people = ViewModel.PeopleInViewOrder;
        // While the library is still loading, a hint in the middle says so (U-9) instead of an empty page;
        // the page is shown again once it has loaded.
        var loading = people.Count == 0 && !ViewModel.HasLoaded;
        PeopleLoading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        PeopleLoadingRing.IsActive = loading;
        PeopleEmptyHint.Visibility = people.Count == 0 && ViewModel.HasLoaded ? Visibility.Visible : Visibility.Collapsed;

        // The third view (DS-3): who appears together, as a graph instead of the cards.
        var graph = ViewModel.PeopleSortIndex == 2 && people.Count > 0;
        PeopleGraphHost.Visibility = graph ? Visibility.Visible : Visibility.Collapsed;
        PeopleScroll.Visibility = graph ? Visibility.Collapsed : Visibility.Visible;
        if (graph)
        {
            PeopleCards.Children.Clear();
            await ShowPeopleGraphAsync();
            return;
        }

        // The cards come at once and the faces fill in one after another, in the page's order: a face not
        // found here (e.g. tagged in Windows Live Photo Gallery) is cut from its photo, which takes a moment.
        PeopleCards.Children.Clear();
        var waiting = new List<(Ellipse Face, string Name)>();
        foreach (var person in people)
            PeopleCards.Children.Add(PersonCard(person, waiting));
        FilterPeopleCards();
        foreach (var (face, name) in waiting)
        {
            if (!_latestFaces.TryGetValue(name, out var thumbnail))
                _latestFaces[name] = thumbnail = await ViewModel.GetLatestFaceAsync(name);
            if (version != _peoplePageVersion)
                return; // A newer refresh took over.
            if (thumbnail is not null)
                LoadFaceFill(face, thumbnail);
        }
    }

    // ---- The search box: photos in the Library, people on the People page, albums, places on the Map page ----

    private string _peopleQuery = "", _mapQuery = "", _albumQuery = "";
    private bool _settingSearchText;

    // In the Library it searches the photos (names, captions and tags), a moment after typing stops.
    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs e)
    {
        if (_settingSearchText)
            return;
        switch (_workspace)
        {
            case Workspace.People:
                _peopleQuery = sender.Text;
                FilterPeopleCards();
                break;
            case Workspace.Albums:
                _albumQuery = sender.Text;
                ViewModel.AlbumFilter = sender.Text;
                break;
            case Workspace.Map:
                _mapQuery = sender.Text;
                if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                    SuggestPlaces(sender.Text);
                break;
            default:
                // Searching from Discover searches the photos in the Library.
                if (_workspace == Workspace.Discover && e.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                    ShowWorkspace(Workspace.Library);
                ViewModel.SearchText = sender.Text;
                break;
        }
    }

    // Enter on the People page opens the first person found; on the Map page it finds the place.
    private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs e)
    {
        if (_workspace == Workspace.People && IsPeopleGraphShown)
            FocusFirstInGraph(_peopleQuery);
        else if (_workspace == Workspace.People &&
            PeopleCards.Children.OfType<Button>().FirstOrDefault(b => b.Visibility == Visibility.Visible) is { } card)
            (card.Tag as Action)?.Invoke();
        else if (_workspace == Workspace.Map)
        {
            if (e.ChosenSuggestion is PlaceSuggestion { Found: { } index })
                MapView.GoToPlace(index);
            else if (e.ChosenSuggestion is PlaceSuggestion chosen)
                MapView.FindPlace(chosen.Query);
            else if (!string.IsNullOrWhiteSpace(e.QueryText))
                MapView.FindPlace(e.QueryText);
        }
    }

    /// <summary>
    /// A place offered under the search box on the Map page: one of the places in the photos while typing,
    /// or, after Enter, one of the places OpenStreetMap found (<see cref="Found"/> is its number).
    /// </summary>
    private sealed record PlaceSuggestion(string Text, string Query, int? Found = null)
    {
        public override string ToString() => Text;
    }

    // While typing, the countries and cities of the photos come up; OpenStreetMap is asked only on Enter,
    // as its rules ask (no searching on every key).
    private void SuggestPlaces(string text)
    {
        var query = text.Trim();
        var places = query.Length == 0 ? [] : ViewModel.Places
            .SelectMany(country => country.Children.Prepend(country))
            .Where(p => !p.IsNoPlace && NameSearch.Matches(p.Title, query))
            .Select(p => p.City is null ? p.Country! : $"{p.City}, {p.Country}")
            .Select(name => new PlaceSuggestion(name, name))
            .Take(8)
            .ToList();
        SearchBox.ItemsSource = places;
    }

    private void MapView_PlacesFound(string query, IReadOnlyList<string> names)
    {
        if (_workspace != Workspace.Map)
            return;
        if (names.Count == 0)
        {
            ViewModel.Warn(Tr("No place found for “{0}”.", query));
            return;
        }
        // The map went to the first; the others stay offered in case another was meant.
        SearchBox.ItemsSource = names.Count > 1 ? names.Select((name, i) => new PlaceSuggestion(name, query, i)).ToList() : null;
        SearchBox.IsSuggestionListOpen = names.Count > 1;
    }

    /// <summary>Puts the search text of the page shown in the box, with a hint that says what it finds there.</summary>
    private void SyncSearchBox()
    {
        var text = _workspace switch
        {
            Workspace.People => _peopleQuery,
            Workspace.Map => _mapQuery,
            Workspace.Albums => _albumQuery,
            _ => ViewModel.SearchText,
        };
        _settingSearchText = true;
        try
        {
            if (SearchBox.Text != text)
                SearchBox.Text = text;
        }
        finally
        {
            _settingSearchText = false;
        }
        SearchBox.ItemsSource = null;
        SearchBox.PlaceholderText = _workspace switch
        {
            Workspace.People => Tr("Search people (Ctrl+E)"),
            Workspace.Map => Tr("Find a place (Ctrl+E)"),
            Workspace.Albums => Tr("Search albums (Ctrl+E)"),
            _ => Tr("Search names, tags or what is in the photo (Ctrl+E)"),
        };
    }

    private void FilterPeopleCards()
    {
        var query = _peopleQuery.Trim();
        var shown = 0;
        foreach (var card in PeopleCards.Children.OfType<Button>())
        {
            var match = query.Length == 0 || NameSearch.Matches(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(card), query);
            card.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match)
                shown++;
        }
        var none = shown == 0 && query.Length > 0 && PeopleCards.Children.Count > 0;
        PeopleNoMatch.Text = none ? Tr("Nobody whose name starts with “{0}”.", query) : "";
        PeopleNoMatch.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        _peopleGraphView?.Highlight(query);
    }

    /// <param name="waiting">Takes the faces still to load, to be filled in after the cards are shown.</param>
    private Button PersonCard(TagFilterViewModel person, List<(Ellipse Face, string Name)> waiting)
    {
        var face = new Ellipse
        {
            Width = PersonFace,
            Height = PersonFace,
            Fill = ThemeBrush("CardBackgroundFillColorSecondaryBrush"),
        };
        if (_latestFaces.TryGetValue(person.Tag, out var thumbnail))
        {
            if (thumbnail is not null)
                LoadFaceFill(face, thumbnail);
        }
        else
            waiting.Add((face, person.Tag));

        var card = new StackPanel { Spacing = 6, Width = PersonFace + 24, Padding = new Thickness(0, 8, 0, 8) };
        card.Children.Add(face);
        card.Children.Add(new TextBlock
        {
            Text = person.Tag,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });
        card.Children.Add(new TextBlock
        {
            Text = Tr("{0} photos", person.CountText),
            HorizontalAlignment = HorizontalAlignment.Center,
            FontSize = 12,
            Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
        });

        var button = new Button
        {
            Content = card,
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(4),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
        };
        ToolTipService.SetToolTip(button, Tr("{0} ({1} photos). Click to show only photos with them.", person.Tag, person.CountText));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, person.Tag);
        button.PointerEntered += Tile_PointerEntered;
        button.PointerExited += Tile_PointerExited;
        // All of the person's photos, wherever they are: the folder, month or place browsed before and the
        // other filters are left behind.
        void Open()
        {
            FolderTree.SelectedItem = null;
            ClearAllFilters();
            ViewModel.IsAlbumView = false;
            ViewModel.SelectedFolder = null;
            ViewModel.ShowOnlyPerson(person);
            ShowWorkspace(Workspace.Library);
        }
        button.Click += (_, _) => Open();
        button.Tag = (Action)Open; // for Enter in the search box
        var rename = new MenuFlyoutItem { Text = Tr("Rename…"), Icon = new FontIcon { Glyph = "\uE8AC" } };
        rename.Click += (_, _) => _ = RenamePersonAsync(person.Tag);
        var menu = new MenuFlyout { Items = { ReviewMatchesItem(person.Tag), rename, new MenuFlyoutSeparator() } };
        menu.Items.Add(PersonPrivateItem(person.Tag, menu));
        button.ContextFlyout = menu;
        return button;
    }

    /// <summary>Asks for a person's new name and renames them in every photo; a name already used merges the two.</summary>
    private async Task RenamePersonAsync(string name)
    {
        var box = NameBox(_ => Task.CompletedTask);
        box.Header = Tr("New name");
        box.Text = name;
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = ThemeBrush("TextFillColorSecondaryBrush") };
        ContentDialog? dialog = null;
        void Check()
        {
            var to = box.Text.Trim();
            var other = ViewModel.KnownNames.FirstOrDefault(n => string.Equals(n, to, StringComparison.CurrentCultureIgnoreCase) &&
                                                                 !string.Equals(n, name, StringComparison.CurrentCultureIgnoreCase));
            note.Text = other is null ? Tr("The name is changed in every photo of {0}.", name)
                                      : Tr("{0} is already in your library: the photos of both are joined under that name.", other);
            if (dialog is not null)
                dialog.IsPrimaryButtonEnabled = to.Length > 0 && !string.Equals(to, name, StringComparison.Ordinal);
        }
        box.TextChanged += (_, _) => Check();
        dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Rename {0}", name),
            Content = new StackPanel { Spacing = 8, MinWidth = 320, Children = { box, note } },
            PrimaryButtonText = Tr("Rename"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        Check();
        if (await dialog.ShowThemedAsync() != ContentDialogResult.Primary)
            return;
        await ViewModel.RenamePersonAsync(name, box.Text);
    }
}
