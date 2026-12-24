using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

enum Edge { Top, Bottom, Left, Right }

static class ColorWheel
{
    public const int LutSize = 1024;

    // Builds a 1024-entry RGB lookup table around the screen, shifted by shiftSteps color slots.
    public static void BuildLut(Color[] colors, float shiftSteps, int[] lut)
    {
        int count = colors.Length;
        if (count == 0)
        {
            Array.Clear(lut, 0, lut.Length);
            return;
        }
        if (count == 1)
        {
            int c = (colors[0].R << 16) | (colors[0].G << 8) | colors[0].B;
            for (int i = 0; i < LutSize; i++) lut[i] = c;
            return;
        }
        for (int i = 0; i < LutSize; i++)
        {
            double at = ((double)i / LutSize * count - shiftSteps) % count;
            if (at < 0) at += count;
            int i0 = (int)at;
            int i1 = (i0 + 1) % count;
            float t = (float)(at - i0);
            Color a = colors[i0], b = colors[i1];
            int r = (int)(a.R + (b.R - a.R) * t);
            int g = (int)(a.G + (b.G - a.G) * t);
            int bl = (int)(a.B + (b.B - a.B) * t);
            lut[i] = (r << 16) | (g << 8) | bl;
        }
    }
}

// Pure pixel renderer for one strip along one screen edge, supporting all five looks.
// Allocates all working buffers once per layout so per-frame updates allocate nothing.
class StripRenderer
{
    public readonly int Width, Height, Length, Depth;
    public readonly Edge Edge;
    public readonly Look Look;
    public readonly int[] Pixels;

    readonly int activeStart, activeEnd, depthStride;
    readonly int[] edgePos;
    readonly float[] cornerMask;

    // Glow look precomputed maps (allocated only for Look.Glow)
    readonly byte[] glowAlpha;
    readonly ushort[] glowPos;

    // Wave differential state (allocated only for wave looks)
    readonly int[] prevMax;       // SmoothWave: previous max lit depth per column
    readonly int[] prevBars;      // Lines / Blocks: previous pixel height or block count per bar/column
    readonly float[] smoothNodes; // SmoothWave: interpolated control point heights
    readonly float[] radioY;      // Radio: vertex depths
    readonly short[] prevLo, prevHi; // Radio: previous lit depth span per column
    readonly float[] prevSigL, prevSigR; // Radio: previous segment endpoints for skip-if-unchanged

    // Geometry parameters for Lines, Blocks, SmoothWave, Radio
    readonly int barW, barPitch, barCount, barOffset;
    readonly int blockH, blockStepD, maxBlocks, colW, colPitch, colCount, colOffset;
    readonly int smoothNodeCount, smoothSegLen;
    readonly int radioSegLen, radioVertCount;
    readonly int cycles; // how many mirrored spectrum folds fit along this edge

