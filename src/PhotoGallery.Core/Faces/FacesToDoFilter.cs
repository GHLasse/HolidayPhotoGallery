using PhotoGallery.Core.Settings;
using PhotoGallery.Core.Library;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.Core.Faces;

/// <summary>
/// The faces choice under Still to do. What is left to do depends on Find people automatically (Settings › App)
/// (Lasse, 2026-12-11): with it on, every new photo gets looked at for faces by itself, so what is left is naming
/// them ("Faces without a name"). With it off, faces are only found when asked, so the useful list is the photos
/// not looked at for faces yet, to find people in them.
/// </summary>
public static class FacesToDoFilter
{
    /// <summary>The query with the filter applied, when it is on.</summary>
    public static PhotoQuery Apply(PhotoQuery query, bool on, bool findPeopleAutomatically) =>
        !on ? query
        : findPeopleAutomatically ? query with { WithUnnamedFaces = true }
        : query with { NotFaceScanned = true };

    /// <summary>The name in the Still to do menu.</summary>
    public static string Label(bool findPeopleAutomatically) =>
        findPeopleAutomatically ? Tr("Faces without a name") : Tr("Photos not looked at for faces yet");

    /// <summary>The menu entry's tooltip.</summary>
    public static string Tip(bool findPeopleAutomatically) =>
        findPeopleAutomatically
            ? Tr("Photos with a face that has no name yet, even when others on them are named. Photos without faces and hidden faces don’t count.")
            : Tr("Photos nobody has looked at for faces yet, to find the people in them. Looking for people in new photos by itself is off in Settings › {0}.", Tr(SettingsCatalog.PageNameOf(SettingId.FindPeople)));

    /// <summary>The filter badge's short text.</summary>
    public static string Badge(bool findPeopleAutomatically) =>
        findPeopleAutomatically ? Tr("Unnamed faces") : Tr("Not looked at for faces");

    /// <summary>The filter badge's tooltip.</summary>
    public static string BadgeTip(bool findPeopleAutomatically) =>
        findPeopleAutomatically ? Tr("Showing photos with a face that has no name yet") : Tr("Showing photos not looked at for faces yet");

    /// <summary>The badge's close button text.</summary>
    public static string StopText(bool findPeopleAutomatically) =>
        findPeopleAutomatically ? Tr("Stop filtering by unnamed faces") : Tr("Stop filtering by photos not looked at for faces");
}
