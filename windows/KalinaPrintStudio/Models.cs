using System;
using System.Collections.Generic;
using System.Linq;

namespace KalinaPrintStudio
{
    /// <summary>A rectangle in page points, origin bottom-left (as in the Mac app).</summary>
    public struct RectD
    {
        public double X, Y, W, H;
        public RectD(double x, double y, double w, double h) { X = x; Y = y; W = w; H = h; }
        public double MinX => X; public double MinY => Y;
        public double MaxX => X + W; public double MaxY => Y + H;
        public RectD Inset(double d) => new RectD(X + d, Y + d, W - 2 * d, H - 2 * d);
    }

    public static class P900
    {
        /// <summary>Pixels per inch the image is resampled to before color conversion.</summary>
        public const double TargetPPI = 360;
    }

    public sealed class SheetSize
    {
        public string Id = "", Label = "";
        public double PaperW, PaperH;      // points, portrait
        public double Margin;              // driver margin on every side, points
        public double MarkScale = 1;       // crop mark size relative to the standard marks

        /// <summary>
        /// On the Mac, "Borderless, Retain Size" pages are 14 pt larger than the paper. On Windows the Epson driver
        /// expands a borderless page itself, so the page we draw is exactly the paper.
        /// </summary>
        public const double BleedExtra = 0;
        public double BleedW => PaperW + 2 * BleedExtra;
        public double BleedH => PaperH + 2 * BleedExtra;

        public static readonly SheetSize[] All =
        {
            new SheetSize { Id = "4x6", Label = "4 × 6", PaperW = 288, PaperH = 432, Margin = 8.4, MarkScale = 0.5 },
            new SheetSize { Id = "letter", Label = "8.5 × 11", PaperW = 612, PaperH = 792, Margin = 8.4, MarkScale = 0.75 },
            new SheetSize { Id = "13x19", Label = "13 × 19", PaperW = 932.6, PaperH = 1369.2, Margin = 8.4 },
            new SheetSize { Id = "17x22", Label = "17 × 22", PaperW = 1224, PaperH = 1584, Margin = 8.4 },
        };

        public static SheetSize Find(string id) => All.FirstOrDefault(s => s.Id == id) ?? All[1];
    }

    public enum LayoutMode { Fit, Bleed, Custom, Half }
    public enum PaperOrientation { Auto, Portrait, Landscape }
    public enum Intent { Relative, Perceptual, Saturation, Absolute }
    public enum HAlign { Left, Center, Right }
    public enum VAlign { Top, Middle, Bottom }
    public enum HalfPosition { Top, Bottom, Left, Right }
    public enum PrintQuality { High, Max }

    public static class Labels
    {
        public static string Of(LayoutMode m) => m switch
        {
            LayoutMode.Fit => "Fit", LayoutMode.Bleed => "Full bleed", LayoutMode.Custom => "Custom", _ => "Half sheet"
        };
        public static string Of(PaperOrientation o) => o.ToString();
        public static string Of(Intent i) => i switch
        {
            Intent.Relative => "Relative Colorimetric", Intent.Perceptual => "Perceptual",
            Intent.Saturation => "Saturation", _ => "Absolute Colorimetric"
        };
        public static int CmsCode(Intent i) => i switch
        {
            Intent.Perceptual => 0, Intent.Relative => 1, Intent.Saturation => 2, _ => 3
        };
        public static double Factor(HAlign h) => h switch { HAlign.Left => 0, HAlign.Center => 0.5, _ => 1 };
        /// <summary>Page coordinates have the origin at the bottom, so top is 1.</summary>
        public static double Factor(VAlign v) => v switch { VAlign.Top => 1, VAlign.Middle => 0.5, _ => 0 };
        public static string Of(PrintQuality q) => q == PrintQuality.Max ? "Max Quality" : "High Quality";
        public static string Note(PrintQuality q) => q == PrintQuality.Max
            ? "Use the paper's saved driver settings · best for final prints"
            : "Same driver settings, draft resolution from the app";
    }

    public static class CropMarks
    {
        public const double BaseOffset = 4.5;   // gap between the image corner and the mark, points
        public const double BaseLength = 18;    // length of each mark, points

        public static double Extent(double scale) => (BaseOffset + BaseLength) * scale;

        /// <summary>Eight short line segments, two at every corner of the image, outside the image.</summary>
        public static List<(double x1, double y1, double x2, double y2)> Segments(RectD r, double scale = 1)
        {
            double o = BaseOffset * scale, l = BaseLength * scale;
            var segs = new List<(double, double, double, double)>();
            foreach (var (cx, dx) in new[] { (r.MinX, -1.0), (r.MaxX, 1.0) })
                foreach (var (cy, dy) in new[] { (r.MinY, -1.0), (r.MaxY, 1.0) })
                {
                    segs.Add((cx + dx * o, cy, cx + dx * (o + l), cy));
                    segs.Add((cx, cy + dy * o, cx, cy + dy * (o + l)));
                }
            return segs;
        }
    }

    public sealed class LayoutResult
    {
        public double CanvasW, CanvasH;     // physical page sent to the printer (portrait), points
        public double PageW, PageH;         // the page as you hold it (swapped when landscape)
        public bool Landscape, Bleed;
        public double Margin;
        public RectD Rect;                  // where the image goes, page coordinates, origin bottom-left
        public RectD Trim;                  // image plus its white border; crop marks sit here
        public RectD? OtherCell;            // the free half in half-sheet mode
        public bool CropMarks;
        public double MarkScale;
    }

