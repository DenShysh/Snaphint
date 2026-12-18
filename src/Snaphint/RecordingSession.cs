using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Snaphint
{
    /// <summary>
    /// One video recording: a red dashed frame around the area and a small panel with the timer and a Stop
    /// button, both kept out of the video. A three-second countdown, in big digits over the area, gives time to move the mouse into place.
    /// </summary>
    public sealed class RecordingSession
    {
        private static readonly TimeSpan Countdown = TimeSpan.FromSeconds(3);

        private readonly VideoRecorder _recorder;
        private readonly TimeSpan _maxLength;
        private readonly Window _frame;
        private readonly Window _panel;
        private readonly TextBlock _time;
        private static string Saving => Loc.S("Зберігаю…", "Saving…");
        private readonly Ellipse _dot;
        private readonly TextBlock _countdownText;
        private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };
        private DateTime _countdownEnd;
        private bool _recording, _finished;

        /// <summary>Raised once on the UI thread: the saved file, or null with the error (null error = cancelled).</summary>
        public event Action<string?, Exception?>? Finished;

        public RecordingSession(Int32Rect area, int fps, TimeSpan maxLength, string target)
        {
            _recorder = new VideoRecorder(area, fps, maxLength, target);
            _maxLength = maxLength;
            var rec = _recorder.Area;

            // Frame: a band just outside the area. Its middle is transparent, so clicks go through to the app.
            const int band = 6;
            _frame = MakeWindow(new Int32Rect(rec.X - band, rec.Y - band, rec.Width + 2 * band, rec.Height + 2 * band), clickThrough: true);
            // Countdown digits: as big as the area allows (60% of its height, at most ~300 px), centred.
            _countdownText = new TextBlock
            {
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 0, Opacity = 0.9, Color = Colors.Black },
            };
            var digits = new Viewbox { Stretch = Stretch.Uniform, MaxHeight = 300, MaxWidth = 300, Child = _countdownText };
            Grid.SetRow(digits, 1);
            var frameGrid = new Grid
            {
                RowDefinitions =
                {
                    new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                    new RowDefinition { Height = new GridLength(3, GridUnitType.Star) },
                    new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                },
            };
            var border = new Rectangle
            {
                Stroke = new SolidColorBrush(Color.FromRgb(0xE8, 0x3E, 0x3E)),
                StrokeThickness = 2,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                Margin = new Thickness(0.5),
            };
            Grid.SetRowSpan(border, 3);
            frameGrid.Children.Add(border);
            frameGrid.Children.Add(digits);
            _frame.Content = frameGrid;

            var res = Application.Current;
            _dot = new Ellipse { Width = 10, Height = 10, Fill = Brushes.Gray, Margin = new Thickness(4, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            _time = new TextBlock { FontSize = 14, Foreground = (Brush)res.FindResource("TextPrimary"), FontFamily = (FontFamily)res.FindResource("UiFont"), VerticalAlignment = VerticalAlignment.Center, MinWidth = 96 };
            var stop = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        // Segoe Fluent Icons "Stop" glyph, red as the recording dot.
                        new TextBlock { Text = "\uE71A", Style = (Style)res.FindResource("Glyph"), FontSize = 12, Foreground = (Brush)res.FindResource("Danger"), Margin = new Thickness(0, 1, 7, 0) },
                        new TextBlock { Text = Loc.S("Стоп", "Stop"), FontSize = 13, FontFamily = (FontFamily)res.FindResource("UiFont"), VerticalAlignment = VerticalAlignment.Center },
                    },
                },
                Style = (Style)res.FindResource("PillButton"),
                Padding = new Thickness(12, 4, 12, 4),
                Margin = new Thickness(6, 0, 0, 0),
            };
            stop.Click += (_, _) => Stop();
            _panel = MakeWindow(new Int32Rect(rec.X, rec.Y + rec.Height + band + 4, 10, 10), clickThrough: false);
            _panel.SizeToContent = SizeToContent.WidthAndHeight;
            _panel.Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF)),
                CornerRadius = new CornerRadius(14),
                BorderBrush = (Brush)res.FindResource("GlassBorder"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 5, 5),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _dot, _time, stop } },
            };
            _panel.Loaded += (_, _) => PlacePanel(rec, band);

            _tick.Tick += (_, _) => OnTick();
        }

        /// <summary>The recorded area in physical pixels (even width and height).</summary>
        public Int32Rect Area => _recorder.Area;

        public void Start()
        {
            _frame.Show();
            _panel.Show();
            _countdownEnd = DateTime.UtcNow + Countdown;
            UpdateText();
            _tick.Start();
        }

        /// <summary>Stops recording and saves; during the countdown it cancels without a file.</summary>
        public void Stop()
        {
            if (_finished) return;
            if (!_recording)
            {
                Finish(null, null);
                return;
            }
            _time.Text = Saving;
            _recorder.Stop();
        }

        private void OnTick()
        {
            if (!_recording && DateTime.UtcNow >= _countdownEnd)
            {
                _recording = true;
                _dot.Fill = new SolidColorBrush(Color.FromRgb(0xE8, 0x3E, 0x3E));
                _countdownText.Visibility = Visibility.Collapsed;
                _recorder.Start();
                _recorder.Completion.ContinueWith(t => _panel.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (t.IsFaulted) Finish(null, t.Exception!.GetBaseException());
                    else Finish(t.Result, null);
                })), TaskScheduler.Default);
            }
            UpdateText();
        }

        private void UpdateText()
        {
            if (_finished) return;
            if (!_recording)
            {
                int left = Math.Max(1, (int)Math.Ceiling((_countdownEnd - DateTime.UtcNow).TotalSeconds));
                _countdownText.Text = left.ToString();
                // The countdown is shown in big digits inside the area; the panel just shows the time limit.
                _time.Text = $"0:00 / 0:{(int)_maxLength.TotalSeconds:00}";
                return;
            }
            if (_time.Text == Saving) return;
            var elapsed = _recorder.Elapsed;
            if (elapsed > _maxLength) elapsed = _maxLength;
            _time.Text = $"0:{(int)elapsed.TotalSeconds:00} / 0:{(int)_maxLength.TotalSeconds:00}";
            // Blink the dot once a second.
            _dot.Opacity = elapsed.Milliseconds < 600 ? 1 : 0.3;
        }

        private void Finish(string? path, Exception? error)
        {
            if (_finished) return;
            _finished = true;
            _tick.Stop();
            _frame.Close();
            _panel.Close();
            Finished?.Invoke(path, error);
        }

        /// <summary>Under the area, right-aligned; above it if the screen ends; inside as a last resort.</summary>
        private void PlacePanel(Int32Rect rec, int band)
        {
            var hwnd = new WindowInteropHelper(_panel).Handle;
            GetWindowRect(hwnd, out var r);
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            var screen = Forms.Screen.FromRectangle(new System.Drawing.Rectangle(rec.X, rec.Y, rec.Width, rec.Height)).Bounds;

            int x = Math.Max(screen.Left, Math.Min(rec.X + rec.Width - w, screen.Right - w));
            int y = rec.Y + rec.Height + band + 4;
            if (y + h > screen.Bottom)
            {
                y = rec.Y - band - 4 - h;
                if (y < screen.Top) y = rec.Y + rec.Height - h - 8;
            }
            SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
        }

        private static Window MakeWindow(Int32Rect physical, bool clickThrough)
        {
            var window = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                ShowActivated = false, // never take focus from the app being recorded
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000,
            };
            window.SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                HwndSource.FromHwnd(hwnd)!.AddHook((IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
                {
                    if (msg == WM_DPICHANGED) handled = true; // keep the exact pixel placement
                    return IntPtr.Zero;
                });
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
                if (clickThrough) ex |= WS_EX_TRANSPARENT;
                SetWindowLong(hwnd, GWL_EXSTYLE, ex);
                // Keep our own frame and panel out of the video (Windows 10 2004+; older ones just ignore it).
                SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
                uint flags = SWP_NOACTIVATE | (window.SizeToContent == SizeToContent.Manual ? 0 : SWP_NOSIZE);
                SetWindowPos(hwnd, HWND_TOPMOST, physical.X, physical.Y, physical.Width, physical.Height, flags);
            };
            return window;
        }

        private const int WM_DPICHANGED = 0x02E0;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
        private const uint SWP_NOSIZE = 0x1, SWP_NOACTIVATE = 0x10;
        private static readonly IntPtr HWND_TOPMOST = new(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
