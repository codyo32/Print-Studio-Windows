using System;
using System.Runtime.InteropServices;
using System.Text;

namespace KalinaPrintStudio
{
    [StructLayout(LayoutKind.Sequential)]
    public struct P900GamutStats
    {
        public ulong total;
        public ulong outCount;
        public double meanDeltaE;
        public double perceptualShift;
    }

    /// <summary>Calls into p900color.dll: Little CMS plus the original p900shim.c and p900win.c.</summary>
    internal static unsafe class Native
    {
        const string Dll = "p900color.dll";

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int p900_convert(byte* srcIcc, uint srcIccLen,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string dstPath,
            int intent, int bpc,
            void* src, int srcBits, nuint srcStride,
            void* dst, nuint dstStride,
            uint width, uint height,
            byte* err, nuint errLen);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int p900_gamut_scan(byte* srcIcc, uint srcIccLen,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string paperPath,
            int intent, int bpc,
            void* src, int srcBits, nuint srcStride,
            uint width, uint height,
            byte* mask, nuint maskStride,
            P900GamutStats* stats,
            byte* err, nuint errLen);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int p900_softproof(byte* srcIcc, uint srcIccLen,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string paperPath,
            int intent, int bpc, int simulatePaper,
            void* src, int srcBits, nuint srcStride,
            uint width, uint height,
            byte* dst, nuint dstStride,
            byte* err, nuint errLen);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint p900win_srgb_icc(byte* buf, uint bufLen);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int p900win_is_printer_rgb([MarshalAs(UnmanagedType.LPUTF8Str)] string path);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        public static extern uint p900win_profile_name([MarshalAs(UnmanagedType.LPUTF8Str)] string path, char* outBuf, uint outLen);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int p900win_to_display(byte* srcIcc, uint srcIccLen,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? displayPath,
            void* src, int srcBits, nuint srcStride,
            byte* dst, nuint dstStride,
            uint width, uint height,
            byte* err, nuint errLen);

        public static string ErrText(byte* err) => Marshal.PtrToStringUTF8((IntPtr)err) ?? "Unknown error";

        static byte[]? _srgb;
        /// <summary>The sRGB profile used when an image has none (same rule as the Mac app).</summary>
        public static byte[] SRGBIcc
        {
            get
            {
                if (_srgb != null) return _srgb;
                uint n = p900win_srgb_icc(null, 0);
                var b = new byte[n];
                fixed (byte* p = b) p900win_srgb_icc(p, n);
                return _srgb = b;
            }
        }

        public static string? ProfileDescription(string path)
        {
            try
            {
                var buf = new char[256];
                fixed (char* p = buf)
                {
                    uint n = p900win_profile_name(path, p, (uint)buf.Length);
                    return n > 0 ? new string(p, 0, (int)n).Trim() : null;
                }
            }
            catch { return null; }
        }

        // ---- Windows: the monitor's ICC profile ----

        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        static extern bool GetICMProfileW(IntPtr hdc, ref uint size, StringBuilder? name);

        /// <summary>Path of the display profile Windows has assigned to the main monitor, or null.</summary>
        public static string? DisplayProfilePath()
        {
            IntPtr dc = GetDC(IntPtr.Zero);
            try
            {
                uint size = 0;
                GetICMProfileW(dc, ref size, null);
                if (size == 0) return null;
                var sb = new StringBuilder((int)size);
                if (!GetICMProfileW(dc, ref size, sb)) return null;
                var p = sb.ToString();
                if (p.EndsWith("sRGB Color Space Profile.icm", StringComparison.OrdinalIgnoreCase)) return null;
                return System.IO.File.Exists(p) ? p : null;
            }
            finally { ReleaseDC(IntPtr.Zero, dc); }
        }
    }
}
