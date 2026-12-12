namespace PhotoGallery.Core.Discover;

/// <summary>
/// The colours of the people graph's friend groups (the "Constellation" look): one hue per group, spread around the
/// colour wheel starting from the app's accent hue, light enough to glow on a dark window and dark enough to read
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

    /// <summary>The hue of the <paramref name="index"/>-th group colour (twelve steps of 30° around the wheel).</summary>
    public static double GroupHue(int index, double baseHue) => (baseHue + 30.0 * (index % Palette) + 360) % 360;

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

    /// <summary>The colour of group colour number <paramref name="index"/> for a dark or a light window.</summary>
    public static (byte R, byte G, byte B) Group(int index, double baseHue, bool dark) =>
        FromHsl(GroupHue(index, baseHue), Saturation, dark ? DarkLightness : LightLightness);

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
