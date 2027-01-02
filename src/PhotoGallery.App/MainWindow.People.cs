using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using PhotoGallery.App.Imaging;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Faces;
using PhotoGallery.Core.Library;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

/// <summary>The People menu, the faces in the info pane and the dialog for naming groups of faces.</summary>
public sealed partial class MainWindow
{
    private const double FaceSize = 48;
    private int _peopleVersion;
    // Faces where "No" was said to the suggestion (or "Someone else"): they get a box to type the name in,
    // with the next most likely people to pick, instead of one wrong suggestion after another (Lasse, 2026-11-21).
    private readonly HashSet<long> _typingFaces = [];
    private long? _focusNameBoxOf;
    // The name boxes of the faces now shown, so a rebuild of the rows can hand the focus (and what was typed)
    // on to the new box of the same face.
    private readonly Dictionary<long, AutoSuggestBox> _faceNameBoxes = [];

    private async void FindPeople_Click(object sender, RoutedEventArgs e)
    {
        if (!WaitsForBusyWork())
            await FindPeopleAsync(SelectedPhotos, again: true);
    }

    private async void FindPeopleInAll_Click(object sender, RoutedEventArgs e)
    {
        if (!WaitsForBusyWork())
            await FindPeopleAsync(ViewModel.Photos.ToList());
    }

