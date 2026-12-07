using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KalinaPrintStudio
{
    public static class AppPaths
    {
        public static string DataFolder
        {
            get
            {
                var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KalinaPrintStudio");
                Directory.CreateDirectory(d);
                return d;
            }
        }
        public static string Inbox => Path.Combine(DataFolder, "Inbox");
        public static string TempFolder
        {
            get
            {
                var d = Path.Combine(Path.GetTempPath(), "P900Print");
                Directory.CreateDirectory(d);
                return d;
            }
        }
    }

    /// <summary>An RGBA image with 16 bits per channel, in its own ICC profile. The shape p900shim.c expects.</summary>
    public sealed class Rgba16
    {
        public int W, H;
        public ushort[] Data = Array.Empty<ushort>();
        public byte[] Icc = Array.Empty<byte>();
        public int Stride => W * 8;

        public Rgba16 Clone() => new Rgba16 { W = W, H = H, Data = (ushort[])Data.Clone(), Icc = Icc };
    }

    public sealed class ImageInfo
    {
        public int PixelW, PixelH;
        public double DPI = 300;
        public string ProfileName = "no profile";
        public byte[]? Icc;
        public DateTime? Taken;
        public int Orientation = 1;
    }

    public static class ImageLoader
    {
        static BitmapFrame Open(string path)
        {
            using var fs = File.OpenRead(path);
            var dec = BitmapDecoder.Create(fs,
                BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.OnLoad);
            return dec.Frames[0];
        }

        public static ImageInfo ReadInfo(string path)
        {
            if (Psd.Is(path)) return Psd.ReadInfo(path);
            using var fs = File.OpenRead(path);
            var dec = BitmapDecoder.Create(fs,
                BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation,
                BitmapCacheOption.None);
            var f = dec.Frames[0];
            var info = new ImageInfo { PixelW = f.PixelWidth, PixelH = f.PixelHeight };
            // Windows reports 96 when a file has no resolution, so 96 counts as missing (the Mac app uses 300 then).
            info.DPI = f.DpiX > 1 && Math.Abs(f.DpiX - 96) > 0.01 ? f.DpiX : 300;
            info.Icc = ReadIcc(f);
            if (info.Icc != null)
            {
                info.ProfileName = IccDescription(info.Icc) ?? "embedded profile";
            }
            if (f.Metadata is BitmapMetadata md)
            {
                try
                {
                    if (DateTime.TryParse(md.DateTaken, out var d)) info.Taken = d;
                }
                catch { }
                try
                {
                    var o = md.GetQuery("System.Photo.Orientation");
                    if (o is ushort u) info.Orientation = u;
                }
                catch { }
            }
            return info;
        }

        static byte[]? ReadIcc(BitmapFrame f)
        {
            try
            {
                var ctxs = f.ColorContexts;
                if (ctxs == null || ctxs.Count == 0) return null;
                using var s = ctxs[0].OpenProfileStream();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                var b = ms.ToArray();
                if (b.Length < 132) return null;
                // Only RGB profiles can describe these pixels.
                return System.Text.Encoding.ASCII.GetString(b, 16, 4) == "RGB " ? b : null;
            }
            catch { return null; }
        }

        public static string? IccDescription(byte[] icc)
        {
            try
            {
                var tmp = Path.Combine(AppPaths.TempFolder, "desc-" + Guid.NewGuid().ToString("N") + ".icc");
                File.WriteAllBytes(tmp, icc);
                var d = Native.ProfileDescription(tmp);
                File.Delete(tmp);
                return d;
            }
            catch { return null; }
        }

        /// <summary>
        /// Decodes the image resampled to targetW x targetH as 16-bit RGBA in its own profile (sRGB when it has none).
        /// The equivalent of drawing it into a 16-bit CGContext in the Mac app.
        /// </summary>
        public static Rgba16 Decode(string path, int targetW, int targetH, out bool hadProfile)
        {
            BitmapSource f; byte[]? icc;
            if (Psd.Is(path)) (f, icc) = Psd.Read(path);
            else { var frame = Open(path); f = frame; icc = ReadIcc(frame); }
            hadProfile = icc != null;
            BitmapSource src = f.Format == PixelFormats.Rgba64 ? f : new FormatConvertedBitmap(f, PixelFormats.Rgba64, null, 0);
            if (targetW != f.PixelWidth || targetH != f.PixelHeight)
            {
                src = new TransformedBitmap(src, new ScaleTransform(
                    (double)targetW / f.PixelWidth, (double)targetH / f.PixelHeight));
                // TransformedBitmap rounds its size; make sure it is exactly what was asked.
                if (src.PixelWidth != targetW || src.PixelHeight != targetH)
                {
                    targetW = src.PixelWidth; targetH = src.PixelHeight;
                }
                // WIC may scale in a different pixel format (e.g. 128-bit float for 8-bit sources),
                // so convert back to 16-bit RGBA before copying out.
                if (src.Format != PixelFormats.Rgba64)
                    src = new FormatConvertedBitmap(src, PixelFormats.Rgba64, null, 0);
            }
            var img = new Rgba16 { W = targetW, H = targetH, Icc = icc ?? Native.SRGBIcc };
            img.Data = new ushort[targetW * targetH * 4];
            src.CopyPixels(img.Data, img.Stride, 0);
            return img;
        }

        /// <summary>A smaller copy for the preview, at most maxSide pixels on the long edge.</summary>
        public static Rgba16 DecodePreview(string path, int pixelW, int pixelH, int maxSide)
        {
            double f = Math.Min(1.0, (double)maxSide / Math.Max(pixelW, pixelH));
            int w = Math.Max(1, (int)Math.Round(pixelW * f));
            int h = Math.Max(1, (int)Math.Round(pixelH * f));
            return Decode(path, w, h, out _);
        }

        /// <summary>Box-filter downscale for the quick gamut checks (like drawing into a smaller context).</summary>
        public static Rgba16 Shrink(Rgba16 s, int maxSide)
        {
            int longSide = Math.Max(s.W, s.H);
            if (longSide <= maxSide) return s;
            double f = (double)maxSide / longSide;
            int w = Math.Max(1, (int)Math.Round(s.W * f));
            int h = Math.Max(1, (int)Math.Round(s.H * f));
            var o = new Rgba16 { W = w, H = h, Icc = s.Icc, Data = new ushort[w * h * 4] };
            for (int y = 0; y < h; y++)
            {
                int y0 = y * s.H / h, y1 = Math.Max(y0 + 1, (y + 1) * s.H / h);
                for (int x = 0; x < w; x++)
                {
                    int x0 = x * s.W / w, x1 = Math.Max(x0 + 1, (x + 1) * s.W / w);
                    long r = 0, g = 0, b = 0, n = 0;
                    for (int yy = y0; yy < y1; yy++)
                    {
                        int row = yy * s.W * 4;
                        for (int xx = x0; xx < x1; xx++)
                        {
                            int p = row + xx * 4;
                            r += s.Data[p]; g += s.Data[p + 1]; b += s.Data[p + 2]; n++;
                        }
                    }
                    int q = (y * w + x) * 4;
                    o.Data[q] = (ushort)(r / n); o.Data[q + 1] = (ushort)(g / n); o.Data[q + 2] = (ushort)(b / n); o.Data[q + 3] = 65535;
                }
            }
            return o;
        }
    }

    /// <summary>
    /// The three tone adjustments, same math as Tone.swift. All 0 means untouched.
    /// Brightness and contrast keep pure black and white where they are, so nothing clips.
    /// </summary>
    public struct Tone : IEquatable<Tone>
    {
        public const double Min = -50, Max = 50;
        public double Brightness, Contrast, Saturation;

        public bool IsNeutral => Brightness == 0 && Contrast == 0 && Saturation == 0;

        public static double BrightnessExponent(double v) => Math.Pow(2, -v / 100);

        public double Curve(double x)
        {
            double y = x;
            if (Brightness != 0) y = Math.Pow(y, BrightnessExponent(Brightness));
            if (Contrast != 0)
            {
                double k = Contrast / 50 * 0.7;
                y = y - k * Math.Sin(2 * Math.PI * y) / (2 * Math.PI);
            }
            return Math.Min(1, Math.Max(0, y));
        }

        public float SaturationFactor => (float)Math.Pow(2, Saturation / 50);

        /// <summary>Adjusts a 16-bit RGBA buffer in place.</summary>
        public static void Apply(Tone t, Rgba16 img)
        {
            if (t.IsNeutral) return;
            bool curved = t.Brightness != 0 || t.Contrast != 0;
            ushort[]? lut = null;
            if (curved)
            {
                lut = new ushort[65536];
                for (int i = 0; i < 65536; i++) lut[i] = (ushort)Math.Round(65535 * t.Curve(i / 65535.0));
            }
            float? sat = t.Saturation != 0 ? t.SaturationFactor : null;
            var d = img.Data;
            int n = img.W * img.H;
            System.Threading.Tasks.Parallel.For(0, img.H, y =>
            {
                int start = y * img.W * 4, end = start + img.W * 4;
                for (int p = start; p < end; p += 4)
                {
                    ushort r = d[p], g = d[p + 1], b = d[p + 2];
                    if (lut != null) { r = lut[r]; g = lut[g]; b = lut[b]; }
                    if (sat is float f)
                    {
                        float rf = r, gf = g, bf = b;
                        float luma = 0.2126f * rf + 0.7152f * gf + 0.0722f * bf;
                        r = (ushort)MathF.Round(Math.Clamp(luma + (rf - luma) * f, 0, 65535));
                        g = (ushort)MathF.Round(Math.Clamp(luma + (gf - luma) * f, 0, 65535));
                        b = (ushort)MathF.Round(Math.Clamp(luma + (bf - luma) * f, 0, 65535));
                    }
                    d[p] = r; d[p + 1] = g; d[p + 2] = b;
                }
            });
        }

        public static Rgba16 Adjusted(Rgba16 img, Tone t)
        {
            if (t.IsNeutral) return img;
            var c = img.Clone();
            Apply(t, c);
            return c;
        }

        public bool Equals(Tone o) => Brightness == o.Brightness && Contrast == o.Contrast && Saturation == o.Saturation;
        public override bool Equals(object? obj) => obj is Tone t && Equals(t);
        public override int GetHashCode() => HashCode.Combine(Brightness, Contrast, Saturation);
    }

    public sealed class PipelineException : Exception
    {
        public PipelineException(string m) : base(m) { }
    }

    /// <summary>Color work, all through p900color.dll (Little CMS).</summary>
    public static unsafe class ColorOps
    {
        static string? _display;
        static bool _displayRead;
        public static string? DisplayProfile
        {
            get
            {
                if (!_displayRead) { _display = Native.DisplayProfilePath(); _displayRead = true; }
                return _display;
            }
        }

        /// <summary>Converts to the paper profile. Returns 8-bit RGBA.</summary>
        public static byte[] ToPaper(Rgba16 src, string paperPath, Intent intent, bool bpc)
        {
            var dst = new byte[src.W * src.H * 4];
            var err = stackalloc byte[256];
            int rc;
            fixed (byte* icc = src.Icc)
            fixed (ushort* s = src.Data)
            fixed (byte* d = dst)
            {
                rc = Native.p900_convert(icc, (uint)src.Icc.Length, paperPath, Labels.CmsCode(intent), bpc ? 1 : 0,
                    s, 16, (nuint)src.Stride, d, (nuint)(src.W * 4), (uint)src.W, (uint)src.H, err, 256);
            }
            if (rc != 0) throw new PipelineException(Native.ErrText(err));
            return dst;
        }

        public static (P900GamutStats stats, byte[]? mask, int w, int h) GamutScan(Rgba16 img, string paperPath, Intent intent,
            bool bpc, bool wantMask, int maxSide)
        {
            var s = ImageLoader.Shrink(img, maxSide);
            var stats = new P900GamutStats();
            byte[]? mask = wantMask ? new byte[s.W * s.H * 4] : null;
            var err = stackalloc byte[256];
            int rc;
            fixed (byte* icc = s.Icc)
            fixed (ushort* p = s.Data)
            fixed (byte* m = mask)
            {
                rc = Native.p900_gamut_scan(icc, (uint)s.Icc.Length, paperPath, Labels.CmsCode(intent), bpc ? 1 : 0,
                    p, 16, (nuint)s.Stride, (uint)s.W, (uint)s.H, wantMask ? m : null, (nuint)(s.W * 4), &stats, err, 256);
            }
            if (rc != 0) throw new PipelineException(Native.ErrText(err));
            return (stats, mask, s.W, s.H);
        }

        /// <summary>Soft proof: the photo as the paper will render it, in sRGB 8-bit RGBA.</summary>
        public static Rgba8 SoftProof(Rgba16 img, string paperPath, Intent intent, bool bpc, bool simulatePaper, int maxSide)
        {
            var s = ImageLoader.Shrink(img, maxSide);
            var o = new Rgba8 { W = s.W, H = s.H, Data = new byte[s.W * s.H * 4] };
            var err = stackalloc byte[256];
            int rc;
            fixed (byte* icc = s.Icc)
            fixed (ushort* p = s.Data)
            fixed (byte* d = o.Data)
            {
                rc = Native.p900_softproof(icc, (uint)s.Icc.Length, paperPath, Labels.CmsCode(intent), bpc ? 1 : 0,
                    simulatePaper ? 1 : 0, p, 16, (nuint)s.Stride, (uint)s.W, (uint)s.H, d, (nuint)(s.W * 4), err, 256);
            }
            if (rc != 0) throw new PipelineException(Native.ErrText(err));
            return o;
        }

        /// <summary>A WPF bitmap for the screen: converted from the image's profile to the monitor's profile.</summary>
        public static BitmapSource ToScreen(Rgba16 img)
        {
            var dst = new byte[img.W * img.H * 4];
            var err = stackalloc byte[256];
            int rc;
            fixed (byte* icc = img.Icc)
            fixed (ushort* s = img.Data)
            fixed (byte* d = dst)
            {
                rc = Native.p900win_to_display(icc, (uint)img.Icc.Length, DisplayProfile, s, 16, (nuint)img.Stride,
                    d, (nuint)(img.W * 4), (uint)img.W, (uint)img.H, err, 256);
            }
            if (rc != 0) throw new PipelineException(Native.ErrText(err));
            return Freeze(BitmapSource.Create(img.W, img.H, 96, 96, PixelFormats.Bgra32, null, dst, img.W * 4));
        }

        /// <summary>sRGB 8-bit RGBA (the soft proof) to the screen.</summary>
        public static BitmapSource ToScreen(Rgba8 img)
        {
            var dst = new byte[img.W * img.H * 4];
            var err = stackalloc byte[256];
            int rc;
            fixed (byte* s = img.Data)
            fixed (byte* d = dst)
            {
                rc = Native.p900win_to_display(null, 0, DisplayProfile, s, 8, (nuint)(img.W * 4),
                    d, (nuint)(img.W * 4), (uint)img.W, (uint)img.H, err, 256);
            }
            if (rc != 0) throw new PipelineException(Native.ErrText(err));
            return Freeze(BitmapSource.Create(img.W, img.H, 96, 96, PixelFormats.Bgra32, null, dst, img.W * 4));
        }

        /// <summary>The magenta gamut mask (straight RGBA) as a WPF bitmap.</summary>
        public static BitmapSource MaskToBitmap(byte[] rgba, int w, int h)
        {
            var bgra = new byte[rgba.Length];
            for (int i = 0; i < rgba.Length; i += 4)
            {
                byte a = rgba[i + 3];
                // Premultiply for Pbgra32.
                bgra[i] = (byte)(rgba[i + 2] * a / 255);
                bgra[i + 1] = (byte)(rgba[i + 1] * a / 255);
                bgra[i + 2] = (byte)(rgba[i] * a / 255);
                bgra[i + 3] = a;
            }
            return Freeze(BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, bgra, w * 4));
        }

        static BitmapSource Freeze(BitmapSource b) { b.Freeze(); return b; }
    }

    public sealed class Rgba8
    {
        public int W, H;
        public byte[] Data = Array.Empty<byte>();
    }
}
