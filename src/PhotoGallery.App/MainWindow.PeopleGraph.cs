using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using PhotoGallery.App.Controls;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Discover;
using Windows.Foundation;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

/// <summary>
/// The people graph (DS-3): who appears together, as the People page's third view (next to "Most photos first" and
/// "By name") and as a shelf on Discover. Faces are dots, lines join people named in one photo or near each other
/// in time in the same album; the more often, the thicker the line and the closer they sit. Click a face for their
/// photos, a line to play or show the photos of both. Worked out and laid out in the background (Core's
/// <see cref="PeopleGraph"/> and <see cref="ForceLayout"/>), drawn natively by <see cref="PeopleGraphView"/>.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly int[] s_graphMinChoices = [1, 2, 3, 5, 10];
    private const int DiscoverGraphPeople = 40, DiscoverGraphHeight = 420;

    private PeopleGraphView? _peopleGraphView;
    private ComboBox? _graphMinCombo;
    private ToggleButton? _graphEveryone;
    private Button? _graphHiddenButton;
    private TextBlock? _graphSummary, _graphHint;
    private StackPanel? _graphBusy;
    private int _peopleGraphVersion;
    private (PeopleGraphData Graph, int Min, bool Everyone, bool Strongest)? _graphShownFor;

    private bool IsPeopleGraphShown => ViewModel.PeopleSortIndex == 2 && PeopleGraphHost.Visibility == Visibility.Visible;

    // ---- The People page's graph view ----

    private void BuildPeopleGraphPanel()
    {
        if (_peopleGraphView is not null)
            return;
        _peopleGraphView = NewGraphView();

        _graphMinCombo = new ComboBox { MinWidth = 200, VerticalAlignment = VerticalAlignment.Center };
        _graphMinCombo.Items.Add(Tr("Strongest links"));
        foreach (var min in s_graphMinChoices)
            _graphMinCombo.Items.Add(min == 1 ? Tr("All links") : Tr("{0} or more shared photos", min));
        _graphMinCombo.SelectedIndex = ViewModel.PeopleGraphStrongest ? 0 : 1 + Math.Max(0, Array.IndexOf(s_graphMinChoices, ViewModel.PeopleGraphMinShared));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_graphMinCombo, Tr("Links shown"));
        ToolTipService.SetToolTip(_graphMinCombo, Tr("Show only each person’s strongest links, every link, or only the links of people who share at least this many photos"));
        _graphMinCombo.SelectionChanged += (_, _) =>
        {
            if (_graphMinCombo.SelectedIndex < 0)
                return;
            var strongest = _graphMinCombo.SelectedIndex == 0;
            ViewModel.PeopleGraphStrongest = strongest;
            if (!strongest)
                ViewModel.PeopleGraphMinShared = s_graphMinChoices[_graphMinCombo.SelectedIndex - 1];
            _ = ShowPeopleGraphAsync();
        };

        _graphEveryone = new ToggleButton
        {
            Content = Tr("Everyone"),
            IsChecked = ViewModel.PeopleGraphEveryone,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        ToolTipService.SetToolTip(_graphEveryone, Tr("Show everyone, not only the {0} people on the most photos", PeopleGraph.DefaultPeopleShown));
        _graphEveryone.Click += (_, _) =>
        {
            ViewModel.PeopleGraphEveryone = _graphEveryone.IsChecked == true;
            _ = ShowPeopleGraphAsync();
        };

        Button IconButton(string glyph, string tip, Action click)
        {
            var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 6, 8, 6) };
            ToolTipService.SetToolTip(button, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
            button.Click += (_, _) => click();
            return button;
        }

        _graphHiddenButton = new Button { VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        _graphHiddenButton.Click += (_, _) => ShowHiddenPeopleFlyout(_graphHiddenButton);

        _graphSummary = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = ThemeBrush("TextFillColorSecondaryBrush") };

        var tools = new WrapPanel
        {
            Children =
            {
                Spaced(_graphMinCombo),
                Spaced(_graphEveryone),
                Spaced(IconButton("", Tr("Zoom out"), () => _peopleGraphView.ZoomBy(1 / 1.25))),
                Spaced(IconButton("", Tr("Zoom in"), () => _peopleGraphView.ZoomBy(1.25))),
                Spaced(IconButton("", Tr("Fit to the window"), () => _peopleGraphView.Fit())),
                Spaced(_graphHiddenButton),
                Spaced(_graphSummary),
            },
        };

        _graphHint = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
            Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 520,
            Visibility = Visibility.Collapsed,
            Text = Tr("Nobody appears together yet. Name the people in your group photos, and the graph shows who appears together."),
        };
        _graphBusy = new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Children =
            {
                new ProgressRing { IsActive = true, Width = 32, Height = 32 },
                new TextBlock { Text = Tr("Working out who appears together…"), Foreground = ThemeBrush("TextFillColorSecondaryBrush") },
            },
        };
        var card = new Grid
        {
            Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Children = { _peopleGraphView, _graphHint, _graphBusy },
        };
        Grid.SetRow(card, 1);
        PeopleGraphHost.RowSpacing = 8;
        PeopleGraphHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        PeopleGraphHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        PeopleGraphHost.Children.Add(tools);
        PeopleGraphHost.Children.Add(card);

        static FrameworkElement Spaced(FrameworkElement element)
        {
            element.Margin = new Thickness(0, 0, 8, 4);
            return element;
        }
    }

    private bool _graphRunning, _graphAgain;

    /// <summary>
    /// Shows (or brings up to date) the graph on the People page. Asks while one is being worked out (e.g. many
    /// changes while people are named in the background) make one more round afterwards, not one each.
    /// </summary>
    private async Task ShowPeopleGraphAsync()
    {
        if (_graphRunning)
        {
            _graphAgain = true;
            return;
        }
        _graphRunning = true;
        try
        {
            do
            {
                _graphAgain = false;
                await ShowPeopleGraphOnceAsync();
            }
            while (_graphAgain && IsPeopleGraphShown);
        }
        finally
        {
            _graphRunning = false;
        }
    }

    private async Task ShowPeopleGraphOnceAsync()
    {
        BuildPeopleGraphPanel();
        var view = _peopleGraphView!;
        var version = ++_peopleGraphVersion;
        // The graph already shown stays while a newer one is worked out; the first time, a busy sign says so.
        _graphBusy!.Visibility = view.Graph.People.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PeopleGraphData graph;
        try
        {
            graph = await ViewModel.PeopleGraphAsync();
        }
        catch (Exception ex)
        {
            App.Trace($"people graph: {ex}");
            graph = PeopleGraphData.Empty;
        }
        if (version != _peopleGraphVersion)
            return; // a newer one took over

        var min = ViewModel.PeopleGraphMinShared;
        var everyone = ViewModel.PeopleGraphEveryone;
        var strongest = ViewModel.PeopleGraphStrongest;
        var linked = graph.LinkedCount(min);
        _graphEveryone!.Visibility = linked > PeopleGraph.DefaultPeopleShown ? Visibility.Visible : Visibility.Collapsed;
        ShowHiddenPeopleButton();
        if (_graphShownFor is { } was && ReferenceEquals(was.Graph, graph) && was.Min == min && was.Everyone == everyone && was.Strongest == strongest)
        {
            _graphBusy.Visibility = Visibility.Collapsed;
            return; // nothing changed: the layout stays as it is, dragged faces included
        }

        var shown = graph.Limit(everyone ? int.MaxValue : PeopleGraph.DefaultPeopleShown, min, maxUnlinked: everyone ? int.MaxValue : 60);
        ViewModel.KeepGraphPositions(view.Positions());
        var layout = await ViewModel.LayOutAsync(shown, view.ActualHeight > 0 ? view.ActualWidth / view.ActualHeight : 1.6);
        if (version != _peopleGraphVersion)
            return;
        _graphBusy.Visibility = Visibility.Collapsed;
        _graphShownFor = (graph, min, everyone, strongest);
        view.Show(strongest ? shown.Strongest() : shown, layout);
        view.Highlight(_peopleQuery);
        ViewModel.KeepGraphPositions(view.Positions());
        _graphHint!.Visibility = shown.People.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _graphHint.Text = graph.Ties.Count == 0
            ? Tr("Nobody appears together yet. Name the people in your group photos, and the graph shows who appears together.")
            : Tr("No links with {0} or more shared photos. Choose fewer above.", min);
        _graphSummary!.Text = shown.People.Count == 0 ? ""
            : Tr("{0} people, {1} links", shown.People.Count.ToString("N0"), view.DrawnLinks.ToString("N0"));
    }

    /// <summary>Enter in the search box on the graph: the first person found moves to the middle.</summary>
    private void FocusFirstInGraph(string query)
    {
        query = query.Trim();
        if (_peopleGraphView is null || query.Length == 0)
            return;
        var first = _peopleGraphView.Graph.People.FirstOrDefault(p => NameSearch.Matches(p.Name, query));
        if (first is not null)
            _peopleGraphView.FocusPerson(first.Name);
    }

    // ---- What both graphs share ----

    private PeopleGraphView NewGraphView()
    {
        var view = new PeopleGraphView { FillFace = FillFaceAsync, PersonMenu = GraphPersonMenu };
        view.PersonClicked += ShowPersonInLibrary;
        view.TieClicked += (tie, at) => ShowTieFlyout(view, tie, at);
        view.LayoutMoved += () => ViewModel.KeepGraphPositions(view.Positions());
        return view;
    }

    private MenuFlyout GraphPersonMenu(string name) => new()
    {
        Items =
        {
            DiscoverMenuItem(Tr("Show all photos with them"), "", () => ShowPersonInLibrary(name)),
            DiscoverMenuItem(Tr("Hide from Discover and the graph"), "", () => HidePerson(name)),
        },
    };

    // Clicking a line: what joins the two, and their photos to play or to show in the Library.
    private void ShowTieFlyout(FrameworkElement view, PeopleTie tie, Point at)
    {
        var panel = new StackPanel { Spacing = 10, MaxWidth = 360 };
        panel.Children.Add(new TextBlock { Text = PeopleGraphView.TieText(tie), TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Flyout? flyout = null;
        var play = PlayButton(Tr("Play"), () =>
        {
            flyout?.Hide();
            PlayShelf(tie.PhotosInTimeOrder);
        });
        play.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        buttons.Children.Add(play);
        if (tie.Together > 0)
        {
            var show = new Button { Content = Tr("Show the photos of both") };
            ToolTipService.SetToolTip(show, Tr("Show the photos with both of them in the Library"));
            show.Click += (_, _) =>
            {
                flyout?.Hide();
                ShowPeopleInLibrary(tie.A, tie.B);
            };
            buttons.Children.Add(show);
        }
        panel.Children.Add(buttons);
        flyout = new Flyout { Content = panel };
        flyout.ShowAt(view, new FlyoutShowOptions { Position = at });
    }

    /// <summary>The photos with both people in the Library, like a click on a person card, with two people.</summary>
    private void ShowPeopleInLibrary(string first, string second)
    {
        FolderTree.SelectedItem = null;
        ClearAllFilters();
        ViewModel.IsAlbumView = false;
        ViewModel.SelectedFolder = null;
        ViewModel.ShowOnlyPeople(first, second);
        ShowWorkspace(Workspace.Library);
    }

    // ---- Hidden people ----

    private void HidePerson(string name)
    {
        ViewModel.SetPersonHidden(name, true);
        ViewModel.Inform(Tr("{0} is hidden from Discover and the graph. Their photos are not changed.", name), () =>
        {
            ViewModel.SetPersonHidden(name, false);
            RefreshAfterHiding();
            return Task.CompletedTask;
        });
        RefreshAfterHiding();
    }

    private void RefreshAfterHiding()
    {
        if (_workspace == Workspace.People && IsPeopleGraphShown)
            _ = ShowPeopleGraphAsync();
        else if (_workspace == Workspace.Discover)
            _ = ShowDiscoverPageAsync();
        ShowHiddenPeopleButton();
    }

    private void ShowHiddenPeopleButton()
    {
        if (_graphHiddenButton is null)
            return;
        var count = ViewModel.HiddenPeople.Count;
        _graphHiddenButton.Content = Tr("Hidden people ({0})…", count);
        _graphHiddenButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowHiddenPeopleFlyout(FrameworkElement at)
    {
        var flyout = new Flyout();
        var list = new StackPanel { Spacing = 6, MinWidth = 260 };
        list.Children.Add(new TextBlock
        {
            Text = Tr("Hidden from Discover and the graph. Their photos are not changed."),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 320,
            Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
        });
        foreach (var name in ViewModel.HiddenPeople)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var back = new Button { Content = Tr("Show again") };
            Grid.SetColumn(back, 1);
            back.Click += (_, _) =>
            {
                flyout.Hide();
                ViewModel.SetPersonHidden(name, false);
                RefreshAfterHiding();
            };
            row.Children.Add(back);
            list.Children.Add(row);
        }
        flyout.Content = new ScrollViewer { Content = list, MaxHeight = 420 };
        flyout.ShowAt(at);
    }

    // ---- The Discover shelf ----

    /// <summary>
    /// The "Who appears together" shelf on Discover: the graph of the people on the most photos, worked out after
    /// the other shelves are shown. The wheel scrolls the page (Ctrl + wheel zooms the graph).
    /// </summary>
    private async Task AddDiscoverGraphAsync(int discoverVersion, int afterIndex)
    {
        PeopleGraphData graph;
        try
        {
            graph = await ViewModel.PeopleGraphAsync();
        }
        catch (Exception ex)
        {
            App.Trace($"discover graph: {ex}");
            return;
        }
        var shown = graph.Limit(DiscoverGraphPeople, minShared: 2);
        if (shown.People.Count < 3)
            shown = graph.Limit(DiscoverGraphPeople);
        if (shown.People.Count < 2 || discoverVersion != _discoverVersion)
            return;
        var layout = await ViewModel.LayOutAsync(shown, 2.4);
        if (discoverVersion != _discoverVersion)
            return;

        var view = NewGraphView();
        view.WheelZooms = false;
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        header.Children.Add(new TextBlock
        {
            Text = Tr("Who appears together"),
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            FontSize = 18,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var open = new Button { Content = Tr("Open in People"), VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(open, Tr("Show everyone on the People page, with filters"));
        open.Click += (_, _) =>
        {
            ViewModel.PeopleSortIndex = 2;
            PeopleSortCombo.SelectedIndex = 2;
            ShowWorkspace(Workspace.People);
        };
        header.Children.Add(open);
        var card = new Grid
        {
            Height = DiscoverGraphHeight,
            Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Children = { view },
        };
        var shelf = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                header,
                card,
                new TextBlock
                {
                    Text = Tr("Click a face for their photos, a line for the photos of both. Ctrl + wheel zooms."),
                    FontSize = 12,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                },
            },
        };
        DiscoverShelves.Children.Insert(Math.Min(afterIndex, DiscoverShelves.Children.Count), shelf);
        view.Show(shown.Strongest(), layout);
    }
}
