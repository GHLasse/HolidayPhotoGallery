using System.Globalization;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.Core.Appearance;

/// <summary>A colour as red, green and blue from 0 to 255.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static readonly Rgb White = new(255, 255, 255);
    public static readonly Rgb Black = new(0, 0, 0);

    public static Rgb Parse(string hex)
    {
        hex = hex.TrimStart('#');
        return new Rgb(Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
    }

    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>Relative luminance as WCAG defines it, from 0 (black) to 1 (white).</summary>
    public double Luminance
    {
        get
        {
            static double Channel(byte c)
            {
                var v = c / 255.0;
                return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(R) + 0.7152 * Channel(G) + 0.0722 * Channel(B);
        }
    }

    /// <summary>WCAG contrast ratio between two colours, from 1 to 21.</summary>
    public static double Contrast(Rgb a, Rgb b)
    {
        var (light, dark) = a.Luminance > b.Luminance ? (a.Luminance, b.Luminance) : (b.Luminance, a.Luminance);
        return (light + 0.05) / (dark + 0.05);
    }

    /// <summary>This colour blended with <paramref name="other"/>; <paramref name="amount"/> 0 keeps this one, 1 gives the other.</summary>
    public Rgb Mix(Rgb other, double amount)
    {
        byte Blend(byte a, byte b) => ToByte((a + (b - a) * amount) / 255.0);
        return new Rgb(Blend(R, other.R), Blend(G, other.G), Blend(B, other.B));
    }

    /// <summary>The same hue with its lightness (HSL) moved by <paramref name="delta"/>, from -1 to 1.</summary>
    public Rgb Lighten(double delta)
    {
        var (h, s, l) = ToHsl();
        return FromHsl(h, s, Math.Clamp(l + delta, 0, 1));
    }

    private (double H, double S, double L) ToHsl()
    {
        double r = R / 255.0, g = G / 255.0, b = B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        if (max == min)
            return (0, 0, l);
        var d = max - min;
        var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        var h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h / 6, s, l);
    }

    private static Rgb FromHsl(double h, double s, double l)
    {
        if (s == 0)
            return new Rgb(ToByte(l), ToByte(l), ToByte(l));
        var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        return new Rgb(ToByte(Hue(p, q, h + 1.0 / 3)), ToByte(Hue(p, q, h)), ToByte(Hue(p, q, h - 1.0 / 3)));

        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            return t < 1.0 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
        }
    }

    private static byte ToByte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255, MidpointRounding.AwayFromZero);
}

/// <summary>The sea, the land and the bright colour (plane, line, pins) of the travel globe.</summary>
public sealed record GlobeColours(Rgb Sea, Rgb Land, Rgb Bright);

/// <summary>
/// A palette of several bold colours instead of one: its own window and bar colours for light and dark mode,
/// and an accent for each. <see cref="Second"/> is the other colour of its swatch.
/// </summary>
public sealed record PaletteMix(Rgb LightAccent, Rgb DarkAccent, Rgb LightWindow, Rgb LightBars, Rgb DarkWindow, Rgb DarkBars, Rgb Second)
{
    /// <summary>The colour of the main button and of buttons that stay pressed; the accent when null.</summary>
    public Rgb? Button { get; init; }

    /// <summary>The colour of warning banners and marks; Windows' own when null.</summary>
    public Rgb? Warning { get; init; }

    /// <summary>The colour of error banners and marks; Windows' own when null.</summary>
    public Rgb? Error { get; init; }

    /// <summary>Further colours for small decoration only: tag badges, people rings, album tiles.</summary>
    public IReadOnlyList<Rgb> Accents { get; init; } = [];

    /// <summary>The travel globe's colours; derived from the accent when null.</summary>
    public GlobeColours? Globe { get; init; }
}

/// <summary>
/// A colour scheme for the app: the Windows accent colour, a palette built from one colour (the Pantone
/// Colors of the Year that Lasse picked), or a mix of bolder colours (<see cref="Mix"/>). Each palette gives
/// matching shades for light and dark mode.
/// </summary>
public sealed record ColorPalette(string Key, string Name, Rgb? Color, bool IsBackground = false, PaletteMix? Mix = null)
{
    public const string WindowsKey = "windows";

