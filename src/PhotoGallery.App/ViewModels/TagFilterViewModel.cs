using CommunityToolkit.Mvvm.ComponentModel;

namespace PhotoGallery.App.ViewModels;

/// <summary>A tag in the navigation pane, with how many photos carry it. Ticking it filters the grid.</summary>
public sealed class TagFilterViewModel(string tag, int count, Action selectionChanged) : ObservableObject
{
    private bool _isSelected;

    public string Tag { get; } = tag;

    private bool _showPath;

    /// <summary>
    /// What the list shows: a tag in a tree (M-5) by its last part, indented under the level above. While the
    /// list is searched it shows the whole path ("Animals › Elephant") instead, as the levels above are hidden.
    /// </summary>
    public string Label => _showPath ? PhotoGallery.Core.Metadata.TagTree.Display(Tag) : PhotoGallery.Core.Metadata.TagTree.Leaf(Tag);

    private static double IndentStep => 20;

    public Microsoft.UI.Xaml.Thickness Indent => _showPath || !PhotoGallery.Core.Metadata.TagTree.IsPath(Tag)
        ? new(0)
        : new(IndentStep * (PhotoGallery.Core.Metadata.TagTree.Parts(Tag).Length - 1), 0, 0, 0);

    /// <summary>A level with tags under it ("Animals" above "Animals/Elephant"): shown in bold so the tree reads at a glance.</summary>
    public bool IsLevel { get; set; }

    public Windows.UI.Text.FontWeight LabelWeight => IsLevel && !_showPath
        ? Microsoft.UI.Text.FontWeights.SemiBold
        : Microsoft.UI.Text.FontWeights.Normal;

    /// <summary>Set while the list is searched: the whole path, no indent.</summary>
    public bool ShowPath
    {
        get => _showPath;
        set
        {
            if (!SetProperty(ref _showPath, value))
                return;
            OnPropertyChanged(nameof(Label));
            OnPropertyChanged(nameof(Indent));
            OnPropertyChanged(nameof(LabelWeight));
        }
    }

    public int Count { get; set; } = count;

    public string CountText => Count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
                selectionChanged();
        }
    }
}
