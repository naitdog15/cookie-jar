// PlayButtonDetector.cs
//
// Finds the green Adopt Me "Play" button on the title card that each client shows while loading.
// Pure image analysis: no capture, no input, no process access. C# 5, .NET Framework 4.
//
//   PlayButtonDetector.Find(Bitmap)        PlayButtonMatch or null. Null bitmap gives null. Never throws.
//   PlayButtonDetector.IsGone(Bitmap)      true only for a real frame that has no Play button.
//   PlayButtonDetector.IsFaceGreen(r,g,b)  colour predicate used to label candidate blobs.
//
// Scale invariant: every threshold is a fraction of the frame size or of the candidate's own size.
// Frames taller than 900 px are nearest-neighbour downsampled by an integer factor first, so a
// 3440x1440 frame costs about the same as a 1720x720 one. Results are scaled back to full resolution.

using System;
using System.Drawing;
using System.Drawing.Imaging;

namespace RbxMulti
{
    internal sealed class PlayButtonMatch
    {
        public Rectangle Bounds;      // client-area pixels of the input bitmap (full resolution)
        public Point Centre;          // click point: centre of the face area, inside Bounds
        public double Confidence;     // 0..1
    }

    internal static class PlayButtonDetector
    {
        public const double MinConfidence = 0.60;

        private const int MaxFullHeight = 900;
        private const int WorkHeight = 720;
        private const int WhiteMin = 225;
        private const int PaperMin = 210;
        private const int PaperSpread = 35;