    public StripRenderer(Rectangle screen, Rectangle area, Edge edge, int thickness, Look look)
    {
        Width = area.Width;
        Height = area.Height;
        Edge = edge;
        Look = look;
        Pixels = new int[Width * Height];

        bool horiz = edge == Edge.Top || edge == Edge.Bottom;
        Length = horiz ? Width : Height;
        Depth = horiz ? Height : Width;
        depthStride = edge == Edge.Top ? Width : edge == Edge.Bottom ? -Width : edge == Edge.Left ? 1 : -1;

        if (look == Look.Glow)
        {
            var falloff = new float[thickness + 1];
            for (int d = 0; d < thickness; d++) falloff[d] = (float)Math.Pow(1 - (double)d / thickness, 2.6);
            glowAlpha = new byte[Width * Height];
            glowPos = new ushort[Width * Height];
            for (int y = 0; y < Height; y++)
            {
                int sy = y + area.Y - screen.Y;
                float edgeY = falloff[Math.Min(thickness, Math.Min(sy, screen.Height - 1 - sy))];
                int row = y * Width;
                for (int x = 0; x < Width; x++)
                {
                    int sx = x + area.X - screen.X;
                    float edgeX = falloff[Math.Min(thickness, Math.Min(sx, screen.Width - 1 - sx))];
                    float a = 1f - (1f - edgeX) * (1f - edgeY);
                    glowAlpha[row + x] = (byte)(255f * a);
                    double turn = Math.Atan2((double)sy / screen.Height - 0.5, (double)sx / screen.Width - 0.5) / (2 * Math.PI) + 0.5;
                    glowPos[row + x] = (ushort)(((int)(turn * ColorWheel.LutSize)) & (ColorWheel.LutSize - 1));
                }
            }
            return;
        }

        // Precompute color wheel position along the outer edge and smooth corner taper.
        edgePos = new int[Length];
        cornerMask = new float[Length];
        activeStart = horiz ? Math.Min(Depth, Length / 2) : 0;
        activeEnd = horiz ? Math.Max(activeStart, Length - Depth) : Length;
        int activeLen = Math.Max(0, activeEnd - activeStart);
        float fadeLen = Math.Max(1f, Math.Min(Depth * 1.4f, activeLen * 0.22f));

        for (int i = 0; i < Length; i++)
        {
            int sx, sy;
            if (edge == Edge.Top) { sx = i + area.X - screen.X; sy = 0; }
            else if (edge == Edge.Bottom) { sx = i + area.X - screen.X; sy = screen.Height - 1; }
            else if (edge == Edge.Left) { sx = 0; sy = i + area.Y - screen.Y; }
            else { sx = screen.Width - 1; sy = i + area.Y - screen.Y; }
            double turn = Math.Atan2((double)sy / screen.Height - 0.5, (double)sx / screen.Width - 0.5) / (2 * Math.PI) + 0.5;
            edgePos[i] = ((int)(turn * ColorWheel.LutSize)) & (ColorWheel.LutSize - 1);

            if (i >= activeStart && i < activeEnd)
            {
                int dist = Math.Min(i - activeStart, activeEnd - 1 - i);
                float t = Math.Min(1f, dist / fadeLen);
                cornerMask[i] = t * t * (3f - 2f * t);
            }
        }

        cycles = horiz ? 2 : 1;

        if (look == Look.SmoothWave)
        {
            prevMax = new int[Length];
            for (int i = 0; i < Length; i++) prevMax[i] = -1;
            smoothSegLen = Math.Max(28, Math.Min(90, Depth));
            smoothNodeCount = Math.Max(4, activeLen / smoothSegLen + 2);
            smoothNodes = new float[smoothNodeCount];
        }
        else if (look == Look.Lines)
        {
            barW = Math.Max(2, Depth / 22);
            int gap = Math.Max(3, Depth / 16);
            barPitch = barW + gap;
            barCount = activeLen > barW ? (activeLen - barW) / barPitch + 1 : 0;
            int totalSpan = barCount > 0 ? (barCount - 1) * barPitch + barW : 0;
            barOffset = activeStart + (activeLen - totalSpan) / 2;
            prevBars = new int[barCount];
            for (int i = 0; i < barCount; i++) prevBars[i] = -1;
        }
        else if (look == Look.Blocks)
        {
            blockH = Math.Max(3, Depth / 14);
            int gapD = Math.Max(2, Depth / 28);
            blockStepD = blockH + gapD;
            maxBlocks = Math.Max(1, (Depth + gapD) / blockStepD);
            colW = Math.Max(6, blockH * 2 + 2);
            int gapI = Math.Max(2, colW / 4);
            colPitch = colW + gapI;
            colCount = activeLen > colW ? (activeLen - colW) / colPitch + 1 : 0;
            int totalSpan = colCount > 0 ? (colCount - 1) * colPitch + colW : 0;
            colOffset = activeStart + (activeLen - totalSpan) / 2;
            prevBars = new int[colCount];
        }
        else if (look == Look.Radio)
        {
            radioSegLen = Math.Max(5, Math.Min(10, Depth / 10));
            radioVertCount = Math.Max(2, activeLen / radioSegLen + 1);
            radioY = new float[radioVertCount];
            prevLo = new short[Length];
            prevHi = new short[Length];
            prevSigL = new float[Length];
            prevSigR = new float[Length];
            for (int i = 0; i < Length; i++) { prevLo[i] = 1; prevHi[i] = 0; prevSigL[i] = -999f; prevSigR[i] = -999f; }
        }
    }