    // Window backgrounds the shades are checked against: Windows 11's light and dark base colours.
    public static readonly Rgb LightBackground = Rgb.Parse("#F3F3F3");
    public static readonly Rgb DarkBackground = Rgb.Parse("#202020");

    public static IReadOnlyList<ColorPalette> All { get; } =
    [
        new(WindowsKey, Tr("Windows accent colour"), null),
        new("mocha", "Mocha Mousse", Rgb.Parse("#A47864")),
        new("cloud", "Cloud Dancer", Rgb.Parse("#F0EEE9"), IsBackground: true),
        new("classic-blue", "Classic Blue", Rgb.Parse("#0F4C81")),
        new("viva-magenta", "Viva Magenta", Rgb.Parse("#BB2649")),
        new("very-peri", "Very Peri", Rgb.Parse("#6667AB")),
        new("illuminating", "Illuminating", Rgb.Parse("#F5DF4D")),
        new("greenery", "Greenery", Rgb.Parse("#88B04B")),
        // The installer's colours: teal sea and a sunset of coral and peach by day, a navy night with a deep
        // teal sea and coral highlights in dark mode.
        new("holiday", Tr("Holiday"), Rgb.Parse("#16788F"), Mix: new PaletteMix(
            LightAccent: Rgb.Parse("#16788F"), DarkAccent: Rgb.Parse("#FF6B6B"),
            LightWindow: Rgb.Parse("#FFF1E4"), LightBars: Rgb.Parse("#FFD9C4"),
            DarkWindow: Rgb.Parse("#14213D"), DarkBars: Rgb.Parse("#0F4A5C"),
            Second: Rgb.Parse("#FF6B6B"))
        {
            Globe = new(Rgb.Parse("#0E3B33"), Rgb.Parse("#FF7A3D"), Rgb.Parse("#FFF4E6")),
        }),
        // Pantone's eight "Pool Party" colours: Aqua Splash tints the app, Vibrant Orange is the button colour,
        // Summer Sun warns, Racing Red reports errors, and the other four only decorate.
        new("pool-party", "Pool Party", Rgb.Parse("#86CED1"), Mix: new PaletteMix(
            LightAccent: Rgb.Parse("#86CED1"), DarkAccent: Rgb.Parse("#86CED1"),
            LightWindow: Rgb.Parse("#EAF6F6"), LightBars: Rgb.Parse("#C8E9EA"),
            DarkWindow: Rgb.Parse("#10272A"), DarkBars: Rgb.Parse("#154045"),
            Second: Rgb.Parse("#FF741F"))
        {
            Button = Rgb.Parse("#FF741F"), // Vibrant Orange
            Warning = Rgb.Parse("#EFE237"), // Summer Sun
            Error = Rgb.Parse("#BD162C"), // Racing Red
            Accents =
            [
                Rgb.Parse("#763274"), // Sparkling Grape
                Rgb.Parse("#CE5C77"), // Fruit Dove
                Rgb.Parse("#7EC844"), // Jasmine Green
                Rgb.Parse("#5F6EAD"), // Baja Blue
            ],
        }),
        // "Birds of a Feather": the same Aqua Splash, Amphibious for the buttons, Gold Flake warns. It has no red,
        // so errors stay Windows' red.
        new("birds-of-a-feather", "Birds of a Feather", Rgb.Parse("#86CED1"), Mix: new PaletteMix(
            LightAccent: Rgb.Parse("#86CED1"), DarkAccent: Rgb.Parse("#86CED1"),
            LightWindow: Rgb.Parse("#EAF6F6"), LightBars: Rgb.Parse("#C8E9EA"),
            DarkWindow: Rgb.Parse("#10272A"), DarkBars: Rgb.Parse("#154045"),
            Second: Rgb.Parse("#40816D"))
        {
            Button = Rgb.Parse("#40816D"), // Amphibious
            Warning = Rgb.Parse("#BB9311"), // Gold Flake
            Accents =
            [
                Rgb.Parse("#0045B0"), // Diode Blue
                Rgb.Parse("#9A8B4E"), // Willow
                Rgb.Parse("#009563"), // Celtic Glow
                Rgb.Parse("#B8AD9F"), // Feather Gray
                Rgb.Parse("#00799B"), // Polished Turquoise
            ],
        }),
        // "Powdered Pastel": Ice Melt tints the app (selection and text use a deeper blue of it), Peach Dust is
        // the button colour and Lemon Icing warns. Buttons and the small accents are deeper shades of the
        // pastels, which would vanish on the window as they are. It has no red, so errors stay Windows' red.
        new("powdered-pastel", "Powdered Pastel", Rgb.Parse("#D4E4F1"), Mix: new PaletteMix(
            LightAccent: Rgb.Parse("#D4E4F1"), DarkAccent: Rgb.Parse("#D4E4F1"),
            LightWindow: Rgb.Parse("#F0EEE9"), LightBars: Rgb.Parse("#D4E4F1"), // Cloud Dancer, Ice Melt
            DarkWindow: Rgb.Parse("#1B222A"), DarkBars: Rgb.Parse("#2A3846"),
            Second: Rgb.Parse("#F1D7CC"))
        {
            Button = Rgb.Parse("#E5AF97"), // Peach Dust, deeper
            Warning = Rgb.Parse("#F5EAC8"), // Lemon Icing
            Accents =
            [
                Rgb.Parse("#C2808F"), // Raindrops on Roses, deeper
                Rgb.Parse("#7F9E73"), // Almost Aqua, deeper
                Rgb.Parse("#9B85AC"), // Orchid Tint, deeper
                Rgb.Parse("#8E8E96"), // Nimbus Cloud, deeper
            ],
        }),
        // "Light and Shadow": Blue Fusion by day and Baltic Sea by night for selection and text, Quiet Violet
        // for the buttons and Golden Mist warns. It has no red, so errors stay Windows' red.
        new("light-and-shadow", "Light and Shadow", Rgb.Parse("#4A6276"), Mix: new PaletteMix(
            LightAccent: Rgb.Parse("#4A6276"), DarkAccent: Rgb.Parse("#7AB6D8"),
            LightWindow: Rgb.Parse("#F0EEE9"), LightBars: Rgb.Parse("#CFE3F0"), // Cloud Dancer, a pale Baltic Sea
            DarkWindow: Rgb.Parse("#1B232B"), DarkBars: Rgb.Parse("#2C3B49"),
            Second: Rgb.Parse("#A893AB"))
        {
            Button = Rgb.Parse("#A893AB"), // Quiet Violet
            Warning = Rgb.Parse("#D6CE93"), // Golden Mist
            Accents =
            [
                Rgb.Parse("#7AB6D8"), // Baltic Sea
                Rgb.Parse("#7FAF86"), // Veiled Vista, deeper
                Rgb.Parse("#999391"), // Cloud Cover
                Rgb.Parse("#746E69"), // Hematite
            ],
        }),
    ];