    private void PeopleSortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PeopleSortCombo.SelectedIndex < 0 || PeopleSortCombo.SelectedIndex == ViewModel.PeopleSortIndex)
            return;
        ViewModel.PeopleSortIndex = PeopleSortCombo.SelectedIndex;
        _ = ShowPeoplePageAsync();
    }

    /// <param name="again">
    /// Looks at photos already looked at once more (the selected photos): faces hidden by mistake come back,
    /// and named faces keep their names, which are in the files.
    /// </param>
    private async Task FindPeopleAsync(IReadOnlyList<PhotoItemViewModel> photos, bool again = false)
    {
        if (photos.Count == 0)
        {
            ViewModel.Warn(Tr("Select the photos to find people in."));
            return;
        }
        if (!await EnsureFaceModelAsync())
            return;
        await ViewModel.FindFacesAsync(photos, again);
    }

    /// <summary>
    /// With the faces filter under Still to do on: says how many photos here haven't been looked at for faces
    /// yet, and offers to look at them now unless that already happens by itself in the background. With Find
    /// people automatically off, those photos are what the filter lists, and they leave it once looked at.
    /// </summary>
    private async Task OfferFindingFacesAsync()
    {
        var todo = await ViewModel.NotFaceScannedPhotosAsync();
        if (todo.Count == 0 || !ViewModel.UnnamedFacesOnly || !ViewModel.AiAllowed)
            return;
        if (ViewModel.FindPeopleAutomatically && MainViewModel.IsFaceModelInstalled)
            ViewModel.Inform(Tr("{0:N0} photo(s) here haven't been looked at for faces yet. They show up here once they have been.", todo.Count));
        else
            ViewModel.Offer(ViewModel.FindPeopleAutomatically
                                ? Tr("{0:N0} photo(s) here haven't been looked at for faces yet, so their faces don't show up here.", todo.Count)
                                : Tr("{0:N0} photo(s) here haven't been looked at for faces yet.", todo.Count),
                            (NoticeAction[])[new NoticeAction(Tr("Find people"), async () =>
                            {
                                if (WaitsForBusyWork())
                                    return;
                                await FindPeopleAsync(todo);
                                if (ViewModel.UnnamedFacesOnly)
                                    await ViewModel.SearchAsync();
                            })]);
    }

    /// <summary>Asks to download the face models when they aren't there yet; false when they still aren't.</summary>
    private async Task<bool> EnsureFaceModelAsync()
    {
        if (MainViewModel.IsFaceModelInstalled)
            return true;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Download the face models?"),
            Content = Tr("Finding and recognising people happens on this PC, so no photo is sent anywhere. ") +
                      Tr("It needs two small face models (YuNet and SFace from OpenCV) of about {0:N0} MB together, which are downloaded once from GitHub and kept in the app's data folder.", FaceModel.DownloadSize / 1_000_000),
            PrimaryButtonText = Tr("Download"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowThemedAsync() == ContentDialogResult.Primary && await ViewModel.DownloadFaceModelAsync();
    }

    // ---- Info pane ----

    /// <summary>Shows the faces of the selected photo with their names, suggestions or a box to name them.</summary>
    private async Task RefreshPeoplePanelAsync(IReadOnlyList<PhotoItemViewModel>? selected = null)
    {
        var version = ++_peopleVersion;
        var photos = selected ?? SelectedPhotos;
        if (photos.Count == 0)
        {
            PeopleSection.Visibility = Visibility.Collapsed;
            return;
        }
        if (photos.Count > 1)
        {
            // Everyone in any of the photos, with in how many, like the tags (X-1).
            var counts = photos.SelectMany(p => p.Photo.People.Select(person => person.Name).Distinct(StringComparer.CurrentCultureIgnoreCase))
                .GroupBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                .Select(g => (Name: g.Key, Count: g.Count()))
                .OrderByDescending(p => p.Count).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            foreach (var (name, _) in counts.Where(p => !_latestFaces.ContainsKey(p.Name)))
                _latestFaces[name] = await ViewModel.GetLatestFaceAsync(name);
            if (version != _peopleVersion)
                return;
            var focusWasHere = FocusIsIn(PeopleSection);
            PeopleList.Children.Clear();
            foreach (var (name, count) in counts)
            {
                PeopleList.Children.Add(Row(FacePicture(_latestFaces.GetValueOrDefault(name), FaceSize), Label($"{name} ({count})"),
                    IconButton("\uE711", Tr("Remove {0} from the selected photos", name), async () => await ViewModel.RemovePersonFromAsync(photos, name))));
            }
            PeopleList.Children.Add(AddPersonBox(photos));
            PeopleHint.Text = Tr("Adds the person to all {0} selected photos, without marking a face.", photos.Count);
            PeopleHint.Visibility = Visibility.Visible;
            PeopleSection.Visibility = Visibility.Visible;
            if (focusWasHere)
                FocusPhoto();
            return;
        }

        var item = photos[0];
        var orientation = item.Photo.Orientation;
        var allFaces = await ViewModel.GetFacesAsync(item.Path);
        var hidden = allFaces.Any(f => f.Ignored);
        var faces = allFaces
            .Where(f => !f.Ignored)
            .OrderBy(f => f.Box.ToUpright(orientation).X)
            .ToList();
        var looked = faces.Count > 0 || await ViewModel.IsFaceScannedAsync(item.Path);
        // People named in the file whose face was not found (e.g. tagged in Windows Live Photo Gallery). A name
        // already on one of the faces is not listed again: a second box of the same person (one program's tight box,
        // another's loose one) would show their face twice (Lasse, 2026-12-08).
        var withoutFace = item.Photo.People
            .Where(p => !faces.Any(f => f.Person is not null && FaceLinks.PersonFor(f.Box, (PersonTag[])[p]) is not null))
            .Where(p => !faces.Any(f => string.Equals(f.Person, p.Name, StringComparison.CurrentCultureIgnoreCase)))
            .GroupBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.First())
            .ToList();
        var pictures = new List<byte[]?>();
        foreach (var person in withoutFace)
            pictures.Add(await ViewModel.GetPersonPictureAsync(item, person));
        // Who is tagged on the photo without a marked face is most likely one of the unnamed faces.
        var tagged = withoutFace.Select(p => p.Name).ToList();
        var suggestions = new Dictionary<long, NameSuggestion?>();
        var likely = new Dictionary<long, IReadOnlyList<string>>();
        foreach (var face in faces.Where(f => f.Person is null))
        {
            suggestions[face.Id] = _typingFaces.Contains(face.Id) ? null : await ViewModel.SuggestAsync(face, tagged);
            likely[face.Id] = await ViewModel.LikelyNamesAsync(face, tagged);
        }
        if (version != _peopleVersion)
            return; // Another photo was selected meanwhile.

        // Rebuilding the rows takes away the box or button that had the focus, and WinUI then hands it to the
        // next control down: the Date taken box, where a rating key typed a digit into the date (Lasse, 2026-11-07).
        var hadFocus = FocusIsIn(PeopleSection);
        // Someone typing a name keeps their box: another change (a save finishing, a second refresh) must not
        // take the focus away from it.
        var typing = _faceNameBoxes.FirstOrDefault(pair => FocusIsIn(pair.Value));
        var focusFace = _focusNameBoxOf ?? (typing.Value is null ? null : (long?)typing.Key);
        var typed = typing.Value?.Text ?? "";
        PeopleList.Children.Clear();
        _faceNameBoxes.Clear();
        AutoSuggestBox? focusBox = null;
        foreach (var face in faces)
        {
            PeopleList.Children.Add(FaceRow(face, suggestions.GetValueOrDefault(face.Id), likely.GetValueOrDefault(face.Id) ?? [], out var box));
            if (box is null)
                continue;
            _faceNameBoxes[face.Id] = box;
            if (face.Id == focusFace)
            {
                focusBox = box;
                if (_focusNameBoxOf is null)
                    box.Text = typed;
            }
        }
        _focusNameBoxOf = null;
        // People named in the file whose face was not found (e.g. a face lying sideways) come straight after the
        // faces, so the hide link stays below every face and person (Lasse, 2026-12-09).
        for (var i = 0; i < withoutFace.Count; i++)
            PeopleList.Children.Add(PersonRow(item, withoutFace[i], pictures[i]));
        // Faces that are not people (shop window dummies, posters) are hidden together, with an undo.
        var unnamed = faces.Where(f => f.Person is null).ToList();
        if (unnamed.Count > 1)
        {
            var hideAll = new HyperlinkButton { Content = Tr("Hide the {0} unnamed faces", unnamed.Count), Padding = new Thickness(4, 2, 4, 2) };
            ToolTipService.SetToolTip(hideAll, Tr("None of them is someone to name: hide them all"));
            hideAll.Click += async (_, _) =>
            {
                FocusPhoto();
                await ViewModel.IgnoreFacesAsync(unnamed, withUndo: true);
            };
            PeopleList.Children.Add(hideAll);
        }

        // The search is offered right here when it can do something: the photo was not looked at yet, or
        // faces were hidden and looking again brings them back. Faces are not looked for in videos (Lasse, 2026-10-27).
        if (!item.IsVideo && (!looked || hidden))
        {
            var find = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { AppIcons.Element(AppIcons.FindPeople, 14), new TextBlock { Text = looked ? Tr("Look again") : Tr("Find people") } },
                },
            };
            ToolTipService.SetToolTip(find, looked ? Tr("Look for people in this photo again; hidden faces come back") : Tr("Find people in the selected photos"));
            find.Click += FindPeople_Click;
            find.Visibility = VisibleIf(ViewModel.AiAllowed);
            PeopleList.Children.Add(find);
        }
        PeopleList.Children.Add(AddPersonBox((PhotoItemViewModel[])[item]));

        PeopleHint.Text = item.IsVideo && faces.Count == 0 && withoutFace.Count == 0 ? Tr("Faces are only looked for in photos, not in videos.")
            : looked && faces.Count == 0 && withoutFace.Count == 0 ? Tr("No faces were found in this photo.") : "";
        PeopleHint.Visibility = PeopleHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PeopleSection.Visibility = Visibility.Visible;
        if (focusBox is not null)
        {
            // Straight on to the name after "No" or "Someone else…", so typing can start at once (Lasse,
            // 2026-12-11): the most likely other people are listed to pick.
            FocusNameBoxWhenShown(focusBox);
        }
        else if (hadFocus)
            FocusPhoto();
    }

    private UIElement FaceRow(FoundFace face, NameSuggestion? suggestion, IReadOnlyList<string> likely, out AutoSuggestBox? nameBox)
    {
        UIElement content;
        UIElement? action = null;
        nameBox = null;
        if (face.Person is { } name)
        {
            content = Label(name);
            action = IconButton("", Tr("Remove the name from this face"), async () => await ViewModel.UnnameFaceAsync(face));
        }
        else if (suggestion is not null)
        {
            var yes = IconButton("", Tr("Yes, this is {0}", suggestion.Name), async () => await ViewModel.NameFacesAsync((FoundFace[])[face], suggestion.Name));
            var no = IconButton("", Tr("No, this is not {0}", suggestion.Name), async () =>
            {
                _typingFaces.Add(face.Id);
                _focusNameBoxOf = face.Id;
                await ViewModel.RejectSuggestionAsync(face, suggestion.Name);
            });
            // A grid, not a horizontal StackPanel: a StackPanel offers its children endless width, so a long name
            // pushed Yes and No past the pane's edge and they were cut off (Lasse, 2026-12-08). Here the name takes
            // what is left and is shortened with …; the buttons always keep their full size.
            var question = Label(Tr("{0}?", suggestion.Name));
            var grid = new Grid { ColumnSpacing = 4, MinWidth = 0 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            question.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(yes, 1);
            Grid.SetColumn(no, 2);
            grid.Children.Add(question);
            grid.Children.Add(yes);
            grid.Children.Add(no);
            content = grid;
            action = FaceMenuButton(face);
        }
        else
        {
            nameBox = NameBox(async name =>
            {
                FocusPhoto();
                _typingFaces.Remove(face.Id);
                // Nobody is on a photo twice unless the user says so (a mirror shows the same person again).
                var onOther = (await ViewModel.GetFacesAsync(face.Path))
                    .Any(f => f.Id != face.Id && string.Equals(f.Person, name.Trim(), StringComparison.CurrentCultureIgnoreCase));
                var again = onOther && await AskSecondFaceAsync(name.Trim());
                if (onOther && !again)
                    return;
                await ViewModel.NameFacesAsync((FoundFace[])[face], name, again);
            }, likely);
            content = nameBox;
            action = HideFaceButton(face);
        }
        return Row(FacePicture(face.Thumbnail, FaceSize), content, action);
    }

    /// <summary>Asks whether a person already named on another face of this photo is on it a second time.</summary>
    private async Task<bool> AskSecondFaceAsync(string name)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = Tr("{0} is already on this photo", name),
            Content = new TextBlock
            {
                Text = Tr("{0} is named on another face of this photo. Is {0} on it twice, for example in a mirror?", name),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = Tr("Yes, twice"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowThemedAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Hides the face with one click; its menu hides the faces that look like it too.</summary>
    private SplitButton HideFaceButton(FoundFace face)
    {
        var button = new SplitButton { Content = new FontIcon { Glyph = "", FontSize = 12 }, Padding = new Thickness(8, 6, 8, 6) };
        var tip = Tr("Not someone to name: hide this face");
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        button.Click += async (_, _) =>
        {
            FocusPhoto();
            await ViewModel.IgnoreFacesAsync((FoundFace[])[face]);
        };
        var menu = new MenuFlyout();
        menu.Items.Add(FaceMenuItem(Tr("Hide this face and similar ones…"), async () => await HideSimilarFacesAsync(face)));
        button.Flyout = menu;
        return button;
    }

    /// <summary>More for a face with a suggestion: type someone else, or hide it (and the faces like it).</summary>
    private Button FaceMenuButton(FoundFace face)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(FaceMenuItem(Tr("Someone else…"), () =>
        {
            _typingFaces.Add(face.Id);
            _focusNameBoxOf = face.Id;
            return RefreshPeoplePanelAsync();
        }));
        menu.Items.Add(FaceMenuItem(Tr("Not someone to name: hide this face"), async () => await ViewModel.IgnoreFacesAsync((FoundFace[])[face])));
        menu.Items.Add(FaceMenuItem(Tr("Hide this face and similar ones…"), async () => await HideSimilarFacesAsync(face)));
        var button = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, Padding = new Thickness(8, 6, 8, 6), Flyout = menu };
        var tip = Tr("Someone else, or hide this face");
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        return button;
    }

    /// <summary>"Select all" and "Deselect all" for a grid of faces to include or leave out.</summary>
    private static StackPanel SelectAllRow(Func<IEnumerable<FaceChoice>> choices)
    {
        HyperlinkButton Link(string text, bool chosen)
        {
            var link = new HyperlinkButton { Content = text, Padding = new Thickness(4, 2, 4, 2) };
            link.Click += (_, _) =>
            {
                foreach (var choice in choices())
                    choice.SetChosen(chosen);
            };
            return link;
        }
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(-4, -8, 0, -4),
            Children = { Link(Tr("Select all"), true), Link(Tr("Deselect all"), false) },
        };
    }

    /// <summary>
    /// The right-click menu of a face in the naming dialogs: name it as someone else on the spot, or hide
    /// it from all suggestions when it is a stranger or not a face at all (Lasse, 2026-11-26).
    /// </summary>
    /// <param name="hidden">Null leaves out "Hide from all suggestions", e.g. in "Hide faces like this one",
    /// where the faces are about to be hidden anyway.</param>
    /// <param name="nameText">The text of the naming item; "Name as someone else…" by default.</param>
    private MenuFlyout FaceChoiceMenu(FoundFace face, FrameworkElement target, Action<string> named, Action? hidden,
                                      string? nameText = null)
    {
        var menu = new MenuFlyout();
        var someoneElse = new MenuFlyoutItem { Text = nameText ?? Tr("Name as someone else…"), Icon = new FontIcon { Glyph = "\uE8FA" } };
        someoneElse.Click += (_, _) =>
        {
            var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom };
            // The people this face most likely is come first, as in the info pane; typing a name none of them
            // has searches everyone named in the library (Lasse, 2026-12-08).
            var box = NameBox(name =>
            {
                flyout.Hide();
                named(name);
                return Task.CompletedTask;
            }, likelyLater: () => ViewModel.LikelyNamesAsync(face, []));
            box.Width = 260;
            box.Header = Tr("Who is this?");
            flyout.Content = box;
            flyout.Opened += (_, _) => FocusNameBoxWhenShown(box);
            flyout.ShowAt(target);
        };
        menu.Items.Add(someoneElse);
        if (hidden is not null)
        {
            var hide = new MenuFlyoutItem { Text = Tr("Hide from all suggestions"), Icon = new FontIcon { Glyph = "\uED1A" } };
            ToolTipService.SetToolTip(hide, Tr("Not someone to name, or not a face at all. Hidden faces can be brought back from the People page."));
            hide.Click += (_, _) => hidden();
            menu.Items.Add(hide);
        }
        return menu;
    }

    /// <summary>
    /// The faces hidden as not worth naming, to bring back any hidden by mistake. Hidden faces stay hidden
    /// across restarts until brought back here or the photo is looked at for people again.
    /// </summary>
    private async Task ShowHiddenFacesAsync()
    {
        var hiddenFaces = await ViewModel.GetHiddenFacesAsync();
        if (hiddenFaces.Count == 0)
        {
            ViewModel.Inform(Tr("No faces are hidden."));
            return;
        }
        const int Shown = 200;
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 68, ItemHeight = 68, MaximumRowsOrColumns = 8 };
        var toggles = new List<(FaceChoice Choice, FoundFace Face)>();
        foreach (var f in hiddenFaces.Take(Shown))
        {
            var choice = new FaceChoice(FacePicture(f.Thumbnail, 56));
            choice.SetChosen(false);
            ToolTipService.SetToolTip(choice.Element, PhotoToolTip(f.Path));
            grid.Children.Add(choice.Element);
            toggles.Add((choice, f));
        }
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Hidden faces"),
            Content = new ScrollViewer
            {
                MaxHeight = 560,
                Content = new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = Tr("{0:N0} face(s) are hidden from naming and suggestions. Click the faces to bring back.", hiddenFaces.Count) +
                                   (hiddenFaces.Count > Shown ? " " + Tr("Only the {0} found last are shown.", Shown) : ""),
                            TextWrapping = TextWrapping.Wrap,
                        },
                        SelectAllRow(() => toggles.Select(t => t.Choice)),
                        grid,
                    },
                },
            },
            PrimaryButtonText = Tr("Bring back"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 720.0;
        if (await dialog.ShowThemedAsync() != ContentDialogResult.Primary)
            return;
        var chosen = toggles.Where(t => t.Choice.IsChosen).Select(t => t.Face).ToList();
        if (chosen.Count == 0)
            return;
        await ViewModel.UnhideFacesAsync(chosen);
        ViewModel.Inform(Tr("Brought back {0} face(s)", chosen.Count));
    }

    private async void HiddenFaces_Click(object sender, RoutedEventArgs e) => await ShowHiddenFacesAsync();

    private MenuFlyoutItem FaceMenuItem(string text, Func<Task> click)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += async (_, _) =>
        {
            FocusPhoto();
            await click();
        };
        return item;
    }

    /// <summary>
    /// Hides a face and the unnamed faces that look like it, e.g. all the shop window dummies of a trip
    /// (Lasse, 2026-11-21). The faces are shown first, so any real person among them can be left out, or
    /// right-clicked and named at once; a named face leaves the list and is not hidden (Lasse, 2026-12-08).
    /// </summary>
    private async Task HideSimilarFacesAsync(FoundFace face)
    {
        var similar = await ViewModel.FindSimilarUnnamedFacesAsync(face);
        if (similar.Count == 0)
        {
            await ViewModel.IgnoreFacesAsync((FoundFace[])[face]);
            ViewModel.Inform(Tr("No other unnamed face looks like this one. This face is hidden."));
            return;
        }
        const int Shown = 80;
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 68, ItemHeight = 68, MaximumRowsOrColumns = 8 };
        var toggles = new List<(FaceChoice Choice, FoundFace Face)>();
        var named = new HashSet<long>();
        foreach (var f in similar.Prepend(face).Take(Shown))
        {
            var choice = new FaceChoice(FacePicture(f.Thumbnail, 56));
            ToolTipService.SetToolTip(choice.Element, PhotoToolTip(f.Path));
            choice.Element.ContextFlyout = FaceChoiceMenu(f, choice.Element, name =>
            {
                named.Add(f.Id);
                grid.Children.Remove(choice.Element);
                toggles.RemoveAll(t => t.Face.Id == f.Id);
                _ = ViewModel.NameFacesAsync((FoundFace[])[f], name);
            }, hidden: null, nameText: Tr("Tag as someone…"));
            grid.Children.Add(choice.Element);
            toggles.Add((choice, f));
        }
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Hide faces like this one"),
            Content = new ScrollViewer
            {
                MaxHeight = 560,
                Content = new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = Tr("{0} unnamed face(s) look like it, most alike first. Click a face to keep it, or right-click it to tag who it is.", similar.Count) +
                                   (similar.Count + 1 > Shown ? " " + Tr("Only the {0} most alike are shown.", Shown) : ""),
                            TextWrapping = TextWrapping.Wrap,
                        },
                        SelectAllRow(() => toggles.Select(t => t.Choice)),
                        grid,
                    },
                },
            },
            PrimaryButtonText = Tr("Hide them"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 720.0;
        if (await dialog.ShowThemedAsync() != ContentDialogResult.Primary)
            return;
        var chosen = SimilarFaces.ToHide(toggles.Select(t => (t.Face, t.Choice.IsChosen)), named);
        if (chosen.Count > 0)
            await ViewModel.IgnoreFacesAsync(chosen, withUndo: true);
    }

    private UIElement PersonRow(PhotoItemViewModel item, PersonTag person, byte[]? picture) =>
        Row(FacePicture(picture, FaceSize), Label(person.Name),
            IconButton("", Tr("Remove {0} from this photo", person.Name), async () => await ViewModel.RemovePersonAsync(item, person)));

    private static Grid Row(UIElement picture, UIElement content, UIElement? action)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (content is FrameworkElement element)
            element.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn((FrameworkElement)content, 1);
        grid.Children.Add(picture);
        grid.Children.Add(content);
        if (action is FrameworkElement button)
        {
            button.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(button, 2);
            grid.Children.Add(button);
        }
        return grid;
    }

    /// <summary>One line of text that is shortened with … when the row is narrow; the whole text then shows as its tooltip.</summary>
    private static TextBlock Label(string text)
    {
        var label = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        label.IsTextTrimmedChanged += (_, _) => ToolTipService.SetToolTip(label, label.IsTextTrimmed ? text : null);
        return label;
    }

    private Button IconButton(string glyph, string tooltip, Func<Task> click)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Padding = new Thickness(8, 6, 8, 6) };
        ToolTipService.SetToolTip(button, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tooltip);
        button.Click += async (_, _) =>
        {
            // Hand the focus back to the photo first: disabling the focused button (and the rows being rebuilt
            // after) would otherwise move it on to the Date taken box below.
            FocusPhoto();
            button.IsEnabled = false;
            try
            {
                await click();
            }
            finally
            {
                button.IsEnabled = true;
            }
        };
        return button;
    }

    /// <summary>A box to type a name in, offering the names already used in the library.</summary>
    /// <param name="likely">The people it most likely is, listed first and shown as soon as the box gets the focus.</param>
    /// <remarks>
    /// The names float right under the box, in a popup of our own, not in the box's own list. That list opens above
    /// the box when there is little room below (often in the info pane), and Windows puts its own word guesses
    /// above the line being typed, so the two covered each other even with text prediction switched off (Lasse, 2026-11-26).
    /// Our popup is always placed under the box (it may reach past the window) and floats over the pane, so it
    /// pushes nothing down (Lasse, 2026-11-27).
    /// </remarks>
    private AutoSuggestBox NameBox(Func<string, Task> submit, IReadOnlyList<string>? likely = null,
                                   Func<Task<IReadOnlyList<string>>>? likelyLater = null)
    {
        likely ??= [];
        // Typing searches everyone named in the library, not only the people of the folder or search shown:
        // the names shown until the full list is read as the box first gets the focus.
        IReadOnlyList<string> everyone = ViewModel.KnownNames;
        var namesRead = false;
        var box = new AutoSuggestBox { PlaceholderText = Tr("Who is this?"), HorizontalAlignment = HorizontalAlignment.Stretch };
        NoTextPrediction(box);
        // Built from XAML so its colours are theme resources: they follow the box's light or dark mode as the
        // popup opens. Brushes picked in code once showed a white card with white names in dark mode (Lasse, 2026-11-30).
        var card = (Border)Microsoft.UI.Xaml.Markup.XamlReader.Load(NameCardXaml);
        var scroller = (ScrollViewer)card.Child;
        var list = (StackPanel)scroller.Content;
        var popup = new Popup
        {
            Child = card,
            // Drawn inside the window: a popup that may reach past it gets a window of its own, which drew the
            // card blank. The card's height is kept to the room under the box instead, so it is never pushed up over it.
            ShouldConstrainToRootBounds = true,
        };

        void Place()
        {
            if (!popup.IsOpen || box.XamlRoot is null)
                return;
            // Under the typing line itself, not under a header above it.
            FrameworkElement line = FindChild<TextBox>(box) ?? (FrameworkElement)box;
            var at = line.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, line.ActualHeight));
            if (popup.HorizontalOffset != at.X)
                popup.HorizontalOffset = at.X;
            if (popup.VerticalOffset != at.Y + 2)
                popup.VerticalOffset = at.Y + 2;
            var width = Math.Max(line.ActualWidth, 120);
            if (card.Width != width)
                card.Width = width;
            // A list longer than the room under the box scrolls rather than covering the box.
            var room = Math.Max(box.XamlRoot.Size.Height - at.Y - 10, 44);
            if (card.MaxHeight != room)
                card.MaxHeight = room;
        }

        // The names belong to the moment of typing: close them when the app is left.
        void Deactivated(object sender, WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
                Hide();
        }

        // The fluent "subtle secondary" fill, for the name picked with the arrow keys.
        var highlightBrush = new SolidColorBrush();
        var noBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        void OpenPopup()
        {
            if (box.XamlRoot is null)
                return;
            popup.XamlRoot = box.XamlRoot;
            card.RequestedTheme = box.ActualTheme;
            highlightBrush.Color = box.ActualTheme == ElementTheme.Dark
                ? Windows.UI.Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF)
                : Windows.UI.Color.FromArgb(0x0F, 0x00, 0x00, 0x00);
            if (!popup.IsOpen)
                Activated += Deactivated;
            popup.IsOpen = true;
            Place();
        }

        // Follows the box when the pane scrolls or the layout changes while the names are shown.
        box.LayoutUpdated += (_, _) => Place();
        box.Unloaded += (_, _) => Hide();
        var names = new List<string>();
        var highlighted = -1;

        IReadOnlyList<string> Matching(string text) => NameChoices.Match(text, likely, everyone);

        // The likely names (when they take a moment to work out) and everyone named, once per box.
        async Task ReadNamesAsync()
        {
            if (namesRead)
                return;
            namesRead = true;
            try
            {
                if (likelyLater is not null)
                    likely = await likelyLater();
                everyone = await ViewModel.AllPeopleNamesAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"name box: names not read: {ex.Message}");
            }
            if (FocusIsIn(box) && box.IsEnabled)
                Show(Matching(box.Text.Trim()));
        }

        void Highlight(int index)
        {
            highlighted = index;
            for (var i = 0; i < list.Children.Count; i++)
            {
                if (list.Children[i] is Button b)
                    b.Background = i == index ? highlightBrush : noBrush;
            }
        }

        void Show(IReadOnlyList<string> items)
        {
            if (items.SequenceEqual(names) && list.Visibility == (items.Count > 0 ? Visibility.Visible : Visibility.Collapsed))
                return;
            names.Clear();
            names.AddRange(items);
            list.Children.Clear();
            foreach (var name in items)
            {
                var item = (Button)Microsoft.UI.Xaml.Markup.XamlReader.Load(NameItemXaml);
                item.Content = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis };
                item.Background = noBrush;
                // Clicking a name must not take the focus from the box: that would close the list first.
                item.AllowFocusOnInteraction = false;
                item.IsTabStop = false;
                item.Click += async (_, _) => await Submit(name);
                list.Children.Add(item);
            }
            highlighted = -1;
            scroller.ChangeView(null, 0, null, disableAnimation: true);
            list.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (items.Count > 0)
                OpenPopup();
            else
                Hide();
        }

        void Hide()
        {
            list.Visibility = Visibility.Collapsed;
            popup.IsOpen = false;
            Activated -= Deactivated;
            highlighted = -1;
        }

        async Task Submit(string name)
        {
            name = name.Trim();
            if (name.Length == 0)
                return;
            Hide();
            box.Text = name;
            box.IsEnabled = false;
            await submit(name);
            box.IsEnabled = true;
        }

        _openNameList.AddOrUpdate(box, () =>
        {
            if (box.Text.Trim().Length == 0)
                Show(likely);
        });
        box.GotFocus += async (_, _) =>
        {
            if (box.Text.Trim().Length == 0)
                Show(likely);
            await ReadNamesAsync();
        };
        box.LostFocus += (_, _) =>
        {
            // Wait a moment: the focus may only be moving inside the box.
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!FocusIsIn(box))
                    Hide();
            });
        };
        box.TextChanged += (sender, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
                return;
            Show(Matching(sender.Text.Trim()));
        };
        box.PreviewKeyDown += (_, e) =>
        {
            if (list.Visibility != Visibility.Visible || names.Count == 0)
                return;
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Down:
                    Highlight(Math.Min(highlighted + 1, names.Count - 1));
                    e.Handled = true;
                    break;
                case Windows.System.VirtualKey.Up:
                    Highlight(Math.Max(highlighted - 1, -1));
                    e.Handled = true;
                    break;
                case Windows.System.VirtualKey.Escape:
                    Hide();
                    e.Handled = true;
                    break;
            }
        };
        box.QuerySubmitted += async (sender, args) =>
            await Submit(highlighted >= 0 && highlighted < names.Count ? names[highlighted] : args.QueryText);
        return box;
    }

    private const string NameCardXaml =
        "<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Padding='2' CornerRadius='8' BorderThickness='1'"
        + " Background='{ThemeResource SolidBackgroundFillColorQuarternaryBrush}' BorderBrush='{ThemeResource SurfaceStrokeColorFlyoutBrush}'>"
        + "<ScrollViewer AllowFocusOnInteraction='False' VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled'>"
        + "<StackPanel Spacing='0' Visibility='Collapsed'/></ScrollViewer></Border>";

    private const string NameItemXaml =
        "<Button xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' HorizontalAlignment='Stretch'"
        + " HorizontalContentAlignment='Left' Padding='11,5,11,6' BorderThickness='0'"
        + " Foreground='{ThemeResource TextFillColorPrimaryBrush}'/>";

    /// <summary>Opens a name box's list of likely names (see <see cref="NameBox"/>).</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<AutoSuggestBox, Action> _openNameList = new();

    private void OpenNameList(AutoSuggestBox box)
    {
        if (_openNameList.TryGetValue(box, out var open))
            open();
    }

    /// <summary>
    /// Puts the keyboard focus in a name box that was just added, and opens its list of likely names.
    /// </summary>
    /// <remarks>
    /// Focus() on a box that is not loaded yet does nothing, and the button or menu that was clicked hands the
    /// focus back to the photo after its click, so the focus is set once the box is loaded and that is done.
    /// </remarks>
    private void FocusNameBoxWhenShown(AutoSuggestBox box)
    {
        void FocusSoon() => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!box.IsLoaded || !box.IsEnabled)
                return; // Rebuilt again meanwhile, or another photo was selected.
            if (box.Focus(FocusState.Programmatic))
                OpenNameList(box);
        });
        if (box.IsLoaded)
        {
            FocusSoon();
            return;
        }
        void OnLoaded(object sender, RoutedEventArgs e)
        {
            box.Loaded -= OnLoaded;
            FocusSoon();
        }
        box.Loaded += OnLoaded;
    }

    /// <summary>A box to tag someone whose face was not found (e.g. seen from behind) on the photos.</summary>
    private AutoSuggestBox AddPersonBox(IReadOnlyList<PhotoItemViewModel> photos)
    {
        AutoSuggestBox? box = null;
        box = NameBox(name =>
        {
            box!.Text = "";
            FocusPhoto(); // so the next key rates the photo instead of typing into a box
            // Written in the background; the filter row shows how far it is.
            _ = ViewModel.AddPersonAsync(photos, name);
            return Task.CompletedTask;
        });
        box.PlaceholderText = photos.Count == 1 ? Tr("Add someone not found…") : Tr("Add a person…");
        box.QueryIcon = new SymbolIcon(Symbol.AddFriend);
        return box;
    }

    private async void AddPerson_Click(object sender, RoutedEventArgs e)
    {
        var photos = SelectedPhotos;
        if (photos.Count == 0)
        {
            ViewModel.Warn(Tr("Select the photos to add a person to."));
            return;
        }
        var nameBox = NameBox(_ => Task.CompletedTask);
        nameBox.Header = Tr("Who is in these photos?");
        nameBox.PlaceholderText = Tr("Name");
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = photos.Count == 1 ? Tr("Add a person to the photo") : Tr("Add a person to {0} photos", photos.Count),
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    nameBox,
                    new TextBlock
                    {
                        Text = Tr("For someone whose face was not found, e.g. seen from behind. No face is marked."),
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 12,
                        Opacity = 0.7,
                    },
                },
            },
            PrimaryButtonText = Tr("Add"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowThemedAsync() == ContentDialogResult.Primary && nameBox.Text.Trim() is { Length: > 0 } name)
            _ = ViewModel.AddPersonAsync(photos, name);
    }

    /// <summary>
    /// A tooltip showing the whole photo a face comes from, which helps to tell who it is.
    /// The photo is only decoded when the tooltip opens.
    /// </summary>
    private static ToolTip PhotoToolTip(string path)
    {
        var image = new Image { MaxWidth = 360, MaxHeight = 360, Stretch = Stretch.Uniform };
        var tip = new ToolTip
        {
            MaxWidth = 400,
            Content = new StackPanel
            {
                Spacing = 4,
                Children = { image, new TextBlock { Text = Path.GetFileName(path), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis } },
            },
        };
        tip.Opened += async (_, _) =>
        {
            if (image.Source is not null)
                return;
            try
            {
                image.Source = await ImageLoader.DecodeAsync(path, 360);
            }
            catch (Exception)
            {
                // Unreadable photo: the tooltip shows just the file name.
            }
        };
        return tip;
    }

    /// <summary>The right-click menu item that goes through the faces that may be this person.</summary>
    private MenuFlyoutItem ReviewMatchesItem(string person)
    {
        var item = new MenuFlyoutItem { Text = Tr("Go through possible matches"), Icon = new FontIcon { Glyph = "\uE77B" } };
        ToolTipService.SetToolTip(item, Tr("Only the unnamed faces that may be {0}", person));
        item.Click += (_, _) => _ = ReviewMatchesOfAsync(person);
        return item;
    }

    /// <summary>A round picture of a face; a person symbol when there is none.</summary>
    private static Border FacePicture(byte[]? thumbnail, double size)
    {
        var border = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = ThemeBrush("CardBackgroundFillColorSecondaryBrush"),
            Child = new FontIcon { Glyph = "", FontSize = size / 2.5, Opacity = 0.5 },
        };
        if (thumbnail is not null)
            LoadFace(border, thumbnail, size);
        return border;
    }

    private static async void LoadFace(Border border, byte[] thumbnail, double size)
    {
        try
        {
            var source = await ImageLoader.FromEncodedAsync(thumbnail);
            border.Child = new Image { Source = source, Width = size, Height = size, Stretch = Stretch.UniformToFill };
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException)
        {
            // A damaged thumbnail keeps the person symbol.
        }
    }

    // ---- Naming groups of faces ----

    // Faces whose group was skipped, so their group comes last the next time the dialog opens (until the app closes).
    private readonly HashSet<long> _skippedFaces = [];

    private async void NamePeople_Click(object sender, RoutedEventArgs e)
    {
        if (!WaitsForBusyWork())
            await NamePeopleAsync();
    }

    private async Task NamePeopleAsync()
    {
        var found = await ViewModel.GroupUnnamedFacesAsync();
        // Groups skipped earlier wait behind the others.
        var groups = found.OrderBy(g => g.Faces.Count(f => _skippedFaces.Contains(f.Id)) * 2 >= g.Faces.Count).ToList();
        if (groups.Count == 0)
        {
            ViewModel.ErrorMessage = null;
            await new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = Tr("Name the people found"),
                Content = Tr("There are no unnamed faces. Use People → Find people to look for faces in your photos first."),
                CloseButtonText = Tr("OK"),
            }.ShowThemedAsync();
            return;
        }
        await NameGroupsAsync(groups, person: null);
    }

    /// <summary>Right-click on a person: goes through only the unnamed faces that may be them.</summary>
    private async Task ReviewMatchesOfAsync(string person)
    {
        if (WaitsForBusyWork())
            return;
        var faces = await ViewModel.FindLikelyFacesOfAsync(person);
        if (faces.Count > 0)
        {
            // One group with the person as the fixed suggestion; it is shown a page at a time, most alike first.
            var group = new FaceGroup(faces, notThese => notThese.Contains(person, StringComparer.CurrentCultureIgnoreCase)
                ? null
                : new NameSuggestion(person, 1));
            if (!await NameGroupsAsync([group], person))
                return; // Done was pressed: the user stops here.
        }
        var next = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = faces.Count > 0 ? Tr("All possible matches for {0} done", person) : Tr("No more faces that may be {0}", person),
            Content = faces.Count > 0
                ? Tr("You went through every unnamed face that may be {0}. Continue with the other people found?", person)
                : Tr("No unnamed face looks like {0}. Continue with the other people found?", person),
            PrimaryButtonText = Tr("Continue"),
            CloseButtonText = Tr("Not now"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await next.ShowThemedAsync() == ContentDialogResult.Primary)
            await NamePeopleAsync();
    }

    /// <summary>
    /// The dialog for naming groups of faces. Each group comes with the person it most likely is, so most of
    /// the time it is only confirmed; "Not this person" offers the next most likely one. With
    /// <paramref name="person"/> it goes through the faces that may be that person.
    /// </summary>
    /// <returns>True when every group was gone through, false when Done closed the dialog first.</returns>
    private async Task<bool> NameGroupsAsync(List<FaceGroup> groups, string? person)
    {
        // Big groups are shown a page at a time, so every face that gets a name has been seen.
        const int Shown = 40;
        var index = 0;
        var start = 0;
        var finished = false;
        string? lastName = null;
        NameSuggestion? suggestion = null;
        var notNames = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var heading = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var guess = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var faces = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 68, ItemHeight = 68, MaximumRowsOrColumns = 8 };
        var nameBox = NameBox(_ => Task.CompletedTask);
        nameBox.Header = Tr("Who is this?");
        nameBox.PlaceholderText = Tr("Name");
        var problem = new TextBlock { Foreground = ThemeBrush("SystemFillColorCriticalBrush") ?? new SolidColorBrush(Microsoft.UI.Colors.Firebrick), TextWrapping = TextWrapping.Wrap };
        var notThis = new Button { Content = Tr("Not this person") };
        var hide = new Button { Content = Tr("Hide these faces") };
        ToolTipService.SetToolTip(hide, Tr("Not people to name: hide these faces"));
        var toggles = new List<(FaceChoice Choice, FoundFace Face)>();
        var selectRow = SelectAllRow(() => toggles.Select(t => t.Choice));

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = person is null ? Tr("Name the people found") : Tr("Faces that may be {0}", person),
            Content = new ScrollViewer
            {
                MaxHeight = 560,
                Content = new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        heading,
                        selectRow,
                        faces,
                        guess,
                        nameBox,
                        problem,
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { notThis, hide } },
                    },
                },
            },
            PrimaryButtonText = Tr("Name them"),
            SecondaryButtonText = person is null ? Tr("Skip for now") : Tr("Skip these"),
            CloseButtonText = Tr("Done"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 720.0;

        // A new group starts with its own most likely person.
        void Begin()
        {
            start = 0;
            lastName = null;
            notNames.Clear();
            suggestion = groups[index].Suggestion;
            Show();
        }

        void Show()
        {
            var group = groups[index];
            var page = group.Faces.Count > Shown
                ? Tr(" (showing {0} to {1})", start + 1, Math.Min(start + Shown, group.Faces.Count))
                : "";
            heading.Text = person is null
                ? Tr("Group {0} of {1}: {2} face(s) that look like the same person{3}. ", index + 1, groups.Count, group.Faces.Count, page) +
                  Tr("Click a face that doesn't belong to leave it out.")
                : Tr("{0} unnamed face(s) that may be {1}, most alike first{2}. ", group.Faces.Count, person, page) +
                  Tr("Click a face that isn't {0} to leave it out.", person);
            faces.Children.Clear();
            toggles.Clear();
            foreach (var face in group.Faces.Skip(start).Take(Shown))
            {
                var choice = new FaceChoice(FacePicture(face.Thumbnail, 56));
                ToolTipService.SetToolTip(choice.Element, PhotoToolTip(face.Path));
                choice.Element.ContextFlyout = FaceChoiceMenu(face, choice.Element, name =>
                {
                    _ = ViewModel.NameFacesAsync((FoundFace[])[face], name);
                    TakeOut(face);
                }, () =>
                {
                    _ = ViewModel.IgnoreFacesAsync((FoundFace[])[face]);
                    TakeOut(face);
                });
                faces.Children.Add(choice.Element);
                toggles.Add((choice, face));
            }
            var name = lastName ?? suggestion?.Name;
            nameBox.Text = name ?? "";
            guess.Text = person is not null ? ""
                : name is null ? (notNames.Count > 0 ? Tr("Nobody else you named looks like them. If you know who it is, type the name.")
                                                     : Tr("Nobody you named looks like them. If you know who it is, type the name."))
                : lastName is not null || suggestion!.Similarity >= FaceAnalyzer.SamePerson ? Tr("They look like {0}.", name)
                : Tr("They might be {0}.", name);
            guess.Visibility = guess.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            notThis.IsEnabled = name is not null;
            ToolTipService.SetToolTip(notThis, name is null ? null : person is null
                ? Tr("These faces are not {0}: offer the next most likely person", name)
                : Tr("These faces are not {0}", name));
            problem.Text = "";
        }

        IReadOnlyList<FoundFace> Chosen() => (FoundFace[])[.. toggles.Where(t => t.Choice.IsChosen).Select(t => t.Face)];
        IReadOnlyList<FoundFace> LeftOut() => (FoundFace[])[.. toggles.Where(t => !t.Choice.IsChosen).Select(t => t.Face)];

        // A face named as someone else or hidden from its right-click menu leaves the page and the group,
        // so the next page starts with the face that came after this page (Lasse, 2026-11-26).
        void TakeOut(FoundFace face)
        {
            var at = toggles.FindIndex(t => t.Face.Id == face.Id);
            if (at < 0)
                return;
            faces.Children.Remove(toggles[at].Choice.Element);
            toggles.RemoveAt(at);
            groups[index] = groups[index].With((FoundFace[])[.. groups[index].Faces.Where(f => f.Id != face.Id)]);
            problem.Text = "";
            if (toggles.Count == 0)
                Next();
        }

        // The next page of this group, keeping the name just used, or else the next group.
        void Next(string? name = null)
        {
            // The faces on this page (fewer than Shown when some were taken out) are the ones gone through.
            start += toggles.Count;
            if (start < groups[index].Faces.Count)
            {
                lastName = name ?? lastName;
                Show();
                return;
            }
            index++;
            if (index >= groups.Count)
            {
                finished = true;
                dialog.Hide();
            }
            else
                Begin();
        }

        dialog.PrimaryButtonClick += (sender, args) =>
        {
            args.Cancel = true;
            var name = nameBox.Text.Trim();
            var chosen = Chosen();
            if (name.Length == 0 || chosen.Count == 0)
            {
                problem.Text = name.Length == 0 ? Tr("Type a name first.") : Tr("Every face is left out.");
                return;
            }
            // The names are written in the background (the filter row shows how far it is), so the next
            // faces come up at once and Done closes the dialog straight away.
            _ = ViewModel.NameFacesAsync(chosen, name);
            // Faces left out of someone's possible matches are not them, so they aren't offered again.
            if (person is not null && string.Equals(name, person, StringComparison.CurrentCultureIgnoreCase))
                _ = ViewModel.RejectNameAsync(LeftOut(), person);
            Next(name);
        };
        // The group's faces not yet named go to the end of the list, and come last next time too.
        dialog.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            if (person is not null)
            {
                Next();
                return;
            }
            var group = groups[index];
            var rest = group.Faces.Skip(start).ToList();
            foreach (var face in rest)
                _skippedFaces.Add(face.Id);
            if (index == groups.Count - 1)
            {
                finished = true;
                dialog.Hide();
                return;
            }
            groups.RemoveAt(index);
            groups.Add(group.With(rest));
            Begin();
        };
        // Not this person: remembered for the chosen faces and the rest of the group, then the next most
        // likely person is offered (or the box is left empty for a name).
        notThis.Click += (_, _) =>
        {
            var name = nameBox.Text.Trim();
            if (name.Length == 0)
                name = suggestion?.Name ?? "";
            if (name.Length == 0)
                return;
            var chosen = Chosen();
            if (chosen.Count == 0)
            {
                problem.Text = Tr("Every face is left out.");
                return;
            }
            if (person is not null)
            {
                // Only these faces: the next pages are other faces that may still be them.
                _ = ViewModel.RejectNameAsync(chosen, name);
                Next();
                return;
            }
            _ = ViewModel.RejectNameAsync((FoundFace[])[.. chosen, .. groups[index].Faces.Skip(start + toggles.Count)], name);
            notNames.Add(name);
            lastName = null;
            suggestion = groups[index].SuggestWithout(notNames);
            Show();
            nameBox.Focus(FocusState.Programmatic);
        };
        hide.Click += (_, _) =>
        {
            var chosen = Chosen();
            if (chosen.Count > 0)
                _ = ViewModel.IgnoreFacesAsync(chosen);
            Next();
        };

        Begin();
        await dialog.ShowThemedAsync();
        return finished;
    }
}