    int BaseIndex(int i)
    {
        if (Edge == Edge.Top) return i;
        if (Edge == Edge.Bottom) return (Height - 1) * Width + i;
        if (Edge == Edge.Left) return i * Width;
        return i * Width + (Width - 1);
    }

    static int Premul(int rgb, int a)
    {
        int r = (((rgb >> 16) & 255) * a + 128) >> 8;
        int g = (((rgb >> 8) & 255) * a + 128) >> 8;
        int b = ((rgb & 255) * a + 128) >> 8;
        return (a << 24) | (r << 16) | (g << 8) | b;
    }

    // Maps normalized position u in [0, 1] to a smooth symmetric fold across the frequency bands.
    static float SampleBands(float[] bands, float u, int foldCycles)
    {
        int n = bands.Length;
        if (n == 0) return 0f;
        float pos = u * foldCycles * 2f;
        int seg = (int)pos;
        float frac = pos - seg;
        if ((seg & 1) == 1) frac = 1f - frac;
        // Focus on the active musical range (bands 0..n-4) so every part of the edge responds strongly.
        int usable = Math.Max(1, n - 4);
        float f = frac * (usable - 1);
        int i0 = (int)f;
        int i1 = Math.Min(usable - 1, i0 + 1);
        float t = f - i0;
        return bands[i0] + (bands[i1] - bands[i0]) * t;
    }

    public void RenderGlow(int[] lut)
    {
        int len = Pixels.Length;
        for (int i = 0; i < len; i++)
        {
            int a = glowAlpha[i];
            if (a == 0) { Pixels[i] = 0; continue; }
            int rgb = lut[glowPos[i]];
            int r = (((rgb >> 16) & 255) * a + 128) >> 8;
            int g = (((rgb >> 8) & 255) * a + 128) >> 8;
            int b = ((rgb & 255) * a + 128) >> 8;
            Pixels[i] = (a << 24) | (r << 16) | (g << 8) | b;
        }
    }

    public bool RenderWave(int[] lut, float[] bands, float[] wave, bool colorsChanged, out Rectangle dirty)
    {
        int minI = Length, maxI = -1, minD = Depth, maxD = -1;
        if (Look == Look.SmoothWave) RenderSmoothWave(lut, bands, colorsChanged, ref minI, ref maxI, ref minD, ref maxD);
        else if (Look == Look.Lines) RenderLines(lut, bands, colorsChanged, ref minI, ref maxI, ref minD, ref maxD);
        else if (Look == Look.Blocks) RenderBlocks(lut, bands, colorsChanged, ref minI, ref maxI, ref minD, ref maxD);
        else if (Look == Look.Radio) RenderRadio(lut, wave, colorsChanged, ref minI, ref maxI, ref minD, ref maxD);

        if (maxI < minI || maxD < minD)
        {
            dirty = Rectangle.Empty;
            return false;
        }

        if (minI < 0) minI = 0;
        if (maxI >= Length) maxI = Length - 1;
        if (minD < 0) minD = 0;
        if (maxD >= Depth) maxD = Depth - 1;

        if (Edge == Edge.Top) dirty = new Rectangle(minI, minD, maxI - minI + 1, maxD - minD + 1);
        else if (Edge == Edge.Bottom) dirty = new Rectangle(minI, Height - 1 - maxD, maxI - minI + 1, maxD - minD + 1);
        else if (Edge == Edge.Left) dirty = new Rectangle(minD, minI, maxD - minD + 1, maxI - minI + 1);
        else dirty = new Rectangle(Width - 1 - maxD, minI, maxD - minD + 1, maxI - minI + 1);
        return true;
    }