        // ----------------------------------------------------------------
        // Public API
        // ----------------------------------------------------------------
        public static PlayButtonMatch Find(Bitmap bmp)
        {
            if (bmp == null) return null;
            try
            {
                Bitmap work = bmp;
                bool disposeWork = false;
                try
                {
                    if (bmp.PixelFormat != PixelFormat.Format32bppArgb)
                    {
                        work = new Bitmap(bmp.Width, bmp.Height, PixelFormat.Format32bppArgb);
                        using (Graphics g = Graphics.FromImage(work))
                        {
                            g.DrawImage(bmp, 0, 0, bmp.Width, bmp.Height);
                        }
                        disposeWork = true;
                    }
                    byte[] px = CashOutDetector.ReadPixels(work);
                    return FindInPixels(px, work.Width, work.Height);
                }
                finally
                {
                    if (disposeWork) work.Dispose();
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static bool IsGone(Bitmap bmp)
        {
            return bmp != null && Find(bmp) == null;
        }

        internal static bool IsFaceGreen(byte r, byte g, byte b)
        {
            float h, s, v;
            ColourBlobs.Hsv(r, g, b, out h, out s, out v);
            return h >= 100f && h <= 150f && s >= 0.40f && s <= 0.85f && v >= 0.50f && v <= 0.90f;
        }

        // bgra is laid out as CashOutDetector.ReadPixels produces it (BGRA, no stride padding).
        internal static PlayButtonMatch FindInPixels(byte[] bgra, int w, int h)
        {
            if (bgra == null || w < 1 || h < 1 || bgra.Length < w * h * 4) return null;

            int f = 1;
            int ww = w;
            int wh = h;
            byte[] work = bgra;
            if (h > MaxFullHeight)
            {
                f = (int)Math.Ceiling(h / (double)WorkHeight);
                ww = w / f;
                wh = h / f;
                if (ww < 1 || wh < 1) return null;
                work = Downsample(bgra, w, f, ww, wh);
            }

            PlayButtonMatch m = FindInWorking(work, ww, wh);
            if (m == null) return null;
            if (f == 1) return m;
            return ScaleUp(m, f, w, h);
        }

        // ----------------------------------------------------------------
        // Working-frame search
        // ----------------------------------------------------------------
        private static PlayButtonMatch FindInWorking(byte[] px, int W, int H)
        {
            BlobMap map = ColourBlobs.Label(px, W, H, IsFaceGreen);
            PlayButtonMatch best = null;
            foreach (Blob b in map.Blobs)
            {
                PlayButtonMatch m = Evaluate(px, W, H, b);
                if (m != null && (best == null || m.Confidence > best.Confidence)) best = m;
            }
            if (best == null || best.Confidence < MinConfidence) return null;
            return best;
        }

        private static PlayButtonMatch Evaluate(byte[] px, int W, int H, Blob b)
        {
            int M = Math.Min(W, H);
            int bw = b.W;
            int bh = b.H;

            // Hard shape gates (cheap ones first).
            if (bh < 0.030 * M || bh > 0.16 * M) return null;
            if (bw < 0.15 * M || bw > 0.80 * M || bw < 0.06 * W) return null;
            double aspect = bw / (double)bh;
            if (aspect < 4.4 || aspect > 7.5) return null;
            double fill = b.Count / (double)(bw * bh);
            if (fill < 0.55) return null;
            double cx = (b.MinX + b.MaxX) / 2.0;
            double cy = (b.MinY + b.MaxY) / 2.0;
            if (cx < 0.20 * W || cx > 0.80 * W) return null;
            if (cy < 0.30 * H || cy > 0.97 * H) return null;

            double whiteFrac;
            if (!TextOk(px, W, b, out whiteFrac)) return null;

            double paperFrac;
            if (!PaperAbove(px, W, H, b, out paperFrac)) return null;

            if (RedToLeft(px, W, H, b, cy)) return null;

            int orange = OrangeToRight(px, W, H, b, cy);
            double conf = 0.35 * paperFrac + 0.35 * fill
                + 0.20 * Math.Min(1.0, whiteFrac / 0.10)
                + 0.10 * orange;
            conf = Clamp01(conf);

            Rectangle bounds = new Rectangle(b.MinX, b.MinY, bw, bh);
            int centreY = (int)Math.Round(cy - 0.08 * bh);
            Point centre = ClampInside(new Point((b.MinX + b.MaxX) / 2, centreY), bounds);
            return new PlayButtonMatch { Bounds = bounds, Centre = centre, Confidence = conf };
        }

        // Near-white text must fill a word-sized span inside the middle of the face.
        private static bool TextOk(byte[] px, int W, Blob b, out double whiteFrac)
        {
            whiteFrac = 0;
            int insetX = (int)Math.Round(0.15 * b.W);
            int insetY = (int)Math.Round(0.15 * b.H);
            int x0 = b.MinX + insetX;
            int x1 = b.MaxX - insetX;
            int y0 = b.MinY + insetY;
            int y1 = b.MaxY - insetY;
            if (x1 < x0 || y1 < y0) return false;

            int area = (x1 - x0 + 1) * (y1 - y0 + 1);
            int white = 0;
            int minX = int.MaxValue;
            int maxX = int.MinValue;
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    int o = (y * W + x) * 4;
                    if (MinChannel(px[o + 2], px[o + 1], px[o]) >= WhiteMin)
                    {
                        white++;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                    }
                }
            }
            if (white == 0) return false;
            whiteFrac = white / (double)area;
            if (whiteFrac < 0.04 || whiteFrac > 0.45) return false;
            return (maxX - minX + 1) >= 0.18 * b.W;
        }

        // The Play button sits on a paper card, so the band directly above it must be mostly paper.
        private static bool PaperAbove(byte[] px, int W, int H, Blob b, out double frac)
        {
            frac = 0;
            int x0 = b.MinX;
            int x1 = b.MaxX;
            int y0 = (int)Math.Floor(b.MinY - 0.6 * b.H);
            int y1 = b.MinY - 2;
            if (!ClampBand(ref x0, ref x1, W) || !ClampBand(ref y0, ref y1, H)) return false;

            int area = (x1 - x0 + 1) * (y1 - y0 + 1);
            int paper = 0;
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    int o = (y * W + x) * 4;
                    byte bl = px[o];
                    byte gr = px[o + 1];
                    byte rd = px[o + 2];
                    int mx = Math.Max(rd, Math.Max(gr, bl));
                    int mn = Math.Min(rd, Math.Min(gr, bl));
                    if (mn >= PaperMin && mx - mn <= PaperSpread) paper++;
                }
            }
            frac = paper / (double)area;
            return frac >= 0.45;
        }

