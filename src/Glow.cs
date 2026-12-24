using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// One click-through strip along a screen edge. The picture is uploaded once per song;
// each frame only changes its opacity, which the graphics card applies.
class Strip : NativeWindow
{
    readonly Rectangle area;

    public Strip(Rectangle area)
    {
        this.area = area;
        CreateHandle(new CreateParams
        {
            Caption = "Halation",
            Style = unchecked((int)0x80000000),                     // popup
            ExStyle = 0x80000 | 0x20 | 0x8 | 0x80 | 0x08000000,     // layered, click-through, topmost, no taskbar button, no focus
            X = area.X, Y = area.Y, Width = area.Width, Height = area.Height
        });
    }

    public void Paint(Rectangle screen, int thickness, Color[] colors)
    {
        int w = area.Width, h = area.Height;
        var falloff = new float[thickness + 1];
        for (int d = 0; d < thickness; d++) falloff[d] = (float)Math.Pow(1 - (double)d / thickness, 2.6);

        var pixels = new int[w * h];
        for (int y = 0; y < h; y++)
        {
            int sy = y + area.Y - screen.Y;
            float edgeY = falloff[Math.Min(thickness, Math.Min(sy, screen.Height - 1 - sy))];
            for (int x = 0; x < w; x++)
            {
                int sx = x + area.X - screen.X;
                float edgeX = falloff[Math.Min(thickness, Math.Min(sx, screen.Width - 1 - sx))];
                float a = 1 - (1 - edgeX) * (1 - edgeY);
                // Position around the screen picks the color, so all of them show and the loop has no seam.
                double turn = Math.Atan2((double)sy / screen.Height - 0.5, (double)sx / screen.Width - 0.5) / (2 * Math.PI) + 0.5;
                double at = turn * colors.Length;
                Color from = colors[(int)at % colors.Length], to = colors[((int)at + 1) % colors.Length];
                float t = (float)(at - (int)at);
                // Layered windows take color already multiplied by alpha.
                int r = (int)((from.R + (to.R - from.R) * t) * a);
                int g = (int)((from.G + (to.G - from.G) * t) * a);
                int b = (int)((from.B + (to.B - from.B) * t) * a);
                pixels[y * w + x] = (int)(255 * a) << 24 | r << 16 | g << 8 | b;
            }
        }

        var header = new BitmapInfo { Size = 40, Width = w, Height = -h, Planes = 1, BitCount = 32 };
        IntPtr bits, dc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr bitmap = CreateDIBSection(dc, ref header, 0, out bits, IntPtr.Zero, 0);
        if (bitmap != IntPtr.Zero)
        {
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            IntPtr old = SelectObject(dc, bitmap);
            Point position = area.Location, origin = Point.Empty;
            Size size = area.Size;
            int blend = Blend(0);
            UpdateLayeredWindow(Handle, IntPtr.Zero, ref position, ref size, dc, ref origin, 0, ref blend, 2);
            SelectObject(dc, old);
            DeleteObject(bitmap);
        }
        DeleteDC(dc);
    }

    public void SetOpacity(int alpha)
    {
        int blend = Blend(alpha);
        UpdateLayeredWindow(Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref blend, 2);
    }

    public void SetVisible(bool visible)
    {
        if (visible) SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x40); // keep size, place and focus; show
        else ShowWindow(Handle, 0);
    }

    static int Blend(int alpha) { return 1 << 24 | alpha << 16; }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPels, YPels, ClrUsed, ClrImportant, Colors;
    }

    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, ref Point position, ref Size size, IntPtr source, ref Point origin, int key, ref int blend, int flags);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, IntPtr position, IntPtr size, IntPtr source, IntPtr origin, int key, ref int blend, int flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, int flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, int usage, out IntPtr bits, IntPtr section, int offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
}
