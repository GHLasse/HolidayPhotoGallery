using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Setup;

/// <summary>The online services the user said they use; the menus of the others are hidden.</summary>
public static class OnlineServices
{
    public const string GooglePhotos = "google-photos";
    public const string OneDrive = "onedrive";

    /// <summary>True when the service's menus are shown. Never asked (a settings file from before): all are.</summary>
    public static bool Uses(this LibrarySettings settings, string service) => settings.Services?.Contains(service) ?? true;
}