    /// <summary>
    /// The three colours of the slideshow's travel globe: the sea (dark), the land (accent) and the plane, its line
    /// and the pins (bright). A mix may bring its own (Holiday is dark green, orange and warm off-white); otherwise
    /// the sea is a deep shade of the accent, the land the accent itself and the plane a near-white tint.
    /// </summary>
    public GlobeColours Globe(bool dark)
    {
        if (Mix?.Globe is { } own)
            return own;
        var accent = ShadesFor(dark)?.Accent ?? Rgb.Parse("#1F7A72");
        return new(accent.Mix(Rgb.Black, 0.7), accent, accent.Mix(Rgb.White, 0.92));
    }

    public static ColorPalette Find(string? key) =>
        All.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    /// <summary>The shades for light or dark mode; null for the Windows accent colour, which Windows provides.</summary>
    public PaletteShades? ShadesFor(bool dark)
    {
        if (Color is not { } color)
            return null;
        var neutral = dark ? DarkBackground : LightBackground;

        // Cloud Dancer is almost white: it is the window colour, and a warm grey from the same hue is the accent.
        // The other palettes wash the window with their colour, and the bars above and below a little more.
        // A mix brings its own colours.
        var accentBase = Mix is { } mix ? (dark ? mix.DarkAccent : mix.LightAccent) : IsBackground ? color.Lighten(-0.45) : color;
        var window = Mix is { } m1 ? (dark ? m1.DarkWindow : m1.LightWindow)
            : IsBackground ? (dark ? color.Lighten(-0.78) : color) : Tint(neutral, color, dark ? 0.12 : 0.10, dark);
        var chrome = Mix is { } m2 ? (dark ? m2.DarkBars : m2.LightBars)
            : IsBackground ? Tint(window, accentBase, 0.12, dark) : Tint(neutral, color, dark ? 0.24 : 0.20, dark);

        // Highlights and accent text sit on the window and the bars; the bars are the harder of the two.
        var background = chrome;

        // Fills (selection, buttons) need 3:1 against the background, text 4.5:1 (WCAG AA).
        var fill = Readable(dark ? accentBase.Lighten(0.1) : accentBase.Lighten(-0.05), background, 3, dark);
        var text = Readable(fill, background, 4.5, dark);
        var onFill = OnColour(fill);
        var button = Mix?.Button ?? fill;
        var shades = new PaletteShades(
            Accent: accentBase,
            Light1: accentBase.Lighten(0.1), Light2: accentBase.Lighten(0.2), Light3: accentBase.Lighten(0.3),
            Dark1: accentBase.Lighten(-0.1), Dark2: accentBase.Lighten(-0.2), Dark3: accentBase.Lighten(-0.3),
            Fill: fill, Text: text, TextOnFill: onFill, WindowBackground: window, BarBackground: chrome);
        return shades with
        {
            Button = button,
            TextOnButton = OnColour(button),
            // Text on a tinted pressed button: the palette's accent text, or plain text on a second colour.
            ToggleText = Mix?.Button is null ? text : dark ? Rgb.White : Rgb.Black,
            Warning = Mix?.Warning,
            Error = Mix?.Error,
            // Icons and marks in those colours need 3:1, so a pale yellow is darkened on a light window.
            WarningInk = Mix?.Warning is { } warning ? Readable(warning, chrome, 3, dark) : null,
            ErrorInk = Mix?.Error is { } error ? Readable(error, chrome, 3, dark) : null,
            Accents = Mix?.Accents ?? [],
        };
    }

