using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace Snaphint
{
    /// <summary>
    /// Keeps a window on an exact rectangle of physical pixels. Windows and WPF both try to resize a window
    /// that moves to, or spans, a monitor with different scaling; the last word belongs to this message.
    /// </summary>
    internal static class PinnedWindow
    {
        private const int WM_WINDOWPOSCHANGING = 0x0046;
        private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2;

        /// <summary>Call from the window's message hook.</summary>
        public static void Hold(int msg, IntPtr lParam, Int32Rect physical)
        {
            if (msg != WM_WINDOWPOSCHANGING) return;
            var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            pos.X = physical.X;
            pos.Y = physical.Y;
            pos.Cx = physical.Width;
            pos.Cy = physical.Height;
            pos.Flags &= ~(SWP_NOSIZE | SWP_NOMOVE);
            Marshal.StructureToPtr(pos, lParam, false);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS
        {
            public IntPtr Hwnd, InsertAfter;
            public int X, Y, Cx, Cy;
            public uint Flags;
        }
    }
}
