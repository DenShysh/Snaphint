using System;
using System.Diagnostics;
using System.IO;

namespace System.Runtime.CompilerServices
{
    /// <summary>Lets C# records and init-only setters compile on .NET Framework.</summary>
    internal static class IsExternalInit { }
}

namespace Snaphint
{
    /// <summary>Small stand-ins for APIs that .NET Framework 4.8 does not have.</summary>
    internal static class Compat
    {
        public static double Clamp(double value, double min, double max) => value < min ? min : value > max ? max : value;
        public static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;

        /// <summary>Full path of Snaphint.exe.</summary>
        public static string ExePath { get; } = Process.GetCurrentProcess().MainModule!.FileName;

        public static bool ContainsIgnoreCase(string text, string part) =>
            text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Moves a file over an existing one (File.Move has no overwrite flag here).</summary>
        public static void MoveOverwrite(string source, string destination)
        {
            if (File.Exists(destination)) File.Replace(source, destination, null);
            else File.Move(source, destination);
        }
    }
}