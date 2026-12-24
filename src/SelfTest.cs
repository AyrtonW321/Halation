using System;
using System.Drawing;
using System.Linq;

static class SelfTest
{
    const int Rate = 48000;

    public static int Run()
    {
        try
        {
            // Kicks at 120 bpm, at normal and very low volume: high on the hit, low before the next.
            foreach (double volume in new[] { 0.8, 0.02, 0.002 })
            {
                var beat = new BeatDetector(Rate);
                Play(beat, 4, t => volume * Kick(t % 0.5));
                float high = 0;
                for (int i = 0; i < 5; i++) { Play(beat, 0.02, t => volume * Kick(t + i * 0.02)); high = Math.Max(high, beat.Pulse); }
                Play(beat, 0.38, t => volume * Kick(t + 0.1));
                Check(high > 0.8 && beat.Pulse < 0.25, "kick at volume " + volume + ": " + high + " then " + beat.Pulse);
            }
            var steady = new BeatDetector(Rate);
            Play(steady, 5, t => 0.5 * Math.Sin(2 * Math.PI * 80 * t));
            Check(steady.Pulse < 0.15, "steady tone pulses: " + steady.Pulse);
            var silent = new BeatDetector(Rate);
            Play(silent, 1, t => 0);
            Check(silent.Pulse == 0, "silence pulses");

            using (var cover = new Bitmap(100, 100))
            using (var g = Graphics.FromImage(cover))
            {
                g.Clear(Color.DarkRed);
                g.FillRectangle(Brushes.Navy, 0, 0, 100, 40);
                var p = Palette.FromCover(cover);
                Check(p[0].R == 255 && p[0].B < 100 && p[1].B == 255 && p[1].R < 100, "red and blue cover: " + p[0] + p[1]);
                Check(p.Length == 5 && p.Distinct().Count() == 5, "two-color cover fills to five");

                var five = new[] { Brushes.Red, Brushes.Gold, Brushes.LimeGreen, Brushes.DodgerBlue, Brushes.MediumOrchid };
                for (int i = 0; i < 5; i++) g.FillRectangle(five[i], i * 20, 0, 20, 100);
                p = Palette.FromCover(cover);
                Check(p.Select(c => (int)c.GetHue() / 25).Distinct().Count() == 5, "five-color cover: " + string.Join(" ", p));
                Check(Palette.Strongest(p, 3).Length == 3, "color count");

                g.Clear(Color.Gray);
                Check(Palette.FromCover(cover) == Palette.Neutral, "gray cover");
                g.Clear(Color.Green);
                p = Palette.FromCover(cover);
                Check(p[0].G == 255 && p.Distinct().Count() == 5, "one-color cover: " + string.Join(" ", p));
            }

            var saved = new Settings { Enabled = false, MatchCover = false, Brightness = 42, Thickness = 15 };
            saved.ColorCount = 3;
            saved.Custom[1] = Color.FromArgb(1, 2, 3);
            saved.HiddenDisplays.Add(@"\\.\DISPLAY1");
            Check(string.Join("|", Settings.Parse(saved.Lines()).Lines()) == string.Join("|", saved.Lines()), "settings round trip");
            var damaged = Settings.Parse(new[] { "brightness=9000", "thickness=x", "colors=zz;", "colorcount=0", "junk" });
            Check(damaged.Brightness == 100 && damaged.Thickness == 8 && damaged.ColorCount == 1 && damaged.Custom.SequenceEqual(new Settings().Custom), "damaged settings");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    static double Kick(double t) { return Math.Exp(-t * 25) * Math.Sin(2 * Math.PI * 60 * t); }

    static void Play(BeatDetector beat, double seconds, Func<double, double> wave)
    {
        for (int i = 0; i < seconds * Rate; i++) beat.Add((float)wave((double)i / Rate));
    }

    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
}
