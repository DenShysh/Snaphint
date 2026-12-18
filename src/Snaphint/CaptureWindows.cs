using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Snaphint
{
    /// <summary>
    /// Works out which windows a capture shows. Main window (file name, URL): the one that was active
    /// when the capture started, if it shows in the selection; otherwise the one covering most of it.
    /// Every other visible window in the selection goes to the search index.
    /// </summary>
    public sealed class CaptureWindows
    {
        private readonly IntPtr _foreground;
        private readonly Task<WindowInfo?> _foregroundInfo;

        private CaptureWindows(IntPtr foreground)
        {
            _foreground = foreground;
            // The address bar can take a moment to read: start now, while the user selects the area.
            _foregroundInfo = foreground == IntPtr.Zero
                ? Task.FromResult<WindowInfo?>(null)
                : Task.Run(() => WindowInfo.From(foreground));
        }

        /// <summary>Call first thing on the hotkey or tray click, before the overlay covers the screen.</summary>
        public static CaptureWindows Start() => new(WindowInfo.ForegroundCandidate());

        /// <summary>The windows in the selected area (physical screen pixels), or null when none could be read.</summary>
        public WindowInfo? Resolve(Int32Rect area)
        {
            try
            {
                var inside = WindowInfo.WindowsIn(area.X, area.Y, area.Width, area.Height);
                // A window that only peeks in at the edge isn't what the capture is of (e.g. a capture of
                // Snaphint's own gallery with a strip of the browser behind it): no main window then.
                var main = _foreground != IntPtr.Zero && inside.Any(w => w.Hwnd == _foreground)
                    ? _foreground
                    : inside.Count > 0 && inside[0].Share >= WindowInfo.GridSamples / 5 ? inside[0].Hwnd : IntPtr.Zero;
                if (main == IntPtr.Zero)
                {
                    // Still searchable by the windows that are in the frame.
                    var seen = inside.Select(w => WindowInfo.Describe(w.Hwnd)).Where(t => t.Length > 0).ToList();
                    return seen.Count > 0 ? new WindowInfo("", "").WithOthers(seen) : null;
                }

                var info = main == _foreground
                    ? Wait(_foregroundInfo)
                    : Wait(Task.Run(() => WindowInfo.From(main)));
                info ??= WindowInfo.From(main, withUrl: false);
                if (info == null) return null;
                return info.WithOthers(inside.Where(w => w.Hwnd != main).Select(w => WindowInfo.Describe(w.Hwnd)));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Waits for the info, but not for long: a missing URL is better than a slow capture.</summary>
        private static WindowInfo? Wait(Task<WindowInfo?> task)
        {
            try
            {
                return task.Wait(1500) ? task.Result : null;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>During a video: notes every window that becomes active, for the search index.</summary>
    public sealed class ActiveWindowWatcher
    {
        private readonly DispatcherTimer _timer;
        private readonly HashSet<IntPtr> _seen = new();
        private readonly List<string> _windows = new();

        public ActiveWindowWatcher()
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
            _timer.Tick += (_, _) => Check();
            _timer.Start();
        }

        /// <summary>Stops watching and returns the windows seen, as "App: title".</summary>
        public List<string> Stop()
        {
            _timer.Stop();
            return _windows;
        }

        private void Check()
        {
            var hwnd = WindowInfo.ForegroundCandidate();
            if (hwnd == IntPtr.Zero || !_seen.Add(hwnd)) return;
            var text = WindowInfo.Describe(hwnd);
            if (text.Length > 0) _windows.Add(text);
        }
    }
}
