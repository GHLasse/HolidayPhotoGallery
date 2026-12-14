using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using PhotoGallery.Core.Library;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

/// <summary>
/// Plane travel animation, proof of concept (map travel animations, step 1): Assets/travel/travel.html draws a globe
/// with a flight arc and a plane in a WebView2 (MapLibre GL JS for the globe and camera, three.js for the plane).
/// For now it is a preview in a dialog (Ctrl+K "Preview plane animation") that flies Amsterdam to Shanghai; the
/// slideshow, Discover and video export will drive the same page from Core's leg planner later.
/// </summary>
public sealed partial class MainWindow
{
    private const string TravelPageHost = "travel.photogallery.local";

    private async void PreviewTravelAnimation()
    {
        var web = new WebView2 { Width = 960, Height = 540, DefaultBackgroundColor = Microsoft.UI.Colors.Transparent };
        try
        {
            // The browser's data with the app's other data, as for the map (MapPanel).
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(LibrarySettings.DefaultDataFolder, "WebView2"),
                                                                                  new CoreWebView2EnvironmentOptions());
            await web.EnsureCoreWebView2Async(environment);
            var core = web.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping(TravelPageHost, Path.Combine(AppContext.BaseDirectory, "Assets", "travel"), CoreWebView2HostResourceAccessKind.Allow);
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.WebMessageReceived += (_, args) =>
            {
                if (args.WebMessageAsJson.Contains("\"error\"", StringComparison.Ordinal))
                    App.Trace("travel animation: " + args.WebMessageAsJson);
            };
            web.Source = new Uri($"https://{TravelPageHost}/travel.html?lang={Uri.EscapeDataString(PhotoGallery.Core.Localization.Strings.Language)}&theme={Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(TravelTheme()))}");

            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = Tr("Plane travel animation (preview)"),
                Content = web,
                CloseButtonText = Tr("Close"),
                DefaultButton = ContentDialogButton.Close,
            };
            await dialog.ShowThemedAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Trace("travel animation preview: " + ex.Message);
            ViewModel.Warn(Tr("The animation could not be shown: {0}", ex.Message));
        }
        finally
        {
            web.Close();
        }
    }
}
