using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace Snaphint
{
    /// <summary>
    /// Tray menu item "Мова / Language" with two flags on the right (Ukrainian, English) instead of a submenu.
    /// Clicking a flag picks that language; clicking the label switches to the other one.
    /// The active flag is in full colour with a blue outline, the other one faded.
    /// </summary>
    internal sealed class LanguageMenuItem : Forms.ToolStripMenuItem
    {
        private static readonly Color Accent = Color.FromArgb(0x0A, 0x84, 0xFF);

        private readonly Action<string> _pick;
        private int _hovered = -1; // 0 = Ukrainian flag, 1 = English flag
        private Point _lastMouse;

        public LanguageMenuItem(Image icon, Action<string> pick)
            : base("Мова / Language", icon)
        {
            _pick = pick;
            // The drop-down sizes its columns itself and ignores GetPreferredSize: reserve room for the flags
            // in the shortcut column with invisible em spaces.
            ShowShortcutKeys = true;
            int em = Math.Max(1, Forms.TextRenderer.MeasureText("\u2003\u2003", Font).Width
                                 - Forms.TextRenderer.MeasureText("\u2003", Font).Width);
            ShortcutKeyDisplayString = new string('\u2003', (int)Math.Ceiling((double)FlagsWidth / em));
        }

        private static Size FlagSize
        {
            get
            {
                int h = Math.Max(10, (int)Math.Round(Forms.SystemInformation.SmallIconSize.Height * 0.7));
                return new Size((int)Math.Round(h * 1.5), h);
            }
        }

        private static int Gap => Math.Max(6, FlagSize.Height / 2);

        private int FlagsWidth => FlagSize.Width * 2 + Gap * 2;

        /// <summary>Where each flag is drawn, in item coordinates: right-aligned, before the menu's right padding.</summary>
        private Rectangle FlagRect(int index)
        {
            var flag = FlagSize;
            // The visible width: the item can be wider than its drop-down.
            int width = Owner != null ? Math.Min(Width, Owner.Width - Bounds.X) : Width;
            int right = width - Gap - 4;
            int x = right - flag.Width * (2 - index) - (index == 0 ? Gap / 2 : 0);
            int y = (Height - flag.Height) / 2;
            return new Rectangle(x, y, flag.Width, flag.Height);
        }

        private int HitTest(Point p)
        {
            for (int i = 0; i < 2; i++)
            {
                var r = FlagRect(i);
                r.Inflate(3, 3);
                if (r.Contains(p)) return i;
            }
            return -1;
        }

        protected override void OnMouseMove(Forms.MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _lastMouse = e.Location;
            int hit = HitTest(e.Location);
            if (hit != _hovered)
            {
                _hovered = hit;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hovered = -1;
            Invalidate();
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            int hit = HitTest(_lastMouse);
            bool uk = hit switch
            {
                0 => true,
                1 => false,
                _ => !Loc.IsUkrainian, // the label: switch to the other language
            };
            _pick(uk ? "uk" : "en");
        }

        protected override void OnPaint(Forms.PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            for (int i = 0; i < 2; i++)
            {
                bool active = (i == 0) == Loc.IsUkrainian;
                DrawFlag(g, FlagRect(i), i == 0, active, _hovered == i);
            }
        }

        private static void DrawFlag(Graphics g, Rectangle r, bool ukrainian, bool active, bool hovered)
        {
            int radius = Math.Max(2, r.Height / 5);
            using var clip = Rounded(r, radius);
            var state = g.Save();
            g.SetClip(clip);
            if (ukrainian) DrawUkraine(g, r);
            else DrawUnionJack(g, r);
            if (!active)
            {
                // Faded: a white veil, lighter still on hover so it reads as clickable.
                using var veil = new SolidBrush(Color.FromArgb(hovered ? 70 : 140, Color.White));
                g.FillRectangle(veil, r);
            }
            g.Restore(state);

            if (active)
            {
                var outline = Rectangle.Inflate(r, 2, 2);
                using var ring = Rounded(outline, radius + 2);
                using var pen = new Pen(Accent, 1.6f);
                g.DrawPath(pen, ring);
            }
            else
            {
                using var pen = new Pen(Color.FromArgb(hovered ? 120 : 60, 0, 0, 0), 1f);
                g.DrawPath(pen, clip);
            }
        }

        private static void DrawUkraine(Graphics g, Rectangle r)
        {
            using var blue = new SolidBrush(Color.FromArgb(0x00, 0x57, 0xB7));
            using var yellow = new SolidBrush(Color.FromArgb(0xFF, 0xD7, 0x00));
            int half = r.Height / 2;
            g.FillRectangle(blue, r.X, r.Y, r.Width, half);
            g.FillRectangle(yellow, r.X, r.Y + half, r.Width, r.Height - half);
        }

        /// <summary>A simplified Union Jack that still reads at 16–24 px.</summary>
        private static void DrawUnionJack(Graphics g, Rectangle r)
        {
            using var blue = new SolidBrush(Color.FromArgb(0x01, 0x21, 0x69));
            g.FillRectangle(blue, r);
            float w = r.Width, h = r.Height, unit = h / 10f;
            var tl = new PointF(r.Left, r.Top);
            var tr = new PointF(r.Right, r.Top);
            var bl = new PointF(r.Left, r.Bottom);
            var br = new PointF(r.Right, r.Bottom);
            using (var white = new Pen(Color.White, unit * 2.4f))
            {
                g.DrawLine(white, tl, br);
                g.DrawLine(white, tr, bl);
            }
            using (var red = new Pen(Color.FromArgb(0xC8, 0x10, 0x2E), unit * 0.9f))
            {
                g.DrawLine(red, tl, br);
                g.DrawLine(red, tr, bl);
            }
            float cx = r.Left + w / 2, cy = r.Top + h / 2;
            using (var white = new SolidBrush(Color.White))
            {
                g.FillRectangle(white, cx - unit * 1.7f, r.Top, unit * 3.4f, h);
                g.FillRectangle(white, r.Left, cy - unit * 1.7f, w, unit * 3.4f);
            }
            using (var red = new SolidBrush(Color.FromArgb(0xC8, 0x10, 0x2E)))
            {
                g.FillRectangle(red, cx - unit, r.Top, unit * 2, h);
                g.FillRectangle(red, r.Left, cy - unit, w, unit * 2);
            }
        }

        private static GraphicsPath Rounded(Rectangle r, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
