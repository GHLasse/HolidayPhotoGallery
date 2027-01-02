using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using PhotoGallery.Core.Settings;
using PhotoGallery.Core.Metadata;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

/// <summary>
/// "More details" in the info pane: author, camera, lens and exposure of the one selected photo. They are
/// read from the file only while the section is open, so browsing stays fast.
/// </summary>
public sealed partial class MainWindow
{
    private int _moreDetailsVersion;

    // ---- Saving on its own: no Save button for the details (Lasse, M-1) ----
    // Stars, tags and the time zone are written as soon as they change; caption and date when the field is
    // left or Enter is pressed (Shift+Enter starts a new line in the caption). Each save offers Undo.

    private bool _autoSaving, _autoSaveAgain;

    private void SetUpAutoSave()
    {
        ViewModel.Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ViewModels.MetadataEditorViewModel.Rating) or nameof(ViewModels.MetadataEditorViewModel.Tags)
                or nameof(ViewModels.MetadataEditorViewModel.TimeZoneIndex) && ViewModel.Editor.IsDirty)
                DispatcherQueue.TryEnqueue(() => _ = AutoSaveAsync());
        };
        InfoPane.LostFocus += (_, _) => _ = AutoSaveAsync();
        InfoPane.AddHandler(UIElement.PreviewKeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler((_, e) =>
        {
            // Enter in a name or tag box (an AutoSuggestBox) submits that box; it must reach it.
            if (e.Key != Windows.System.VirtualKey.Enter || e.OriginalSource is not TextBox box || IsDown(Windows.System.VirtualKey.Shift)
                || InSuggestBox(box))
                return;
            e.Handled = true;
            _ = AutoSaveAsync();
        }), handledEventsToo: false);
    }

    private static bool InSuggestBox(DependencyObject? element)
    {
        for (; element is not null; element = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element))
        {
            if (element is AutoSuggestBox)
                return true;
        }
        return false;
    }

    private async Task AutoSaveAsync()
    {
        if (!ViewModel.Editor.IsDirty)
            return;
        if (_autoSaving)
        {
            _autoSaveAgain = true;
            return;
        }
        _autoSaving = true;
        try
        {
            do
            {
                _autoSaveAgain = false;
                await ViewModel.SaveEditsAsync();
            }
            while (_autoSaveAgain && ViewModel.Editor.IsDirty);
        }
        finally
        {
            _autoSaving = false;
        }
    }

    private void SetUpMoreDetails()
    {
        MoreDetailsExpander.IsExpanded = ViewModel.MoreDetailsOpen;
        MoreDetailsExpander.Expanding += (_, _) =>
        {
            ViewModel.SaveMoreDetailsOpen(true);
            _ = ShowMoreDetailsAsync(force: true);
        };
        MoreDetailsExpander.Collapsed += (_, _) => ViewModel.SaveMoreDetailsOpen(false);
        ViewModel.Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ViewModels.MetadataEditorViewModel.Details))
                _ = ShowMoreDetailsAsync();
        };
    }

    private int _qualityVersion;

    /// <summary>The resolution class badge (exact size in its tooltip) and, once the file is read, LIVE for a Live or motion photo, HDR (U-7) and the colour space (E-16).</summary>
    // The GPS time is not in the index: read for the one selected photo with a position, to offer its time zone (D-5).
    private async Task ShowGpsTimeZoneAsync()
    {
        if (ViewModel.Editor.Items is not [var item] || item.IsVideo || item.Photo.DateTaken is null || item.Photo.Location is null)
            return;
        var gps = await ViewModel.ReadGpsTimeAsync(item.Path);
        ViewModel.Editor.ShowGpsTime(item, gps);
    }

    private void UseGpsTimeZone_Click(object sender, RoutedEventArgs e) => ViewModel.Editor.UseGpsTimeZone();

    private async Task ShowQualityBadgesAsync()
    {
        var version = ++_qualityVersion;
        QualityBadges.Children.Clear();
        // Several photos: the resolution class when they all share it.
        if (ViewModel.Editor.Items is { Count: > 1 } many)
        {
            var common = Core.Library.SelectionSummary.Describe(many.Select(i => i.Photo).ToList());
            if (common.Resolution is { } resolution)
                QualityBadges.Children.Add(QualityBadge(resolution, common.ResolutionTip));
            QualityBadges.Visibility = common.Resolution is null ? Visibility.Collapsed : Visibility.Visible;
            return;
        }
        if (ViewModel.Editor.Items is not [var item] || item.Photo.Width is not { } w || item.Photo.Height is not { } h)
        {
            QualityBadges.Visibility = Visibility.Collapsed;
            return;
        }
        var (width, height) = Core.Metadata.Orientation.SwapsDimensions(item.Photo.Orientation) ? (h, w) : (w, h);
        QualityBadges.Children.Add(QualityBadge(PhotoQuality.ResolutionClass(width, height), Tr("{0} × {1} pixels", width, height)));
        QualityBadges.Visibility = Visibility.Visible;
        if (item.IsVideo && item.FrameRateText.Length > 0)
            QualityBadges.Children.Add(QualityBadge(item.FrameRateText, Tr("Frames per second: {0:0.##}", item.Photo.FrameRate!.Value)));
        // Apple keeps the clip in a file of its own, Android phones inside the photo; both say LIVE.
        var live = item.IsLive ? Tr("Live Photo: its short clip is kept with it")
            : !item.IsVideo && await ViewModel.IsMotionPhotoAsync(item.Path) ? Tr("Motion photo: a short clip is stored inside the photo file")
            : null;
        if (version != _qualityVersion)
            return;
        if (live is not null)
            QualityBadges.Children.Add(QualityBadge("LIVE", live));
        if (item.IsPanorama)
            QualityBadges.Children.Add(QualityBadge("360°", Tr("360° photo: open it to look around")));
        if (await ViewModel.ReadQualityAsync(item.Path) is not { } quality || version != _qualityVersion)
            return;
        if (quality.Hdr)
            QualityBadges.Children.Add(QualityBadge("HDR", Tr("High dynamic range: brighter highlights on an HDR screen")));
        // The colour space (E-16): wide P3 colours from phones, or plain sRGB that looks alike on every screen.
        var colours = quality.ColourSpace switch
        {
            "P3" => Tr("Wide colours (Display P3): richer reds and greens on screens that can show them"),
            "sRGB" => Tr("Standard colours (sRGB): they look the same on every screen"),
            "Adobe RGB" => Tr("Wide colours (Adobe RGB), as some cameras save them"),
            _ => null,
        };
        if (colours is not null)
            QualityBadges.Children.Add(QualityBadge(quality.ColourSpace!,
                quality.ProfileName is { } profile ? colours + "\n" + Tr("Colour profile: {0}", profile) : colours));
    }

    private static Border QualityBadge(string label, string tooltip)
    {
        var badge = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 2, 10, 2),
            BorderThickness = new Thickness(1),
            BorderBrush = ThemeBrush("ControlStrokeColorDefaultBrush"),
            Child = new TextBlock { Text = label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
        };
        ToolTipService.SetToolTip(badge, tooltip);
        return badge;
    }

    private async Task ShowMoreDetailsAsync(bool force = false)
    {
        var version = ++_moreDetailsVersion;
        if (!force && !MoreDetailsExpander.IsExpanded)
            return;
        if (ViewModel.Editor.Items is not [var item])
            return;
        var details = await ViewModel.ReadMoreDetailsAsync(item.Path);
        if (version != _moreDetailsVersion)
            return; // Another photo was picked meanwhile.

        MoreDetailsGrid.Children.Clear();
        MoreDetailsGrid.RowDefinitions.Clear();
        var secondary = ThemeBrush("TextFillColorSecondaryBrush");
        for (var i = 0; i < details.Count; i++)
        {
            MoreDetailsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = details[i].Label, Foreground = secondary };
            var value = new TextBlock { Text = details[i].Value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            Grid.SetRow(label, i);
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            MoreDetailsGrid.Children.Add(label);
            MoreDetailsGrid.Children.Add(value);
        }
        ShowMoreDetailsNote(ViewModel.DetailKeys.Count == 0
            ? Tr("Choose the details to show in {0}.")
            : Tr("The file has none of the chosen details. {0} picks which ones are shown."));
        MoreDetailsNote.Visibility = details.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// The hint under "More details", with "Settings › App" in it as a link that opens Settings on the App
    /// tab, at the details choice (Lasse: the hint should take you there). A Hyperlink inside the text can be
    /// reached with Tab and opened with Enter; it takes the palette's link colour.
    /// </summary>
    private void RecolourMoreDetailsLink()
    {
        foreach (var link in MoreDetailsNote.Inlines.OfType<Hyperlink>())
            link.Foreground = ThemeBrush("AccentTextFillColorPrimaryBrush");
    }

    private void ShowMoreDetailsNote(string sentence)
    {
        MoreDetailsNote.Inlines.Clear();
        var parts = sentence.Split("{0}", 2);
        if (parts[0].Length > 0)
            MoreDetailsNote.Inlines.Add(new Run { Text = parts[0] });
        var link = new Hyperlink { Foreground = ThemeBrush("AccentTextFillColorPrimaryBrush") };
        link.Inlines.Add(new Run { Text = Tr("Settings › {0}", Tr(SettingsCatalog.PageNameOf(SettingId.InfoDetails))) });
        link.Click += (_, _) => _ = ShowSettingsAsync(setting: SettingId.InfoDetails);
        MoreDetailsNote.Inlines.Add(link);
        if (parts.Length > 1 && parts[1].Length > 0)
            MoreDetailsNote.Inlines.Add(new Run { Text = parts[1] });
    }
}
