namespace PhotoGallery.Core.Video;

/// <summary>
/// Reads the 16-bit WAV the media transcoder makes from a song and brings it to the soundtrack's own format (stereo at
/// <see cref="AudioMix.SampleRate"/>): the transcoder does not always keep the rate asked for (Lasse's first 4K video had no sound).
/// </summary>
public static class WavReader
{
    /// <summary>The samples of a WAV file as stereo at the mix rate, or null when it is not 16-bit PCM with one or two channels.</summary>
    public static PcmClip? Parse(byte[] wav)
    {
        if (wav.Length < 12 || !Tag(wav, 0, "RIFF") || !Tag(wav, 8, "WAVE"))
            return null;
        var pos = 12;
        var fmtOk = false;
        var channelsIn = 0;
        var rateIn = 0;
        while (pos + 8 <= wav.Length)
        {
            var size = BitConverter.ToUInt32(wav, pos + 4);
            var body = pos + 8;
            if (Tag(wav, pos, "fmt "))
            {
                if (size < 16 || body + 16 > wav.Length)
                    return null;
                var format = BitConverter.ToUInt16(wav, body);
                var channels = BitConverter.ToUInt16(wav, body + 2);
                var rate = BitConverter.ToUInt32(wav, body + 4);
                var bits = BitConverter.ToUInt16(wav, body + 14);
                fmtOk = (format == 1 || format == 0xFFFE) && channels is 1 or 2 && rate is >= 8000 and <= 192000 && bits == 16;
                if (!fmtOk)
                    return null;
                channelsIn = channels;
                rateIn = (int)rate;
            }
            else if (Tag(wav, pos, "data"))
            {
                if (!fmtOk)
                    return null;
                // A stream written on the fly may leave the size open (0 or 0xFFFFFFFF): then the data runs to the end.
                var available = wav.Length - body;
                var length = size == 0 || size > available ? available : (int)size;
                length -= length % (channelsIn * 2);
                var samples = new short[length / 2];
                Buffer.BlockCopy(wav, body, samples, 0, length);
                return new PcmClip(ToMixFormat(samples, channelsIn, rateIn));
            }
            var next = (long)body + size + (size & 1);
            if (next > wav.Length)
                return null;
            pos = (int)next;
        }
        return null;
    }

    /// <summary>Stereo at the mix rate: a mono sound is doubled, another rate is resampled (linear, good enough for a soundtrack).</summary>
    public static short[] ToMixFormat(short[] samples, int channels, int rate)
    {
        if (channels == AudioMix.Channels && rate == AudioMix.SampleRate)
            return samples;
        var framesIn = samples.Length / channels;
        var framesOut = (int)((long)framesIn * AudioMix.SampleRate / rate);
        var result = new short[framesOut * AudioMix.Channels];
        for (var i = 0; i < framesOut; i++)
        {
            var at = i * (double)rate / AudioMix.SampleRate;
            var a = Math.Min((int)at, framesIn - 1);
            var b = Math.Min(a + 1, framesIn - 1);
            var f = at - a;
            for (var c = 0; c < AudioMix.Channels; c++)
            {
                var src = channels == 1 ? 0 : c;
                var x = samples[a * channels + src];
                var y = samples[b * channels + src];
                result[i * AudioMix.Channels + c] = (short)Math.Round(x + (y - x) * f);
            }
        }
        return result;
    }

    private static bool Tag(byte[] data, int at, string tag)
    {
        for (var i = 0; i < 4; i++)
            if (data[at + i] != tag[i])
                return false;
        return true;
    }
}
