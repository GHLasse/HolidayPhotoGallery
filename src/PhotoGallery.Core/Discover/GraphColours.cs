namespace PhotoGallery.Core.Discover;

/// <summary>
/// The colours of the people graph's friend groups (the "Constellation" look): one hue per group, spread to either side
/// of the app's accent hue, light enough to glow on a dark window and dark enough to read
/// on a light one.
/// </summary>
public static class GraphColours
{
    /// <summary>How many different group colours are used; bigger groups get the first ones, then they repeat.</summary>
    public const int Palette = 12;

    public const double Saturation = 0.65;
    public const double DarkLightness = 0.70;
    public const double LightLightness = 0.45;

    /// <summary>The hue (0-360) of a colour; 210 (blue) for a grey, which has none.</summary>
    public static double HueOf(byte r, byte g, byte b)
    {
        double red = r / 255.0, green = g / 255.0, blue = b / 255.0;
        var max = Math.Max(red, Math.Max(green, blue));
        var min = Math.Min(red, Math.Min(green, blue));
        var delta = max - min;
        if (delta < 0.04)
            return 210;
        double hue;
        if (max == red)
            hue = ((green - blue) / delta) % 6;
        else if (max == green)
            hue = (blue - red) / delta + 2;
        else
            hue = (red - green) / delta + 4;
        hue *= 60;
        return hue < 0 ? hue + 360 : hue;
    }

    /// <summary>The saturation (0-1, HSL) of a colour.</summary>
    public static double SaturationOf(byte r, byte g, byte b)
    {
        double max = Math.Max(r, Math.Max(g, b)) / 255.0, min = Math.Min(r, Math.Min(g, b)) / 255.0;
        var lightness = (max + min) / 2;
        return max == min ? 0 : (max - min) / (1 - Math.Abs(2 * lightness - 1));
    }

    /// <summary>
    /// The hue of the <paramref name="index"/>-th group colour: the accent hue first, then alternately to either side
    /// of it in steps of 15° (up to about 90° away), so the groups stay within the colours of the app's palette.
    /// </summary>
    public static double GroupHue(int index, double baseHue)
    {
        var step = (index % Palette + 1) / 2;
        var offset = step * 15.0 * (index % 2 == 1 ? 1 : -1);
        return (baseHue + offset + 720) % 360;
    }

    /// <summary>A colour from hue (0-360), saturation and lightness (0-1).</summary>
    public static (byte R, byte G, byte B) FromHsl(double hue, double saturation, double lightness)
    {
        var c = (1 - Math.Abs(2 * lightness - 1)) * saturation;
        var h = hue / 60 % 6;
        var x = c * (1 - Math.Abs(h % 2 - 1));
        var (r, g, b) = h switch
        {
            < 1 => (c, x, 0.0),
            < 2 => (x, c, 0.0),
            < 3 => (0.0, c, x),
            < 4 => (0.0, x, c),
            < 5 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        var m = lightness - c / 2;
        byte To(double v) => (byte)Math.Round(Math.Clamp(v + m, 0, 1) * 255);
        return (To(r), To(g), To(b));
    }

    /// <summary>
    /// The colour of group colour number <paramref name="index"/> for a dark or a light window. Neighbouring hues
    /// alternate in lightness so they can be told apart; the saturation follows the accent colour (kept lively).
    /// </summary>
    public static (byte R, byte G, byte B) Group(int index, double baseHue, bool dark, double saturation = Saturation)
    {
        var lightness = (dark ? DarkLightness : LightLightness) + (index % 3 - 1) * 0.06;
        return FromHsl(GroupHue(index, baseHue), Math.Clamp(saturation, 0.4, 0.85), lightness);
    }

    /// <summary>
    /// Which colour each person gets: groups of two or more by size (biggest first) take colours 0, 1, 2…; everyone
    /// else, and people in no group, get -1 (grey). Equal sizes by group number, so it is repeatable.
    /// </summary>
    public static int[] ColourOf(IReadOnlyList<int> groups)
    {
        var sizes = new Dictionary<int, int>();
        foreach (var g in groups)
        {
            if (g >= 0)
                sizes[g] = sizes.GetValueOrDefault(g) + 1;
        }
        var rank = sizes.Where(p => p.Value >= 2).OrderByDescending(p => p.Value).ThenBy(p => p.Key)
                        .Select((p, i) => (p.Key, i)).ToDictionary(p => p.Key, p => p.i % Palette);
        return groups.Select(g => g >= 0 && rank.TryGetValue(g, out var c) ? c : -1).ToArray();
    }
}
