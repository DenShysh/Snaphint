using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace Snaphint
{
    /// <summary>A frozen picture of every monitor, plus where it sits on the desktop.</summary>
    public sealed record DesktopShot(BitmapSource Image, Int32Rect Bounds);

    public static class ScreenCapture
    {
        /// <summary>
        /// Captures the whole virtual desktop (all monitors) in physical pixels.
        /// The app is per-monitor DPI aware, so these are real device pixels.
        /// </summary>
        public static DesktopShot CaptureVirtualScreen()
        {
            var vs = Forms.SystemInformation.VirtualScreen;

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
                return new DesktopShot(source, new Int32Rect(vs.Left, vs.Top, vs.Width, vs.Height));
            }
            finally
            {
                DeleteObject(hBitmap);
            }
        }

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
