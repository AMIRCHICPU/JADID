using System.Globalization;

namespace ParvazDM.Presentation.Theming;

/// <summary>sRGB color without any UI framework dependency.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static Rgb Parse(string hex)
    {
        string h = hex.Trim().TrimStart('#');
        if (h.Length == 3) h = string.Concat(h.Select(c => new string(c, 2)));
        if (h.Length == 8) h = h[2..]; // #AARRGGBB
        if (h.Length != 6 || !int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v))
            throw new FormatException($"Not a color: {hex}");
        return new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public static bool TryParse(string? hex, out Rgb color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        try { color = Parse(hex); return true; }
        catch (FormatException) { return false; }
    }

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>WCAG relative luminance.</summary>
    public double Luminance
    {
        get
        {
            static double Ch(byte c)
            {
                double s = c / 255.0;
                return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Ch(R) + 0.7152 * Ch(G) + 0.0722 * Ch(B);
        }
    }

    public static double Contrast(Rgb a, Rgb b)
    {
        double l1 = a.Luminance, l2 = b.Luminance;
        if (l1 < l2) (l1, l2) = (l2, l1);
        return (l1 + 0.05) / (l2 + 0.05);
    }

    /// <summary>Linear mix: t = 0 returns this color, t = 1 returns <paramref name="other"/>.</summary>
    public Rgb Mix(Rgb other, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new Rgb(
            (byte)Math.Round(R + (other.R - R) * t),
            (byte)Math.Round(G + (other.G - G) * t),
            (byte)Math.Round(B + (other.B - B) * t));
    }

    public static readonly Rgb White = new(255, 255, 255);
    public static readonly Rgb Black = new(0, 0, 0);
}

/// <summary>Every color the UI reads. Views never hard-code colors; they use these tokens.</summary>
public sealed record ThemeTokens
{
    public required bool IsDark { get; init; }
    public required Rgb Background { get; init; }
    public required Rgb Surface { get; init; }
    public required Rgb SurfaceRaised { get; init; }
    public required Rgb SurfaceHover { get; init; }
    public required Rgb Stroke { get; init; }
    public required Rgb TextPrimary { get; init; }
    public required Rgb TextSecondary { get; init; }
    public required Rgb TextDisabled { get; init; }
    public required Rgb Accent { get; init; }
    public required Rgb AccentHover { get; init; }
    public required Rgb AccentPressed { get; init; }
    /// <summary>Text or icons placed on an <see cref="Accent"/> fill; always at least 4.5:1.</summary>
    public required Rgb OnAccent { get; init; }
    /// <summary>Accent used as text or icon on <see cref="Surface"/>; always at least 4.5:1.</summary>
    public required Rgb AccentText { get; init; }
    /// <summary>Tinted background for selected rows and chips.</summary>
    public required Rgb AccentSubtle { get; init; }
    public required Rgb Success { get; init; }
    public required Rgb Warning { get; init; }
    public required Rgb Danger { get; init; }
}

public static class ThemePalette
{
    public const string Custom = "Custom";

    /// <summary>Preset accents in the order shown in Settings.</summary>
    public static readonly IReadOnlyList<(string Name, Rgb Color)> Presets =
    [
        ("Purple", Rgb.Parse("#8B5CF6")),
        ("Blue", Rgb.Parse("#3B82F6")),
        ("Emerald", Rgb.Parse("#10B981")),
        ("Orange", Rgb.Parse("#F97316")),
        ("Red", Rgb.Parse("#EF4444")),
        ("Pink", Rgb.Parse("#EC4899")),
    ];

    public static Rgb ResolveAccent(string preset, string customHex)
    {
        if (preset == Custom && Rgb.TryParse(customHex, out var custom)) return custom;
        foreach (var (name, color) in Presets)
            if (name == preset) return color;
        return Presets[0].Color;
    }

    public static ThemeTokens Build(Rgb accent, bool dark)
    {
        Rgb background, surface, raised, hover, stroke, text, textSecondary, textDisabled;
        if (dark)
        {
            background = Rgb.Parse("#0F1014");
            surface = Rgb.Parse("#17181D");
            raised = Rgb.Parse("#1F2027");
            hover = Rgb.Parse("#262832");
            stroke = Rgb.Parse("#2E3039");
            text = Rgb.Parse("#F4F4F6");
            textSecondary = Rgb.Parse("#A9ABB6");
            textDisabled = Rgb.Parse("#6B6E7A");
        }
        else
        {
            background = Rgb.Parse("#F5F6F8");
            surface = Rgb.Parse("#FFFFFF");
            raised = Rgb.Parse("#FAFAFB");
            hover = Rgb.Parse("#EEF0F3");
            stroke = Rgb.Parse("#E2E4E9");
            text = Rgb.Parse("#16171C");
            textSecondary = Rgb.Parse("#5B5E6B");
            textDisabled = Rgb.Parse("#9A9DA8");
        }

        // Keep the fill recognisable but make sure text on it stays readable.
        Rgb fill = accent;
        Rgb onAccent = BestTextOn(fill);
        for (int i = 0; i < 20 && Rgb.Contrast(fill, onAccent) < 4.5; i++)
        {
            fill = onAccent == Rgb.White ? fill.Mix(Rgb.Black, 0.06) : fill.Mix(Rgb.White, 0.06);
            onAccent = BestTextOn(fill);
        }

        Rgb accentText = EnsureContrast(accent, surface, 4.5);
        Rgb hoverFill = dark ? fill.Mix(Rgb.White, 0.10) : fill.Mix(Rgb.Black, 0.08);
        Rgb pressedFill = dark ? fill.Mix(Rgb.Black, 0.12) : fill.Mix(Rgb.Black, 0.16);

        return new ThemeTokens
        {
            IsDark = dark,
            Background = background,
            Surface = surface,
            SurfaceRaised = raised,
            SurfaceHover = hover,
            Stroke = stroke,
            TextPrimary = text,
            TextSecondary = textSecondary,
            TextDisabled = textDisabled,
            Accent = fill,
            AccentHover = hoverFill,
            AccentPressed = pressedFill,
            OnAccent = onAccent,
            AccentText = accentText,
            AccentSubtle = surface.Mix(accent, dark ? 0.18 : 0.12),
            Success = EnsureContrast(Rgb.Parse(dark ? "#34D399" : "#059669"), surface, 4.5),
            Warning = EnsureContrast(Rgb.Parse(dark ? "#FBBF24" : "#B45309"), surface, 4.5),
            Danger = EnsureContrast(Rgb.Parse(dark ? "#F87171" : "#DC2626"), surface, 4.5),
        };
    }

    /// <summary>White or near-black, whichever reads better on <paramref name="fill"/>.</summary>
    public static Rgb BestTextOn(Rgb fill) =>
        Rgb.Contrast(fill, Rgb.White) >= Rgb.Contrast(fill, Rgb.Black) ? Rgb.White : Rgb.Black;

    /// <summary>Move <paramref name="color"/> towards white or black until it reaches the contrast ratio against <paramref name="background"/>.</summary>
    public static Rgb EnsureContrast(Rgb color, Rgb background, double ratio)
    {
        if (Rgb.Contrast(color, background) >= ratio) return color;
        Rgb target = background.Luminance < 0.5 ? Rgb.White : Rgb.Black;
        for (double t = 0.05; t <= 1.0; t += 0.05)
        {
            var c = color.Mix(target, t);
            if (Rgb.Contrast(c, background) >= ratio) return c;
        }
        return target;
    }
}