    /// <summary>Black or white, whichever reads better on the colour.</summary>
    public static Rgb OnColour(Rgb colour) =>
        Rgb.Contrast(colour, Rgb.Black) >= Rgb.Contrast(colour, Rgb.White) ? Rgb.Black : Rgb.White;

    // Windows' secondary text colours, the faintest text the app shows on the window and the bars.
    private static readonly Rgb LightSecondaryText = Rgb.Parse("#5D5D5D");
    private static readonly Rgb DarkSecondaryText = Rgb.Parse("#C5C5C5");

    /// <summary>The background washed with the colour, as much as <paramref name="amount"/> allows while secondary text stays readable.</summary>
    private static Rgb Tint(Rgb background, Rgb color, double amount, bool dark)
    {
        var text = dark ? DarkSecondaryText : LightSecondaryText;
        var tinted = background.Mix(color, amount);
        for (; amount > 0 && Rgb.Contrast(text, tinted) < 4.5; amount -= 0.01)
            tinted = background.Mix(color, amount);
        return tinted;
    }

    /// <summary>The colour made lighter (on dark) or darker (on light) until it stands out enough.</summary>
    private static Rgb Readable(Rgb color, Rgb background, double contrast, bool dark)
    {
        for (var i = 0; i < 40 && Rgb.Contrast(color, background) < contrast; i++)
            color = color.Lighten(dark ? 0.025 : -0.025);
        return color;
    }

    public override string ToString() => Name.ToString(CultureInfo.InvariantCulture);
}

/// <summary>One palette's colours for light or dark mode.</summary>
public sealed record PaletteShades(
    Rgb Accent, Rgb Light1, Rgb Light2, Rgb Light3, Rgb Dark1, Rgb Dark2, Rgb Dark3,
    Rgb Fill, Rgb Text, Rgb TextOnFill, Rgb WindowBackground, Rgb BarBackground)
{
    public Rgb Button { get; init; }
    public Rgb TextOnButton { get; init; }
    public Rgb ToggleText { get; init; }
    public Rgb? Warning { get; init; }
    public Rgb? Error { get; init; }
    public Rgb? WarningInk { get; init; }
    public Rgb? ErrorInk { get; init; }
    public IReadOnlyList<Rgb> Accents { get; init; } = [];

    /// <summary>The same accent for the same name every time; null for a palette without accents.</summary>
    public Rgb? AccentFor(string name) =>
        Accents.Count == 0 ? null : Accents[(int)(name.Aggregate(0u, (h, c) => h * 31 + char.ToUpperInvariant(c)) % (uint)Accents.Count)];
}