/// <summary>
/// A face in the naming dialog: chosen faces have a round outline in the design colour, left-out ones
/// fade. Click or Space switches it.
/// </summary>
internal sealed class FaceChoice
{
    public FaceChoice(Border picture)
    {
        Element = new Border
        {
            Width = 64,
            Height = 64,
            Padding = new Thickness(2),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(32),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = picture,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
        };
        Element.Tapped += (_, _) => Switch();
        Element.KeyDown += (_, e) =>
        {
            if (e.Key is Windows.System.VirtualKey.Space or Windows.System.VirtualKey.Enter)
            {
                Switch();
                e.Handled = true;
            }
        };
        Paint();
    }

    public Border Element { get; }

    public bool IsChosen { get; private set; } = true;

    private void Switch() => SetChosen(!IsChosen);

    /// <summary>Includes or leaves out the face, e.g. for Select all and Deselect all.</summary>
    public void SetChosen(bool chosen)
    {
        IsChosen = chosen;
        Paint();
    }

    private void Paint()
    {
        Element.BorderBrush = IsChosen ? MainWindow.ThemeBrush("AccentFillColorDefaultBrush") : null;
        Element.Opacity = IsChosen ? 1 : 0.35;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Element, IsChosen ? Tr("Face, included") : Tr("Face, left out"));
    }
}
