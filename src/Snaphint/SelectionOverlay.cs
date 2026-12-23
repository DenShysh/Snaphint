using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Snaphint
{
    public enum OverlayChoice { None, Screenshot, Video }

    /// <summary>
    /// The frozen desktop on which the user drags out a rectangle and picks screenshot or video. Every monitor
    /// gets its own <see cref="OverlayWindow"/> with its own scaling; the selection is one rectangle in
    /// desktop pixels shared by all of them, so it can run across monitors.
    /// </summary>
    public sealed class SelectionOverlay
    {
        private const int MinSelection = 3; // pixels; smaller drags are ignored

        private readonly DesktopShot _shot;
        private readonly List<OverlayWindow> _windows;
        private readonly DispatcherFrame _loop = new();
        private Point? _start;
        private Vector _grab; // from the mouse to the corner it holds, so the corner does not jump on press
        private bool _resizing;
        private bool _finished;

        public OverlayChoice Choice { get; private set; }

        /// <summary>The cropped screenshot when <see cref="Choice"/> is Screenshot.</summary>
        public BitmapSource? Result { get; private set; }

        /// <summary>The selected area in physical screen pixels (screenshot and video).</summary>
        public Int32Rect ScreenArea => Selection;

        /// <summary>What is drawn as selected right now, in desktop pixels.</summary>
        internal Int32Rect Selection { get; private set; }

        /// <summary>Last finished selection, restored after a plain click.</summary>
        internal Int32Rect Confirmed { get; private set; }

        public SelectionOverlay(DesktopShot shot, string videoHint)
        {
            _shot = shot;
            _windows = shot.Monitors.Select(m => new OverlayWindow(this, shot, m, videoHint)).ToList();
        }

        /// <summary>Shows the overlay and returns when the user has chosen or cancelled.</summary>
        public void Run()
        {
            try
            {
                foreach (var window in _windows)
                {
                    window.Closed += (_, _) => Finish(OverlayChoice.None); // Alt+F4 or the app exiting
                    window.Show();
                }
                // Keyboard goes to the monitor with the mouse.
                var cursor = Forms.Cursor.Position;
                var active = _windows.FirstOrDefault(w => Contains(w.Monitor, new Point(cursor.X, cursor.Y))) ?? _windows[0];
                active.Activate();
                active.Focus();
                if (!_finished) Dispatcher.PushFrame(_loop);
            }
            finally
            {
                _finished = true;
                foreach (var window in _windows) window.Close();
            }
        }

        // ---------- Dragging (points in desktop pixels) ----------

        internal void Begin(Point point)
        {
            _start = point;
            _grab = new Vector();
            _resizing = false;
            Selection = Int32Rect.Empty;
            foreach (var window in _windows) window.HideControls();
            Refresh();
        }

        /// <summary>Takes hold of a corner of the finished selection; the opposite corner stays in place.</summary>
        internal bool BeginResize(Point point, double reachX, double reachY)
        {
            if (CornerAt(point, reachX, reachY) is not { } corner) return false;
            var c = Confirmed;
            _start = new Point(corner.X == c.X ? c.X + c.Width : c.X, corner.Y == c.Y ? c.Y + c.Height : c.Y);
            _grab = corner - point;
            _resizing = true;
            Selection = c;
            foreach (var window in _windows) window.HideControls();
            Refresh();
            return true;
        }

        internal void Move(Point point)
        {
            if (_start is not { } start) return;
            Selection = ToArea(new Rect(start, point + _grab));
            Refresh();
        }

        internal void End(Point point, OverlayWindow window)
        {
            if (_start is null) return;
            Move(point);
            _start = null;
            _resizing = false;

            // A click, not a drag: keep the previous selection, or let the user try again.
            if (Selection.Width < MinSelection || Selection.Height < MinSelection) Selection = Confirmed;
            else Confirmed = Selection;
            Refresh();

            if (Confirmed.IsEmpty)
            {
                foreach (var w in _windows) w.ShowHint();
                return;
            }
            // The toolbar appears where the mouse was let go, on a monitor that shows some of the selection.
            var target = _windows.FirstOrDefault(w => Contains(w.Monitor, point) && Overlaps(w.Monitor, Confirmed))
                         ?? (Overlaps(window.Monitor, Confirmed) ? window : _windows.First(w => Overlaps(w.Monitor, Confirmed)));
            target.ShowToolbar();
        }

        /// <summary>Video is recorded within one monitor only; screenshots may span several.</summary>
        internal bool OnOneMonitor => _windows.Count(w => Overlaps(w.Monitor, Confirmed)) == 1;

        internal bool ConfirmedContains(Point point) => !Confirmed.IsEmpty && Contains(Confirmed, point);

        /// <summary>The size label goes to the monitor with the top left corner of the selection.</summary>
        internal bool ShowsSize(OverlayWindow window) =>
            !Selection.IsEmpty && window == (_windows.FirstOrDefault(w => Contains(w.Monitor, new Point(Selection.X, Selection.Y)))
                                             ?? _windows.FirstOrDefault(w => Overlaps(w.Monitor, Selection)));

        // ---------- Corner handles ----------

        /// <summary>Handles are there once an area is selected, and while one of them is being dragged.</summary>
        internal bool ShowsHandles => !Selection.IsEmpty && (_start is null || _resizing);

        /// <summary>
        /// Which way the corner under the mouse (or the one being dragged) stretches: true for top left and
        /// bottom right, false for the other two, null when there is no corner.
        /// </summary>
        internal bool? CornerDiagonal(Point point, double reachX, double reachY)
        {
            if (_start is { } start)
            {
                if (!_resizing) return null;
                var held = point + _grab;
                return held.X >= start.X == held.Y >= start.Y;
            }
            return CornerAt(point, reachX, reachY) is { } corner
                ? corner.X == Confirmed.X == (corner.Y == Confirmed.Y)
                : null;
        }

        private Point? CornerAt(Point point, double reachX, double reachY)
        {
            var c = Confirmed;
            if (c.IsEmpty) return null;
            // Inside a small selection the reach shrinks, so the corners never overlap and the middle stays free.
            double insideX = Math.Min(reachX, c.Width / 4.0), insideY = Math.Min(reachY, c.Height / 4.0);
            double? x = Near(point.X, c.X, c.X + c.Width, reachX, insideX);
            double? y = Near(point.Y, c.Y, c.Y + c.Height, reachY, insideY);
            return x is { } cx && y is { } cy ? new Point(cx, cy) : null;
        }

        private static double? Near(double value, double low, double high, double outside, double inside) =>
            value >= low - outside && value <= low + inside ? low
            : value >= high - inside && value <= high + outside ? high
            : null;

        // ---------- Choices ----------

        internal void Reselect()
        {
            Confirmed = Selection = Int32Rect.Empty;
            foreach (var window in _windows)
            {
                window.HideControls();
                window.ShowHint();
            }
            Refresh();
        }

        internal void TakeScreenshot()
        {
            if (Confirmed.IsEmpty) return;
            Selection = Confirmed;
            var b = _shot.Bounds;
            var cropped = new CroppedBitmap(_shot.Image,
                new Int32Rect(Selection.X - b.X, Selection.Y - b.Y, Selection.Width, Selection.Height));
            cropped.Freeze();
            Result = cropped;
            Finish(OverlayChoice.Screenshot);
        }

        internal void StartVideo()
        {
            if (Confirmed.IsEmpty || !OnOneMonitor || Confirmed.Width > VideoRecorder.MaxWidth || Confirmed.Height > VideoRecorder.MaxHeight) return;
            Selection = Confirmed;
            Finish(OverlayChoice.Video);
        }

        internal void Cancel() => Finish(OverlayChoice.None);

        private void Finish(OverlayChoice choice)
        {
            if (_finished) return;
            _finished = true;
            Choice = choice;
            _loop.Continue = false;
        }

        // ---------- Helpers ----------

        private void Refresh()
        {
            foreach (var window in _windows) window.UpdateVisuals();
        }

        /// <summary>Rounds to whole pixels inside the desktop.</summary>
        private Int32Rect ToArea(Rect rect)
        {
            var b = _shot.Bounds;
            int left = Compat.Clamp((int)Math.Round(rect.Left), b.X, b.X + b.Width);
            int top = Compat.Clamp((int)Math.Round(rect.Top), b.Y, b.Y + b.Height);
            int right = Compat.Clamp((int)Math.Round(rect.Right), b.X, b.X + b.Width);
            int bottom = Compat.Clamp((int)Math.Round(rect.Bottom), b.Y, b.Y + b.Height);
            return right > left && bottom > top ? new Int32Rect(left, top, right - left, bottom - top) : Int32Rect.Empty;
        }

        private static bool Contains(Int32Rect r, Point p) =>
            p.X >= r.X && p.Y >= r.Y && p.X < r.X + r.Width && p.Y < r.Y + r.Height;

        private static bool Overlaps(Int32Rect a, Int32Rect b) =>
            a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
    }
}
