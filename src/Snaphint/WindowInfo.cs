using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Snaphint
{
    /// <summary>
    /// The window a screenshot or video was taken of: a short app name (for the file name)
    /// and the full window title (for the gallery search).
    /// </summary>
    public sealed class WindowInfo
    {
        public WindowInfo(string app, string title, string url = "", IReadOnlyList<string>? others = null)
        {
            App = app;
            Title = title;
            Url = url;
            Others = others ?? Array.Empty<string>();
        }

        /// <summary>Short app name of the main window, e.g. Chrome, Telegram, Word. Goes into the file name.</summary>
        public string App { get; }

        /// <summary>Full title of the main window, e.g. "Login - My site - Google Chrome".</summary>
        public string Title { get; }

        /// <summary>The page address when the main window is a browser, or "" when unknown.</summary>
        public string Url { get; }

        /// <summary>The other windows seen in the frame, each as "App: title" (search only).</summary>
        public IReadOnlyList<string> Others { get; }

        /// <summary>The same main window with more windows added to <see cref="Others"/> (no duplicates).</summary>
        public WindowInfo WithOthers(IEnumerable<string> more)
        {
            var all = new List<string>(Others);
            var main = Describe(App, Title);
            foreach (var item in more)
                if (item.Length > 0 && item != main && !all.Contains(item)) all.Add(item);
            return new WindowInfo(App, Title, Url, all);
        }

        public static string Describe(string app, string title) =>
            title.Length == 0 ? app : app.Length == 0 ? title : app + ": " + title;

        /// <summary>"App: title" of a window, without the slow URL lookup; "" when unreadable.</summary>
        public static string Describe(IntPtr hwnd)
        {
            var info = From(hwnd, withUrl: false);
            return info == null ? "" : Describe(info.App, info.Title);
        }

        /// <summary>The foreground window, unless it is Snaphint itself, the taskbar or the desktop.</summary>
        public static IntPtr ForegroundCandidate()
        {
            try
            {
                var hwnd = GetAncestor(GetForegroundWindow(), GA_ROOT);
                return IsUseful(hwnd) ? hwnd : IntPtr.Zero;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// The visible windows inside a physical screen area, each with how much of the area it shows
        /// (sampled on a grid, so windows hidden behind others don't count). Largest first.
        /// </summary>
        public static List<(IntPtr Hwnd, int Share)> WindowsIn(int x, int y, int width, int height)
        {
            var result = new List<(IntPtr, int)>();
            if (width <= 0 || height <= 0) return result;
            try
            {
                // EnumWindows walks top-level windows in z-order, topmost first.
                // Every visible window hides what is behind it, including Snaphint's own windows (gallery,
                // editor) and the taskbar; only the useful ones are counted. Otherwise a capture of the
                // gallery would be credited to the browser hidden behind it.
                var windows = new List<(IntPtr Hwnd, RECT Rect, bool Useful)>();
                EnumWindows((hwnd, _) =>
                {
                    if (IsShown(hwnd) && TryGetBounds(hwnd, out var r)
                        && r.Right > x && r.Left < x + width && r.Bottom > y && r.Top < y + height)
                        windows.Add((hwnd, r, IsUseful(hwnd)));
                    return true;
                }, IntPtr.Zero);

                var shares = new Dictionary<IntPtr, int>();
                for (int gy = 0; gy < Grid; gy++)
                for (int gx = 0; gx < Grid; gx++)
                {
                    int px = x + (int)((gx + 0.5) * width / Grid), py = y + (int)((gy + 0.5) * height / Grid);
                    foreach (var (hwnd, r, useful) in windows)
                    {
                        if (px < r.Left || px >= r.Right || py < r.Top || py >= r.Bottom) continue;
                        if (useful) shares[hwnd] = shares.TryGetValue(hwnd, out var n) ? n + 1 : 1;
                        break;
                    }
                }
                foreach (var pair in shares) result.Add((pair.Key, pair.Value));
                result.Sort((a, b) => b.Item2.CompareTo(a.Item2));
            }
            catch
            {
                // No window info is fine: the file just keeps the plain name.
            }
            return result;
        }

        /// <summary>App name, title and (for a browser) page URL of a window, or null when it can't be read.</summary>
        public static WindowInfo? From(IntPtr hwnd, bool withUrl = true)
        {
            if (hwnd == IntPtr.Zero) return null;
            try
            {
                var title = GetTitle(hwnd);
                GetWindowThreadProcessId(hwnd, out uint pid);
                string process;
                using (var p = Process.GetProcessById((int)pid)) process = p.ProcessName;
                var app = ShortName(process, title);
                if (app.Length == 0 && title.Length == 0) return null;
                var url = withUrl && Browsers.Contains(process) ? BrowserUrl.Read(hwnd) : "";
                return new WindowInfo(app, title, url);
            }
            catch
            {
                return null;
            }
        }

        private const int Grid = 24;

        /// <summary>How many points <see cref="WindowsIn"/> samples: a Share out of this.</summary>
        public const int GridSamples = Grid * Grid;

        private static bool TryGetBounds(IntPtr hwnd, out RECT r)
        {
            // The visible frame, without the invisible resize borders GetWindowRect includes.
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf(typeof(RECT))) == 0) return true;
            return GetWindowRect(hwnd, out r);
        }

        private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
        {
            "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "yandex", "arc", "zen", "floorp", "librewolf", "chromium",
        };

        private static readonly int OwnProcessId = Process.GetCurrentProcess().Id;

        private static readonly Dictionary<string, string> KnownApps = new(StringComparer.OrdinalIgnoreCase)
        {
            ["chrome"] = "Chrome",
            ["msedge"] = "Edge",
            ["firefox"] = "Firefox",
            ["opera"] = "Opera",
            ["brave"] = "Brave",
            ["code"] = "VSCode",
            ["devenv"] = "VisualStudio",
            ["winword"] = "Word",
            ["excel"] = "Excel",
            ["powerpnt"] = "PowerPoint",
            ["outlook"] = "Outlook",
            ["olk"] = "Outlook",
            ["ms-teams"] = "Teams",
            ["teams"] = "Teams",
            ["explorer"] = "Explorer",
            ["windowsterminal"] = "Terminal",
            ["notepad"] = "Notepad",
            ["telegram"] = "Telegram",
            ["slack"] = "Slack",
            ["postman"] = "Postman",
            ["figma"] = "Figma",
        };

        /// <summary>A file-name-safe app name: letters and digits only, at most 24 characters.</summary>
        private static string ShortName(string process, string title)
        {
            if (string.Equals(process, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            {
                // Store apps run inside a frame host: the title is the app's own name ("Calculator").
                var last = title.LastIndexOf(" - ", StringComparison.Ordinal);
                process = last >= 0 ? title.Substring(last + 3) : title;
            }
            // Another Snaphint (e.g. Snaphint-1.7.001.exe, or a BugShot from before the rename): just Snaphint.
            if (process.StartsWith("Snaphint", StringComparison.OrdinalIgnoreCase) ||
                process.StartsWith("BugShot", StringComparison.OrdinalIgnoreCase)) return "Snaphint";
            if (KnownApps.TryGetValue(process, out var known)) return known;

            var sb = new StringBuilder();
            foreach (var c in process)
                if (char.IsLetterOrDigit(c)) sb.Append(sb.Length == 0 ? char.ToUpperInvariant(c) : c);
            return sb.Length > 24 ? sb.ToString(0, 24) : sb.ToString();
        }

        /// <summary>On screen: visible, not minimized, not cloaked (other desktops, hidden Store apps), not click-through.</summary>
        private static bool IsShown(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
            // Click-through overlays (recorders, game overlays) don't hide what is under them.
            return (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TRANSPARENT) == 0;
        }

        /// <summary>A window worth naming: shown, not Snaphint itself, not the taskbar or the desktop.</summary>
        private static bool IsUseful(IntPtr hwnd)
        {
            if (!IsShown(hwnd)) return false;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == (uint)OwnProcessId) return false;
            var cls = GetClass(hwnd);
            return cls != "Shell_TrayWnd" && cls != "Shell_SecondaryTrayWnd" && cls != "Progman" && cls != "WorkerW"
                && cls != "NotifyIconOverflowWindow" && cls != "TopLevelWindowForOverflowXamlIsland"
                && cls != "XamlExplorerHostIslandWindow" && cls != "Windows.UI.Core.CoreWindow";
        }

        private static string GetTitle(IntPtr hwnd)
        {
            int length = GetWindowTextLength(hwnd);
            if (length <= 0) return "";
            var sb = new StringBuilder(length + 1);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString().Trim();
        }

        private static string GetClass(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private const uint GA_ROOT = 2;
        private const int DWMWA_CLOAKED = 14;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x20;
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    }
}
