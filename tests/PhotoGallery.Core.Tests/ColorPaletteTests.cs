using PhotoGallery.Core.Appearance;

namespace PhotoGallery.Core.Tests;

public class ColorPaletteTests
{
    public static TheoryData<string, bool> Palettes()
    {
        var data = new TheoryData<string, bool>();
        foreach (var palette in ColorPalette.All.Where(p => p.Color is not null))
        {
            data.Add(palette.Key, false);
            data.Add(palette.Key, true);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Palettes))]
    public void Every_palette_keeps_text_and_highlights_readable(string key, bool dark)
    {
        var shades = ColorPalette.Find(key).ShadesFor(dark)!;
        // Windows' normal and secondary text colours (secondary is about #5D5D5D in light mode, #C5C5C5 in dark).
        var normal = dark ? Rgb.White : Rgb.Parse("#1A1A1A");
        var secondary = dark ? Rgb.Parse("#C5C5C5") : Rgb.Parse("#5D5D5D");

        foreach (var background in new[] { shades.WindowBackground, shades.BarBackground })
        {
            Assert.True(Rgb.Contrast(shades.Text, background) >= 4.5, $"text {shades.Text} on {background}");
            Assert.True(Rgb.Contrast(shades.Fill, background) >= 3, $"fill {shades.Fill} on {background}");
            Assert.True(Rgb.Contrast(normal, background) >= 7, $"normal text on {background}");
            Assert.True(Rgb.Contrast(secondary, background) >= 4.5, $"secondary text on {background}");
        }
        Assert.True(Rgb.Contrast(shades.TextOnFill, shades.Fill) >= 4.5, $"{shades.TextOnFill} on fill {shades.Fill}");
    }

    [Fact]
    public void Yellow_gets_dark_text_and_blue_gets_white_text()
    {
        Assert.Equal(Rgb.Black, ColorPalette.Find("illuminating").ShadesFor(false)!.TextOnFill);
        Assert.Equal(Rgb.White, ColorPalette.Find("classic-blue").ShadesFor(false)!.TextOnFill);
    }

    [Fact]
    public void The_holiday_mix_keeps_its_own_window_and_bar_colours()
    {
        var light = ColorPalette.Find("holiday").ShadesFor(false)!;
        var dark = ColorPalette.Find("holiday").ShadesFor(true)!;
        Assert.Equal("#FFD9C4", light.BarBackground.ToString());
        Assert.Equal("#14213D", dark.WindowBackground.ToString());
        Assert.Equal(Rgb.White, light.TextOnFill); // on the teal
        Assert.Equal(Rgb.Black, dark.TextOnFill); // on the coral
    }

    [Fact]
    public void The_windows_accent_needs_no_shades_and_unknown_keys_fall_back_to_it()
    {
        Assert.Null(ColorPalette.Find("windows").ShadesFor(true));
        Assert.Equal(ColorPalette.WindowsKey, ColorPalette.Find("nonsense").Key);
    }

    [Theory]
    [MemberData(nameof(Palettes))]
    public void Every_palette_visibly_tints_the_window_and_more_so_the_bars(string key, bool dark)
    {
        var shades = ColorPalette.Find(key).ShadesFor(dark)!;
        var neutral = dark ? ColorPalette.DarkBackground : ColorPalette.LightBackground;

        Assert.NotEqual(neutral, shades.WindowBackground);
        Assert.NotEqual(shades.WindowBackground, shades.BarBackground);
    }

    [Fact]
    public void Mixing_blends_between_two_colours()
    {
        Assert.Equal(Rgb.Black, Rgb.Black.Mix(Rgb.White, 0));
        Assert.Equal(Rgb.White, Rgb.Black.Mix(Rgb.White, 1));
        Assert.Equal("#808080", Rgb.Black.Mix(Rgb.White, 0.5).ToString());
    }

    [Fact]
    public void Lightening_keeps_the_hue()
    {
        Assert.Equal("#0F4C81", Rgb.Parse("#0F4C81").Lighten(0).ToString());
        Assert.Equal(Rgb.White, Rgb.Parse("#0F4C81").Lighten(1));
        Assert.Equal(21, Rgb.Contrast(Rgb.Black, Rgb.White), 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Globe_has_a_dark_sea_and_a_bright_plane_for_every_palette(bool dark)
    {
        foreach (var palette in ColorPalette.All.Where(p => p.Color is not null))
        {
            var g = palette.Globe(dark);
            Assert.True(Rgb.Contrast(g.Sea, g.Land) >= 1.5, palette.Key);
            Assert.True(Rgb.Contrast(g.Sea, g.Bright) >= 4.5, palette.Key);
        }
        Assert.Equal("#FF7A3D", ColorPalette.Find("holiday").Globe(dark).Land.ToString());
    }
}

public class PoolPartyPaletteTests
{
    private static readonly ColorPalette Pool = ColorPalette.Find("pool-party");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Orange_is_the_button_colour_and_yellow_and_red_report_problems(bool dark)
    {
        var shades = Pool.ShadesFor(dark)!;
        Assert.Equal("#FF741F", shades.Button.ToString());
        Assert.Equal(Rgb.Black, shades.TextOnButton);
        Assert.Equal("#EFE237", shades.Warning.ToString());
        Assert.Equal("#BD162C", shades.Error.ToString());
        Assert.True(Rgb.Contrast(shades.WarningInk!.Value, shades.BarBackground) >= 3);
        Assert.True(Rgb.Contrast(shades.ErrorInk!.Value, shades.BarBackground) >= 3);
        Assert.Equal(4, shades.Accents.Count);
        Assert.DoesNotContain(shades.Error!.Value, shades.Accents);
        Assert.Equal(shades.AccentFor("Beach"), shades.AccentFor("beach"));
    }

    [Fact]
    public void Other_palettes_keep_their_accent_buttons_and_Windows_severity_colours()
    {
        var shades = ColorPalette.Find("holiday").ShadesFor(false)!;
        Assert.Equal(shades.Fill, shades.Button);
        Assert.Null(shades.Warning);
        Assert.Null(shades.AccentFor("Beach"));
    }
}

public class BirdsOfAFeatherPaletteTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Amphibious_buttons_gold_warnings_and_Windows_red(bool dark)
    {
        var shades = ColorPalette.Find("birds-of-a-feather").ShadesFor(dark)!;
        Assert.Equal("#40816D", shades.Button.ToString());
        Assert.True(Rgb.Contrast(shades.TextOnButton, shades.Button) >= 4.5);
        Assert.Equal("#BB9311", shades.Warning.ToString());
        Assert.Null(shades.Error);
        Assert.Equal(5, shades.Accents.Count);
    }
}

