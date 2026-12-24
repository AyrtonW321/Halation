using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

static class Palette
{
    public const int Max = 5;

    // For black and white covers.
    public static readonly Color[] Neutral =
    {
        Color.White, Color.FromArgb(196, 204, 220), Color.FromArgb(255, 240, 225), Color.FromArgb(170, 180, 200), Color.FromArgb(230, 232, 240)
    };

    // The strongest few, ordered by hue so neighbors around the screen blend cleanly.
    public static Color[] Strongest(Color[] cover, int count)
    {
        return cover.Take(count).OrderBy(c => c.GetHue()).ToArray();
    }

    // Finds the clearly different hues in a cover, strongest first. Always returns Max colors.
    public static Color[] FromCover(Image cover)
    {
        const int Size = 48, Bins = 24;
        var weight = new double[Bins];
        var rgb = new double[Bins, 3];
        double total = 0;
        using (var small = new Bitmap(cover, Size, Size))
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    Color c = small.GetPixel(x, y);
                    double max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
                    if (max < 40 || (max - min) / max < 0.2) continue;
                    double w = (max - min) / 255;
                    int bin = (int)(c.GetHue() / 360 * Bins) % Bins;
                    weight[bin] += w;
                    total += w;
                    rgb[bin, 0] += w * c.R;
                    rgb[bin, 1] += w * c.G;
                    rgb[bin, 2] += w * c.B;
                }
        if (total < Size * Size * 0.01) return Neutral;

        var bins = new List<int>();
        foreach (int bin in Enumerable.Range(0, Bins).Where(b => weight[b] > total * 0.02).OrderByDescending(b => weight[b]))
            if (bins.Count < Max && bins.All(b => Math.Min(Math.Abs(b - bin), Bins - Math.Abs(b - bin)) > 1)) bins.Add(bin);

        var colors = bins.Select(b => Vivid(rgb, weight, b)).ToList();
        // A cover with fewer hues fills up with paler versions of its own.
        for (int i = 0; colors.Count < Max; i++)
            colors.Add(FromHue(colors[i].GetHue(), Saturation(colors[i]) * 0.6));
        return colors.ToArray();
    }

    // Light needs full brightness; dark cover colors would show up as nothing.
    static Color Vivid(double[,] rgb, double[] weight, int bin)
    {
        Color c = Color.FromArgb((int)(rgb[bin, 0] / weight[bin]), (int)(rgb[bin, 1] / weight[bin]), (int)(rgb[bin, 2] / weight[bin]));
        return FromHue(c.GetHue(), Math.Max(0.65, Saturation(c)));
    }

    static double Saturation(Color c)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
        return (max - min) / max;
    }

    static Color FromHue(double hue, double saturation)
    {
        Func<double, int> channel = n =>
        {
            double k = (n + hue / 60) % 6;
            return (int)Math.Round(255 * (1 - saturation * Math.Max(0, Math.Min(1, Math.Min(k, 4 - k)))));
        };
        return Color.FromArgb(channel(5), channel(3), channel(1));
    }
}
