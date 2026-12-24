using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// The settings window. Every control applies as you move it.
class Dashboard : Form
{
    static readonly Color Back = Color.FromArgb(24, 23, 28), Raised = Color.FromArgb(42, 40, 49);
    static readonly Color SelectedBack = Color.FromArgb(56, 51, 74), HoverBack = Color.FromArgb(50, 48, 60);
    static readonly Color Accent = Color.FromArgb(174, 146, 255), BorderMuted = Color.FromArgb(66, 63, 78);
    static readonly Color Ink = Color.FromArgb(240, 238, 245), Quiet = Color.FromArgb(172, 167, 184);

    static readonly Look[] AllLooks = { Look.Glow, Look.SmoothWave, Look.Lines, Look.Blocks, Look.Radio };
    static readonly string[] LookNames = { "Glow", "Smooth wave", "Lines", "Blocks", "Radio" };

    readonly Settings settings;
    readonly Action changed;   // apply and save
    readonly Action redraw;    // same, and repaint the glow
    readonly ToolTip tips = new ToolTip();
    Track track;
    float scale;
    PictureBox cover;
    Label title, artist;
    Panel[] swatches;
    Button[] picks;

    public Dashboard(Settings settings, Track track, Icon icon, Action changed, Action redraw)
    {
        this.settings = settings;
        this.track = track;
        this.changed = changed;
        this.redraw = redraw;
        Text = "Halation";
        Icon = icon;
        BackColor = Back;
        ForeColor = Ink;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, 4); // dark title bar
        scale = GetDpiForWindow(Handle) / 96f;
        Build();
    }

    int S(int n) { return (int)Math.Round(n * scale); }

    public void Build()
    {
        SuspendLayout();
        foreach (Control c in Controls.Cast<Control>().ToArray()) c.Dispose();
        Font = new Font("Segoe UI", 14 * scale, GraphicsUnit.Pixel);
        const int Left = 24, Wide = 420;

        cover = Put(new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, BackColor = Raised }, Left, 20, 92, 92);
        title = Put(new Label { AutoEllipsis = true, UseMnemonic = false, Font = new Font("Segoe UI Semibold", 18 * scale, GraphicsUnit.Pixel) }, 132, 18, 312, 28);
        artist = Put(new Label { UseMnemonic = false, AutoEllipsis = true, ForeColor = Quiet }, 133, 47, 312, 38);
        swatches = Enumerable.Range(0, Palette.Max).Select(i =>
            Put(new Panel { AccessibleName = "Cover color " + (i + 1) }, 134 + i * 38, 90, 36, 22)).ToArray();
        foreach (var swatch in swatches) tips.SetToolTip(swatch, "Colors found in this cover");

        int y = 128;
        var on = Put(new CheckBox { Text = "Glow on", Checked = settings.Enabled }, Left, y, Wide, 24);
        on.CheckedChanged += (s, e) => { settings.Enabled = on.Checked; redraw(); };

        y += 34;
        Heading("Look", y);
        y += 26;
        var lookGroup = Put(new Panel { BackColor = Back, AccessibleName = "Look" }, Left, y, Wide, 66);
        var tileFont = new Font("Segoe UI", 11f * scale, GraphicsUnit.Pixel);
        for (int i = 0; i < AllLooks.Length; i++)
        {
            Look look = AllLooks[i];
            var tile = new LookTile(look, LookNames[i], scale)
            {
                Checked = settings.Look == look,
                Font = tileFont,
                AccessibleName = LookNames[i]
            };
            tile.SetBounds(S(i * 85), 0, S(80), S(64));
            tile.CheckedChanged += (s, e) =>
            {
                if (tile.Checked && settings.Look != look) { settings.Look = look; redraw(); }
            };
            lookGroup.Controls.Add(tile);
        }

        y += 78;
        Heading("Color", y);
        y += 26;
        var match = Put(new RadioButton { Text = "Match the album cover", Checked = settings.MatchCover }, Left, y, Wide, 24);
        var custom = Put(new RadioButton { Text = "Use my colors", Checked = !settings.MatchCover }, Left, y + 26, Wide, 24);
        match.CheckedChanged += (s, e) => { settings.MatchCover = match.Checked; redraw(); };
        picks = Enumerable.Range(0, Palette.Max).Select(i => ColorButton(i, 44 + i * 78, y + 54, custom)).ToArray();

        y += 94;
        var move = Put(new CheckBox { Text = "Move colors with the beat", Checked = settings.MoveColors }, Left, y, Wide, 24);
        move.CheckedChanged += (s, e) => { settings.MoveColors = move.Checked; changed(); };

        y += 32;
        Slider("Colors", y, 1, Palette.Max, settings.ColorCount, "", v => { settings.ColorCount = v; ShowColors(); redraw(); });
        y += 34;
        Slider("Brightness", y, 10, 100, settings.Brightness, "%", v => { settings.Brightness = v; changed(); });
        y += 34;
        Slider("Thickness", y, 2, 20, settings.Thickness, "%", v => { settings.Thickness = v; redraw(); });

        y += 42;
        Heading("Displays", y);
        y += 26;
        foreach (var screen in Screen.AllScreens.OrderBy(s => s.Bounds.X))
        {
            string name = screen.DeviceName;
            string label = screen.Bounds.Width + " x " + screen.Bounds.Height + (screen.Primary ? ", main display" : "");
            var box = Put(new CheckBox { Text = label, Checked = !settings.HiddenDisplays.Contains(name) }, Left, y, Wide, 24);
            box.CheckedChanged += (s, e) =>
            {
                if (box.Checked) settings.HiddenDisplays.Remove(name); else settings.HiddenDisplays.Add(name);
                redraw();
            };
            y += 26;
        }
        ClientSize = new Size(S(468), S(y + 18));
        ShowTrack(track);
        ResumeLayout();
    }

    public void ShowTrack(Track now)
    {
        track = now;
        cover.Image = now == null ? null : now.Cover;
        title.Text = now == null ? "Spotify is not playing" : now.Title;
        artist.Text = now == null ? "Press play to follow the beat. This is a preview." : now.Artist;
        ShowColors();
    }

    // Shows as many colors as are in use.
    void ShowColors()
    {
        var found = track == null ? new Color[0] : Palette.Strongest(track.Colors, settings.ColorCount);
        for (int i = 0; i < Palette.Max; i++)
        {
            swatches[i].Visible = i < found.Length;
            if (i < found.Length) swatches[i].BackColor = found[i];
            picks[i].Visible = i < settings.ColorCount;
        }
    }

    T Put<T>(T control, int x, int y, int w, int h) where T : Control
    {
        control.SetBounds(S(x), S(y), S(w), S(h));
        Controls.Add(control);
        return control;
    }

    void Heading(string text, int y)
    {
        Put(new Label { Text = text, Font = new Font("Segoe UI Semibold", 15 * scale, GraphicsUnit.Pixel) }, 21, y, 420, 24);
    }

    void Slider(string text, int y, int min, int max, int value, string unit, Action<int> set)
    {
        Put(new Label { Text = text, TextAlign = ContentAlignment.MiddleLeft }, 21, y, 90, 28);
        var bar = Put(new TrackBar { AutoSize = false, TickStyle = TickStyle.None, Minimum = min, Maximum = max, Value = value, SmallChange = 1, LargeChange = Math.Max(1, (max - min) / 9), AccessibleName = text }, 112, y + 4, 280, 28);
        var number = Put(new Label { Text = value + unit, TextAlign = ContentAlignment.MiddleRight, ForeColor = Quiet }, 392, y, 52, 28);
        bar.ValueChanged += (s, e) => { number.Text = bar.Value + unit; set(bar.Value); };
    }

    Button ColorButton(int index, int x, int y, RadioButton custom)
    {
        var button = Put(new Button { Text = "Edit", FlatStyle = FlatStyle.Flat, AccessibleName = "Edit color " + (index + 1) }, x, y, 70, 30);
        button.FlatAppearance.BorderSize = 2;
        Action paint = () =>
        {
            Color c = settings.Custom[index];
            button.BackColor = button.FlatAppearance.MouseOverBackColor = button.FlatAppearance.MouseDownBackColor = c;
            button.ForeColor = c.R * 0.299 + c.G * 0.587 + c.B * 0.114 > 130 ? Color.Black : Color.White;
            button.FlatAppearance.BorderColor = button.Focused ? Ink : Raised;
        };
        button.GotFocus += (s, e) => paint();
        button.LostFocus += (s, e) => paint();
        button.Click += (s, e) =>
        {
            using (var dialog = new ColorDialog { Color = settings.Custom[index], FullOpen = true })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                settings.Custom[index] = dialog.Color;
                paint();
                custom.Checked = true; // picking a color means you want to use it
                redraw();
            }
        };
        paint();
        return button;
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x02E0) // WM_DPICHANGED: dragged to a display with another scale
        {
            scale = ((int)m.WParam & 0xFFFF) / 96f;
            Build();
        }
    }

    [DllImport("user32.dll")] static extern int GetDpiForWindow(IntPtr window);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    // Owner-drawn radio tile with a shape preview, full keyboard navigation, and accessible name.
    class LookTile : RadioButton
    {
        readonly Look look;
        readonly string label;
        readonly float scale;
        bool hovered;

        public LookTile(Look look, string label, float scale)
        {
            this.look = look;
            this.label = label;
            this.scale = scale;
            Appearance = Appearance.Button;
            AutoCheck = true;
            TabStop = true;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Back);

            var card = new Rectangle(1, 1, Width - 3, Height - 3);
            Color fill = Checked ? SelectedBack : (hovered ? HoverBack : Raised);
            using (var bg = new SolidBrush(fill)) g.FillRectangle(bg, card);

            Color border = Focused ? Ink : (Checked ? Accent : BorderMuted);
            float borderW = (Checked || Focused) ? Math.Max(1.5f, 2f * scale) : Math.Max(1f, scale);
            using (var pen = new Pen(border, borderW)) g.DrawRectangle(pen, card);

            int pad = (int)Math.Round(7 * scale);
            int previewH = (int)Math.Round(34 * scale);
            var box = new Rectangle(pad, (int)Math.Round(6 * scale), Width - pad * 2, previewH);
            DrawPreview(g, box, Checked ? Ink : Color.FromArgb(205, 200, 218));

            var textRect = new Rectangle(2, (int)Math.Round(42 * scale), Width - 4, Height - (int)Math.Round(44 * scale));
            TextRenderer.DrawText(g, label, Font, textRect, Checked ? Ink : Quiet,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        void DrawPreview(Graphics g, Rectangle r, Color ink)
        {
            if (r.Width < 6 || r.Height < 6) return;
            if (look == Look.Glow)
            {
                using (var brush = new LinearGradientBrush(r, Color.FromArgb(0, Accent), Color.FromArgb(230, Accent), LinearGradientMode.Vertical))
                    g.FillRectangle(brush, r.X, r.Y + r.Height / 4, r.Width, r.Height - r.Height / 4);
                using (var bar = new SolidBrush(ink))
                    g.FillRectangle(bar, r.X, r.Bottom - Math.Max(2, (int)(3 * scale)), r.Width, Math.Max(2, (int)(3 * scale)));
            }
            else if (look == Look.SmoothWave)
            {
                float[] h = { 0f, 0.30f, 0.72f, 0.42f, 0.92f, 0.50f, 0.68f, 0.25f, 0f };
                var pts = new PointF[h.Length + 2];
                pts[0] = new PointF(r.Left, r.Bottom);
                for (int i = 0; i < h.Length; i++)
                    pts[i + 1] = new PointF(r.Left + r.Width * i / (float)(h.Length - 1), r.Bottom - r.Height * h[i] * 0.9f);
                pts[pts.Length - 1] = new PointF(r.Right, r.Bottom);
                using (var path = new GraphicsPath())
                {
                    path.AddLine(pts[0], pts[1]);
                    var curve = new PointF[h.Length];
                    Array.Copy(pts, 1, curve, 0, h.Length);
                    path.AddCurve(curve, 0.55f);
                    path.AddLine(pts[pts.Length - 2], pts[pts.Length - 1]);
                    path.CloseFigure();
                    using (var brush = new SolidBrush(ink)) g.FillPath(brush, path);
                }
            }
            else if (look == Look.Lines)
            {
                float[] h = { 0.25f, 0.45f, 0.72f, 0.50f, 0.92f, 0.65f, 0.40f, 0.78f, 0.55f, 0.30f };
                float pitch = (float)r.Width / h.Length;
                float w = Math.Max(1.5f, pitch * 0.46f);
                using (var brush = new SolidBrush(ink))
                    for (int i = 0; i < h.Length; i++)
                    {
                        float bh = r.Height * h[i] * 0.92f;
                        g.FillRectangle(brush, r.Left + i * pitch + (pitch - w) * 0.5f, r.Bottom - bh, w, bh);
                    }
            }
            else if (look == Look.Blocks)
            {
                int[] counts = { 2, 4, 6, 3, 5, 2 };
                int maxRows = 6;
                float colPitch = (float)r.Width / counts.Length;
                float colW = Math.Max(3f, colPitch * 0.74f);
                float rowPitch = (float)r.Height / maxRows;
                float rowH = Math.Max(2f, rowPitch * 0.64f);
                using (var brush = new SolidBrush(ink))
                    for (int c = 0; c < counts.Length; c++)
                    {
                        float x = r.Left + c * colPitch + (colPitch - colW) * 0.5f;
                        for (int k = 0; k < counts[c]; k++)
                            g.FillRectangle(brush, x, r.Bottom - (k + 1) * rowPitch + (rowPitch - rowH), colW, rowH);
                    }
            }
            else if (look == Look.Radio)
            {
                float[] v = { 0f, 0.12f, -0.35f, 0.85f, -0.55f, 0.40f, -0.22f, 0.92f, -0.78f, 0.30f, -0.18f, 0.28f, 0f };
                var pts = new PointF[v.Length];
                float mid = r.Top + r.Height * 0.5f;
                float amp = r.Height * 0.44f;
                for (int i = 0; i < v.Length; i++)
                    pts[i] = new PointF(r.Left + r.Width * i / (float)(v.Length - 1), mid - v[i] * amp);
                using (var pen = new Pen(ink, Math.Max(1.4f, 1.6f * scale)))
                {
                    pen.LineJoin = LineJoin.Bevel;
                    g.DrawLines(pen, pts);
                }
            }
        }
    }
}