public class PowderedPastelPaletteTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PeachButtonsWithDarkText_LemonWarnings_StandardRedErrors(bool dark)
    {
        var shades = ColorPalette.Find("powdered-pastel").ShadesFor(dark)!;

        Assert.Equal("#E5AF97", shades.Button.ToString());
        Assert.Equal(Rgb.Black, shades.TextOnButton);
        Assert.Equal("#F5EAC8", shades.Warning.ToString());
        Assert.True(Rgb.Contrast(shades.WarningInk!.Value, shades.BarBackground) >= 3);
        Assert.Null(shades.Error);
        Assert.Equal(4, shades.Accents.Count);
    }
}

public class LightAndShadowPaletteTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VioletButtons_GoldenWarnings_StandardRedErrors(bool dark)
    {
        var shades = ColorPalette.Find("light-and-shadow").ShadesFor(dark)!;

        Assert.Equal("#A893AB", shades.Button.ToString());
        Assert.Equal(Rgb.Black, shades.TextOnButton);
        Assert.Equal("#D6CE93", shades.Warning.ToString());
        Assert.True(Rgb.Contrast(shades.WarningInk!.Value, shades.BarBackground) >= 3);
        Assert.Null(shades.Error);
        Assert.Equal(4, shades.Accents.Count);
    }
}