    void RenderSmoothWave(int[] lut, float[] bands, bool colorsChanged, ref int minI, ref int maxI, ref int minD, ref int maxD)
    {
        int activeLen = activeEnd - activeStart;
        if (activeLen <= 0) return;

        float maxReach = Depth - 1.5f;
        for (int n = 0; n < smoothNodeCount; n++)
        {
            float u = (float)n / (smoothNodeCount - 1);
            // Smooth wave looks best with broad rolling hills.
            float val = SampleBands(bands, u, cycles);
            smoothNodes[n] = val * maxReach;
        }
        // Light spatial smoothing pass over control points for velvety hills.
        for (int n = 1; n < smoothNodeCount - 1; n++)
            smoothNodes[n] = smoothNodes[n - 1] * 0.2f + smoothNodes[n] * 0.6f + smoothNodes[n + 1] * 0.2f;

        const int FillAlpha = 232;
        float invSpan = (float)(smoothNodeCount - 1) / Math.Max(1, activeLen - 1);
        int stride = depthStride;

        for (int i = activeStart; i < activeEnd; i++)
        {
            float f = (i - activeStart) * invSpan;
            int n0 = (int)f;
            if (n0 >= smoothNodeCount - 1) n0 = smoothNodeCount - 2;
            float frac = f - n0;
            // Smooth cosine-like cubic blend between hills.
            float s = frac * frac * (3f - 2f * frac);
            float hf = (smoothNodes[n0] + (smoothNodes[n0 + 1] - smoothNodes[n0]) * s) * cornerMask[i];

            int whole = (int)hf;
            if (whole >= Depth) whole = Depth - 1;
            int aaAlpha = whole < Depth ? (int)(FillAlpha * (hf - whole)) : 0;
            int newMax = aaAlpha > 2 ? whole : (whole - 1);
            int oldMax = prevMax[i];

            // Quantize AA pixel slightly so micro-jitter doesn't force needless redraws.
            int packedState = (whole << 8) | (aaAlpha & ~3);
            if (!colorsChanged && packedState == oldMax) continue;

            int oldTop = oldMax < 0 ? -1 : (oldMax >> 8);
            int baseIdx = BaseIndex(i);
            int rgb = lut[edgePos[i]];
            int solid = Premul(rgb, FillAlpha);

            int drawStart = colorsChanged ? 0 : Math.Max(0, Math.Min(oldTop, whole));
            if (newMax >= drawStart)
            {
                for (int d = drawStart; d < whole; d++) Pixels[baseIdx + d * stride] = solid;
                if (aaAlpha > 2 && whole < Depth) Pixels[baseIdx + whole * stride] = Premul(rgb, aaAlpha);
            }
            if (oldTop > newMax)
            {
                int clearFrom = Math.Max(0, newMax + 1);
                int clearTo = Math.Min(Depth - 1, oldTop);
                for (int d = clearFrom; d <= clearTo; d++) Pixels[baseIdx + d * stride] = 0;
            }

            int touchedLo = Math.Max(0, Math.Min(drawStart, newMax + 1));
            int touchedHi = Math.Min(Depth - 1, Math.Max(newMax, oldTop));
            if (touchedHi >= touchedLo)
            {
                if (i < minI) minI = i;
                if (i > maxI) maxI = i;
                if (touchedLo < minD) minD = touchedLo;
                if (touchedHi > maxD) maxD = touchedHi;
            }
            prevMax[i] = newMax < 0 ? -1 : packedState;
        }
    }

