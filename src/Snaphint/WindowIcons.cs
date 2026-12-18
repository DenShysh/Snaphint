using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Snaphint
{
    /// <summary>
    /// Gives every Snaphint window the app icon in the taskbar and Alt+Tab, not only in the title bar.
    /// WPF converts Window.Icon itself, and the taskbar sometimes ends up with the default icon;
    /// here the icon comes straight from Snaphint.exe at the exact sizes Windows asks for.
    /// </summary>
    internal static class WindowIcons
    {
        private const int WM_SETICON = 0x0080;
        private const int ICON_SMALL = 0, ICON_BIG = 1;
        private const int GCLP_HICON = -14, GCLP_HICONSM = -34;
        private const int SM_CXICON = 11, SM_CYICON = 12, SM_CXSMICON = 49, SM_CYSMICON = 50;
        private const uint IMAGE_ICON = 1, LR_SHARED = 0x8000;
        private const int AppIconId = 32512; // the icon group the compiler puts into Snaphint.exe

        private static IntPtr s_big, s_small;

        /// <summary>Call once at startup: covers every window, including ones opened later.</summary>
        public static void Register()
        {
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((s, _) => Apply((Window)s)));
        }

        public static void Apply(Window window)
        {
            if (!window.ShowInTaskbar) return;
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            try
            {
                if (s_big == IntPtr.Zero)
                {
                    var module = GetModuleHandle(null);
                    s_big = LoadImage(module, (IntPtr)AppIconId, IMAGE_ICON,
                        GetSystemMetrics(SM_CXICON), GetSystemMetrics(SM_CYICON), LR_SHARED);
                    s_small = LoadImage(module, (IntPtr)AppIconId, IMAGE_ICON,
                        GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), LR_SHARED);
                }
                if (s_big == IntPtr.Zero) return;
                SendMessage(hwnd, WM_SETICON, (IntPtr)ICON_BIG, s_big);
                SendMessage(hwnd, WM_SETICON, (IntPtr)ICON_SMALL, s_small != IntPtr.Zero ? s_small : s_big);
                SetClassLongPtr(hwnd, GCLP_HICON, s_big);
                SetClassLongPtr(hwnd, GCLP_HICONSM, s_small != IntPtr.Zero ? s_small : s_big);
            }
            catch
            {
                // The XAML Icon stays as a fallback.
            }
        }

        private static IntPtr SetClassLongPtr(IntPtr hwnd, int index, IntPtr value) =>
            IntPtr.Size == 8 ? SetClassLongPtr64(hwnd, index, value) : (IntPtr)SetClassLong32(hwnd, index, value.ToInt32());

        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW")] private static extern IntPtr SetClassLongPtr64(IntPtr hWnd, int index, IntPtr value);
        [DllImport("user32.dll", EntryPoint = "SetClassLongW")] private static extern uint SetClassLong32(IntPtr hWnd, int index, int value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadImage(IntPtr hInst, IntPtr name, uint type, int cx, int cy, uint load);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    }
}
