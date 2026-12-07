using System;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KalinaPrintStudio
{
    /// <summary>
    /// Reads the flattened composite image that Photoshop stores in every PSD/PSB ("Maximize Compatibility",
    /// on by default), plus its ICC profile and resolution. Windows has no PSD decoder of its own.
    /// RGB and Grayscale, 8 or 16 bits. CMYK and Lab documents get a clear message instead.
    /// </summary>
    public static class Psd
    {
        public static bool Is(string path)
        {
            var e = Path.GetExtension(path).ToLowerInvariant();
            return e == ".psd" || e == ".psb";
        }

        sealed class Header
        {
            public bool Big;               // PSB
            public int Channels, W, H, Depth, Mode;
            public byte[]? Icc;
            public double Dpi = 300;
            public long LayerSectionLength;
            public long ImageDataOffset;
        }

        public static ImageInfo ReadInfo(string path)
        {
            using var fs = File.OpenRead(path);
            var h = ReadHeader(new BinaryReader(fs));
            var info = new ImageInfo { PixelW = h.W, PixelH = h.H, DPI = h.Dpi };
            if (h.Icc != null)
            {
                info.Icc = h.Icc;
                info.ProfileName = ImageLoader.IccDescription(h.Icc) ?? "embedded profile";
            }
            return info;
        }

        /// <summary>The composite as a 16-bit RGBA bitmap, and its RGB profile (null if none or not RGB).</summary>
        public static (BitmapSource bitmap, byte[]? icc) Read(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            var r = new BinaryReader(fs);
            var h = ReadHeader(r);
            fs.Position = h.ImageDataOffset;
            int compression = U16(r);
            if (compression > 1)
                throw new InvalidDataException("This PSD's flattened image uses ZIP compression, which isn't supported. Save it as a TIFF from Photoshop, or use the Photoshop script.");

            int bpc = h.Depth / 8;
            int rowBytes = h.W * bpc;
            int planes = h.Mode == 1 ? 1 : 3;                    // gray: 1, RGB: 3 (alpha and spot channels are ignored)
            var data = new ushort[(long)h.W * h.H * 4];
            for (long i = 3; i < data.Length; i += 4) data[i] = 65535;

            int[]? counts = null;
            if (compression == 1)
            {
                counts = new int[h.Channels * h.H];
                for (int i = 0; i < counts.Length; i++) counts[i] = h.Big ? (int)U32(r) : U16(r);
            }

            var row = new byte[rowBytes];
            var packed = Array.Empty<byte>();
            for (int c = 0; c < h.Channels; c++)
            {
                for (int y = 0; y < h.H; y++)
                {
                    if (compression == 0) ReadExact(fs, row, rowBytes);
                    else
                    {
                        int n = counts![c * h.H + y];
                        if (packed.Length < n) packed = new byte[n];
                        ReadExact(fs, packed, n);
                        UnpackBits(packed, n, row, rowBytes);
                    }
                    long o = (long)y * h.W * 4;
                    for (int x = 0; x < h.W; x++)
                    {
                        ushort v = bpc == 1 ? (ushort)(row[x] * 257) : (ushort)((row[2 * x] << 8) | row[2 * x + 1]);
                        long p = o + x * 4L;
                        if (planes == 1) { data[p] = v; data[p + 1] = v; data[p + 2] = v; }
                        else data[p + c] = v;
                    }
                }
                if (c == planes - 1) break;                        // alpha and spot channels aren't needed
            }

            if (h.LayerSectionLength > 0 && Uniform(data))
                throw new InvalidDataException("This PSD was saved without \"Maximize Compatibility\", so it has no flattened image to print. Use the Photoshop script, or re-save with Maximize Compatibility on.");

            var bmp = BitmapSource.Create(h.W, h.H, h.Dpi, h.Dpi, PixelFormats.Rgba64, null, data, h.W * 8);
            bmp.Freeze();
            return (bmp, h.Mode == 3 ? h.Icc : null);
        }

        static Header ReadHeader(BinaryReader r)
        {
            var s = r.BaseStream;
            if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "8BPS") throw new InvalidDataException("Not a Photoshop file.");
            int version = U16(r);
            var h = new Header { Big = version == 2 };
            s.Position += 6;
            h.Channels = U16(r);
            h.H = (int)U32(r);
            h.W = (int)U32(r);
            h.Depth = U16(r);
            h.Mode = U16(r);
            if (h.Mode != 3 && h.Mode != 1)
            {
                string m = h.Mode switch { 4 => "CMYK", 9 => "Lab", 2 => "Indexed", 0 => "Bitmap", 7 => "Multichannel", 8 => "Duotone", _ => "this color mode" };
                throw new InvalidDataException($"This PSD is in {m}. Convert it to RGB in Photoshop (Image > Mode > RGB Color), or use the Photoshop script, which sends an RGB copy.");
            }
            if (h.Depth != 8 && h.Depth != 16)
                throw new InvalidDataException(h.Depth == 32
                    ? "This PSD is 32-bit (HDR). Convert it to 16-bit in Photoshop (Image > Mode > 16 Bits/Channel) first."
                    : $"{h.Depth}-bit PSDs aren't supported.");

            long colorLen = U32(r); s.Position += colorLen;

            long resLen = U32(r);
            long resEnd = s.Position + resLen;
            while (s.Position + 12 <= resEnd)
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "8BIM") break;
                int id = U16(r);
                int nameLen = r.ReadByte();
                s.Position += nameLen + ((nameLen + 1) % 2);       // Pascal string padded to an even length
                long size = U32(r);
                long next = s.Position + size + (size % 2);
                if (id == 0x040F && size > 128)
                {
                    var icc = r.ReadBytes((int)size);
                    if (Encoding.ASCII.GetString(icc, 16, 4) == "RGB ") h.Icc = icc;
                }
                else if (id == 0x03ED && size >= 16)
                {
                    double ppi = U32(r) / 65536.0;
                    if (ppi > 1) h.Dpi = ppi;
                }
                s.Position = next;
            }
            s.Position = resEnd;

            h.LayerSectionLength = h.Big ? (long)U64(r) : U32(r);
            s.Position += h.LayerSectionLength;
            h.ImageDataOffset = s.Position;
            return h;
        }

        static void UnpackBits(byte[] src, int n, byte[] dst, int want)
        {
            int i = 0, o = 0;
            while (i < n && o < want)
            {
                sbyte k = (sbyte)src[i++];
                if (k >= 0)
                {
                    int len = Math.Min(k + 1, Math.Min(want - o, n - i));
                    Buffer.BlockCopy(src, i, dst, o, len);
                    i += k + 1; o += len;
                }
                else if (k != -128)
                {
                    if (i >= n) break;
                    byte b = src[i++];
                    int len = Math.Min(1 - k, want - o);
                    for (int j = 0; j < len; j++) dst[o++] = b;
                }
            }
            if (o < want) Array.Clear(dst, o, want - o);
        }

        static bool Uniform(ushort[] d)
        {
            for (long i = 4; i < d.Length; i += 4)
                if (d[i] != d[0] || d[i + 1] != d[1] || d[i + 2] != d[2]) return false;
            return true;
        }

        static void ReadExact(Stream s, byte[] buf, int n)
        {
            int got = 0;
            while (got < n)
            {
                int k = s.Read(buf, got, n - got);
                if (k <= 0) throw new EndOfStreamException("The PSD file ends early.");
                got += k;
            }
        }

        static int U16(BinaryReader r) { var b = r.ReadBytes(2); return (b[0] << 8) | b[1]; }
        static uint U32(BinaryReader r) { var b = r.ReadBytes(4); return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3]; }
        static ulong U64(BinaryReader r) => ((ulong)U32(r) << 32) | U32(r);
    }
}
