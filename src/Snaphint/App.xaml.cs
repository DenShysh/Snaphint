using System;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using Forms = System.Windows.Forms;

namespace Snaphint
{
    public partial class App : Application
    {
        private const string MutexName = "Snaphint.SingleInstance";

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
        private const string RunValue = "Snaphint";

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            WindowIcons.Register();

            _singleInstance = new Mutex(true, MutexName, out bool isFirst);
            if (!isFirst)
            {
                MessageBox.Show(Loc.S("Snaphint вже запущено. Шукайте іконку в треї.", "Snaphint is already running. Look for its icon in the tray."), "Snaphint");
                Shutdown();
                return;
            }

            // Until 1.7.001 the app was called BugShot: a running one would hold the same hotkey.
            if (Migration.OldAppRunning())
            {
                MessageBox.Show(Loc.S("BugShot тепер називається Snaphint. Закрийте старий BugShot (іконка в треї → Вихід) і запустіть Snaphint ще раз.",
                                      "BugShot is now called Snaphint. Close the old BugShot (tray icon → Exit) and start Snaphint again."), "Snaphint");
                Shutdown();
                return;
            }
            Migration.MoveSettings();

            _settings = Settings.Load();
            Loc.Apply(_settings.Language);
            if (!Packaged.IsPackaged)
            {
                MoveOldAutostart();
                RefreshAutostartPath();
            }
            _gallery = new Gallery(Gallery.ResolveFolder(_settings.ScreenshotsFolder, out bool usedFallback));
            if (string.IsNullOrWhiteSpace(_settings.ScreenshotsFolder)) Migration.MoveScreenshots(_gallery.Folder);
            CreateTray();

            _hotkey = new HotkeyManager();
            _hotkey.Pressed += (_, _) => StartCapture();
            if (!RegisterHotkey())
            {
                _tray!.ShowBalloonTip(5000, "Snaphint",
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
                _tray!.ShowBalloonTip(6000, "Snaphint",
                    Loc.S($"Натисніть {_settings.HotkeyText}, щоб зробити знімок або записати відео. " +
                          $"Знімки зберігаються в {_gallery.Folder}.",
                          $"Press {_settings.HotkeyText} to take a screenshot or record a video. " +
                          $"Screenshots are saved to {_gallery.Folder}."), Forms.ToolTipIcon.Info);
            }
            else
            {
                // Our own toast, not a tray balloon: Windows ignores the balloon timeout and keeps it ~5 s.
                // Shown once startup is over and the app is idle, so it is not created mid-startup.
                var hint = Loc.S($"Натисніть {_settings.HotkeyText}, щоб зробити знімок або записати відео.",
                                 $"Press {_settings.HotkeyText} to take a screenshot or record a video.");
                Log.Write("startup: hint queued");
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    try
                    {
                        CopiedToast.Show(hint, Forms.Screen.PrimaryScreen, info: true,
                            duration: TimeSpan.FromSeconds(1.5), trace: true);
                    }
                    catch (Exception ex)
                    {
                        Log.Write("startup hint failed: " + ex);
                    }
                }));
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
                MessageBox.Show(Loc.S("Не вдалося зберегти налаштування:\n", "Couldn't save settings:\n") + ex.Message, "Snaphint",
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
                _tray!.ShowBalloonTip(3000, "Snaphint",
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
                    "Snaphint", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            if (Packaged.IsPackaged) return Packaged.StartupEnabled;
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

        /// <summary>BugShot's autostart entry becomes Snaphint's (pointing here); the old one is removed.</summary>
        private static void MoveOldAutostart()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
                if (key?.GetValue(Migration.OldName) is not string) return;
                if (key.GetValue(RunValue) is not string) key.SetValue(RunValue, ExeCommand);
                key.DeleteValue(Migration.OldName, throwOnMissingValue: false);
            }
            catch
            {
                // Not critical.
            }
        }

