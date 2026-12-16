namespace PhotoGallery.Core.Video;

/// <summary>Reads the 16-bit stereo 44.1 kHz WAV the media transcoder makes from a song (the soundtrack's own format).</summary>
public static class WavReader
{
    /// <summary>The samples of a WAV file, or null when it is not 16-bit stereo PCM at <see cref="AudioMix.SampleRate"/>.</summary>
    public static PcmClip? Parse(byte[] wav)
    {
        if (wav.Length < 12 || !Tag(wav, 0, "RIFF") || !Tag(wav, 8, "WAVE"))
            return null;
        var pos = 12;
        var fmtOk = false;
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
                fmtOk = (format == 1 || format == 0xFFFE) && channels == AudioMix.Channels && rate == AudioMix.SampleRate && bits == 16;
                if (!fmtOk)
                    return null;
            }
            else if (Tag(wav, pos, "data"))
            {
                if (!fmtOk)
                    return null;
                // A stream written on the fly may leave the size open (0 or 0xFFFFFFFF): then the data runs to the end.
                var available = wav.Length - body;
                var length = size == 0 || size > available ? available : (int)size;
                length -= length % (AudioMix.Channels * 2);
                var samples = new short[length / 2];
                Buffer.BlockCopy(wav, body, samples, 0, length);
                return new PcmClip(samples);
            }
            var next = (long)body + size + (size & 1);
            if (next > wav.Length)
                return null;
            pos = (int)next;
        }
        return null;
    }

    private static bool Tag(byte[] data, int at, string tag)
    {
        for (var i = 0; i < 4; i++)
            if (data[at + i] != tag[i])
                return false;
        return true;
    }
}
