using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Snaphint
{
    public enum EditorTool { Arrow, Rectangle, Blur, Text }

    /// <summary>
    /// Shows one screenshot of the gallery and lets the user mark it up.
    /// Shapes are kept in image-pixel coordinates; the view is only scaled for display.
    /// Changes are written back to the PNG when leaving the item, copying or closing.
    /// </summary>
    public partial class EditorWindow : Window
    {
        // Remembered for the whole session, so the next screenshot starts with the same choice.
        private static EditorTool s_tool = EditorTool.Rectangle;

        // Tool options, also remembered for the session.
        private static Color s_color = Color.FromRgb(0xE8, 0x3E, 0x3E); // rectangle and arrow
        private static bool s_blurBrush;                                  // false = rectangle, true = round brush
        private static bool s_oval;                                       // rectangle tool draws ovals
        private static bool s_line;                                       // arrow tool draws plain lines
        private const double LineThickness = 4;
        private static double s_textSize = AnnotationRenderer.BubbleFontSize;

        private const double BrushDiameter = 24;  // image pixels
        private const double BrushStep = 2;       // a new stroke point once the mouse moved this far
        private const double RectThickness = 3;
        private const double MinArrowLength = 6;

        private const double MinDrag = 3;
        private const double SurfaceMarginY = 16;

        private readonly Gallery _gallery;
        private readonly List<Annotation> _items = new();
        private readonly Stack<List<Annotation>> _redo = new();
        private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };

        private AnnotationRenderer? _renderer;
        private BitmapSource? _image;
        private string? _path;
        private List<string> _files = new();
        private bool _dirty;
        private bool _galleryMode;
        private bool _sizing;
        private Forms.Screen? _screen;
        private double _screenScale = 1;
        private Window? _palette;

        private const double PaletteShadow = 12;   // PaletteCard margin, room for its shadow
        private const double PaletteOverlap = 2;   // card tucks this far under the editor edge
        private const double PaletteTop = 50;      // card top below the editor top
        private const double PaletteCardWidth = 98; // palette + options column, for centring
        private Point? _dragStart;
        private List<Point>? _stroke;  // blur brush stroke being painted

        /// <param name="galleryMode">True when opened from the gallery: shows the navigation.
        /// False for a fresh capture: only Copy / Save as / Delete.</param>
        public EditorWindow(Gallery gallery, string path, bool galleryMode)
        {
            _galleryMode = galleryMode;
            InitializeComponent();
            _gallery = gallery;
            CreatePalette();
            Layer.Items = _items;

            RestoreChoices();

            _toastTimer.Tick += (_, _) =>
            {
                _toastTimer.Stop();
                Toast.Visibility = Visibility.Collapsed;
            };

            Open(path);
            SizeToImage();

            DpiChanged += (_, _) => UpdateFit();
            ContentRendered += (_, _) => BringToFront();
            PreviewKeyDown += OnPreviewKeyDown;
        }

        /// <summary>Raised after a successful copy; the argument says whether the editor was in gallery mode.</summary>
        public event Action<bool>? Copied;

        /// <summary>Path of the screenshot being shown.</summary>
        public string? CurrentPath => _path;

        /// <summary>The current screenshot with all annotations at its original pixel size.</summary>
        public BitmapSource Render() => _renderer!.Render(_items);

        /// <summary>Shows a new capture (or any gallery file) in this window.</summary>
        public void ShowFile(string path, bool galleryMode)
        {
            SaveIfDirty();
            _galleryMode = galleryMode;
            Open(path);
            BringToFront();
        }

        // ---------- Gallery ----------

        private void Open(string path)
        {
            CommitBubble();
            CancelDrag();
            _files = _gallery.List();

            BitmapSource image;
            try
            {
                image = Gallery.Load(path);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, Loc.S("Не вдалося відкрити знімок:\n", "Couldn't open the screenshot:\n") + ex.Message, "Snaphint",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            _path = path;
            _image = image;
            _renderer = new AnnotationRenderer(image);
            _items.Clear();
            _undo.Clear();
            _redo.Clear();
            _dirty = false;

            Picture.Source = image;
            Surface.Width = image.PixelWidth;
            Surface.Height = image.PixelHeight;
            Layer.Renderer = _renderer;
            Layer.Preview = null;
            Layer.InvalidateVisual();

            UpdateFit();
            UpdateGalleryControls();
            UpdateUndoButtons();
        }

        // All files live in one folder, so compare names (paths may differ in 8.3 vs long form).
        private int CurrentIndex => _path == null ? -1 : _files.FindIndex(f =>
            string.Equals(System.IO.Path.GetFileName(f), System.IO.Path.GetFileName(_path), StringComparison.OrdinalIgnoreCase));

        private void Navigate(int delta)
        {
            if (!_galleryMode) return;
            SaveIfDirty();
            _files = _gallery.List();
            int index = CurrentIndex;
            if (index < 0) index = 0;
            int target = index + delta;
            if (target < 0 || target >= _files.Count) return;
            Open(_files[target]);
        }

        private void UpdateGalleryControls()
        {
            NavPanel.Visibility = _galleryMode ? Visibility.Visible : Visibility.Collapsed;
            int index = CurrentIndex;
            Position.Text = index >= 0 ? Loc.S($"{index + 1} з {_files.Count}", $"{index + 1} of {_files.Count}") : Loc.S($"– з {_files.Count}", $"– of {_files.Count}");
            PrevButton.IsEnabled = index > 0;
            NextButton.IsEnabled = index >= 0 && index < _files.Count - 1;
            FileLabel.Text = _path == null ? "" : System.IO.Path.GetFileName(_path);
            Title = _path == null ? "Snaphint" : $"Snaphint · {System.IO.Path.GetFileNameWithoutExtension(_path)}";
        }

        /// <summary>Writes the marked-up image back to its file if anything changed.</summary>
        private bool SaveIfDirty()
        {
            CommitBubble();
            if (!_dirty || _path == null || _renderer == null) return true;
            try
            {
                Gallery.SavePng(Render(), _path);
                _dirty = false;
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, Loc.S("Не вдалося зберегти зміни:\n", "Couldn't save changes:\n") + ex.Message, "Snaphint",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            SaveIfDirty();
            base.OnClosing(e);
        }

        // ---------- Bottom bar ----------

        private bool _copying;

        private void Copy()
        {
            if (_renderer == null || _copying) return;
            SaveIfDirty();
            _copying = true;
            var screen = Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            ClipboardHelper.SetImage(Render(),
                succeeded: () =>
                {
                    // Copied: the job is done, get out of the way and say so briefly.
                    _copying = false;
                    bool fromGallery = _galleryMode;
                    Close();
                    Copied?.Invoke(fromGallery);
                    CopiedToast.Show(Loc.S("Знімок скопійовано", "Screenshot copied"), screen);
                },
                failed: () =>
                {
                    _copying = false;
                    CopiedToast.Show(Loc.S("Буфер обміну зайнятий іншою програмою. Спробуйте ще раз.", "The clipboard is busy in another app. Try again."), screen, error: true);
                });
        }

        private void SaveAs()
        {
            if (_renderer == null || _path == null) return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = Loc.S("Зберегти знімок", "Save screenshot"),
                Filter = Loc.S("Зображення PNG (*.png)|*.png", "PNG image (*.png)|*.png"),
                DefaultExt = ".png",
                FileName = System.IO.Path.GetFileName(_path),
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                Gallery.SavePng(Render(), dialog.FileName);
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
            if (_path == null) return;
            // No confirmation and no Recycle Bin (the owner's choice): the file is deleted for good.

            int index = Math.Max(CurrentIndex, 0);
            try
            {
                Gallery.DeletePermanently(_path);
                CopiedToast.Show(Loc.S("Видалено", "Deleted"), Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, Loc.S("Не вдалося видалити:\n", "Couldn't delete:\n") + ex.Message, "Snaphint",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            _dirty = false;
            _path = null;
            _files = _gallery.List();
            if (_files.Count == 0)
            {
                Close();
                return;
            }
            Open(_files[Math.Min(index, _files.Count - 1)]);
        }

        private void ShowToast(string text)
        {
            ToastText.Text = text;
            Toast.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void Copy_Click(object sender, RoutedEventArgs e) => Copy();
        private void SaveAs_Click(object sender, RoutedEventArgs e) => SaveAs();
        private void Delete_Click(object sender, RoutedEventArgs e) => Delete();
        private void Prev_Click(object sender, RoutedEventArgs e) => Navigate(-1);
        private void Next_Click(object sender, RoutedEventArgs e) => Navigate(+1);

        // ---------- Layout ----------

        /// <summary>
        /// Sizes the window to its content with the image at 100%, capped at 90% of the work area
        /// of the monitor under the mouse, then centres it there. If the cap cuts in, UpdateFit scales the image down.
        /// </summary>
        private void SizeToImage()
        {
            var cursor = Forms.Cursor.Position;
            _screen = Forms.Screen.FromPoint(cursor);
            _screenScale = GetMonitorScale(cursor);

            MaxWidth = _screen.WorkingArea.Width * 0.9 / _screenScale;
            MaxHeight = _screen.WorkingArea.Height * 0.9 / _screenScale;
            _sizing = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            CentreOnScreen(MinWidth, MinHeight);

            Loaded += (_, _) =>
            {
                // Content size is known now: freeze it, lift the cap so the user can resize freely.
                double w = ActualWidth, h = ActualHeight;
                SizeToContent = SizeToContent.Manual;
                Width = w;
                Height = h;
                MaxWidth = double.PositiveInfinity;
                MaxHeight = double.PositiveInfinity;
                _sizing = false;
                CentreOnScreen(w, h);
                UpdateFit();
            };
        }

        private void CentreOnScreen(double width, double height)
        {
            if (_screen == null) return;
            // WPF positions are in DIPs of the primary monitor's scale.
            double primaryScale = GetMonitorScale(new System.Drawing.Point(0, 0));
            var wa = _screen.WorkingArea;
            // Centre editor + palette together; the palette sticks out on the left.
            Left = (wa.Left + (wa.Width - width * _screenScale) / 2) / primaryScale + PaletteCardWidth / 2;
            Top = (wa.Top + (wa.Height - height * _screenScale) / 2) / primaryScale;
        }
        // ---------- Tool palette window ----------

        /// <summary>
        /// The tool palette lives in its own borderless window attached to the editor's left edge,
        /// so it never covers the screenshot. It never takes focus, so shortcuts keep working.
        /// </summary>
        private void CreatePalette()
        {
            ((Panel)PaletteRoot.Parent).Children.Remove(PaletteRoot);

            _palette = new Window
            {
                Title = "Snaphint",
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                ShowActivated = false,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                Content = PaletteRoot,
            };
            _palette.SourceInitialized += (_, _) =>
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(_palette).Handle;
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
                PrepareHidden(hwnd);
            };
            _palette.SizeChanged += (_, _) => PositionPalette();
            _palette.Loaded += (_, _) => PlaceSideCards();

            // Editor and palette appear together: both start cloaked (invisible but laid out and painted),
            // and are uncloaked in the same moment once both have rendered their first frame.
            SourceInitialized += (_, _) =>
            {
                PrepareHidden(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            };
            ContentFade.PrepareHidden(this, _palette);
            ContentFade.EnableFadeOut(this, () => _palette);
            ContentRendered += (_, _) =>
            {
                _palette.Owner = this;
                _palette.Show();
                PositionPalette();
                // ContextIdle runs after the palette's layout and render pass.
                Dispatcher.BeginInvoke(new Action(RevealTogether), DispatcherPriority.ContextIdle);

                // Safety net: never leave the editor invisible.
                var fallback = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                fallback.Tick += (_, _) => { fallback.Stop(); RevealTogether(); };
                fallback.Start();
            };
            LocationChanged += (_, _) => PositionPalette();
            SizeChanged += (_, _) => PositionPalette();
            StateChanged += (_, _) => PositionPalette();
        }

        private bool _revealed;

        /// <summary>No open/close animation (it would run on the editor but not on the palette) and start cloaked.</summary>
        private static void PrepareHidden(IntPtr hwnd)
        {
            int on = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref on, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, ref on, sizeof(int));
        }

        private void RevealTogether()
        {
            if (_revealed) return;
            _revealed = true;
            int off = 0;
            var editor = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var palette = _palette == null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(_palette).Handle;
            PositionPalette();
            if (palette != IntPtr.Zero) DwmSetWindowAttribute(palette, DWMWA_CLOAK, ref off, sizeof(int));
            if (editor != IntPtr.Zero) DwmSetWindowAttribute(editor, DWMWA_CLOAK, ref off, sizeof(int));
            ContentFade.FadeIn(this, _palette); // contents and palette fade in together
        }

        /// <summary>
        /// Puts the palette outside the editor's left edge with the options column further out
        /// (right edge with the options on the right if no room, inside if maximized).
        /// </summary>
        private void PositionPalette()
        {
            if (_palette == null || !_palette.IsLoaded || WindowState == WindowState.Minimized) return;
            var editor = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var palette = new System.Windows.Interop.WindowInteropHelper(_palette).Handle;
            if (editor == IntPtr.Zero || palette == IntPtr.Zero) return;

            // Visible frame in device pixels (Window.Left includes the invisible resize border).
            if (DwmGetWindowAttribute(editor, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT frame, Marshal.SizeOf<RECT>()) != 0)
                GetWindowRect(editor, out frame);

            var dpi = VisualTreeHelper.GetDpi(this);
            double s = dpi.DpiScaleX;
            // Positions inside the palette window (its content sits at its left; the window can be wider
            // than the content because of Windows' minimum window width). Both cards have a shadow margin
            // and sit OptionsGap apart.
            double cardW = PaletteCard.ActualWidth, optW = SideColumn.ActualWidth;
            double outerW = PaletteShadow + optW + OptionsGap + cardW;      // left edge of the first card to right edge of the second
            var work = Forms.Screen.FromHandle(editor).WorkingArea;

            // Left of the editor: [options][palette], the palette's right edge on the editor's left edge.
            bool optionsLeft = true;
            double x = frame.Left + PaletteOverlap * s - outerW * s;
            if (x + PaletteShadow * s < work.Left)
            {
                // No room: right of the editor, [palette][options].
                optionsLeft = false;
                x = frame.Right - PaletteOverlap * s - PaletteShadow * s;
                if (x + outerW * s > work.Right)
                    x = frame.Left + 8 * s - PaletteShadow * s;             // no room either side (maximized): inside
            }
            SetOptionsSide(optionsLeft);
            double y = frame.Top + PaletteTop * s - PaletteShadow * s;

            SetWindowPos(palette, IntPtr.Zero, (int)Math.Round(x), (int)Math.Round(y), 0, 0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }

        private const double OptionsGap = 6; // between the options card and the palette card

        /// <summary>Options column on the outer side of the palette: left of it, or right of it.</summary>
        private void SetOptionsSide(bool left)
        {
            int optionsCol = left ? 0 : 1;
            if (Grid.GetColumn(SideColumn) == optionsCol) return;
            Grid.SetColumn(SideColumn, optionsCol);
            Grid.SetColumn(PaletteCard, 1 - optionsCol);
            double m = PaletteShadow, overlap = OptionsGap - PaletteShadow; // negative margin pulls the cards together
            SideColumn.Margin = left ? new Thickness(m, m, overlap, m) : new Thickness(overlap, m, m, m);
        }

        private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateFit();

        /// <summary>Shows the image 1:1 in physical pixels, or smaller if it does not fit.</summary>
        private void UpdateFit()
        {
            if (_image == null) return;
            var dpi = VisualTreeHelper.GetDpi(this);
            double imgW = _image.PixelWidth / dpi.DpiScaleX;
            double imgH = _image.PixelHeight / dpi.DpiScaleY;

            double fit = 1;
            if (!_sizing && Viewport.ActualWidth > 0 && Viewport.ActualHeight > 0)
            {
                double availW = Math.Max(50, Viewport.ActualWidth - 2 * SurfaceMarginY);
                double availH = Math.Max(50, Viewport.ActualHeight - 2 * SurfaceMarginY);
                fit = Math.Min(1, Math.Min(availW / imgW, availH / imgH));
            }

            Surface.LayoutTransform = new ScaleTransform(fit / dpi.DpiScaleX, fit / dpi.DpiScaleY);
            var text = $"{_image.PixelWidth} × {_image.PixelHeight} px";
            if (fit < 0.999) text += $" · {Math.Round(fit * 100)}%";
            ZoomText.Text = text;
        }

        private void BringToFront()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Topmost = true;
            Topmost = false;
            Activate();
            Focus();
        }

        // ---------- Tools ----------

        private void RestoreChoices()
        {
            // Options first: checking a swatch/option runs its handler, which writes the same value back.
            var color = s_color;
            foreach (RadioButton swatch in ColorOptions.Children)
                if (swatch.Tag is string tag && (Color)ColorConverter.ConvertFromString(tag) == color) swatch.IsChecked = true;
            if (!HasCheckedSwatch()) ColorRed.IsChecked = true;
            foreach (RadioButton swatch in ColorOptions.Children)
                swatch.Click += (_, _) => ShowColorCard(false); // also when the chosen colour is clicked again
            ColorDot.Fill = new SolidColorBrush(s_color);

            (s_oval ? OvalShapeOption : RectShapeOption).IsChecked = true;
            (s_line ? LineShapeOption : ArrowShapeOption).IsChecked = true;
            (s_blurBrush ? BlurBrushOption : BlurRectOption).IsChecked = true;
            (s_textSize <= 12 ? TextSmall : s_textSize >= 22 ? TextLarge : TextMedium).IsChecked = true;

            SelectTool(s_tool);
            UpdateOptions();
        }

        private bool HasCheckedSwatch()
        {
            foreach (RadioButton swatch in ColorOptions.Children)
                if (swatch.IsChecked == true) return true;
            return false;
        }

        /// <summary>Shows the options of the selected tool in the side column.</summary>
        private void UpdateOptions()
        {
            if (OptionsPanel == null) return;
            RectOptions.Visibility = s_tool == EditorTool.Rectangle ? Visibility.Visible : Visibility.Collapsed;
            ArrowOptions.Visibility = s_tool == EditorTool.Arrow ? Visibility.Visible : Visibility.Collapsed;
            BlurOptions.Visibility = s_tool == EditorTool.Blur ? Visibility.Visible : Visibility.Collapsed;
            TextOptions.Visibility = s_tool == EditorTool.Text ? Visibility.Visible : Visibility.Collapsed;
            UpdateBrushCursor(null);
            PlaceSideCards();
        }

        // The colour applies to rectangles, ovals, arrows, lines and the text bubble's outline; blur ignores it.
        private void Color_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is not RadioButton { Tag: string tag }) return;
            s_color = (Color)ColorConverter.ConvertFromString(tag);
            ColorDot.Fill = new SolidColorBrush(s_color);

            // While typing, the bubble being typed into takes the new colour right away.
            if (_editIndex >= 0 && _items[_editIndex] is TextAnnotation b && b.Border != s_color)
            {
                b = b with { Border = s_color };
                _items[_editIndex] = b;
                Layer.Editing = b;
                Layer.InvalidateVisual();
            }
        }

        /// <summary>The palette icons show the chosen option of each tool.</summary>
        private void UpdateToolIcons()
        {
            if (OvalIcon == null) return;
            RectIcon.Visibility = s_oval ? Visibility.Collapsed : Visibility.Visible;
            OvalIcon.Visibility = s_oval ? Visibility.Visible : Visibility.Collapsed;
            ArrowIcon.Visibility = s_line ? Visibility.Collapsed : Visibility.Visible;
            LineIcon.Visibility = s_line ? Visibility.Visible : Visibility.Collapsed;
            BlurIcon.Text = s_blurBrush ? "" : "";
        }

        private void ColorButton_Click(object sender, RoutedEventArgs e) =>
            ShowColorCard(ColorCard.Visibility != Visibility.Visible);

        private void ShowColorCard(bool show)
        {
            ColorCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            PlaceSideCards();
        }

        /// <summary>
        /// Lines the side cards up with their buttons: the options card's top with the active tool's top,
        /// the colour card's top with the colour button's top (pushed down if it would overlap the options).
        /// </summary>
        private void PlaceSideCards()
        {
            if (_palette == null || !_palette.IsLoaded) return;
            PaletteRoot.UpdateLayout();
            var tool = s_tool switch
            {
                EditorTool.Rectangle => RectTool,
                EditorTool.Blur => BlurTool,
                EditorTool.Text => TextTool,
                _ => ArrowTool,
            };
            // The owner's layout: rectangle options hang down from the tool (top-aligned), arrow and text
            // options are centred on it, blur options sit above its bottom edge (bottom-aligned), so none
            // reach the colour card. The cards have the palette's padding, so rows line up with buttons.
            double pad = PaletteCard.Padding.Top;
            double toolTop = tool.TranslatePoint(new Point(0, 0), PaletteCard).Y;
            double optionsTop = s_tool switch
            {
                EditorTool.Rectangle => toolTop - pad,
                EditorTool.Blur => toolTop + tool.ActualHeight + pad - OptionsCard.ActualHeight,
                _ => toolTop + tool.ActualHeight / 2 - OptionsCard.ActualHeight / 2,
            };
            OptionsCard.Margin = new Thickness(0, Math.Max(0, optionsTop), 0, 0);

            // The colour card never moves: its top lines up with the colour button's top.
            double colorTop = ColorButton.TranslatePoint(new Point(0, 0), PaletteCard).Y - pad;
            ColorCard.Margin = new Thickness(0, Math.Max(0, colorTop), 0, 0);
        }

        private void RectShape_Checked(object sender, RoutedEventArgs e) { s_oval = sender == OvalShapeOption; UpdateToolIcons(); }

        private void ArrowShape_Checked(object sender, RoutedEventArgs e) { s_line = sender == LineShapeOption; UpdateToolIcons(); }

        private void BlurMode_Checked(object sender, RoutedEventArgs e)
        {
            s_blurBrush = sender == BlurBrushOption;
            UpdateToolIcons();
            UpdateBrushCursor(null);
        }

        private void TextSize_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is not RadioButton { Tag: string tag }) return;
            s_textSize = double.Parse(tag, System.Globalization.CultureInfo.InvariantCulture);

            // While typing, the bubble being typed into takes the new size right away.
            if (_editIndex >= 0 && _items[_editIndex] is TextAnnotation b && b.FontSize != s_textSize)
            {
                b = b with { FontSize = s_textSize };
                _items[_editIndex] = b;
                ApplyEditorFont(b);
                Layer.Editing = b;
                Layer.InvalidateVisual();
            }
        }

        private bool BrushActive => s_tool == EditorTool.Blur && s_blurBrush;

        /// <summary>Shows the brush outline at <paramref name="p"/> (image pixels), or hides it.</summary>
        private void UpdateBrushCursor(Point? p)
        {
            if (Layer == null) return;
            var next = BrushActive ? p : null;
            if (Layer.BrushCursor == next) return;
            Layer.BrushCursor = next;
            Layer.BrushDiameter = BrushDiameter;
            Layer.InvalidateVisual();
        }

        private void Layer_MouseLeave(object sender, MouseEventArgs e)
        {
            if (_stroke == null) UpdateBrushCursor(null);
        }

        private void SelectTool(EditorTool tool)
        {
            (tool switch
            {
                EditorTool.Rectangle => RectTool,
                EditorTool.Blur => BlurTool,
                EditorTool.Text => TextTool,
                _ => ArrowTool,
            }).IsChecked = true;
        }

        private void Tool_Checked(object sender, RoutedEventArgs e)
        {
            if (sender == RectTool) s_tool = EditorTool.Rectangle;
            else if (sender == BlurTool) s_tool = EditorTool.Blur;
            else if (sender == TextTool) s_tool = EditorTool.Text;
            else s_tool = EditorTool.Arrow;
            UpdateOptions();
        }

        private void Undo_Click(object sender, RoutedEventArgs e) => Undo();
        private void Redo_Click(object sender, RoutedEventArgs e) => Redo();

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            // While typing in a bubble, keys belong to the text (the text box handles Esc / Ctrl+Enter itself).
            if (_editIndex >= 0) return;

            var mods = Keyboard.Modifiers;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (mods == ModifierKeys.Control)
            {
                switch (key)
                {
                    case Key.Z: Undo(); break;
                    case Key.Y: Redo(); break;
                    case Key.C: Copy(); break;
                    case Key.S: SaveAs(); break;
                    default: return;
                }
                e.Handled = true;
                return;
            }
            if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Z)
            {
                Redo();
                e.Handled = true;
                return;
            }
            if (mods != ModifierKeys.None) return;

            switch (key)
            {
                case Key.A: SelectTool(EditorTool.Arrow); break;
                case Key.R: SelectTool(EditorTool.Rectangle); break;
                case Key.B: SelectTool(EditorTool.Blur); break;
                case Key.T: SelectTool(EditorTool.Text); break;
                case Key.Left when _dragStart == null && _galleryMode: Navigate(-1); break;
                case Key.Right when _dragStart == null && _galleryMode: Navigate(+1); break;
                case Key.Delete when _dragStart == null: Delete(); break;
                case Key.Escape when _dragStart != null: CancelDrag(); break;
                default: return;
            }
            e.Handled = true;
        }

        // ---------- Drawing ----------

        private Point ClampToImage(Point p) => _image == null ? p : new(
            Compat.Clamp(p.X, 0, _image.PixelWidth),
            Compat.Clamp(p.Y, 0, _image.PixelHeight));

        /// <summary>Index of the top-most text bubble whose body contains the point, or -1.</summary>
        private int BubbleAt(Point p)
        {
            for (int i = _items.Count - 1; i >= 0; i--)
                if (_items[i] is TextAnnotation b && AnnotationRenderer.BubbleRect(b).Contains(p)) return i;
            return -1;
        }

        private void Layer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_image == null) return;
            e.Handled = true;
            var p = ClampToImage(e.GetPosition(Layer));

            // A click outside the bubble being typed into just finishes the typing.
            if (_editIndex >= 0)
            {
                CommitBubble();
                return;
            }

            int hit = BubbleAt(p);
            if (e.ClickCount == 2 && hit >= 0)
            {
                CancelDrag();
                BeginEditBubble(hit, isNew: false, before: null);
                return;
            }

            if (s_tool == EditorTool.Text && hit >= 0)
            {
                // Drag the bubble body; the tail tip stays where it points.
                _moveIndex = hit;
                _moveOffset = p - ((TextAnnotation)_items[hit]).Position;
                _moveBefore = new List<Annotation>(_items);
                _moved = false;
            }
            else if (BrushActive)
            {
                // Round blur brush: the stroke grows while the button is held.
                _stroke = new List<Point> { p };
                Layer.Preview = new BlurBrushAnnotation(_stroke.ToArray(), BrushDiameter);
                Layer.InvalidateVisual();
            }
            _dragStart = p;
            Layer.CaptureMouse();
        }

        private void Layer_MouseMove(object sender, MouseEventArgs e)
        {
            if (BrushActive) UpdateBrushCursor(ClampToImage(e.GetPosition(Layer)));
            if (_dragStart is not { } start) return;
            var end = ClampToImage(e.GetPosition(Layer));

            if (_stroke != null)
            {
                if ((end - _stroke[_stroke.Count - 1]).Length < BrushStep) return;
                _stroke.Add(end);
                Layer.Preview = new BlurBrushAnnotation(_stroke.ToArray(), BrushDiameter);
                Layer.InvalidateVisual();
                return;
            }

            if (_moveIndex >= 0)
            {
                if (!_moved && (end - start).Length < MinDrag) return;
                _moved = true;
                var b = (TextAnnotation)_items[_moveIndex];
                _items[_moveIndex] = b with { Position = end - _moveOffset };
                Layer.InvalidateVisual();
                return;
            }

            Layer.Preview = BuildShape(start, end, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            Layer.InvalidateVisual();
        }

        private void Layer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragStart is not { } start) return;
            var end = ClampToImage(e.GetPosition(Layer));
            bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            _dragStart = null;
            Layer.Preview = null;
            var stroke = _stroke;
            _stroke = null;
            Layer.ReleaseMouseCapture();

            if (stroke != null)
            {
                if ((end - stroke[stroke.Count - 1]).Length > 0) stroke.Add(end);
                var before = new List<Annotation>(_items);
                _items.Add(new BlurBrushAnnotation(stroke.ToArray(), BrushDiameter));
                CommitChange(before);
                Layer.InvalidateVisual();
                return;
            }

            if (_moveIndex >= 0)
            {
                if (_moved) CommitChange(_moveBefore!);
                _moveIndex = -1;
                _moveBefore = null;
                Layer.InvalidateVisual();
                return;
            }

            if (s_tool == EditorTool.Text)
            {
                PlaceBubble(start, end);
                return;
            }

            var shape = BuildShape(start, end, shift);
            if (shape != null)
            {
                var before = new List<Annotation>(_items);
                _items.Add(shape);
                CommitChange(before);
            }
            Layer.InvalidateVisual();
        }

        private void Layer_LostMouseCapture(object sender, MouseEventArgs e)
        {
            if (_dragStart != null) CancelDrag();
        }

        private void CancelDrag()
        {
            if (_moveIndex >= 0 && _moveBefore != null)
            {
                // Put a half-dragged bubble back.
                _items.Clear();
                _items.AddRange(_moveBefore);
            }
            _moveIndex = -1;
            _moveBefore = null;
            _stroke = null;
            if (_dragStart == null && Layer.Preview == null) return;
            _dragStart = null;
            Layer.Preview = null;
            if (Layer.IsMouseCaptured) Layer.ReleaseMouseCapture();
            Layer.InvalidateVisual();
        }

        /// <summary>Makes the shape for a drag, or null when the drag is too small.</summary>
        private Annotation? BuildShape(Point start, Point end, bool shift)
        {
            var color = s_color;
            switch (s_tool)
            {
                case EditorTool.Arrow:
                {
                    if (shift) end = SnapAngle(start, end);
                    if ((end - start).Length < MinArrowLength) return null;
                    return s_line ? new LineAnnotation(start, end, color, LineThickness) : new ArrowAnnotation(start, end, color, 0);
                }
                case EditorTool.Rectangle:
                {
                    if (shift) end = ClampToImage(MakeSquare(start, end));
                    var rect = new Rect(start, end);
                    if (rect.Width < MinDrag || rect.Height < MinDrag) return null;
                    return s_oval ? new EllipseAnnotation(rect, color, RectThickness) : new RectAnnotation(rect, color, RectThickness);
                }
                case EditorTool.Text:
                {
                    // Preview while dragging: an empty bubble at the release point, tail at the press point.
                    if ((end - start).Length < ClickSlop) return null;
                    return new TextAnnotation(start, end, "", s_textSize, s_color);
                }
                default:
                {
                    var rect = new Rect(start, end);
                    if (rect.Width < MinDrag || rect.Height < MinDrag) return null;
                    int x = (int)Math.Floor(rect.X), y = (int)Math.Floor(rect.Y);
                    int w = (int)Math.Ceiling(rect.Right) - x, h = (int)Math.Ceiling(rect.Bottom) - y;
                    return new BlurAnnotation(new Int32Rect(x, y, w, h));
                }
            }
        }

        private static Point SnapAngle(Point start, Point end)
        {
            var v = end - start;
            double length = v.Length;
            double step = Math.PI / 4;
            double angle = Math.Round(Math.Atan2(v.Y, v.X) / step) * step;
            return new Point(start.X + Math.Cos(angle) * length, start.Y + Math.Sin(angle) * length);
        }

        private static Point MakeSquare(Point start, Point end)
        {
            var v = end - start;
            double side = Math.Max(Math.Abs(v.X), Math.Abs(v.Y));
            return new Point(start.X + Math.Sign(v.X == 0 ? 1 : v.X) * side,
                             start.Y + Math.Sign(v.Y == 0 ? 1 : v.Y) * side);
        }

        // ---------- Text bubbles ----------

        private const double ClickSlop = 6;

        private int _editIndex = -1;            // bubble being typed into
        private bool _editIsNew;
        private List<Annotation>? _editBefore;  // items before the bubble was added/edited (for undo)
        private int _moveIndex = -1;            // bubble being dragged
        private Vector _moveOffset;
        private List<Annotation>? _moveBefore;
        private bool _moved;

        /// <summary>
        /// Press = where the tail points, release = the bubble's top-left.
        /// A plain click puts the bubble ~40 px up and to the right of the click.
        /// </summary>
        private void PlaceBubble(Point tip, Point release)
        {
            Point position;
            if ((release - tip).Length < ClickSlop)
            {
                double height = AnnotationRenderer.BubbleRect(new TextAnnotation(tip, tip, "", s_textSize)).Height;
                position = new Point(tip.X + 40, tip.Y - 40 - height);
                if (position.Y < 0) position.Y = tip.Y + 40; // no room above: below the click instead
            }
            else
            {
                position = release;
            }
            var before = new List<Annotation>(_items);
            _items.Add(new TextAnnotation(tip, position, "", s_textSize, s_color));
            BeginEditBubble(_items.Count - 1, isNew: true, before);
        }

        private void BeginEditBubble(int index, bool isNew, List<Annotation>? before)
        {
            var b = (TextAnnotation)_items[index];
            _editIndex = index;
            _editIsNew = isNew;
            _editBefore = before ?? new List<Annotation>(_items);

            BubbleEditor.TextChanged -= BubbleEditor_TextChanged;
            BubbleEditor.Text = b.Text.Replace("\n", "\r\n");
            BubbleEditor.TextChanged += BubbleEditor_TextChanged;
            ApplyEditorFont(b);
            PlaceEditor(b);
            BubbleEditor.Visibility = Visibility.Visible;
            BubbleEditor.CaretIndex = BubbleEditor.Text.Length;

            Layer.Editing = b;
            Layer.InvalidateVisual();
            Dispatcher.BeginInvoke(new Action(() => { BubbleEditor.Focus(); Keyboard.Focus(BubbleEditor); }),
                DispatcherPriority.Input);
        }

        private void ApplyEditorFont(TextAnnotation b)
        {
            BubbleEditor.FontSize = b.FontSize;
            BubbleEditor.MaxWidth = AnnotationRenderer.BubbleMaxTextWidth(b.FontSize) + 4;
        }

        private void PlaceEditor(TextAnnotation b)
        {
            // The text box sits exactly where the bubble draws its text (TextBox has a 2 px inner margin).
            Canvas.SetLeft(BubbleEditor, b.Position.X + AnnotationRenderer.BubblePadX - 2);
            Canvas.SetTop(BubbleEditor, b.Position.Y + AnnotationRenderer.BubblePadY);
        }

        private void BubbleEditor_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_editIndex < 0) return;
            var b = (TextAnnotation)_items[_editIndex] with { Text = BubbleEditor.Text.Replace("\r\n", "\n") };
            _items[_editIndex] = b;
            Layer.Editing = b;
            Layer.InvalidateVisual();
        }

        private void BubbleEditor_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape || (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control))
            {
                e.Handled = true;
                CommitBubble();
            }
        }

        private void BubbleEditor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            // Clicking elsewhere in the window finishes the bubble. (Clicks on the palette don't take focus.)
            if (_editIndex >= 0 && IsActive) CommitBubble();
        }

        /// <summary>Finishes typing: an empty bubble is removed, otherwise the change becomes one undo step.</summary>
        private void CommitBubble()
        {
            if (_editIndex < 0) return;
            int index = _editIndex;
            var before = _editBefore!;
            _editIndex = -1;
            _editBefore = null;
            BubbleEditor.Visibility = Visibility.Collapsed;
            Layer.Editing = null;

            var b = (TextAnnotation)_items[index];
            var text = b.Text.TrimEnd();
            if (text.Trim().Length == 0)
            {
                _items.RemoveAt(index);
                if (!_editIsNew) CommitChange(before); // emptied an existing bubble = deleted it
            }
            else
            {
                _items[index] = b with { Text = text };
                bool changed = _editIsNew || !(before[index] is TextAnnotation old && old.Text == text);
                if (changed) CommitChange(before);
            }
            Layer.InvalidateVisual();
            Focus();
        }

        // ---------- Undo / redo (snapshots: covers add, edit and move alike) ----------

        private readonly Stack<List<Annotation>> _undo = new();

        /// <summary>Records <paramref name="before"/> as the state to go back to.</summary>
        private void CommitChange(List<Annotation> before)
        {
            _undo.Push(before);
            _redo.Clear();
            _dirty = true;
            UpdateUndoButtons();
        }

        private void Undo()
        {
            CommitBubble();
            CancelDrag();
            if (_undo.Count == 0) return;
            _redo.Push(new List<Annotation>(_items));
            Restore(_undo.Pop());
        }

        private void Redo()
        {
            if (_redo.Count == 0) return;
            _undo.Push(new List<Annotation>(_items));
            Restore(_redo.Pop());
        }

        private void Restore(List<Annotation> state)
        {
            _items.Clear();
            _items.AddRange(state);
            _dirty = true;
            UpdateUndoButtons();
            Layer.InvalidateVisual();
        }

        private void UpdateUndoButtons()
        {
            UndoButton.IsEnabled = _undo.Count > 0;
            RedoButton.IsEnabled = _redo.Count > 0;
        }

        // ---------- Monitor scale ----------

        private static double GetMonitorScale(System.Drawing.Point point)
        {
            try
            {
                var monitor = MonitorFromPoint(new POINT { X = point.X, Y = point.Y }, MONITOR_DEFAULTTONEAREST);
                if (GetDpiForMonitor(monitor, 0, out uint dpiX, out _) == 0 && dpiX > 0) return dpiX / 96.0;
            }
            catch
            {
                // Older Windows: fall through.
            }
            return 1.0;
        }

        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
        private const int DWMWA_CLOAK = 13;

        [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
    }
}