using PhotoGallery.Core.Faces;
using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;
using PhotoGallery.Core.Video;
using Xunit;

namespace PhotoGallery.Core.Tests;

public class ShowScriptTests
{
    private static Slide S(string name) => new(name + ".jpg", false);
    private static readonly TimeSpan Sec = TimeSpan.FromSeconds(1);

    private static ShowScript Script(bool title = false)
    {
        var r = new ShowRecorder();
        r.Step(S("a"), new FadeInTransition(TimeSpan.FromSeconds(0.4)), 4 * Sec);
        r.Step(S("b"), new FadeTransition(TimeSpan.FromSeconds(0.8)), 4 * Sec);
        r.Step(S("c"), new CutTransition(), 2 * Sec);
        if (title)
            r.Title(new TitleCard("Trip", "May 2024", null, null), 5 * Sec);
        return r.Finish();
    }

    [Fact]
    public void A_hold_is_never_shorter_than_its_move()
    {
        var r = new ShowRecorder();
        r.Step(S("a"), new FadeTransition(TimeSpan.FromSeconds(0.8)), TimeSpan.FromSeconds(0.2));
        Assert.Equal(TimeSpan.FromSeconds(0.8), r.Finish().Steps[0].Hold);
    }

    [Fact]
    public void The_length_is_the_card_plus_every_hold()
    {
        Assert.Equal(10 * Sec, Script().Length);
        Assert.Equal(15 * Sec, Script(title: true).Length);
    }

    private static ShowScript FlightScript(bool title)
    {
        var r = new ShowRecorder();
        r.Step(S("a"), new FadeInTransition(TimeSpan.FromSeconds(0.4)), 4 * Sec);
        r.Step(S("b"), new FadeTransition(TimeSpan.FromSeconds(0.8)), 4 * Sec);
        if (title)
            r.Title(new TitleCard("Trip", "May 2024", null, null), 5 * Sec);
        r.Departure(new TravelTransition(new SlidePlace(52.4, 4.9, "Home"), new SlidePlace(-33.9, 151.2, "Sydney")));
        return r.Finish();
    }

    [Fact]
    public void The_flight_from_home_comes_after_the_card_and_before_the_first_slides_time()
    {
        var script = FlightScript(title: true);
        var flight = script.Departure!.Length;
        Assert.True(flight > TimeSpan.FromSeconds(5));
        Assert.Equal(5 * Sec + flight + 8 * Sec, script.Length);
        var t = new ShowTimeline(script);
        Assert.Equal(script.Length, t.Length);
        Assert.NotNull(t.At(4 * Sec).TitleT);
        Assert.Null(t.At(4 * Sec).Flight);

        var fading = t.At(5 * Sec + TimeSpan.FromSeconds(0.35));
        Assert.Equal(0.5, fading.Flight!.Value.Fade, 6);
        Assert.Equal(0, fading.Flight!.Value.T, 6);
        Assert.Equal(0, fading.Index);

        var flying = t.At(5 * Sec + TimeSpan.FromSeconds(0.7) + (flight - TimeSpan.FromSeconds(0.7)) / 2);
        Assert.Equal(1, flying.Flight!.Value.Fade, 6);
        Assert.Equal(0.5, flying.Flight!.Value.T, 6);
        Assert.Equal(0, flying.Index);

        var after = t.At(5 * Sec + flight + 1 * Sec);
        Assert.Null(after.Flight);
        Assert.Equal(0, after.Index);
        Assert.Equal(1, t.At(5 * Sec + flight + 4 * Sec + 1 * Sec).Index); // the first slide's own time starts after the flight
    }

    [Fact]
    public void A_show_without_a_flight_has_no_flight_moment()
    {
        var t = new ShowTimeline(Script(title: true));
        Assert.Null(t.At(6 * Sec).Flight);
        Assert.Equal(TimeSpan.Zero, Script().DepartureLength);
    }

