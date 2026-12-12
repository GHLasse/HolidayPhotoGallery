using System.Diagnostics;
using System.Text;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.Core.ExifTool;

/// <summary>
/// Long-running ExifTool processes in "-stay_open" mode. Starting ExifTool costs far more than running a command,
/// so the whole app shares them and sends each one command at a time. There is one process to begin with; when
/// all are busy and the instance may use more lanes, another one is started (Lasse 2026-12-07: saving 1,000
/// ratings or dates no longer waits behind the index, and the app's own reads don't wait behind a big save).
/// When a process dies (Perl ends itself with "Out of memory!" when another app has taken the memory)
/// or stops answering, the next command starts a new one, so the app recovers once memory is back
/// instead of every later read and save failing or waiting for ever.
/// </summary>
public sealed class ExifToolProcess : IAsyncDisposable, IDisposable
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    // One ExifTool process and what it is doing.
    private sealed class Lane
    {
        public Process? Process;
        public bool Broken; // the last command was cut off: the process's output can't be trusted any more
        public bool InUse;
    }

    private readonly ProcessStartInfo _startInfo;
    private readonly Lane[] _lanes;
    private readonly SemaphoreSlim _free;
    private readonly Lock _pick = new();
    private int _nextId;
    private int _restarts;
    private bool _disposed;

    /// <summary>
    /// How many ExifTool processes suit this PC: one more than half its cores, at least two (so a big save leaves one for the
    /// app's own reads) and at most four.
    /// </summary>
    public static int DefaultLanes => Math.Clamp(Environment.ProcessorCount / 2 + 1, 2, 4);

    /// <summary>How many commands can run at the same time, each in its own process.</summary>
    public int Lanes => _lanes.Length;

    /// <summary>
    /// How long a command may go without ExifTool writing a single line before it counts as stuck. Long batches
    /// write a line per file, so only a process that hangs comes near it.
    /// </summary>
    public TimeSpan SilenceTimeout { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>How often a process had to be started again.</summary>
    public int Restarts => Volatile.Read(ref _restarts);

    /// <summary>Says what went wrong and that ExifTool is started again, for the app's activity log.</summary>
    public event Action<string>? Trouble;

    /// <param name="exifToolPath">The ExifTool program.</param>
    /// <param name="lanes">How many processes may run commands side by side (more are only started when needed).</param>
    public ExifToolProcess(string exifToolPath, int lanes = 1)
    {
        _startInfo = new ProcessStartInfo
        {
            FileName = exifToolPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
        };
        // The config must come first; it teaches ExifTool the app's own XMP fields.
        _startInfo.ArgumentList.Add("-config");
        _startInfo.ArgumentList.Add(AppNamespace.WriteConfig());
        _startInfo.ArgumentList.Add("-stay_open");
        _startInfo.ArgumentList.Add("True");
        _startInfo.ArgumentList.Add("-@");
        _startInfo.ArgumentList.Add("-");

        _lanes = new Lane[Math.Max(1, lanes)];
        for (var i = 0; i < _lanes.Length; i++)
            _lanes[i] = new Lane();
        _free = new SemaphoreSlim(_lanes.Length, _lanes.Length);
        // The first process starts now, so a missing or broken ExifTool shows at once.
        _lanes[0].Process = Start();
    }

    private Process Start() =>
        Process.Start(_startInfo) ?? throw new ExifToolException(Tr("Could not start ExifTool at {0}.", _startInfo.FileName));

    public static ExifToolProcess? TryStart(int lanes = 1)
    {
        var path = ExifToolLocator.Find();
        return path is null ? null : new ExifToolProcess(path, lanes);
    }

    /// <summary>
    /// Runs one ExifTool command. Each argument is passed as its own line, so values may contain
    /// spaces, quotes, non-ASCII text and line breaks.
    /// </summary>
    public async Task<ExifToolResult> RunAsync(IEnumerable<string> args, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _free.WaitAsync(cancellationToken).ConfigureAwait(false);
        Lane lane;
        lock (_pick)
        {
            // A process already running first; a new one only when all running ones are busy.
            lane = _lanes.FirstOrDefault(l => !l.InUse && l.Process is not null) ?? _lanes.First(l => !l.InUse);
            lane.InUse = true;
        }
        try
        {
            EnsureRunning(lane);
            var process = lane.Process!;

            var id = Interlocked.Increment(ref _nextId);
            var stdoutMarker = $"{{ready{id}}}";
            var stderrMarker = $"{{readyerr{id}}}";

            var sb = new StringBuilder();
            // Treat file names as UTF-8 so paths with umlauts and other non-ASCII characters work on Windows.
            sb.Append("-charset\nfilename=utf8\n");
            foreach (var arg in args)
                sb.Append(EncodeArgument(arg)).Append('\n');
            sb.Append("-echo4\n").Append(stderrMarker).Append('\n');
            sb.Append("-execute").Append(id).Append('\n');

            // From here on the command must be read to completion even if the caller cancels, or the next command
            // would read this one's output; if it can't be (the process died or hangs), the process is replaced.
            lane.Broken = true;
            using var silence = new CancellationTokenSource(SilenceTimeout);
            try
            {
                await process.StandardInput.WriteAsync(sb.ToString()).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(silence.Token).ConfigureAwait(false);

                // Read both streams to their markers concurrently so neither pipe can fill up and block ExifTool.
                var stdoutTask = ReadUntilAsync(process.StandardOutput, stdoutMarker, silence);
                var stderrTask = ReadUntilAsync(process.StandardError, stderrMarker, silence);
                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);

                lane.Broken = false;
                return new ExifToolResult(stdoutTask.Result, stderrTask.Result);
            }
            catch (OperationCanceledException) when (silence.IsCancellationRequested)
            {
                Kill(process);
                var message = Tr("ExifTool stopped answering, so it is started again.");
                Trouble?.Invoke($"{message} ({SilenceTimeout.TotalSeconds:0} s without output)");
                throw new ExifToolException(message);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The pipe broke: the process ended in the middle of the command.
                Trouble?.Invoke($"ExifTool ended during a command: {ex.Message}");
                throw new ExifToolException(Tr("ExifTool closed its output unexpectedly."));
            }
        }
        finally
        {
            lock (_pick)
                lane.InUse = false;
            _free.Release();
        }
    }

    // A lane without a process gets one; a process that ended, or whose last command was cut off, is replaced.
    private void EnsureRunning(Lane lane)
    {
        if (lane.Process is null)
        {
            try
            {
                lane.Process = Start();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or OutOfMemoryException)
            {
                throw new ExifToolException(Tr("Could not start ExifTool at {0}.", _startInfo.FileName) + " " + ex.Message);
            }
            return;
        }

        bool exited;
        try
        {
            exited = lane.Process.HasExited;
        }
        catch (InvalidOperationException)
        {
            exited = true;
        }
        if (!exited && !lane.Broken)
            return;

        Trouble?.Invoke(exited ? $"ExifTool had ended (code {SafeExitCode(lane.Process)}); starting it again." : "ExifTool's last command was cut off; starting it again.");
        Kill(lane.Process);
        lane.Process.Dispose();
        try
        {
            lane.Process = Start();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or OutOfMemoryException)
        {
            // Tried again with the next command; until then the lane has no process.
            lane.Process = null;
            throw new ExifToolException(Tr("Could not start ExifTool at {0}.", _startInfo.FileName) + " " + ex.Message);
        }
        lane.Broken = false;
        Interlocked.Increment(ref _restarts);
    }

    private static string SafeExitCode(Process process)
    {
        try
        {
            return process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (InvalidOperationException)
        {
            return "?";
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Already gone.
        }
    }

    /// <summary>For tests: ends the processes as if they had died, e.g. of a lack of memory.</summary>
    internal void KillForTest()
    {
        foreach (var process in _lanes.Select(l => l.Process).OfType<Process>())
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }
    }

    /// <summary>For tests: how many processes have been started so far.</summary>
    internal int StartedForTest => _lanes.Count(l => l.Process is not null);

    // ExifTool argument files are line based. A line starting with "#[CSTR]" is read as a C string,
    // which lets a value carry line breaks and backslashes safely.
    internal static string EncodeArgument(string arg)
    {
        if (arg.IndexOfAny(['\n', '\r', '\\', '\t']) < 0 && !arg.StartsWith('#'))
            return arg;

        var sb = new StringBuilder("#[CSTR]");
        foreach (var c in arg)
        {
            sb.Append(c switch
            {
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => c.ToString(),
            });
        }
        return sb.ToString();
    }

    // Every line ExifTool writes shows it is still working, so the silence timer starts again.
    private async Task<string> ReadUntilAsync(StreamReader reader, string marker, CancellationTokenSource silence)
    {
        var sb = new StringBuilder();
        while (true)
        {
            var line = await reader.ReadLineAsync(silence.Token).ConfigureAwait(false)
                ?? throw new IOException("end of output");
            silence.CancelAfter(SilenceTimeout);
            var trimmed = line.TrimEnd();
            if (trimmed == marker)
                return sb.ToString();
            // Raw output (-b) doesn't end in a line break, so the marker can come right after its last text, e.g.
            // a cut-off XMP packet: without this the command waited for a marker line that never came.
            if (trimmed.EndsWith(marker, StringComparison.Ordinal))
                return sb.Append(trimmed[..^marker.Length]).ToString();
            sb.Append(line).Append('\n');
        }
    }

    /// <summary>
    /// Stops ExifTool synchronously, for when the app is closing and cannot wait for async work:
    /// asks each process to quit, and kills it (with its Perl child process) if it has not exited within two seconds.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        foreach (var process in _lanes.Select(l => l.Process).OfType<Process>())
        {
            try
            {
                if (!process.HasExited)
                {
                    process.StandardInput.Write("-stay_open\nFalse\n");
                    process.StandardInput.Flush();
                    process.StandardInput.Close();
                    if (!process.WaitForExit(2000))
                        process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // The process is already gone.
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        foreach (var process in _lanes.Select(l => l.Process).OfType<Process>())
        {
            try
            {
                if (!process.HasExited)
                {
                    await process.StandardInput.WriteAsync("-stay_open\nFalse\n").ConfigureAwait(false);
                    await process.StandardInput.FlushAsync().ConfigureAwait(false);
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try
                    {
                        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                // The process is already gone.
            }
            finally
            {
                process.Dispose();
            }
        }
        _free.Dispose();
    }
}

public sealed record ExifToolResult(string Output, string Errors)
{
    public IEnumerable<string> ErrorLines =>
        Errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
              .Where(l => l.StartsWith("Error", StringComparison.OrdinalIgnoreCase));
}
