namespace PhotoGallery.Core.Albums;

/// <summary>
/// "New album from selection": a new subfolder for the selected photos that is an album straight away. Works out a
/// folder name Windows accepts from the name typed, picks a free one, and tidies the folder away again when the move
/// is undone.
/// </summary>
public static class NewAlbum
{
    /// <summary>Longest folder name made from a typed name, so deep library paths stay within Windows' limits.</summary>
    public const int MaxFolderName = 80;

    private static readonly HashSet<char> Invalid =
        [.. Path.GetInvalidFileNameChars(), '<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    // Names Windows keeps for devices, with or without an extension.
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// The folder name for an album name: characters Windows does not allow in names are left out, and so are
    /// dots and spaces at the end. A name that starts with a dot would make a hidden folder, so those dots go too;
    /// a device name such as "CON" gets " album" added. Empty when nothing usable is left.
    /// </summary>
    public static string FolderName(string? name)
    {
        var kept = new string((name ?? "").Where(c => !Invalid.Contains(c) && !char.IsControl(c)).ToArray())
            .Trim().TrimStart('.').Trim();
        if (kept.Length > MaxFolderName)
            kept = kept[..MaxFolderName];
        kept = kept.TrimEnd('.', ' ');
        if (kept.Length > 0 && Reserved.Contains(kept.Split('.')[0].TrimEnd()))
            kept += " album";
        return kept;
    }

    /// <summary>
    /// The path the new album's folder gets in <paramref name="parent"/>: the folder name, or "name (2)" and so on
    /// when a folder or file of that name is already there. Null when the name holds nothing usable.
    /// </summary>
    public static string? FreeFolder(string parent, string? name)
    {
        var folderName = FolderName(name);
        if (folderName.Length == 0)
            return null;
        var target = Path.Combine(parent, folderName);
        for (var n = 2; Directory.Exists(target) || File.Exists(target); n++)
            target = Path.Combine(parent, $"{folderName} ({n})");
        return target;
    }

    /// <summary>
    /// Makes the album's folder in <paramref name="parent"/> and its album file, and returns the folder. The typed
    /// name is kept as the album's name when the folder had to be called differently (a ":" left out, " (2)" added).
    /// </summary>
    public static string Create(string parent, string name)
    {
        var folder = FreeFolder(parent, name) ?? throw new ArgumentException("The album needs a name.", nameof(name));
        Directory.CreateDirectory(folder);
        var typed = name.Trim();
        AlbumFile.Write(folder, new AlbumInfo { Name = typed == Path.GetFileName(folder) ? null : typed });
        return folder;
    }

    /// <summary>
    /// After an undo: removes the album's folder when all that is left in it is the album file and empty folders
    /// (the edit backups' folder once its backups went back). Anything else in it, and the folder stays.
    /// Returns whether it was removed.
    /// </summary>
    public static bool RemoveIfEmpty(string folder)
    {
        if (!Directory.Exists(folder) || !OnlyAlbumFileLeft(folder, top: true))
            return false;
        try
        {
            AlbumFile.Remove(folder);
            Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool OnlyAlbumFileLeft(string folder, bool top)
    {
        foreach (var file in Directory.EnumerateFiles(folder))
            if (!(top && string.Equals(Path.GetFileName(file), AlbumFile.FileName, StringComparison.OrdinalIgnoreCase)))
                return false;
        return Directory.EnumerateDirectories(folder).All(d => OnlyAlbumFileLeft(d, top: false));
    }
}
