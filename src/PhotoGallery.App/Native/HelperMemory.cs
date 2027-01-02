using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PhotoGallery.App.Native;

/// <summary>
/// The memory of the processes the app started: the browsers behind the map, the 360° viewer and the slideshow's pages
/// (WebView2), and ExifTool. Task Manager counts them in the app's group, but the app's own figure leaves them out.
/// </summary>
internal static class HelperMemory
{
    private const uint SnapProcess = 0x2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint Id;
        public nint HeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string File;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
    private static extern bool Process32First(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
    private static extern bool Process32Next(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    /// <summary>How many helper processes run now and their private memory together. Call it off the UI thread.</summary>
    public static (int Count, long PrivateBytes) Now()
    {
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot is 0 or -1)
            return (0, 0);
        var parents = new List<(uint Id, uint Parent)>();
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var more = Process32First(snapshot, ref entry); more; more = Process32Next(snapshot, ref entry))
                parents.Add((entry.Id, entry.ParentId));
        }
        finally
        {
            CloseHandle(snapshot);
        }

        var children = parents.ToLookup(p => p.Parent, p => p.Id);
        var seen = new HashSet<uint> { (uint)Environment.ProcessId };
        var waiting = new Queue<uint>(seen);
        using var self = Process.GetCurrentProcess();
        var (count, bytes) = (0, 0L);
        while (waiting.TryDequeue(out var parent))
        {
            foreach (var id in children[parent])
            {
                if (!seen.Add(id))
                    continue;
                try
                {
                    using var process = Process.GetProcessById((int)id);
                    if (process.StartTime < self.StartTime)
                        continue; // an old process whose parent's number the app happens to have now
                    bytes += process.PrivateMemorySize64;
                    count++;
                    waiting.Enqueue(id);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Gone meanwhile, or not ours to look at.
                }
            }
        }
        return (count, bytes);
    }
}
