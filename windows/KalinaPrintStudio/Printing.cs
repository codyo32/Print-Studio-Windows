using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Printing;
using System.Runtime.InteropServices;
using System.Text;

namespace KalinaPrintStudio
{
    /// <summary>One print, ready to run. Same steps as PrintJob.swift: resample to 360 ppi, tone, convert to the paper, place.</summary>
    public sealed class PrintJob
    {
        public string ImagePath = "";
        public int PixelW, PixelH;
        public LayoutResult Layout = null!;
        public SheetSize Sheet = null!;
        public PaperPreset Paper = null!;
        public Intent Intent;
        public bool BlackPoint;
        public string Printer = "";
        public byte[]? DevMode;
        public int Copies = 1;
        public Tone Tone;
        public string Title = "";

        /// <summary>Runs the whole job. Returns a status message for the log.</summary>
        public string Run(bool dryRun)
        {
            var lines = new List<string>();
            double aspect = (double)PixelW / Math.Max(PixelH, 1);
            int wantW = (int)Math.Round(Layout.Rect.W / 72 * P900.TargetPPI);
            int tw = Math.Max(16, Math.Min(PixelW, wantW));
            int th = Math.Max(16, (int)Math.Round(tw / aspect));
            if (tw < wantW) lines.Add($"Source is smaller than {(int)P900.TargetPPI} ppi at this size, left at native resolution.");
            else lines.Add($"Resampled to {tw} x {th} px ({(int)P900.TargetPPI} ppi).");

            var src = ImageLoader.Decode(ImagePath, tw, th, out bool hadProfile);
            if (!hadProfile) lines.Add("Image has no RGB profile, treated as sRGB.");
            Tone.Apply(Tone, src);
            var toneNotes = new List<string>();
            if (Tone.Brightness != 0) toneNotes.Add($"brightness {(int)Math.Round(Tone.Brightness):+0;-0}");
            if (Tone.Contrast != 0) toneNotes.Add($"contrast {(int)Math.Round(Tone.Contrast):+0;-0}");
            if (Tone.Saturation != 0) toneNotes.Add($"saturation {(int)Math.Round(Tone.Saturation):+0;-0}");
            if (toneNotes.Count > 0) lines.Add("Adjusted: " + string.Join(", ", toneNotes) + ".");

            var rgba = ColorOps.ToPaper(src, Paper.Path, Intent, BlackPoint);
            int w = src.W, h = src.H;
            src = null!;
            lines.Add($"Converted to {Paper.Name}, {Labels.Of(Intent)}{(BlackPoint ? ", black point compensation" : "")}.");

            if (dryRun)
            {
                var pdf = PdfWriter.Write(rgba, w, h, Layout, Title);
                Process.Start(new ProcessStartInfo(pdf) { UseShellExecute = true });
                lines.Add("PDF opened (nothing was sent to the printer).");
                return string.Join("\n", lines);
            }

            lines.Add(Spooler.Submit(rgba, w, h, this));
            return string.Join("\n", lines);
        }
    }

