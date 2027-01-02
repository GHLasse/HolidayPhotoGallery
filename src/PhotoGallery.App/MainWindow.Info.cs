using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Music;
using PhotoGallery.Core.Updates;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

/// <summary>
/// Settings › Info: the version, how the app was made, and the work of others it builds on with their licences.
/// </summary>
public sealed partial class MainWindow
{
    private const string RepositoryUrl = "https://github.com/GHLasse/HolidayPhotoGallery";

    /// <summary>
    /// What the app uses, and for what. Names and licence names stay as their makers write them; keep this
    /// list in step with the Credits in README.md when a component comes or goes.
    /// </summary>
    private static (string Name, string Use, string Licence, string Url)[] Credits() =>
    [
        ("ExifTool by Phil Harvey", Tr("Reads and writes the details in the photo files"), "Perl Artistic License / GPL", "https://exiftool.org"),
        (".NET, Windows App SDK (WinUI 3)", Tr("The ground the app is built on"), "MIT", "https://github.com/microsoft/WindowsAppSDK"),
        ("CommunityToolkit.Mvvm", Tr("Links the windows to the app’s data"), "MIT", "https://github.com/CommunityToolkit/dotnet"),
        ("Microsoft.Data.Sqlite, SQLite", Tr("The search index"), "MIT, public domain", "https://www.sqlite.org"),
        ("SkiaSharp, Skia, libwebp", Tr("Turning WebP pictures"), "MIT, BSD 3-Clause", "https://github.com/mono/SkiaSharp"),
        ("ATL .NET (Audio Tools Library)", Tr("Reads the details of your music files"), "MIT", "https://github.com/Zeugma440/atldotnet"),
        ("ONNX Runtime, DirectML", Tr("Runs the AI models on this PC"), "MIT", "https://onnxruntime.ai"),
        ("Microsoft.ML.Tokenizers", Tr("Prepares the words for AI tagging"), "MIT", "https://github.com/dotnet/machinelearning"),
        ("SigLIP 2 by Google", Tr("AI tagging"), "Apache 2.0", "https://huggingface.co/google/siglip2-base-patch16-224"),
        ("YuNet, SFace (OpenCV Zoo)", Tr("Finding and recognising faces"), "MIT, Apache 2.0", "https://github.com/opencv/opencv_zoo"),
        ("Real-ESRGAN by Xintao Wang et al.", Tr("AI upscaling when repairing photos and for Scale up, in the versions from Qualcomm AI Hub"), "BSD 3-Clause", "https://github.com/xinntao/Real-ESRGAN"),
        ("4xNomos8kDAT by Philip Hofmann", Tr("AI upscaling for Scale up, used unchanged"), "CC BY 4.0", "https://github.com/Phhofm/models/releases/tag/4xNomos8kDAT"),
        ("4xNomosWebPhoto by Philip Hofmann", Tr("Faster AI upscaling for Scale up, used unchanged"), "CC BY 4.0", "https://github.com/Phhofm/models/releases/tag/4xNomosWebPhoto_RealPLKSR"),
        ("GFPGAN by Xintao Wang et al. (Tencent ARC)", Tr("Drawing faces again after Scale up, in the ONNX version from FaceFusion"), "Apache 2.0", "https://github.com/TencentARC/GFPGAN"),
        ("RestoreFormer++ by Zhouxia Wang et al.", Tr("Drawing faces again after Scale up, in the ONNX version from FaceFusion"), "Apache 2.0", "https://github.com/wzhouxiff/RestoreFormerPlusPlus"),
        ("Big-LaMa by Roman Suvorov et al. (Samsung AI Center)", Tr("The magic eraser, in the ONNX version by Carve"), "Apache 2.0", "https://github.com/advimman/lama"),
        ("SCUNet by Kai Zhang et al. (ETH Zürich)", Tr("Reduce noise in the Edit pane, in the ONNX version by Heliosoph"), "Apache 2.0", "https://github.com/cszn/SCUNet"),
        ("NAFNet by Liangyu Chen et al. (Megvii)", Tr("Remove blur in the Edit pane, in the ONNX version from OpenCV Zoo"), "MIT", "https://github.com/megvii-research/NAFNet"),
        ("Leaflet, MapLibre GL JS", Tr("The map"), "BSD 2-Clause, BSD 3-Clause", "https://leafletjs.com"),
        ("three.js, Natural Earth", Tr("The plane travel animation: the plane and the continents"), "MIT, public domain", "https://threejs.org"),
        ("OpenStreetMap", Tr("Map data, © OpenStreetMap contributors"), "ODbL", "https://www.openstreetmap.org/copyright"),
        ("OpenFreeMap", Tr("Map tiles"), "MIT, ODbL", "https://openfreemap.org"),
        ("Sentinel-2 cloudless by EOX IT Services GmbH", Tr("Satellite pictures (contains modified Copernicus Sentinel data)"), "CC BY-NC-SA 4.0", "https://s2maps.eu"),
        ("Esri World Imagery", Tr("Sharp satellite pictures, when the app has an Esri key"), "Esri terms of use", "https://www.esri.com/en-us/legal/terms/full-master-agreement"),
        ("Nominatim", Tr("Place names for a position, and positions for a place name"), "GPL 2.0, ODbL", "https://nominatim.org"),
        ("Open-Meteo", Tr("The ground’s height for a position"), "CC BY 4.0", "https://open-meteo.com"),
        ("Unicode CLDR", Tr("Country names in many languages"), "Unicode License v3", "https://cldr.unicode.org"),
        ("FreePD composers, Musopen", Tr("Built-in slideshow music in the public domain (details under Music below)"), "CC0 1.0, public domain", "https://freepd.com"),
        ("Google Lyria", Tr("Built-in slideshow music made with an AI music model (details under Music below)"), "Generated with Google AI Studio", "https://aistudio.google.com"),
        ("Inno Setup by Jordan Russell", Tr("The installer"), "Inno Setup License", "https://jrsoftware.org/isinfo.php"),
    ];

