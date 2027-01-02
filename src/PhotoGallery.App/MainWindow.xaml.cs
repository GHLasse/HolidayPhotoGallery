using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PhotoGallery.App.Controls;
using PhotoGallery.App.Imaging;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Cloud;
using PhotoGallery.Core.Editing;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Localization;
using PhotoGallery.Core.Slideshow;
using PhotoGallery.Core.Tagging;
using PhotoGallery.Core.Updates;
using PhotoGallery.Core.Viewing;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

public sealed partial class MainWindow : Window
{
    private bool _syncingTimeZone;
    private bool _syncingCamera;
    private List<PhotoItemViewModel> _viewerItems = [];
    private int _viewerIndex;
    private int _viewerLoadVersion;
    private bool _handlingSelection;
    private bool _selectionChangedAgain;
    private bool _selectingFromMap;
    private DecodedImage? _viewerPixels;
    private byte[]? _autoCurve;
    private bool _cropping, _autoLight; // the crop frame and Enhance light, previewed until Save (Edit pane)
    // The crop kept when the crop tool is put away with Done: fractions of the photo, saved with the edit (3.7).
    private Rect? _appliedCrop;
    private (int Ratio, bool Turned)? _appliedCropShape; // the crop shape the applied crop was drawn with
    private double _straightenAtCropStart; // so Cancel in the crop card can put it back

