using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Forms = System.Windows.Forms;

namespace Snaphint
{
    /// <summary>
    /// Small tray-menu icons drawn from Segoe Fluent Icons glyphs (Segoe MDL2 Assets on Windows 10), mid gray, about the size of the menu text (like other tray menus).
    /// A new bitmap per call: the menu is rebuilt (language, hotkey) and disposing it may dispose its images.
    /// </summary>
    internal static class MenuIcons
    {
        private static readonly Color Ink = Color.FromArgb(0x55, 0x55, 0x55);
        private static string? _fontName;

        /// <summary>Small icon size for the current DPI (16 px at 100 %).</summary>
        public static Size Size => Forms.SystemInformation.SmallIconSize;

        private static string FontName => _fontName ??= Pick("Segoe Fluent Icons") ?? Pick("Segoe MDL2 Assets") ?? "Segoe UI Symbol";

        private static string? Pick(string name)
        {
            using var family = new InstalledFontCollection();
            foreach (var f in family.Families)
                if (f.Name == name) return name;
            return null;
        }

        /// <summary>The cross fills its whole box corner to corner, so at the common size it looks bigger and bolder than the rest.</summary>
        private const string Cross = "\uE8BB";

        public static Image Get(string glyph)
        {
            var size = Size;
            var bitmap = new Bitmap(size.Width, size.Height);
            using var g = Graphics.FromImage(bitmap);
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = new Font(FontName, size.Height * (glyph == Cross ? 0.54f : 0.72f), GraphicsUnit.Pixel);
            using var brush = new SolidBrush(Ink);
            using var format = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
            };
            g.DrawString(glyph, font, brush, new RectangleF(0, 0, size.Width, size.Height), format);
            return bitmap;
        }
    }
}