    void RenderLines(int[] lut, float[] bands, bool colorsChanged, ref int minI, ref int maxI, ref int minD, ref int maxD)
    {
        if (barCount <= 0) return;
        const int BarAlpha = 240;
        float maxReach = Depth - 1.2f;
        int stride = depthStride;

        for (int b = 0; b < barCount; b++)
        {
            int i0 = barOffset + b * barPitch;
            int centerI = i0 + (barW >> 1);
            float u = barCount > 1 ? (float)b / (barCount - 1) : 0.5f;
            float val = SampleBands(bands, u, cycles);
            float hf = val * maxReach * cornerMask[centerI];

            int whole = (int)hf;
            if (whole >= Depth) whole = Depth - 1;
            int aaAlpha = whole < Depth ? (int)(BarAlpha * (hf - whole)) : 0;
            int newMax = aaAlpha > 4 ? whole : (whole - 1);
            int packedState = newMax < 0 ? -1 : ((whole << 8) | (aaAlpha & ~7));
            int oldState = prevBars[b];
            if (!colorsChanged && packedState == oldState) continue;

            int oldTop = oldState < 0 ? -1 : (oldState >> 8);
            int rgb = lut[edgePos[centerI]];
            int solid = Premul(rgb, BarAlpha);
            int tip = aaAlpha > 4 ? Premul(rgb, aaAlpha) : 0;

            int drawStart = colorsChanged ? 0 : Math.Max(0, Math.Min(oldTop, whole));
            for (int w = 0; w < barW; w++)
            {
                int baseIdx = BaseIndex(i0 + w);
                if (newMax >= drawStart)
                {
                    for (int d = drawStart; d < whole; d++) Pixels[baseIdx + d * stride] = solid;
                    if (aaAlpha > 4 && whole < Depth) Pixels[baseIdx + whole * stride] = tip;
                }
                if (oldTop > newMax)
                {
                    int clearFrom = Math.Max(0, newMax + 1);
                    int clearTo = Math.Min(Depth - 1, oldTop);
                    for (int d = clearFrom; d <= clearTo; d++) Pixels[baseIdx + d * stride] = 0;
                }
            }

            int touchedLo = Math.Max(0, Math.Min(drawStart, newMax + 1));
            int touchedHi = Math.Min(Depth - 1, Math.Max(newMax, oldTop));
            if (touchedHi >= touchedLo)
            {
                if (i0 < minI) minI = i0;
                if (i0 + barW - 1 > maxI) maxI = i0 + barW - 1;
                if (touchedLo < minD) minD = touchedLo;
                if (touchedHi > maxD) maxD = touchedHi;
            }
            prevBars[b] = packedState;
        }
    }

    void RenderBlocks(int[] lut, float[] bands, bool colorsChanged, ref int minI, ref int maxI, ref int minD, ref int maxD)
    {
        if (colCount <= 0) return;
        const int BlockAlpha = 240;
        int stride = depthStride;

        for (int c = 0; c < colCount; c++)
        {
            int i0 = colOffset + c * colPitch;
            int centerI = i0 + (colW >> 1);
            float u = colCount > 1 ? (float)c / (colCount - 1) : 0.5f;
            float val = SampleBands(bands, u, cycles) * cornerMask[centerI];
            int count = val < 0.04f ? 0 : (int)Math.Round(val * maxBlocks);
            if (count > maxBlocks) count = maxBlocks;

            int oldCount = prevBars[c];
            if (!colorsChanged && count == oldCount) continue;

            int rgb = lut[edgePos[centerI]];
            int solid = Premul(rgb, BlockAlpha);
            int drawFrom = colorsChanged ? 0 : oldCount;
            int loD = Depth, hiD = -1;

            if (count > drawFrom)
            {
                for (int k = drawFrom; k < count; k++)
                {
                    int d0 = k * blockStepD;
                    int d1 = Math.Min(Depth - 1, d0 + blockH - 1);
                    if (d0 < loD) loD = d0;
                    if (d1 > hiD) hiD = d1;
                    for (int w = 0; w < colW; w++)
                    {
                        int baseIdx = BaseIndex(i0 + w);
                        for (int d = d0; d <= d1; d++) Pixels[baseIdx + d * stride] = solid;
                    }
                }
            }
            if (oldCount > count)
            {
                for (int k = count; k < oldCount; k++)
                {
                    int d0 = k * blockStepD;
                    int d1 = Math.Min(Depth - 1, d0 + blockH - 1);
                    if (d0 < loD) loD = d0;
                    if (d1 > hiD) hiD = d1;
                    for (int w = 0; w < colW; w++)
                    {
                        int baseIdx = BaseIndex(i0 + w);
                        for (int d = d0; d <= d1; d++) Pixels[baseIdx + d * stride] = 0;
                    }
                }
            }

            if (hiD >= loD)
            {
                if (i0 < minI) minI = i0;
                if (i0 + colW - 1 > maxI) maxI = i0 + colW - 1;
                if (loD < minD) minD = loD;
                if (hiD > maxD) maxD = hiD;
            }
            prevBars[c] = count;
        }
    }

