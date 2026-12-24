using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

class Program : ApplicationContext
{
    readonly Control ui = new Control();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly System.Windows.Forms.Timer frame = new System.Windows.Forms.Timer { Interval = 30 };
    readonly System.Windows.Forms.Timer save = new System.Windows.Forms.Timer { Interval = 500 };
    readonly SpotifyAudio audio = new SpotifyAudio();
    readonly ColorMover colorMover = new ColorMover();
    readonly int[] lut = new int[ColorWheel.LutSize];
    readonly float[] bands = new float[BeatDetector.BandCount];
    readonly float[] wave = new float[BeatDetector.WaveCount];
    readonly List<Strip> strips = new List<Strip>();
    readonly Settings settings = Settings.Load();
    readonly NowPlaying nowPlaying;

    Dashboard dashboard; // null while closed
    Track track;         // null while Spotify is not playing
    Color[] painted = new Color[0];
    Look paintedLook;
    bool locked, stale = true;
    int shownAlpha = -1, lastTick;
    float fade, previewPhase;

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest.Run();
        Application.EnableVisualStyles();
        bool first;
        using (var open = new EventWaitHandle(false, EventResetMode.AutoReset, "Halation.OpenDashboard", out first))
        {
            // Starting Halation again opens the dashboard of the copy already running.
            if (!first) { open.Set(); return 0; }
            Application.Run(new Program(open));
        }
        return 0;
    }

    Program(EventWaitHandle open)
    {
        ui.CreateControl();
        IntPtr force = ui.Handle;
        ThreadPool.RegisterWaitForSingleObject(open, (s, timedOut) => ui.BeginInvoke((Action)OpenDashboard), null, -1, false);

        var song = new MenuItem { Enabled = false };
        var on = new MenuItem("Glow on", (s, e) =>
        {
            settings.Enabled = !settings.Enabled;
            if (dashboard != null) dashboard.Build();
            Redraw();
        });
        tray.ContextMenu = new ContextMenu(new[]
        {
            song, new MenuItem("-"),
            new MenuItem("Open dashboard", (s, e) => OpenDashboard()) { DefaultItem = true },
            on, new MenuItem("-"),
            new MenuItem("Exit", (s, e) => Quit())
        });
        tray.ContextMenu.Popup += (s, e) =>
        {
            song.Text = track == null ? "Spotify is not playing" : track.Title.Replace("&", "&&");
            on.Checked = settings.Enabled;
        };
        tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) OpenDashboard(); };
        tray.Icon = MakeIcon();
        tray.Text = "Halation";
        tray.Visible = true;

        frame.Tick += (s, e) => Tick();
        save.Tick += (s, e) => { save.Stop(); settings.Save(); };
        SystemEvents.DisplaySettingsChanged += (s, e) => ui.BeginInvoke((Action)(() =>
        {
            stale = true;
            if (dashboard != null) dashboard.Build();
            Wake();
        }));
        SystemEvents.SessionSwitch += (s, e) => ui.BeginInvoke((Action)(() =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock) locked = true;
            if (e.Reason == SessionSwitchReason.SessionUnlock) locked = false;
            Wake();
        }));
        nowPlaying = new NowPlaying();
        nowPlaying.Changed += t => ui.BeginInvoke((Action)(() => SetTrack(t)));
        OpenDashboard();
    }

    // An open dashboard lights the edges even without music, to preview changes.
    bool Active { get { return settings.Enabled && !locked && (track != null || dashboard != null); } }

    Color[] Colors
    {
        get
        {
            return settings.MatchCover
                ? Palette.Strongest(track != null ? track.Colors : Palette.Neutral, settings.ColorCount)
                : settings.Custom.Take(settings.ColorCount).ToArray();
        }
    }

    void SetTrack(Track now)
    {
        Track old = track;
        track = now;
        if (dashboard != null) dashboard.ShowTrack(now);
        if (old != null && old.Cover != null) old.Cover.Dispose();
        if (now == null)
        {
            audio.Dispose();
            colorMover.Sync(audio.Beats);
        }
        // On pause the glow keeps its colors while it fades out.
        if ((now != null || dashboard != null) && !Colors.SequenceEqual(painted)) stale = true;
        Wake();
    }

    void OpenDashboard()
    {
        if (dashboard == null)
        {
            dashboard = new Dashboard(settings, track, tray.Icon, Changed, Redraw);
            dashboard.FormClosed += (s, e) => dashboard = null;
            dashboard.Show();
            Wake();
        }
        dashboard.WindowState = FormWindowState.Normal;
        dashboard.Activate();
    }

    void Changed()
    {
        save.Stop();
        save.Start();
        Wake();
    }

    void Redraw()
    {
        stale = true;
        Changed();
    }

    void Quit()
    {
        settings.Save();
        Rest();
        tray.Visible = false;
        ExitThread();
    }

    void Wake() { if (Active) frame.Start(); } // when not active, a running timer fades out and stops itself

    void Tick()
    {
        int now = Environment.TickCount;
        float dt = lastTick == 0 ? 0.03f : Math.Max(0.005f, Math.Min(0.1f, (now - lastTick) / 1000f));
        lastTick = now;

        // New colors or look: fade to dark, repaint once, fade back in.
        fade = Active && !stale ? Math.Min(1f, fade + 0.08f) : Math.Max(0f, fade - 0.12f);
        if (fade == 0f)
        {
            if (!Active) { Rest(); return; }
            Rebuild();
            stale = false;
        }

        float pulse = track != null ? audio.Read() : 0.6f;
        bool colorsMoved = track != null && colorMover.Update(audio.Beats, dt, settings.MoveColors, painted.Length);
        if (colorsMoved) ColorWheel.BuildLut(painted, colorMover.Shift, lut);

        if (paintedLook == Look.Glow)
        {
            // Steps of 4 let small changes skip the screen update.
            int alpha = (int)(2.55f * settings.Brightness * fade * (0.3f + 0.7f * pulse)) & ~3;
            if (colorsMoved)
            {
                shownAlpha = alpha;
                foreach (var strip in strips) strip.PaintGlow(lut, alpha);
            }
            else if (alpha != shownAlpha)
            {
                shownAlpha = alpha;
                foreach (var strip in strips) strip.SetOpacity(alpha);
            }
            return;
        }

        if (track != null) audio.FillVisuals(paintedLook, bands, wave);
        else if (dashboard != null)
        {
            previewPhase += dt;
            BeatDetector.FillPreview(previewPhase, paintedLook, bands, wave);
        }
        else audio.FillVisuals(paintedLook, bands, wave);

        int waveAlpha = (int)(2.55f * settings.Brightness * fade);
        if (waveAlpha > 255) waveAlpha = 255;
        shownAlpha = waveAlpha;
        foreach (var strip in strips) strip.UpdateWave(lut, bands, wave, colorsMoved, waveAlpha);
    }

    void Rest()
    {
        frame.Stop();
        lastTick = 0;
        audio.Dispose();
        colorMover.Sync(audio.Beats);
        foreach (var strip in strips) strip.Dispose();
        strips.Clear();
        stale = true;
    }

    void Rebuild()
    {
        foreach (var strip in strips) strip.Dispose();
        strips.Clear();
        shownAlpha = -1;
        painted = Colors;
        paintedLook = settings.Look;
        colorMover.Sync(audio.Beats);
        ColorWheel.BuildLut(painted, colorMover.Shift, lut);
        Array.Clear(bands, 0, bands.Length);
        Array.Clear(wave, 0, wave.Length);

        foreach (var screen in Screen.AllScreens.Where(s => !settings.HiddenDisplays.Contains(s.DeviceName)))
        {
            Rectangle b = screen.Bounds;
            int t = Math.Max(8, b.Height * settings.Thickness / 100);
            var areas = new[]
            {
                new Rectangle(b.X, b.Y, b.Width, t),
                new Rectangle(b.X, b.Bottom - t, b.Width, t),
                new Rectangle(b.X, b.Y + t, t, b.Height - 2 * t),
                new Rectangle(b.Right - t, b.Y + t, t, b.Height - 2 * t)
            };
            var edges = new[] { Edge.Top, Edge.Bottom, Edge.Left, Edge.Right };
            for (int i = 0; i < 4; i++)
            {
                var strip = new Strip(b, areas[i], edges[i], t, paintedLook);
                if (paintedLook == Look.Glow) strip.PaintGlow(lut, 0);
                else strip.UpdateWave(lut, bands, wave, true, 0);
                strip.SetVisible(true);
                strips.Add(strip);
            }
        }
    }

    static Icon MakeIcon()
    {
        using (var bitmap = new Bitmap(32, 32))
        {
            using (var g = Graphics.FromImage(bitmap))
            using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 32, 32), Color.OrangeRed, Color.MediumOrchid, 45f))
            using (var pen = new Pen(brush, 6))
                g.DrawRectangle(pen, 4, 4, 23, 23);
            return Icon.FromHandle(bitmap.GetHicon());
        }
    }
}
