using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace Snaphint
{
    /// <summary>A frozen picture of every monitor, plus where it sits on the desktop.</summary>
    /// <param name="Monitors">Each monitor in physical pixels, in the same desktop coordinates as Bounds.</param>
    public sealed record DesktopShot(BitmapSource Image, Int32Rect Bounds, IReadOnlyList<Int32Rect> Monitors);

    public static class ScreenCapture
    {
        /// <summary>
        /// Captures the whole virtual desktop (all monitors) in physical pixels.
        /// The app is per-monitor DPI aware, so these are real device pixels.
        /// </summary>
        public static DesktopShot CaptureVirtualScreen()
        {
            var monitors = Monitors();
            var vs = monitors.Aggregate(Rectangle.Union);

            using var bmp = new Bitmap(vs.Width, vs.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(vs.Left, vs.Top, 0, 0, bmp.Size, CopyPixelOperation.SourceCopy);
            }

            IntPtr hBitmap = bmp.GetHbitmap();
            try
            {
                var source = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return new DesktopShot(source, new Int32Rect(vs.Left, vs.Top, vs.Width, vs.Height),
                    monitors.Select(m => new Int32Rect(m.X, m.Y, m.Width, m.Height)).ToList());
            }
            finally
            {
                DeleteObject(hBitmap);
            }
        }

        /// <summary>The monitors as they are right now (Forms.Screen keeps a cached list).</summary>
        private static List<Rectangle> Monitors()
        {
            var list = new List<Rectangle>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr _, IntPtr _, ref RECT r, IntPtr _) =>
            {
                list.Add(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
                return true;
            }, IntPtr.Zero);
            if (list.Count == 0) list.Add(Forms.SystemInformation.VirtualScreen);
            return list;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, ref RECT rect, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
