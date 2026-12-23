using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Snaphint
{
    /// <summary>
    /// The part of <see cref="SelectionOverlay"/> on one monitor: draws the frozen picture and the selection
    /// there, and passes the mouse and keys on in desktop pixels.
    /// </summary>
    public partial class OverlayWindow : Window
    {
        private const double ToolbarGap = 8;
        private const double CornerReach = 12; // window units around a corner where the mouse can grab it

        private readonly SelectionOverlay _overlay;
        private readonly string _videoHint;

        /// <summary>The monitor this window covers, in desktop pixels.</summary>
        internal Int32Rect Monitor { get; }

        public OverlayWindow(SelectionOverlay overlay, DesktopShot shot, Int32Rect monitor, string videoHint)
        {
            InitializeComponent();
            _overlay = overlay;
            _videoHint = videoHint;
            Monitor = monitor;
            var picture = new CroppedBitmap(shot.Image,
                new Int32Rect(monitor.X - shot.Bounds.X, monitor.Y - shot.Bounds.Y, monitor.Width, monitor.Height));
            picture.Freeze();
            Frozen.Source = picture;

            SourceInitialized += OnSourceInitialized;
            SizeChanged += (_, _) =>
            {
                UpdateVisuals();
                PlaceHint();
            };

            MouseLeftButtonDown += OnDown;
            MouseMove += (_, e) =>
            {
                var point = ToDesktop(e);
                if (e.LeftButton == MouseButtonState.Pressed) _overlay.Move(point);
                UpdateCursor(point);
            };
            MouseLeftButtonUp += (_, e) =>
            {
                var point = ToDesktop(e);
                ReleaseMouseCapture();
                _overlay.End(point, this);
                UpdateCursor(point);
            };
            MouseRightButtonUp += (_, _) => _overlay.Cancel();
            KeyDown += OnKey;
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd)!.AddHook((IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
            {
                PinnedWindow.Hold(msg, lp, Monitor);
                return IntPtr.Zero;
            });
            SetWindowPos(hwnd, HWND_TOPMOST, Monitor.X, Monitor.Y, Monitor.Width, Monitor.Height, SWP_NOACTIVATE);
        }

        // ---------- Input ----------

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) _overlay.Cancel();
            else if (e.Key == Key.Enter) _overlay.TakeScreenshot();
            else if (e.Key == Key.R) _overlay.StartVideo();
        }

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            var point = ToDesktop(e);
            // Corners first, so that grabbing one twice in a row is not taken for a double click.
            if (_overlay.BeginResize(point, CornerReach * ScaleX, CornerReach * ScaleY))
            {
                CaptureMouse();
                return;
            }
            // Double click inside the selection: screenshot, like the camera button.
            if (e.ClickCount == 2 && _overlay.ConfirmedContains(point))
            {
                _overlay.TakeScreenshot();
                return;
            }
            CaptureMouse(); // moves keep coming while the mouse is over another monitor
            _overlay.Begin(point);
        }

        private void UpdateCursor(Point point)
        {
            var cursor = _overlay.CornerDiagonal(point, CornerReach * ScaleX, CornerReach * ScaleY) switch
            {
                true => Cursors.SizeNWSE,
                false => Cursors.SizeNESW,
                null => Cursors.Cross
            };
            if (Cursor != cursor) Cursor = cursor;
        }

        private void Screenshot_Click(object sender, RoutedEventArgs e) => _overlay.TakeScreenshot();

        private void Video_Click(object sender, RoutedEventArgs e) => _overlay.StartVideo();

        private void Reselect_Click(object sender, RoutedEventArgs e) => _overlay.Reselect();

        private void Cancel_Click(object sender, RoutedEventArgs e) => _overlay.Cancel();

        // ---------- Coordinates ----------

        // Pixels per window unit. Taken from the real size, so it holds whatever scaling WPF assumes.
        private double ScaleX => Monitor.Width / Math.Max(1, ActualWidth);
        private double ScaleY => Monitor.Height / Math.Max(1, ActualHeight);

        private Point ToDesktop(MouseEventArgs e)
        {
            var p = e.GetPosition(Surface);
            return new Point(Monitor.X + p.X * ScaleX, Monitor.Y + p.Y * ScaleY);
        }

        private Rect ToWindow(Int32Rect area) => new(
            (area.X - Monitor.X) / ScaleX, (area.Y - Monitor.Y) / ScaleY, area.Width / ScaleX, area.Height / ScaleY);

        // ---------- Drawing ----------

        internal void UpdateVisuals()
        {
            var all = new Rect(0, 0, ActualWidth, ActualHeight);
            VeilAll.Rect = all;
            var selection = _overlay.Selection.IsEmpty ? Rect.Empty : ToWindow(_overlay.Selection);
            // Parts on other monitors are simply off this window's edges.
            VeilHole.Rect = Rect.Intersect(selection, all);

            var handles = _overlay.ShowsHandles ? Visibility.Visible : Visibility.Collapsed;
            TopLeft.Visibility = TopRight.Visibility = BottomLeft.Visibility = BottomRight.Visibility = handles;

            SizeBadge.Visibility = _overlay.ShowsSize(this) ? Visibility.Visible : Visibility.Collapsed;
            if (selection.IsEmpty)
            {
                SelectionBorder.Visibility = Visibility.Collapsed;
                return;
            }

            SelectionBorder.Visibility = Visibility.Visible;
            Canvas.SetLeft(SelectionBorder, selection.X);
            Canvas.SetTop(SelectionBorder, selection.Y);
            SelectionBorder.Width = selection.Width;
            SelectionBorder.Height = selection.Height;

            PlaceHandle(TopLeft, selection.Left, selection.Top);
            PlaceHandle(TopRight, selection.Right, selection.Top);
            PlaceHandle(BottomLeft, selection.Left, selection.Bottom);
            PlaceHandle(BottomRight, selection.Right, selection.Bottom);

            // The real pixel size, as it will be saved.
            SizeText.Text = $"{_overlay.Selection.Width} × {_overlay.Selection.Height}";
            double badgeTop = selection.Y - 29; // clear of the corner handle
            Canvas.SetLeft(SizeBadge, Math.Max(0, selection.X));
            Canvas.SetTop(SizeBadge, badgeTop < 0 ? Math.Max(0, selection.Y) + 9 : badgeTop);
        }

        private static void PlaceHandle(FrameworkElement handle, double x, double y)
        {
            Canvas.SetLeft(handle, x - handle.Width / 2);
            Canvas.SetTop(handle, y - handle.Height / 2);
        }

        internal void HideControls()
        {
            Hint.Visibility = Visibility.Collapsed;
            Toolbar.Visibility = Visibility.Collapsed;
        }

        internal void ShowHint() => Hint.Visibility = Visibility.Visible;

        private void PlaceHint()
        {
            Hint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(Hint, Math.Max(0, (ActualWidth - Hint.DesiredSize.Width) / 2));
            Canvas.SetTop(Hint, 24);
        }

        internal void ShowToolbar()
        {
            var area = _overlay.Confirmed;
            ToolbarSize.Text = $"{area.Width}x{area.Height}";
            bool oneMonitor = _overlay.OnOneMonitor;
            bool fits = area.Width <= VideoRecorder.MaxWidth && area.Height <= VideoRecorder.MaxHeight;
            VideoButton.IsEnabled = oneMonitor && fits;
            // A disabled button shows its tooltip only with this flag.
            ToolTipService.SetShowOnDisabled(VideoButton, true);
            VideoButton.ToolTip = !oneMonitor
                ? Loc.S("Відео записується лише в межах одного монітора", "Video records within one monitor only")
                : fits
                    ? Loc.S($"Відео {_videoHint} (R)", $"Video {_videoHint} (R)")
                    : Loc.S($"Область завелика для відео: максимум {VideoRecorder.MaxWidth}x{VideoRecorder.MaxHeight}",
                            $"Area too large for video: maximum {VideoRecorder.MaxWidth}x{VideoRecorder.MaxHeight}");

            Toolbar.Visibility = Visibility.Visible;
            Toolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double tw = Toolbar.DesiredSize.Width, th = Toolbar.DesiredSize.Height;

            // Under the selection; above it if there is no room; inside its bottom edge as a last resort.
            var part = Rect.Intersect(ToWindow(area), new Rect(0, 0, ActualWidth, ActualHeight));
            double top = part.Bottom + ToolbarGap;
            if (top + th > ActualHeight)
            {
                top = part.Top - ToolbarGap - th;
                if (top < 0) top = part.Bottom - ToolbarGap - th;
            }
            Canvas.SetLeft(Toolbar, Compat.Clamp(part.Left, 0, Math.Max(0, ActualWidth - tw)));
            Canvas.SetTop(Toolbar, Math.Max(0, top));
        }

        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOACTIVATE = 0x0010;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint uFlags);
    }
}