    public static class LayoutEngine
    {
        public const double MaxBorderInches = 0.5;
        public const double HalfGap = 36;   // 0.5 in

        public static double HalfGapWithMarks(double markScale) => Math.Max(HalfGap, 2 * CropMarks.Extent(markScale) + 12);

        public static LayoutResult Compute(SheetSize sheet, LayoutMode mode, PaperOrientation orientation,
            double pixW, double pixH, double dpi, double borderInches, double customScale,
            HAlign hAlign, VAlign vAlign, HalfPosition half, bool cropMarks)
        {
            double pw = Math.Max(pixW, 1), ph = Math.Max(pixH, 1);
            double aspect = pw / ph;
            double useDPI = dpi > 1 ? dpi : 300;

            bool landscape = orientation switch
            {
                PaperOrientation.Auto => mode == LayoutMode.Half ? false : pw >= ph,
                PaperOrientation.Portrait => false,
                _ => true
            };

            bool bleed = mode == LayoutMode.Bleed;
            bool marks = cropMarks && !bleed;
            double markInset = marks ? CropMarks.Extent(sheet.MarkScale) : 0;

            double canvasW = bleed ? sheet.BleedW : sheet.PaperW;
            double canvasH = bleed ? sheet.BleedH : sheet.PaperH;
            double pageW = landscape ? canvasH : canvasW;
            double pageH = landscape ? canvasW : canvasH;

            RectD rect;
            RectD? other = null;
            double b = bleed ? 0 : Math.Min(Math.Max(borderInches, 0), MaxBorderInches) * 72;

            switch (mode)
            {
                case LayoutMode.Fit:
                {
                    double m = sheet.Margin + markInset + b;
                    var avail = new RectD(m, m, Math.Max(pageW - 2 * m, 1), Math.Max(pageH - 2 * m, 1));
                    double w = avail.W, h = w / aspect;
                    if (h > avail.H) { h = avail.H; w = h * aspect; }
                    rect = Place(w, h, avail, hAlign, vAlign);
                    break;
                }
                case LayoutMode.Bleed:
                {
                    double w = pageW, h = w / aspect;
                    if (h < pageH) { h = pageH; w = h * aspect; }
                    rect = new RectD((pageW - w) / 2, (pageH - h) / 2, w, h);
                    break;
                }
                case LayoutMode.Custom:
                {
                    double w = pw / useDPI * 72 * Math.Max(customScale, 0.01);
                    double h = ph / useDPI * 72 * Math.Max(customScale, 0.01);
                    double m = sheet.Margin + markInset;
                    var avail = new RectD(m, m, pageW - 2 * m, pageH - 2 * m);
                    var t = Place(w + 2 * b, h + 2 * b, avail, hAlign, vAlign);
                    rect = t.Inset(b);
                    break;
                }
                default:
                {
                    double gap = marks ? HalfGapWithMarks(sheet.MarkScale) : HalfGap;
                    double m = sheet.Margin + markInset;
                    var area = new RectD(m, m, Math.Max(pageW - 2 * m, 1), Math.Max(pageH - 2 * m, 1));
                    double cellH = Math.Max((area.H - gap) / 2, 1);
                    double cellW = Math.Max((area.W - gap) / 2, 1);
                    RectD cell;
                    var ha = HAlign.Center; var va = VAlign.Middle;
                    switch (half)
                    {
                        case HalfPosition.Top:
                            cell = new RectD(area.MinX, area.MaxY - cellH, area.W, cellH);
                            other = new RectD(area.MinX, area.MinY, area.W, cellH);
                            va = VAlign.Top; break;
                        case HalfPosition.Bottom:
                            cell = new RectD(area.MinX, area.MinY, area.W, cellH);
                            other = new RectD(area.MinX, area.MaxY - cellH, area.W, cellH);
                            va = VAlign.Bottom; break;
                        case HalfPosition.Left:
                            cell = new RectD(area.MinX, area.MinY, cellW, area.H);
                            other = new RectD(area.MaxX - cellW, area.MinY, cellW, area.H);
                            ha = HAlign.Left; break;
                        default:
                            cell = new RectD(area.MaxX - cellW, area.MinY, cellW, area.H);
                            other = new RectD(area.MinX, area.MinY, cellW, area.H);
                            ha = HAlign.Right; break;
                    }
                    var inner = cell.Inset(b);
                    double w = inner.W, h = w / aspect;
                    if (h > inner.H) { h = inner.H; w = h * aspect; }
                    rect = Place(w, h, inner, ha, va);
                    break;
                }
            }

            return new LayoutResult
            {
                CanvasW = canvasW, CanvasH = canvasH, PageW = pageW, PageH = pageH,
                Landscape = landscape, Bleed = bleed, Margin = sheet.Margin,
                Rect = rect, Trim = rect.Inset(-b), OtherCell = other,
                CropMarks = marks, MarkScale = sheet.MarkScale
            };
        }

        /// <summary>Puts a w x h box inside avail using the alignment. If it is bigger than the space, it is centered.</summary>
        static RectD Place(double w, double h, RectD avail, HAlign hAlign, VAlign vAlign)
        {
            double slackX = avail.W - w, slackY = avail.H - h;
            double x = slackX >= 0 ? avail.MinX + slackX * Labels.Factor(hAlign) : avail.MinX + slackX / 2;
            double y = slackY >= 0 ? avail.MinY + slackY * Labels.Factor(vAlign) : avail.MinY + slackY / 2;
            return new RectD(x, y, w, h);
        }
    }
}