    void RenderRadio(int[] lut, float[] wave, bool colorsChanged, ref int minI, ref int maxI, ref int minD, ref int maxD)
    {
        int activeLen = activeEnd - activeStart;
        if (activeLen <= 1 || wave.Length == 0) return;

        float mid = (Depth - 1) * 0.5f;
        float halfThick = Math.Max(1.0f, Depth / 62f);
        float maxAmp = Math.Max(1f, mid - halfThick - 1.5f);

        for (int v = 0; v < radioVertCount; v++)
        {
            int ix = activeStart + v * (activeLen - 1) / (radioVertCount - 1);
            float wf = (float)v * (wave.Length - 1) / (radioVertCount - 1);
            int w0 = (int)wf;
            int w1 = Math.Min(wave.Length - 1, w0 + 1);
            float sample = wave[w0] + (wave[w1] - wave[w0]) * (wf - w0);
            radioY[v] = mid + sample * maxAmp * cornerMask[ix];
        }

        float invSeg = (float)(radioVertCount - 1) / (activeLen - 1);
        int stride = depthStride;

        for (int i = activeStart; i < activeEnd; i++)
        {
            float cMask = cornerMask[i];
            float cornerAlpha = Math.Min(1f, cMask * 2.5f);

            float f0 = Math.Max(0f, (i - activeStart - 0.5f) * invSeg);
            float f1 = Math.Min(radioVertCount - 1, (i - activeStart + 0.5f) * invSeg);
            int s0 = (int)f0; if (s0 >= radioVertCount - 1) s0 = radioVertCount - 2;
            int s1 = (int)f1; if (s1 >= radioVertCount - 1) s1 = radioVertCount - 2;
            float yL = radioY[s0] + (radioY[s0 + 1] - radioY[s0]) * (f0 - s0);
            float yR = radioY[s1] + (radioY[s1 + 1] - radioY[s1]) * (f1 - s1);
            float coreLo = yL < yR ? yL : yR;
            float coreHi = yL > yR ? yL : yR;

            // Skip column if neither position nor color changed noticeably.
            if (!colorsChanged && Math.Abs(coreLo - prevSigL[i]) < 0.08f && Math.Abs(coreHi - prevSigR[i]) < 0.08f)
                continue;

            int oldLo = prevLo[i], oldHi = prevHi[i];
            int baseIdx = BaseIndex(i);

            if (cornerAlpha < 0.02f)
            {
                if (oldHi >= oldLo)
                {
                    for (int d = oldLo; d <= oldHi; d++) Pixels[baseIdx + d * stride] = 0;
                    if (i < minI) minI = i;
                    if (i > maxI) maxI = i;
                    if (oldLo < minD) minD = oldLo;
                    if (oldHi > maxD) maxD = oldHi;
                    prevLo[i] = 1; prevHi[i] = 0;
                }
                prevSigL[i] = coreLo; prevSigR[i] = coreHi;
                continue;
            }

            float reach = halfThick + 0.5f;
            int d0 = Math.Max(0, (int)Math.Floor(coreLo - reach));
            int d1 = Math.Min(Depth - 1, (int)Math.Ceiling(coreHi + reach));

            // Clear only previously lit pixels outside the new span.
            if (oldHi >= oldLo)
            {
                int clearEnd1 = Math.Min(oldHi, d0 - 1);
                for (int d = oldLo; d <= clearEnd1; d++) Pixels[baseIdx + d * stride] = 0;
                int clearStart2 = Math.Max(oldLo, d1 + 1);
                for (int d = clearStart2; d <= oldHi; d++) Pixels[baseIdx + d * stride] = 0;
            }

            int rgb = lut[edgePos[i]];
            for (int d = d0; d <= d1; d++)
            {
                float dist = d < coreLo ? coreLo - d : (d > coreHi ? d - coreHi : 0f);
                float cov = reach - dist;
                if (cov <= 0f) { Pixels[baseIdx + d * stride] = 0; continue; }
                if (cov > 1f) cov = 1f;
                int a = (int)(248f * cov * cornerAlpha);
                Pixels[baseIdx + d * stride] = Premul(rgb, a);
            }

            int lo = oldHi >= oldLo ? Math.Min(oldLo, d0) : d0;
            int hi = oldHi >= oldLo ? Math.Max(oldHi, d1) : d1;
            if (i < minI) minI = i;
            if (i > maxI) maxI = i;
            if (lo < minD) minD = lo;
            if (hi > maxD) maxD = hi;
            prevLo[i] = (short)d0;
            prevHi[i] = (short)d1;
            prevSigL[i] = coreLo;
            prevSigR[i] = coreHi;
        }
    }
}

