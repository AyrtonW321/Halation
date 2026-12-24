using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// The settings window. Every control applies as you move it.
class Dashboard : Form
{
    static readonly Color Back = Color.FromArgb(24, 23, 28), Raised = Color.FromArgb(42, 40, 49);
    static readonly Color Ink = Color.FromArgb(240, 238, 245), Quiet = Color.FromArgb(172, 167, 184);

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
        const int Left = 24, Wide = 372;

        cover = Put(new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, BackColor = Raised }, Left, 24, 96, 96);
        title = Put(new Label { AutoEllipsis = true, UseMnemonic = false, Font = new Font("Segoe UI Semibold", 18 * scale, GraphicsUnit.Pixel) }, 136, 22, 260, 28);
        artist = Put(new Label { UseMnemonic = false, AutoEllipsis = true, ForeColor = Quiet }, 137, 51, 260, 40);
        swatches = Enumerable.Range(0, Palette.Max).Select(i =>
            Put(new Panel { AccessibleName = "Cover color " + (i + 1) }, 138 + i * 36, 98, 36, 22)).ToArray();
        foreach (var swatch in swatches) tips.SetToolTip(swatch, "Colors found in this cover");

        int y = 144;
        var on = Put(new CheckBox { Text = "Glow on", Checked = settings.Enabled }, Left, y, Wide, 26);
        on.CheckedChanged += (s, e) => { settings.Enabled = on.Checked; redraw(); };

        y += 44;
        Heading("Color", y);
        y += 28;
        var match = Put(new RadioButton { Text = "Match the album cover", Checked = settings.MatchCover }, Left, y, Wide, 26);
        var custom = Put(new RadioButton { Text = "Use my colors", Checked = !settings.MatchCover }, Left, y + 28, Wide, 26);
        match.CheckedChanged += (s, e) => { settings.MatchCover = match.Checked; redraw(); };
        picks = Enumerable.Range(0, Palette.Max).Select(i => ColorButton(i, 44 + i * 71, y + 58, custom)).ToArray();

        y += 104;
        Slider("Colors", y, 1, Palette.Max, settings.ColorCount, "", v => { settings.ColorCount = v; ShowColors(); redraw(); });
        y += 40;
        Slider("Brightness", y, 10, 100, settings.Brightness, "%", v => { settings.Brightness = v; changed(); });
        y += 40;
        Slider("Thickness", y, 2, 20, settings.Thickness, "%", v => { settings.Thickness = v; redraw(); });

        y += 48;
        Heading("Displays", y);
        y += 28;
        foreach (var screen in Screen.AllScreens.OrderBy(s => s.Bounds.X))
        {
            string name = screen.DeviceName;
            string label = screen.Bounds.Width + " x " + screen.Bounds.Height + (screen.Primary ? ", main display" : "");
            var box = Put(new CheckBox { Text = label, Checked = !settings.HiddenDisplays.Contains(name) }, Left, y, Wide, 26);
            box.CheckedChanged += (s, e) =>
            {
                if (box.Checked) settings.HiddenDisplays.Remove(name); else settings.HiddenDisplays.Add(name);
                redraw();
            };
            y += 28;
        }
        ClientSize = new Size(S(420), S(y + 20));
        ShowTrack(track);
        ResumeLayout();
    }

    public void ShowTrack(Track now)
    {
        track = now;
        cover.Image = now == null ? null : now.Cover;
        title.Text = now == null ? "Spotify is not playing" : now.Title;
        artist.Text = now == null ? "Press play to follow the beat. This steady glow is a preview." : now.Artist;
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
        Put(new Label { Text = text, Font = new Font("Segoe UI Semibold", 15 * scale, GraphicsUnit.Pixel) }, 21, y, 372, 24);
    }

    void Slider(string text, int y, int min, int max, int value, string unit, Action<int> set)
    {
        Put(new Label { Text = text, TextAlign = ContentAlignment.MiddleLeft }, 21, y, 90, 28);
        var bar = Put(new TrackBar { AutoSize = false, TickStyle = TickStyle.None, Minimum = min, Maximum = max, Value = value, SmallChange = 1, LargeChange = Math.Max(1, (max - min) / 9), AccessibleName = text }, 112, y + 4, 232, 28);
        var number = Put(new Label { Text = value + unit, TextAlign = ContentAlignment.MiddleRight, ForeColor = Quiet }, 344, y, 52, 28);
        bar.ValueChanged += (s, e) => { number.Text = bar.Value + unit; set(bar.Value); };
    }

    Button ColorButton(int index, int x, int y, RadioButton custom)
    {
        var button = Put(new Button { Text = "Edit", FlatStyle = FlatStyle.Flat, AccessibleName = "Edit color " + (index + 1) }, x, y, 65, 32);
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
}
