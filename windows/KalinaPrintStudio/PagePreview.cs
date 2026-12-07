using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KalinaPrintStudio
{
    /// <summary>
    /// The page preview (PagePreview + FeedArrow + CornerHandle from ContentView.swift), drawn directly.
    /// Page coordinates have their origin bottom-left, as in the Mac app.
    /// </summary>
    public sealed class PagePreview : FrameworkElement
    {
        const double Pad = 28;
        const double HandleSize = 12;

        AppState S => AppState.Shared;

        public PagePreview()
        {
            S.LayoutUpdated += InvalidateVisual;
            S.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is null or nameof(AppState.ShownImage) or nameof(AppState.GamutMask) or nameof(AppState.Layout))
                    InvalidateVisual();
            };
            AppState.Shared.ThemeChanged += InvalidateVisual;
            ClipToBounds = true;
        }

        // Geometry of the last render, for mouse hit tests.
        double scale, ox, oy;
        LayoutResult? lastLayout;

        Point ToScreen(LayoutResult l, double x, double y) => new Point(ox + x * scale, oy + (l.PageH - y) * scale);

        protected override void OnRender(DrawingContext dc)
        {
            var size = RenderSize;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(size));
            var l = S.Layout;
            var img = S.ShownImage;
            lastLayout = null;
            if (l == null || img == null) return;

            scale = Math.Min((size.Width - Pad * 2) / l.PageW, (size.Height - Pad * 2) / l.PageH);
            if (scale <= 0) return;
            double pw = l.PageW * scale, ph = l.PageH * scale;
            ox = Math.Round((size.Width - pw) / 2);
            oy = Math.Round((size.Height - ph) / 2);
            lastLayout = l;
            var page = new Rect(ox, oy, pw, ph);

            // Soft shadow under the sheet.
            for (int i = 6; i >= 1; i--)
            {
                var a = (byte)(10 - i);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(a, 0, 0, 0)), null,
                    new Rect(page.X - i, page.Y - i + 2, page.Width + 2 * i, page.Height + 2 * i), i, i);
            }
            dc.DrawRectangle(Brushes.White, null, page);
            dc.PushClip(new RectangleGeometry(page));

            var r = l.Rect;
            var tl = ToScreen(l, r.MinX, r.MaxY);
            var imgRect = new Rect(tl.X, tl.Y, r.W * scale, r.H * scale);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            dc.DrawImage(img, imgRect);
            if (S.ShowGamut && S.GamutMask is BitmapSource mask) dc.DrawImage(mask, imgRect);

            if (!l.Bleed)
            {
                double m = l.Margin * scale;
                var pen = new Pen(new SolidColorBrush(Color.FromArgb(153, 128, 128, 128)), 1) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };
                dc.DrawRectangle(null, pen, new Rect(page.X + m + 0.5, page.Y + m + 0.5, pw - 2 * m - 1, ph - 2 * m - 1));
            }
            if (l.OtherCell is RectD oc)
            {
                var pen = new Pen(new SolidColorBrush(Color.FromArgb(128, 0, 122, 255)), 1) { DashStyle = new DashStyle(new double[] { 6, 4 }, 0) };
                var p = ToScreen(l, oc.MinX, oc.MaxY);
                dc.DrawRectangle(null, pen, new Rect(p.X + 0.5, p.Y + 0.5, oc.W * scale - 1, oc.H * scale - 1));
            }
            if (l.CropMarks)
            {
                var pen = new Pen(Brushes.Black, 0.8);
                foreach (var (x1, y1, x2, y2) in CropMarks.Segments(l.Trim, l.MarkScale))
                    dc.DrawLine(pen, ToScreen(l, x1, y1), ToScreen(l, x2, y2));
            }
            if (S.IsCustom && !l.Bleed)
            {
                var stroke = new Pen(new SolidColorBrush(Color.FromRgb(191, 69, 51)), 2);
                foreach (var c in Corners(l))
                    dc.DrawRectangle(Brushes.White, stroke, new Rect(c.X - HandleSize / 2 + 1, c.Y - HandleSize / 2 + 1, HandleSize - 2, HandleSize - 2));
            }
            dc.Pop();

            DrawFeedArrow(dc, page, l.Landscape);
        }

        Point[] Corners(LayoutResult l)
        {
            var r = l.Rect;
            return new[]
            {
                ToScreen(l, r.MinX, r.MaxY), ToScreen(l, r.MaxX, r.MaxY),
                ToScreen(l, r.MinX, r.MinY), ToScreen(l, r.MaxX, r.MinY),
            };
        }

        /// <summary>Marks the edge of the sheet that goes into the top feeder first.</summary>
        void DrawFeedArrow(DrawingContext dc, Rect page, bool landscape)
        {
            var accent = (Brush)Application.Current.Resources["Accent"];
            var ft = new FormattedText("↑ TOP: INTO PRINTER FIRST ↑", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                11, accent, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            const double gap = 14;
            if (!landscape)
            {
                dc.DrawText(ft, new Point(page.X + (page.Width - ft.Width) / 2, page.Y - gap - ft.Height / 2));
            }
            else
            {
                var cx = page.Right + gap;
                var cy = page.Y + page.Height / 2;
                dc.PushTransform(new RotateTransform(90, cx, cy));
                dc.DrawText(ft, new Point(cx - ft.Width / 2, cy - ft.Height / 2));
                dc.Pop();
            }
        }

        // ---- Drag a corner to resize (Custom layout) ----
        int dragCorner = -1;
        Point dragStart;
        double startScale;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var pos = e.GetPosition(this);
            if (dragCorner >= 0 && e.LeftButton == MouseButtonState.Pressed && lastLayout is LayoutResult l)
            {
                bool isRight = dragCorner == 1 || dragCorner == 3;
                bool isBottom = dragCorner >= 2;
                double cur = Math.Max(S.CustomScale, 0.0001);
                double baseW = l.Rect.W / cur, baseH = l.Rect.H / cur;
                double w0 = baseW * startScale, h0 = baseH * startScale;
                double dx = (pos.X - dragStart.X) / scale * (isRight ? 1 : -1);
                double dy = (pos.Y - dragStart.Y) / scale * (isBottom ? 1 : -1);
                double fw = (w0 + dx * (S.HAlign == HAlign.Center ? 2 : 1)) / w0;
                double fh = (h0 + dy * (S.VAlign == VAlign.Middle ? 2 : 1)) / h0;
                double next = startScale * (fw + fh) / 2;
                double maxScale = Math.Min(l.PageW / baseW, l.PageH / baseH);
                S.CustomScale = Math.Min(Math.Max(next, 0.02), Math.Max(maxScale, 0.02));
                return;
            }
            Cursor = HitCorner(pos) >= 0 ? Cursors.SizeAll : null;
        }

        int HitCorner(Point p)
        {
            if (lastLayout is not LayoutResult l || !S.IsCustom || l.Bleed) return -1;
            var cs = Corners(l);
            for (int i = 0; i < cs.Length; i++)
                if (Math.Abs(p.X - cs[i].X) <= HandleSize / 2 + 6 && Math.Abs(p.Y - cs[i].Y) <= HandleSize / 2 + 6) return i;
            return -1;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            var pos = e.GetPosition(this);
            int c = HitCorner(pos);
            if (c < 0) return;
            dragCorner = c; dragStart = pos; startScale = S.CustomScale;
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (dragCorner >= 0) { dragCorner = -1; ReleaseMouseCapture(); }
        }
    }
}