// One click-through strip along a screen edge. Reuses one DIBSection and DC for its lifetime.
class Strip : NativeWindow, IDisposable
{
    readonly Rectangle area;
    readonly StripRenderer renderer;
    IntPtr dc, bitmap, oldBitmap, bits, scratch;
    bool uploadedOnce;
    int lastAlpha = -1;

    public Strip(Rectangle screen, Rectangle area, Edge edge, int thickness, Look look)
    {
        this.area = area;
        renderer = new StripRenderer(screen, area, edge, thickness, look);
        CreateHandle(new CreateParams
        {
            Caption = "Halation",
            Style = unchecked((int)0x80000000),                     // popup
            ExStyle = 0x80000 | 0x20 | 0x8 | 0x80 | 0x08000000,     // layered, click-through, topmost, no taskbar button, no focus
            X = area.X, Y = area.Y, Width = area.Width, Height = area.Height
        });

        var header = new BitmapInfo { Size = 40, Width = area.Width, Height = -area.Height, Planes = 1, BitCount = 32 };
        dc = CreateCompatibleDC(IntPtr.Zero);
        bitmap = CreateDIBSection(dc, ref header, 0, out bits, IntPtr.Zero, 0);
        if (bitmap != IntPtr.Zero) oldBitmap = SelectObject(dc, bitmap);

        // Unmanaged scratch block for UpdateLayeredWindowIndirect:
        // [0..7] dst Point, [8..15] size Size, [16..23] src Point(0,0), [24..27] blend, [28..43] dirty RECT
        scratch = Marshal.AllocHGlobal(48);
        Marshal.WriteInt32(scratch, 0, area.X);
        Marshal.WriteInt32(scratch, 4, area.Y);
        Marshal.WriteInt32(scratch, 8, area.Width);
        Marshal.WriteInt32(scratch, 12, area.Height);
        Marshal.WriteInt32(scratch, 16, 0);
        Marshal.WriteInt32(scratch, 20, 0);
    }

    public void PaintGlow(int[] lut, int alpha)
    {
        renderer.RenderGlow(lut);
        UploadFull(alpha);
    }

    public void UpdateWave(int[] lut, float[] bands, float[] wave, bool colorsChanged, int alpha)
    {
        Rectangle dirty;
        bool changed = renderer.RenderWave(lut, bands, wave, colorsChanged, out dirty);
        if (!uploadedOnce)
        {
            UploadFull(alpha);
            return;
        }
        if (!changed)
        {
            if (alpha != lastAlpha) SetOpacity(alpha);
            return;
        }
        if (alpha != lastAlpha)
        {
            UploadFull(alpha);
            return;
        }
        UploadDirty(dirty, alpha);
    }

