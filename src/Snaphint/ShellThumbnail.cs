using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Snaphint
{
    /// <summary>A preview picture of any file (here: videos) from Windows' own thumbnail handlers.</summary>
    internal static class ShellThumbnail
    {
        public static BitmapSource? Get(string path, int size)
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(System.IO.Path.GetFullPath(path), IntPtr.Zero, ref iid, out var factory) != 0 || factory == null)
                return null;
            try
            {
                if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_THUMBNAILONLY | SIIGBF_BIGGERSIZEOK, out var hbitmap) != 0)
                    return null;
                try
                {
                    var source = Imaging.CreateBitmapSourceFromHBitmap(hbitmap, IntPtr.Zero, Int32Rect.Empty,
                        BitmapSizeOptions.FromEmptyOptions());
                    // Video frames are opaque, but the bitmap's alpha channel may be empty: drop it.
                    var opaque = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
                    opaque.Freeze();
                    return opaque;
                }
                finally
                {
                    DeleteObject(hbitmap);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }
        }

        private const int SIIGBF_BIGGERSIZEOK = 0x1;
        private const int SIIGBF_THUMBNAILONLY = 0x8;

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx, cy; }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbitmap);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid,
            out IShellItemImageFactory factory);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);
    }
}
