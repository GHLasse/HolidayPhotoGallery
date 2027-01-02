using System.Collections.Concurrent;
using System.Security.Cryptography;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.Core;

/// <summary>A file of a machine-learning model: its name in the model folder, where it comes from, and optionally its SHA-256.</summary>
public sealed record ModelFile(string File, string Url, string? Sha256 = null);

/// <summary>Downloads model files that are too big to ship with the app into the app's data folder.</summary>
public static class ModelDownloader
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsInstalled(string folder, IEnumerable<ModelFile> files) =>
        files.All(f => File.Exists(Path.Combine(folder, f.File)));

    /// <summary>
    /// Downloads the files that are missing. Each goes to a ".part" file first, so an interrupted
    /// download is never mistaken for a finished one. Progress is reported as a fraction from 0 to 1
    /// of <paramref name="totalSize"/>.
    /// </summary>
    /// <exception cref="HttpRequestException">No connection, the server refused, or the file arrived incomplete or changed.</exception>
    public static async Task DownloadAsync(string folder, IEnumerable<ModelFile> files, long totalSize, IProgress<double>? progress = null,
                                           HttpMessageHandler? handler = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(folder);
        using var http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = Timeout.InfiniteTimeSpan;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("HolidayPhotoGallery/1.0 (+https://github.com/GHLasse/HolidayPhotoGallery)");

        var missing = files.Where(f => !File.Exists(Path.Combine(folder, f.File))).ToList();
        long done = 0;
        foreach (var model in missing)
        {
            var target = Path.Combine(folder, model.File);
            // One download of a file at a time: the background queue and a tool in use may want the same model.
            var gate = Gates.GetOrAdd(Path.GetFullPath(target), _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!File.Exists(target))
                    done = await DownloadFileAsync(http, model, target, done, totalSize, progress, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }
        progress?.Report(1);
    }

    // Fetches one file into "<name>.part" and moves it into place. An interrupted download keeps the part,
    // and the next attempt asks the server for the rest only.
    private static async Task<long> DownloadFileAsync(HttpClient http, ModelFile model, string target, long done,
        long totalSize, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var part = target + ".part";
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        using var request = new HttpRequestMessage(HttpMethod.Get, model.Url);
        if (have > 0)
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);

        using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            // The part is as long as the file or longer: start over.
            if (have > 0 && response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                File.Delete(part);
                return await DownloadFileAsync(http, model, target, done, totalSize, progress, cancellationToken).ConfigureAwait(false);
            }

            response.EnsureSuccessStatusCode();
            var range = response.Content.Headers.ContentRange;
            var resumed = have > 0 && response.StatusCode == System.Net.HttpStatusCode.PartialContent && range?.From == have;

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1 << 16];
            long length = 0;
            int read;
            if (resumed)
            {
                await using var earlier = File.OpenRead(part);
                while ((read = await earlier.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    length += read;
                }
                done += length;
            }

            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    hash.AppendData(buffer, 0, read);
                    length += read;
                    done += read;
                    progress?.Report(Math.Min(1, (double)done / totalSize));
                }
            }

            // A connection that drops can end the stream early without an error.
            var expected = resumed ? range!.Length : response.Content.Headers.ContentLength;
            if (expected is { } full && length != full)
                throw new HttpRequestException(Tr("The download of {0} stopped after {1:N0} of {2:N0} bytes.", model.File, length, full));
            if (model.Sha256 is { } sha && !Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(sha, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(part);
                throw new HttpRequestException(Tr("The download of {0} is not the expected file.", model.File));
            }
        }

        File.Move(part, target, overwrite: true);
        return done;
    }
}
