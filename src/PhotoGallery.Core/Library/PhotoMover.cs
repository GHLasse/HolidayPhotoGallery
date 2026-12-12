using PhotoGallery.Core.Cloud;
using PhotoGallery.Core.Editing;

namespace PhotoGallery.Core.Library;

/// <summary>
/// Moves or copies photos into another folder, as dragging them onto a folder or album does. Their edit
/// backups go with them, and a moved photo keeps its cloud marks.
/// </summary>
public static class PhotoMover
{
    /// <summary>Moves or copies the photo into the folder and returns its new path; a name already taken there gets " (2)" and so on.</summary>
    public static string Transfer(string path, string folder, bool copy) => TransferTo(path, FreeName(folder, Path.GetFileName(path)), copy);

    /// <summary>
    /// "Make a copy" (E-5): duplicates the photo unedited next to it as "name (copy).ext", then "name (copy 2).ext" and so
    /// on, with its details, edit backups, sidecar and Live Photo video. Returns the copy's path.
    /// </summary>
    public static string MakeCopy(string path) => TransferTo(path, LabelledName(path, "copy", Path.GetExtension(path)), copy: true);

    /// <summary>
    /// A free name next to the photo with a label in brackets: "name (label).ext", then "name (label 2).ext" and so on,
    /// so no file is ever overwritten. A Live Photo's video under the new name must be free too.
    /// </summary>
    public static string LabelledName(string path, string label, string extension)
    {
        var folder = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        var video = SupportedFormats.CompanionVideoOf(path) is { } v ? Path.GetExtension(v) : null;
        for (var n = 1; ; n++)
        {
            var candidate = Path.Combine(folder, n == 1 ? $"{name} ({label}){extension}" : $"{name} ({label} {n}){extension}");
            if (!File.Exists(candidate) && (video is null || !File.Exists(Path.ChangeExtension(candidate, video))))
                return candidate;
        }
    }

    private static string TransferTo(string path, string target, bool copy)
    {
        // Sidecar files (IMG_1.jpg.xmp, IMG_1.xmp, IMG_1.aae) go along, found before the photo leaves its folder.
        var companion = SupportedFormats.CompanionVideoOf(path);
        var sidecars = Sidecars(path).Where(s => !string.Equals(s.Path, companion, StringComparison.OrdinalIgnoreCase)).ToList();
        if (copy)
        {
            // A copy is a new file to Windows: it keeps the photo's creation date (D-4), as a move does.
            File.Copy(path, target);
            FileDates.KeepCreated(target, path);
        }
        else
            File.Move(path, target);
        EditHistory.Transfer(path, target, copy);
        // A video's details in its sidecar go along, and so do a photo's sidecars from other apps; one already
        // there under the new name is never overwritten.
        foreach (var (sidecar, final) in sidecars)
        {
            var sidecarTarget = final(target);
            if (!File.Exists(sidecar) || File.Exists(sidecarTarget))
                continue;
            if (copy)
                File.Copy(sidecar, sidecarTarget);
            else
                File.Move(sidecar, sidecarTarget);
        }
        // A Live Photo's video goes with its photo, under the photo's new name.
        if (companion is { } video)
        {
            var videoTarget = Path.ChangeExtension(target, Path.GetExtension(video));
            if (!File.Exists(videoTarget))
            {
                if (copy)
                {
                    File.Copy(video, videoTarget);
                    FileDates.KeepCreated(videoTarget, video);
                }
                else
                    File.Move(video, videoTarget);
            }
        }
        if (!copy)
        {
            UploadFile.Carry(path, target);
            PrivateMarks.FollowFile(path, target);
        }
        return target;
    }