    private FrameworkElement InfoPage()
    {
        var version = MainViewModel.CurrentVersion;
        var heading = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];
        var secondary = ThemeBrush("TextFillColorSecondaryBrush");

        var name = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "HolidayPhotoGallery", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] },
                new TextBlock { Text = Tr("Version {0}", AppUpdates.Format(version)), IsTextSelectionEnabled = true },
                new TextBlock
                {
                    // A build number means a test version from "prep"; released versions end in .0.
                    Text = version.Build > 0 ? Tr("Test version") : Tr("Released version"),
                    Foreground = secondary,
                },
            },
        };
        var top = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 16,
            Children =
            {
                new Image
                {
                    Width = 40,
                    Height = 40,
                    Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon-40.png"))),
                },
                name,
            },
        };

        var page = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                top,
                new TextBlock
                {
                    Text = Tr("A photo manager for Windows in the spirit of Windows Live Photo Gallery. Everything you add to a photo is saved in the photo file itself."),
                    TextWrapping = TextWrapping.Wrap,
                },
                MemoryLine(secondary),
                new HyperlinkButton { Content = Tr("Website and source code on GitHub"), NavigateUri = new Uri(RepositoryUrl), Padding = new Thickness(0) },
                new TextBlock { Text = Tr("Free and open source under the Apache 2.0 licence."), Foreground = secondary, TextWrapping = TextWrapping.Wrap },

                new TextBlock { Text = Tr("Credits"), Style = heading, Margin = new Thickness(0, 12, 0, 0) },
                new TextBlock
                {
                    Text = Tr("Code created by Claude Code from Anthropic."),
                    TextWrapping = TextWrapping.Wrap,
                },
                new HyperlinkButton { Content = "Claude Code", NavigateUri = new Uri("https://claude.com/claude-code"), Padding = new Thickness(0) },

                new TextBlock { Text = Tr("Built with"), Style = heading, Margin = new Thickness(0, 12, 0, 0) },
            },
        };
        foreach (var (title, use, licence, url) in Credits())
        {
            page.Children.Add(new StackPanel
            {
                Spacing = 0,
                Children =
                {
                    new HyperlinkButton { Content = title, NavigateUri = new Uri(url), Padding = new Thickness(0) },
                    new TextBlock { Text = use, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = Tr("Licence: {0}", licence), Foreground = secondary, TextWrapping = TextWrapping.Wrap },
                },
            });
        }
        page.Children.Add(new TextBlock { Text = Tr("Music"), Style = heading, Margin = new Thickness(0, 12, 0, 0) });
        page.Children.Add(new TextBlock
        {
            Text = Tr("The slideshow’s built-in music: songs made with Google’s Lyria music model (AI-generated, with an inaudible watermark) and public-domain songs."),
            TextWrapping = TextWrapping.Wrap,
        });
        var songs = ViewModel.MusicSource.Tracks.Where(t => t.IsBuiltIn).ToList();
        var lyriaCount = songs.Count(t => t.Source == MusicSources.Lyria && !t.Pending && ViewModel.MusicSource.PathOf(t) is not null);
        page.Children.Add(new TextBlock
        {
            Text = Tr("{0} songs generated with Google Lyria, free to use in this app.", lyriaCount),
            Foreground = secondary,
            TextWrapping = TextWrapping.Wrap,
        });
        foreach (var song in songs.Where(t => t.Source == MusicSources.PublicDomain))
        {
            page.Children.Add(new StackPanel
            {
                Spacing = 0,
                Children =
                {
                    new TextBlock { Text = $"{song.Title}, {song.Composer}", TextWrapping = TextWrapping.Wrap },
                    new TextBlock
                    {
                        Text = song.Pending ? Tr("Not played: the licence is still being checked.") : Tr("Licence: {0}", song.Licence),
                        Foreground = secondary,
                        TextWrapping = TextWrapping.Wrap,
                    },
                },
            });
        }
        page.Children.Add(new TextBlock
        {
            Text = Tr("The AI models are downloaded from their makers the first time they are needed, and run only on this PC."),
            Foreground = secondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
        });

        return new ScrollViewer { Content = page, MaxHeight = 480, Padding = new Thickness(0, 0, 12, 0), Visibility = Visibility.Collapsed };
    }

    /// <summary>How much memory the app uses as Settings opens, and what for (Lasse 2027-01-02: 4 GB, and no way to see why).</summary>
    private TextBlock MemoryLine(Brush secondary)
    {
        var line = new TextBlock { Foreground = secondary, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        _ = FillAsync();
        return line;

        async Task FillAsync()
        {
            try
            {
                var use = await ViewModel.MemoryReportAsync();
                static long Mb(long bytes) => bytes / (1024 * 1024);
                line.Text = Tr("Memory in use: {0:N0} MB. The app: {1:N0} MB, of which pictures: {2:N0} MB. Maps, slideshow pages and other helpers: {3:N0} MB. AI models loaded: {4}.",
                    Mb(use.Total), Mb(use.App.PrivateBytes), Mb(use.PictureBytes), Mb(use.HelperBytes), use.Models.Count);
            }
            catch (Exception ex)
            {
                App.Trace("memory line: " + ex.Message); // only for information
            }
        }
    }
}