    [Fact]
    public void Names_off_also_takes_the_face_to_face_names_away()
    {
        Assert.True(FlightScript(false).FaceNames);
        Assert.False(FlightScript(false).WithoutNames().FaceNames);
    }

    [Fact]
    public void The_face_to_face_names_come_in_with_their_rings_and_leave_with_their_photos()
    {
        Assert.Equal(0, FaceToFaceTransition.NameAAlpha(0.05), 6);
        Assert.Equal(1, FaceToFaceTransition.NameAAlpha(0.4), 6);
        Assert.Equal(0, FaceToFaceTransition.NameAAlpha(0.9), 6);
        Assert.Equal(0, FaceToFaceTransition.NameBAlpha(0.3), 6);
        Assert.Equal(1, FaceToFaceTransition.NameBAlpha(0.64), 6);
        Assert.Equal(0, FaceToFaceTransition.NameBAlpha(0.9), 6);
    }

    [Fact]
    public void The_timeline_finds_the_slide_and_the_move()
    {
        var t = new ShowTimeline(Script());
        Assert.Equal(10 * Sec, t.Length);
        var first = t.At(TimeSpan.Zero);
        Assert.Equal(0, first.Index);
        Assert.Equal(0, first.MoveT, 6);
        Assert.Null(first.Previous);
        Assert.False(first.InMove);

        var mid = t.At(4 * Sec + TimeSpan.FromSeconds(0.4));
        Assert.Equal(1, mid.Index);
        Assert.Equal("a.jpg", mid.Previous!.Slide.Path);
        Assert.Equal(0.5, mid.MoveT, 6);
        Assert.True(mid.InMove);

        var still = t.At(6 * Sec);
        Assert.Equal(1, still.Index);
        Assert.Equal(1, still.MoveT, 6);
        Assert.False(still.InMove);

        Assert.Equal(2, t.At(9 * Sec).Index);
        Assert.Equal(1, t.At(9 * Sec).MoveT, 6); // a cut is over at once
        Assert.Equal(2, t.At(TimeSpan.FromHours(1)).Index); // past the end stays on the last slide
    }

    [Fact]
    public void The_title_card_holds_the_first_slide()
    {
        var t = new ShowTimeline(Script(title: true));
        Assert.Equal(0, t.At(2.5 * Sec).Index);
        Assert.Equal(0.5, t.At(2.5 * Sec).TitleT!.Value, 6);
        Assert.Equal(0, t.At(8 * Sec).Index); // the first photo's own time starts when the card is gone
        Assert.Null(t.At(8 * Sec).TitleT);
        Assert.Equal(1, t.At(9 * Sec + TimeSpan.FromSeconds(0.1)).Index);
        Assert.Equal(TimeSpan.Zero, t.StartOf(0));
        Assert.Equal(9 * Sec, t.StartOf(1));
    }

    [Fact]
    public void Times_are_a_pure_function_so_frames_can_come_in_any_order()
    {
        var t = new ShowTimeline(Script(title: true));
        var a = t.At(7 * Sec);
        t.At(1 * Sec);
        Assert.Equal(a, t.At(7 * Sec));
    }

    [Fact]
    public void A_show_without_slides_is_refused()
        => Assert.Throws<ArgumentException>(() => new ShowTimeline(new ShowRecorder().Finish()));

    [Fact]
    public void Songs_follow_each_other()
    {
        var r = new ShowRecorder();
        var song = new Song("x", MusicSources.Lyria, null, "t", "T", "C", "l", 10, [], [], [], null);
        r.Song(song, "a.mp3", 10 * Sec);
        r.Song(song, "b.mp3", 5 * Sec);
        var script = r.Finish();
        Assert.Equal(TimeSpan.Zero, script.Songs[0].Start);
        Assert.Equal(10 * Sec, script.Songs[1].Start);
        Assert.True(script.HasMusic);
    }

