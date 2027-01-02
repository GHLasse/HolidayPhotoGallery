using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PhotoGallery.Core.Settings;
using PhotoGallery.App.Controls;
using PhotoGallery.App.Imaging;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Discover;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Slideshow;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

/// <summary>
/// The Discover page (DS-1), next to People: a hero "On this day" and shelves of trips, favourite people, the best
/// of a year and top destinations, all from the photos' own stars, people and places (Core's <see cref="Highlights"/>).
/// Every card plays as a slideshow in the AL-3 player; right-click leads to the photos in the Library.
/// </summary>
public sealed partial class MainWindow
{
    private const double CardWidth = 240, CardHeight = 160, TileWidth = 180, TileHeight = 132, HeroHeight = 300;

    private HighlightSet _discoverSet = HighlightSet.Empty;
    private int _discoverVersion;
    private DispatcherTimer? _heroTimer;
    private int _discoverYear;
    private bool? _discoverAllTimePeople; // null until picked
    private bool _discoverCities = true; // top destinations by city, unless the country was chosen

    /// <summary>Builds the page from the highlights; quick when nothing changed since the last visit.</summary>
    private async Task ShowDiscoverPageAsync()
    {
        var version = ++_discoverVersion;
        var loading = DiscoverShelves.Children.Count == 0 || !ViewModel.HasLoaded;
        DiscoverLoading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        DiscoverLoadingRing.IsActive = loading;
        HighlightSet set;
        try
        {
            set = ViewModel.HasLoaded ? await ViewModel.HighlightsAsync() : HighlightSet.Empty;
        }
        catch (Exception ex)
        {
            App.Trace($"discover: {ex}");
            set = HighlightSet.Empty;
        }
        if (version != _discoverVersion)
            return; // a newer build took over
        DiscoverLoading.Visibility = Visibility.Collapsed;
        DiscoverLoadingRing.IsActive = false;
        if (!ViewModel.HasLoaded)
        {
            DiscoverLoading.Visibility = Visibility.Visible; // shown again once the library has loaded
            DiscoverLoadingRing.IsActive = true;
            return;
        }
        StopDiscoverHero();
        _discoverSet = set;
        DiscoverShelves.Children.Clear();
        _discoverFaces.Clear();
        var min = ViewModel.DiscoverMinRating;
        DiscoverSummary.Text = set.HighlightCount == 0 ? ""
            : DiscoverSummaryText(set.HighlightCount, set.Level);
        if (set.HighlightCount == 0)
        {
            DiscoverShelves.Children.Add(EmptyDiscoverCard(min));
            return;
        }

        if (set.OnThisDay.Count > 0)
            DiscoverShelves.Children.Add(HeroOnThisDay(set.OnThisDay));
        if (set.Trips.Count > 0)
        {
            DiscoverShelves.Children.Add(Shelf(Tr("Your trips"), set.Trips.Select(TripCard),
                                               () => PlayShelf(set.Trips.SelectMany(t => t.Photos), title: Tr("Your trips"))));
        }
        else
            DiscoverShelves.Children.Add(ShelfHint(Tr("Your trips"), set.Homes.Count == 0
                ? Tr("Trips are found from where the photos were taken. Give your photos a place on the map, and your trips show here.")
                : min == Highlights.Automatic ? Tr("No trips yet.") : Tr("No trips with {0} stars or more yet.", min)));
        var people = PeopleShelf(set);
        if (people is not null)
            DiscoverShelves.Children.Add(people);
        if (set.BestOfYear.Count > 0)
            DiscoverShelves.Children.Add(BestOfYearShelf(set.BestOfYear));
        if (set.Countries.Count > 0)
            DiscoverShelves.Children.Add(DestinationsShelf(set));
        ResumeDiscoverHero();
    }

    /// <summary>The endless show: all highlights again and again, as small stories (a person, a trip, a place) that the special moves lead into.</summary>
    private async void DiscoverEndless_Click(object sender, RoutedEventArgs e)
    {
        DiscoverEndlessButton.IsEnabled = false; // the order takes a moment to plan
        try
        {
            await PlayEndlessAsync();
        }
        catch (Exception ex)
        {
            App.Trace($"endless slideshow: {ex.Message}");
            ViewModel.Warn(ex.Message);
            ResumeDiscoverHero();
        }
        finally
        {
            DiscoverEndlessButton.IsEnabled = true;
        }
    }