    public MainWindow()
    {
        InitializeComponent();
        AutoTagIcon.Data = AppIcons.Geometry(AppIcons.TagSparkle);
        LookUpPlaceIcon.Data = AppIcons.Geometry(AppIcons.PlaceText);
        FindPeopleInAllIcon.Data = AppIcons.Geometry(AppIcons.FindPeople);
        // Arabic and other right-to-left languages mirror the whole window.
        if (Strings.RightToLeft)
            Root.FlowDirection = FlowDirection.RightToLeft;
        SystemBackdrop = new MicaBackdrop();
        RestorePlacement();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        SetUpFrame();
        BuildSelectionBar();
        ViewModel.FeaturesChanged += ApplyFeatures;
        ApplyFeatures();

        SetUpZoom();
        SetUpTimeline();
        SetUpClickToDeselect();
        SetUpRatingRow();
        SetUpPeopleTyping();
        SetUpFilterSearch();
        SetUpMoreDetails();
        SetUpAutoSave();
        PrepareSuggestions(TagBox);
        ShowPhotoGroups();
        CompareLayer.RatingChanged += RateInCompareAsync;
        CompareLayer.EditRequested += EditFromCompare;
        CompareLayer.IsStackTop = item => item.IsBestShot && ViewModel.StackOf(item) is { Count: > 1 };
        CompareLayer.FlagRequested += item => ViewModel.ToggleFlagAsync((PhotoItemViewModel[])[item]);
        CompareLayer.RejectRequested += item => ViewModel.ToggleRejectAsync((PhotoItemViewModel[])[item]);
        CompareLayer.CloseRequested += CloseCompare;
        CompareLayer.NavigateRequested += CompareNavigate;
        CompareLayer.OpenRequested += OpenFromCompare;
        SlideshowLayer.Ended += Slideshow_Ended;
        SlideshowLayer.SaveVideoRequested += script => _videoPending = script;
        SlideshowLayer.PlayAgainRequested += () => _replayPending = true;
        CompareLayer.HintFor = ViewModel.QualityHintText;
        CompareLayer.IgnoreHintRequested += item => ViewModel.IgnoreQualityHintsAsync((PhotoItemViewModel[])[item]);
        CompareLayer.GroupStepRequested += step => _ = StepShotGroupAsync(step);
        CompareLayer.MenuItemsFor = StackMenuItems;

        MapView.AssignRequested += async (items, position) =>
        {
            await ViewModel.SetLocationAsync(items, position);
            RefreshMap(fit: false);
        };
        MapView.AssignEachRequested += async placed =>
        {
            await ViewModel.SetLocationsAsync(placed);
            RefreshMap(fit: false);
        };
        MapView.Estimator = ViewModel.EstimateLocationsAsync;
        MapView.DirectionRequested += async (item, degrees) =>
        {
            await ViewModel.SetDirectionAsync(item, degrees);
            RefreshMap(fit: false);
        };
        MapView.RemoveRequested += async items =>
        {
            await ViewModel.SetLocationAsync(items, null);
            RefreshMap(fit: false);
        };
        MapView.PhotoClicked += MapPhotoClicked;
        MapView.PhotoOpened += MapPhotoOpened;
        MapView.PhotoShown += MapPhotoShown;
        MapView.PlacesFound += MapView_PlacesFound;
        MapView.TracksToggled += () => _ = ShowTrackLineAsync();

        // Must finish before the handler returns: an awaited shutdown never completed, because the app
        // exits at the first await, leaving ExifTool running and the app folder locked.
        Closed += (_, _) =>
        {
            // The app must really end once its window is gone: a process left behind without a window kept the
            // app's files open, so the next update's Setup could not replace them (code 5). If shutting down
            // hangs (a background job holding the index, a stuck helper), it is ended after 10 seconds.
            new Thread(() =>
            {
                Thread.Sleep(TimeSpan.FromSeconds(10));
                App.Trace("The app had not ended 10 s after its window closed; ending it.");
                System.Diagnostics.Process.GetCurrentProcess().Kill();
            }) { IsBackground = true, Name = "exit watchdog" }.Start();
            SavePlacement();
            ViewModel.SaveLastPlace(CurrentPlace());
            ViewModel.Dispose();
            App.Ended();
        };
        AppWindow.Closing += AppWindow_Closing;
        ViewModel.Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MetadataEditorViewModel.TimeZones) or nameof(MetadataEditorViewModel.TimeZoneIndex))
                SyncTimeZoneCombo();
            else if (e.PropertyName is nameof(MetadataEditorViewModel.Tags))
                ShowTagBadges();
            else if (e.PropertyName is nameof(MetadataEditorViewModel.Items))
            {
                _ = ShowQualityBadgesAsync();
                _ = ShowGpsTimeZoneAsync();
            }
        };
        SyncTimeZoneCombo();
        TimeZoneTyping.Attach(TimeZoneCombo);
        // The wheel scrolls the side panes and the People page wherever the pointer is (gaps, text boxes, combo boxes).
        foreach (var scroller in new[] { InfoPane, EditScroll, PeopleScroll })
            WheelChain.Attach(scroller);
        PeopleSortCombo.SelectedIndex = ViewModel.PeopleSortIndex;
        FillAlbumSortCombo();
        foreach (var (_, label) in PhotoSort.All)
            SortCombo.Items.Add(label);
        SortCombo.SelectedIndex = ViewModel.SortIndex;
        ViewModel.PhotoChangedOutside += OnPhotoChangedOutside;
        _ = ShowFavouriteAppsAsync();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.Cameras) or nameof(MainViewModel.CameraIndex))
                SyncCameraCombo();
            else if (e.PropertyName is nameof(MainViewModel.SearchText))
                SyncSearchBox();
            else if (e.PropertyName is nameof(MainViewModel.SortIndex))
                SortCombo.SelectedIndex = ViewModel.SortIndex;
            else if (e.PropertyName is nameof(MainViewModel.FavouriteApps))
                _ = ShowFavouriteAppsAsync();
            else if (e.PropertyName is nameof(MainViewModel.UnnamedFacesOnly) && ViewModel.UnnamedFacesOnly)
                _ = OfferFindingFacesAsync();
            else if (e.PropertyName is nameof(MainViewModel.PeopleByName))
            {
                ApplyPeopleSearch();
                _ = ShowTopPeopleAsync();
                if (_workspace == Workspace.People)
                    _ = ShowPeoplePageAsync();
            }
            else if (e.PropertyName is nameof(MainViewModel.IsAlbumView))
            {
                OnAlbumViewChanged();
                ShowFilterBadges();
            }
            else if (e.PropertyName is nameof(MainViewModel.IsBusy) or nameof(MainViewModel.StatusText))
                ApplyBusyGates();
            else if (e.PropertyName is nameof(MainViewModel.HasLoaded) && _workspace == Workspace.Discover)
                _ = ShowDiscoverPageAsync();
            else if (e.PropertyName is nameof(MainViewModel.HasLoaded) && _workspace == Workspace.People)
                _ = ShowPeoplePageAsync();
            else if (e.PropertyName is nameof(MainViewModel.Photos))
            {
                var renamed = _renamedPaths;
                _renamedPaths = null;
                var place = NoteSelectionPlace();
                // Renamed photos are found again by their new paths.
                place = (place.Paths.Select(p => PhotoOnShow.Now(p, renamed)).ToList(),
                         place.Anchor is null ? null : PhotoOnShow.Now(place.Anchor, renamed), place.Y,
                         place.Neighbours.Select(p => PhotoOnShow.Now(p, renamed)).ToList());
                ShowPhotoGroups();
                KeepSelectionPlace(place);
                FollowViewerToNewList(renamed);
                DispatcherQueue.TryEnqueue(RevealPendingPhoto);
                ShowFilterBadges();
                _ = ShowTopPeopleAsync();
                if (IsMapOpen)
                    RefreshMap(fit: false);
            }
        };
        SyncCameraCombo();
        ViewModel.PhotosRenamed += renamed => _renamedPaths = renamed;
        ViewModel.FacesChanged += () => _ = RefreshPeoplePanelAsync();
        ViewModel.FacesChanged += ForgetLatestFaces;
        ViewModel.PrivacyChanging += HideFacesForPrivacy;
        ViewModel.PrivacyChanged += ShowPagesAfterPrivacyChange;
        ViewModel.Notices.CollectionChanged += (_, _) => ShowNotices();
        ViewModel.ReviewDuplicatesRequested += ViewModel_ReviewDuplicatesRequested;
        ViewModel.FlagsChanged += SyncFlagButton;
        ViewModel.ReleaseVideo = LetGoOfVideoAsync;
        ViewModel.VideoReleased += PlayVideoAgain;
        ViewModel.HealthChanged += () => _ = ShowRepairAsync();
        // A photo Windows has no thumbnail of shows decoded in the grid; Repair offers to renew its thumbnail.
        PhotoItemViewModel.WindowsThumbnailMissing += item => _ = ViewModel.NoteWindowsThumbnailMissingAsync(item);
        // handledEventsToo: the grid marks some keys as handled although it does nothing with them.
        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(Root_KeyDown), true);
        // The background jobs wait while the user is clicking, typing or scrolling (MainViewModel.Background.cs).
        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => ViewModel.NoteUserActivity()), true);
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => ViewModel.NoteUserActivity()), true);
        Root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => ViewModel.NoteUserActivity()), true);
        // The text box handles the press itself, so it is caught with handled events too.
        DateBox.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(DateBox_PointerPressed), true);
        // handledEventsToo: a slider or button with the focus (such as Brush size) must not swallow [ and ].
        Root.AddHandler(UIElement.CharacterReceivedEvent,
            new Windows.Foundation.TypedEventHandler<UIElement, CharacterReceivedRoutedEventArgs>(Root_CharacterReceived), true);
        Root.ActualThemeChanged += Root_ActualThemeChanged;
        ApplyAppearance(ViewModel.Theme, ViewModel.Palette);
        _ = ViewModel.InitializeAsync();
        Root.Loaded += (_, _) =>
        {
            OpenStartPage();
            ReportLastUpdate();
            _ = CheckForUpdatesLaterAsync();
        };
    }

    // The start page chosen in Settings › App: the albums (the way into the trips), all photos with the
    // folders open, or where the app was when it closed.
    private void OpenStartPage()
    {
        var place = ViewModel.StartPage switch
        {
            "folders" => "folders",
            "last" => ViewModel.LastPlace ?? "albums",
            _ => "albums",
        };
        if (place.StartsWith("folder:", StringComparison.Ordinal) && place[7..] is var folder)
        {
            if (Directory.Exists(folder))
                ViewModel.ShowFolder(folder);
            return;
        }
        switch (place)
        {
            case "albums":
                // With no albums yet the album view says how to make one, with a button to the folders.
                ClearBrowseTrees();
                ShowWorkspace(Workspace.Albums);
                break;
            case "folders":
                SetNavFolded(false);
                OpenNavSection(FoldersHeading, true);
                break;
            case "map":
                ShowWorkspace(Workspace.Map);
                break;
            case "people":
                ShowWorkspace(Workspace.People);
                break;
            case "discover":
                ShowWorkspace(Workspace.Discover);
                break;
        }
    }

    // Where the app is, for the start page "Where I left off".
    private string CurrentPlace() => _workspace switch
    {
        Workspace.Albums => "albums",
        Workspace.Map => "map",
        Workspace.People => "people",
        Workspace.Discover => "discover",
        _ => ViewModel.SelectedFolder is { } folder ? "folder:" + folder.FullPath : "all",
    };

    // The list always goes in before the index; a combo box throws when given an index it doesn't have.
    private void SyncTimeZoneCombo()
    {
        _syncingTimeZone = true;
        try
        {
            var zones = ViewModel.Editor.TimeZones;
            if (!ReferenceEquals(TimeZoneCombo.ItemsSource, zones))
                TimeZoneCombo.ItemsSource = zones;
            var index = ViewModel.Editor.TimeZoneIndex;
            TimeZoneCombo.SelectedIndex = index >= 0 && index < zones.Count ? index : -1;
        }
        finally
        {
            _syncingTimeZone = false;
        }
    }

    private void SyncCameraCombo()
    {
        _syncingCamera = true;
        try
        {
            var cameras = ViewModel.Cameras;
            if (!ReferenceEquals(CameraCombo.ItemsSource, cameras))
                CameraCombo.ItemsSource = cameras;
            var index = ViewModel.CameraIndex;
            CameraCombo.SelectedIndex = index >= 0 && index < cameras.Count ? index : 0;
        }
        finally
        {
            _syncingCamera = false;
        }
    }

    private void CameraCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingCamera && CameraCombo.SelectedIndex >= 0)
            ViewModel.CameraIndex = CameraCombo.SelectedIndex;
    }

    private void TimeZoneCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingTimeZone && TimeZoneCombo.SelectedIndex >= 0)
            ViewModel.Editor.TimeZoneIndex = TimeZoneCombo.SelectedIndex;
    }

    public MainViewModel ViewModel { get; } = new();

    private nint WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    private List<PhotoItemViewModel> SelectedPhotos => PhotoGrid.SelectedItems.OfType<PhotoItemViewModel>().ToList();

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
            await ViewModel.AddFolderAsync(folder.Path);
    }

    private async void RemoveFolderMenu_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FolderNodeViewModel { IsRoot: true } folder)
            await ViewModel.RemoveFolderAsync(folder);
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        if (!WaitsForBusyWork())
            await ViewModel.RescanAndReportAsync();
    }

    private void AllPhotos_Click(object sender, RoutedEventArgs e)
    {
        FolderTree.SelectedItem = null;
        ClearBrowseTrees();
        LeavePeopleWorkspace();
        ViewModel.IsAlbumView = false;
        ViewModel.SelectedFolder = null;
        // On the Map page it always zooms to every photo, even when nothing else changed (Lasse 2026-11-07).
        if (_workspace == Workspace.Map)
        {
            _mapFitAllNext = true;
            RefreshMap(fit: true);
        }
    }

    // A year, month, country or city is a place to browse, like a folder: picking one replaces the others.
    private void DateTree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is not DateNodeViewModel node)
            return;
        FolderTree.SelectedItem = null;
        PlaceTree.SelectedItem = null;
        ViewModel.SelectedPlace = null;
        LeavePeopleWorkspace();
        ViewModel.ShowDate(node);
    }

    private void PlaceTree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is not PlaceNodeViewModel node)
            return;
        FolderTree.SelectedItem = null;
        DateTree.SelectedItem = null;
        ViewModel.ClearDateFromTree();
        LeavePeopleWorkspace();
        ViewModel.ShowPlace(node);
    }

    private void ClearBrowseTrees()
    {
        DateTree.SelectedItem = null;
        PlaceTree.SelectedItem = null;
        ViewModel.ClearDateFromTree();
        ViewModel.SelectedPlace = null;
    }

    // Closing while a long job or an upload runs would cut it off half way, so the app asks first.
    private bool _closeConfirmed;

    private async void AppWindow_Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        // Details still being written in the background are finished first: they take a moment, not a choice.
        if (ViewModel.Editor.IsDirty || ViewModel.HasPendingSaves)
        {
            args.Cancel = true;
            var taken = await ViewModel.SaveEditsAsync();
            await ViewModel.WaitForSavesAsync();
            if (taken)
                Close(); // else the panel shows the date to fix
            return;
        }
        if (_closeConfirmed || !(ViewModel.IsBusy || ViewModel.IsUploading))
            return;
        args.Cancel = true;
        var doing = string.Join(" ", new[] { ViewModel.IsBusy ? ViewModel.StatusText : "", ViewModel.IsUploading ? ViewModel.UploadText : "" }
            .Where(t => t.Length > 0));
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Close while work is running?"),
            Content = new TextBlock
            {
                Text = Tr("The app is still busy: {0} Closing it stops this; the photos already done keep their changes.", doing),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = Tr("Close anyway"),
            CloseButtonText = Tr("Keep working"),
            DefaultButton = ContentDialogButton.Close,
        };
        ContentDialogResult answer;
        try
        {
            answer = await dialog.ShowThemedAsync();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return; // another dialog is open; the window stays
        }
        if (answer != ContentDialogResult.Primary)
            return;
        ViewModel.StopBusyWork();
        ViewModel.CancelUpload();
        _closeConfirmed = true;
        Close();
    }

    private void SortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SortCombo.SelectedIndex >= 0)
            ViewModel.SortIndex = SortCombo.SelectedIndex;
    }

    // The list stays as it is while photos are edited, so they don't vanish under the pointer; this runs the filters again
    // on the current details. One search off the UI thread, like any filter change (the selection is kept by SelectPhotos).
    private void ReapplyFilters_Click(object sender, RoutedEventArgs e) => ReapplyFilters();

    private void ReapplyFilters()
    {
        if (ViewModel.ActiveFilterCount > 0)
            _ = ViewModel.SearchAsync();
    }

    private void ClearFilters_Click(object sender, RoutedEventArgs e) => ClearAllFilters();

    private void ClearAllFilters()
    {
        ClearBrowseTrees(); // a month or place from the left pane is a filter too, and names the grid
        ViewModel.SearchText = "";
        ViewModel.MinRating = 0;
        ViewModel.UnratedOnly = false;
        ViewModel.FlaggedOnly = false;
        ViewModel.RejectedOnly = false;
        ViewModel.MediaIndex = 0;
        ViewModel.WithoutTags = false;
        ViewModel.UnnamedFacesOnly = false;
        ViewModel.WithoutLocation = false;
        ViewModel.WithoutDate = false;
        ViewModel.DamagedOnly = false;
        ViewModel.QualityHintsOnly = false;
        ViewModel.SelectedPlace = null;
        ViewModel.OnGoogleOnly = false;
        ViewModel.NotOnGoogleOnly = false;
        ViewModel.OnOneDriveOnly = false;
        ViewModel.NotOnOneDriveOnly = false;
        ViewModel.TakenFrom = null;
        ViewModel.TakenTo = null;
        ViewModel.CameraIndex = 0;
        foreach (var tag in ViewModel.Tags)
            tag.IsSelected = false;
        ViewModel.ClearPeopleFilter();
        _ = ViewModel.StopSimilarAsync();
    }

    // ---- Keyboard shortcuts, like Lightroom ----

    private static bool IsDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    // Typing in a text box, a search box, a date picker or a list such as the time zones must not set ratings
    // or open views. With a list open the focus is on one of its entries, which typing searches too (D-3:
    // "EST" opened the photo on E, and digits rated it instead of finding "+8").
    private bool IsTyping() =>
        FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or CalendarDatePicker or CalendarView or CalendarViewDayItem or TimePicker or ComboBox or ComboBoxItem;

    private async void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (IsSlideshowOn)
            return; // the slideshow has its own keys
        if (_keyMarkedByDateBox)
        {
            _keyMarkedByDateBox = false;
            return;
        }
        if (e.Key == VirtualKey.F11)
        {
            e.Handled = true;
            ToggleFullScreen();
            return;
        }
        if (e.Key == VirtualKey.F1)
        {
            e.Handled = true;
            await ShowShortcutsAsync();
            return;
        }
        // The compare view handles its own keys; Ctrl and Alt combinations belong to buttons and menus.
        if (CompareLayer.Visibility == Visibility.Visible || IsTyping() ||
            IsDown(VirtualKey.Control) || IsDown(VirtualKey.Menu) || IsDown(VirtualKey.LeftWindows))
        {
            return;
        }

        var stars = StarsFor(e.Key);
        if (IsDown(VirtualKey.Shift))
            stars = -1; // Shift+number types symbols such as "?" on some keyboards.

        if (IsViewerOpen)
        {
            // A rating, flag or edit right after a held arrow key goes to the photo the steps ended on, with the
            // details showing it, even if the viewer hasn't caught up with it yet.
            if (e.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.A or VirtualKey.D))
                CatchUpViewerStep();
            if (e.Key == VirtualKey.E)
            {
                e.Handled = true;
                ToggleViewerEdit();
                return;
            }
            if (e.Key == VirtualKey.H && _viewerPixels is not null)
            {
                e.Handled = true;
                ToggleRetouchTool(IsDown(VirtualKey.Shift) ? RetouchTool.Erase : RetouchTool.Spot);
                return;
            }
            if (e.Key == VirtualKey.J && _viewerPixels is not null)
            {
                e.Handled = true;
                ToggleRetouchTool(RetouchTool.RedEye);
                return;
            }
            if (ViewerItem is not { } item || IsEditing)
                return;
            if (stars >= 0)
            {
                e.Handled = true;
                await ViewModel.SetRatingAsync(item, stars);
                AfterMarkInViewer();
            }
            else if (e.Key == VirtualKey.P)
            {
                e.Handled = true;
                await ViewModel.ToggleFlagAsync((PhotoItemViewModel[])[item]);
                AfterMarkInViewer();
            }
            else if (e.Key == VirtualKey.X)
            {
                e.Handled = true;
                await ViewModel.ToggleRejectAsync((PhotoItemViewModel[])[item]);
                AfterMarkInViewer();
            }
            else if (e.Key == VirtualKey.G)
            {
                e.Handled = true;
                CloseViewer();
            }
            else if (e.Key == VirtualKey.L)
            {
                e.Handled = true;
                CycleViewerLights();
            }
            else if (e.Key == VirtualKey.I)
            {
                e.Handled = true;
                ToggleViewerDetails();
            }
            else if (e.Key == VirtualKey.M)
            {
                e.Handled = true;
                ToggleViewerMap();
            }
            return;
        }

        var selected = SelectedPhotos;
        if (stars >= 0)
        {
            e.Handled = true;
            await ViewModel.SetRatingAsync(selected, stars);
            if (!ViewModel.Editor.IsDirty)
                ViewModel.Editor.Load(SelectedPhotos);
            return;
        }
        switch (e.Key)
        {
            case VirtualKey.P:
                e.Handled = true;
                await ViewModel.ToggleFlagAsync(selected);
                break;
            case VirtualKey.X:
                e.Handled = true;
                await ViewModel.ToggleRejectAsync(selected);
                break;
            case VirtualKey.E when selected.Count > 0:
                e.Handled = true;
                OpenViewer(selected[0]);
                break;
            case VirtualKey.C:
                e.Handled = true;
                OpenCompare(selected);
                break;
            case VirtualKey.I:
                e.Handled = true;
                ToggleInfoPane();
                break;
            // Wherever the focus is (not only on the grid), like File Explorer.
            case VirtualKey.F2 when selected.Count > 0:
                e.Handled = true;
                await RenamePhotosAsync();
                break;
            case VirtualKey.M when _workspace == Workspace.Library:
                e.Handled = true;
                _ = SetSidePaneAsync(MapBeside ? SidePane.Info : SidePane.Map);
                break;
        }
    }

    // "?", "[" and "]" are different keys on every keyboard layout (on a German one [ and ] need AltGr, which
    // Windows reports as Ctrl+Alt), so they are caught as typed characters.
    private async void Root_CharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (e.Handled || IsTyping() || CompareLayer.Visibility == Visibility.Visible)
            return;
        if (e.Character == '?')
        {
            e.Handled = true;
            await ShowShortcutsAsync();
        }
        else if (e.Character == '\\' && IsViewerOpen && EditBeforeButton.IsEnabled)
        {
            // \ shows the photo before the changes, like Lightroom.
            e.Handled = true;
            ToggleBefore();
        }
        else if (IsViewerOpen && ChosenRetouchTool is not null && Retouch.BrushKeyStep(e.Character) is var step and not 0)
        {
            // [ and ] (or - and +) make the retouch brush smaller and larger.
            e.Handled = true;
            ChangeBrushSize(larger: step > 0);
        }
    }

    private void ToggleFullScreen()
    {
        // Full screen has no window buttons, so the title bar goes too (MainWindow.FullScreenFrame).
        if (IsFullScreen)
            LeaveFullScreen();
        else
            EnterFullScreen();
    }

    private bool _showingShortcuts;

    /// <summary>The keyboard shortcuts in groups, for the ? dialog, the Settings tab and the command box.</summary>
    private static (string Group, (string Keys, string What)[] Keys)[] Shortcuts() =>
    [
        (Tr("Move around"),
        [
            ("← →", Tr("Previous or next photo in the viewer and compare")),
            ("W A S D", Tr("Like the arrow keys: move in the grid, previous or next photo in the viewer and compare")),
            (Tr("E or Enter"), Tr("Show the photo large (Enter with several photos: compare them)")),
            ("G", Tr("Back to the grid")),
            ("Esc", Tr("Close the viewer or compare")),
            ("Tab", Tr("Next photo in compare")),
            (Tr("Mouse wheel"), Tr("Zoom the photo in the viewer; drag to move it, double-click to fit it again")),
        ]),
        (Tr("Views and panes"),
        [
            ("Ctrl+1  2  3  4", Tr("Library, Map, People or Discover")),
            ("C", Tr("Compare the selected photos")),
            ("M", Tr("Show or hide the map")),
            ("I", Tr("Show or hide the info pane")),
            ("Tab", Tr("Hide or show the side panes")),
            ("Shift+Tab", Tr("Hide or show the side panes and the filter bar")),
            ("L", Tr("Dim the room around the photo in the viewer (press again for black)")),
            ("F11", Tr("Full screen")),
            ("F12", Tr("Slideshow of the photos listed, or of the selected ones (Space pauses, arrows go back and on, Esc ends)")),
            ("Ctrl+E  Ctrl+F", Tr("Search")),
            ("Ctrl+Shift+F", Tr("Go to the folder of the selected photos, with them selected")),
            ("Ctrl+Shift+A", Tr("Go to the album of the selected photos, with them selected")),
        ]),
        (Tr("Mark"),
        [
            ("0 – 5", Tr("Rate the selected photos (0 removes the rating)")),
            ("P", Tr("Flag or unflag the selected photos")),
            ("X", Tr("Reject the selected photos, or take the mark off")),
        ]),
        (Tr("Edit and describe"),
        [
            ("Ctrl+,  Ctrl+.", Tr("Rotate left or right")),
            ("E", Tr("Show or hide the Edit pane in the viewer: quick fixes, crop, light and colour")),
            ("H", Tr("Remove spots in the viewer; Shift+H the magic eraser")),
            ("J", Tr("Fix red eyes in the viewer")),
            ("[ ]  - +", Tr("Make the retouch brush smaller or larger")),
            ("R", Tr("Crop the photo in the viewer")),
            ("Enter", Tr("Apply the crop and straightening and go on editing")),
            ("Ctrl+U", Tr("Adjust contrast and brightness automatically in the viewer")),
            ("Ctrl+Shift+U", Tr("Make dull colours livelier in the viewer")),
            ("\\", Tr("Show the photo in the viewer as it was before the changes")),
            ("Y", Tr("Show the photo before and after the changes side by side; drag the line across it")),
            ("Ctrl+S", Tr("Save the changes in the viewer; Ctrl+Shift+S saves them as a copy")),
            ("Esc", Tr("Cancel the crop or put away the retouch brush; once more goes back to the gallery")),
            ("Ctrl+Z", Tr("Undo the last change: rating, flag, reject, tags, rename or move")),
            ("Ctrl+Shift+D", Tr("Adjust the date and time of the selected photos")),
            ("↑ ↓", Tr("In the Date taken box: change the year, month, day, hour, minute or second at the cursor")),
            ("Alt+↓", Tr("In the Date taken box: pick the date and time from a calendar")),
            ("Ctrl+Shift+C", Tr("Copy the details of the photo (location, date, camera, tags …)")),
            ("Ctrl+Shift+V", Tr("Paste details onto the selected photos")),
        ]),
        (Tr("Files"),
        [
            ("F2", Tr("Rename the selected photos")),
            ("Ctrl+C", Tr("Copy the photo files, to paste them in File Explorer or another folder")),
            ("Ctrl+V", Tr("Paste copied photo files into the folder shown, or open a copied web address in Import from a website")),
            ("Ctrl+D", Tr("Make a copy of the selected photos")),
            ("Del", Tr("Move the selected photos to the Recycle Bin (asks first)")),
            ("Ctrl+I", Tr("Import from a phone, camera or SD card")),
            ("F5", Tr("Look for new, changed and deleted photos")),
            ("Ctrl+Shift+R", Tr("Reapply the filters to the current details of the photos")),
        ]),
        (Tr("Help"),
        [
            ("Ctrl+K", Tr("Find any command by typing a few letters of its name")),
            (Tr("? or F1"), Tr("This list")),
        ]),
    ];

    /// <summary>The shortcuts as lists under group headings, side by side in <paramref name="columns"/> columns.</summary>
    private static Grid ShortcutList(int columns = 1)
    {
        var groups = Shortcuts();
        var stacks = new StackPanel[columns];
        var outer = new Grid { ColumnSpacing = 40 };
        for (var c = 0; c < columns; c++)
        {
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            stacks[c] = new StackPanel { Spacing = 20 };
            Grid.SetColumn(stacks[c], c);
            outer.Children.Add(stacks[c]);
        }

        // Each group goes to the column that is shortest so far, so the columns end about level.
        var lengths = new int[columns];
        foreach (var (title, keys) in groups)
        {
            var column = Array.IndexOf(lengths, lengths.Min());
            lengths[column] += keys.Length + 2;
            var grid = new Grid { ColumnSpacing = 24, RowSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < keys.Length; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var key = new TextBlock { Text = keys[i].Keys, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
                var what = new TextBlock { Text = keys[i].What, TextWrapping = TextWrapping.Wrap };
                Grid.SetRow(key, i);
                Grid.SetRow(what, i);
                Grid.SetColumn(what, 1);
                grid.Children.Add(key);
                grid.Children.Add(what);
            }
            stacks[column].Children.Add(new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                    grid,
                },
            });
        }
        return outer;
    }

    private async Task ShowShortcutsAsync()
    {
        if (_showingShortcuts || IsDialogOpen())
            return;
        var grid = ShortcutList(columns: 2);
        _showingShortcuts = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = Tr("Keyboard shortcuts"),
                Content = new ScrollViewer { Content = grid, MaxHeight = 560 },
                PrimaryButtonText = Tr("Find a command… (Ctrl+K)"),
                CloseButtonText = Tr("Close"),
                DefaultButton = ContentDialogButton.Close,
            };
            dialog.Resources["ContentDialogMaxWidth"] = 960.0;
            if (await dialog.ShowThemedAsync() == ContentDialogResult.Primary)
                await ShowCommandBoxAsync();
        }
        finally
        {
            _showingShortcuts = false;
        }
    }

    // Only one dialog can be open at a time; ShowAsync throws for a second one.
    private bool IsDialogOpen() =>
        Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Any(p => p.Child is ContentDialog);

    // ---- Flags ----

    private async void Flag_Click(object sender, RoutedEventArgs e) => await ViewModel.ToggleFlagAsync(SelectedPhotos);

    private void SyncFlagButton() => SyncFlagButton(SelectedPhotos);

    private void SyncFlagButton(IReadOnlyList<PhotoItemViewModel> photos)
    {
        FlagButton.IsChecked = photos.Count > 0 && photos.All(p => p.Photo.Flagged);
        RejectButton.IsChecked = photos.Count > 0 && photos.All(p => p.Photo.Rejected);
    }

    private async void Reject_Click(object sender, RoutedEventArgs e) => await ViewModel.ToggleRejectAsync(SelectedPhotos);

    private async void RecycleRejected_Click(object sender, RoutedEventArgs e)
    {
        if (WaitsForBusyWork())
            return;
        var rejected = ViewModel.ShownRejectedPhotos;
        if (rejected.Count == 0)
            return;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Move rejected photos to the Recycle Bin?"),
            Content = new TextBlock
            {
                Text = Tr("{0:N0} rejected photo(s) shown here, with their earlier versions, go to the Recycle Bin. You can restore them from there until it is emptied.", rejected.Count),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = Tr("Move to Recycle Bin"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowThemedAsync() == ContentDialogResult.Primary)
        {
            App.Trace($"recycle bin: {rejected.Count} rejected photos");
            await ViewModel.RecycleRejectedAsync();
            App.Trace("recycle bin: done");
        }
    }

    // ---- Banners ----

    private void ShowNotices()
    {
        // Bars already shown stay, so only a new one slides in and the others move up when one goes.
        var notices = ViewModel.Notices.ToList();
        App.Trace($"banners: {notices.Count}");
        foreach (var old in NoticePanel.Children.OfType<InfoBar>().Where(b => b.Tag is not Notice n || !notices.Contains(n)).ToList())
            NoticePanel.Children.Remove(old);
        for (var i = 0; i < notices.Count; i++)
        {
            var at = NoticePanel.Children.ToList().FindIndex(c => ReferenceEquals((c as FrameworkElement)?.Tag, notices[i]));
            if (at == i)
                continue;
            if (at >= 0)
                NoticePanel.Children.RemoveAt(at);
            NoticePanel.Children.Insert(i, NoticeBar(notices[i]));
        }
    }

    // Black or white, whichever reads better on the colour.
    private static Windows.UI.Color Readable(Windows.UI.Color back)
    {
        static double Linear(byte c)
        {
            var v = c / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        var luminance = 0.2126 * Linear(back.R) + 0.7152 * Linear(back.G) + 0.0722 * Linear(back.B);
        return luminance > 0.179 ? Windows.UI.Color.FromArgb(255, 0x1B, 0x1B, 0x1B) : Windows.UI.Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
    }

    private InfoBar NoticeBar(Notice notice)
    {
        var bar = new InfoBar
        {
            Tag = notice,
            Message = notice.Message,
            IsOpen = true,
            Severity = notice.Severity switch
            {
                NoticeSeverity.Error => InfoBarSeverity.Error,
                NoticeSeverity.Warning => InfoBarSeverity.Warning,
                _ => InfoBarSeverity.Informational,
            },
        };
        // Informational bars are grey by default; Lasse asked for blue ones. The bars float over the photos, so
        // they get solid colours of their own for the mode the window shows, and text that stays readable on
        // them whatever palette is chosen (WinUI's see-through tints left white text on light yellow).
        var dark = Root.ActualTheme == ElementTheme.Dark;
        var back = (notice.Severity, dark) switch
        {
            (NoticeSeverity.Error, false) => Windows.UI.Color.FromArgb(255, 0xFD, 0xE7, 0xE9),
            (NoticeSeverity.Error, true) => Windows.UI.Color.FromArgb(255, 0x44, 0x27, 0x26),
            (NoticeSeverity.Warning, false) => Windows.UI.Color.FromArgb(255, 0xFF, 0xF4, 0xCE),
            (NoticeSeverity.Warning, true) => Windows.UI.Color.FromArgb(255, 0x43, 0x35, 0x19),
            (_, false) => Windows.UI.Color.FromArgb(255, 0xE3, 0xEE, 0xFA),
            (_, true) => Windows.UI.Color.FromArgb(255, 0x1D, 0x30, 0x45),
        };
        // A palette with its own warning and error colours (Pool Party) shows them at full strength.
        var own = notice.Severity switch
        {
            NoticeSeverity.Error => CurrentShades?.Error,
            NoticeSeverity.Warning => CurrentShades?.Warning,
            _ => null,
        };
        if (own is { } rgb)
            back = ToColor(rgb);
        bar.Background = new SolidColorBrush(back);
        bar.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        var text = new SolidColorBrush(Readable(back));
        bar.Foreground = text;
        foreach (var key in new[] { "InfoBarTitleForeground", "InfoBarMessageForeground", "InfoBarHyperlinkButtonForeground" })
            bar.Resources[key] = text;
        bar.Shadow = new ThemeShadow();
        bar.Translation = new System.Numerics.Vector3(0, 0, 16);
        bar.CloseButtonClick += (_, _) => ViewModel.CloseNotice(notice);
        if (notice.Undo is { } undo)
        {
            var button = new Button { Content = Tr("Undo") };
            button.Click += async (_, _) =>
            {
                ViewModel.CloseNotice(notice);
                await undo();
                ViewModel.TipOnce("key:undo", Tr("Tip: Ctrl+Z undoes the last change too, even after its banner has gone."));
            };
            bar.ActionButton = button;
        }
        if (notice.Actions.Count > 0)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
            for (var i = 0; i < notice.Actions.Count; i++)
            {
                var action = notice.Actions[i];
                var button = new Button { Content = action.Label };
                // The last button is the one the banner is about, e.g. "Update now".
                if (i == notice.Actions.Count - 1)
                    button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                button.Click += async (_, _) =>
                {
                    if (action.Closes)
                        ViewModel.CloseNotice(notice);
                    await action.Run();
                };
                buttons.Children.Add(button);
            }
            bar.Content = buttons;
        }
        return bar;
    }

    private void FolderTree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is FolderNodeViewModel folder)
        {
            ClearBrowseTrees();
            LeavePeopleWorkspace();
            ViewModel.IsAlbumView = false;
            ViewModel.SelectedFolder = folder;
        }
    }

    private void FolderTree_Expanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        if (args.Item is FolderNodeViewModel folder)
            folder.PrepareToExpand();
    }

    private void PhotoGrid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is PhotoItemViewModel item)
            item.SetShown(!args.InRecycleQueue);
    }

    private async void PhotoGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // While many photos are selected from code (SelectPhotos), the grid reports every one of them; the info
        // pane follows once at the end instead of loading a growing selection thousands of times.
        if (_carryingSelection)
            return;
        // Before the info pane slides in or out and the grid reflows: the clicked photo stays where it is.
        RememberAnchor(e.AddedItems.OfType<PhotoItemViewModel>().LastOrDefault());
        await FollowSelectionAsync();
    }

    /// <summary>The info pane, the selection bar, the people and the map follow the grid's selection.</summary>
    private async Task FollowSelectionAsync()
    {
        OnSelectionChromeChanged();
        if (_handlingSelection)
        {
            // Followed once more when the one under way ends: dropping it left the details showing an earlier
            // photo than the viewer after quick steps through photos (Lasse 2026-12-11, test 15.6).
            _selectionChangedAgain = true;
            return;
        }
        _handlingSelection = true;
        try
        {
            // Like Windows Live Photo Gallery, edits are kept when moving on to other photos.
            if (ViewModel.Editor.IsDirty && !await ViewModel.SaveEditsAsync())
                return; // Leave the panel showing the edit that needs fixing.
            _selectionChangedAgain = false;
            // The grid's selection is read once: with thousands selected, each read walks all of them.
            var selected = SelectedPhotos;
            ViewModel.Editor.Load(selected);
            SyncFlagButton(selected);
            _ = RefreshPeoplePanelAsync(selected);
            if (IsMapOpen)
            {
                MapView.ShowSelection(selected, fit: !_selectingFromMap); // don't jump away from a clicked marker
                _ = ShowTrackLineAsync();
            }
        }
        finally
        {
            _handlingSelection = false;
        }
        if (_selectionChangedAgain)
        {
            _selectionChangedAgain = false;
            await FollowSelectionAsync();
        }
    }

    // ---- Map ----

    private bool IsMapOpen => MapView.Visibility == Visibility.Visible;

    private async void AddPlaceNames_Click(object sender, RoutedEventArgs e)
    {
        if (!WaitsForBusyWork())
            await ViewModel.AddPlaceNamesAsync(SelectedPhotos);
    }

    // ---- Auto-tagging ----

    private async void AutoTag_Click(object sender, RoutedEventArgs e)
    {
        if (WaitsForBusyWork())
            return;
        var photos = SelectedPhotos;
        if (photos.Count == 0)
        {
            ViewModel.Warn(Tr("Select the photos to tag."));
            return;
        }
        if (!await EnsureTagModelAsync())
            return;
        // Unsaved edits in the panel would otherwise be written over the new tags afterwards.
        if (ViewModel.Editor.IsDirty && !await ViewModel.SaveEditsAsync())
            return;
        await ViewModel.WaitForSavesAsync();
        await ViewModel.AutoTagAsync(photos);
        // The details pane shows the new tags at once.
        if (!ViewModel.Editor.IsDirty)
            ViewModel.Editor.Load(SelectedPhotos);
    }

    // "Auto-tag with other tags…" (Lasse, 2026-11-30): a tag list typed for this one job, then the filters show the result.
    private async void OtherAutoTag_Click(object sender, RoutedEventArgs e)
    {
        if (WaitsForBusyWork())
            return;
        var photos = SelectedPhotos;
        if (photos.Count == 0)
        {
            ViewModel.Warn(Tr("Select the photos to tag."));
            return;
        }
        if (await AskOtherTagsAsync(photos.Count) is not { } choice)
            return;
        if (choice.Remove)
        {
            if (ViewModel.Editor.IsDirty && !await ViewModel.SaveEditsAsync())
                return;
            await ViewModel.RemoveOtherTagsAsync(photos, choice.Tags);
            if (!ViewModel.Editor.IsDirty)
                ViewModel.Editor.Load(SelectedPhotos);
            return;
        }
        if (!await EnsureTagModelAsync())
            return;
        // Unsaved edits in the panel would otherwise be written over the new tags afterwards.
        if (ViewModel.Editor.IsDirty && !await ViewModel.SaveEditsAsync())
            return;
        await ViewModel.WaitForSavesAsync();
        await ViewModel.AutoTagWithOtherTagsAsync(photos, choice.Tags, choice.BestOnly);
        if (!ViewModel.Editor.IsDirty)
            ViewModel.Editor.Load(SelectedPhotos);
    }

    // More photos than this get a warning first: a folder shows its subfolders' photos too, so Ctrl+A can
    // select far more than meant (Lasse, 2026-12-01: about 25,000 photos instead of one trip).
    private const int ManyPhotosToTag = 500;

    // The tags to look for, whether each photo gets only the best one, and whether to remove them instead; null when cancelled.
    private async Task<(IReadOnlyList<string> Tags, bool BestOnly, bool Remove)?> AskOtherTagsAsync(int count)
    {
        var earlier = ViewModel.OtherTagLists;
        var list = new TagListEditor(Tr("Tags to look for"), earlier.Count > 0 ? earlier[0] : []);
        var panel = new StackPanel { Spacing = 12, MinWidth = 420 };
        panel.Children.Add(new TextBlock
        {
            Text = Tr("Look for these tags in {0} instead of your list in Settings. They are added as auto tags.", MainViewModel.PhotoCount(count)),
            TextWrapping = TextWrapping.Wrap,
        });
        if (count > ManyPhotosToTag)
        {
            panel.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Message = Tr("That is a lot of photos. A folder includes the photos of its subfolders, so check that you meant to select all {0:N0}.", count),
            });
        }
        if (earlier.Count > 1)
        {
            var recent = new ComboBox { Header = Tr("Lists used before"), MinWidth = 320, PlaceholderText = Tr("Pick a list") };
            foreach (var tags in earlier)
                recent.Items.Add(string.Join(", ", tags));
            recent.SelectionChanged += (_, _) =>
            {
                if (recent.SelectedIndex >= 0)
                    list.Tags = earlier[recent.SelectedIndex];
            };
            panel.Children.Add(recent);
        }
        panel.Children.Add(list.View);
        panel.Children.Add(new TextBlock
        {
            Text = Tr("Type Animals/Elephant to put the tag under Animals."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
        });
        var several = new RadioButton { Content = Tr("A photo can get several of these tags, e.g. animals at the zoo"), GroupName = "otherTags", IsChecked = !ViewModel.OtherTagsBestOnly };
        var bestOnly = new RadioButton { Content = Tr("Each photo gets only the one that fits best, e.g. indoors or outdoors"), GroupName = "otherTags", IsChecked = ViewModel.OtherTagsBestOnly };
        panel.Children.Add(new StackPanel { Children = { several, bestOnly } });
        var missing = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("SystemFillColorCriticalBrush"), Visibility = Visibility.Collapsed };
        panel.Children.Add(missing);

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Auto-tag with other tags"),
            Content = new ScrollViewer { Content = panel },
            PrimaryButtonText = Tr("Tag {0}", MainViewModel.PhotoCount(count)),
            SecondaryButtonText = Tr("Remove these tags"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.SecondaryButtonClick += (_, args) =>
        {
            list.AddTyped();
            if (list.Tags.Count > 0)
                return;
            args.Cancel = true;
            missing.Text = Tr("Add the tags to remove.");
            missing.Visibility = Visibility.Visible;
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            list.AddTyped();
            var needed = bestOnly.IsChecked == true ? 2 : 1;
            if (list.Tags.Count >= needed)
                return;
            // Nothing to look for, or to sort between, yet: the dialog stays open.
            args.Cancel = true;
            missing.Text = needed == 2 ? Tr("Add at least two tags to sort the photos between.") : Tr("Add a tag to look for.");
            missing.Visibility = Visibility.Visible;
        };
        return await dialog.ShowThemedAsync() switch
        {
            ContentDialogResult.Primary => (list.Tags, bestOnly.IsChecked == true, false),
            // Removes the auto tags of this list from the selected photos that have them.
            ContentDialogResult.Secondary => (list.Tags, false, true),
            _ => null,
        };
    }

    /// <summary>
    /// The tagging model, downloaded after asking if it isn't yet. Auto-tagging, searching in your own words
    /// and Find similar photos all need it. False when the user said no or the download failed.
    /// </summary>
    private async Task<bool> EnsureTagModelAsync()
    {
        if (MainViewModel.IsTagModelInstalled)
            return true;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Download the tagging model?"),
            Content = Tr("Auto-tagging recognises what is in your photos on this PC, so no photo is sent anywhere.") + " " +
                      Tr("It needs an image-recognition model (Google's SigLIP 2) of about {0:N0} MB, which is downloaded once from Hugging Face and kept in the app's data folder.", TagModel.DownloadSize / 1_000_000),
            PrimaryButtonText = Tr("Download"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowThemedAsync() == ContentDialogResult.Primary && await ViewModel.DownloadTagModelAsync();
    }

    // Find similar photos (L-7): leaves the viewer, so the look-alikes show in the grid.
    private async Task FindSimilarAsync()
    {
        if (WaitsForBusyWork() || CommandTargets() is not [var photo] || !await EnsureTagModelAsync())
            return;
        if (IsViewerOpen)
            CloseViewer();
        await ViewModel.FindSimilarAsync(photo);
    }

    private async void RemoveAutoTags_Click(object sender, RoutedEventArgs e)
    {
        if (!WaitsForBusyWork())
            await ViewModel.RemoveAutoTagsAsync(SelectedPhotos);
    }

    // ---- Buttons that wait while a long job runs (Busy.Gate) ----

    private readonly Dictionary<FrameworkElement, object?> _gateTips = [];

    // Faded, with a tooltip that says why; disabled buttons show no tooltip at all.
    private void ApplyBusyGates()
    {
        var busy = ViewModel.IsBusy;
        var why = Tr("Waits until the app has finished: {0} You can stop that with the circle at the top right.", ViewModel.StatusText);
        Busy.Gated.RemoveAll(w => !w.TryGetTarget(out _));
        foreach (var weak in Busy.Gated)
        {
            if (!weak.TryGetTarget(out var element))
                continue;
            if (!_gateTips.ContainsKey(element))
                _gateTips[element] = ToolTipService.GetToolTip(element);
            element.Opacity = busy ? 0.4 : 1;
            ToolTipService.SetToolTip(element, busy ? why : _gateTips[element]);
        }
    }

    /// <summary>True, with a banner saying why, when a long job is running and this has to wait for it.</summary>
    private bool WaitsForBusyWork()
    {
        if (!ViewModel.IsBusy)
            return false;
        ViewModel.Warn(Tr("Waits until the app has finished: {0} You can stop that with the circle at the top right.", ViewModel.StatusText));
        return true;
    }

    private int _mapVersion;

    // Beside the grid the map shows the grid's photos, to place them; the Map workspace shows the whole
    // library, where you have been, whatever folder or album is open.
    private string? _mapScope;

    private async void RefreshMap(bool fit)
    {
        var version = ++_mapVersion;
        if (_workspace == Workspace.Map)
        {
            // Picking a folder, month or place in the left pane narrows the map, and it zooms to them.
            var scope = ViewModel.MapScope;
            fit |= scope != _mapScope;
            _mapScope = scope;
            var all = await ViewModel.PhotosWithLocationAsync();
            if (version != _mapVersion)
                return;
            _mapPhotos = all;
            var fitAll = _mapFitAllNext || (fit && SelectedPhotos.Count == 0);
            if (_mapFitAllNext)
                fit = false; // all the photos, not the selected ones
            _mapFitAllNext = false;
            MapView.ShowPhotos(all, fitAll: fitAll);
        }
        else
        {
            MapView.ShowPhotos(ViewModel.Photos);
        }
        MapView.ShowSelection(SelectedPhotos, fit);
        _ = ShowTrackLineAsync();
    }

    // All Photos on the Map page: the next refresh zooms to every photo, whatever is selected.
    private bool _mapFitAllNext;

    // The photos on the whole-library map, for opening one from its bubble.
    private List<IndexedPhoto> _mapPhotos = [];

    // Clicking the picture in a dot's bubble opens the photo, and the viewer walks the photos on the map.
    private void MapPhotoOpened(string path)
    {
        if (IsViewerOpen)
            return;
        if (ViewModel.Photos.FirstOrDefault(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase)) is { } shown)
        {
            OpenViewer(shown);
            return;
        }
        var items = _mapPhotos.OrderBy(p => p.DateTaken?.Local ?? DateTime.MaxValue).Select(p => new PhotoItemViewModel(p)).ToList();
        if (items.FirstOrDefault(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase)) is { } item)
            OpenViewer(item, items);
    }

    // "Show in library" in a photo's bubble on the map: the Library with the photo's folder open, the photo
    // selected and scrolled to once the folder's photos are in (MainWindow.GoTo.cs).
    private void MapPhotoShown(string path)
    {
        if (Path.GetDirectoryName(path) is { } folder)
            Reveal(folder, (string[])[path]);
    }

    private void MapPhotoClicked(string path, bool addToSelection)
    {
        var item = ViewModel.Photos.FirstOrDefault(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase));
        if (item is null)
            return;
        // Beside the viewer, a marker shows its photo there.
        if (IsViewerOpen)
        {
            if (_viewerItems.IndexOf(item) is >= 0 and var index && index != _viewerIndex)
                _ = GoToViewerPhotoAsync(index);
            return;
        }
        _selectingFromMap = true;
        if (addToSelection)
        {
            if (PhotoGrid.SelectedItems.Contains(item))
                PhotoGrid.SelectedItems.Remove(item);
            else
                PhotoGrid.SelectedItems.Add(item);
        }
        else
        {
            PhotoGrid.SelectedItem = item;
        }
        _selectingFromMap = false;
        PhotoGrid.ScrollIntoView(item);
    }


    private void ShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Editor.Items is [var item])
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.Path}\"") { UseShellExecute = true });
    }

    private async void RotateLeft_Click(object sender, RoutedEventArgs e) => await ViewModel.RotateAsync(SelectedPhotos, clockwise: false);

    private async void RotateRight_Click(object sender, RoutedEventArgs e) => await ViewModel.RotateAsync(SelectedPhotos, clockwise: true);

    private void PhotoGrid_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        var item = FirstClickedPhoto() ?? (e.OriginalSource as FrameworkElement)?.DataContext as PhotoItemViewModel;
        if (item is not null)
            OpenViewer(item);
    }

    private void PhotoGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && PhotoGrid.SelectedItems.Count > 0)
        {
            PhotoGrid.SelectedItems.Clear();
            e.Handled = true;
            return;
        }
        if (e.Key != VirtualKey.Enter)
            return;
        var selected = SelectedPhotos;
        if (selected.Count == 1)
            OpenViewer(selected[0]);
        else if (selected.Count > 1)
            OpenCompare(selected);
        e.Handled = true;
    }

    // ---- Compare view ----

    private void Compare_Click(object sender, RoutedEventArgs e) => OpenCompare(SelectedPhotos);

    private void OpenCompare(IReadOnlyList<PhotoItemViewModel> photos)
    {
        if (photos.Count == 0)
        {
            ViewModel.Warn(Tr("Select 1 to 4 photos to compare."));
            return;
        }
        if (photos.Count > CompareView.MaxPhotos)
        {
            ViewModel.Warn(Tr("Select at most {0} photos to compare; {1} are selected.", CompareView.MaxPhotos, photos.Count));
            return;
        }
        EndShotGroups();
        CompareLayer.Visibility = Visibility.Visible;
        CompareLayer.Show(photos);
        _ = ShowQualityHintsAsync();
        TipForCompare();
    }

    private void CloseCompare()
    {
        var shown = CompareLayer.Photos;
        EndShotGroups();
        CompareLayer.Visibility = Visibility.Collapsed;
        if (shown.Count > 0)
            PhotoGrid.ScrollIntoView(shown[0]);
        PhotoGrid.Focus(FocusState.Programmatic);
    }

    // A double-clicked photo opens on its own in the viewer; closing the viewer comes back to compare as it was
    // (the compare view is only hidden, so it keeps its photos, highlight and zoom).
    private bool _viewerFromCompare;

    private void OpenFromCompare(PhotoItemViewModel item)
    {
        CompareLayer.Visibility = Visibility.Collapsed;
        _viewerFromCompare = true;
        OpenViewer(item, [item]);
    }

    // The Edit button (or E) in compare: the photo opens with the Edit pane beside it; closing the viewer comes
    // back to compare, which then shows the photo as saved.
    private bool _editFromCompare;

    private void EditFromCompare(PhotoItemViewModel item)
    {
        CompareLayer.Visibility = Visibility.Collapsed;
        _viewerFromCompare = true;
        _editFromCompare = true;
        _viewerPane = SidePane.Edit;
        _viewerFolded = false;
        OpenViewer(item, [item]);
    }

    // With one photo shown, Left and Right step through the grid, so photos can be rated one after another.
    private void CompareNavigate(int step)
    {
        var current = CompareLayer.Photos.FirstOrDefault();
        var index = current is null ? -1 : ViewModel.Photos.IndexOf(current);
        var next = index + step;
        if (index < 0 || next < 0 || next >= ViewModel.Photos.Count)
            return;
        var item = ViewModel.Photos[next];
        PhotoGrid.SelectedItem = item;
        CompareLayer.Show((PhotoItemViewModel[])[item]);
    }

    // ---- Shift dates ----

    private async void MakeEditable_Click(object sender, RoutedEventArgs e) => await ViewModel.MakeEditableAsync();

    private async void ShiftDates_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedPhotos;
        var dated = selected.Where(p => p.Photo.DateTaken is not null).ToList();
        if (dated.Count == 0)
        {
            ViewModel.Warn(selected.Count == 0
                ? Tr("Select the photos whose date and time you want to correct.")
                : Tr("None of the selected photos has a date taken to shift."));
            return;
        }

        // Unsaved edits in the panel would otherwise be written with the old date afterwards.
        if (ViewModel.Editor.IsDirty && !await ViewModel.SaveEditsAsync())
            return;
        await ViewModel.WaitForSavesAsync();

        var earliest = dated.Select(p => p.Photo.DateTaken!.Value).MinBy(d => d.Local);
        var dialog = new ShiftDatesDialog(earliest, dated.Count, selected.Count - dated.Count) { XamlRoot = Root.XamlRoot };
        if (await dialog.ShowThemedAsync() == ContentDialogResult.Primary)
            await ViewModel.ShiftDatesAsync(selected, dialog.Delta, dialog.NewZone);
    }

    // ---- Viewer ----

    private bool IsViewerOpen => ViewerLayer.Visibility == Visibility.Visible && !_viewerClosing;

    private void OpenViewer(PhotoItemViewModel item, List<PhotoItemViewModel>? items = null)
    {
        App.Trace("viewer: open");
        var tile = TileImageBounds(item); // before the viewer covers it
        _viewerItems = items ?? ViewModel.Photos.ToList();
        _viewerFollowsGrid = items is null;
        _viewerIndex = Math.Max(0, _viewerItems.IndexOf(item));
        _viewerStepRapid = false;
        ViewerLayer.Visibility = Visibility.Visible;
        ApplyChrome(animate: false); // the details or the map stay beside the photo
        _ = StartViewerMapAsync();
        StartOpenMotion(item, tile);
        ShowViewerControls();
        // Move focus off the grid, which would otherwise take the arrow keys for itself.
        ViewerCloseButton.Focus(FocusState.Programmatic);
        _ = ShowViewerImageAsync();
        TipForViewer();
    }

    private void CloseViewer()
    {
        App.Trace("viewer: close");
        EndEdit();
        StartCloseMotion();
        StopVideo();
        HidePanorama();
        ApplyChrome(animate: false);
        _viewerPixels = null;
        if (_viewerIndex < _viewerItems.Count)
        {
            var current = _viewerItems[_viewerIndex];
            PhotoGrid.SelectedItem = current;
            PhotoGrid.ScrollIntoView(current);
        }
        PhotoGrid.Focus(FocusState.Programmatic);
        // The photo kept listed while it was on show leaves the list now if it no longer matches the filter; the
        // grid then selects the next photo in its place.
        ViewModel.KeptOnShow = null;
        if (ViewModel.KeptOnShowAdded)
        {
            ViewModel.KeptOnShowAdded = false;
            _ = ViewModel.SearchAsync();
        }
        if (_viewerFromCompare)
        {
            _viewerFromCompare = false;
            CompareLayer.Visibility = Visibility.Visible;
            if (_editFromCompare)
                CompareLayer.ReloadImages();
            _editFromCompare = false;
            CompareLayer.FocusHighlighted();
        }
    }

    private async Task ShowViewerImageAsync()
    {
        if (_viewerItems.Count == 0)
            return;

        EndEdit();
        ++_viewerLoadVersion;
        var item = _viewerItems[_viewerIndex];
        _viewerShownItem = item;
        if (_viewerFollowsGrid)
            ViewModel.KeptOnShow = item.Path;
        _lastViewerShownMs = _viewerClock.Elapsed.TotalMilliseconds;
        // The details beside the viewer show the photo being looked at.
        if (PhotoGrid.SelectedItems.Count != 1 || !ReferenceEquals(PhotoGrid.SelectedItem, item))
            PhotoGrid.SelectedItem = item;
        UpdateViewerTitle();
        SyncViewerStrip();
        ViewerError.Text = "";
        ViewerProgress.IsActive = true;
        UpdateUndoButtons();

        HidePanorama();
        ShowVideoTools(item.IsVideo);
        UpdateEditPane();
        if (item.IsVideo)
        {
            await PlayVideoAsync(item, _viewerLoadVersion);
            return;
        }
        StopVideo();

        // One photo is decoded at a time. A step taken meanwhile doesn't start another decode: the one under way goes
        // on to the newest photo when it ends, and the photos stepped past are never decoded at all. Decoding each of
        // them, as before, queued up work that kept the viewer behind long after a held arrow key was let go (15.6).
        if (_viewerDecoding is { IsCompleted: false } running)
        {
            await running;
            return;
        }
        _viewerDecoding = DecodeNewestViewerPhotoAsync();
        await _viewerDecoding;
    }

    private Task? _viewerDecoding;

    private async Task DecodeNewestViewerPhotoAsync()
    {
        while (IsViewerOpen && _viewerShownItem is { IsVideo: false } item)
        {
            var version = _viewerLoadVersion;
            await DecodeViewerPhotoAsync(item, version);
            if (version == _viewerLoadVersion)
                return;
        }
    }

    private async Task DecodeViewerPhotoAsync(PhotoItemViewModel item, int version)
    {
        try
        {
            // Decode at screen resolution, not at the camera's full size.
            var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
            var maxSize = (uint)Math.Clamp(Math.Max(Root.ActualWidth, Root.ActualHeight) * scale, 800, 4096);
            var pixels = await ImageLoader.DecodePixelsAsync(item.Path, maxSize);
            if (version != _viewerLoadVersion)
                return; // stepped on meanwhile: no bitmap is made for a photo no longer on show
            var source = await ImageLoader.ToImageSourceAsync(pixels);
            if (version == _viewerLoadVersion)
            {
                _viewerPixels = pixels;
                ViewerCanvas.SetPixelSize(pixels.Width, pixels.Height);
                ViewerCanvas.Source = source;
            }
            else
                ImageLoader.Release(source);
        }
        catch (Exception ex)
        {
            if (version == _viewerLoadVersion)
            {
                _viewerPixels = null;
                ViewerCanvas.Source = null;
                ViewerError.Text = Tr("This photo cannot be shown. {0}", ex.Message) +
                    (item.Path.EndsWith(".heic", StringComparison.OrdinalIgnoreCase) || item.Path.EndsWith(".heif", StringComparison.OrdinalIgnoreCase)
                        ? " " + Tr("For HEIC photos, install \"HEIF Image Extensions\" from the Microsoft Store.")
                        : "");
            }
        }
        finally
        {
            if (version == _viewerLoadVersion)
            {
                ViewerProgress.IsActive = false;
                OnViewerImageReady();
                UpdateEditPane();
                OfferPanorama(item, version);
            }
        }
    }

    // The rating and flag are in the title, so 0–5 and P show their effect in the viewer.
    private void UpdateViewerTitle()
    {
        if (ViewerItem is not { } item)
            return;
        var marks = (item.Photo.Rating > 0 ? "   " + new string('★', item.Photo.Rating) : "") + (item.Photo.Flagged ? "   ⚑ " + Tr("Flagged") : "") + (item.Photo.Rejected ? "   ✕ " + Tr("Rejected") : "");
        ViewerTitle.Text = Tr("{0}   ({1} of {2}){3}", item.FileName, _viewerIndex + 1, _viewerItems.Count, marks);
        WatchViewerHints(item);
    }

    // Esc first leaves an edit, asking whether to save it, then the viewer.
    private async void ViewerClose_Click(object sender, RoutedEventArgs e) => await LeaveViewerAskingAsync();

    /// <summary>
    /// Closes the viewer; while editing it first asks whether to save. False when Cancel was picked (or the save
    /// didn't happen), and the viewer stays open.
    /// </summary>
    private async Task<bool> LeaveViewerAskingAsync()
    {
        if (!IsViewerOpen)
            return true;
        // Discard leaves the viewer too, as the close button asked for (Lasse, 2026-11-06).
        if (!await FinishEditAskingAsync())
            return false;
        CloseViewer();
        return true;
    }

    /// <summary>
    /// Before leaving an edit (another photo, closing, another app): asks whether to save it, as changes are never
    /// dropped without asking (Lasse, 2026-11-07). True when it was saved or discarded, or there was none; false
    /// when Cancel was picked or the save didn't happen, and the edit stays.
    /// </summary>
    private async Task<bool> FinishEditAskingAsync(string? saveText = null, string? discardText = null)
    {
        if (!IsEditing)
            return true;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Save the edit?"),
            Content = Tr("The photo is changed only when you save."),
            PrimaryButtonText = saveText ?? Tr("Save"),
            SecondaryButtonText = discardText ?? Tr("Discard"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        switch (await dialog.ShowThemedAsync())
        {
            case ContentDialogResult.Primary:
                return await SaveViewerEditAsync();
            case ContentDialogResult.Secondary:
                CancelEdit();
                return true;
            default:
                return false;
        }
    }

    /// <summary>Shows another photo in the viewer; an edit of the one on show is saved or discarded first, after asking.</summary>
    private async Task GoToViewerPhotoAsync(int index)
    {
        if (index < 0 || index >= _viewerItems.Count || index == _viewerIndex)
            return;
        if (!await FinishEditAskingAsync())
        {
            // The filmstrip goes back to the photo still being edited.
            _syncingStrip = true;
            ViewerStrip.SelectedIndex = StripIndex;
            _syncingStrip = false;
            return;
        }
        _viewerIndex = index;
        await ShowSteppedPhotoAsync();
    }

    // When the last step and the last photo shown were (ViewerPace), so a held arrow key doesn't queue up work.
    private readonly System.Diagnostics.Stopwatch _viewerClock = System.Diagnostics.Stopwatch.StartNew();
    private double? _lastViewerStepMs;
    private double? _lastViewerShownMs;
    private bool _viewerStepRapid;
    private bool _viewerShowQueued;

    /// <summary>
    /// Shows the photo a step went to. With steps faster than the viewer can follow (a held arrow key), only the title
    /// and the arrows follow each step; the photo, the filmstrip and the details catch up at most every
    /// ViewerPace.MaxLag and once more at the next quiet moment, always for the newest photo, so nothing lags behind
    /// once the key is let go (Lasse 2026-12-11, test 15.6).
    /// </summary>
    private Task ShowSteppedPhotoAsync()
    {
        var now = _viewerClock.Elapsed.TotalMilliseconds;
        _viewerStepRapid = ViewerPace.IsRapid(now - _lastViewerStepMs);
        _lastViewerStepMs = now;
        if (ViewerPace.ShowsAtOnce(_viewerStepRapid, now - _lastViewerShownMs))
            return ShowViewerImageAsync();
        UpdateViewerTitle();
        UpdateViewerArrows();
        if (!_viewerShowQueued)
        {
            _viewerShowQueued = true;
            // Low: key presses waiting to be handled go first, so this runs once they are, for the photo they end on.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                _viewerShowQueued = false;
                CatchUpViewerStep();
            });
        }
        return Task.CompletedTask;
    }

    // The photo ShowViewerImageAsync last went to: behind ViewerItem while a held arrow key steps faster than that.
    private PhotoItemViewModel? _viewerShownItem;

    // Whether the viewer steps through the grid's photos (and so follows new search results), not a list of its own
    // (e.g. the photos of a map marker).
    private bool _viewerFollowsGrid;

    // Old path to new path of the photos just renamed, until the new search results show them.
    private IReadOnlyDictionary<string, string>? _renamedPaths;

    /// <summary>
    /// After new search results replaced the grid's photos: the viewer steps through the new list and stays on the
    /// photo it shows, found by its path (its new one when it was renamed), and the filmstrip and the details stay
    /// with it. The photo on show stays listed while the viewer is open (PhotoOnShow); only when it is gone (e.g.
    /// deleted) the viewer moves to the photo the grid selected in its place. Before, the viewer kept the old list:
    /// the details followed the grid to the next photo while the viewer still showed the old one (Lasse 2026-12-12).
    /// </summary>
    private void FollowViewerToNewList(IReadOnlyDictionary<string, string>? renamed)
    {
        if (!IsViewerOpen || !_viewerFollowsGrid || _viewerItems.Count == 0)
            return;
        var current = _viewerItems[Math.Clamp(_viewerIndex, 0, _viewerItems.Count - 1)];
        var path = PhotoOnShow.Now(current.Path, renamed);
        var items = ViewModel.Photos.ToList();
        if (items.Count == 0)
        {
            CloseViewer();
            return;
        }
        var index = items.FindIndex(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
        if (index < 0 && ViewModel.AllShown.Any(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)))
            return; // folded into a stack of similar shots: the viewer keeps its list, as before
        if (index < 0)
            index = PhotoGrid.SelectedItem is PhotoItemViewModel chosen && items.IndexOf(chosen) is >= 0 and var at
                ? at
                : Math.Min(_viewerIndex, items.Count - 1);
        var item = items[index];
        var caughtUp = ReferenceEquals(_viewerShownItem, current);
        _viewerItems = items;
        _viewerIndex = index;
        if (!caughtUp || !string.Equals(item.Path, current.Path, StringComparison.OrdinalIgnoreCase))
        {
            // Another file (renamed, or another photo): shown afresh, with the details and the strip.
            _ = ShowViewerImageAsync();
            return;
        }
        // The same file: the picture on screen stays; the strip and the details move to the new list's item.
        _viewerShownItem = item;
        if (PhotoGrid.SelectedItems.Count != 1 || !ReferenceEquals(PhotoGrid.SelectedItem, item))
            PhotoGrid.SelectedItem = item;
        UpdateViewerTitle();
        SyncViewerStrip();
    }

    /// <summary>Shows the photo the steps went to, if the viewer, filmstrip and details are still behind it.</summary>
    private void CatchUpViewerStep()
    {
        if (IsViewerOpen && _viewerItems.Count > 0 && !ReferenceEquals(_viewerShownItem, ViewerItem))
            _ = ShowViewerImageAsync();
    }

    private void ViewerPrevious_Click(object sender, RoutedEventArgs e) => _ = GoToViewerPhotoAsync(_viewerIndex - 1);

    // With auto-advance on (Settings › Gallery), a rating, flag or reject moves on to the next photo.
    private void AfterMarkInViewer()
    {
        UpdateViewerTitle();
        if (ViewModel.AutoAdvance && _viewerIndex < _viewerItems.Count - 1)
            _ = GoToViewerPhotoAsync(_viewerIndex + 1);
    }

    private void ViewerNext_Click(object sender, RoutedEventArgs e) => _ = GoToViewerPhotoAsync(_viewerIndex + 1);

    private async void ViewerRotateLeft_Click(object sender, RoutedEventArgs e) => await RotateInViewerAsync(clockwise: false);

    private async void ViewerRotateRight_Click(object sender, RoutedEventArgs e) => await RotateInViewerAsync(clockwise: true);

    private async Task RotateInViewerAsync(bool clockwise)
    {
        if (_viewerIndex >= _viewerItems.Count)
            return;
        var item = _viewerItems[_viewerIndex];
        if (!item.CanRotate)
        {
            ViewModel.Warn(PixelTurner.CantRotateHint(item.Path));
            return;
        }
        // Turning saves at once, which would drop the edit being previewed.
        if (IsEditing)
        {
            ViewModel.Inform(Tr("Save or cancel the edit first, then rotate."));
            return;
        }
        // A playing video holds its file open, so it is let go before the turn is saved, then played again.
        if (item.IsVideo)
            StopVideo();
        await ViewModel.RotateAsync((PhotoItemViewModel[])[item], clockwise);
        await ShowViewerImageAsync();
    }

    // ---- Editing in the viewer: crop and auto adjust, previewed until Save ----

    private bool IsEditing => _cropping || _autoLight || _appliedCrop is not null || HasPixelChanges;

    private PhotoItemViewModel? ViewerItem => _viewerIndex < _viewerItems.Count ? _viewerItems[_viewerIndex] : null;

    /// <summary>
    /// Starts or ends cropping (the Edit pane's Crop and straighten button, R, or Apply in its card). Ending keeps the
    /// frame as the crop to save, shown with the rest all but hidden, so other edits can follow before Save (test 3.7);
    /// starting again puts the frame back where it was. Cancel in the card ends it without keeping (CancelCropping).
    /// </summary>
    private void SetCropping(bool on)
    {
        if (_viewerPixels is null)
            on = false;
        if (on == _cropping)
        {
            UpdateEditBar();
            return;
        }
        RecordEditStep("crop", coalesce: false);
        // Undo and Cancel put the crop back themselves (RestoreEdit, CancelCropping).
        if (!on && !_restoringEditStep)
        {
            var frame = ViewerCanvas.Crop;
            _appliedCrop = frame is { Width: < 0.999 } or { Height: < 0.999 } ? frame : null;
            _appliedCropShape = _appliedCrop is null ? null : (CropRatioCombo.SelectedIndex, CropTurnButton.IsChecked == true);
        }
        if (on)
        {
            if (!_restoringEditStep)
                _straightenAtCropStart = _straighten;
            ResetCropRatio(); // before cropping starts, so the new shape is no step of its own
            if (_appliedCropShape is { } shape && shape.Ratio >= 0 && shape.Ratio < CropRatioCombo.Items.Count)
            {
                CropRatioCombo.SelectedIndex = shape.Ratio;
                CropTurnButton.IsChecked = shape.Turned;
            }
        }
        if (on && ViewerCanvas.IsSplit)
            SetSplit(false); // the crop frame needs the whole photo
        _cropping = on;
        if (_cropping)
        {
            // The crop frame takes the pointer again from the retouch brush.
            foreach (var button in RetouchButtons)
                button.IsChecked = false;
            SyncRetouch();
        }
        ViewerCanvas.Ratio = SelectedCropRatio();
        ViewerCanvas.IsCropping = _cropping;
        if (_cropping && _appliedCrop is { } kept)
            ViewerCanvas.ShowCrop(kept);
        UpdateEditBar();
    }

    /// <summary>
    /// Cancel in the crop card (or Esc): puts the crop and the straightening back as they were when the card opened.
    /// It is a step of its own, so Undo brings the frame back.
    /// </summary>
    private void CancelCropping()
    {
        if (!_cropping)
            return;
        RecordEditStep("crop", coalesce: false);
        _restoringEditStep = true; // keeps the crop applied before, records no step of its own
        try
        {
            SetCropping(false);
        }
        finally
        {
            _restoringEditStep = false;
        }
        if (Math.Abs(_straighten - _straightenAtCropStart) >= 0.01)
        {
            _straighten = _straightenAtCropStart;
            SyncEditPane();
        }
        EditBeforeButton.IsChecked = false;
        UpdateEditBar();
        if (IsEditing)
            RenderPreview();
        else if (_viewerPixels is { } pixels)
            _ = ShowPixelsAsync(pixels);
    }

    /// <summary>Turns Enhance light (the automatic contrast and brightness, Ctrl+U) on or off.</summary>
    private async void SetAutoLight(bool on)
    {
        if (_viewerPixels is null)
            on = false;
        if (on == _autoLight)
        {
            UpdateEditBar();
            return;
        }
        RecordEditStep("auto", coalesce: false);
        _autoLight = on;
        EditBeforeButton.IsChecked = false;
        UpdateEditBar();
        if (_autoLight && _viewerPixels is { } shown)
        {
            var curve = await Task.Run(() => ImageMath.AutoAdjustCurve(shown.Pixels));
            if (!_autoLight || !ReferenceEquals(shown, _viewerPixels))
                return;
            _autoCurve = curve;
        }
        else
            _autoCurve = null;
        // With the sliders, flips and the before/after button of the Edit pane (MainWindow.EditPane.cs).
        RenderPreview();
    }

    private void CropRatio_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewerCanvas is not null && _cropping && !_restoringEditStep)
        {
            RecordEditStep("crop shape", coalesce: false, cropShapeBefore: (_cropRatioShown, CropTurnButton.IsChecked == true));
            ViewerCanvas.Ratio = SelectedCropRatio();
        }
        _cropRatioShown = CropRatioCombo.SelectedIndex;
        UpdateEditFooter();
    }

    private void CropTurn_Click(object sender, RoutedEventArgs e)
    {
        if (!_cropping)
            return;
        RecordEditStep("crop shape", coalesce: false, cropShapeBefore: (CropRatioCombo.SelectedIndex, CropTurnButton.IsChecked != true));
        ViewerCanvas.Ratio = SelectedCropRatio();
        UpdateEditFooter();
    }

    private double SelectedCropRatio() =>
        _viewerPixels is { } p && CropRatioCombo.SelectedIndex >= 0
            ? CropRatios.Resolve(CropRatios.All[CropRatioCombo.SelectedIndex], p.Width, p.Height, CropTurnButton.IsChecked == true)
            : 0;

    // Each crop starts with the shape chosen in Settings, upright like the photo.
    private void ResetCropRatio()
    {
        if (CropRatioCombo.Items.Count == 0)
        {
            foreach (var ratio in CropRatios.All)
                CropRatioCombo.Items.Add(ratio.Name);
        }
        CropRatioCombo.SelectedIndex = CropRatios.All.ToList().IndexOf(CropRatios.Find(ViewModel.CropRatio));
        CropTurnButton.IsChecked = false;
    }

    private async void Settings_Click(object sender, RoutedEventArgs e) => await ShowSettingsAsync();

    /// <summary>
    /// A line of secondary text that shows how far a background job has got, read again every few seconds while
    /// it is on screen.
    /// </summary>
    private TextBlock ProgressText(Func<Task<string>> read)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = ThemeBrush("TextFillColorSecondaryBrush") };
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(5);
        async Task Fill()
        {
            try
            {
                text.Text = await read();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
            {
                App.Trace($"progress: {ex.Message}");
            }
        }
        timer.Tick += async (_, _) => await Fill();
        text.Loaded += async (_, _) =>
        {
            await Fill();
            timer.Start();
        };
        text.Unloaded += (_, _) => timer.Stop();
        return text;
    }

    private async Task ShowSettingsAsync(CloudService? cloudTab = null, string? tab = null, bool showDetailChoice = false)
    {
        // Tagging tab
        var language = new ComboBox { Header = Tr("Language of the tags"), MinWidth = 160 };
        language.Items.Add("English");
        language.Items.Add("Deutsch");
        language.SelectedIndex = ViewModel.AutoTagLanguage == "de" ? 1 : 0;

        var list = new TagListEditor(Tr("Tags the photos may get"), ViewModel.AutoTagLabels);

        // Switching the language swaps the list for the same tags in that language when it is made of the
        // starter list and tag packs only; a list with tags of the user's own is kept as it is.
        var shownLanguage = ViewModel.AutoTagLanguage;
        language.SelectionChanged += (_, _) =>
        {
            var picked = language.SelectedIndex == 1 ? "de" : "en";
            if (TagPacks.Translate(list.Tags, shownLanguage, picked) is { } translated)
                list.Tags = translated;
            shownLanguage = picked;
        };

        // Standard in the middle, curved scale (see AutoTagSettings.ThresholdFromSlider); words instead of percent.
        var savedPosition = Math.Round(AutoTagSettings.SliderFromThreshold(ViewModel.AutoTagThreshold));
        var threshold = new Slider
        {
            Foreground = ThemeBrush("AccentFillColorDefaultBrush"), Minimum = 0, Maximum = 100, StepFrequency = 1,
            TickFrequency = AutoTagSettings.SliderMiddle, TickPlacement = Microsoft.UI.Xaml.Controls.Primitives.TickPlacement.Outside,
            IsThumbToolTipEnabled = false, Value = savedPosition,
        };
        void ShowThreshold() => threshold.Header = Tr("How many tags: {0}", threshold.Value switch
        {
            < 20 => Tr("many, some may be wrong"),
            < 42 => Tr("more"),
            <= 58 => Tr("standard"),
            <= 80 => Tr("fewer"),
            _ => Tr("only very sure ones"),
        });
        ShowThreshold();
        threshold.ValueChanged += (_, _) => ShowThreshold();
        var standardThreshold = new HyperlinkButton { Content = Tr("Back to standard"), Padding = new Thickness(0) };
        standardThreshold.Click += (_, _) => threshold.Value = AutoTagSettings.SliderMiddle;

        var reset = new HyperlinkButton { Content = Tr("Use the starter list"), Padding = new Thickness(0) };
        reset.Click += (_, _) => list.Tags = AutoTags.StarterList(language.SelectedIndex == 1 ? "de" : "en");
        var packs = TagPacksButton(list, () => language.SelectedIndex == 1 ? "de" : "en");

        // In the background (L-7): which photos get tags by themselves, and searching in your own words.
        var automaticTagging = new ComboBox { Header = Tr("Tag photos by themselves, in the background"), MinWidth = 320 };
        foreach (var (_, label) in MainViewModel.AutomaticTaggingChoices)
            automaticTagging.Items.Add(label);
        automaticTagging.SelectedIndex = Math.Max(0, MainViewModel.AutomaticTaggingChoices.ToList().FindIndex(c => c.Key == ViewModel.AutomaticTagging));
        var searchByMeaning = new ToggleSwitch
        {
            OnContent = Tr("On"),
            OffContent = Tr("Off"),
            Header = Tr("Search in my own words, e.g. “children on the beach”, and find similar photos"),
            IsOn = ViewModel.SearchByMeaning,
        };

        // Background jobs show how far they have got (Lasse: there is no other way to see it).
        var taggingProgress = ProgressText(() => ViewModel.VectorProgressText());
        var peopleProgress = ProgressText(() => ViewModel.FaceScanProgressText());
        var qualityProgress = ProgressText(() => ViewModel.QualityProgressText());
        var duplicatesProgress = ProgressText(() => ViewModel.PictureHashProgressText());

        var tagging = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = Tr("Auto-tagging only uses tags from this list. They are written as normal tags that other apps show as usual, with a hidden note in the file, so this app can tell them apart from your own tags and remove them together. Your own tags are never changed."),
                    TextWrapping = TextWrapping.Wrap,
                },
                language,
                list.View,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { packs, reset } },
                threshold,
                standardThreshold,
                new Border { Height = 1, Background = ThemeBrush("DividerStrokeColorDefaultBrush") },
                automaticTagging,
                searchByMeaning,
                taggingProgress,
                new TextBlock
                {
                    Text = Tr("Both run quietly in the background, one photo at a time, and pause while you do something else in the app. New photos are those that arrive in a folder the library already has, for example after an import."),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                },
            },
        };

        // Gallery tab
        var startPage = new ComboBox { Header = Tr("Open the app on"), MinWidth = 320 };
        foreach (var (_, label) in MainViewModel.StartPages)
            startPage.Items.Add(label);
        startPage.SelectedIndex = ViewModel.StartPageIndex;
        var defaultSort = new ComboBox { Header = Tr("Order of the photos in every folder"), MinWidth = 320 };
        foreach (var (_, label) in PhotoSort.All)
            defaultSort.Items.Add(label);
        defaultSort.SelectedIndex = ViewModel.DefaultSortIndex;
        var autoAdvance = new ToggleSwitch
        {
            // In the app's language; WinUI's own "On"/"Off" follow Windows.
            OnContent = Tr("On"),
            OffContent = Tr("Off"),
            Header = Tr("Move to the next photo after rating it in the viewer (also after P and X)"),
            IsOn = ViewModel.AutoAdvance,
        };
        var withoutGps = new ToggleSwitch
        {
            OnContent = Tr("On"),
            OffContent = Tr("Off"),
            Header = Tr("Leave out the GPS position when uploading or sharing photos"),
            IsOn = ViewModel.SendWithoutGps,
        };
        var findPeople = new ToggleSwitch
        {
            OnContent = Tr("On"),
            OffContent = Tr("Off"),
            Header = Tr("Look for people in new photos by itself"),
            IsOn = ViewModel.FindPeopleAutomatically,
        };
        var findDuplicates = new ToggleSwitch
        {
            OnContent = Tr("On"),
            OffContent = Tr("Off"),
            Header = Tr("Look for duplicates in new photos by itself"),
            IsOn = ViewModel.FindDuplicatesAutomatically,
        };
        var checkQuality = new ToggleSwitch
        {
            OnContent = Tr("On"),
            OffContent = Tr("Off"),
            Header = Tr("Look for possibly blurry, too dark or too bright photos by itself"),
            IsOn = ViewModel.CheckQualityAutomatically,
        };
        var tips = new ToggleSwitch
        {
            OnContent = Tr("On"),
            OffContent = Tr("Off"),
            Header = Tr("Show tips while I get to know the app"),
            IsOn = ViewModel.ShowTips,
        };
        var tipsAgain = new HyperlinkButton { Content = Tr("Show all tips again"), Padding = new Thickness(0) };
        tipsAgain.Click += (_, _) =>
        {
            ViewModel.ShowTipsAgain();
            tips.IsOn = true;
            tipsAgain.Content = Tr("The tips will show again.");
            tipsAgain.IsEnabled = false;
        };
        // Slideshow (AL-3): time per photo and an optional minimum rating.
        var slideSeconds = new ComboBox { Header = Tr("Time per photo"), MinWidth = 320 };
        foreach (var choice in MainViewModel.SlideshowSecondChoices)
            slideSeconds.Items.Add(Tr("{0} seconds", choice));
        slideSeconds.SelectedIndex = Math.Max(0, MainViewModel.SlideshowSecondChoices.ToList().IndexOf(
            MainViewModel.SlideshowSecondChoices.MinBy(choice => Math.Abs(choice - ViewModel.SlideshowSeconds))));
        var slideRating = new ComboBox { Header = Tr("Photos shown"), MinWidth = 320 };
        slideRating.Items.Add(Tr("All photos"));
        slideRating.Items.Add(Tr("1 star or more"));
        for (var minStars = 2; minStars <= 5; minStars++)
            slideRating.Items.Add(minStars == 5 ? Tr("5 stars only") : Tr("{0} stars or more", minStars));
        slideRating.SelectedIndex = ViewModel.SlideshowMinRating;
        var slideBetween = new ComboBox { Header = Tr("Between photos"), MinWidth = 320 };
        slideBetween.Items.Add(Tr("Instant"));
        slideBetween.Items.Add(Tr("Fade"));
        slideBetween.SelectedIndex = ViewModel.SlideshowFadeBetween ? 1 : 0;
        var slideNames = new ToggleSwitch
        {
            Header = Tr("Show names of people"),
            OnContent = Tr("On"),
            OffContent = Tr("Off"),
            IsOn = ViewModel.SlideshowNames,
        };
        var slideCaptions = new ToggleSwitch
        {
            Header = Tr("Show places and stories"),
            OnContent = Tr("On"),
            OffContent = Tr("Off"),
            IsOn = ViewModel.SlideshowCaptions,
        };
        var slideLightTable = new ToggleSwitch
        {
            Header = Tr("Special animations"),
            OnContent = Tr("On"),
            OffContent = Tr("Off"),
            IsOn = ViewModel.SlideshowLightTable,
        };
        var slideGap = new ComboBox { Header = Tr("Special animation between photos"), MinWidth = 320 };
        slideGap.Items.Add(Tr("Rarely, every 5 to 8 photos"));
        slideGap.Items.Add(Tr("Sometimes, every 3 to 5 photos"));
        slideGap.Items.Add(Tr("Often, every 2 to 3 photos"));
        slideGap.SelectedIndex = Math.Clamp(ViewModel.SlideshowSpecialGap, 0, 2);
        // One check box per move, all on by default.
        var moveNames = new Dictionary<string, string>
        {
            [AmbientOptions.LightTable] = Tr("Light table"),
            [AmbientOptions.WashingLine] = Tr("Washing line"),
            [AmbientOptions.PhotoPile] = Tr("Photo pile"),
            [AmbientOptions.PageTurn] = Tr("Page turn"),
            [AmbientOptions.FaceToFace] = Tr("Face to face"),
            [AmbientOptions.Travel] = Tr("Travel by plane"),
            [AmbientOptions.Trip] = Tr("Travel by car or boat"),
        };
        var moveBoxes = AmbientOptions.All.ToDictionary(key => key, key => new CheckBox { Content = moveNames[key], IsChecked = ViewModel.SlideshowMoveOn(key) });
        var titleCardBox = new CheckBox { Content = Tr("Opening title card"), IsChecked = ViewModel.SlideshowTitleCard };
        var animationOptions = new StackPanel { Spacing = 0, Children = { slideGap }, Margin = new Thickness(0, 0, 0, 0) };
        foreach (var box in moveBoxes.Values)
            animationOptions.Children.Add(box);
        animationOptions.Children.Add(titleCardBox);
        slideLightTable.Toggled += (_, _) => animationOptions.Opacity = slideLightTable.IsOn ? 1 : 0.5;
        animationOptions.Opacity = slideLightTable.IsOn ? 1 : 0.5;
        // A trip show may start with the globe at home and a flight to the first photo (Lasse 2026-12-17). Home comes from the photos
        // (the area with pictures in most months); a place typed here wins.
        var fromHome = new ToggleSwitch { Header = Tr("Start trips from home"), OnContent = Tr("On"), OffContent = Tr("Off"), IsOn = ViewModel.SlideshowFromHome };
        var typedHome = ViewModel.TypedHome;
        var homeNow = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var homeBox = new TextBox { PlaceholderText = Tr("Type a place, for example Hamburg"), MinWidth = 280 };
        var homeFind = new Button { Content = Tr("Find") };
        var homeAuto = new Button { Content = Tr("Use the place from my photos") };
        var homeFound = (SlidePlace?)null;
        var homeFoundKnown = false;
        void ShowHome()
        {
            homeAuto.Visibility = typedHome is null ? Visibility.Collapsed : Visibility.Visible;
            static string Name(SlidePlace p) => p.Name ?? $"{p.Latitude:0.0}, {p.Longitude:0.0}";
            if (typedHome is not null)
                homeNow.Text = Tr("Home: {0}", Name(typedHome));
            else if (!homeFoundKnown)
                homeNow.Text = Tr("Looking for home in your photos…");
            else if (homeFound is not null)
                homeNow.Text = Tr("Home: {0} (found from your photos)", Name(homeFound));
            else
                homeNow.Text = Tr("No home found yet. It needs photos with positions from several months; type a place instead.");
        }
        ShowHome();
        _ = Task.Run(() => ViewModel.FoundHome()).ContinueWith(t =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                homeFound = t.IsCompletedSuccessfully ? t.Result : null;
                homeFoundKnown = true;
                ShowHome();
            });
        });
        homeFind.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(homeBox.Text))
                return;
            homeFind.IsEnabled = false;
            var hit = await ViewModel.FindPlaceAsync(homeBox.Text);
            homeFind.IsEnabled = true;
            if (hit is null)
            {
                homeNow.Text = Tr("That place was not found (or there is no internet connection).");
                return;
            }
            typedHome = hit;
            homeBox.Text = "";
            ShowHome();
        };
        homeAuto.Click += (_, _) =>
        {
            typedHome = null;
            ShowHome();
        };
        var fromHomePanel = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                fromHome,
                homeNow,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { homeBox, homeFind } },
                homeAuto,
                new TextBlock
                {
                    Text = Tr("A show of a trip then starts with the globe at home: the plane flies to the first photo’s place. Only when that is 500 km or more from home, and only for shows that start at their first photo in time order. A place typed here replaces the one found from your photos."),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                },
            },
        };
        slideLightTable.Toggled += (_, _) => fromHomePanel.Opacity = slideLightTable.IsOn ? 1 : 0.5;
        fromHomePanel.Opacity = slideLightTable.IsOn ? 1 : 0.5;
        // Slideshow music: on or off, how loud, and one song or chosen from the photos.
        var slideMusic = new ToggleSwitch { Header = Tr("Music"), OnContent = Tr("On"), OffContent = Tr("Off"), IsOn = ViewModel.SlideshowMusic };
        var endWithMusic = new ToggleSwitch { Header = Tr("Show ends with the song"), OnContent = Tr("On"), OffContent = Tr("Off"), IsOn = ViewModel.SlideshowEndWithMusic };
        var whySong = new ToggleSwitch { Header = Tr("Show why the song was chosen"), OnContent = Tr("On"), OffContent = Tr("Off"), IsOn = ViewModel.SlideshowWhySong };
        var ownMusic = new ComboBox { Header = Tr("Which songs"), MinWidth = 320 };
        ownMusic.Items.Add(Tr("Built-in songs only"));
        ownMusic.Items.Add(Tr("Built-in for special photos, my music otherwise"));
        ownMusic.Items.Add(Tr("My music only"));
        ownMusic.SelectedIndex = ViewModel.SlideshowOwnMusic;
        var musicVolume = new Slider { Header = Tr("Music volume"), Minimum = 10, Maximum = 100, StepFrequency = 5, MinWidth = 320, Value = Math.Clamp(ViewModel.SlideshowMusicVolume, 10, 100) };
        var musicSongs = ViewModel.PlayableSongs;
        var musicSong = new ComboBox { Header = Tr("Song"), MinWidth = 320 };
        musicSong.Items.Add(Tr("Chosen from the photos"));
        foreach (var song in musicSongs)
            musicSong.Items.Add($"{song.Theme}: {song.Title}");
        musicSong.SelectedIndex = Math.Max(0, musicSongs.ToList().FindIndex(t => t.Id == ViewModel.SlideshowMusicTrack) + 1);
        // Discover (DS-1): the fewest stars a highlight needs.
        var discoverRating = new ComboBox { Header = Tr("Highlights need"), MinWidth = 320 };
        discoverRating.Items.Add(Tr("Automatic (best first, wider when there are few)"));
        discoverRating.Items.Add(Tr("1 star or more"));
        for (var minStars = 2; minStars <= 5; minStars++)
            discoverRating.Items.Add(minStars == 5 ? Tr("5 stars only") : Tr("{0} stars or more", minStars));
        discoverRating.SelectedIndex = ViewModel.DiscoverMinRating;
        var discoverCount = new ComboBox { Header = Tr("Photos in one play"), MinWidth = 320 };
        foreach (var choice in SlideSampler.CountChoices)
            discoverCount.Items.Add(Tr("{0} photos", choice));
        discoverCount.SelectedIndex = Math.Max(0, SlideSampler.CountChoices.ToList().IndexOf(
            SlideSampler.CountChoices.MinBy(choice => Math.Abs(choice - ViewModel.DiscoverPlayCount))));
        var slideshow = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = Tr("Photos"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                slideSeconds,
                slideRating,
                slideBetween,
                new TextBlock
                {
                    Text = Tr("Videos play to their end. Rejected photos are never shown, and similar shots only once."),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                },
                new TextBlock { Text = Tr("Animations"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 8, 0, 0) },
                slideLightTable,
                animationOptions,
                new TextBlock
                {
                    Text = Tr("Photos of one day in one place just fade into each other. A new day or a new place always gets its own animation, and in between one of the animations above breaks the run now and then. With Windows animations off, photos just fade."),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                },
                fromHomePanel,
                new TextBlock { Text = Tr("Captions"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 8, 0, 0) },
                slideCaptions,
                new TextBlock
                {
                    Text = Tr("The place and month appear at the bottom left when a new place or story starts, unless the animation before it already showed them."),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                },
                new TextBlock { Text = Tr("People"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 8, 0, 0) },
                slideNames,
                new TextBlock
                {
                    Text = Tr("A ring is drawn round a person’s face and their name appears beside it, once per person in a show. Only people named in the photos’ files are shown, and not hidden ones."),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                },
                new TextBlock { Text = Tr("Music"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 8, 0, 0) },
                slideMusic,
                ownMusic,
                musicSong,
                endWithMusic,
                musicVolume,
                whySong,
                new TextBlock
                {
                    Text = Tr("A small note at the top left of the show tells the song, how the photos’ mood and the song’s mood compare, what each part of the score gave, and the next best songs."),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                },
                new TextBlock
                {
                    Text = Tr("The music is chosen from where the photos were taken and their tags: a wedding, a party, snow, a beach, or the country you travelled in. Pick a song to play it every time. Videos play with their own sound, and the music waits."),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                },
                new TextBlock
                {
                    Text = Tr("Your own music comes from the music folders chosen in Settings › App. It is played in a shuffled order, not matched to the photos yet. Special photos (a wedding, a party, a trip abroad) still get the built-in songs made for them, unless you choose “My music only”."),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                },
                new TextBlock { Text = Tr("Discover"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 8, 0, 0) },
                discoverRating,
                discoverCount,
                new TextBlock
                {
                    Text = Tr("Discover shows these photos as highlights, best rated first and flagged ones ahead of others. Rejected photos never show, and similar shots only once."),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                },
                MusicSettings(),
            },
        };

        var gallery = new StackPanel
        {
            Spacing = 12,
            Visibility = Visibility.Collapsed,
            Children =
            {
                startPage,
                defaultSort,
                new TextBlock
                {
                    Text = Tr("Each folder opens in this order. The order box in the filter bar changes it for the folder you are looking at."),
                    TextWrapping = TextWrapping.Wrap,
                },
                autoAdvance,
                findPeople,
                peopleProgress,
                findDuplicates,
                duplicatesProgress,
                checkQuality,
                qualityProgress,
                new TextBlock
                {
                    Text = Tr("Photos not looked at yet are searched quietly whenever nothing else is running. Turning this on downloads the face models first if they aren't there yet."),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                },
                tips,
                tipsAgain,
            },
        };

        // Editing tab
        var crop = new ComboBox { Header = Tr("Crop shape to start with"), MinWidth = 320 };
        foreach (var ratio in CropRatios.All)
            crop.Items.Add(ratio.Name);
        crop.SelectedIndex = CropRatios.All.ToList().IndexOf(CropRatios.Find(ViewModel.CropRatio));

        var backUp = new ToggleSwitch
        {
            // In the app's language; WinUI's own "On"/"Off" follow Windows.
            OnContent = Tr("On"),
            OffContent = Tr("Off"),
            Header = Tr("Keep a copy of a photo before opening it in another app"),
            IsOn = ViewModel.BackUpBeforeOpenWith,
            Margin = new Thickness(0, 12, 0, 0),
        };

        var favourites = FavouriteAppsSettings(out var chosenApps);

        var processorOnly = new ToggleSwitch
        {
            OnContent = Tr("On"),
            OffContent = Tr("Off"),
            Header = Tr("Use only the processor for AI upscaling, the magic eraser, noise reduction and blur removal"),
            IsOn = ViewModel.UpscaleOnProcessorOnly,
            Margin = new Thickness(0, 12, 0, 0),
        };

        // Which model Scale up draws faces again with (Lasse, 2026-12-01: try both on real photos).
        var faceModel = new ComboBox
        {
            Header = Tr("Scale up draws faces again with"),
            Items = { Tr("GFPGAN (crisper)"), Tr("RestoreFormer++ (more natural)") },
            SelectedIndex = ViewModel.FaceRestoreKind == FaceRestoreKind.RestoreFormer ? 1 : 0,
            Margin = new Thickness(0, 12, 0, 0),
        };

        // What the Beauty look does (E-10); the same choice is in the right-click menu of its button.
        var beautyChecks = BeautyPartLabels()
            .Select(p => (p.Part, Box: new CheckBox { Content = p.Label, IsChecked = ViewModel.BeautyParts.HasFlag(p.Part) }))
            .ToList();
        var beautyPanel = new StackPanel { Spacing = 0, Margin = new Thickness(0, 12, 0, 0) };
        beautyPanel.Children.Add(new TextBlock { Text = Tr("The Beauty look"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        foreach (var check in beautyChecks)
            beautyPanel.Children.Add(check.Box);

        var croppingPanel = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                crop,
                new TextBlock
                {
                    Text = Tr("The crop tool starts with this shape, turned to match each photo. You can still pick another shape while cropping."),
                    TextWrapping = TextWrapping.Wrap,
                },
                favourites,
                backUp,
                new TextBlock
                {
                    Text = Tr("Undo and Back to original still work after editing a photo in these apps."),
                    TextWrapping = TextWrapping.Wrap,
                },
                processorOnly,
                new TextBlock
                {
                    Text = Tr("Repairing a damaged photo can bring back detail with AI. It runs on the graphics card when there is one; turn this on if it fails there or the result looks wrong."),
                    TextWrapping = TextWrapping.Wrap,
                },
                faceModel,
                new TextBlock
                {
                    Text = Tr("The model is downloaded the next time Scale up needs it. Each face is checked against the person’s other photos, so it keeps looking like them."),
                    TextWrapping = TextWrapping.Wrap,
                },
                beautyPanel,
            },
        };
        var cropping = new ScrollViewer
        {
            MaxHeight = 480,
            Padding = new Thickness(0, 0, 12, 0),
            Visibility = Visibility.Collapsed,
            Content = croppingPanel,
        };

        // Appearance tab
        var appearance = AppearanceTab(out var chosenAppearance, out var revertAppearance);
        appearance.Visibility = Visibility.Collapsed;

        // Linked apps tab: Google Photos and OneDrive
        using var dialogClosed = new CancellationTokenSource();
        var linked = new ScrollViewer
        {
            MaxHeight = 480,
            Padding = new Thickness(0, 0, 12, 0),
            Visibility = Visibility.Collapsed,
            Content = new StackPanel
            {
                Spacing = 24,
                Children =
                {
                    new StackPanel
                    {
                        Spacing = 4,
                        Children =
                        {
                            withoutGps,
                            new TextBlock
                            {
                                Text = Tr("A copy without the position is sent; your photo keeps it. Place names, people and tags stay. Photos already in your OneDrive folder are linked as they are."),
                                TextWrapping = TextWrapping.Wrap,
                                Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                            },
                        },
                    },
                    new Border { Height = 1, Background = ThemeBrush("DividerStrokeColorDefaultBrush") },
                    GoogleSection(dialogClosed.Token), new Border { Height = 1, Background = ThemeBrush("DividerStrokeColorDefaultBrush") }, OneDriveSection(dialogClosed.Token) },
            },
        };

        // Keyboard tab
        var keyboard = new ScrollViewer { Content = ShortcutList(), MaxHeight = 480, Visibility = Visibility.Collapsed };

        // Tags tab (tag management) and Dates and places tab
        string? showTag = null;
        ContentDialog? dialog = null;
        var tags = TagManagementPage(tag =>
        {
            showTag = tag;
            dialog?.Hide();
        });
        tags.Visibility = Visibility.Collapsed;
        var datesAndPlaces = DatesAndPlacesPage(out var chosenDatesAndPlaces);
        var tracksPage = TracksPage(out var chosenTracks);

        // Info tab: version and credits
        var info = InfoPage();
        var languagePage = LanguagePage(out var chosenLanguage);

        // Which facts "More details" in the info pane shows, two columns of ticks.
        var detailBoxes = new List<(string Key, CheckBox Box)>();
        var detailGrid = new Grid { ColumnSpacing = 12 };
        detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var detailRows = (Core.Metadata.PhotoDetails.All.Count + 1) / 2;
        for (var i = 0; i < detailRows; i++)
            detailGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < Core.Metadata.PhotoDetails.All.Count; i++)
        {
            var detail = Core.Metadata.PhotoDetails.All[i];
            var box = new CheckBox { Content = detail.Label, IsChecked = ViewModel.DetailKeys.Contains(detail.Key), MinWidth = 0 };
            Grid.SetRow(box, i % detailRows);
            Grid.SetColumn(box, i / detailRows);
            detailGrid.Children.Add(box);
            detailBoxes.Add((detail.Key, box));
        }

        AppRelease? updateTo = null;
        var updates = UpdatesSettings(release =>
        {
            updateTo = release;
            dialog?.Hide();
        }, out var chosenUpdates);

        var detailHeading = new TextBlock { Text = Tr("More details in the info pane"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] };

        // App tab: how the gallery behaves, the details pane, the language and updates.
        gallery.Visibility = languagePage.Visibility = Visibility.Visible;
        var appPage = new ScrollViewer
        {
            MaxHeight = 480,
            Padding = new Thickness(0, 0, 12, 0),
            Visibility = Visibility.Collapsed,
            Content = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    gallery,
                    new Border { Height = 1, Background = ThemeBrush("DividerStrokeColorDefaultBrush") },
                    detailHeading,
                    detailGrid,
                    new Border { Height = 1, Background = ThemeBrush("DividerStrokeColorDefaultBrush") },
                    new TextBlock { Text = Tr("Language"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                    languagePage,
                    new Border { Height = 1, Background = ThemeBrush("DividerStrokeColorDefaultBrush") },
                    PrivateModeSettings(),
                    new Border { Height = 1, Background = ThemeBrush("DividerStrokeColorDefaultBrush") },
                    updates,
                },
            },
        };

        // Slideshow tab: photos, animations, music and Discover.
        var slideshowPage = new ScrollViewer
        {
            MaxHeight = 480,
            Padding = new Thickness(0, 0, 12, 0),
            Visibility = Visibility.Collapsed,
            Content = slideshow,
        };

        // Tags tab: your tags, and the list auto-tagging picks from, one at a time.
        var ownTagsTab = new SelectorBarItem { Text = Tr("Your tags"), IsSelected = true };
        var aiTagsTab = new SelectorBarItem { Text = Tr("AI tagging") };
        var tagsBar = new SelectorBar { Items = { ownTagsTab, aiTagsTab }, Margin = new Thickness(-12, -8, 0, 4) };
        tags.Visibility = Visibility.Visible;
        var taggingScroller = new ScrollViewer { Content = tagging, Padding = new Thickness(0, 0, 12, 0), Visibility = Visibility.Collapsed };
        tagsBar.SelectionChanged += (_, _) =>
        {
            var ai = tagsBar.SelectedItem == aiTagsTab;
            tags.Visibility = ai ? Visibility.Collapsed : Visibility.Visible;
            taggingScroller.Visibility = ai ? Visibility.Visible : Visibility.Collapsed;
        };
        var tagsPage = new Grid { Visibility = Visibility.Collapsed, MaxHeight = 520 };
        tagsPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tagsPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(tags, 1);
        Grid.SetRow(taggingScroller, 1);
        tagsPage.Children.Add(tagsBar);
        tagsPage.Children.Add(tags);
        tagsPage.Children.Add(taggingScroller);

        // The tabs are listed down the left side; the pages share one cell so the dialog keeps its size.
        (string Text, string Glyph, FrameworkElement Page)[] pages =
        [
            (Tr("App"), "\uECAA", appPage),
            (Tr("Slideshow"), "\uE714", slideshowPage),
            (Tr("Appearance"), "\uE790", appearance),
            (Tr("Tags"), "\uE8EC", tagsPage),
            (Tr("Dates and places"), "\uE787", datesAndPlaces),
            (Tr("GPS tracks"), "\uE81D", tracksPage),
            (Tr("Editing"), "\uE7A8", cropping),
            (Tr("Linked apps"), "\uE71B", linked),
            (Tr("Keyboard"), "\uE765", keyboard),
            (Tr("Info"), "\uE946", info),
        ];
        var tabs = new ListView { SelectionMode = ListViewSelectionMode.Single, Width = 200 };
        foreach (var (text, glyph, _) in pages)
        {
            // Sized by the font, not squeezed into a box, which cut the glyphs off at the right.
            var symbol = new FontIcon { Glyph = glyph, FontSize = 16 };
            tabs.Items.Add(new ListViewItem
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 12,
                    Children = { symbol, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } },
                },
            });
        }
        tabs.SelectionChanged += (_, _) =>
        {
            for (var i = 0; i < pages.Length; i++)
                pages[i].Page.Visibility = i == tabs.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
        };
        tabs.SelectedIndex = cloudTab is not null ? Array.FindIndex(pages, p => p.Page == linked)
            : Math.Max(0, Array.FindIndex(pages, p => p.Text == tab));

        var pageArea = new Grid { MinHeight = 480, Width = 580 };
        foreach (var page in pages)
            pageArea.Children.Add(page.Page);
        var layout = new Grid { ColumnSpacing = 16 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var divider = new Border { Background = ThemeBrush("DividerStrokeColorDefaultBrush") };
        Grid.SetColumn(divider, 1);
        Grid.SetColumn(pageArea, 2);
        layout.Children.Add(tabs);
        layout.Children.Add(divider);
        layout.Children.Add(pageArea);

        dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Settings"),
            Content = layout,
            PrimaryButtonText = Tr("Save"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        // Wide enough for the tab list next to the pages.
        dialog.Resources["ContentDialogMaxWidth"] = 900.0;
        if (showDetailChoice)
        {
            // From the hint under "More details": scroll to the choice and put the keyboard on its first box.
            dialog.Opened += (_, _) =>
            {
                detailHeading.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
                if (detailBoxes.Count > 0)
                    detailBoxes[0].Box.Focus(FocusState.Programmatic);
            };
        }
        var answer = await dialog.ShowThemedAsync();
        dialogClosed.Cancel();
        if (showTag is not null)
        {
            // "Show these photos" in Settings › Tags: closes Settings without saving, and filters the grid.
            revertAppearance();
            ViewModel.FilterByTag(showTag);
            return;
        }
        // "Update now" in Settings › App keeps what was changed, like Save.
        if (answer != ContentDialogResult.Primary && updateTo is null)
        {
            revertAppearance();
            return;
        }

        if (chosenLanguage() is { } uiLanguage)
            ViewModel.SaveUiLanguage(uiLanguage);
        var (keepDatesInSync, syncDatesInBackground, placeLanguage, addPlaceNames) = chosenDatesAndPlaces();
        ViewModel.SaveDatesAndPlaces(keepDatesInSync, placeLanguage);
        ViewModel.SaveSyncDatesInBackground(syncDatesInBackground);
        ViewModel.SaveAddPlaceNamesAutomatically(addPlaceNames);
        SaveTrackSettings(chosenTracks());

        var (theme, palette) = chosenAppearance();
        ViewModel.SaveAppearance(theme, palette);
        var code = language.SelectedIndex == 1 ? "de" : "en";
        list.AddTyped();
        var labels = list.Tags;
        // Kept as "the starter list" while unchanged, so it follows the language.
        var isStarter = labels.SequenceEqual(AutoTags.StarterList(code));
        // An untouched slider keeps the saved threshold exactly, so nothing counts as changed.
        var chosenThreshold = threshold.Value == savedPosition ? ViewModel.AutoTagThreshold : AutoTagSettings.ThresholdFromSlider(threshold.Value);
        ViewModel.SaveAutoTagSettings(isStarter ? null : labels, code, chosenThreshold);
        // Background tagging and searching in your own words need the tagging model: ask for it now (Settings
        // has closed), and leave both off if it isn't wanted, so the settings never say on while nothing happens.
        var automaticKey = MainViewModel.AutomaticTaggingChoices[Math.Max(0, automaticTagging.SelectedIndex)].Key;
        var wantsModel = searchByMeaning.IsOn || automaticKey != AutoTagSettings.AutomaticOff;
        var changed = searchByMeaning.IsOn != ViewModel.SearchByMeaning || automaticKey != ViewModel.AutomaticTagging;
        if (changed && wantsModel && !MainViewModel.IsTagModelInstalled && !await EnsureTagModelAsync())
            (automaticKey, searchByMeaning.IsOn) = (AutoTagSettings.AutomaticOff, false);
        await ViewModel.SaveMeaningSettingsAsync(automaticKey, searchByMeaning.IsOn);
        if (crop.SelectedIndex >= 0)
            ViewModel.SaveCropRatio(CropRatios.All[crop.SelectedIndex].Key);
        if (startPage.SelectedIndex >= 0)
            ViewModel.SaveStartPage(startPage.SelectedIndex);
        if (defaultSort.SelectedIndex >= 0)
            ViewModel.SaveDefaultSort(defaultSort.SelectedIndex);
        ViewModel.SaveAutoAdvance(autoAdvance.IsOn);
        ViewModel.SaveSlideshow(MainViewModel.SlideshowSecondChoices[Math.Max(0, slideSeconds.SelectedIndex)], Math.Max(0, slideRating.SelectedIndex), slideLightTable.IsOn,
            moveBoxes.Where(m => m.Value.IsChecked != true).Select(m => m.Key).ToList(), Math.Max(0, slideGap.SelectedIndex), titleCardBox.IsChecked == true, slideBetween.SelectedIndex == 1, slideNames.IsOn, slideCaptions.IsOn);
        ViewModel.SaveSlideshowHome(fromHome.IsOn, typedHome);
        ViewModel.SaveSlideshowMusic(slideMusic.IsOn, (int)musicVolume.Value, musicSong.SelectedIndex > 0 && musicSong.SelectedIndex <= musicSongs.Count ? musicSongs[musicSong.SelectedIndex - 1].Id : null, endWithMusic.IsOn, Math.Max(0, ownMusic.SelectedIndex), whySong.IsOn);
        ViewModel.SaveDiscoverMinRating(Math.Max(0, discoverRating.SelectedIndex));
        ViewModel.SaveDiscoverPlayCount(SlideSampler.CountChoices[Math.Max(0, discoverCount.SelectedIndex)]);
        if (_workspace == Workspace.Discover)
            _ = ShowDiscoverPageAsync();
        ViewModel.SaveSendWithoutGps(withoutGps.IsOn);
        ViewModel.SaveShowTips(tips.IsOn);
        // The search in the background needs the face models: ask for them now (Settings has closed), and
        // leave it off if they aren't wanted, so the setting never says on while nothing happens.
        var findPeopleOn = findPeople.IsOn && !MainViewModel.IsFaceModelInstalled ? await EnsureFaceModelAsync() : findPeople.IsOn;
        ViewModel.SaveFindPeopleAutomatically(findPeopleOn);
        if (findDuplicates.IsOn != ViewModel.FindDuplicatesAutomatically)
            ViewModel.SaveFindDuplicatesAutomatically(findDuplicates.IsOn);
        if (checkQuality.IsOn != ViewModel.CheckQualityAutomatically)
            ViewModel.SaveCheckQualityAutomatically(checkQuality.IsOn);
        ViewModel.SaveDetailKeys(detailBoxes.Where(d => d.Box.IsChecked == true).Select(d => d.Key).ToList());
        _ = ShowMoreDetailsAsync();
        ViewModel.SaveFavouriteApps(chosenApps());
        if (backUp.IsOn != ViewModel.BackUpBeforeOpenWith)
            ViewModel.SaveBackUpBeforeOpenWith(backUp.IsOn);
        if (processorOnly.IsOn != ViewModel.UpscaleOnProcessorOnly)
            ViewModel.SaveUpscaleOnProcessorOnly(processorOnly.IsOn);
        var chosenFaceModel = faceModel.SelectedIndex == 1 ? FaceRestoreKind.RestoreFormer : FaceRestoreKind.Gfpgan;
        if (chosenFaceModel != ViewModel.FaceRestoreKind)
            ViewModel.SaveFaceRestoreKind(chosenFaceModel);
        var beautyParts = beautyChecks.Where(c => c.Box.IsChecked == true).Aggregate(BeautyParts.None, (all, c) => all | c.Part);
        if (beautyParts != ViewModel.BeautyParts)
            ViewModel.SaveBeautyParts(beautyParts);
        var (updateChannel, checkForUpdates) = chosenUpdates();
        ViewModel.SaveUpdateSettings(updateChannel, checkForUpdates);
        if (updateTo is not null)
            await UpdateAsync(updateTo);
    }

    /// <summary>Brings the Edit pane, its crop controls and its footer up to date with the edit being previewed.</summary>
    private void UpdateEditBar()
    {
        SyncEditPane();
        FlattenPanoramaForEdit();
        ShowToolCard(CropShapePanel, _cropping);
        SyncKeptCrop();
        UpdateEditFooter();
    }

    private void UpdateUndoButtons()
    {
        var edits = ViewerItem is { } item ? EditHistory.EditCount(item.Path) : 0;
        SavedEditsPanel.Visibility = edits > 0 ? Visibility.Visible : Visibility.Collapsed;
        SavedEditsText.Text = edits == 1 ? Tr("Saved with 1 edit.") : Tr("Saved with {0} edits.", edits);
        UpdateEditFooter();

        // An animated WebP or an AVI, MTS, MKV or WMV video can't be turned. Faded rather than disabled, so the
        // tooltip still says why (as Busy.Gate does).
        var stuck = ViewerItem is { CanRotate: false } shown ? PixelTurner.CantRotateHint(shown.Path) : null;
        foreach (var (button, tip) in new[] { (ViewerRotateLeftButton, Tr("Rotate left (Ctrl+,)")), (ViewerRotateRightButton, Tr("Rotate right (Ctrl+.)")) })
        {
            button.Opacity = stuck is null ? 1 : 0.4;
            ToolTipService.SetToolTip(button, stuck ?? tip);
        }
    }

    private void CancelEdit()
    {
        var wasAdjusted = _autoLight || HasPixelChanges;
        EndEdit();
        if (wasAdjusted && _viewerPixels is { } pixels)
            _ = ShowPixelsAsync(pixels);
    }

    private async Task ShowPixelsAsync(DecodedImage pixels) => ViewerCanvas.Source = await ImageLoader.ToImageSourceAsync(pixels);

    private void EndEdit()
    {
        _cropping = false;
        _appliedCrop = null;
        _appliedCropShape = null;
        _autoLight = false;
        ViewerCanvas.IsCropping = false;
        _autoCurve = null;
        ResetPixelChanges();
        _editSteps.Clear();
        UpdateEditBar();
    }

    private async void ViewerSaveEdit_Click(object sender, RoutedEventArgs e) => await SaveViewerEditAsync();

    private async void SaveAsJpeg_Click(object sender, RoutedEventArgs e) => await SaveViewerEditAsync(asJpeg: true);

    private async void SaveCopy_Click(object sender, RoutedEventArgs e) => await SaveViewerEditAsync(asCopy: true);

    private async void SaveJpegCopy_Click(object sender, RoutedEventArgs e) => await SaveViewerEditAsync(asJpeg: true, asCopy: true);

    /// <summary>
    /// Saves the edit on show, over the photo or (<paramref name="asCopy"/>) as a new file next to it; false when it
    /// wasn't saved (still retouching, or the save failed).
    /// </summary>
    private async Task<bool> SaveViewerEditAsync(bool asJpeg = false, bool asCopy = false)
    {
        if (ViewerItem is not { } item)
            return true;

        // A crop that still covers (nearly) the whole photo is no crop.
        Rect? crop = _cropping ? ViewerCanvas.Crop : _appliedCrop;
        if (crop is { Width: > 0.999, Height: > 0.999 })
            crop = null;
        var curve = _autoLight ? _autoCurve : null;
        if (crop is null && curve is null && !HasPixelChanges)
        {
            CancelEdit();
            return true;
        }

        if (_retouching)
        {
            ViewModel.Inform(Tr("Wait a moment until the retouch is done, then save."));
            return false;
        }
        if (!await ConfirmEditLossAsync(item, asJpeg, asCopy))
            return false;
        // The models Scale up needs (the face model may have been changed in Settings since the size was chosen).
        if (_scaleUp != ScaleUpTarget.None && !await EnsureScaleUpModelsAsync())
            return false;
        // Scale up asks first when it would take long here, and can then use the faster model instead.
        var scaleUpQuality = MainViewModel.ScaleUpQuality;
        var scaleUpEvenIfSlow = false;
        bool saved;
        while (true)
        {
            try
            {
                saved = await SaveViewerEditOnceAsync(item, crop, curve, asJpeg, asCopy, scaleUpQuality, scaleUpEvenIfSlow);
                break;
            }
            catch (SlowUpscaleException slow)
            {
                ViewerProgress.IsActive = false;
                if (await AskSlowScaleUpAsync(slow, scaleUpQuality) is not { } quality)
                    return false;
                (scaleUpQuality, scaleUpEvenIfSlow) = (quality, quality == scaleUpQuality);
            }
        }
        if (saved)
        {
            // A copy leaves this photo as it was: the edit ends and the photo shows unchanged.
            if (asCopy)
                CancelEdit();
            await ShowViewerImageAsync();
        }
        return saved;
    }

    private async Task<bool> SaveViewerEditOnceAsync(PhotoItemViewModel item, Rect? crop, byte[]? curve, bool asJpeg, bool asCopy,
                                                     UpscaleQuality scaleUpQuality, bool scaleUpEvenIfSlow)
    {
        ViewerProgress.IsActive = true;
        try
        {
            return await ViewModel.SaveEditAsync(item, crop, curve, _adjustments, _flipHorizontal, _flipVertical, StraightenBeforeFlip,
                                                  ChosenLook, _lookStrength, _strokes.ToList(),
                                                  ChosenLook is { Beauty: true } ? _beautyFaces ?? [] : [], ViewModel.BeautyParts,
                                                  asJpeg: asJpeg, asCopy: asCopy, noiseStrength: AiNoiseStrength,
                                                  deblurStrength: DeblurStrength, sharpenStrength: QuickSharpenStrength,
                                                  quickNoiseStrength: QuickNoiseStrength,
                                                  scaleUp: _scaleUp, scaleUpQuality: scaleUpQuality, scaleUpEvenIfSlow: scaleUpEvenIfSlow);
        }
        finally
        {
            ViewerProgress.IsActive = false;
        }
    }

    /// <summary>
    /// Says before saving what the edit can't keep (E-16): HDR, when the edited file can't carry the gain map, and
    /// Lightroom's own edits, which are removed so Lightroom doesn't put them on top of this edit. One question for
    /// both; true when there is nothing to say or the user chose to save.
    /// </summary>
    private async Task<bool> ConfirmEditLossAsync(PhotoItemViewModel item, bool asJpeg, bool asCopy)
    {
        if (await ViewModel.CheckEditAsync(item, asJpeg) is not { } check)
            return true;
        var lines = new List<string>();
        if (check.LosesHdr)
            lines.Add(asCopy
                ? Tr("This is an HDR photo. The copy can’t keep the extra brightness for HDR screens, so it will look the same on every screen (SDR).")
                : Tr("This is an HDR photo. The edited photo can’t keep the extra brightness for HDR screens, so it will look the same on every screen (SDR)."));
        // A copy is a new file: the photo keeps Lightroom's edits, so there is nothing to ask.
        if (check.RemovesLightroomEdits && !asCopy)
            lines.Add(Tr("This photo has edits from Lightroom or Camera Raw. They will be removed, so Lightroom doesn’t put its edit on top of this one."));
        if (lines.Count == 0)
            return true;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Save the edit?"),
            Content = new TextBlock { Text = string.Join("\n\n", lines), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Tr("Save"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowThemedAsync() == ContentDialogResult.Primary;
    }

    private async void ViewerUndo_Click(object sender, RoutedEventArgs e)
    {
        if (ViewerItem is not { } item)
            return;
        await ViewModel.UndoEditAsync(item);
        await ShowViewerImageAsync();
    }

    private async void ViewerRevert_Click(object sender, RoutedEventArgs e)
    {
        if (ViewerItem is not { } item)
            return;
        var edits = EditHistory.EditCount(item.Path);
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Back to the original?"),
            Content = edits == 1
                ? Tr("The photo goes back to how it was before it was edited. Tags, rating and other details you changed are kept.")
                : Tr("The photo goes back to how it was before all {0} edits, and the edits cannot be undone afterwards. Tags, rating and other details you changed are kept.", edits),
            PrimaryButtonText = Tr("Back to original"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowThemedAsync() != ContentDialogResult.Primary)
            return;
        await ViewModel.RevertEditAsync(item);
        await ShowViewerImageAsync();
    }

    // The viewer's keys (Esc, arrows) only act while the viewer is open.
    private void ViewerAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // Esc first puts away the retouch brush or cancels the crop, and only then leaves the viewer.
        if (sender.Key == VirtualKey.Escape && IsViewerOpen && EndEditTool(cancel: true))
        {
            args.Handled = true;
            return;
        }
        // On a slider of the Edit pane the arrows move the slider, not to the next photo (which would drop the edit).
        if (!IsViewerOpen || (sender.Key is VirtualKey.Left or VirtualKey.Right && FocusManager.GetFocusedElement(Root.XamlRoot) is Slider))
            args.Handled = true;
    }
}
