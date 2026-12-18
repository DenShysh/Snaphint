using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Snaphint
{
    /// <summary>
    /// Puts a screenshot on the clipboard reliably. Other programs (Windows clipboard history, cloud
    /// clipboard, remote desktop, clipboard managers) often hold the clipboard for a moment, and then
    /// Windows refuses access ("OpenClipboard failed") — sometimes even though the data did get there.
    /// So: retry for up to ~1.5 s without freezing the window, and check whether our image actually landed.
    /// </summary>
    internal static class ClipboardHelper
    {
        private const string PngFormat = "PNG";
        private const string StampFormat = "Snaphint.CopyId";
        private const int Attempts = 8;
        private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(150);

        /// <summary>Copies the image; calls exactly one of the callbacks on the UI thread when done.</summary>
        public static void SetImage(BitmapSource image, Action succeeded, Action failed)
        {
            if (image.CanFreeze && !image.IsFrozen) image.Freeze();
            var stamp = Guid.NewGuid().ToString("N");
            Set(BuildData(image, stamp), stamp, succeeded, failed);
        }

        /// <summary>Copies a file the way Explorer does (paste attaches it); same callbacks as SetImage.</summary>
        public static void SetFile(string path, Action succeeded, Action failed)
        {
            var stamp = Guid.NewGuid().ToString("N");
            var data = new Forms.DataObject();
            var files = new System.Collections.Specialized.StringCollection { path };
            data.SetFileDropList(files);
            data.SetData(StampFormat, false, stamp);
            Set(data, stamp, succeeded, failed);
        }

        /// <summary>Copies plain text (a page URL); same callbacks as SetImage.</summary>
        public static void SetText(string text, Action succeeded, Action failed)
        {
            var stamp = Guid.NewGuid().ToString("N");
            var data = new Forms.DataObject();
            data.SetText(text);
            data.SetData(StampFormat, false, stamp);
            Set(data, stamp, succeeded, failed);
        }

        private static void Set(Forms.DataObject data, string stamp, Action succeeded, Action failed)
        {
            int attempt = 0;

            void Try()
            {
                attempt++;
                if (TryOnce(data, stamp))
                {
                    succeeded();
                    return;
                }
                if (attempt >= Attempts)
                {
                    failed();
                    return;
                }
                var timer = new DispatcherTimer { Interval = Pause };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    Try();
                };
                timer.Start();
            }

            Try();
        }

        private static bool TryOnce(Forms.DataObject data, string stamp)
        {
            try
            {
                // copy: true keeps the image on the clipboard after Snaphint closes.
                Forms.Clipboard.SetDataObject(data, true, 2, 50);
                return true;
            }
            catch (ExternalException)
            {
                // Windows may report failure although the data did arrive: check for our own marker.
                return HasStamp(stamp);
            }
        }

        private static bool HasStamp(string stamp)
        {
            try
            {
                return Forms.Clipboard.GetData(StampFormat) is string s && s == stamp;
            }
            catch (ExternalException)
            {
                return false;
            }
        }

        /// <summary>A bitmap for older programs plus PNG for modern ones (Slack, Jira, Teams, browsers).</summary>
        private static Forms.DataObject BuildData(BitmapSource image, string stamp)
        {
            var png = new MemoryStream();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            encoder.Save(png);

            System.Drawing.Bitmap bitmap;
            using (var source = new System.Drawing.Bitmap(new MemoryStream(png.ToArray())))
                bitmap = new System.Drawing.Bitmap(source); // detached from the stream

            var data = new Forms.DataObject();
            data.SetData(Forms.DataFormats.Bitmap, true, bitmap);
            data.SetData(PngFormat, false, png);
            data.SetData(StampFormat, false, stamp);
            return data;
        }
    }
}
