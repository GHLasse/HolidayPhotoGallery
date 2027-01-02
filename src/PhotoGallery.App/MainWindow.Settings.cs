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
using PhotoGallery.Core.Settings;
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

/// <summary>The Settings dialog. Its pages and settings are listed in Core's <c>SettingsCatalog</c>.</summary>
public sealed partial class MainWindow
{
    private async Task ShowSettingsAsync(SettingsPage? page = null, SettingId? setting = null)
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
                    Text = Tr("Your own music comes from the music folders chosen in Settings › {0}. It is played in a shuffled order, not matched to the photos yet. Special photos (a wedding, a party, a trip abroad) still get the built-in songs made for them, unless you choose “My music only”.", Tr(SettingsCatalog.PageNameOf(SettingId.MusicFolders))),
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
        var contents = new Dictionary<SettingsPage, FrameworkElement>
        {
            [SettingsPage.App] = appPage,
            [SettingsPage.Slideshow] = slideshowPage,
            [SettingsPage.Appearance] = appearance,
            [SettingsPage.Tags] = tagsPage,
            [SettingsPage.DatesAndPlaces] = datesAndPlaces,
            [SettingsPage.GpsTracks] = tracksPage,
            [SettingsPage.Editing] = cropping,
            [SettingsPage.LinkedApps] = linked,
            [SettingsPage.Keyboard] = keyboard,
            [SettingsPage.Info] = info,
        };
        var pages = SettingsCatalog.Pages.Select(p => (Text: Tr(p.Name), p.Glyph, Page: contents[p.Page])).ToArray();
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
        var start = setting is { } wanted ? SettingsCatalog.PageOf(wanted) : page ?? SettingsCatalog.Pages[0].Page;
        tabs.SelectedIndex = Math.Max(0, Array.FindIndex(pages, p => p.Page == contents[start]));

        var pageArea = new Grid { MinHeight = 480, Width = 580 };
        foreach (var item in pages)
            pageArea.Children.Add(item.Page);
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
        if (setting == SettingId.InfoDetails)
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
}