        // A red button immediately left of the candidate is the Decline/No button of a dialog, not Play.
        private static bool RedToLeft(byte[] px, int W, int H, Blob b, double cy)
        {
            int x0 = (int)Math.Floor(b.MinX - 1.0 * b.W);
            int x1 = b.MinX - 2;
            int y0 = (int)Math.Floor(cy - 0.25 * b.H);
            int y1 = (int)Math.Ceiling(cy + 0.25 * b.H);
            if (!ClampBand(ref x0, ref x1, W) || !ClampBand(ref y0, ref y1, H)) return false;

            int area = (x1 - x0 + 1) * (y1 - y0 + 1);
            int red = 0;
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    int o = (y * W + x) * 4;
                    if (IsRed(px[o + 2], px[o + 1], px[o])) red++;
                }
            }
            return red / (double)area >= 0.20;
        }

        // Orange button to the right of Play adds confidence only. It is never a gate.
        private static int OrangeToRight(byte[] px, int W, int H, Blob b, double cy)
        {
            int x0 = b.MaxX + 1;
            int x1 = (int)Math.Floor(b.MaxX + 0.6 * b.H);
            int y0 = (int)Math.Floor(cy - 0.25 * b.H);
            int y1 = (int)Math.Ceiling(cy + 0.25 * b.H);
            if (!ClampBand(ref x0, ref x1, W) || !ClampBand(ref y0, ref y1, H)) return 0;

            int area = (x1 - x0 + 1) * (y1 - y0 + 1);
            int orange = 0;
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    int o = (y * W + x) * 4;
                    if (IsOrange(px[o + 2], px[o + 1], px[o])) orange++;
                }
            }
            return orange / (double)area >= 0.15 ? 1 : 0;
        }

        // ----------------------------------------------------------------
        // Colour tests
        // ----------------------------------------------------------------
        private static bool IsRed(byte r, byte g, byte b)
        {
            float h, s, v;
            ColourBlobs.Hsv(r, g, b, out h, out s, out v);
            return (h < 15f || h > 345f) && s > 0.45f && v > 0.45f;
        }

        private static bool IsOrange(byte r, byte g, byte b)
        {
            float h, s, v;
            ColourBlobs.Hsv(r, g, b, out h, out s, out v);
            return h >= 20f && h <= 45f && s > 0.55f && v > 0.6f;
        }

        private static int MinChannel(byte r, byte g, byte b)
        {
            return Math.Min(r, Math.Min(g, b));
        }

        // ----------------------------------------------------------------
        // Helpers
        // ----------------------------------------------------------------
        private static byte[] Downsample(byte[] src, int w, int f, int ww, int wh)
        {
            byte[] dst = new byte[ww * wh * 4];
            for (int y = 0; y < wh; y++)
            {
                int sy = y * f;
                for (int x = 0; x < ww; x++)
                {
                    int si = (sy * w + x * f) * 4;
                    int di = (y * ww + x) * 4;
                    dst[di] = src[si];
                    dst[di + 1] = src[si + 1];
                    dst[di + 2] = src[si + 2];
                    dst[di + 3] = src[si + 3];
                }
            }
            return dst;
        }

        private static PlayButtonMatch ScaleUp(PlayButtonMatch m, int f, int w, int h)
        {
            Rectangle b = m.Bounds;
            Rectangle nb = Rectangle.FromLTRB(
                Math.Min(w, b.Left * f), Math.Min(h, b.Top * f),
                Math.Min(w, b.Right * f), Math.Min(h, b.Bottom * f));
            Point c = new Point(m.Centre.X * f + f / 2, m.Centre.Y * f + f / 2);
            return new PlayButtonMatch { Bounds = nb, Centre = ClampInside(c, nb), Confidence = m.Confidence };
        }

        // Clamps [lo, hi] to [0, limit-1]. Returns false when the band is empty.
        private static bool ClampBand(ref int lo, ref int hi, int limit)
        {
            if (lo < 0) lo = 0;
            if (hi > limit - 1) hi = limit - 1;
            return hi >= lo;
        }

        private static Point ClampInside(Point p, Rectangle r)
        {
            int x = Math.Max(r.Left, Math.Min(r.Right - 1, p.X));
            int y = Math.Max(r.Top, Math.Min(r.Bottom - 1, p.Y));
            return new Point(x, y);
        }

        private static double Clamp01(double v)
        {
            if (v < 0) return 0;
            if (v > 1) return 1;
            return v;
        }
    }
}
