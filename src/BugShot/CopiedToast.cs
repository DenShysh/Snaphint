using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace BugShot
{
    /// <summary>
    /// A short click-through notification at the bottom centre of a monitor:
    /// visible for 2 seconds, then fades out. Only one at a time.
    /// </summary>
    public static class CopiedToast
    {
        private static Window? s_current;

        /// <param name="error">Shows a red «!» instead of the check mark.</param>
        public static void Show(string text, Forms.Screen screen, bool error = false)
        {
            s_current?.Close();

            var check = new Path
            {
                Data = Geometry.Parse(error ? "M8,3 V9.5 M8,12.6 V13" : "M3,8.5 L6.5,12 L13,4.5"),
                Stroke = new SolidColorBrush(Color.FromRgb(0xE8, 0x3E, 0x3E)),
                StrokeThickness = 2.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 16,
                Height = 16,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var label = new TextBlock
            {
                Text = text,
                Foreground = Brushes.White,
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(check);
            row.Children.Add(label);

            var window = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                Opacity = 0, // hidden until placed, so it never flashes at the default spot
                Content = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x20, 0x20, 0x20)),
                    CornerRadius = new CornerRadius(18),
                    Padding = new Thickness(16, 9, 18, 9),
                    Child = row,
                },
            };

            window.SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
            };
            window.ContentRendered += (_, _) =>
            {
                Place(window, screen);
                window.Opacity = 1;
            };
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(s_current, window)) s_current = null;
            };

            s_current = window;
            window.Show();

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(200));
                fade.Completed += (_, _) => window.Close();
                window.BeginAnimation(UIElement.OpacityProperty, fade);
            };
            timer.Start();
        }

        /// <summary>Bottom centre of the work area, 24 px above the taskbar, in device pixels.</summary>
        private static void Place(Window window, Forms.Screen screen)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            var dpi = VisualTreeHelper.GetDpi(window);
            int w = (int)Math.Round(window.ActualWidth * dpi.DpiScaleX);
            int h = (int)Math.Round(window.ActualHeight * dpi.DpiScaleY);
            var wa = screen.WorkingArea;
            int x = wa.Left + (wa.Width - w) / 2;
            int y = wa.Bottom - h - (int)Math.Round(24 * dpi.DpiScaleY);
            SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
        }

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOACTIVATE = 0x0010;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