    private static (Song, string) Tune(string id, int seconds) => (new Song(id, MusicSources.Lyria, null, "t", id, "C", "l", seconds, [], [], [], null), id + ".mp3");

    [Fact]
    public void A_show_that_ends_with_its_music_plays_each_song_once_and_never_starts_the_first_again()
    {
        var songs = new[] { Tune("a", 60), Tune("b", 60) };
        var once = ShowRecorder.LaySongs(songs, TimeSpan.FromSeconds(124), once: true); // a few seconds may fade out in silence
        Assert.Equal(["a", "b"], once.Select(x => x.Song.Id));
        Assert.Equal(TimeSpan.FromSeconds(60), once[1].Start);
        var looped = ShowRecorder.LaySongs(songs, TimeSpan.FromSeconds(130), once: false);
        Assert.Equal(["a", "b", "a"], looped.Select(x => x.Song.Id));
    }

    [Fact]
    public void A_show_that_outlasted_its_songs_gets_more_so_the_video_is_not_silent_at_the_end()
    {
        var reserve = new[] { Tune("b", 60) };
        var songs = ShowRecorder.LaySongs([Tune("a", 148)], TimeSpan.FromSeconds(187), once: true, reserve: reserve);
        Assert.Equal(["a", "b"], songs.Select(x => x.Song.Id));
        var alone = ShowRecorder.LaySongs([Tune("a", 148)], TimeSpan.FromSeconds(187), once: true);
        Assert.True(alone.Sum(s => s.Length.TotalSeconds) >= 187);
    }

    [Fact]
    public void Songs_stop_being_added_once_they_cover_the_show()
    {
        var songs = new[] { Tune("a", 60), Tune("b", 60), Tune("c", 60) };
        Assert.Equal(2, ShowRecorder.LaySongs(songs, TimeSpan.FromSeconds(100), once: true).Count);
    }

    [Fact]
    public void Names_are_laid_out_again_for_an_upright_video_below_or_above_the_face()
    {
        var face = new SlideFace("Mia", new FaceBox(0.4, 0.3, 0.1, 0.2));
        var slide = new Slide("a.jpg", false, Faces: [face], Aspect: 1.5);
        var wide = NameLabelLayout.Layout([face], 1.5, 16 / 9.0, 6);
        Assert.Equal(NameSide.Right, wide.Single().Side);
        var r = new ShowRecorder();
        r.Step(slide, new CutTransition(), 6 * Sec);
        r.Names(new StepNames(wide, 0.5, 6, 1.5));
        var upright = r.Finish().NamesForScreen(9 / 16.0).Steps[0].Names;
        Assert.NotNull(upright);
        var label = upright!.Labels.Single();
        Assert.True(label.Side is NameSide.Below or NameSide.Above);
        Assert.Equal(wide.Single().Start, label.Start);
        Assert.True(label.AnchorX - 0.001 >= 0 && label.AnchorX <= 9 / 16.0);
    }
}

public class AudioMixTests
{
    private static PcmClip Constant(short value, double seconds)
    {
        var samples = new short[(int)(seconds * AudioMix.SampleRate) * AudioMix.Channels];
        Array.Fill(samples, value);
        return new PcmClip(samples);
    }

    private static short[] Render(AudioMix mix, long from, int frames)
    {
        var buffer = new short[frames * 2];
        var n = mix.Render(from, frames, buffer);
        Assert.Equal(frames, n);
        return buffer;
    }

