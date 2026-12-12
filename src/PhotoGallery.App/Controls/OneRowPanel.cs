using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace PhotoGallery.App.Controls;

/// <summary>
/// Lays its children out left to right in one row and shows only as many as fit the width, so a Discover shelf
/// never needs a horizontal scrollbar. The cards that do not fit are left out (collapsed to nothing) and come back
/// when the window gets wider.
/// </summary>
public sealed class OneRowPanel : Panel
{
    public double Spacing { get; set; } = 12;

    private int _shown;

    protected override Size MeasureOverride(Size availableSize)
    {
        double x = 0, height = 0;
        _shown = 0;
        var open = true;
        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            var width = child.DesiredSize.Width;
            var needed = x + (_shown > 0 ? Spacing : 0) + width;
            // The first card is always shown, even in a very narrow window.
            if (open && (_shown == 0 || double.IsInfinity(availableSize.Width) || needed <= availableSize.Width))
            {
                x = needed;
                height = Math.Max(height, child.DesiredSize.Height);
                _shown++;
            }
            else
                open = false;
        }
        return new Size(x, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        var index = 0;
        foreach (var child in Children)
        {
            if (index < _shown)
            {
                child.Arrange(new Rect(x, 0, child.DesiredSize.Width, finalSize.Height));
                x += child.DesiredSize.Width + Spacing;
            }
            else
                child.Arrange(new Rect(0, 0, 0, 0));
            index++;
        }
        return finalSize;
    }
}
