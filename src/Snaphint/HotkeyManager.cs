using System;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace Snaphint
{
    /// <summary>
    /// Registers a system-wide hotkey through a hidden message-only window.
    /// </summary>
    public sealed class HotkeyManager : IDisposable
    {
        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;
        private const uint MOD_WIN = 0x0008;
        private const uint MOD_NOREPEAT = 0x4000;
        private const int HotkeyId = 0x5153; // "QS"

        private static readonly IntPtr HWND_MESSAGE = new(-3);

        private readonly HwndSource _source;
        private bool _registered;

        public event EventHandler? Pressed;

        public HotkeyManager()
        {
            var parameters = new HwndSourceParameters("SnaphintHotkeySink")
            {
                Width = 0,
                Height = 0,
                ParentWindow = HWND_MESSAGE,
            };
            _source = new HwndSource(parameters);
            _source.AddHook(WndProc);
        }

        public bool Register(ModifierKeys modifiers, Key key)
        {
            Unregister();

            uint mods = MOD_NOREPEAT;
            if (modifiers.HasFlag(ModifierKeys.Alt)) mods |= MOD_ALT;
            if (modifiers.HasFlag(ModifierKeys.Control)) mods |= MOD_CONTROL;
            if (modifiers.HasFlag(ModifierKeys.Shift)) mods |= MOD_SHIFT;
            if (modifiers.HasFlag(ModifierKeys.Windows)) mods |= MOD_WIN;

            uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            _registered = RegisterHotKey(_source.Handle, HotkeyId, mods, vk);
            return _registered;
        }

        public void Unregister()
        {
            if (_registered)
            {
                UnregisterHotKey(_source.Handle, HotkeyId);
                _registered = false;
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                handled = true;
                Pressed?.Invoke(this, EventArgs.Empty);
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            Unregister();
            _source.RemoveHook(WndProc);
            _source.Dispose();
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }
}