    /// <summary>How long the endless show waits for the people graph; after that it goes by who is on a photo together.</summary>
    private static readonly TimeSpan EndlessGraphWait = TimeSpan.FromSeconds(3);

    private async Task PlayEndlessAsync()
    {
        var set = _discoverSet;
        StopDiscoverHero();
        var photos = set.EndlessPhotos();
        if (photos.Count == 0)
        {
            ResumeDiscoverHero();
            return;
        }
        var highlights = ViewModel.SlidesOf(photos);
        var trips = set.Trips.Select(t => (t.Name, (IReadOnlyList<string>)t.Photos.Select(p => p.Path).ToList())).ToList();
        var options = ViewModel.SlideshowMoves;
        var privateMode = ViewModel.IsPrivateMode;
        var links = await EndlessLinksAsync(highlights);
        var slides = await Task.Run(() => StoryShow.Order(highlights, trips, links, options, Random.Shared));
        if (_workspace != Workspace.Discover || ViewModel.IsPrivateMode != privateMode)
            return; // another page was opened or the private photos were locked meanwhile
        StartSlideshow(slides, chronological: false, fitToMusic: false); // endless: a fixed time per photo
    }

    private async Task<PersonLinks> EndlessLinksAsync(IReadOnlyList<Slide> highlights)
    {
        try
        {
            return new PersonLinks(await ViewModel.PeopleGraphAsync().WaitAsync(EndlessGraphWait));
        }
        catch (Exception ex)
        {
            App.Trace($"endless slideshow people links: {ex.Message}");
            return PersonLinks.Of(highlights);
        }
    }

    private static string DiscoverSummaryText(int count, StarLevel level) => level switch
    {
        { Unrated: true, MinRating: <= 1 } => Tr("{0:N0} highlights from all your photos", count),
        { Unrated: true } => Tr("{0:N0} highlights with {1} stars or more, and unrated ones", count, level.MinRating),
        { MinRating: 5 } => Tr("{0:N0} highlights with 5 stars", count),
        _ => Tr("{0:N0} highlights with {1} stars or more", count, level.MinRating),
    };