    [Fact]
    public void A_video_clip_has_its_own_sound_and_the_music_goes_quiet_under_it()
    {
        var Sec = TimeSpan.FromSeconds(1);
        var r = new ShowRecorder();
        r.Step(new Slide("a.jpg", false), new CutTransition(), 4 * Sec);
        r.Step(new Slide("clip.mp4", true), new CutTransition(), 4 * Sec);
        r.Step(new Slide("c.jpg", false), new CutTransition(), 4 * Sec);
        var script = r.Finish() with { Songs = [new ShowSong(new PhotoGallery.Core.Music.Song("x", PhotoGallery.Core.Music.MusicSources.Lyria, null, "t", "T", "C", "l", 10, [], [], [], null), "song", TimeSpan.Zero, 12 * Sec)] };
        var mix = AudioMix.For(script, _ => Constant(10000, 12), 1.0, _ => Constant(2000, 4));
        Assert.Equal(10000, Render(mix, 2 * AudioMix.SampleRate, 1)[0]); // music alone, after its fade in
        Assert.Equal(2000 + 2000, Render(mix, 6 * AudioMix.SampleRate, 1)[0]); // the clip on top of music at a fifth
        Assert.Equal(10000, Render(mix, 9 * AudioMix.SampleRate, 1)[0]); // after the clip the music is back (the end fade comes later)
    }

    [Fact]
    public void A_track_is_placed_at_its_start_with_volume()
    {
        var clip = Constant(10000, 3);
        var mix = new AudioMix([new MixTrack(() => clip, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), 0.5, TimeSpan.Zero, TimeSpan.Zero)], TimeSpan.FromSeconds(10));
        Assert.Equal(0, Render(mix, 0, 100)[0]); // before it starts
        Assert.Equal(5000, Render(mix, AudioMix.SampleRate + 500, 10)[0]);
        Assert.Equal(0, Render(mix, 5 * AudioMix.SampleRate, 10)[0]); // after it
    }

    [Fact]
    public void Fades_ramp_the_volume()
    {
        var clip = Constant(10000, 4);
        var mix = new AudioMix([new MixTrack(() => clip, TimeSpan.Zero, TimeSpan.FromSeconds(4), 1, TimeSpan.FromSeconds(1), TimeSpan.Zero)], TimeSpan.FromSeconds(20));
        var half = Render(mix, AudioMix.SampleRate / 2, 1)[0];
        Assert.InRange(half, 4900, 5100);
        Assert.Equal(10000, Render(mix, 2 * AudioMix.SampleRate, 1)[0]);
    }

    [Fact]
    public void The_end_of_the_video_always_fades_out()
    {
        var clip = Constant(10000, 20);
        var mix = new AudioMix([new MixTrack(() => clip, TimeSpan.Zero, TimeSpan.FromSeconds(20), 1, TimeSpan.Zero, TimeSpan.Zero)], TimeSpan.FromSeconds(10));
        Assert.Equal(10000, Render(mix, 5 * AudioMix.SampleRate, 1)[0]);
        Assert.InRange(Render(mix, 9 * AudioMix.SampleRate, 1)[0], 4900, 5100);
        Assert.InRange(Math.Abs((int)Render(mix, mix.TotalFrames - 1, 1)[0]), 0, 10); // silent at the very end
    }

    [Fact]
    public void Tracks_add_up_and_stay_within_range()
    {
        var a = Constant(30000, 2);
        var b = Constant(30000, 2);
        var mix = new AudioMix([
            new MixTrack(() => a, TimeSpan.Zero, TimeSpan.FromSeconds(2), 1, TimeSpan.Zero, TimeSpan.Zero),
            new MixTrack(() => b, TimeSpan.Zero, TimeSpan.FromSeconds(2), 1, TimeSpan.Zero, TimeSpan.Zero)], TimeSpan.FromSeconds(20));
        Assert.Equal(short.MaxValue, Render(mix, 1000, 1)[0]);
    }

    [Fact]
    public void Render_stops_at_the_end_and_loads_a_track_once()
    {
        var loads = 0;
        var clip = Constant(1000, 1);
        var mix = new AudioMix([new MixTrack(() => { loads++; return clip; }, TimeSpan.Zero, TimeSpan.FromSeconds(1), 1, TimeSpan.Zero, TimeSpan.Zero)], TimeSpan.FromSeconds(1));
        var buffer = new short[2000];
        Assert.Equal(1000, mix.Render(mix.TotalFrames - 1000, 1000, buffer));
        Assert.Equal(0, mix.Render(mix.TotalFrames, 1000, buffer));
        mix.Render(0, 1000, buffer);
        mix.Render(1000, 1000, buffer);
        Assert.Equal(1, loads);
    }

    [Fact]
    public void A_track_that_cannot_be_loaded_is_silent()
    {
        var mix = new AudioMix([new MixTrack(() => null, TimeSpan.Zero, TimeSpan.FromSeconds(1), 1, TimeSpan.Zero, TimeSpan.Zero)], TimeSpan.FromSeconds(1));
        Assert.Equal(0, Render(mix, 100, 10)[0]);
    }

    [Fact]
    public void A_song_shorter_than_its_slot_ends_with_its_samples()
    {
        var clip = Constant(8000, 1);
        var mix = new AudioMix([new MixTrack(() => clip, TimeSpan.Zero, TimeSpan.FromSeconds(5), 1, TimeSpan.Zero, TimeSpan.Zero)], TimeSpan.FromSeconds(10));
        Assert.Equal(0, Render(mix, 2 * AudioMix.SampleRate, 1)[0]);
    }
}

