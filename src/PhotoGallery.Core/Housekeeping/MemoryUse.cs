using System.Diagnostics;
using System.Globalization;

namespace PhotoGallery.Core.Housekeeping;

/// <summary>
/// How much memory the app uses right now, for a line in activity.log: what Task Manager shows (private), what is
/// in the RAM now (working set), and the part .NET itself holds. Lets Lasse's logs show where the memory goes.
/// </summary>
public readonly record struct MemoryUse(long PrivateBytes, long WorkingSet, long Managed)
{
    public static MemoryUse Now()
    {
        using var process = Process.GetCurrentProcess();
        return new MemoryUse(process.PrivateMemorySize64, process.WorkingSet64, GC.GetTotalMemory(false));
    }

    /// <summary>An amount of memory in megabytes, as the log writes it.</summary>
    public static string Mb(long bytes) => (bytes / (1024.0 * 1024)).ToString("N0", CultureInfo.InvariantCulture);

    public override string ToString() =>
        $"{Mb(PrivateBytes)} MB private, {Mb(WorkingSet)} MB in RAM, {Mb(Managed)} MB .NET";
}
