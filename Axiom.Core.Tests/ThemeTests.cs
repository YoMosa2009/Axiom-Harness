using Malx_AI;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>The look: a neutral default theme with green accents that every text can be read on, and a chosen theme that stays chosen.</summary>
public sealed class ThemeTests
{
    [Fact]
    public void TheDefaultThemeKeepsItsStoredIdAndWearsTheNewColours()
    {
        AppThemePalette theme = AppTheme.Resolve("axiom-dark"); // Stored in people's settings since the theme picker exists.
        Assert.Same(AppTheme.Palettes[0], theme);
        Assert.Equal("#161716", theme.Background);
        Assert.Equal("#6CC24A", theme.Accent);
        Assert.Equal("#14170F", theme.OnAccent); // Text on the green is never white.
        Assert.Equal("nord", AppTheme.Resolve("nord").Id);
    }

    [Fact]
    public void LargeAreasOfTheDefaultThemeHaveNoGreenTint()
    {
        AppThemePalette theme = AppTheme.Palettes[0];
        foreach (string colour in new[] { theme.Background, theme.Surface, theme.SurfaceRaised, theme.SurfaceHover, theme.SurfaceSunken, theme.Border })
        {
            int[] parts = [Convert.ToInt32(colour[1..3], 16), Convert.ToInt32(colour[3..5], 16), Convert.ToInt32(colour[5..7], 16)];
            Assert.True(parts.Max() - parts.Min() <= 2, colour);
        }
    }

    [Fact]
    public void TextOfTheDefaultThemeCanBeRead()
    {
        AppThemePalette theme = AppTheme.Palettes[0];
        foreach (string surface in new[] { theme.Background, theme.Surface, theme.SurfaceRaised, theme.SurfaceSunken })
        {
            Assert.True(Contrast(theme.Text, surface) >= 7);
            Assert.True(Contrast(theme.TextSecondary, surface) >= 4.5);
            Assert.True(Contrast(theme.TextMuted, surface) >= 4.5);
            Assert.True(Contrast(theme.Accent, surface) >= 4.5);
            Assert.True(Contrast(theme.AccentBright, surface) >= 4.5 && Contrast(theme.AccentMuted, surface) >= 4.5);
        }
        Assert.True(Contrast(theme.OnAccent, theme.Accent) >= 4.5);
        Assert.True(Contrast(theme.AccentBright, theme.AccentSoft) >= 4.5);
    }

    private static double Contrast(string a, string b)
    {
        double x = Light(a), y = Light(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);

        static double Light(string hex)
        {
            double Part(int at)
            {
                double c = Convert.ToInt32(hex.Substring(at, 2), 16) / 255.0;
                return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Part(1) + 0.7152 * Part(3) + 0.0722 * Part(5);
        }
    }
}
