using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Snaphint
{
    /// <summary>A mark drawn over the screenshot. All coordinates are image pixels.</summary>
    public abstract record Annotation;

    public sealed record ArrowAnnotation(Point From, Point To, Color Color, double Thickness) : Annotation;

    public sealed record RectAnnotation(Rect Bounds, Color Color, double Thickness) : Annotation;

    public sealed record EllipseAnnotation(Rect Bounds, Color Color, double Thickness) : Annotation;

    public sealed record LineAnnotation(Point From, Point To, Color Color, double Thickness) : Annotation;

    public sealed record BlurAnnotation(Int32Rect Area) : Annotation;

    /// <summary>Blur painted with a round brush: every point of the stroke, and the brush diameter.</summary>
    public sealed record BlurBrushAnnotation(IReadOnlyList<Point> Points, double Diameter) : Annotation
    {
        private Geometry? _shape;

        /// <summary>The painted area: the stroke widened to the brush diameter, with round ends and joins.</summary>
        public Geometry Shape => _shape ??= Widen(Points, Diameter);

        internal static Geometry Widen(IReadOnlyList<Point> points, double diameter)
        {
            double r = diameter / 2;
            Geometry shape;
            if (points.Count == 1)
            {
                shape = new EllipseGeometry(points[0], r, r);
            }
            else
            {
                var line = new StreamGeometry();
                using (var g = line.Open())
                {
                    g.BeginFigure(points[0], false, false);
                    for (int i = 1; i < points.Count; i++) g.LineTo(points[i], true, true);
                }
                var pen = new Pen(Brushes.Black, diameter)
                {
                    StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round,
                };
                shape = line.GetWidenedPathGeometry(pen);
            }
            shape.Freeze();
            return shape;
        }
    }

    /// <summary>A see-through highlighter rectangle.</summary>
    public sealed record MarkerAnnotation(Rect Bounds, Color Color) : Annotation;

    /// <summary>A see-through highlighter stroke painted with a round brush.</summary>
    public sealed record MarkerBrushAnnotation(IReadOnlyList<Point> Points, double Diameter, Color Color) : Annotation
    {
        private Geometry? _shape;

        public Geometry Shape => _shape ??= BlurBrushAnnotation.Widen(Points, Diameter);
    }

    /// <summary>
    /// A numbered step: a filled circle. The number is not stored, it is the step's place among the steps
    /// in the list, so removing one renumbers the rest without gaps.
    /// </summary>
    public sealed record StepAnnotation(Point Center, Color Color) : Annotation;

    /// <summary>A speech bubble: <paramref name="Position"/> is the bubble's top-left, the tail points at <paramref name="Tip"/>.</summary>
    public sealed record TextAnnotation(Point Tip, Point Position, string Text, double FontSize = AnnotationRenderer.BubbleFontSize, Color? Border = null) : Annotation;

    /// <summary>
    /// Draws annotations in image-pixel coordinates, for the editor and for the final image.
    /// </summary>
    public sealed class AnnotationRenderer
    {
        private readonly BitmapSource _source;
        private readonly int _width;
        private readonly int _height;
        private byte[]? _pixels; // the screenshot as BGRA32, read once on first blur
        private readonly Dictionary<Int32Rect, BitmapSource> _blurCache = new();

        public AnnotationRenderer(BitmapSource source)
        {
            _source = source;
            _width = source.PixelWidth;
            _height = source.PixelHeight;
        }

        public int Width => _width;
        public int Height => _height;

        /// <summary>Blur areas first, then the marker, arrows and rectangles, text bubbles, and step numbers on top.</summary>
        /// <param name="hideTextOf">A bubble being edited: its outline is drawn, its text comes from the text box.</param>
        public void DrawAnnotations(DrawingContext dc, IReadOnlyList<Annotation> items, Annotation? hideTextOf = null)
        {
            foreach (var item in items)
            {
                if (item is BlurAnnotation blur) DrawBlur(dc, blur);
                else if (item is BlurBrushAnnotation brush) DrawBlurBrush(dc, brush);
            }

            foreach (var item in items)
            {
                if (item is MarkerAnnotation marker) dc.DrawRectangle(MarkerBrush(marker.Color), null, marker.Bounds);
                else if (item is MarkerBrushAnnotation stroke) dc.DrawGeometry(MarkerBrush(stroke.Color), null, stroke.Shape);
            }

            foreach (var item in items)
            {
                switch (item)
                {
                    case ArrowAnnotation arrow: DrawArrow(dc, arrow); break;
                    case RectAnnotation rect: DrawRect(dc, rect); break;
                    case EllipseAnnotation ellipse: DrawEllipse(dc, ellipse); break;
                    case LineAnnotation line: DrawLine(dc, line); break;
                }
            }

            foreach (var item in items)
                if (item is TextAnnotation bubble) DrawBubble(dc, bubble, drawText: !ReferenceEquals(item, hideTextOf));

            int number = 0;
            foreach (var item in items)
                if (item is StepAnnotation step) DrawStep(dc, step, ++number);
        }

        // ---------- Marker ----------

        private const byte MarkerAlpha = 0x66; // 40%: the text underneath stays readable

        private static Brush MarkerBrush(Color c) => Frozen(new SolidColorBrush(Color.FromArgb(MarkerAlpha, c.R, c.G, c.B)));

        // ---------- Numbered steps ----------

        public const double StepRadius = 15;
        private const double StepBorder = 2;
        private static readonly Typeface StepTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

        private static void DrawStep(DrawingContext dc, StepAnnotation s, int number)
        {
            var c = s.Center;
            dc.DrawEllipse(Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0))), null, new Point(c.X, c.Y + 2), StepRadius, StepRadius);

            // White edge, so the circle stands out on a background of its own colour.
            dc.DrawEllipse(Brushes.White, null, c, StepRadius, StepRadius);
            dc.DrawEllipse(Frozen(new SolidColorBrush(s.Color)), null, c, StepRadius - StepBorder, StepRadius - StepBorder);

            // Dark digits on light colours (yellow), white on the rest.
            double light = (0.299 * s.Color.R + 0.587 * s.Color.G + 0.114 * s.Color.B) / 255;
            Brush ink = light > 0.65 ? Frozen(new SolidColorBrush(BubbleTextColor)) : Brushes.White;
            double size = number < 10 ? 17 : number < 100 ? 14 : 11;
            var text = new FormattedText(number.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, StepTypeface, size, ink, 1.0);

            // Centred by the digits' own outline, not by the line box.
            var glyphs = text.BuildGeometry(new Point(0, 0));
            var box = glyphs.Bounds;
            dc.PushTransform(new TranslateTransform(c.X - box.X - box.Width / 2, c.Y - box.Y - box.Height / 2));
            dc.DrawGeometry(ink, null, glyphs);
            dc.Pop();
        }

        /// <summary>The delete badge at the upper right of a step (editor only, never in the image).</summary>
        public static Point StepBadgeCenter(StepAnnotation s) => new(s.Center.X + StepRadius * 0.8, s.Center.Y - StepRadius * 0.8);

        public const double StepBadgeRadius = 7;

        // ---------- Text bubbles ----------

        public const double BubbleFontSize = 16;
        private const double BubbleMaxTextWidthAt16 = 320;

        /// <summary>Text wraps at this width; bigger text gets a proportionally wider bubble.</summary>
        public static double BubbleMaxTextWidth(double fontSize) => BubbleMaxTextWidthAt16 * fontSize / BubbleFontSize;
        public const double BubblePadX = 12;
        public const double BubblePadY = 8;
        private const double BubbleRadius = 10;
        private const double BubbleBorder = 2;
        private const double TailHalfWidth = 7;
        private const double MinBubbleWidth = 2 * BubbleRadius + 2 * TailHalfWidth + 8;

        public static readonly Typeface BubbleTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        public static readonly Color BubbleTextColor = Color.FromRgb(0x1F, 0x1F, 0x1F);
        private static readonly Color BubbleBorderColor = Color.FromRgb(0xE8, 0x3E, 0x3E);

        private static FormattedText LayoutText(string text, double fontSize)
        {
            // A trailing newline still needs its (empty) line measured.
            var measured = text.Length == 0 || text.EndsWith("\n") ? text + " " : text;
            return new FormattedText(measured, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, BubbleTypeface,
                fontSize, Frozen(new SolidColorBrush(BubbleTextColor)), 1.0)
            {
                MaxTextWidth = BubbleMaxTextWidth(fontSize),
                TextAlignment = TextAlignment.Left,
            };
        }

        /// <summary>The bubble body (without tail) in image pixels.</summary>
        public static Rect BubbleRect(TextAnnotation b)
        {
            var ft = LayoutText(b.Text, b.FontSize);
            double w = Math.Max(MinBubbleWidth, Math.Ceiling(ft.WidthIncludingTrailingWhitespace) + 2 * BubblePadX);
            double h = Math.Ceiling(ft.Height) + 2 * BubblePadY;
            return new Rect(b.Position, new Size(w, h));
        }

        /// <summary>Body + tail as one outline, so there is no seam where the tail joins.</summary>
        public static Geometry BubbleGeometry(TextAnnotation b)
        {
            var body = BubbleRect(b);
            Geometry shape = new RectangleGeometry(body, BubbleRadius, BubbleRadius);
            var tip = b.Tip;
            if (!body.Contains(tip))
            {
                // Base of the tail: on the body edge facing the tip, kept clear of the rounded corners.
                double inset = BubbleRadius + TailHalfWidth;
                double bx = Compat.Clamp(tip.X, body.Left + inset, body.Right - inset);
                double by = Compat.Clamp(tip.Y, body.Top + inset, body.Bottom - inset);
                Point a, c;
                const double into = 3; // start slightly inside the body; the union hides the join
                if (tip.Y < body.Top && (tip.X >= body.Left && tip.X <= body.Right || body.Top - tip.Y >= Math.Max(body.Left - tip.X, tip.X - body.Right)))
                { a = new Point(bx - TailHalfWidth, body.Top + into); c = new Point(bx + TailHalfWidth, body.Top + into); }
                else if (tip.Y > body.Bottom && (tip.X >= body.Left && tip.X <= body.Right || tip.Y - body.Bottom >= Math.Max(body.Left - tip.X, tip.X - body.Right)))
                { a = new Point(bx - TailHalfWidth, body.Bottom - into); c = new Point(bx + TailHalfWidth, body.Bottom - into); }
                else if (tip.X < body.Left)
                { a = new Point(body.Left + into, by - TailHalfWidth); c = new Point(body.Left + into, by + TailHalfWidth); }
                else
                { a = new Point(body.Right - into, by - TailHalfWidth); c = new Point(body.Right - into, by + TailHalfWidth); }

                var tail = new StreamGeometry();
                using (var g = tail.Open())
                {
                    g.BeginFigure(a, true, true);
                    g.LineTo(tip, true, false);
                    g.LineTo(c, true, false);
                }
                tail.Freeze();
                shape = new CombinedGeometry(GeometryCombineMode.Union, shape, tail);
            }
            shape.Freeze();
            return shape;
        }

        public static void DrawBubble(DrawingContext dc, TextAnnotation b, bool drawText = true)
        {
            var shape = BubbleGeometry(b);

            // Soft shadow, drawn the same way in the editor and in the saved image.
            dc.PushTransform(new TranslateTransform(0, 2));
            dc.DrawGeometry(Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0))), null, shape);
            dc.Pop();

            var pen = new Pen(Frozen(new SolidColorBrush(b.Border ?? BubbleBorderColor)), BubbleBorder) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            dc.DrawGeometry(Brushes.White, pen, shape);

            if (drawText && b.Text.Length > 0)
                dc.DrawText(LayoutText(b.Text, b.FontSize),new Point(b.Position.X + BubblePadX, b.Position.Y + BubblePadY));
        }

        /// <summary>The screenshot with every annotation, at its original pixel size.</summary>
        public BitmapSource Render(IReadOnlyList<Annotation> items)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(_source, new Rect(0, 0, _width, _height));
                DrawAnnotations(dc, items);
            }
            var bmp = new RenderTargetBitmap(_width, _height, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            bmp.Freeze();
            return bmp;
        }

        /// <summary>
        /// One filled shape: a shaft tapering from a sharp tail to wide near the head,
        /// and a big triangular head whose barbs sweep back past the shaft joint.
        /// </summary>
        public static void DrawArrow(DrawingContext dc, ArrowAnnotation a)
        {
            var u = a.To - a.From;
            double len = u.Length;
            if (len < 0.5) return;
            u /= len;
            var n = new Vector(-u.Y, u.X);

            double headLen = Math.Min(Compat.Clamp(len * 0.28, 14, 44), len * 0.7); // short arrows stay arrow-shaped
            double headHalfW = headLen * 0.55;
            double notch = headLen * 0.30;
            double shaftHalfW = Compat.Clamp(headLen * 0.18, 2.5, 7);
            const double tailHalfW = 0.5;

            var tip = a.To;
            var headBase = tip - u * headLen;
            var joint = headBase + u * notch;

            var shape = new StreamGeometry();
            using (var g = shape.Open())
            {
                g.BeginFigure(a.From + n * tailHalfW, true, true);
                g.LineTo(joint + n * shaftHalfW, true, false);
                g.LineTo(headBase + n * headHalfW, true, false);
                g.LineTo(tip, true, false);
                g.LineTo(headBase - n * headHalfW, true, false);
                g.LineTo(joint - n * shaftHalfW, true, false);
                g.LineTo(a.From - n * tailHalfW, true, false);
            }
            shape.Freeze();
            dc.DrawGeometry(Frozen(new SolidColorBrush(a.Color)), null, shape);
        }

        public static void DrawRect(DrawingContext dc, RectAnnotation r)
        {
            var pen = new Pen(Frozen(new SolidColorBrush(r.Color)), r.Thickness)
            {
                LineJoin = PenLineJoin.Miter,
            };
            pen.Freeze();
            dc.DrawRectangle(null, pen, r.Bounds);
        }

        public static void DrawEllipse(DrawingContext dc, EllipseAnnotation e)
        {
            var pen = new Pen(Frozen(new SolidColorBrush(e.Color)), e.Thickness);
            pen.Freeze();
            var r = e.Bounds;
            dc.DrawEllipse(null, pen, new Point(r.X + r.Width / 2, r.Y + r.Height / 2), r.Width / 2, r.Height / 2);
        }

        public static void DrawLine(DrawingContext dc, LineAnnotation l)
        {
            var pen = new Pen(Frozen(new SolidColorBrush(l.Color)), l.Thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            };
            pen.Freeze();
            dc.DrawLine(pen, l.From, l.To);
        }

        private void DrawBlur(DrawingContext dc, BlurAnnotation b)
        {
            var area = Clip(b.Area);
            if (area.Width <= 0 || area.Height <= 0) return;
            if (!_blurCache.TryGetValue(area, out var image))
            {
                image = Pixelate(area, Math.Max(12, Math.Max(area.Width, area.Height) / 25));
                if (_blurCache.Count > 64) _blurCache.Clear(); // previews while dragging
                _blurCache[area] = image;
            }
            dc.DrawImage(image, new Rect(area.X, area.Y, area.Width, area.Height));
        }

        // Brush strokes all show one pixelated copy of the whole screenshot through their outline.
        private const int BrushBlock = 10;
        private BitmapSource? _brushPixelated;

        private void DrawBlurBrush(DrawingContext dc, BlurBrushAnnotation b)
        {
            if (b.Points.Count == 0 || _width == 0 || _height == 0) return;
            _brushPixelated ??= Pixelate(new Int32Rect(0, 0, _width, _height), BrushBlock);
            dc.PushClip(b.Shape);
            dc.DrawImage(_brushPixelated, new Rect(0, 0, _width, _height));
            dc.Pop();
        }

        private Int32Rect Clip(Int32Rect r)
        {
            int x1 = Compat.Clamp(r.X, 0, _width), y1 = Compat.Clamp(r.Y, 0, _height);
            int x2 = Compat.Clamp(r.X + r.Width, 0, _width), y2 = Compat.Clamp(r.Y + r.Height, 0, _height);
            return new Int32Rect(x1, y1, x2 - x1, y2 - y1);
        }

        /// <summary>Averages the area in square blocks so text inside it cannot be read.</summary>
        private BitmapSource Pixelate(Int32Rect area, int block)
        {
            _pixels ??= ReadPixels();
            int stride = area.Width * 4;
            var outPixels = new byte[stride * area.Height];

            for (int by = 0; by < area.Height; by += block)
            {
                for (int bx = 0; bx < area.Width; bx += block)
                {
                    int bw = Math.Min(block, area.Width - bx), bh = Math.Min(block, area.Height - by);
                    long b = 0, g = 0, r = 0;
                    for (int y = 0; y < bh; y++)
                    {
                        int row = ((area.Y + by + y) * _width + area.X + bx) * 4;
                        for (int x = 0; x < bw; x++)
                        {
                            int i = row + x * 4;
                            b += _pixels[i]; g += _pixels[i + 1]; r += _pixels[i + 2];
                        }
                    }
                    int n = bw * bh;
                    byte ab = (byte)(b / n), ag = (byte)(g / n), ar = (byte)(r / n);
                    for (int y = 0; y < bh; y++)
                    {
                        int row = (by + y) * stride + bx * 4;
                        for (int x = 0; x < bw; x++)
                        {
                            int i = row + x * 4;
                            outPixels[i] = ab; outPixels[i + 1] = ag; outPixels[i + 2] = ar; outPixels[i + 3] = 255;
                        }
                    }
                }
            }

            var result = BitmapSource.Create(area.Width, area.Height, 96, 96, PixelFormats.Bgra32, null, outPixels, stride);
            result.Freeze();
            return result;
        }

        private byte[] ReadPixels()
        {
            BitmapSource src = _source.Format == PixelFormats.Bgra32 || _source.Format == PixelFormats.Bgr32
                ? _source
                : new FormatConvertedBitmap(_source, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[_width * _height * 4];
            src.CopyPixels(pixels, _width * 4, 0);
            return pixels;
        }

        private static T Frozen<T>(T f) where T : Freezable
        {
            f.Freeze();
            return f;
        }
    }

    /// <summary>Shows the annotations on top of the screenshot in the editor.</summary>
    public sealed class AnnotationLayer : FrameworkElement
    {
        private static readonly Pen s_cursorDark = FrozenPen(Color.FromArgb(0xB0, 0, 0, 0));
        private static readonly Pen s_cursorLight = FrozenPen(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF));

        private static readonly Brush s_badgeFill = new SolidColorBrush(Color.FromRgb(0x1F, 0x1F, 0x1F));
        private static readonly Pen s_badgeCross = FrozenPen(Colors.White, 1.5);

        private static Pen FrozenPen(Color c, double thickness = 1)
        {
            var pen = new Pen(new SolidColorBrush(c), thickness);
            pen.Freeze();
            return pen;
        }

        public AnnotationRenderer? Renderer { get; set; }
        public IReadOnlyList<Annotation> Items { get; set; } = Array.Empty<Annotation>();
        public Annotation? Preview { get; set; }
        /// <summary>The bubble being typed into (its text is shown by the text box instead).</summary>
        public Annotation? Editing { get; set; }
        /// <summary>Outline of the blur or marker brush under the mouse, in image pixels (null = none).</summary>
        public Point? BrushCursor { get; set; }
        public double BrushDiameter { get; set; }
        /// <summary>The step under the mouse: gets a small delete badge.</summary>
        public StepAnnotation? HoverStep { get; set; }

        public AnnotationLayer()
        {
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        }

        protected override void OnRender(DrawingContext dc)
        {
            // Transparent fill so the whole surface receives mouse input.
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (Renderer == null) return;

            var all = Preview == null ? Items : new List<Annotation>(Items) { Preview };
            Renderer.DrawAnnotations(dc, all, Editing);

            if (HoverStep != null)
            {
                var b = AnnotationRenderer.StepBadgeCenter(HoverStep);
                const double r = AnnotationRenderer.StepBadgeRadius, x = 2.5;
                dc.DrawEllipse(s_badgeFill, s_badgeCross, b, r, r);
                dc.DrawLine(s_badgeCross, new Point(b.X - x, b.Y - x), new Point(b.X + x, b.Y + x));
                dc.DrawLine(s_badgeCross, new Point(b.X - x, b.Y + x), new Point(b.X + x, b.Y - x));
            }

            if (BrushCursor is { } c)
            {
                // Dark and light ring together, so the brush shows on any background.
                double r = BrushDiameter / 2;
                dc.DrawEllipse(null, s_cursorDark, c, r, r);
                dc.DrawEllipse(null, s_cursorLight, c, r - 1, r - 1);
            }
        }
    }
}
