using System.Net;
using System.Security.Cryptography;
using PhotoGallery.Core.Setup;

namespace PhotoGallery.Core.Tests;

public class ModelDownloadTests
{
    private static readonly byte[] Content = Enumerable.Range(0, 200_000).Select(i => (byte)(i % 251)).ToArray();

    private static ModelFile File1 => new("model.onnx", "https://example.invalid/model.onnx", Convert.ToHexString(SHA256.HashData(Content)));

    private sealed class RangeServer(byte[] content, bool ranges = true) : HttpMessageHandler
    {
        public List<long?> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var from = request.Headers.Range?.Ranges.First().From;
            Asked.Add(from);
            if (from is null || !ranges)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) });
            if (from >= content.Length)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));
            var rest = new ByteArrayContent(content[(int)from..]);
            rest.Headers.ContentRange = new(from.Value, content.Length - 1, content.Length);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = rest });
        }
    }

    private static async Task<(List<long?> Asked, byte[] Result)> DownloadOver(byte[] part, bool ranges = true)
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            System.IO.File.WriteAllBytes(Path.Combine(folder, "model.onnx.part"), part);
            var server = new RangeServer(Content, ranges);
            await ModelDownloader.DownloadAsync(folder, [File1], Content.Length, handler: server);
            return (server.Asked, System.IO.File.ReadAllBytes(Path.Combine(folder, "model.onnx")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_interrupted_file_is_continued_or_started_over(bool serverResumes)
    {
        var (asked, result) = await DownloadOver(Content[..70_000], serverResumes);

        Assert.Equal([70_000L], asked);
        Assert.Equal(Content, result);
    }

    [Fact]
    public async Task A_part_longer_than_the_file_is_thrown_away()
    {
        var (asked, result) = await DownloadOver(new byte[Content.Length + 5]);

        Assert.Equal([Content.Length + 5L, null], asked);
        Assert.Equal(Content, result);
    }

    [Fact]
    public async Task A_wrong_part_fails_once_and_the_next_try_succeeds()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var part = Path.Combine(folder, "model.onnx.part");
            System.IO.File.WriteAllBytes(part, new byte[100]);
            await Assert.ThrowsAsync<HttpRequestException>(() =>
                ModelDownloader.DownloadAsync(folder, [File1], Content.Length, handler: new RangeServer(Content)));
            Assert.False(System.IO.File.Exists(part));

            await ModelDownloader.DownloadAsync(folder, [File1], Content.Length, handler: new RangeServer(Content));

            Assert.Equal(Content, System.IO.File.ReadAllBytes(Path.Combine(folder, "model.onnx")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static ModelDownload Fake(string id, long size, List<string> fetched) => new(id, size,
        () => fetched.Contains(id),
        (_, _) =>
        {
            fetched.Add(id);
            return Task.CompletedTask;
        });

    [Fact]
    public async Task The_queue_fetches_smallest_first_and_skips_installed_models()
    {
        List<string> fetched = ["here"];
        var queue = new ModelDownloadQueue(() => false);
        queue.Add([Fake("big", 300, fetched), Fake("here", 5, fetched), Fake("small", 10, fetched), Fake("small", 10, fetched)]);

        Assert.Equal(310, queue.Remaining);
        Assert.True(await queue.RunAsync());

        Assert.Equal(["here", "small", "big"], fetched);
        Assert.Equal(1, queue.Progress);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public async Task The_queue_waits_on_a_metered_connection()
    {
        List<string> fetched = [];
        var checks = 0;
        var waits = 0;
        var queue = new ModelDownloadQueue(() => ++checks < 3, (_, _) =>
        {
            waits++;
            return Task.CompletedTask;
        });
        queue.Add([Fake("a", 1, fetched)]);

        Assert.True(await queue.RunAsync());

        Assert.Equal(2, waits);
        Assert.Equal(["a"], fetched);
    }

    [Fact]
    public async Task Stop_and_failure_keep_what_is_left()
    {
        List<string> fetched = [];
        ModelDownloadQueue queue = null!;
        queue = new ModelDownloadQueue(() => true, (_, cancel) =>
        {
            queue.Stop();
            return Task.FromCanceled(cancel);
        });
        queue.Add([Fake("a", 1, fetched)]);

        Assert.False(await queue.RunAsync());
        Assert.Equal(1, queue.Count);

        var offline = new ModelDownloadQueue(() => false);
        offline.Add([new("b", 2, () => false, (_, _) => throw new HttpRequestException("offline"))]);
        await Assert.ThrowsAsync<HttpRequestException>(() => offline.RunAsync());
        Assert.Equal(1, offline.Count);
        Assert.False(offline.IsRunning);
    }

    [Theory]
    [InlineData(AiLevel.Everything, false, 1638)]
    [InlineData(AiLevel.Everything, true, 1801)]
    [InlineData(AiLevel.Light, true, 39)]
    [InlineData(AiLevel.Off, true, 0)]
    public void The_plan_matches_the_sizes_the_guide_names(AiLevel level, bool ownMusic, int megabytes)
    {
        var plan = ModelPlan.For(level, ownMusic, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()));

        Assert.Equal(megabytes, (int)Math.Round(plan.Sum(m => m.Size) / 1e6));
    }
}
