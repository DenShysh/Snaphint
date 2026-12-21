using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media.Imaging;

namespace Snaphint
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

        /// <summary>Default: a Screenshots folder next to Snaphint.exe.</summary>
        public static string ExeFolder =>
            Path.Combine(Path.GetDirectoryName(Compat.ExePath) ?? AppDomain.CurrentDomain.BaseDirectory, "Screenshots");

        /// <summary>Fallback when the exe folder cannot be written (e.g. Program Files).</summary>
        public static string PicturesFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Snaphint");

        /// <summary>
        /// The folder to use: the one chosen by the user, else next to the exe if writable, else Pictures.
        /// <paramref name="usedFallback"/> tells whether the Pictures fallback was taken.
        /// </summary>
        public static string ResolveFolder(string? chosen, out bool usedFallback)
        {
            usedFallback = false;
            if (!string.IsNullOrWhiteSpace(chosen)) return chosen!;
            // The Store (MSIX) install folder is read-only: go straight to Pictures.
            if (!Packaged.IsPackaged && CanWrite(ExeFolder)) return ExeFolder;
            usedFallback = true;
            return PicturesFolder;
        }

        private static bool CanWrite(string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                var probe = Path.Combine(folder, $".snaphint-write-test-{Guid.NewGuid():N}");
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
            // Order by the capture time in the name (survives edits), then the _2/_3 clash suffix, then creation
            // time (several apps in the same minute: _Chrome, _Telegram).
            var files = patterns.SelectMany(p => dir.GetFiles(p))
                .Select(f => (Path: f.FullName, Key: SortKey(f), Created: f.CreationTimeUtc))
                .ToList();
            var ordered = OldestFirst
                ? files.OrderBy(f => f.Key.Time).ThenBy(f => f.Key.Suffix).ThenBy(f => f.Created)
                : files.OrderByDescending(f => f.Key.Time).ThenByDescending(f => f.Key.Suffix).ThenByDescending(f => f.Created);
            return ordered.Select(f => f.Path).ToList();
        }

        private static readonly string[] ShortFormats = { "dd-MM-yy_HH-mm-ss", "dd.MM.yy_HH-mm-ss" };

        /// <summary>
        /// Capture time from the file name: snaphint_dd-MM-yy_HH-mm (current), snaphint_dd-MM-yy_HH-mm-ss,
        /// snaphint_dd.MM.yy_HH-mm-ss or yyyy-MM-dd_HH-mm-ss (older builds); otherwise the file's creation time.
        /// </summary>
        private static (DateTime Time, int Suffix) SortKey(FileInfo file)
        {
            var name = Path.GetFileNameWithoutExtension(file.Name);
            // snaphint_… now; bugshot_… from before the app was renamed.
            foreach (var prefix in new[] { "snaphint_", "bugshot_" })
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { name = name.Substring(prefix.Length); break; }

            foreach (var (length, formats) in new[] { (19, new[] { "yyyy-MM-dd_HH-mm-ss" }), (17, ShortFormats), (14, new[] { "dd-MM-yy_HH-mm" }) })
            {
                if (name.Length < length) continue;
                if (!DateTime.TryParseExact(name.Substring(0, length), formats, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var time)) continue;
                // What follows: nothing, _2, _Chrome or _Chrome_2 (app name since 1.9.0, clash number last).
                var rest = name.Substring(length);
                int cut = rest.LastIndexOf('_');
                int suffix = cut >= 0 && int.TryParse(rest.Substring(cut + 1), out var n) ? n : 1;
                return (time, suffix);
            }
            return (file.CreationTime, 0);
        }

        /// <summary>
        /// Saves a new screenshot as snaphint_dd-MM-yy_HH-mm_App.png (_2, _3… within the same minute) and returns its path.
        /// The window it was taken of goes into the PNG metadata and the folder's index.
        /// </summary>
        public string SaveNew(BitmapSource image, WindowInfo? window = null)
        {
            Directory.CreateDirectory(Folder);
            var path = FreePath(window, ".png");
            if (window != null) Remember(path, window);
            SavePng(image, path, window);
            return path;
        }

        /// <summary>A free path for a new video: snaphint_dd-MM-yy_HH-mm_App.mp4 (_2, _3… within the same minute).</summary>
        public string NewVideoPath(WindowInfo? window = null)
        {
            Directory.CreateDirectory(Folder);
            var path = FreePath(window, ".mp4");
            if (window != null) Remember(path, window);
            return path;
        }

        private string FreePath(WindowInfo? window, string extension)
        {
            var stamp = "snaphint_" + DateTime.Now.ToString("dd-MM-yy_HH-mm", CultureInfo.InvariantCulture);
            if (window != null && window.App.Length > 0) stamp += "_" + window.App;
            var path = Path.Combine(Folder, stamp + extension);
            for (int i = 2; File.Exists(path); i++)
                path = Path.Combine(Folder, $"{stamp}_{i}{extension}");
            return path;
        }

        // ---------- Window index ----------
        // One line per file: name<TAB>app<TAB>window title<TAB>page URL. Covers videos too (MP4 has no PNG
        // metadata) and survives edits. Files from before 1.9.0 simply have no line.

        public const string IndexFileName = "snaphint-index.txt";
        private const string OldIndexFileName = "bugshot-index.txt"; // before the app was renamed

        /// <summary>The index file of a folder; an index left by BugShot is renamed to the new name first.</summary>
        private static string IndexPath(string folder)
        {
            var index = Path.Combine(folder, IndexFileName);
            try
            {
                var old = Path.Combine(folder, OldIndexFileName);
                if (!File.Exists(index) && File.Exists(old)) File.Move(old, index);
            }
            catch
            {
                // Unreadable folder: the index is a nice extra.
            }
            return index;
        }

        private static readonly object IndexLock = new();
        private static readonly Dictionary<string, (DateTime Stamp, Dictionary<string, WindowInfo> Map)> IndexCache =
            new(StringComparer.OrdinalIgnoreCase);

        private const string OthersSeparator = " | ";

        /// <summary>Records (or, for a finished video, updates) the windows of a file in its folder index.</summary>
        public static void Remember(string path, WindowInfo window)
        {
            try
            {
                var index = IndexPath(Path.GetDirectoryName(path)!);
                var line = string.Join("\t", Clean(Path.GetFileName(path)), Clean(window.App), Clean(window.Title),
                    Clean(window.Url), Clean(string.Join(OthersSeparator, window.Others))) + "\r\n";
                lock (IndexLock)
                {
                    if (File.Exists(index)) File.SetAttributes(index, FileAttributes.Normal);
                    File.AppendAllText(index, line, new UTF8Encoding(false));
                    File.SetAttributes(index, FileAttributes.Hidden);
                }
            }
            catch
            {
                // Search by window is a nice extra; never fail a capture over it.
            }
        }

        private static string Clean(string text) => text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        /// <summary>The window a file was taken of, from the index in its folder, or null.</summary>
        public static WindowInfo? InfoFor(string path)
        {
            var folder = Path.GetDirectoryName(path);
            if (folder == null) return null;
            return ReadIndex(folder).TryGetValue(Path.GetFileName(path), out var info) ? info : null;
        }

        /// <summary>File name → window, for the whole folder. Re-read only when the index file changes.</summary>
        public static Dictionary<string, WindowInfo> ReadIndex(string folder)
        {
            var index = IndexPath(folder);
            lock (IndexLock)
            {
                try
                {
                    if (!File.Exists(index)) return new Dictionary<string, WindowInfo>(StringComparer.OrdinalIgnoreCase);
                    var stamp = File.GetLastWriteTimeUtc(index);
                    if (IndexCache.TryGetValue(folder, out var cached) && cached.Stamp == stamp) return cached.Map;

                    var map = new Dictionary<string, WindowInfo>(StringComparer.OrdinalIgnoreCase);
                    foreach (var line in File.ReadAllLines(index, Encoding.UTF8))
                    {
                        var parts = line.Split('\t');
                        if (parts.Length < 3 || parts[0].Length == 0) continue;
                        // A later line for the same file wins.
                        var others = parts.Length > 4 && parts[4].Length > 0
                            ? parts[4].Split(new[] { OthersSeparator }, StringSplitOptions.RemoveEmptyEntries)
                            : null;
                        map[parts[0]] = new WindowInfo(parts[1], parts[2], parts.Length > 3 ? parts[3] : "", others);
                    }
                    IndexCache[folder] = (stamp, map);
                    return map;
                }
                catch
                {
                    return new Dictionary<string, WindowInfo>(StringComparer.OrdinalIgnoreCase);
                }
            }
        }

        /// <summary>
        /// Writes a PNG. When the window is known (passed, or found in the index for this path) it goes into
        /// the PNG as text chunks: Software (app name), Title (window title), URL (page address), Windows
        /// (the other windows, one per line). UTF-8 iTXt, so Cyrillic titles survive.
        /// </summary>
        public static void SavePng(BitmapSource image, string path, WindowInfo? window = null)
        {
            window ??= InfoFor(path);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            byte[] png;
            using (var memory = new MemoryStream())
            {
                encoder.Save(memory);
                png = memory.ToArray();
            }
            if (window != null)
            {
                try
                {
                    png = PngText.Insert(png, new[]
                    {
                        ("Software", window.App.Length > 0 ? "Snaphint; " + window.App : "Snaphint"),
                        ("Title", window.Title),
                        ("URL", window.Url),
                        ("Windows", string.Join("\n", window.Others)),
                    });
                }
                catch
                {
                    // Metadata trouble must not lose the screenshot: save it plain.
                }
            }
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, png);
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

        /// <summary>Deletes the file for good, bypassing the Recycle Bin (the owner's choice).</summary>
        public static void DeletePermanently(string path)
        {
            File.Delete(path);
            Forget(path);
        }

        /// <summary>Drops a deleted file from the window index, so a new file with the same name doesn't inherit it.</summary>
        private static void Forget(string path)
        {
            try
            {
                var folder = Path.GetDirectoryName(path);
                if (folder == null) return;
                var index = IndexPath(folder);
                var prefix = Path.GetFileName(path) + "\t";
                lock (IndexLock)
                {
                    if (!File.Exists(index)) return;
                    var lines = File.ReadAllLines(index, Encoding.UTF8);
                    var kept = lines.Where(l => !l.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (kept.Length == lines.Length) return;
                    File.SetAttributes(index, FileAttributes.Normal);
                    File.WriteAllLines(index, kept, new UTF8Encoding(false));
                    File.SetAttributes(index, FileAttributes.Hidden);
                }
            }
            catch
            {
                // A stale line only means a little extra search text.
            }
        }
    }
}
