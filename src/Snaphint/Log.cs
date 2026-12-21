using System;
using System.IO;

namespace Snaphint
{
    /// <summary>A tiny diagnostic log in %APPDATA%\Snaphint\log.txt (kept under ~64 KB). Never throws.</summary>
    internal static class Log
    {
        private static readonly string PathName = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Snaphint", "log.txt");

        public static void Write(string message)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathName)!);
                var info = new FileInfo(PathName);
                if (info.Exists && info.Length > 64 * 1024) info.Delete();
                File.AppendAllText(PathName, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
            catch
            {
                // Logging must never break the app.
            }
        }
    }
}