    /// <summary>
    /// Renames photos in their folders (F-2). Each one takes along its edit backups, cloud marks, sidecar files
    /// (IMG_1.xmp, IMG_1.jpg.xmp, IMG_1.aae), its place as album cover and its index entry with its faces. Goes
    /// through temporary names first, so photos can swap names. Returns the renames that happened, old path to new;
    /// <paramref name="failed"/> gets the photos that could not be renamed and why.
    /// </summary>
    public static List<(IndexedPhoto Photo, string NewPath)> Rename(IReadOnlyList<(IndexedPhoto Photo, string NewName)> plan, PhotoIndex index,
                                                                    List<string> failed)
    {
        var steps = new List<(IndexedPhoto Photo, string Temp, string Target, List<(string Temp, Func<string, string> Final)> Sidecars)>();
        foreach (var (photo, newName) in plan)
        {
            var target = Path.Combine(Path.GetDirectoryName(photo.Path)!, newName);
            if (string.Equals(target, photo.Path, StringComparison.Ordinal))
                continue;
            var temp = photo.Path + ".renaming-" + Guid.NewGuid().ToString("N")[..8];
            try
            {
                MoveWithEverything(photo.Path, temp, index, photo);
                // The sidecars step aside too, so photos swapping names don't take each other's.
                var sidecars = new List<(string, Func<string, string>)>();
                foreach (var (sidecar, final) in Sidecars(photo.Path))
                {
                    var aside = temp + ".sidecar" + sidecars.Count;
                    File.Move(sidecar, aside);
                    sidecars.Add((aside, final));
                }
                steps.Add((photo, temp, target, sidecars));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add($"{photo.FileName}: {ex.Message}");
            }
        }
        var done = new List<(IndexedPhoto, string)>();
        foreach (var (photo, temp, target, sidecars) in steps)
        {
            var landed = photo.Path;
            try
            {
                if (File.Exists(target) && !string.Equals(target, photo.Path, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"{Path.GetFileName(target)} exists");
                MoveWithEverything(temp, target, index, photo.MovedTo(temp));
                landed = target;
                done.Add((photo, target));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Back to its own name rather than left with the temporary one.
                try
                {
                    MoveWithEverything(temp, photo.Path, index, photo.MovedTo(temp));
                }
                catch (Exception again) when (again is IOException or UnauthorizedAccessException)
                {
                    landed = temp;
                }
                failed.Add($"{photo.FileName}: {ex.Message}");
            }
            foreach (var (aside, final) in sidecars)
            {
                var to = final(landed);
                try
                {
                    File.Move(aside, File.Exists(to) ? aside[..aside.LastIndexOf(".sidecar", StringComparison.Ordinal)] + Path.GetExtension(to) : to);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        return done;
    }

    private static readonly string[] SidecarExtensions = [".xmp", ".aae"];

    /// <summary>
    /// The photo's sidecar files and where each goes for the photo's new path: IMG_1.jpg.xmp belongs to it alone,
    /// IMG_1.xmp and IMG_1.aae only when no other file is called IMG_1 (a RAW and JPEG pair shares them). A Live
    /// Photo's video (IMG_1.MOV next to IMG_1.HEIC) goes with the photo too.
    /// </summary>
    private static List<(string Path, Func<string, string> Final)> Sidecars(string photo)
    {
        var found = new List<(string, Func<string, string>)>();
        var folder = Path.GetDirectoryName(photo)!;
        var stem = Path.GetFileNameWithoutExtension(photo);
        var pair = Directory.EnumerateFiles(folder, stem + ".*")
            .Any(f => !string.Equals(f, photo, StringComparison.OrdinalIgnoreCase) &&
                      Path.GetFileNameWithoutExtension(f).Equals(stem, StringComparison.OrdinalIgnoreCase) &&
                      !SidecarExtensions.Any(s => f.EndsWith(s, StringComparison.OrdinalIgnoreCase)) &&
                      !(SupportedFormats.IsImage(photo) && SupportedFormats.IsVideo(f)) &&
                      !f.Contains(".renaming-", StringComparison.Ordinal));
        if (SupportedFormats.CompanionVideoOf(photo) is { } video)
        {
            var ext = Path.GetExtension(video);
            found.Add((video, newPath => Path.ChangeExtension(newPath, ext)));
        }
        foreach (var ext in SidecarExtensions)
        {
            var own = photo + ext;
            if (File.Exists(own))
                found.Add((own, newPath => newPath + ext));
            var shared = Path.Combine(folder, stem + ext);
            if (!pair && File.Exists(shared))
                found.Add((shared, newPath => Path.Combine(Path.GetDirectoryName(newPath)!, Path.GetFileNameWithoutExtension(newPath) + ext)));
        }
        return found;
    }

    private static void MoveWithEverything(string from, string to, PhotoIndex index, IndexedPhoto photo)
    {
        File.Move(from, to);
        EditHistory.Transfer(from, to, copy: false);
        UploadFile.Carry(from, to);
        PrivateMarks.FollowFile(from, to);
        index.Move(photo, to);
        Albums.AlbumFile.FollowCover(from, to);
    }

    public static bool IsIn(string path, string folder) =>
        string.Equals(Path.GetFullPath(Path.GetDirectoryName(path)!), Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar),
                      StringComparison.OrdinalIgnoreCase);

    private static string FreeName(string folder, string name)
    {
        var target = Path.Combine(folder, name);
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var n = 2; File.Exists(target); n++)
            target = Path.Combine(folder, $"{stem} ({n}){ext}");
        return target;
    }
}
