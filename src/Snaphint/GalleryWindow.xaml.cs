using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Snaphint
{
    /// <summary>One screenshot card in the gallery grid.</summary>
    public sealed class GalleryItem : INotifyPropertyChanged
    {
        private ImageSource? _thumbnail;

        public GalleryItem(string path, long stamp, WindowInfo? window)
        {
            Path = path;
            Stamp = stamp;
            Name = System.IO.Path.GetFileNameWithoutExtension(path);
            IsVideo = Gallery.IsVideo(path);
            Window = window;
        }

        /// <summary>The windows the capture shows (1.9.0+), from the folder index; null for older files.</summary>
        public WindowInfo? Window { get; }

        public string Url => Window?.Url ?? "";
        public bool HasUrl => Url.Length > 0;

        /// <summary>The URL as shown on the card: without https:// and a trailing slash.</summary>
        public string UrlShort
        {
            get
            {
                var url = Url;
                foreach (var scheme in new[] { "https://", "http://" })
                    if (url.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) { url = url.Substring(scheme.Length); break; }
                if (url.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) url = url.Substring(4);
                return url.TrimEnd('/');
            }
        }

        /// <summary>Search matches the file name, the app, the window titles and the page URL.</summary>
        public bool Matches(string query)
        {
            if (Compat.ContainsIgnoreCase(Name, query)) return true;
            if (Window == null) return false;
            if (Compat.ContainsIgnoreCase(Window.App, query) || Compat.ContainsIgnoreCase(Window.Title, query)
                || Compat.ContainsIgnoreCase(Window.Url, query)) return true;
            foreach (var other in Window.Others)
                if (Compat.ContainsIgnoreCase(other, query)) return true;
            return false;
        }

        /// <summary>Card tooltip: the window title and the page URL, when known.</summary>
        public string? Details
        {
            get
            {
                if (Window == null) return null;
                var lines = new System.Collections.Generic.List<string>();
                var main = WindowInfo.Describe(Window.App, Window.Title);
                if (main.Length > 0) lines.Add(main);
                if (Window.Url.Length > 0) lines.Add(Window.Url);
                foreach (var other in Window.Others) lines.Add(other);
                return lines.Count == 0 ? null : string.Join("\n", lines);
            }
        }

        public string Path { get; }
        public string Name { get; }
        /// <summary>Last write time, so an edited screenshot gets a fresh thumbnail.</summary>
        public long Stamp { get; }
        public bool ThumbnailRequested { get; set; }
        public bool IsVideo { get; }

        /// <summary>Middle hover action: edit a screenshot, play a video.</summary>
        public string MainActionText => IsVideo ? Loc.S("Відтворити", "Play") : Loc.S("Редагувати", "Edit");
        /// <summary>Segoe Fluent Icons glyph: Play or Edit.</summary>
        public string MainActionGlyph => IsVideo ? "\uE768" : "\uE70F";

        public ImageSource? Thumbnail
        {
            get => _thumbnail;
            set
            {
                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>
    /// Grid of screenshot previews. Click a card to open it in the editor.
    /// Thumbnails load in the background, only for cards that are (nearly) visible.
    /// </summary>
    public partial class GalleryWindow : Window
    {
        private const int ThumbnailDecodeWidth = 600;
        private const double OpenCardWidth = 300;  // card width when the window opens
        private const double MinCardWidth = 260;   // cards never get narrower than this on resize
        private const double CardMargin = 14;      // 7 px on each side of a card
        private const double CardBorder = 12;      // 1 px border + 5 px inset of the thumbnail, each side
        private const double ScrollerPadding = 16; // 8 px on each side
        private const double ThumbAspect = 168.0 / 300.0;
        private System.Windows.Controls.Primitives.UniformGrid? _panel;

        private readonly Gallery _gallery;
        private readonly Action<string> _openInEditor;
        private readonly string _hotkeyText;
        private readonly ObservableCollection<GalleryItem> _shown = new();
        private List<GalleryItem> _all = new();

        // Thumbnails survive reloads; key = path + last write time.
        private static readonly ConcurrentDictionary<string, ImageSource> s_thumbCache = new();
        private readonly BlockingCollection<GalleryItem> _thumbQueue = new();
        private readonly CancellationTokenSource _closing = new();

        private readonly FileSystemWatcher? _watcher;
        private readonly DispatcherTimer _reloadTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
        private GalleryItem? _hovered;

        public GalleryWindow(Gallery gallery, Action<string> openInEditor, string hotkeyText)
        {
            Resources["ThumbHeight"] = OpenCardWidth * ThumbAspect;
            InitializeComponent();
            _gallery = gallery;
            _openInEditor = openInEditor;
            _hotkeyText = hotkeyText;
            Tiles.ItemsSource = _shown;

            UpdateSortArrow();
            Reload();
            // No visible jump: the window stays cloaked (invisible but laid out) until it has its final
            // size and position, and opens without the Windows animation.
            SourceInitialized += (_, _) =>
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                int on = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref on, sizeof(int));
                DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, ref on, sizeof(int));
            };
            ContentFade.PrepareHidden(this);
            ContentFade.EnableFadeOut(this, () => null);
            Loaded += (_, _) =>
            {
                FitWindow();
                Dispatcher.BeginInvoke(new Action(Reveal), DispatcherPriority.ContextIdle);
                var fallback = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                fallback.Tick += (_, _) => { fallback.Stop(); Reveal(); };
                fallback.Start();
            };
            // ViewportWidth is up to date only once the scroller reports the change.
            Scroller.ScrollChanged += (_, e) => { if (e.ViewportWidthChange != 0) UpdateColumns(); };

            Scroller.ScrollChanged += (_, _) => RequestVisibleThumbnails();
            SizeChanged += (_, _) => RequestVisibleThumbnails();
            PreviewKeyDown += OnPreviewKeyDown;
            _reloadTimer.Tick += (_, _) =>
            {
                _reloadTimer.Stop();
                Reload();
            };

            // Background thumbnail loader (one thread is plenty and keeps disk access calm).
            var worker = new Thread(LoadThumbnails) { IsBackground = true, Name = "Snaphint thumbnails" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();

            try
            {
                Directory.CreateDirectory(gallery.Folder);
                _watcher = new FileSystemWatcher(gallery.Folder, "*.*")
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                    EnableRaisingEvents = true,
                };
                FileSystemEventHandler changed = (_, _) => Dispatcher.BeginInvoke(new Action(ScheduleReload));
                _watcher.Created += changed;
                _watcher.Changed += changed;
                _watcher.Deleted += changed;
                _watcher.Renamed += (_, _) => Dispatcher.BeginInvoke(new Action(ScheduleReload));
            }
            catch
            {
                // No watcher (e.g. network folder without notifications): the gallery still works,
                // it just refreshes when the window is activated.
                Activated += (_, _) => Reload();
            }
        }

        /// <summary>
        /// Opening size: as many 300 px cards as fit in 92% of the monitor (5, else 4, else 3, …),
        /// with the window exactly that wide, 85% of the monitor high, centred on it.
        /// </summary>
        private void FitWindow()
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var work = Forms.Screen.FromHandle(hwnd).WorkingArea;
            double workW = work.Width / dpi.DpiScaleX, workH = work.Height / dpi.DpiScaleY;

            // Everything around the cards: window frame + scroller padding + vertical scrollbar.
            double gridNow = Scroller.ViewportWidth - ScrollerPadding;
            double chrome = ActualWidth - gridNow;

            double cardOuter = OpenCardWidth + CardBorder + CardMargin;
            int columns = 5;
            while (columns > 1 && columns * cardOuter + chrome > workW * 0.92) columns--;

            Width = columns * cardOuter + chrome;
            Height = Math.Max(MinHeight, workH * 0.85);
            Left = work.Left / dpi.DpiScaleX + (workW - Width) / 2;
            Top = work.Top / dpi.DpiScaleY + (workH - Height) / 2;
        }

        private void TilesPanel_Loaded(object sender, RoutedEventArgs e)
        {
            _panel = (System.Windows.Controls.Primitives.UniformGrid)sender;
            UpdateColumns();
        }

        /// <summary>Cards stretch to fill each row, so there is never an empty band on the right.</summary>
        private void UpdateColumns()
        {
            if (_panel == null || Scroller.ViewportWidth <= 0) return;
            double available = Scroller.ViewportWidth - ScrollerPadding;
            int columns = Math.Max(1, (int)(available / (MinCardWidth + CardBorder + CardMargin)));
            double cardWidth = available / columns - CardMargin - CardBorder;
            if (_panel.Columns != columns) _panel.Columns = columns;
            Resources["ThumbHeight"] = Math.Round(cardWidth * ThumbAspect);
            Dispatcher.BeginInvoke(new Action(RequestVisibleThumbnails), DispatcherPriority.Loaded);
        }
        private bool _revealed;

        private void Reveal()
        {
            if (_revealed) return;
            _revealed = true;
            int off = 0;
            DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(this).Handle, DWMWA_CLOAK, ref off, sizeof(int));
            ContentFade.FadeIn(this);
        }

        private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
        private const int DWMWA_CLOAK = 13;

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>Shows the gallery on top again (single instance is kept by the app).</summary>
        public void BringToFront()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
        }

        protected override void OnClosed(EventArgs e)
        {
            _closing.Cancel();
            _thumbQueue.CompleteAdding();
            _watcher?.Dispose();
            base.OnClosed(e);
        }

        // ---------- Data ----------

        private void ScheduleReload()
        {
            _reloadTimer.Stop();
            _reloadTimer.Start();
        }

        /// <summary>Re-reads the folder, keeping thumbnails that are still valid.</summary>
        private void Reload()
        {
            var old = _all.ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
            var windows = Gallery.ReadIndex(_gallery.Folder);
            var items = new List<GalleryItem>();
            foreach (var path in _gallery.ListWithVideos())
            {
                long stamp;
                try { stamp = File.GetLastWriteTimeUtc(path).Ticks; }
                catch { continue; }

                windows.TryGetValue(System.IO.Path.GetFileName(path), out var window);
                if (old.TryGetValue(path, out var existing) && existing.Stamp == stamp && ReferenceEquals(existing.Window, window))
                {
                    items.Add(existing);
                    continue;
                }
                var item = new GalleryItem(path, stamp, window);
                if (s_thumbCache.TryGetValue(CacheKey(item), out var cached))
                {
                    item.Thumbnail = cached;
                    item.ThumbnailRequested = true;
                }
                items.Add(item);
            }
            _all = items;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            var query = Search.Text.Trim();
            var filtered = string.IsNullOrEmpty(query)
                ? _all
                : _all.Where(i => i.Matches(query)).ToList();

            // Replace contents only when they changed, so scroll position is kept on refresh.
            if (!filtered.SequenceEqual(_shown))
            {
                _shown.Clear();
                foreach (var item in filtered) _shown.Add(item);
            }

            CountText.Text = Loc.S($"Знімків: {_shown.Count}", $"Screenshots: {_shown.Count}");
            if (_all.Count == 0)
            {
                EmptyText.Text = Loc.S($"Тут з'являться ваші знімки. Натисніть {_hotkeyText}", $"Your screenshots will appear here. Press {_hotkeyText}");
                EmptyText.Visibility = Visibility.Visible;
            }
            else if (_shown.Count == 0)
            {
                EmptyText.Text = Loc.S("Нічого не знайдено", "Nothing found");
                EmptyText.Visibility = Visibility.Visible;
            }
            else
            {
                EmptyText.Visibility = Visibility.Collapsed;
            }

            Dispatcher.BeginInvoke(new Action(RequestVisibleThumbnails), DispatcherPriority.Loaded);
        }

        // ---------- Thumbnails ----------

        private static string CacheKey(GalleryItem item) => item.Path + "|" + item.Stamp;

        /// <summary>Queues thumbnails for cards in or near the visible part of the grid.</summary>
        private void RequestVisibleThumbnails()
        {
            if (_shown.Count == 0) return;
            if (Tiles.ItemContainerGenerator.ContainerFromIndex(0) is not FrameworkElement first || first.ActualWidth <= 0)
                return;

            // All cards have the same size, so the visible range follows from the scroll offset.
            double tileW = first.ActualWidth + 12; // + margins
            double tileH = first.ActualHeight + 12;
            int columns = _panel?.Columns > 0 ? _panel.Columns : Math.Max(1, (int)((Scroller.ViewportWidth - 16) / tileW));
            int firstRow = Math.Max(0, (int)(Scroller.VerticalOffset / tileH) - 1);
            int lastRow = (int)((Scroller.VerticalOffset + Scroller.ViewportHeight) / tileH) + 2;

            int from = firstRow * columns;
            int to = Math.Min(_shown.Count - 1, (lastRow + 1) * columns - 1);
            for (int i = from; i <= to; i++)
            {
                var item = _shown[i];
                if (item.ThumbnailRequested) continue;
                item.ThumbnailRequested = true;
                _thumbQueue.Add(item);
            }
        }

        private void LoadThumbnails()
        {
            try
            {
                foreach (var item in _thumbQueue.GetConsumingEnumerable(_closing.Token))
                {
                    var key = CacheKey(item);
                    if (!s_thumbCache.TryGetValue(key, out var thumb))
                    {
                        if (item.IsVideo)
                        {
                            // Windows' own video thumbnail; a just-saved file may need a moment.
                            var frame = ShellThumbnail.Get(item.Path, ThumbnailDecodeWidth);
                            if (frame == null)
                            {
                                Thread.Sleep(400);
                                frame = ShellThumbnail.Get(item.Path, ThumbnailDecodeWidth);
                            }
                            if (frame == null) continue;
                            thumb = frame;
                            s_thumbCache[key] = thumb;
                        }
                        else try
                        {
                            var image = new BitmapImage();
                            image.BeginInit();
                            image.CacheOption = BitmapCacheOption.OnLoad;
                            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                            image.DecodePixelWidth = ThumbnailDecodeWidth;
                            image.UriSource = new Uri(item.Path);
                            image.EndInit();
                            image.Freeze();
                            thumb = image;
                            s_thumbCache[key] = thumb;
                        }
                        catch
                        {
                            continue; // unreadable or deleted meanwhile
                        }
                    }
                    var ready = thumb;
                    Dispatcher.BeginInvoke(new Action(() => item.Thumbnail = ready));
                }
            }
            catch (OperationCanceledException)
            {
                // Window closed.
            }
        }

        // ---------- Actions ----------

        private void Tile_Click(object sender, RoutedEventArgs e)
        {
            if (((FrameworkElement)sender).DataContext is GalleryItem item) OpenItem(item);
        }

        /// <summary>A screenshot opens in the editor, a video in the default player.</summary>
        private void OpenItem(GalleryItem item)
        {
            if (!item.IsVideo)
            {
                _openInEditor(item.Path);
                return;
            }
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.Path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, Loc.S("Не вдалося відкрити відео:\n", "Couldn't open the video:\n") + ex.Message, "Snaphint",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // Hover actions. Each marks the click handled so it does not also reach the card (Tile_Click).
        private void CopyAction_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (((FrameworkElement)sender).DataContext is GalleryItem item) Copy(item);
        }

        private void CopyLinkAction_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (((FrameworkElement)sender).DataContext is GalleryItem item) CopyLink(item);
        }

        private void CopyLinkItem_Click(object sender, RoutedEventArgs e)
        {
            if (((FrameworkElement)sender).DataContext is GalleryItem item) CopyLink(item);
        }

        /// <summary>Copies the page URL the screenshot was taken on (browser windows only).</summary>
        private void CopyLink(GalleryItem item)
        {
            if (!item.HasUrl) return;
            var screen = Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            ClipboardHelper.SetText(item.Url,
                () => CopiedToast.Show(Loc.S("Лінк скопійовано", "Link copied"), screen),
                () => CopiedToast.Show(Loc.S("Буфер обміну зайнятий іншою програмою. Спробуйте ще раз.", "The clipboard is busy in another app. Try again."), screen, error: true));
        }

        private void DeleteAction_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (((FrameworkElement)sender).DataContext is GalleryItem item) Delete(item);
        }

        private void EditAction_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (((FrameworkElement)sender).DataContext is GalleryItem item) OpenItem(item);
        }

        /// <summary>Opens File Explorer with the screenshot selected.</summary>
        private void ShowAction_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (((FrameworkElement)sender).DataContext is not GalleryItem item) return;
            try
            {
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{item.Path}\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, Loc.S("Не вдалося відкрити провідник:\n", "Couldn't open File Explorer:\n") + ex.Message, "Snaphint",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Tile_MouseEnter(object sender, MouseEventArgs e) =>
            _hovered = ((FrameworkElement)sender).DataContext as GalleryItem;

        private void Tile_MouseLeave(object sender, MouseEventArgs e)
        {
            if (ReferenceEquals(_hovered, ((FrameworkElement)sender).DataContext)) _hovered = null;
        }

        private void CopyItem_Click(object sender, RoutedEventArgs e)
        {
            if (((FrameworkElement)sender).DataContext is GalleryItem item) Copy(item);
        }

        private void DeleteItem_Click(object sender, RoutedEventArgs e)
        {
            if (((FrameworkElement)sender).DataContext is GalleryItem item) Delete(item);
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete && _hovered != null && !Search.IsKeyboardFocusWithin)
            {
                Delete(_hovered);
                e.Handled = true;
            }
        }

        private bool _copying;

        private void Copy(GalleryItem item)
        {
            if (_copying) return;
            var screen = Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            if (item.IsVideo)
            {
                // The file itself goes on the clipboard: Ctrl+V attaches it in Jira, Slack, Teams, Explorer.
                _copying = true;
                ClipboardHelper.SetFile(item.Path,
                    succeeded: () =>
                    {
                        _copying = false;
                        Close();
                        CopiedToast.Show(Loc.S("Відео скопійовано: вставте його через Ctrl+V", "Video copied: paste it with Ctrl+V"), screen);
                    },
                    failed: () =>
                    {
                        _copying = false;
                        CopiedToast.Show(Loc.S("Буфер обміну зайнятий іншою програмою. Спробуйте ще раз.", "The clipboard is busy in another app. Try again."), screen, error: true);
                    });
                return;
            }
            BitmapSource image;
            try
            {
                image = Gallery.Load(item.Path);
            }
            catch (Exception ex)
            {
                CopiedToast.Show(Loc.S("Не вдалося відкрити знімок: ", "Couldn't open the screenshot: ") + ex.Message, screen, error: true);
                return;
            }
            _copying = true;
            ClipboardHelper.SetImage(image,
                succeeded: () =>
                {
                    // Copied: close the gallery, like the editor does, and confirm briefly.
                    _copying = false;
                    Close();
                    CopiedToast.Show(Loc.S("Знімок скопійовано", "Screenshot copied"), screen);
                },
                failed: () =>
                {
                    _copying = false;
                    CopiedToast.Show(Loc.S("Буфер обміну зайнятий іншою програмою. Спробуйте ще раз.", "The clipboard is busy in another app. Try again."), screen, error: true);
                });
        }

        private void Delete(GalleryItem item)
        {
            // No confirmation and no Recycle Bin (the owner's choice): the file is deleted for good.
            try
            {
                Gallery.DeletePermanently(item.Path);
                CopiedToast.Show(Loc.S("Видалено", "Deleted"), Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, Loc.S("Не вдалося видалити:\n", "Couldn't delete:\n") + ex.Message, "Snaphint",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            Reload();
        }

        private void Search_TextChanged(object sender, TextChangedEventArgs e)
        {
            SearchHint.Visibility = string.IsNullOrEmpty(Search.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (IsLoaded) ApplyFilter();
        }

        private void Sort_Click(object sender, RoutedEventArgs e)
        {
            _gallery.OldestFirst = !_gallery.OldestFirst;
            UpdateSortArrow();
            Reload();
            Scroller.ScrollToTop();
        }

        private void UpdateSortArrow()
        {
            // Arrow down = newest first (default), up = oldest first.
            SortArrow.Text = _gallery.OldestFirst ? "\uE74A" : "\uE74B";
            SortArrow.ToolTip = _gallery.OldestFirst ? Loc.S("Спочатку старіші", "Oldest first") : Loc.S("Спочатку новіші", "Newest first");
        }

        /// <summary>The magnifier turns into × while the field has text and is hovered.</summary>
        private void ClearSearch_Click(object sender, RoutedEventArgs e)
        {
            Search.Clear();
            Search.Focus();
        }
    }
}
