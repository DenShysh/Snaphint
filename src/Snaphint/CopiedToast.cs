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

namespace Snaphint
{
    /// <summary>
    /// A short click-through notification at the bottom centre of a monitor:
    /// visible for 2 seconds (or the given time), then fades out. Only one at a time.
    /// </summary>
    public static class CopiedToast
    {
        private static Window? s_current;

        /// <param name="error">Shows a red «!» instead of the check mark.</param>
        /// <param name="info">Shows an «i» instead of the check mark (hints, not results).</param>
        /// <param name="duration">Total time on screen, fade included; 2.2 s when not given.</param>
        public static void Show(string text, Forms.Screen screen, bool error = false, bool info = false, TimeSpan? duration = null, bool trace = false)
        {
            s_current?.Close();

            // Segoe Fluent Icons glyph: CheckMark in the accent colour, or a red Error badge.
            var check = new TextBlock
            {
                Text = error ? "\uE783" : info ? "\uE946" : "\uE73E",
                Style = (Style)Application.Current.FindResource("Glyph"),
                FontSize = 16,
                Foreground = (Brush)Application.Current.FindResource(error ? "Danger" : "Accent"),
                Margin = new Thickness(0, 0, 9, 0),
            };
            var label = new TextBlock
            {
                Text = text,
                Foreground = (Brush)Application.Current.FindResource("TextPrimary"),
                FontFamily = (FontFamily)Application.Current.FindResource("UiFont"),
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
                // Light glass pill; the margin leaves room for its soft shadow.
                Content = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF)),
                    BorderBrush = (Brush)Application.Current.FindResource("GlassBorder"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(20),
                    Padding = new Thickness(16, 9, 18, 9),
                    Margin = new Thickness(16),
                    Effect = (System.Windows.Media.Effects.Effect)Application.Current.FindResource("SoftShadow"),
                    Child = row,
                },
            };

            window.SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
            };
            var fadeTime = TimeSpan.FromMilliseconds(200);
            var total = duration ?? TimeSpan.FromSeconds(2) + fadeTime;
            var shownAt = DateTime.Now;
            // The countdown starts only once the toast is really on screen: a slow first render
            // (cold start) must not eat its whole display time.
            window.ContentRendered += (_, _) =>
            {
                Place(window, screen);
                window.Opacity = 1;
                if (trace)
                {
                    var wa = screen.WorkingArea;
                    Log.Write($"toast rendered after {(DateTime.Now - shownAt).TotalMilliseconds:0} ms at {window.Left:0},{window.Top:0} " +
                              $"{window.ActualWidth:0}x{window.ActualHeight:0}; work area {wa.Left},{wa.Top} {wa.Width}x{wa.Height}");
                }
                var timer = new DispatcherTimer { Interval = total > fadeTime ? total - fadeTime : TimeSpan.Zero };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    var fade = new DoubleAnimation(1, 0, fadeTime);
                    fade.Completed += (_, _) => window.Close();
                    window.BeginAnimation(UIElement.OpacityProperty, fade);
                };
                timer.Start();
            };
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(s_current, window)) s_current = null;
            };

            s_current = window;
            window.Show();
            if (trace) Log.Write("toast shown: " + text);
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
            int y = wa.Bottom - h - (int)Math.Round(8 * dpi.DpiScaleY); // + the 16 px shadow margin = 24 px above the taskbar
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
