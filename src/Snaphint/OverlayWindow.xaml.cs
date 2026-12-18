using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Snaphint
{
    public enum OverlayChoice { None, Screenshot, Video }

    /// <summary>
    /// Full-desktop overlay showing a frozen screenshot. The user drags out a rectangle, then picks
    /// on a small toolbar under it: screenshot (<see cref="Result"/>) or video (<see cref="ScreenArea"/>).
    /// </summary>
    public partial class OverlayWindow : Window
    {
        private const int WM_DPICHANGED = 0x02E0;
        private const double MinSelection = 3; // in window units; smaller drags are ignored
        private const double ToolbarGap = 8;

        private readonly DesktopShot _shot;
        private readonly string _videoHint;
        private Point? _start;
        private Rect _selection = Rect.Empty;
        private Rect _confirmed = Rect.Empty; // last finished selection, restored after a plain click

        public OverlayChoice Choice { get; private set; }

        /// <summary>The cropped screenshot when <see cref="Choice"/> is Screenshot.</summary>
        public BitmapSource? Result { get; private set; }

        /// <summary>The selected area in physical screen pixels (screenshot and video).</summary>
        public Int32Rect ScreenArea { get; private set; }

        public OverlayWindow(DesktopShot shot, string videoHint)
        {
            InitializeComponent();
            _shot = shot;
            _videoHint = videoHint;
            Frozen.Source = shot.Image;

            SourceInitialized += OnSourceInitialized;
            SizeChanged += (_, _) => UpdateVisuals();
            Loaded += (_, _) =>
            {
                Activate();
                Focus();
                PlaceHint();
            };

            MouseLeftButtonDown += OnDown;
            MouseMove += OnMove;
            MouseLeftButtonUp += OnUp;
            MouseRightButtonUp += (_, _) => Cancel();
            KeyDown += OnKey;
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd)!.AddHook(WndProc);

            // Cover the whole virtual desktop in physical pixels, regardless of per-monitor scaling.
            var b = _shot.Bounds;
            SetWindowPos(hwnd, HWND_TOPMOST, b.X, b.Y, b.Width, b.Height, SWP_NOACTIVATE);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Stop Windows from resizing us when the window spans monitors with different scaling.
            if (msg == WM_DPICHANGED)
            {
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void PlaceHint()
        {
            Hint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(Hint, Math.Max(0, (ActualWidth - Hint.DesiredSize.Width) / 2));
            Canvas.SetTop(Hint, 24);
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) Cancel();
            else if (e.Key == Key.Enter && !_confirmed.IsEmpty) TakeScreenshot();
            else if (e.Key == Key.R && !_confirmed.IsEmpty && VideoButton.IsEnabled) StartVideo();
        }

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            var point = e.GetPosition(Surface);
            // Double click inside the selection: screenshot, like the camera button.
            if (e.ClickCount == 2 && !_confirmed.IsEmpty && _confirmed.Contains(point))
            {
                TakeScreenshot();
                return;
            }

            _start = point;
            _selection = new Rect(point, point);
            Hint.Visibility = Visibility.Collapsed;
            Toolbar.Visibility = Visibility.Collapsed;
            CaptureMouse();
            UpdateVisuals();
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (_start is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            _selection = new Rect(start, e.GetPosition(Surface));
            UpdateVisuals();
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            if (_start is null) return;
            ReleaseMouseCapture();
            _start = null;

            if (_selection.Width < MinSelection || _selection.Height < MinSelection)
            {
                // A click, not a drag: keep the previous selection, or let the user try again.
                _selection = _confirmed;
                if (_confirmed.IsEmpty) Hint.Visibility = Visibility.Visible;
                UpdateVisuals();
                if (!_confirmed.IsEmpty) ShowToolbar();
                return;
            }

            _confirmed = _selection;
            ShowToolbar();
        }

        private void ShowToolbar()
        {
            var area = ToPixels(_confirmed);
            ToolbarSize.Text = $"{area.Width}x{area.Height}";
            bool fits = area.Width <= VideoRecorder.MaxWidth && area.Height <= VideoRecorder.MaxHeight;
            VideoButton.IsEnabled = fits;
            // A disabled button shows its tooltip only with this flag.
            ToolTipService.SetShowOnDisabled(VideoButton, true);
            VideoButton.ToolTip = fits
                ? Loc.S($"Відео {_videoHint} (R)", $"Video {_videoHint} (R)")
                : Loc.S($"Область завелика для відео: максимум {VideoRecorder.MaxWidth}x{VideoRecorder.MaxHeight}",
                        $"Area too large for video: maximum {VideoRecorder.MaxWidth}x{VideoRecorder.MaxHeight}");

            Toolbar.Visibility = Visibility.Visible;
            Toolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double tw = Toolbar.DesiredSize.Width, th = Toolbar.DesiredSize.Height;

            // Under the selection; above it if there is no room; inside its bottom edge as a last resort.
            double top = _confirmed.Bottom + ToolbarGap;
            if (top + th > ActualHeight)
            {
                top = _confirmed.Top - ToolbarGap - th;
                if (top < 0) top = _confirmed.Bottom - ToolbarGap - th;
            }
            double left = Compat.Clamp(_confirmed.Left, 0, Math.Max(0, ActualWidth - tw));
            Canvas.SetLeft(Toolbar, left);
            Canvas.SetTop(Toolbar, Math.Max(0, top));
        }

        private void Screenshot_Click(object sender, RoutedEventArgs e) => TakeScreenshot();

        private void Video_Click(object sender, RoutedEventArgs e) => StartVideo();

        private void Reselect_Click(object sender, RoutedEventArgs e)
        {
            _confirmed = Rect.Empty;
            _selection = Rect.Empty;
            Toolbar.Visibility = Visibility.Collapsed;
            Hint.Visibility = Visibility.Visible;
            UpdateVisuals();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => Cancel();

        private void TakeScreenshot()
        {
            if (_confirmed.IsEmpty) return;
            Result = Crop(_confirmed);
            var px = ToPixels(_confirmed);
            ScreenArea = new Int32Rect(_shot.Bounds.X + px.X, _shot.Bounds.Y + px.Y, px.Width, px.Height);
            Choice = Result != null ? OverlayChoice.Screenshot : OverlayChoice.None;
            DialogResult = Result != null;
        }

        private void StartVideo()
        {
            if (_confirmed.IsEmpty) return;
            var px = ToPixels(_confirmed);
            ScreenArea = new Int32Rect(_shot.Bounds.X + px.X, _shot.Bounds.Y + px.Y, px.Width, px.Height);
            Choice = OverlayChoice.Video;
            DialogResult = true;
        }

        private void Cancel()
        {
            Result = null;
            Choice = OverlayChoice.None;
            DialogResult = false;
        }

        /// <summary>Converts a selection in window units to image pixels.</summary>
        private Int32Rect ToPixels(Rect sel)
        {
            var img = _shot.Image;
            double sx = img.PixelWidth / Math.Max(1, ActualWidth);
            double sy = img.PixelHeight / Math.Max(1, ActualHeight);

            int x = Clamp((int)Math.Round(sel.X * sx), 0, img.PixelWidth - 1);
            int y = Clamp((int)Math.Round(sel.Y * sy), 0, img.PixelHeight - 1);
            int w = Clamp((int)Math.Round(sel.Width * sx), 1, img.PixelWidth - x);
            int h = Clamp((int)Math.Round(sel.Height * sy), 1, img.PixelHeight - y);
            return new Int32Rect(x, y, w, h);
        }

        private BitmapSource? Crop(Rect sel)
        {
            var cropped = new CroppedBitmap(_shot.Image, ToPixels(sel));
            cropped.Freeze();
            return cropped;
        }

        private void UpdateVisuals()
        {
            VeilAll.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
            VeilHole.Rect = _selection.IsEmpty ? Rect.Empty : _selection;

            if (_selection.IsEmpty || _selection.Width < 1 || _selection.Height < 1)
            {
                SelectionBorder.Visibility = Visibility.Collapsed;
                SizeBadge.Visibility = Visibility.Collapsed;
                return;
            }

            SelectionBorder.Visibility = Visibility.Visible;
            Canvas.SetLeft(SelectionBorder, _selection.X);
            Canvas.SetTop(SelectionBorder, _selection.Y);
            SelectionBorder.Width = _selection.Width;
            SelectionBorder.Height = _selection.Height;

            // Show the real pixel size, as it will be saved.
            var px = ToPixels(_selection);
            SizeText.Text = $"{px.Width} × {px.Height}";
            SizeBadge.Visibility = Visibility.Visible;
            double badgeTop = _selection.Y - 24;
            Canvas.SetLeft(SizeBadge, _selection.X);
            Canvas.SetTop(SizeBadge, badgeTop < 0 ? _selection.Y + 4 : badgeTop);
        }

        private static int Clamp(int v, int min, int max) => Math.Min(Math.Max(v, min), Math.Max(min, max));

        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOACTIVATE = 0x0010;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint uFlags);
    }
}
