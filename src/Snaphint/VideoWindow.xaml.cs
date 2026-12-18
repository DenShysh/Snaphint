using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Snaphint
{
    /// <summary>
    /// Opens after a recording: plays the video in a loop, with Copy (the file), Save as and Delete,
    /// in the same frame as the screenshot editor but without the tool palette.
    /// </summary>
    public partial class VideoWindow : Window
    {
        private const double Chrome = 32 + 86; // video margins + floating bottom bar with the timeline, in DIPs

        private readonly string _path;
        private readonly int _pixelWidth, _pixelHeight;
        private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(40) }; // smooth timeline
        private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(1.6) };
        private bool _paused, _copying;

        /// <summary>Raised after the file went to the clipboard (the window closes itself).</summary>
        public event Action? Copied;

        public VideoWindow(string path, int pixelWidth, int pixelHeight)
        {
            InitializeComponent();
            _path = path;
            _pixelWidth = pixelWidth;
            _pixelHeight = pixelHeight;
            Title = "Snaphint · " + Path.GetFileNameWithoutExtension(path);
            FileLabel.Text = Path.GetFileName(path);
            UpdateInfo();

            PlaceOnScreen();
            _clock.Tick += (_, _) => UpdateInfo();
            _settle.Tick += (_, _) =>
            {
                _settle.Stop();
                // Pause() followed at once by a seek can be lost too, so repeat both.
                if (_paused) Player.Pause();
                Player.Position = TimeSpan.FromSeconds(_settleTarget);
            };
            _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
            PreviewKeyDown += OnKey;
            Loaded += (_, _) =>
            {
                Player.Source = new Uri(_path);
                Player.Play();
                _clock.Start();
            };
            Closed += (_, _) =>
            {
                _clock.Stop();
                _settle.Stop();
                Player.Close(); // releases the file, so it can be deleted or moved
            };
        }

        /// <summary>Video at 100% if it fits in 90% of the monitor under the mouse, centred there.</summary>
        private void PlaceOnScreen()
        {
            var cursor = Forms.Cursor.Position;
            var work = Forms.Screen.FromPoint(cursor).WorkingArea;
            double scale = GetMonitorScale(cursor);
            double primary = GetMonitorScale(new System.Drawing.Point(0, 0));

            double maxW = work.Width * 0.9 / scale, maxH = work.Height * 0.9 / scale;
            double w = _pixelWidth / scale + 32 + 16, h = _pixelHeight / scale + Chrome + 40; // + window frame
            double fit = Math.Min(1, Math.Min(maxW / w, maxH / h));
            Width = Math.Max(MinWidth, w * fit);
            Height = Math.Max(MinHeight, h * fit);
            Left = (work.Left + (work.Width - Width * scale) / 2) / primary;
            Top = (work.Top + (work.Height - Height * scale) / 2) / primary;
        }

        private void UpdateInfo()
        {
            InfoText.Text = $"{_pixelWidth} × {_pixelHeight} px";
            if (!Player.NaturalDuration.HasTimeSpan) return;
            var total = Player.NaturalDuration.TimeSpan;
            Seek.Maximum = total.TotalSeconds;
            DurationText.Text = FormatTime(total);
            if (_scrubbing) return; // the mouse drives the timeline
            Seek.Value = Compat.Clamp(Player.Position.TotalSeconds, 0, Seek.Maximum);
            PositionText.Text = FormatTime(Player.Position);
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
            if (ctrl && e.Key == Key.C) Copy();
            else if (ctrl && e.Key == Key.S) SaveAs();
            else if (e.Key == Key.Delete) Delete();
            else if (e.Key == Key.Space) TogglePause();
            else if (e.Key == Key.Left) Step(-1);
            else if (e.Key == Key.Right) Step(1);
            else if (e.Key == Key.Escape) Close();
            else return;
            e.Handled = true;
        }

        // ---------- Playback ----------

        private void Player_MediaOpened(object sender, RoutedEventArgs e) => UpdateInfo();

        private void Player_MediaEnded(object sender, RoutedEventArgs e)
        {
            Player.Position = TimeSpan.Zero;
            Player.Play();
        }

        private void Player_MediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            // Rare (e.g. Windows "N" editions without media components): the file is still saved and usable.
            ShowToast(Loc.S("Не вдалося відтворити відео тут, але файл збережено", "Couldn't play the video here, but the file is saved"));
        }

        private void Video_Click(object sender, MouseButtonEventArgs e) => TogglePause();

        private void TogglePause()
        {
            _paused = !_paused;
            if (_paused) Player.Pause();
            else Player.Play();
            PausedBadge.Visibility = _paused ? Visibility.Visible : Visibility.Collapsed;
            // The button shows what a click will do: play while paused, pause while playing.
            PlayPauseIcon.Text = _paused ? "\uE768" : "\uE769"; // Segoe Fluent Icons: Play / Pause
        }

        private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePause();

        // ---------- Timeline ----------

        private bool _scrubbing;

        /// <summary>
        /// Click on the timeline or drag along it: the video pauses and shows that moment; Play (or Space)
        /// goes on from there. MediaElement may drop a seek made right after Pause(), so every seek is
        /// applied once more when the requests stop (see SeekTo).
        /// </summary>
        private void Seek_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (!Player.NaturalDuration.HasTimeSpan) return;
            _scrubbing = true;
            _lastScrub = -1;
            if (!_paused) TogglePause();
            Seek.CaptureMouse();
            ScrubTo(e);
        }

        private void Seek_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!_scrubbing || e.LeftButton != MouseButtonState.Pressed) return;
            e.Handled = true;
            ScrubTo(e);
        }

        private void Seek_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_scrubbing) return;
            e.Handled = true;
            ScrubTo(e);
            Seek.ReleaseMouseCapture();
        }

        private void Seek_LostMouseCapture(object sender, MouseEventArgs e)
        {
            // LostMouseCapture bubbles up from the slider's parts too: only the slider's own counts.
            if (!ReferenceEquals(e.OriginalSource, Seek)) return;
            _scrubbing = false;
        }

        private double _lastScrub = -1;

        private void ScrubTo(MouseEventArgs e)
        {
            // Value under the mouse; the thumb centre travels from thumb/2 to width - thumb/2.
            if (Seek.Template.FindName("PART_Track", Seek) is not Track track || track.ActualWidth <= 0) return;
            double thumb = track.Thumb?.ActualWidth ?? 0;
            double usable = Math.Max(1, track.ActualWidth - thumb);
            double fraction = Compat.Clamp((e.GetPosition(track).X - thumb / 2) / usable, 0, 1);
            double seconds = fraction * Seek.Maximum;
            if (Math.Abs(seconds - _lastScrub) < 0.03) return; // same spot: don't restart the seek
            _lastScrub = seconds;
            SeekTo(seconds);
        }

        /// <summary>← and → step one second back or forward.</summary>
        private void Step(double seconds)
        {
            if (!Player.NaturalDuration.HasTimeSpan) return;
            SeekTo(Compat.Clamp(Player.Position.TotalSeconds + seconds, 0, Seek.Maximum));
        }

        private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(120) };
        private double _settleTarget;

        private void SeekTo(double seconds)
        {
            Seek.Value = seconds;
            Player.Position = TimeSpan.FromSeconds(seconds);
            // Apply it again once the requests stop: a seek issued while the player is still pausing gets lost.
            _settleTarget = seconds;
            _settle.Stop();
            _settle.Start();
            PositionText.Text = FormatTime(TimeSpan.FromSeconds(seconds));
        }

        private static string FormatTime(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 100}";

        // ---------- Bottom bar ----------

        private void Copy_Click(object sender, RoutedEventArgs e) => Copy();
        private void SaveAs_Click(object sender, RoutedEventArgs e) => SaveAs();
        private void Delete_Click(object sender, RoutedEventArgs e) => Delete();

        private void Copy()
        {
            if (_copying) return;
            _copying = true;
            var screen = Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            ClipboardHelper.SetFile(_path,
                succeeded: () =>
                {
                    // Like the editor: the job is done, get out of the way and say so briefly.
                    _copying = false;
                    Close();
                    Copied?.Invoke();
                    CopiedToast.Show(Loc.S("Відео скопійовано: вставте його через Ctrl+V", "Video copied: paste it with Ctrl+V"), screen);
                },
                failed: () =>
                {
                    _copying = false;
                    CopiedToast.Show(Loc.S("Буфер обміну зайнятий іншою програмою. Спробуйте ще раз.", "The clipboard is busy in another app. Try again."), screen, error: true);
                });
        }

        private void SaveAs()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = Loc.S("Зберегти відео", "Save video"),
                Filter = Loc.S("Відео MP4 (*.mp4)|*.mp4", "MP4 video (*.mp4)|*.mp4"),
                DefaultExt = ".mp4",
                FileName = Path.GetFileName(_path),
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                File.Copy(_path, dialog.FileName, overwrite: true);
                ShowToast(Loc.S("Збережено", "Saved"));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, Loc.S("Не вдалося зберегти:\n", "Couldn't save:\n") + ex.Message, "Snaphint",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Delete()
        {
            // No confirmation and no Recycle Bin (the owner's choice): the file is deleted for good.
            Player.Close(); // the player holds the file open
            try
            {
                Gallery.DeletePermanently(_path);
                CopiedToast.Show(Loc.S("Видалено", "Deleted"), Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle));
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, Loc.S("Не вдалося видалити:\n", "Couldn't delete:\n") + ex.Message, "Snaphint",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Player.Source = new Uri(_path);
                Player.Play();
            }
        }

        private void ShowToast(string text)
        {
            ToastText.Text = text;
            Toast.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        // ---------- Monitor scale ----------

        private static double GetMonitorScale(System.Drawing.Point point)
        {
            try
            {
                var monitor = MonitorFromPoint(new POINT { X = point.X, Y = point.Y }, 2 /* nearest */);
                if (GetDpiForMonitor(monitor, 0, out uint dpiX, out _) == 0 && dpiX > 0) return dpiX / 96.0;
            }
            catch
            {
                // Older Windows: fall through.
            }
            return 1.0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
    }
}
