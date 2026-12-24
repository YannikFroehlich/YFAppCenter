using System.Windows;
using System.Windows.Media;

namespace YFAppCenter;

/// <summary>Akzentfarben der Oberfläche. Alle sind hell genug, dass dunkle Schrift darauf lesbar bleibt.</summary>
public static class Accents
{
    public const string FromCover = "cover";

    public static readonly IReadOnlyDictionary<string, Color> Fixed = new Dictionary<string, Color>
    {
        ["Violett"] = Color.FromRgb(0x9B, 0x8C, 0xFF),
        ["Koralle"] = Color.FromRgb(0xFF, 0x7F, 0x66),
        ["Bernstein"] = Color.FromRgb(0xFF, 0xB8, 0x4D),
        ["Minze"] = Color.FromRgb(0x4F, 0xD8, 0xA4),
        ["Himmel"] = Color.FromRgb(0x5A, 0xB8, 0xFF),
        ["Rosé"] = Color.FromRgb(0xFF, 0x84, 0xB7)
    };

    /// <summary>Setzt die Akzentfarbe der ganzen App.</summary>
    /// <param name="cover">Farbe der App auf der Startbühne; zählt nur bei der Einstellung „Passend zum Cover“.</param>
    public static void Apply(string name, Color? cover)
    {
        var color = Fixed.TryGetValue(name, out var chosen) ? chosen : cover is { } found ? Readable(found) : Fixed["Violett"];
        var resources = Application.Current.Resources;
        if (resources["AccentBrush"] is SolidColorBrush current && current.Color == color)
        {
            return;
        }

        resources["AccentBrush"] = Frozen(color);
        resources["AccentSoftBrush"] = Frozen(Color.FromArgb(0x2E, color.R, color.G, color.B));
    }

    /// <summary>Hellt eine Farbe auf, bis sie sich vom dunklen Grund abhebt; Grautöne ergeben die Standardfarbe.</summary>
    internal static Color Readable(Color color)
    {
        var max = Math.Max(color.R, Math.Max(color.G, color.B));
        if (max - Math.Min(color.R, Math.Min(color.G, color.B)) < 24)
        {
            return Fixed["Violett"];
        }

        // Erst voll aussteuern, dann in kleinen Schritten Richtung Weiß.
        double r = color.R * 255.0 / max, g = color.G * 255.0 / max, b = color.B * 255.0 / max;
        while (Luminance(r, g, b) < 0.3)
        {
            (r, g, b) = (r + (255 - r) * 0.08, g + (255 - g) * 0.08, b + (255 - b) * 0.08);
        }

        return Color.FromRgb((byte)r, (byte)g, (byte)b);
    }

    internal static double Luminance(double r, double g, double b)
    {
        return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);

        static double Linear(double value) => value / 255 <= 0.03928 ? value / 255 / 12.92 : Math.Pow((value / 255 + 0.055) / 1.055, 2.4);
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
