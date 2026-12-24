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
            TestBeatAndAudio();
            TestColorMover();
            TestPalette();
            TestSettings();
            TestLooks();
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    static void TestBeatAndAudio()
    {
        // Kicks at 120 bpm, at normal and very low volume: high on the hit, low before the next, 1 beat per kick.
        foreach (double volume in new[] { 0.8, 0.02, 0.002 })
        {
            var beat = new BeatDetector(Rate);
            Play(beat, 2, t => volume * Kick(t % 0.5));
            int before = beat.Beats;
            Play(beat, 4, t => volume * Kick(t % 0.5));
            int counted = beat.Beats - before;
            Check(counted == 8, "beat count at volume " + volume + ": expected 8, got " + counted);

            float high = 0;
            for (int i = 0; i < 5; i++) { Play(beat, 0.02, t => volume * Kick(t + i * 0.02)); high = Math.Max(high, beat.Pulse); }
            Play(beat, 0.38, t => volume * Kick(t + 0.1));
            Check(high > 0.8 && beat.Pulse < 0.25, "kick at volume " + volume + ": " + high + " then " + beat.Pulse);
        }

        var steady = new BeatDetector(Rate);
        Play(steady, 1, t => 0.5 * Math.Sin(2 * Math.PI * 80 * t));
        int steadyBefore = steady.Beats;
        Play(steady, 4, t => 0.5 * Math.Sin(2 * Math.PI * 80 * t));
        Check(steady.Pulse < 0.15, "steady tone pulses: " + steady.Pulse);
        Check(steady.Beats == steadyBefore, "steady tone counted beats: " + (steady.Beats - steadyBefore));

        var silent = new BeatDetector(Rate);
        Play(silent, 1, t => 0);
        Check(silent.Pulse == 0 && silent.Beats == 0, "silence pulses or counts beats");

        // Low Spotify volume still scales bands and wave up to useful height.
        var quietMusic = new BeatDetector(Rate);
        var bands = new float[BeatDetector.BandCount];
        var wave = new float[BeatDetector.WaveCount];
        Play(quietMusic, 0.5, t => 0.002 * Music(t));
        for (int f = 0; f < 10; f++) { Play(quietMusic, 0.03, t => 0.002 * Music(t + f * 0.03)); quietMusic.FillBands(bands); quietMusic.FillWave(wave); }
        Check(bands.Max() > 0.5f, "low volume bands too small: " + bands.Max());
        Check(wave.Max(v => Math.Abs(v)) > 0.35f, "low volume wave too small: " + wave.Max(v => Math.Abs(v)));
    }

    static void TestColorMover()
    {
        var mover = new ColorMover();
        // Beats 1..3 do not move.
        for (int b = 0; b < 4; b++) Check(!mover.Update(b, 0.03f, true, 5), "moved before 4 beats");
        Check(mover.Shift == 0f, "shift not 0 before 4 beats");

        // Beat 4 triggers a 0.5s eased slide of 1 step.
        Check(mover.Update(4, 0.25f, true, 5), "did not start slide on beat 4");
        Check(mover.Shift > 0.4f && mover.Shift < 0.6f, "midpoint shift: " + mover.Shift);
        Check(mover.Update(4, 0.25f, true, 5), "did not finish slide");
        Check(Math.Abs(mover.Shift - 1f) < 0.001f, "end shift: " + mover.Shift);
        Check(!mover.Update(4, 0.03f, true, 5), "kept moving after slide finished");

        // Beat 8 slides another step.
        Check(mover.Update(8, 0.5f, true, 5), "did not move on beat 8");
        Check(Math.Abs(mover.Shift - 2f) < 0.001f, "second slide shift: " + mover.Shift);

        // Single color or disabled does no work.
        var single = new ColorMover();
        Check(!single.Update(12, 0.5f, true, 1) && single.Shift == 0f, "moved with 1 color");
        var off = new ColorMover();
        Check(!off.Update(12, 0.5f, false, 5) && off.Shift == 0f, "moved when disabled");
    }

    static void TestPalette()
    {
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
            Check(p[0].G == 255 && p.Distinct().Count() == 5, "one-color cover: " + p[0]);
        }
    }

    static void TestSettings()
    {
        var saved = new Settings { Enabled = false, MatchCover = false, Look = Look.Blocks, MoveColors = false, Brightness = 42, Thickness = 15 };
        saved.ColorCount = 3;
        saved.Custom[1] = Color.FromArgb(1, 2, 3);
        saved.HiddenDisplays.Add(@"\\.\DISPLAY1");
        var parsed = Settings.Parse(saved.Lines());
        Check(string.Join("|", parsed.Lines()) == string.Join("|", saved.Lines()), "settings round trip");
        Check(parsed.Look == Look.Blocks && !parsed.MoveColors, "new settings round trip");

        // Old settings files without look or movecolors load with defaults.
        var old = Settings.Parse(new[] { "enabled=True", "matchcover=True", "colorcount=4", "brightness=80", "thickness=10" });
        Check(old.Look == Look.Glow && old.MoveColors && old.ColorCount == 4 && old.Brightness == 80 && old.Thickness == 10, "old settings compatibility");

        var damaged = Settings.Parse(new[] { "brightness=9000", "thickness=x", "colors=zz;", "colorcount=0", "look=bogus", "movecolors=maybe", "junk" });
        Check(damaged.Brightness == 100 && damaged.Thickness == 8 && damaged.ColorCount == 1 && damaged.Look == Look.Glow && damaged.MoveColors && damaged.Custom.SequenceEqual(new Settings().Custom), "damaged settings");
        var badEnumNum = Settings.Parse(new[] { "look=999" });
        Check(badEnumNum.Look == Look.Glow, "out-of-range look enum");
    }

    static void TestLooks()
    {
        var colors = new Settings().Custom;
        var lut0 = new int[ColorWheel.LutSize];
        var lut1 = new int[ColorWheel.LutSize];
        ColorWheel.BuildLut(colors, 0f, lut0);
        ColorWheel.BuildLut(colors, 1f, lut1);

        // Negative display coordinates mimic the secondary monitor layout.
        var screen = new Rectangle(-2560, -2, 1920, 1080);
        int t = 86;
        var areas = new[]
        {
            new Rectangle(screen.X, screen.Y, screen.Width, t),
            new Rectangle(screen.X, screen.Bottom - t, screen.Width, t),
            new Rectangle(screen.X, screen.Y + t, t, screen.Height - 2 * t),
            new Rectangle(screen.Right - t, screen.Y + t, t, screen.Height - 2 * t)
        };
        var edges = new[] { Edge.Top, Edge.Bottom, Edge.Left, Edge.Right };

        // Glow changes pixels when colors slide.
        var glow = new StripRenderer(screen, areas[0], Edge.Top, t, Look.Glow);
        glow.RenderGlow(lut0);
        int sample0 = glow.Pixels[t / 4 * glow.Width + glow.Width / 2];
        glow.RenderGlow(lut1);
        int sample1 = glow.Pixels[t / 4 * glow.Width + glow.Width / 2];
        Check(sample0 != 0 && sample1 != 0 && sample0 != sample1, "glow color shift did not change pixels");

        // Build loud, quieter, and silent audio frames from BeatDetector.
        var det = new BeatDetector(Rate);
        var loudBands = new float[BeatDetector.BandCount];
        var quietBands = new float[BeatDetector.BandCount];
        var silentBands = new float[BeatDetector.BandCount];
        var loudWave = new float[BeatDetector.WaveCount];
        var quietWave = new float[BeatDetector.WaveCount];
        var silentWave = new float[BeatDetector.WaveCount];

        for (int f = 0; f < 15; f++)
        {
            Play(det, 0.03, s => 0.9 * Music(s + f * 0.03));
            det.FillBands(loudBands);
            det.FillWave(loudWave);
        }
        Array.Copy(loudBands, quietBands, loudBands.Length);
        for (int f = 0; f < 12; f++)
        {
            Play(det, 0.03, s => 0.12 * Music(s + f * 0.03));
            det.FillBands(quietBands);
            det.FillWave(quietWave);
        }
        Array.Copy(quietBands, silentBands, quietBands.Length);
        Array.Copy(quietWave, silentWave, quietWave.Length);
        for (int f = 0; f < 40; f++)
        {
            Play(det, 0.03, s => 0);
            det.FillBands(silentBands);
            det.FillWave(silentWave);
        }

        foreach (Look look in new[] { Look.SmoothWave, Look.Lines, Look.Blocks, Look.Radio })
        {
            for (int e = 0; e < 4; e++)
            {
                Rectangle area = areas[e];
                Edge edge = edges[e];
                var r = new StripRenderer(screen, area, edge, t, look);
                var bounds = new Rectangle(0, 0, area.Width, area.Height);
                Rectangle dirty;

                r.RenderWave(lut0, loudBands, loudWave, true, out dirty);
                Check(bounds.Contains(dirty), look + " " + edge + " loud dirty outside strip: " + dirty);
                int loudReach = MeasureReach(r, look);
                CheckCornerClean(r, edge, t, look);

                r.RenderWave(lut0, quietBands, quietWave, false, out dirty);
                Check(dirty.IsEmpty || bounds.Contains(dirty), look + " " + edge + " quiet dirty outside strip: " + dirty);
                int quietReach = MeasureReach(r, look);

                r.RenderWave(lut0, silentBands, silentWave, false, out dirty);
                Check(dirty.IsEmpty || bounds.Contains(dirty), look + " " + edge + " silent dirty outside strip: " + dirty);
                int silentReach = MeasureReach(r, look);

                Check(loudReach > quietReach, look + " " + edge + " loud (" + loudReach + ") not taller than quiet (" + quietReach + ")");
                int maxSilent = look == Look.Radio ? 6 : 2;
                Check(silentReach <= maxSilent, look + " " + edge + " silence not flat: " + silentReach);
            }
        }
    }

    static int MeasureReach(StripRenderer r, Look look)
    {
        int minD = r.Depth, maxD = -1;
        for (int i = 0; i < r.Length; i++)
            for (int d = 0; d < r.Depth; d++)
            {
                int px = PixelAt(r, i, d);
                if (((px >> 24) & 255) > 8)
                {
                    if (d < minD) minD = d;
                    if (d > maxD) maxD = d;
                }
            }
        if (maxD < minD) return 0;
        return look == Look.Radio ? (maxD - minD + 1) : (maxD + 1);
    }

    static void CheckCornerClean(StripRenderer r, Edge edge, int t, Look look)
    {
        if (edge != Edge.Top && edge != Edge.Bottom) return;
        for (int i = 0; i < t; i++)
            for (int d = 0; d < r.Depth; d++)
            {
                Check(PixelAt(r, i, d) == 0, look + " " + edge + " drew into left corner at " + i + "," + d);
                Check(PixelAt(r, r.Length - 1 - i, d) == 0, look + " " + edge + " drew into right corner");
            }
    }

    static int PixelAt(StripRenderer r, int i, int d)
    {
        int x, y;
        if (r.Edge == Edge.Top) { x = i; y = d; }
        else if (r.Edge == Edge.Bottom) { x = i; y = r.Height - 1 - d; }
        else if (r.Edge == Edge.Left) { x = d; y = i; }
        else { x = r.Width - 1 - d; y = i; }
        return r.Pixels[y * r.Width + x];
    }

    static double Kick(double t) { return Math.Exp(-t * 25) * Math.Sin(2 * Math.PI * 60 * t); }

    static double Music(double t)
    {
        return 0.45 * Math.Sin(2 * Math.PI * 95 * t)
             + 0.30 * Math.Sin(2 * Math.PI * 330 * t)
             + 0.25 * Math.Sin(2 * Math.PI * 1100 * t)
             + 0.15 * Math.Sin(2 * Math.PI * 3400 * t);
    }

    static void Play(BeatDetector beat, double seconds, Func<double, double> wave)
    {
        for (int i = 0; i < seconds * Rate; i++) beat.Add((float)wave((double)i / Rate));
    }

    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
}
