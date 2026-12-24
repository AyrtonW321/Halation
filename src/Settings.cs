using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;

enum Look { Glow, SmoothWave, Lines, Blocks, Radio }

class Settings
{
    static readonly string FilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.txt");

    public bool Enabled = true, MatchCover = true, MoveColors = true;
    public Look Look = Look.Glow;
    public int ColorCount = Palette.Max;
    public readonly Color[] Custom =
    {
        Color.FromArgb(255, 90, 60), Color.FromArgb(150, 80, 255), Color.FromArgb(40, 160, 255), Color.FromArgb(40, 230, 160), Color.FromArgb(255, 200, 50)
    };
    public int Brightness = 70;  // percent, 10 to 100
    public int Thickness = 8;    // percent of screen height, 2 to 20
    // shortcut: Windows can renumber displays after replugging; store monitor ids if that gets annoying
    public readonly HashSet<string> HiddenDisplays = new HashSet<string>();

    public static Settings Load()
    {
        try { return Parse(File.ReadAllLines(FilePath)); }
        catch (IOException) { return new Settings(); } // first run
    }

    public void Save()
    {
        try { File.WriteAllLines(FilePath, Lines()); }
        catch (IOException) { } // OneDrive can briefly lock the file; the choice still applies until exit
        catch (UnauthorizedAccessException) { }
    }

    public string[] Lines()
    {
        return new[]
        {
            "enabled=" + Enabled, "matchcover=" + MatchCover,
            "look=" + Look, "movecolors=" + MoveColors,
            "colorcount=" + ColorCount,
            "colors=" + string.Join(";", Custom.Select(c => c.ToArgb().ToString("X8"))),
            "brightness=" + Brightness, "thickness=" + Thickness,
            "hidden=" + string.Join(";", HiddenDisplays)
        };
    }

    // Anything missing or damaged keeps its default.
    public static Settings Parse(string[] lines)
    {
        var s = new Settings();
        foreach (var pair in lines.Select(l => l.Split(new[] { '=' }, 2)).Where(p => p.Length == 2))
        {
            string value = pair[1];
            int n;
            bool number = int.TryParse(value, out n);
            bool flag;
            Look look;
            switch (pair[0])
            {
                case "enabled": s.Enabled = value != "False"; break;
                case "matchcover": s.MatchCover = value != "False"; break;
                case "look":
                    if (Enum.TryParse(value, true, out look) && Enum.IsDefined(typeof(Look), look)) s.Look = look;
                    break;
                case "movecolors":
                    if (bool.TryParse(value, out flag)) s.MoveColors = flag;
                    break;
                case "colorcount": if (number) s.ColorCount = Math.Max(1, Math.Min(Palette.Max, n)); break;
                case "colors":
                    var hex = value.Split(';');
                    for (int i = 0; i < Math.Min(hex.Length, Palette.Max); i++)
                        if (Hex(hex[i], out n)) s.Custom[i] = Color.FromArgb(255, Color.FromArgb(n));
                    break;
                case "brightness": if (number) s.Brightness = Math.Max(10, Math.Min(100, n)); break;
                case "thickness": if (number) s.Thickness = Math.Max(2, Math.Min(20, n)); break;
                case "hidden": s.HiddenDisplays.UnionWith(value.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)); break;
            }
        }
        return s;
    }

    static bool Hex(string text, out int value)
    {
        return int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }
}
