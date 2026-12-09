using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace BugShot
{
    /// <summary>
    /// Full-desktop overlay showing a frozen screenshot. The user drags out a rectangle;
    /// <see cref="Result"/> receives that area cropped at full resolution.
    /// </summary>
    public partial class OverlayWindow : Window
    {
        private const int WM_DPICHANGED = 0x02E0;
        private const double MinSelection = 3; // in window units; smaller drags are ignored

        private readonly DesktopShot _shot;
        private Point? _start;
        private Rect _selection = Rect.Empty;

        public BitmapSource? Result { get; private set; }

        public OverlayWindow(DesktopShot shot)
        {
            InitializeComponent();
            _shot = shot;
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
            KeyDown += (_, e) => { if (e.Key == Key.Escape) Cancel(); };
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

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            _start = e.GetPosition(Surface);
            _selection = new Rect(_start.Value, _start.Value);
            Hint.Visibility = Visibility.Collapsed;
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
                // A click, not a drag: reset and let the user try again.
                _selection = Rect.Empty;
                Hint.Visibility = Visibility.Visible;
                UpdateVisuals();
                return;
            }

            Result = Crop(_selection);
            DialogResult = Result != null;
        }

        private void Cancel()
        {
            Result = null;
            DialogResult = false;
        }

        /// <summary>Converts a selection in window units to image pixels and crops.</summary>
        private BitmapSource? Crop(Rect sel)
        {
            var img = _shot.Image;
            double sx = img.PixelWidth / ActualWidth;
            double sy = img.PixelHeight / ActualHeight;

            int x = Clamp((int)Math.Round(sel.X * sx), 0, img.PixelWidth - 1);
            int y = Clamp((int)Math.Round(sel.Y * sy), 0, img.PixelHeight - 1);
            int w = Clamp((int)Math.Round(sel.Width * sx), 1, img.PixelWidth - x);
            int h = Clamp((int)Math.Round(sel.Height * sy), 1, img.PixelHeight - y);

            var cropped = new CroppedBitmap(img, new Int32Rect(x, y, w, h));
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
            double sx = _shot.Image.PixelWidth / Math.Max(1, ActualWidth);
            double sy = _shot.Image.PixelHeight / Math.Max(1, ActualHeight);
            SizeText.Text = $"{Math.Round(_selection.Width * sx)} × {Math.Round(_selection.Height * sy)}";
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
