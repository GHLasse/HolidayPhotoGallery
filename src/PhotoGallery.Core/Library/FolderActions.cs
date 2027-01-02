using PhotoGallery.Core.Albums;
using PhotoGallery.Core.Cloud;

namespace PhotoGallery.Core.Library;

/// <summary>What is wrong with a name typed for a folder.</summary>
public enum FolderNameProblem { None, Empty, NotAllowed, Taken }

/// <summary>What a folder holds, for the warning before it goes to the Recycle Bin.</summary>
public sealed record FolderContent(int Photos, int Videos, int OtherFiles, int Folders);

/// <summary>New folder, Rename and Delete of the folder tree. Everything the app keeps about photos in hidden files travels inside the folder.</summary>
public static class FolderActions
{
    // Files the app or Windows keeps for itself, and the sidecars that belong to a photo: not "other files" to anyone.
    private static readonly HashSet<string> OwnFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        AlbumFile.FileName, PrivateMarks.FileName, UploadFile.FileName, "desktop.ini", "Thumbs.db",
    };

    /// <summary>
    /// Whether a folder in <paramref name="parent"/> can get <paramref name="name"/>. <paramref name="current"/> is
    /// the folder being renamed (its own name, in other letter case too, is not taken).
    /// </summary>
    public static FolderNameProblem CheckName(string parent, string name, string? current = null)
    {
        name = name.Trim();
        if (name.Length == 0)
            return FolderNameProblem.Empty;
        // A leading dot would hide the folder from the library; anything NewAlbum.FolderName changes Windows refuses.
        if (name.StartsWith('.') || LibraryWalk.IsSkippedFolderName(name) || NewAlbum.FolderName(name) != name)
            return FolderNameProblem.NotAllowed;
        var target = Path.Combine(parent, name);
        if (current is not null && Same(target, current))
            return FolderNameProblem.None;
        return Directory.Exists(target) || File.Exists(target) ? FolderNameProblem.Taken : FolderNameProblem.None;
    }

    public static string Create(string parent, string name)
    {
        var target = Path.Combine(parent, name.Trim());
        if (CheckName(parent, name) != FolderNameProblem.None)
            throw new IOException("The folder name can't be used.");
        Directory.CreateDirectory(target);
        return target;
    }

    /// <summary>Renames the folder on disk and returns its new path.</summary>
    public static string Rename(string folder, string name)
    {
        var parent = Path.GetDirectoryName(folder) ?? throw new IOException("A drive can't be renamed.");
        var target = Path.Combine(parent, name.Trim());
        if (CheckName(parent, name, folder) != FolderNameProblem.None)
            throw new IOException("The folder name can't be used.");
        Move(folder, target);
        return target;
    }

    /// <summary>Moves a folder; Windows refuses the same name in other letter case, so that goes through a temporary name.</summary>
    public static void Move(string from, string to)
    {
        if (!Same(from, to))
        {
            Directory.Move(from, to);
            return;
        }
        var temp = from + ".renaming-" + Guid.NewGuid().ToString("N")[..8];
        Directory.Move(from, temp);
        Directory.Move(temp, to);
    }

    /// <summary>Counts what is in the folder and below, hidden files included. Earlier versions of edited photos don't count.</summary>
    public static FolderContent Count(string folder)
    {
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        int photos = 0, videos = 0, others = 0, folders = 0;
        var pending = new Stack<string>([folder]);
        while (pending.TryPop(out var current))
        {
            foreach (var sub in Directory.EnumerateDirectories(current, "*", options))
            {
                if (string.Equals(Path.GetFileName(sub), Editing.EditHistory.FolderName, StringComparison.OrdinalIgnoreCase))
                    continue;
                folders++;
                pending.Push(sub);
            }
            foreach (var file in Directory.EnumerateFiles(current, "*", options))
            {
                if (SupportedFormats.IsImage(file))
                    photos++;
                else if (SupportedFormats.IsVideo(file))
                    videos++;
                else if (!OwnFiles.Contains(Path.GetFileName(file)) &&
                         Path.GetExtension(file).ToLowerInvariant() is not (".xmp" or ".aae"))
                    others++;
            }
        }
        return new FolderContent(photos, videos, others, folders);
    }

    /// <summary>True when <paramref name="path"/> is the folder or lies anywhere below it.</summary>
    public static bool IsSameOrUnder(string path, string folder)
    {
        var root = folder.TrimEnd(Path.DirectorySeparatorChar);
        return Same(path.TrimEnd(Path.DirectorySeparatorChar), root) ||
               path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The path after the folder <paramref name="from"/> became <paramref name="to"/>; other paths stay.</summary>
    public static string Moved(string path, string from, string to) =>
        IsSameOrUnder(path, from) ? to.TrimEnd(Path.DirectorySeparatorChar) + path[from.TrimEnd(Path.DirectorySeparatorChar).Length..] : path;

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