    private UIElement EmptyDiscoverCard(int min) => new Border
    {
        Padding = new Thickness(24),
        CornerRadius = new CornerRadius(8),
        Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush"),
        BorderThickness = new Thickness(1),
        Child = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = Tr("Nothing to discover yet"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                new TextBlock
                {
                    Text = min == Highlights.Automatic
                        ? Tr("Add photos with a date and name some people, and Discover fills itself.")
                        : Tr("Rate some photos with {0} stars or more and name some people, and Discover fills itself. The fewest stars a highlight needs is set in Settings › {1}.", min, Tr(SettingsCatalog.PageNameOf(SettingId.HighlightStars))),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                },
            },
        },
    };

    // ---- Hero: On this day ----

    private Image? _heroBack, _heroFront;
    private TextBlock? _heroCaption;
    private IReadOnlyList<IndexedPhoto> _heroPhotos = [];
    private int _heroIndex;

    private UIElement HeroOnThisDay(IReadOnlyList<OnThisDayGroup> groups)
    {
        _heroPhotos = Highlights.HeroPhotos(groups);
        _heroIndex = 0;
        _heroBack = new Image { Stretch = Stretch.UniformToFill, Opacity = 0 };
        _heroFront = new Image { Stretch = Stretch.UniformToFill };
        if (s_animations)
        {
            _heroBack.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(800) };
            _heroFront.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(800) };
        }
        _heroCaption = new TextBlock { Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), TextTrimming = TextTrimming.CharacterEllipsis };
        _heroFront.Tag = _heroPhotos[0];
        _ = LoadInto(_heroFront, _heroPhotos[0].Path, 1024);
        _heroCaption.Text = HeroCaption(_heroPhotos[0]);

        var all = groups.SelectMany(g => g.Photos).ToList();
        var play = PlayButton(Tr("Play"), () => PlayShelf(all, title: Tr("On this day")));
        play.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        var text = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock
                {
                    Text = Tr("On this day, {0}", DateTime.Today.ToString("M", CultureInfo.CurrentCulture)),
                    Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                },
                _heroCaption,
            },
        };
        var bar = new Grid
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(20, 32, 20, 16),
            ColumnSpacing = 12,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(170, 0, 0, 0), Offset = 1 },
                },
            },
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
        };
        bar.Children.Add(text);
        Grid.SetColumn(play, 1);
        play.VerticalAlignment = VerticalAlignment.Bottom;
        bar.Children.Add(play);
        Canvas.SetZIndex(bar, 2); // above the two pictures taking turns
        var hero = new Grid
        {
            Height = HeroHeight,
            CornerRadius = new CornerRadius(8),
            Background = ThemeBrush("CardBackgroundFillColorSecondaryBrush"),
            Children = { _heroBack, _heroFront, bar },
        };
        hero.SizeChanged += (_, e) =>
        {
            _heroWidth = e.NewSize.Width;
            hero.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
            FrameHeroImage(_heroBack);
            FrameHeroImage(_heroFront);
        };
        var button = new Button
        {
            Content = hero,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, Tr("On this day"));
        ToolTipService.SetToolTip(button, Tr("Click to play the photos of this day in earlier years"));
        button.Click += (_, _) => PlayShelf(all, all.IndexOf(_heroPhotos[_heroIndex]), title: Tr("On this day"));
        button.ContextFlyout = PhotoMenu(() => _heroPhotos[_heroIndex]);
        return button;
    }

    private double _heroWidth;

    /// <summary>
    /// Fills the banner's width and shows the band of a tall photo with the most faces; photos without faces, or
    /// whose size is unknown, keep the plain fill that cuts evenly (DS-1).
    /// </summary>
    private void FrameHeroImage(Image? image)
    {
        if (image is null)
            return;
        var plain = true;
        if (image.Tag is IndexedPhoto photo && _heroWidth > 0 && photo.People.Count > 0 && FaceFocus.UprightAspect(photo) is { } aspect
            && aspect < _heroWidth / HeroHeight)
        {
            var height = _heroWidth / aspect; // the photo's height with its width filling the banner
            var alignment = FaceFocus.Alignment(photo, _heroWidth / HeroHeight);
            image.Stretch = Stretch.Fill;
            image.Width = _heroWidth;
            image.Height = height;
            image.VerticalAlignment = VerticalAlignment.Top;
            image.Margin = new Thickness(0, -(height - HeroHeight) * alignment, 0, 0);
            plain = false;
        }
        if (plain)
        {
            image.Stretch = Stretch.UniformToFill;
            image.Width = double.NaN;
            image.Height = double.NaN;
            image.VerticalAlignment = VerticalAlignment.Stretch;
            image.Margin = new Thickness(0);
        }
    }

    private static string HeroCaption(IndexedPhoto photo)
    {
        var taken = photo.DateTaken!.Value.Local;
        var years = DateTime.Today.Year - taken.Year;
        var ago = years <= 1 ? Tr("1 year ago") : Tr("{0} years ago", years);
        var place = photo.Place?.City ?? photo.Place?.Country;
        var when = taken.Year.ToString(CultureInfo.CurrentCulture);
        return place is null ? $"{when} · {ago}" : $"{place}, {when} · {ago}";
    }

    /// <summary>The hero cross-fades through its few photos while the page is shown.</summary>
    private void ResumeDiscoverHero()
    {
        if (_workspace != Workspace.Discover || _heroPhotos.Count < 2 || _heroFront is null || IsSlideshowOn)
            return;
        if (_heroTimer is null)
        {
            _heroTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            _heroTimer.Tick += (_, _) => NextHeroPhoto();
        }
        _heroTimer.Start();
    }

    private void StopDiscoverHero() => _heroTimer?.Stop();

    private async void NextHeroPhoto()
    {
        if (_heroBack is null || _heroFront is null || _heroCaption is null || _heroPhotos.Count < 2)
            return;
        var next = (_heroIndex + 1) % _heroPhotos.Count;
        var back = _heroBack;
        back.Tag = _heroPhotos[next];
        FrameHeroImage(back);
        if (!await LoadInto(back, _heroPhotos[next].Path, 1024))
            return;
        if (back != _heroBack)
            return; // the page was built again meanwhile
        (_heroBack, _heroFront) = (_heroFront, back);
        _heroFront.Opacity = 1;
        _heroBack.Opacity = 0;
        Canvas.SetZIndex(_heroFront, 1);
        Canvas.SetZIndex(_heroBack, 0);
        _heroIndex = next;
        _heroCaption.Text = HeroCaption(_heroPhotos[next]);
    }

    // ---- Shelves ----

    /// <summary>A shelf: its title, extra choices and Play in a row, the cards in one row below that shows as many as fit.</summary>
    private StackPanel Shelf(string title, IEnumerable<UIElement> cards, Action play, params UIElement[] extras)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        header.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            FontSize = 18,
            VerticalAlignment = VerticalAlignment.Center,
        });
        foreach (var extra in extras)
            header.Children.Add(extra);
        header.Children.Add(PlayButton(Tr("Play"), play));
        // One row that shows as many cards as fit the window's width: no sideways scrolling.
        var row = new OneRowPanel { Spacing = 12, Margin = new Thickness(0, 4, 0, 12) };
        foreach (var card in cards)
            row.Children.Add(card);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, title);
        return new StackPanel { Spacing = 8, Children = { header, row } };
    }

    private UIElement ShelfHint(string title, string hint) => new StackPanel
    {
        Spacing = 6,
        Children =
        {
            new TextBlock { Text = title, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], FontSize = 18 },
            new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("TextFillColorSecondaryBrush") },
        },
    };

    private static Button PlayButton(string text, Action play)
    {
        var button = new Button
        {
            VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { new FontIcon { Glyph = "", FontSize = 12 }, new TextBlock { Text = text } },
            },
        };
        ToolTipService.SetToolTip(button, Tr("Play as a slideshow"));
        button.Click += (_, _) => play();
        return button;
    }

    private void PlayShelf(IEnumerable<IndexedPhoto> photos, int startAt = 0, bool chronological = false, string? title = null, string? cover = null)
    {
        StopDiscoverHero();
        var all = ViewModel.SlidesOf(photos);
        if (all.Count == 0)
        {
            ResumeDiscoverHero();
            return;
        }
        // A long list (a trip with thousands of highlights) plays as a random but time-ordered pick of a few.
        var (slides, start) = SlideSampler.Sample(all, ViewModel.DiscoverPlayCount, startAt);
        // The opening title card like an album's (Lasse 2026-12-17): the shelf's or the trip's name, else the photos' tags.
        StartSlideshow(slides, Math.Clamp(start, 0, slides.Count - 1), titleName: title, titleCover: cover, titleCard: true, chronological: chronological);
    }

    /// <summary>A card with a picture, a title and a line under it; a click plays, right-click shows the menu.</summary>
    private Button Card(string? picturePath, string title, string subtitle, Action click, MenuFlyout? menu,
                        double width = CardWidth, double height = CardHeight)
    {
        var image = new Image { Stretch = Stretch.UniformToFill };
        if (picturePath is not null)
            _ = LoadInto(image, picturePath, PhotoItemViewModel.ThumbnailSize);
        var picture = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(8),
            Background = ThemeBrush("CardBackgroundFillColorSecondaryBrush"),
            Child = image,
        };
        var card = new StackPanel { Spacing = 4, Width = width, Children = { picture } };
        if (title.Length > 0)
        {
            card.Children.Add(new TextBlock
            {
                Text = title,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        if (subtitle.Length > 0)
        {
            card.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
            });
        }
        return CardButton(card, title.Length > 0 ? title : subtitle, click, menu);
    }

    private Button CardButton(UIElement content, string name, Action click, MenuFlyout? menu)
    {
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(4),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Top,
        };
        if (name.Length > 0)
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, Tr("{0}. Click to play as a slideshow.", name));
        }
        button.PointerEntered += Tile_PointerEntered;
        button.PointerExited += Tile_PointerExited;
        button.Click += (_, _) => click();
        button.ContextFlyout = menu;
        return button;
    }

    private static async Task<bool> LoadInto(Image image, string path, uint size)
    {
        try
        {
            if (await ImageLoader.LoadAnyThumbnailAsync(path, size) is { } source)
            {
                image.Source = source;
                return true;
            }
        }
        catch (Exception ex)
        {
            App.Trace($"discover picture: {ex.Message}");
        }
        return false;
    }

    private MenuFlyoutItem DiscoverMenuItem(string text, string glyph, Action click)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>Right-click on a photo: show it in its folder in the Library.</summary>
    private MenuFlyout PhotoMenu(Func<IndexedPhoto> photo) => new()
    {
        Items =
        {
            DiscoverMenuItem(Tr("Show in its folder"), "", () =>
            {
                var p = photo();
                Reveal(p.Folder, (string[])[p.Path]);
            }),
        },
    };

    // Trips
    private Button TripCard(Trip trip)
    {
        var name = trip.Name ?? Tr("Trip");
        var subtitle = $"{DateSpan(trip.From, trip.To)} · {Days(trip.Days)} · {Photos(trip.Photos.Count)}";
        var menu = new MenuFlyout();
        if (trip.AlbumFolder is { } album)
            menu.Items.Add(DiscoverMenuItem(Tr("Open the album"), "", () => Reveal(album, (string[])[trip.Cover.Path])));
        else
            menu.Items.Add(DiscoverMenuItem(Tr("Show in its folder"), "", () => Reveal(trip.Cover.Folder, (string[])[trip.Cover.Path])));
        return Card(trip.Cover.Path, name, subtitle, () => PlayShelf(trip.Photos, chronological: true, title: name, cover: trip.Cover.Path), menu);
    }

    private static string DateSpan(DateTime from, DateTime to)
    {
        var culture = CultureInfo.CurrentCulture;
        return from.Year == to.Year && from.Month == to.Month
            ? from.ToString("Y", culture)
            : $"{from.ToString("Y", culture)} – {to.ToString("Y", culture)}";
    }

    private static string Days(int days) => days == 1 ? Tr("1 day") : Tr("{0} days", days);

    private static string Photos(int count) => count == 1 ? Tr("1 photo") : Tr("{0:N0} photos", count);

    private static string Trips(int count) => count == 1 ? Tr("1 trip") : Tr("{0} trips", count);

    // Favourite people
    private StackPanel? PeopleShelf(HighlightSet set)
    {
        // With only one or two people lately the shelf starts on All time, but the last 12 months can still be picked.
        var recent = set.PeopleLastYear.Count > 0;
        bool AllTime() => !recent || (_discoverAllTimePeople ?? set.PeopleLastYear.Count < 3);
        var allTime = AllTime();
        if ((allTime ? set.People : set.PeopleLastYear).Count == 0)
            return null;
        var period = new ComboBox { VerticalAlignment = VerticalAlignment.Center, MinWidth = 150 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(period, Tr("Favourite people of"));
        period.Items.Add(Tr("Last 12 months"));
        period.Items.Add(Tr("All time"));
        period.SelectedIndex = allTime ? 1 : 0;
        period.IsEnabled = recent;
        var shelf = Shelf(Tr("Favourite people"), [], () => PlayShelf(Shown().SelectMany(p => p.Photos).Distinct(), title: Tr("Favourite people")), period);
        var cards = (Panel)shelf.Children[1];
        IReadOnlyList<FavouritePerson> Shown() => AllTime() ? set.People : set.PeopleLastYear;
        void Fill()
        {
            cards.Children.Clear();
            foreach (var person in Shown())
                cards.Children.Add(FavouritePersonCard(person));
        }
        period.SelectionChanged += (_, _) =>
        {
            _discoverAllTimePeople = period.SelectedIndex == 1;
            Fill();
        };
        Fill();
        return shelf;
    }

    private Button FavouritePersonCard(FavouritePerson person)
    {
        var face = new Ellipse { Width = PersonFace, Height = PersonFace, Fill = ThemeBrush("CardBackgroundFillColorSecondaryBrush") };
        TintFace(face, person.Name);
        _discoverFaces.Add((face, person.Name));
        _ = FillFaceAsync(face, person.Name);
        var card = new StackPanel { Spacing = 6, Width = PersonFace + 24, Padding = new Thickness(0, 4, 0, 4) };
        card.Children.Add(face);
        card.Children.Add(new TextBlock
        {
            Text = person.Name,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });
        card.Children.Add(new TextBlock
        {
            Text = Photos(person.Photos.Count),
            HorizontalAlignment = HorizontalAlignment.Center,
            FontSize = 12,
            Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
        });
        var menu = new MenuFlyout
        {
            Items = { DiscoverMenuItem(Tr("Show all photos with them"), "", () => ShowPersonInLibrary(person.Name)) },
        };
        return CardButton(card, person.Name, () => PlayShelf(person.Photos, title: person.Name), menu);
    }

    // The rings around the people's faces, kept so a palette change can colour them again where they are.
    private readonly List<(Ellipse Face, string Name)> _discoverFaces = [];

    private static void TintFace(Ellipse face, string name)
    {
        var accent = CurrentShades?.AccentFor(name);
        face.Stroke = accent is { } colour ? new SolidColorBrush(ToColor(colour)) : null;
        face.StrokeThickness = accent is null ? 0 : 3;
    }

    private void TintDiscoverFaces()
    {
        foreach (var (face, name) in _discoverFaces)
            TintFace(face, name);
    }

    private async Task FillFaceAsync(Ellipse face, string name)
    {
        if (!_latestFaces.TryGetValue(name, out var thumbnail))
            _latestFaces[name] = thumbnail = await ViewModel.GetLatestFaceAsync(name);
        if (thumbnail is not null)
            LoadFaceFill(face, thumbnail);
    }

    /// <summary>All of the person's photos in the Library, like a click on their card on the People page.</summary>
    private void ShowPersonInLibrary(string name)
    {
        if (ViewModel.People.FirstOrDefault(p => string.Equals(p.Tag, name, StringComparison.CurrentCultureIgnoreCase)) is not { } person)
            return;
        FolderTree.SelectedItem = null;
        ClearAllFilters();
        ViewModel.IsAlbumView = false;
        ViewModel.SelectedFolder = null;
        ViewModel.ShowOnlyPerson(person);
        ShowWorkspace(Workspace.Library);
    }

    // Best of year
    private StackPanel BestOfYearShelf(IReadOnlyList<YearBest> years)
    {
        if (years.All(y => y.Year != _discoverYear))
            _discoverYear = years[0].Year;
        var picker = new ComboBox { VerticalAlignment = VerticalAlignment.Center, MinWidth = 100 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(picker, Tr("Year"));
        foreach (var y in years)
            picker.Items.Add(y.Year.ToString(CultureInfo.CurrentCulture));
        picker.SelectedIndex = years.ToList().FindIndex(y => y.Year == _discoverYear);
        YearBest Shown() => years.First(y => y.Year == _discoverYear);
        var shelf = Shelf(Tr("Best of the year"), [], () => PlayShelf(Shown().Photos, title: $"{Tr("Best of the year")} {_discoverYear}"), picker);
        var cards = (Panel)shelf.Children[1];
        void Fill()
        {
            cards.Children.Clear();
            var photos = Shown().Photos;
            for (var i = 0; i < photos.Count; i++)
            {
                var at = i;
                var photo = photos[i];
                cards.Children.Add(Card(photo.Path, "", photo.DateTaken!.Value.Local.ToString("M", CultureInfo.CurrentCulture),
                                        () => PlayShelf(photos, at), PhotoMenu(() => photo), TileWidth, TileHeight));
            }
        }
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex >= 0)
            {
                _discoverYear = years[picker.SelectedIndex].Year;
                Fill();
            }
        };
        Fill();
        return shelf;
    }

    // Top destinations
    private StackPanel DestinationsShelf(HighlightSet set)
    {
        var kind = new ComboBox { VerticalAlignment = VerticalAlignment.Center, MinWidth = 130 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(kind, Tr("Destinations by"));
        kind.Items.Add(Tr("Countries"));
        kind.Items.Add(Tr("Cities"));
        kind.SelectedIndex = _discoverCities && set.Cities.Count > 0 ? 1 : 0;
        IReadOnlyList<Destination> Shown() => (kind.SelectedIndex == 1 ? set.Cities : set.Countries).Where(d => d.Photos.Count > 0).Take(24).ToList();
        var shelf = Shelf(Tr("Top destinations"), [], () => PlayShelf(Shown().SelectMany(d => d.Photos.Take(10)).Distinct(), title: Tr("Top destinations")), kind);
        var cards = (Panel)shelf.Children[1];
        void Fill()
        {
            cards.Children.Clear();
            foreach (var place in Shown())
            {
                var cover = place.Photos.FirstOrDefault(p => !p.IsVideo) ?? place.Photos[0];
                var subtitle = place.City is null ? $"{Trips(place.Trips)} · {Days(place.Days)}"
                                                  : $"{place.Country} · {Trips(place.Trips)} · {Days(place.Days)}";
                cards.Children.Add(Card(cover.Path, place.Name, subtitle,
                                        () => PlayShelf(place.Photos.OrderBy(p => p.DateTaken!.Value.Local), title: place.Name), PhotoMenu(() => cover)));
            }
        }
        kind.SelectionChanged += (_, _) =>
        {
            _discoverCities = kind.SelectedIndex == 1;
            Fill();
        };
        Fill();
        return shelf;
    }
}