public class WavReaderTests
{
    private static byte[] Wav(int channels, int rate, int bits, short[] samples, bool openSize = false, bool listChunk = false)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8.ToArray()); w.Write(0); w.Write("WAVE"u8.ToArray());
        if (listChunk)
        {
            w.Write("LIST"u8.ToArray()); w.Write(3); w.Write(new byte[] { 1, 2, 3 }); w.Write((byte)0); // odd size, padded
        }
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)channels); w.Write(rate);
        w.Write(rate * channels * bits / 8); w.Write((short)(channels * bits / 8)); w.Write((short)bits);
        w.Write("data"u8.ToArray()); w.Write(openSize ? -1 : samples.Length * 2);
        foreach (var s in samples)
            w.Write(s);
        return ms.ToArray();
    }

    [Fact]
    public void Reads_16_bit_stereo_44k()
    {
        var clip = WavReader.Parse(Wav(2, 44100, 16, [1, -2, 3, -4]));
        Assert.NotNull(clip);
        Assert.Equal([1, -2, 3, -4], clip!.Samples);
        Assert.Equal(2, clip.Frames);
    }

    [Fact]
    public void Skips_other_chunks_and_accepts_an_open_data_size()
    {
        Assert.Equal([5, 6], WavReader.Parse(Wav(2, 44100, 16, [5, 6], openSize: true, listChunk: true))!.Samples);
    }

    [Theory]
    [InlineData(2, 44100, 8)]
    [InlineData(3, 44100, 16)]
    [InlineData(2, 1000, 16)]
    public void Other_formats_are_refused(int channels, int rate, int bits)
        => Assert.Null(WavReader.Parse(Wav(channels, rate, bits, [1, 2])));

    [Fact]
    public void Mono_is_made_stereo()
    {
        var clip = WavReader.Parse(Wav(1, 44100, 16, [10, 20, 30]));
        Assert.Equal([10, 10, 20, 20, 30, 30], clip!.Samples);
    }

    [Fact]
    public void Another_rate_is_resampled_to_the_mix_rate()
    {
        var samples = new short[48000 * 2]; // one second of stereo silence at 48 kHz
        Array.Fill(samples, (short)1000);
        var clip = WavReader.Parse(Wav(2, 48000, 16, samples));
        Assert.Equal(44100, clip!.Frames);
        Assert.All(clip.Samples, v => Assert.Equal(1000, v));
        var half = WavReader.Parse(Wav(2, 22050, 16, new short[22050 * 2]));
        Assert.Equal(44100, half!.Frames);
    }

    [Fact]
    public void Garbage_is_refused()
    {
        Assert.Null(WavReader.Parse([1, 2, 3]));
        Assert.Null(WavReader.Parse(new byte[100]));
    }
}
