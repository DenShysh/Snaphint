using System;
using System.IO;

namespace Snaphint
{
    /// <summary>
    /// The app was called BugShot before 1.7.001. On start, brings over what BugShot left behind:
    /// settings, the autostart entry and, for installed copies, the screenshots folder.
    /// Every step is best effort: a failed step leaves the old data where it was.
    /// </summary>
    internal static class Migration
    {
        public const string OldName = "BugShot";
        public const string OldMutexName = "BugShot.SingleInstance";

        private static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        /// <summary>True if a BugShot from before the rename is running (it would hold the same hotkey).</summary>
        public static bool OldAppRunning()
        {
            try
            {
                if (!System.Threading.Mutex.TryOpenExisting(OldMutexName, out var mutex)) return false;
                mutex.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true; // exists, just not ours to open
            }
            catch
            {
                return false;
            }
        }

        /// <summary>%APPDATA%\BugShot\settings.json → %APPDATA%\Snaphint\settings.json, if there are no new settings yet.</summary>
        public static void MoveSettings()
        {
            try
            {
                var oldDir = Path.Combine(AppData, OldName);
                var oldFile = Path.Combine(oldDir, "settings.json");
                var newFile = Path.Combine(AppData, "Snaphint", "settings.json");
                if (!File.Exists(oldFile) || File.Exists(newFile)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(newFile)!);
                File.Copy(oldFile, newFile);
                File.Delete(oldFile);
                DeleteIfEmpty(oldDir);
            }
            catch
            {
                // The defaults are fine; the old file stays for another try.
            }
        }

        /// <summary>
        /// Moves screenshots from where BugShot kept them by default into <paramref name="folder"/>, the new
        /// default folder. Only for default folders (a folder the user chose is left alone): the one next to
        /// an installed BugShot.exe, when this exe is the installed Snaphint, and Pictures\BugShot.
        /// A file whose name is already taken stays where it is.
        /// </summary>
        public static void MoveScreenshots(string folder)
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var exeDir = Path.GetDirectoryName(Compat.ExePath) ?? "";
            if (SamePath(exeDir, Path.Combine(local, "Programs", "Snaphint")) && SamePath(folder, Gallery.ExeFolder))
            {
                var oldApp = Path.Combine(local, "Programs", OldName);
                MoveFiles(Path.Combine(oldApp, "Screenshots"), folder);
                DeleteIfEmpty(oldApp);
            }
            if (SamePath(folder, Gallery.PicturesFolder))
                MoveFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), OldName), folder);
        }

        private static void MoveFiles(string from, string to)
        {
            try
            {
                if (!Directory.Exists(from) || SamePath(from, to)) return;
                Directory.CreateDirectory(to);
                foreach (var file in Directory.GetFiles(from))
                {
                    var name = Path.GetFileName(file);
                    if (string.Equals(name, "bugshot-index.txt", StringComparison.OrdinalIgnoreCase))
                        name = Gallery.IndexFileName;
                    var target = Path.Combine(to, name);
                    if (File.Exists(target)) continue;
                    try { File.Move(file, target); } catch { /* in use: stays */ }
                }
                DeleteIfEmpty(from);
            }
            catch
            {
                // Old screenshots stay where they are.
            }
        }

        private static void DeleteIfEmpty(string dir)
        {
            try
            {
                if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir);
            }
            catch
            {
                // Not important.
            }
        }

        private static bool SamePath(string a, string b) =>
            string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }
}
