using System;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using Forms = System.Windows.Forms;

namespace BugShot
{
    public partial class App : Application
    {
        private const string MutexName = "BugShot.SingleInstance";

        private Mutex? _singleInstance;
        private Forms.NotifyIcon? _tray;
        private HotkeyManager? _hotkey;
        private bool _capturing;
        private Settings _settings = new();
        private Forms.ToolStripMenuItem? _captureItem;
        private HotkeyWindow? _hotkeyWindow;
        private Gallery _gallery = new(Gallery.PicturesFolder);
        private EditorWindow? _editor;
        private GalleryWindow? _galleryWindow;
        private Forms.ToolStripMenuItem? _autostartItem;
        private Forms.ToolStripMenuItem? _fpsItem;
        private RecordingSession? _recording;

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "BugShot";

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            _singleInstance = new Mutex(true, MutexName, out bool isFirst);
            if (!isFirst)
            {
                MessageBox.Show(Loc.S("BugShot вже запущено. Шукайте іконку в треї.", "BugShot is already running. Look for its icon in the tray."), "BugShot");
                Shutdown();
                return;
            }

            _settings = Settings.Load();
            Loc.Apply(_settings.Language);
            RefreshAutostartPath();
            _gallery = new Gallery(Gallery.ResolveFolder(_settings.ScreenshotsFolder, out bool usedFallback));
            CreateTray();

            _hotkey = new HotkeyManager();
            _hotkey.Pressed += (_, _) => StartCapture();
            if (!RegisterHotkey())
            {
                _tray!.ShowBalloonTip(5000, "BugShot",
                    Loc.S($"Не вдалося зайняти {_settings.HotkeyText}: її вже використовує інша програма. " +
                          "Знімок можна зробити з меню іконки в треї, а клавішу змінити там же.",
                          $"Couldn't use {_settings.HotkeyText}: another app already uses it. " +
                          "You can take a screenshot from the tray icon menu and change the hotkey there."), Forms.ToolTipIcon.Warning);
            }
            else if (usedFallback && !_settings.FallbackNoticeShown)
            {
                // Told once: the folder next to the exe is read-only, so screenshots go to Pictures.
                _settings.FallbackNoticeShown = true;
                TrySaveSettings();
                _tray!.ShowBalloonTip(6000, "BugShot",
                    Loc.S($"Натисніть {_settings.HotkeyText}, щоб зробити знімок або записати відео. " +
                          $"Знімки зберігаються в {_gallery.Folder}.",
                          $"Press {_settings.HotkeyText} to take a screenshot or record a video. " +
                          $"Screenshots are saved to {_gallery.Folder}."), Forms.ToolTipIcon.Info);
            }
            else
            {
                _tray!.ShowBalloonTip(3000, "BugShot",
                    Loc.S($"Натисніть {_settings.HotkeyText}, щоб зробити знімок або записати відео.",
                          $"Press {_settings.HotkeyText} to take a screenshot or record a video."), Forms.ToolTipIcon.Info);
            }
        }