    public void SetOpacity(int alpha)
    {
        if (alpha == lastAlpha && uploadedOnce) return;
        lastAlpha = alpha;
        int blend = Blend(alpha);
        UpdateLayeredWindow(Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref blend, 2);
    }

    void UploadFull(int alpha)
    {
        if (bitmap == IntPtr.Zero) return;
        Marshal.Copy(renderer.Pixels, 0, bits, renderer.Pixels.Length);
        Marshal.WriteInt32(scratch, 24, Blend(alpha));
        var info = new UpdateLayeredWindowInfo
        {
            Size = Marshal.SizeOf(typeof(UpdateLayeredWindowInfo)),
            DstPoint = scratch,
            WindowSize = IntPtr.Add(scratch, 8),
            SrcDc = dc,
            SrcPoint = IntPtr.Add(scratch, 16),
            Blend = IntPtr.Add(scratch, 24),
            Flags = 2,
            DirtyRect = IntPtr.Zero
        };
        UpdateLayeredWindowIndirect(Handle, ref info);
        uploadedOnce = true;
        lastAlpha = alpha;
    }

    void UploadDirty(Rectangle dirty, int alpha)
    {
        if (bitmap == IntPtr.Zero) return;
        int w = area.Width;
        int start = dirty.Top * w;
        int count = dirty.Height * w;
        Marshal.Copy(renderer.Pixels, start, IntPtr.Add(bits, start * 4), count);
        Marshal.WriteInt32(scratch, 24, Blend(alpha));
        Marshal.WriteInt32(scratch, 28, dirty.Left);
        Marshal.WriteInt32(scratch, 32, dirty.Top);
        Marshal.WriteInt32(scratch, 36, dirty.Right);
        Marshal.WriteInt32(scratch, 40, dirty.Bottom);
        var info = new UpdateLayeredWindowInfo
        {
            Size = Marshal.SizeOf(typeof(UpdateLayeredWindowInfo)),
            DstPoint = scratch,
            WindowSize = IntPtr.Add(scratch, 8),
            SrcDc = dc,
            SrcPoint = IntPtr.Add(scratch, 16),
            Blend = IntPtr.Add(scratch, 24),
            Flags = 2,
            DirtyRect = IntPtr.Add(scratch, 28)
        };
        UpdateLayeredWindowIndirect(Handle, ref info);
        lastAlpha = alpha;
    }

    public void SetVisible(bool visible)
    {
        if (visible) SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x40); // keep size, place and focus; show
        else ShowWindow(Handle, 0);
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero) DestroyHandle();
        if (dc != IntPtr.Zero)
        {
            if (oldBitmap != IntPtr.Zero) SelectObject(dc, oldBitmap);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            DeleteDC(dc);
            dc = bitmap = oldBitmap = bits = IntPtr.Zero;
        }
        if (scratch != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(scratch);
            scratch = IntPtr.Zero;
        }
    }

    static int Blend(int alpha) { return 1 << 24 | alpha << 16; }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPels, YPels, ClrUsed, ClrImportant, Colors;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct UpdateLayeredWindowInfo
    {
        public int Size;
        public IntPtr DstDc;
        public IntPtr DstPoint;
        public IntPtr WindowSize;
        public IntPtr SrcDc;
        public IntPtr SrcPoint;
        public int ColorKey;
        public IntPtr Blend;
        public int Flags;
        public IntPtr DirtyRect;
    }

    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, IntPtr position, IntPtr size, IntPtr source, IntPtr origin, int key, ref int blend, int flags);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindowIndirect(IntPtr window, ref UpdateLayeredWindowInfo info);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, int flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, int usage, out IntPtr bits, IntPtr section, int offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
}
