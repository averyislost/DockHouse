namespace Wheelhouse.Presentation.Services;

/// <summary>The big porthole's colours and light at one moment. Colours are #RRGGBB; places are in units of the drawing from the glass's middle.</summary>
/// <param name="Waves">The furthest first.</param>
/// <param name="Stars">How strongly the stars show, 0 to 1.</param>
/// <param name="Dark">1 = night: the sky's colours reach to the bottom and stars show all the way down. 0 = they end at the horizon.</param>
/// <param name="Light">The sun or the moon; <paramref name="Glow"/> is the light round it.</param>
/// <param name="Shown">How strongly the sun or moon shows, 0 to 1: it fades as it goes under.</param>
public sealed record PortholeSky(string Top, string Middle, string Bottom, IReadOnlyList<string> Waves, string Crest,
    double Stars, double Dark, string Light, string Glow, double X, double Y, double Size, double Shown)
{
    /// <summary>The stars and the bright spots on the drops, at any hour.</summary>
    public const string Star = "#EAF6F7";

    private sealed record Look(string Top, string Middle, string Bottom, string[] Waves, string Crest, double Stars, double Dark, string Light, string Glow, double Size);

    // One blue sea in four lights, chosen by averyislost from docs/mockups/porthole-skies.html. Nothing here follows the accent colour.
    private static readonly Look
        Dawn = new("#34457C", "#B08CB0", "#FFD0A6", ["#82ABBD", "#4B82A0", "#2C5F80", "#1A405B", "#0D2538"], "#F3E6DA", 0.3, 0, "#FFF0D8", "#FFD9A8", 40),
        Day = new("#3F8AD8", "#8CC2EE", "#DFF0FA", ["#6BBBD6", "#3493BC", "#1D709B", "#134F75", "#0B304A"], "#E4F5FC", 0, 0, "#FFFBEA", "#FFF6D0", 40),
        Dusk = new("#2B2A60", "#A64B72", "#FF9354", ["#5F88A0", "#386786", "#224A69", "#15334C", "#0B1E30"], "#FFD9BC", 0.35, 0, "#FFD9A0", "#FF9A4E", 46),
        Night = new("#14304F", "#0D2038", "#081422", ["#296A8A", "#1B4F6C", "#123952", "#0C273B", "#081827"], "#BFDFEC", 1, 1, "#EAF6F7", "#BFDDEA", 44);

    /// <summary>Which look at which hour; in between, one glides into the next.</summary>
    private static readonly (double Hour, Look Look)[] Hours = [(0, Night), (6, Night), (7, Dawn), (8, Day), (18, Day), (19, Dusk), (20, Night), (24, Night)];

    /// <summary>The sun's own colour: it never turns into the moon's.</summary>
    private static readonly (double Hour, Look Look)[] Sunlight = [(6, Dawn), (7, Dawn), (8, Day), (18, Day), (19, Dusk), (20, Dusk)];

    private static readonly (double Hour, double X, double Y)[]
        Sun = [(6, -224, 70), (7, -190, -42), (8, -156, -95), (10, -89, -170), (13, 13, -215), (16, 114, -170), (18, 181, -90), (19, 215, -34), (20, 249, 70)],
        Moon = [(20, -230, 70), (21, -190, -40), (23, -90, -150), (25, 0, -190), (27, 110, -165), (29, 215, -60), (30, 240, 70)];

    /// <summary>The sky at an hour of the day by the computer's clock, 0 to 24; the same all year.</summary>
    public static PortholeSky At(double hour)
    {
        hour = double.IsFinite(hour) ? (hour % 24 + 24) % 24 : 0;
        var (i, s) = Between(Hours, h => h.Hour, hour);
        var (a, b) = (Hours[i].Look, Hours[i + 1].Look);
        s = s * s * (3 - 2 * s);   // starts and ends gently

        var day = hour is >= 6 and < 20;
        var path = day ? Sun : Moon;
        var on = hour < 6 ? hour + 24 : hour;   // the moon's night runs past midnight
        var (p, w) = Between(path, x => x.Hour, on);
        var (from, to, share) = (Night, Night, 0.0);
        if (day)
        {
            var (k, z) = Between(Sunlight, x => x.Hour, hour);
            (from, to, share) = (Sunlight[k].Look, Sunlight[k + 1].Look, z);
        }
        string Mix(string x, string y) => AccentPalette.Mix(x, y, s);
        return new(Mix(a.Top, b.Top), Mix(a.Middle, b.Middle), Mix(a.Bottom, b.Bottom), [.. a.Waves.Zip(b.Waves, Mix)], Mix(a.Crest, b.Crest),
            double.Lerp(a.Stars, b.Stars, s), double.Lerp(a.Dark, b.Dark, s),
            AccentPalette.Mix(from.Light, to.Light, share), AccentPalette.Mix(from.Glow, to.Glow, share),
            double.Lerp(path[p].X, path[p + 1].X, w), double.Lerp(path[p].Y, path[p + 1].Y, w), double.Lerp(from.Size, to.Size, share),
            Math.Clamp(Math.Min(on - path[0].Hour, path[^1].Hour - on) * 4, 0, 1));
    }

    private static (int Index, double Share) Between<T>(T[] table, Func<T, double> hour, double at)
    {
        var i = 0;
        while (i < table.Length - 2 && at >= hour(table[i + 1])) i++;
        return (i, Math.Clamp((at - hour(table[i])) / (hour(table[i + 1]) - hour(table[i])), 0, 1));
    }
}