    /// <summary>A one-page PDF with the converted image and crop marks, exactly what the printer gets.</summary>
    public static class TraceLog { }
    public static class PdfWriter
    {
        public static string Write(byte[] rgba, int w, int h, LayoutResult layout, string title)
        {
            var safe = string.Concat(title.Split(Path.GetInvalidFileNameChars()));
            var path = Path.Combine(AppPaths.TempFolder, $"{safe}-{DateTimeOffset.Now.ToUnixTimeSeconds()}.pdf");

            // Pixels as RGB, zlib compressed.
            var rgb = new byte[w * h * 3];
            for (int i = 0, j = 0; i < rgba.Length; i += 4, j += 3) { rgb[j] = rgba[i]; rgb[j + 1] = rgba[i + 1]; rgb[j + 2] = rgba[i + 2]; }
            byte[] img;
            using (var ms = new MemoryStream())
            {
                using (var z = new ZLibStream(ms, CompressionLevel.Fastest, true)) z.Write(rgb, 0, rgb.Length);
                img = ms.ToArray();
            }

            var ci = System.Globalization.CultureInfo.InvariantCulture;
            string F(double v) => v.ToString("0.###", ci);
            var c = new StringBuilder();
            c.Append("q\n");
            if (layout.Landscape) c.Append($"0 1 -1 0 {F(layout.CanvasW)} 0 cm\n");
            var r = layout.Rect;
            c.Append($"q {F(r.W)} 0 0 {F(r.H)} {F(r.X)} {F(r.Y)} cm /Im0 Do Q\n");
            if (layout.CropMarks && !layout.Bleed)
            {
                c.Append("0 0 0 RG 0.5 w\n");
                foreach (var (x1, y1, x2, y2) in CropMarks.Segments(layout.Trim, layout.MarkScale))
                    c.Append($"{F(x1)} {F(y1)} m {F(x2)} {F(y2)} l S\n");
            }
            c.Append("Q\n");
            var content = Encoding.ASCII.GetBytes(c.ToString());

            using var fs = File.Create(path);
            var offsets = new List<long>();
            void W(string s) { var b = Encoding.ASCII.GetBytes(s); fs.Write(b, 0, b.Length); }
            W("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");
            offsets.Add(fs.Position); W("1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n");
            offsets.Add(fs.Position); W("2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n");
            offsets.Add(fs.Position);
            W($"3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 {F(layout.CanvasW)} {F(layout.CanvasH)}] " +
              "/Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >> endobj\n");
            offsets.Add(fs.Position);
            W($"4 0 obj << /Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceRGB " +
              $"/BitsPerComponent 8 /Filter /FlateDecode /Length {img.Length} >>\nstream\n");
            fs.Write(img, 0, img.Length);
            W("\nendstream endobj\n");
            offsets.Add(fs.Position);
            W($"5 0 obj << /Length {content.Length} >>\nstream\n");
            fs.Write(content, 0, content.Length);
            W("\nendstream endobj\n");
            long xref = fs.Position;
            W($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
            foreach (var o in offsets) W($"{o:D10} 00000 n \n");
            W($"trailer << /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            return path;
        }
    }

    /// <summary>Talks to the Windows print system and the Epson driver.</summary>
    public static class Spooler
    {
        public enum PreflightKind { Ok, Offline, Queued }

        public static List<string> Printers()
        {
            var l = new List<string>();
            foreach (string p in PrinterSettings.InstalledPrinters) l.Add(p);
            return l;
        }

        /// <summary>The saved printer if it is still installed, else the first Epson photo printer, else null.</summary>
        public static string? Resolve(string preferred)
        {
            var all = Printers();
            if (all.Contains(preferred)) return preferred;
            return all.FirstOrDefault(p => p.Contains("P900", StringComparison.OrdinalIgnoreCase))
                ?? all.FirstOrDefault(p => p.Contains("Epson", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The queue's port, e.g. "IP_192.168.1.20", "WSD-…" or an IPP URL.</summary>
        public static string? PortName(string printer)
        {
            try { return Queue(printer)?.QueuePort?.Name; } catch { return null; }
        }

        static PrintQueue? Queue(string printer)
        {
            try
            {
                var server = new LocalPrintServer();
                return server.GetPrintQueues(new[] { EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections })
                    .FirstOrDefault(q => string.Equals(q.FullName, printer, StringComparison.OrdinalIgnoreCase) ||
                                         string.Equals(q.Name, printer, StringComparison.OrdinalIgnoreCase));
            }
            catch { return null; }
        }

        public sealed class Status
        {
            public bool Found, Offline, Printing, Paused, Error;
            public int Jobs;
            public string Text = "unknown";
        }

        public static Status GetStatus(string printer)
        {
            var s = new Status();
            var q = Queue(printer);
            if (q == null) return s;
            try
            {
                q.Refresh();
                s.Found = true;
                s.Offline = q.IsOffline || q.IsNotAvailable;
                s.Paused = q.IsPaused;
                s.Error = q.IsInError || q.IsPaperJammed || q.IsOutOfPaper || q.HasPaperProblem || q.IsDoorOpened;
                s.Printing = q.IsPrinting;
                // Jobs still waiting; printed jobs that Windows keeps ("Keep printed documents") don't count.
                try { s.Jobs = q.GetPrintJobInfoCollection().Count(j => !j.IsPrinted && !j.IsCompleted && !j.IsDeleted); }
                catch { s.Jobs = q.NumberOfJobs; }
                s.Text = s.Offline ? "offline" : s.Paused ? "paused" : s.Error ? "needs attention" : s.Printing ? "printing" : "idle";
                if (q.IsOutOfPaper) s.Text = "out of paper";
                else if (q.IsPaperJammed) s.Text = "paper jam";
            }
            catch { }
            return s;
        }

        /// <summary>Looks at the print queue before anything is sent.</summary>
        public static (PreflightKind kind, string message, int jobs) Preflight(string printer)
        {
            var s = GetStatus(printer);
            if (s.Found && (s.Offline || s.Paused))
                return (PreflightKind.Offline, "The printer looks offline or paused, so nothing was sent. Check that it is on and connected (USB or network), then try again.", 0);
            return s.Jobs > 0 ? (PreflightKind.Queued, "", s.Jobs) : (PreflightKind.Ok, "", 0);
        }

        public static int CancelAll(string printer)
        {
            var q = Queue(printer);
            if (q == null) return 0;
            int n = 0;
            try
            {
                foreach (var j in q.GetPrintJobInfoCollection()) { try { j.Cancel(); n++; } catch { } }
            }
            catch { }
            return n;
        }

        // ---- Epson driver settings (DEVMODE) ----

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool OpenPrinterW(string name, out IntPtr h, IntPtr defaults);
        [DllImport("winspool.drv", SetLastError = true)]
        static extern bool ClosePrinter(IntPtr h);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern int DocumentPropertiesW(IntPtr hwnd, IntPtr hPrinter, string name, IntPtr outDm, IntPtr inDm, int mode);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr h);
        [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr h);

        const int DM_OUT_BUFFER = 2, DM_IN_PROMPT = 4, DM_IN_BUFFER = 8, IDOK = 1;

        /// <summary>
        /// Opens the Epson driver's own settings window, starting from `start` (or the printer's defaults),
        /// and returns what you chose there, or null if you cancelled.
        /// </summary>
        public static byte[]? EditDriverSettings(IntPtr owner, string printer, byte[]? start)
        {
            if (!OpenPrinterW(printer, out var h, IntPtr.Zero)) return null;
            try
            {
                int size = DocumentPropertiesW(owner, h, printer, IntPtr.Zero, IntPtr.Zero, 0);
                if (size <= 0) return null;
                IntPtr outBuf = Marshal.AllocHGlobal(Math.Max(size, start?.Length ?? 0));
                IntPtr inBuf = IntPtr.Zero;
                try
                {
                    int mode = DM_OUT_BUFFER | DM_IN_PROMPT;
                    if (start != null && start.Length >= size - 4096)
                    {
                        inBuf = Marshal.AllocHGlobal(start.Length);
                        Marshal.Copy(start, 0, inBuf, start.Length);
                        mode |= DM_IN_BUFFER;
                    }
                    int rc = DocumentPropertiesW(owner, h, printer, outBuf, inBuf, mode);
                    if (rc != IDOK) return null;
                    short dmSize = Marshal.ReadInt16(outBuf, 68);
                    short extra = Marshal.ReadInt16(outBuf, 70);
                    var bytes = new byte[dmSize + extra];
                    Marshal.Copy(outBuf, bytes, 0, bytes.Length);
                    return bytes;
                }
                finally
                {
                    Marshal.FreeHGlobal(outBuf);
                    if (inBuf != IntPtr.Zero) Marshal.FreeHGlobal(inBuf);
                }
            }
            finally { ClosePrinter(h); }
        }

        /// <summary>Reads the Windows-standard paper/quality fields out of a saved DEVMODE, for showing in the app.</summary>
        public static string Describe(byte[]? dm)
        {
            if (dm == null || dm.Length < 106) return "not set";
            var form = Encoding.Unicode.GetString(dm, 102, 64).TrimEnd('\0');
            return form.Length > 0 ? form : "saved";
        }

        /// <summary>Turns off Windows color management (ICM) in a DEVMODE, so the converted pixels go to the driver untouched.</summary>
        static byte[] WithoutICM(byte[] dm)
        {
            var b = (byte[])dm.Clone();
            short dmSize = BitConverter.ToInt16(b, 68);
            if (dmSize >= 192 && b.Length >= 192)
            {
                const int DM_ICMMETHOD = 0x00800000, DMICMMETHOD_NONE = 1;
                int fields = BitConverter.ToInt32(b, 72) | DM_ICMMETHOD;
                BitConverter.GetBytes(fields).CopyTo(b, 72);
                BitConverter.GetBytes(DMICMMETHOD_NONE).CopyTo(b, 188);
            }
            return b;
        }

        static void ApplyDevMode(PrinterSettings ps, PageSettings page, byte[] dm)
        {
            var bytes = WithoutICM(dm);
            IntPtr h = GlobalAlloc(0x0042, (UIntPtr)bytes.Length);   // GHND
            try
            {
                IntPtr p = GlobalLock(h);
                Marshal.Copy(bytes, 0, p, bytes.Length);
                GlobalUnlock(h);
                ps.SetHdevmode(h);
                page.SetHdevmode(h);
            }
            finally { GlobalFree(h); }
        }

        /// <summary>The driver's paper size that matches the sheet, preferring a borderless one for full bleed.</summary>
        static PaperSize MatchPaper(PrinterSettings ps, SheetSize sheet, bool bleed)
        {
            int w = (int)Math.Round(sheet.PaperW / 72 * 100), h = (int)Math.Round(sheet.PaperH / 72 * 100);
            var matches = ps.PaperSizes.Cast<PaperSize>()
                .Where(p => (Math.Abs(p.Width - w) <= 8 && Math.Abs(p.Height - h) <= 8) ||
                            (Math.Abs(p.Width - h) <= 8 && Math.Abs(p.Height - w) <= 8))
                .ToList();
            bool IsBorderless(PaperSize p) => p.PaperName.Contains("borderless", StringComparison.OrdinalIgnoreCase);
            var best = matches.FirstOrDefault(p => IsBorderless(p) == bleed) ?? matches.FirstOrDefault();
            return best ?? new PaperSize(sheet.Label.Replace(" ", ""), w, h);
        }

        /// <summary>Sends the converted image to the printer through the Epson driver, using the paper's saved driver settings.</summary>
        public static string Submit(byte[] rgba, int w, int h, PrintJob job)
        {
            using var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            bmp.SetResolution((float)P900.TargetPPI, (float)P900.TargetPPI);
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, bmp.PixelFormat);
            unsafe
            {
                fixed (byte* src = rgba)
                {
                    for (int y = 0; y < h; y++)
                    {
                        byte* row = (byte*)data.Scan0 + y * data.Stride;
                        byte* s = src + y * w * 4;
                        for (int x = 0; x < w; x++)
                        {
                            row[x * 3] = s[x * 4 + 2]; row[x * 3 + 1] = s[x * 4 + 1]; row[x * 3 + 2] = s[x * 4];
                        }
                    }
                }
            }
            bmp.UnlockBits(data);

            using var doc = new PrintDocument();
            doc.DocumentName = job.Title;
            doc.PrintController = new StandardPrintController();   // no "Printing page 1" box
            var ps = doc.PrinterSettings;
            ps.PrinterName = job.Printer;
            if (!ps.IsValid) throw new PipelineException($"Printer \"{job.Printer}\" was not found.");
            var page = doc.DefaultPageSettings;
            if (job.DevMode != null) ApplyDevMode(ps, page, job.DevMode);
            ps.Copies = (short)Math.Max(1, job.Copies);
            var paper = MatchPaper(ps, job.Sheet, job.Layout.Bleed);
            page.PaperSize = paper;
            page.Landscape = false;          // always fed portrait; landscape pages are turned below, as on the Mac
            page.Margins = new Margins(0, 0, 0, 0);
            page.Color = true;

            var layout = job.Layout;
            doc.PrintPage += (_, e) =>
            {
                var g = e.Graphics!;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PageUnit = GraphicsUnit.Display;   // 1/100 inch
                // The graphics origin is the corner of the printable area; move it to the corner of the sheet.
                g.TranslateTransform(-e.PageSettings.HardMarginX, -e.PageSettings.HardMarginY);
                g.ScaleTransform(100f / 72f, 100f / 72f);   // now in points, top-left origin, portrait sheet

                if (layout.Landscape)
                {
                    // The landscape page turned a quarter so its right edge goes into the printer first.
                    using var m = new Matrix(0, -1, 1, 0, 0, (float)layout.CanvasH);
                    g.MultiplyTransform(m);
                }
                var r = layout.Rect;
                float top = (float)(layout.PageH - r.MaxY);
                using (var attrs = new ImageAttributes())
                {
                    attrs.SetWrapMode(WrapMode.TileFlipXY);   // no gray fringe at the image edges
                    g.DrawImage(bmp, new[] {
                        new PointF((float)r.X, top), new PointF((float)r.MaxX, top), new PointF((float)r.X, top + (float)r.H) },
                        new RectangleF(0, 0, w, h), GraphicsUnit.Pixel, attrs);
                }
                if (layout.CropMarks && !layout.Bleed)
                {
                    using var pen = new Pen(Color.Black, 0.5f);
                    foreach (var (x1, y1, x2, y2) in CropMarks.Segments(layout.Trim, layout.MarkScale))
                        g.DrawLine(pen, (float)x1, (float)(layout.PageH - y1), (float)x2, (float)(layout.PageH - y2));
                }
                e.HasMorePages = false;
            };
            // Hand off on the window's thread: drivers (and Print to PDF's save box) may show their own windows.
            Exception? failed = null;
            System.Windows.Application.Current.Dispatcher.Invoke(() => { try { doc.Print(); } catch (Exception ex) { failed = ex; } });
            if (failed != null) throw new PipelineException(failed.Message);
            return $"Sent to {job.Printer}: {paper.PaperName}, {job.Copies} cop{(job.Copies == 1 ? "y" : "ies")}, driver settings for {job.Paper.Name}.";
        }
    }
}
