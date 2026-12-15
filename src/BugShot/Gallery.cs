using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;

namespace BugShot
{
    /// <summary>
    /// The folder where every screenshot is saved as PNG. Newest first.
    /// </summary>
    public sealed class Gallery
    {
        public string Folder { get; }

        /// <summary>Gallery order: newest first (default) or oldest first. Shared by the grid and the editor.</summary>
        public bool OldestFirst { get; set; }

        public Gallery(string folder)
        {
            Folder = folder;
        }

        /// <summary>Default: a Screenshots folder next to BugShot.exe.</summary>
        public static string ExeFolder =>
            Path.Combine(Path.GetDirectoryName(Compat.ExePath) ?? AppDomain.CurrentDomain.BaseDirectory, "Screenshots");

        /// <summary>Fallback when the exe folder cannot be written (e.g. Program Files).</summary>
        public static string PicturesFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "BugShot");

        /// <summary>
        /// The folder to use: the one chosen by the user, else next to the exe if writable, else Pictures.
        /// <paramref name="usedFallback"/> tells whether the Pictures fallback was taken.
        /// </summary>
        public static string ResolveFolder(string? chosen, out bool usedFallback)
        {
            usedFallback = false;
            if (!string.IsNullOrWhiteSpace(chosen)) return chosen!;
            if (CanWrite(ExeFolder)) return ExeFolder;
            usedFallback = true;
            return PicturesFolder;
        }

        private static bool CanWrite(string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                var probe = Path.Combine(folder, $".bugshot-write-test-{Guid.NewGuid():N}");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsVideo(string path) =>
            string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase);

        /// <summary>All screenshots (PNG) in the folder, newest first (or oldest first, see OldestFirst).</summary>
        public List<string> List() => List("*.png");

        /// <summary>Screenshots and videos together, for the gallery grid.</summary>
        public List<string> ListWithVideos() => List("*.png", "*.mp4");

        private List<string> List(params string[] patterns)
        {
            if (!Directory.Exists(Folder)) return new List<string>();
            var dir = new DirectoryInfo(Folder);
            // Order by the capture time in the name (survives edits), then the _2/_3 clash suffix.
            var files = patterns.SelectMany(p => dir.GetFiles(p))
                .Select(f => (Path: f.FullName, Key: SortKey(f)))
                .ToList();
            var ordered = OldestFirst
                ? files.OrderBy(f => f.Key.Time).ThenBy(f => f.Key.Suffix)
                : files.OrderByDescending(f => f.Key.Time).ThenByDescending(f => f.Key.Suffix);
            return ordered.Select(f => f.Path).ToList();
        }

        private static readonly string[] ShortFormats = { "dd-MM-yy_HH-mm-ss", "dd.MM.yy_HH-mm-ss" };

        /// <summary>
        /// Capture time from the file name: bugshot_dd-MM-yy_HH-mm (current), bugshot_dd-MM-yy_HH-mm-ss,
        /// bugshot_dd.MM.yy_HH-mm-ss or yyyy-MM-dd_HH-mm-ss (older builds); otherwise the file's creation time.
        /// </summary>
        private static (DateTime Time, int Suffix) SortKey(FileInfo file)
        {
            var name = Path.GetFileNameWithoutExtension(file.Name);
            if (name.StartsWith("bugshot_", StringComparison.OrdinalIgnoreCase)) name = name.Substring(8);

            foreach (var (length, formats) in new[] { (19, new[] { "yyyy-MM-dd_HH-mm-ss" }), (17, ShortFormats), (14, new[] { "dd-MM-yy_HH-mm" }) })
            {
                if (name.Length < length) continue;
                if (!DateTime.TryParseExact(name.Substring(0, length), formats, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var time)) continue;
                var rest = name.Substring(length);
                int suffix = rest.Length > 1 && rest[0] == '_' && int.TryParse(rest.Substring(1), out var n) ? n : 1;
                return (time, suffix);
            }
            return (file.CreationTime, 0);
        }

        /// <summary>
        /// Saves a new screenshot as bugshot_dd-MM-yy_HH-mm.png (_2, _3… within the same minute) and returns its path.
        /// </summary>
        public string SaveNew(BitmapSource image)
        {
            Directory.CreateDirectory(Folder);
            var stamp = "bugshot_" + DateTime.Now.ToString("dd-MM-yy_HH-mm", CultureInfo.InvariantCulture);
            var path = Path.Combine(Folder, $"{stamp}.png");
            for (int i = 2; File.Exists(path); i++)
                path = Path.Combine(Folder, $"{stamp}_{i}.png");
            SavePng(image, path);
            return path;
        }

        /// <summary>A free path for a new video: bugshot_dd-MM-yy_HH-mm.mp4 (_2, _3… within the same minute).</summary>
        public string NewVideoPath()
        {
            var stamp = "bugshot_" + DateTime.Now.ToString("dd-MM-yy_HH-mm", CultureInfo.InvariantCulture);
            var path = Path.Combine(Folder, $"{stamp}.mp4");
            for (int i = 2; File.Exists(path); i++)
                path = Path.Combine(Folder, $"{stamp}_{i}.mp4");
            return path;
        }

        public static void SavePng(BitmapSource image, string path)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            var temp = path + ".tmp";
            using (var file = File.Create(temp))
            {
                encoder.Save(file);
            }
            Compat.MoveOverwrite(temp, path);
        }

        /// <summary>Reads a PNG without keeping the file locked.</summary>
        public static BitmapSource Load(string path)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }

        /// <summary>Moves the file to the Recycle Bin, so a deleted screenshot can be restored.</summary>
        public static void MoveToRecycleBin(string path)
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
    }
}
