using System;
using System.Collections.Generic;
using DiskChecker.TUI.Services;
using Spectre.Console;
using Xunit;

namespace DiskChecker.Tui.Tests;

public sealed class TuiThemeTests
{
    private static Func<string, string?> Env(Dictionary<string, string> values) =>
        key => values.TryGetValue(key, out var value) ? value : null;

    [Theory]
    [InlineData("light", TuiThemeVariant.Light)]
    [InlineData("HIGH-CONTRAST", TuiThemeVariant.HighContrast)]
    [InlineData("kontrast", TuiThemeVariant.HighContrast)]
    [InlineData("dark", TuiThemeVariant.Dark)]
    [InlineData("nonsense", TuiThemeVariant.Dark)]
    public void ResolveVariant_MapsExplicitThemeNames(string requested, TuiThemeVariant expected)
    {
        Assert.Equal(expected, TuiThemeEngine.ResolveVariant(requested, Env(new())));
    }

    [Fact]
    public void ResolveVariant_ReadsEnvironmentOverride()
    {
        Assert.Equal(TuiThemeVariant.Light,
            TuiThemeEngine.ResolveVariant(null, Env(new() { ["DISKCHECKER_THEME"] = "light" })));
        Assert.Equal(TuiThemeVariant.Light,
            TuiThemeEngine.ResolveVariant("auto", Env(new() { ["DISKCHECKER_THEME"] = "light" })));
    }

    [Fact]
    public void ResolveVariant_ExplicitPreferenceOverridesEnvironment()
    {
        Assert.Equal(TuiThemeVariant.Dark,
            TuiThemeEngine.ResolveVariant("dark", Env(new() { ["DISKCHECKER_THEME"] = "light" })));
    }

    [Theory]
    [InlineData("dumb", "", "", TuiColorMode.Monochrome)]
    [InlineData("xterm-256color", "truecolor", "", TuiColorMode.TrueColor)]
    [InlineData("xterm-256color", "", "", TuiColorMode.Ansi256)]
    [InlineData("xterm", "", "", TuiColorMode.Ansi16)]
    public void DetectColorMode_HonorsTerminalCapabilities(string term, string colorTerm, string noColor,
        TuiColorMode expected)
    {
        var env = new Dictionary<string, string> { ["TERM"] = term, ["COLORTERM"] = colorTerm };
        if (!string.IsNullOrEmpty(noColor)) env["NO_COLOR"] = noColor;
        Assert.Equal(expected, TuiThemeEngine.DetectColorMode(Env(env), outputRedirected: false));
    }

    [Fact]
    public void DetectColorMode_NoColorAlwaysWins()
    {
        var env = new Dictionary<string, string>
        {
            ["TERM"] = "xterm-256color", ["COLORTERM"] = "truecolor", ["NO_COLOR"] = "1"
        };
        Assert.Equal(TuiColorMode.Monochrome, TuiThemeEngine.DetectColorMode(Env(env), false));
    }

    [Fact]
    public void DetectUnicodeSupport_RespectsAsciiOverrideAndLocale()
    {
        Assert.False(TuiThemeEngine.DetectUnicodeSupport(Env(new() { ["DISKCHECKER_ASCII"] = "1" })));
        Assert.False(TuiThemeEngine.DetectUnicodeSupport(Env(new() { ["TERM"] = "dumb" })));
        Assert.True(TuiThemeEngine.DetectUnicodeSupport(Env(new() { ["LANG"] = "cs_CZ.UTF-8" })));
    }

    [Fact]
    public void Palettes_DistinguishLightDarkHighContrastAndFallback()
    {
        var dark = TuiThemeEngine.ResolvePalette(TuiThemeVariant.Dark, TuiColorMode.TrueColor);
        var light = TuiThemeEngine.ResolvePalette(TuiThemeVariant.Light, TuiColorMode.TrueColor);
        var contrast = TuiThemeEngine.ResolvePalette(TuiThemeVariant.HighContrast, TuiColorMode.Ansi16);
        var mono = TuiThemeEngine.ResolvePalette(TuiThemeVariant.Dark, TuiColorMode.Monochrome);

        Assert.NotEqual(dark.Text, light.Text);
        Assert.True(dark.UsesTrueColor);
        Assert.True(light.UsesTrueColor);
        Assert.False(contrast.UsesTrueColor);
        Assert.Equal(Color.White, contrast.Text);
        Assert.Equal(Color.Red, contrast.Danger);
        Assert.False(mono.UsesTrueColor);
        Assert.Equal(Color.Grey, mono.Primary);
    }

    [Fact]
    public void Glyphs_FallBackToAsciiWhenUnicodeUnavailable()
    {
        var oldVariant = TuiThemeManager.Current;
        var oldGrey = TuiThemeManager.ColorMode;
        try
        {
            TuiThemeManager.ApplyForTests(TuiThemeVariant.Dark, TuiColorMode.Ansi16, unicode: false);
            Assert.False(TuiThemeManager.SupportsUnicode);
            Assert.Equal(TuiGlyphs.Ascii, TuiThemeManager.Glyphs);
            Assert.Equal("[D]", TuiThemeManager.Glyphs.Disk);
            Assert.Equal("->", TuiThemeManager.Glyphs.Arrow);
            TuiThemeManager.SetVariant(TuiThemeVariant.HighContrast);
            Assert.Equal(Color.Aqua, TuiTheme.Primary);
        }
        finally
        {
            TuiThemeManager.ApplyForTests(oldVariant, oldGrey, unicode: true);
            TuiThemeManager.ResetFromEnvironment();
        }
    }
}
