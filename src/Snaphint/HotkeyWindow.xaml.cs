using System.Windows;
using System.Windows.Input;

namespace Snaphint
{
    /// <summary>
    /// Lets the user press a new key combination for the capture hotkey.
    /// </summary>
    public partial class HotkeyWindow : Window
    {
        public ModifierKeys Modifiers { get; private set; }
        public Key Key { get; private set; }

        public HotkeyWindow(ModifierKeys modifiers, Key key)
        {
            InitializeComponent();
            SetCombo(modifiers, key);
            PreviewKeyDown += OnPreviewKeyDown;
        }

        private void SetCombo(ModifierKeys modifiers, Key key)
        {
            Modifiers = modifiers;
            Key = key;
            Combo.Text = Settings.FormatHotkey(modifiers, key);
            SaveButton.IsEnabled = Settings.IsValidHotkey(modifiers, key);
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = Keyboard.Modifiers;
            if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) mods |= ModifierKeys.Windows;

            if (key == Key.Escape && mods == ModifierKeys.None)
            {
                DialogResult = false;
                return;
            }

            if (Settings.IsModifierKey(key))
            {
                // Only modifiers so far: show them while the user is still pressing.
                Combo.Text = Settings.FormatHotkey(mods, Key.None);
                SaveButton.IsEnabled = false;
                return;
            }

            SetCombo(mods, key);
        }

        private void Reset_Click(object sender, RoutedEventArgs e)
        {
            var defaults = new Settings();
            SetCombo(defaults.HotkeyModifiers, defaults.HotkeyKey);
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (Settings.IsValidHotkey(Modifiers, Key)) DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
