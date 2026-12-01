using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Metadata;
using Windows.System;

namespace PhotoGallery.App;

/// <summary>
/// The search boxes over the tag and people lists in the filter bar. They show only for lists of more than 20
/// (FilterListSearch.ShowAbove), so short lists keep their space. While searching, a tag in a tree shows its whole
/// path ("Animals › Elephant"), as the levels above it are not in the list. Enter ticks the first match, the
/// down arrow moves into the list.
/// </summary>
public sealed partial class MainWindow
{
    private bool _tagSearchQueued;

    private void SetUpFilterSearch()
    {
        // Tags
        TagsList.ItemsSource = ViewModel.Tags;
        ViewModel.Tags.CollectionChanged += (_, _) => QueueTagSearch();
        TagsFlyout.Opening += (_, _) => ApplyTagSearch();
        TagsFlyout.Opened += (_, _) => FocusSearch(TagsSearch);
        TagsFlyout.Closed += (_, _) => TagsSearch.Text = "";
        TagsSearch.TextChanged += (_, _) => ApplyTagSearch();
        TagsSearch.PreviewKeyDown += (_, e) => SearchKey(e, TagsList);

        // People
        PeopleFlyout.Opening += (_, _) => ApplyPeopleSearch();
        PeopleFlyout.Opened += (_, _) => FocusSearch(PeopleSearch);
        PeopleFlyout.Closed += (_, _) => PeopleSearch.Text = "";
        PeopleSearch.TextChanged += (_, _) => ApplyPeopleSearch();
        PeopleSearch.PreviewKeyDown += (_, e) => SearchKey(e, MorePeopleList);
    }

    // The tag list is rebuilt one tag at a time; the search runs once afterwards.
    private void QueueTagSearch()
    {
        if (_tagSearchQueued)
            return;
        _tagSearchQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _tagSearchQueued = false;
            ApplyTagSearch();
        });
    }

    private void ApplyTagSearch()
    {
        var tags = ViewModel.Tags;
        var shows = FilterListSearch.ShowsSearch(tags.Count);
        TagsSearch.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        var query = shows ? TagsSearch.Text : "";
        var searching = FilterListSearch.Words(query).Length > 0;
        foreach (var tag in tags)
            tag.ShowPath = searching;
        if (!searching)
        {
            if (!ReferenceEquals(TagsList.ItemsSource, tags))
                TagsList.ItemsSource = tags;
            NoTagMatch.Visibility = Visibility.Collapsed;
            return;
        }
        var matches = FilterListSearch.Filter(tags, t => t.Tag, query);
        TagsList.ItemsSource = matches;
        NoTagMatch.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Fills the list of everyone, narrowed to the search; called again when the people change.</summary>
    private void ApplyPeopleSearch()
    {
        var people = ViewModel.PeopleByName;
        var shows = FilterListSearch.ShowsSearch(people.Count);
        PeopleSearch.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        var query = shows ? PeopleSearch.Text : "";
        var matches = FilterListSearch.Filter(people, p => p.Tag, query);
        MorePeopleList.ItemsSource = matches;
        NoPersonMatch.Visibility = matches.Count == 0 && people.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void FocusSearch(TextBox box)
    {
        if (box.Visibility == Visibility.Visible)
            box.Focus(FocusState.Programmatic);
    }

    private void SearchKey(KeyRoutedEventArgs e, ListView list)
    {
        if (e.Key is not (VirtualKey.Enter or VirtualKey.Down) || list.Items.Count == 0)
            return;
        e.Handled = true;
        if (e.Key == VirtualKey.Enter)
        {
            // Enter ticks the best match, like picking it from the list.
            if (list.Items[0] is TagFilterViewModel first)
                first.IsSelected = true;
            return;
        }
        list.ScrollIntoView(list.Items[0]);
        list.UpdateLayout();
        if (list.ContainerFromIndex(0) is ListViewItem item && Descendants(item).OfType<CheckBox>().FirstOrDefault() is { } box)
            box.Focus(FocusState.Keyboard);
    }
}