        private void ToggleAutostart()
        {
            if (Packaged.IsPackaged)
            {
                // Store build: the package's StartupTask. Windows refuses to re-enable it once the user
                // turned it off in Settings → Startup apps; then only Settings can turn it back on.
                bool ok;
                try { ok = Packaged.SetStartup(!IsAutostartEnabled()); }
                catch { ok = false; }
                if (!ok && MessageBox.Show(
                        Loc.S("Windows не дозволяє Snaphint вмикати автозапуск самостійно (його вимкнено в налаштуваннях). Відкрити «Параметри → Програми → Автозавантаження»?",
                              "Windows doesn't let Snaphint turn autostart on by itself (it was turned off in Settings). Open Settings → Apps → Startup?"),
                        "Snaphint", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                {
                    try { System.Diagnostics.Process.Start("ms-settings:startupapps"); }
                    catch { /* Settings unavailable */ }
                }
                _autostartItem!.Checked = IsAutostartEnabled();
                return;
            }
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
                if (IsAutostartEnabled()) key.DeleteValue(RunValue, throwOnMissingValue: false);
                else key.SetValue(RunValue, ExeCommand);
            }
            catch (Exception ex)
            {
                MessageBox.Show(Loc.S("Не вдалося змінити автозапуск:\n", "Couldn't change autostart:\n") + ex.Message, "Snaphint",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            _autostartItem!.Checked = IsAutostartEnabled();
        }

        private Forms.ContextMenuStrip BuildMenu()
        {
            var menu = new Forms.ContextMenuStrip { ImageScalingSize = MenuIcons.Size };
            _captureItem = new Forms.ToolStripMenuItem("", MenuIcons.Get("\uE722"), (_, _) => StartCapture());
            menu.Items.Add(_captureItem);
            menu.Items.Add(Loc.S("Галерея", "Gallery"), MenuIcons.Get("\uE8B9"), (_, _) => OpenGallery());

            var settings = new Forms.ToolStripMenuItem(Loc.S("Налаштування", "Settings"), MenuIcons.Get("\uE713"));
            if (settings.DropDown is Forms.ToolStripDropDownMenu settingsDrop)
            {
                // Two columns: the check marks of the toggles, then the icons.
                settingsDrop.ImageScalingSize = MenuIcons.Size;
                settingsDrop.ShowCheckMargin = true;
                settingsDrop.ShowImageMargin = true;
            }

            settings.DropDownItems.Add(Loc.S("Гаряча клавіша…", "Hotkey…"), MenuIcons.Get("\uE765"), (_, _) => ChangeHotkey());

            // Language: follows Windows until a flag is clicked. Bilingual label, so it's found in either language.
            settings.DropDownItems.Add(new LanguageMenuItem(MenuIcons.Get("\uE774"), SetLanguage));

            settings.DropDownItems.Add(new Forms.ToolStripSeparator());
            _autostartItem = new Forms.ToolStripMenuItem(Loc.S("Запускати з Windows", "Start with Windows"),
                MenuIcons.Get("\uE7E8"), (_, _) => ToggleAutostart())
            {
                Checked = IsAutostartEnabled(),
            };
            settings.DropDownItems.Add(_autostartItem);
            _fpsItem = new Forms.ToolStripMenuItem(Loc.S("Відео 60 кадрів/с", "Video at 60 fps"),
                MenuIcons.Get("\uE714"), (_, _) => ToggleVideoFps())
            {
                Checked = _settings.VideoFps == 60,
            };
            settings.DropDownItems.Add(_fpsItem);

            settings.DropDownItems.Add(new Forms.ToolStripSeparator());
            settings.DropDownItems.Add(Loc.S("Про програму", "About app"), MenuIcons.Get("\uE946"), (_, _) => OpenAbout());
            menu.Items.Add(settings);

            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(Loc.S("Вихід", "Exit"), MenuIcons.Get("\uE8BB"), (_, _) => Shutdown());
            RegisterHotkeyText();
            return menu;
        }

        /// <summary>The app's page on the site, in the UI language.</summary>
        private static string AboutUrl => Loc.S("https://bazhanka.app/about/snaphint", "https://bazhanka.app/en/about/snaphint");

        private static void OpenAbout()
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AboutUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(Loc.S("Не вдалося відкрити сторінку:\n", "Couldn't open the page:\n") + AboutUrl + "\n\n" + ex.Message, "Snaphint",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void SetLanguage(string code)
        {
            if (_settings.Language == code) return;
            _settings.Language = code;
            Loc.Apply(code);
            TrySaveSettings();
            // The menu is rebuilt in the new language; windows opened from now on use it too.
            RebuildMenu();
        }

        private void RebuildMenu()
        {
            if (_tray == null) return;
            var old = _tray.ContextMenuStrip;
            _tray.ContextMenuStrip = BuildMenu();
            old?.Dispose();
        }

        private void CreateTray()
        {
            var menu = BuildMenu();

            _trayLightTaskbar = TaskbarIsLight();
            _tray = new Forms.NotifyIcon
            {
                Icon = LoadTrayIcon(_trayLightTaskbar),
                Text = "Snaphint " + System.Diagnostics.FileVersionInfo.GetVersionInfo(Compat.ExePath).ProductVersion,
                Visible = true,
                ContextMenuStrip = menu,
            };
            _tray.MouseClick += (_, args) =>
            {
                if (args.Button == Forms.MouseButtons.Left) StartCapture();
            };
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }

        // The tray gets its own simplified icon: white for a dark taskbar, dark for a light one.
        private bool _trayLightTaskbar;

        private static bool TaskbarIsLight()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("SystemUsesLightTheme") is int v && v == 1;
            }
            catch
            {
                return false;
            }
        }

        private static System.Drawing.Icon LoadTrayIcon(bool lightTaskbar)
        {
            var name = lightTaskbar ? "TrayDark.ico" : "TrayLight.ico";
            using var stream = typeof(App).Assembly.GetManifestResourceStream(name)
                ?? typeof(App).Assembly.GetManifestResourceStream("Snaphint.ico");
            if (stream == null) return System.Drawing.SystemIcons.Application;
            return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
        }

        private void OnUserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_tray == null) return;
                var light = TaskbarIsLight();
                if (light == _trayLightTaskbar) return;
                _trayLightTaskbar = light;
                var old = _tray.Icon;
                _tray.Icon = LoadTrayIcon(light);
                old?.Dispose();
            }));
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
                // Which window is being captured: noted before the overlay takes the foreground.
                var windows = CaptureWindows.Start();
                var shot = ScreenCapture.CaptureVirtualScreen();
                var overlay = new SelectionOverlay(shot, Loc.S($"до {MaxVideoSeconds} с", $"up to {MaxVideoSeconds} s"));
                overlay.Run();

                if (overlay.Choice == OverlayChoice.Screenshot && overlay.Result is { } cropped)
                {
                    var path = _gallery.SaveNew(cropped, windows.Resolve(overlay.ScreenArea));
                    ShowEditor(path, galleryMode: false);
                }
                else if (overlay.Choice == OverlayChoice.Video)
                {
                    StartRecording(overlay.ScreenArea, windows.Resolve(overlay.ScreenArea));
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(Loc.S("Не вдалося зробити знімок:\n", "Couldn't take a screenshot:\n") + ex.Message, "Snaphint",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _capturing = false;
            }
        }

        // ---------- Video ----------

        private const int MaxVideoSeconds = 8;

        private void StartRecording(Int32Rect area, WindowInfo? windows)
        {
            var session = new RecordingSession(area, _settings.VideoFps, TimeSpan.FromSeconds(MaxVideoSeconds),
                _gallery.NewVideoPath(windows));
            // Windows that become active during the recording go to the search index too.
            var watcher = new ActiveWindowWatcher();
            _recording = session;
            RegisterHotkeyText();
            session.Finished += (path, error) =>
            {
                _recording = null;
                RegisterHotkeyText();
                var seen = watcher.Stop();
                if (path != null && seen.Count > 0)
                    Gallery.Remember(path, (windows ?? new WindowInfo("", "")).WithOthers(seen));
                if (error != null)
                {
                    MessageBox.Show(Loc.S("Не вдалося записати відео:\n", "Couldn't record the video:\n") + error.Message, "Snaphint",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
                else if (path != null)
                {
                    // Like a screenshot: the result opens right away (playing), with Copy, Save as and Delete.
                    var window = new VideoWindow(path, session.Area.Width, session.Area.Height);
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
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Icon?.Dispose();
                _tray.Dispose();
            }
            _singleInstance?.Dispose();
            base.OnExit(e);
        }
    }
}
