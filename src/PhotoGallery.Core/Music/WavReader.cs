namespace PhotoGallery.Core.Music;

/// <summary>Reads a WAV file (16-bit, 24-bit or 32-bit PCM, or 32-bit float) into a mono signal in -1 to 1.</summary>
public static class WavReader
{
    /// <summary>The samples (channels averaged) and the sample rate; null when it isn't a WAV this reader knows.</summary>
    public static (float[] Samples, int SampleRate)? Read(ReadOnlySpan<byte> wav)
    {
        if (wav.Length < 44 || !wav[..4].SequenceEqual("RIFF"u8) || !wav.Slice(8, 4).SequenceEqual("WAVE"u8))
            return null;
        int format = 0, channels = 0, rate = 0, bits = 0;
        var pos = 12;
        while (pos + 8 <= wav.Length)
        {
            var id = wav.Slice(pos, 4);
            var size = (long)BitConverter.ToUInt32(wav.Slice(pos + 4, 4));
            var body = pos + 8;
            if (id.SequenceEqual("fmt "u8) && size >= 16 && body + 16 <= wav.Length)
            {
                format = BitConverter.ToUInt16(wav.Slice(body, 2));
                channels = BitConverter.ToUInt16(wav.Slice(body + 2, 2));
                rate = BitConverter.ToInt32(wav.Slice(body + 4, 4));
                bits = BitConverter.ToUInt16(wav.Slice(body + 14, 2));
                if (format == 0xFFFE && size >= 26 && body + 26 <= wav.Length)
                    format = BitConverter.ToUInt16(wav.Slice(body + 24, 2)); // extensible: the sub-format
            }
            else if (id.SequenceEqual("data"u8))
            {
                // a streamed file may claim a size past its end
                var length = (int)Math.Min(size, wav.Length - body);
                return Decode(wav.Slice(body, length), format, channels, rate, bits);
            }
            pos = (int)Math.Min(int.MaxValue, body + size + (size & 1));
        }
        return null;
    }

    private static (float[], int)? Decode(ReadOnlySpan<byte> data, int format, int channels, int rate, int bits)
    {
        if (channels < 1 || rate < 1 || !((format == 1 && bits is 16 or 24 or 32) || (format == 3 && bits == 32)))
            return null;
        var bytes = bits / 8;
        var count = data.Length / (bytes * channels);
        var samples = new float[count];
        for (var i = 0; i < count; i++)
        {
            double sum = 0;
            for (var c = 0; c < channels; c++)
            {
                var at = (i * channels + c) * bytes;
                sum += format == 3 ? BitConverter.ToSingle(data.Slice(at, 4))
                    : bits == 16 ? BitConverter.ToInt16(data.Slice(at, 2)) / 32768.0
                    : bits == 24 ? ((data[at] << 8 | data[at + 1] << 16 | data[at + 2] << 24) >> 8) / 8388608.0
                    : BitConverter.ToInt32(data.Slice(at, 4)) / 2147483648.0;
            }
            samples[i] = (float)(sum / channels);
        }
        return (samples, rate);
    }

    /// <summary>The signal at another sample rate (straight lines between samples: plenty for finding beats).</summary>
    public static float[] Resample(float[] samples, int from, int to)
    {
        if (from == to || samples.Length < 2)
            return samples;
        var count = (int)((long)samples.Length * to / from);
        var result = new float[count];
        var ratio = (double)from / to;
        for (var i = 0; i < count; i++)
        {
            var at = i * ratio;
            var k = Math.Min((int)at, samples.Length - 2);
            var fraction = (float)(at - k);
            result[i] = samples[k] + (samples[k + 1] - samples[k]) * fraction;
        }
        return result;
    }
}