        private void TrySaveSettings()
        {
            try
            {
                _settings.Save();
            }
            catch (Exception ex)
            {
                MessageBox.Show(Loc.S("Не вдалося зберегти налаштування:\n", "Couldn't save settings:\n") + ex.Message, "BugShot",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // ---------- Gallery ----------

        private void ShowEditor(string path, bool galleryMode)
        {
            if (_editor == null)
            {
                _editor = new EditorWindow(_gallery, path, galleryMode);
                _editor.Closed += (_, _) => _editor = null;
                // Copying in an editor opened from the gallery closes the gallery too.
                _editor.Copied += fromGallery => { if (fromGallery) _galleryWindow?.Close(); };
                _editor.Show();
            }
            else
            {
                _editor.ShowFile(path, galleryMode);
            }
        }

        private bool RegisterHotkey()
        {
            RegisterHotkeyText();
            return _hotkey!.Register(_settings.HotkeyModifiers, _settings.HotkeyKey);
        }

        private void RegisterHotkeyText() =>
            _captureItem!.Text = _recording != null
                ? Loc.S($"Зупинити запис ({_settings.HotkeyText})", $"Stop recording ({_settings.HotkeyText})")
                : Loc.S($"Знімок або відео ({_settings.HotkeyText})", $"Screenshot or video ({_settings.HotkeyText})");

        private void ChangeHotkey()
        {
            if (_hotkeyWindow != null)
            {
                _hotkeyWindow.Activate();
                return;
            }

            // Free the current combination so it can be pressed again in the dialog.
            _hotkey!.Unregister();
            _hotkeyWindow = new HotkeyWindow(_settings.HotkeyModifiers, _settings.HotkeyKey);
            bool saved = _hotkeyWindow.ShowDialog() == true;
            var (mods, key) = (_hotkeyWindow.Modifiers, _hotkeyWindow.Key);
            _hotkeyWindow = null;

            if (!saved)
            {
                RegisterHotkey();
                return;
            }

            var (oldMods, oldKey) = (_settings.HotkeyModifiers, _settings.HotkeyKey);
            _settings.HotkeyModifiers = mods;
            _settings.HotkeyKey = key;
            if (RegisterHotkey())
            {
                TrySaveSettings();
                _tray!.ShowBalloonTip(3000, "BugShot",
                    Loc.S($"Тепер знімок робиться клавішами {_settings.HotkeyText}.",
                          $"Screenshots are now taken with {_settings.HotkeyText}."), Forms.ToolTipIcon.Info);
            }
            else
            {
                var taken = _settings.HotkeyText;
                _settings.HotkeyModifiers = oldMods;
                _settings.HotkeyKey = oldKey;
                RegisterHotkey();
                MessageBox.Show(Loc.S($"{taken} вже використовує інша програма. Залишаю {_settings.HotkeyText}.",
                                      $"{taken} is already used by another app. Keeping {_settings.HotkeyText}."),
                    "BugShot", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OpenGallery()
        {
            if (_galleryWindow != null)
            {
                _galleryWindow.BringToFront();
                return;
            }
            _galleryWindow = new GalleryWindow(_gallery, path => ShowEditor(path, galleryMode: true), _settings.HotkeyText);
            _galleryWindow.Closed += (_, _) =>
            {
                _galleryWindow = null;
                _gallery.OldestFirst = false; // next time the gallery opens newest first again
            };
            _galleryWindow.Show();
        }

        // ---------- Autostart (HKCU Run, no admin needed; the installer writes the same value) ----------

        private static string ExeCommand => $"\"{Compat.ExePath}\"";

        private static bool IsAutostartEnabled()
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }

        /// <summary>If autostart is on but points at another exe (moved or reinstalled), point it here.</summary>
        private static void RefreshAutostartPath()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
                if (key?.GetValue(RunValue) is string current &&
                    !string.Equals(current, ExeCommand, StringComparison.OrdinalIgnoreCase))
                    key.SetValue(RunValue, ExeCommand);
            }
            catch
            {
                // Not critical.
            }
        }

        private void ToggleAutostart()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
                if (IsAutostartEnabled()) key.DeleteValue(RunValue, throwOnMissingValue: false);
                else key.SetValue(RunValue, ExeCommand);
            }
            catch (Exception ex)
            {
                MessageBox.Show(Loc.S("Не вдалося змінити автозапуск:\n", "Couldn't change autostart:\n") + ex.Message, "BugShot",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            _autostartItem!.Checked = IsAutostartEnabled();
        }

        private Forms.ContextMenuStrip BuildMenu()
        {
            var menu = new Forms.ContextMenuStrip();
            _captureItem = new Forms.ToolStripMenuItem("", null, (_, _) => StartCapture());
            menu.Items.Add(_captureItem);
            menu.Items.Add(Loc.S("Галерея", "Gallery"), null, (_, _) => OpenGallery());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(Loc.S("Гаряча клавіша…", "Hotkey…"), null, (_, _) => ChangeHotkey());
            _autostartItem = new Forms.ToolStripMenuItem(Loc.S("Запускати з Windows", "Start with Windows"), null, (_, _) => ToggleAutostart())
            {
                Checked = IsAutostartEnabled(),
            };
            menu.Items.Add(_autostartItem);
            _fpsItem = new Forms.ToolStripMenuItem(Loc.S("Відео 60 кадрів/с (плавніше, файл більший)", "Video at 60 fps (smoother, bigger file)"),
                null, (_, _) => ToggleVideoFps())
            {
                Checked = _settings.VideoFps == 60,
            };
            menu.Items.Add(_fpsItem);

            // Language: follows Windows unless picked here.
            var language = new Forms.ToolStripMenuItem("Мова / Language");
            AddLanguageItem(language, "", Loc.S("Як у Windows", "Same as Windows"));
            AddLanguageItem(language, "uk", "Українська");
            AddLanguageItem(language, "en", "English");
            menu.Items.Add(language);

            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(Loc.S("Вихід", "Exit"), null, (_, _) => Shutdown());
            RegisterHotkeyText();
            return menu;
        }

        private void AddLanguageItem(Forms.ToolStripMenuItem parent, string code, string text)
        {
            parent.DropDownItems.Add(new Forms.ToolStripMenuItem(text, null, (_, _) => SetLanguage(code))
            {
                Checked = _settings.Language == code,
            });
        }

        private void SetLanguage(string code)
        {
            if (_settings.Language == code) return;
            _settings.Language = code;
            Loc.Apply(code);
            TrySaveSettings();
            // The menu is rebuilt in the new language; windows opened from now on use it too.
            var old = _tray!.ContextMenuStrip;
            _tray.ContextMenuStrip = BuildMenu();
            old?.Dispose();
        }

        private void CreateTray()
        {
            var menu = BuildMenu();

            _tray = new Forms.NotifyIcon
            {
                Icon = LoadTrayIcon(),
                Text = "BugShot " + System.Diagnostics.FileVersionInfo.GetVersionInfo(Compat.ExePath).ProductVersion,
                Visible = true,
                ContextMenuStrip = menu,
            };
            _tray.MouseClick += (_, args) =>
            {
                if (args.Button == Forms.MouseButtons.Left) StartCapture();
            };
        }

        private static System.Drawing.Icon LoadTrayIcon()
        {
            using var stream = typeof(App).Assembly.GetManifestResourceStream("BugShot.ico");
            if (stream == null) return System.Drawing.SystemIcons.Application;
            return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
        }

        private void StartCapture()
        {
            // The same hotkey (or a tray click) during a recording stops it.
            if (_recording != null)
            {
                _recording.Stop();
                return;
            }
            if (_capturing) return;
            _capturing = true;
            try
            {
                var shot = ScreenCapture.CaptureVirtualScreen();
                var overlay = new OverlayWindow(shot, Loc.S($"до {MaxVideoSeconds} с", $"up to {MaxVideoSeconds} s"));
                overlay.ShowDialog();

                if (overlay.Choice == OverlayChoice.Screenshot && overlay.Result is { } cropped)
                {
                    var path = _gallery.SaveNew(cropped);
                    ShowEditor(path, galleryMode: false);
                }
                else if (overlay.Choice == OverlayChoice.Video)
                {
                    StartRecording(overlay.ScreenArea);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(Loc.S("Не вдалося зробити знімок:\n", "Couldn't take a screenshot:\n") + ex.Message, "BugShot",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _capturing = false;
            }
        }

        // ---------- Video ----------

        private const int MaxVideoSeconds = 8;

        private void StartRecording(Int32Rect area)
        {
            var session = new RecordingSession(area, _settings.VideoFps, TimeSpan.FromSeconds(MaxVideoSeconds),
                _gallery.NewVideoPath());
            _recording = session;
            RegisterHotkeyText();
            session.Finished += (path, error) =>
            {
                _recording = null;
                RegisterHotkeyText();
                if (error != null)
                {
                    MessageBox.Show(Loc.S("Не вдалося записати відео:\n", "Couldn't record the video:\n") + error.Message, "BugShot",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
                else if (path != null)
                {
                    // Like a screenshot: the result opens right away (playing), with Copy, Save as and Delete.
                    var area = session.Area;
                    var window = new VideoWindow(path, area.Width, area.Height);
                    window.Show();
                    window.Activate();
                }
            };
            session.Start();
        }

        private void ToggleVideoFps()
        {
            _settings.VideoFps = _settings.VideoFps == 60 ? 30 : 60;
            _fpsItem!.Checked = _settings.VideoFps == 60;
            TrySaveSettings();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _recording?.Stop();
            _hotkey?.Dispose();
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
            }
            _singleInstance?.Dispose();
            base.OnExit(e);
        }
    }
}
