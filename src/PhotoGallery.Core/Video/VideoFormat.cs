namespace PhotoGallery.Core.Video;

/// <summary>
/// One size and frame rate a slideshow can be saved at (Lasse 2026-12-15): HD and 4K in 16:9 at 60 fps, and a
/// "Mobile version" in 9:16 HD at 30 fps. Width and height are always even (H.264 needs that).
/// </summary>
public sealed record VideoFormat(string Name, int Width, int Height, int Fps)
{
    public static readonly VideoFormat Hd = new("HD", 1920, 1080, 60);
    public static readonly VideoFormat FourK = new("4K", 3840, 2160, 60);
    public static readonly VideoFormat Mobile = new("Mobile version", 1080, 1920, 30);

    public static readonly IReadOnlyList<VideoFormat> All = [Hd, FourK, Mobile];

    public bool IsPortrait => Height > Width;

    /// <summary>How many frames a video of this length has (the last frame ends at the length).</summary>
    public int FrameCount(TimeSpan length) => Math.Max(1, (int)Math.Round(length.TotalSeconds * Fps));

    /// <summary>The time a frame is shown at.</summary>
    public TimeSpan FrameTime(int frame) => TimeSpan.FromTicks((long)Math.Round(frame * (double)TimeSpan.TicksPerSecond / Fps));

    /// <summary>A rough bit rate for H.264 at this size: about 0.1 bit per pixel and frame, a good picture for photos in motion.</summary>
    public uint BitRate => (uint)Math.Clamp((long)(Width * (long)Height * Fps * 0.1), 4_000_000L, 80_000_000L);
}
