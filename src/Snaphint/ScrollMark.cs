using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Snaphint
{
    /// <summary>
    /// Watches the mouse wheel (and touchpad scrolling) while a video is recorded and draws an arrow at the
    /// pointer: it points where the scroll goes, and the faster the scroll, the thicker the arrow.
    /// The wheel has no state to poll, unlike the buttons, so this needs a low-level mouse hook. It lives on
    /// its own thread, only during the recording, and only reads wheel events.
    /// </summary>
    internal sealed class ScrollMark : IDisposable
    {
        private const double Window = 0.25;          // speed is measured over this many seconds
        private const double Hold = 0.35, Fade = 0.2; // the arrow stays this long after the last event, then fades
        private const double SlowSpeed = 4, FastSpeed = 40; // wheel notches per second: one notch, and a hard spin
        private const double ShortArrow = 36, LongArrow = 120; // px at 100% scale
        private const double MouseHalfWidth = 13, MouseHalfHeight = 20;
        private const double Opacity = 0.7; // the page stays visible through the arrow and the mouse
        private const double Appear = 0.12, Pulse = 0.45; // seconds

        private static readonly (double B, double G, double R) Yellow = (0x00, 0xB8, 0xFF), // the yellow of the editor palette
            Dark = (0x34, 0x2C, 0x28), White = (0xFF, 0xFF, 0xFF);

        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly object _lock = new();
        private readonly Queue<(double Time, int V, int H)> _events = new();
        private double _lastEvent = double.NegativeInfinity;

        // Drawing state, used by the capture thread only.
        private double _strength, _lastDraw, _shownSince = double.NaN;
        private int _dirX, _dirY;

        private Thread? _thread;
        private uint _threadId;
        private HookProc? _proc; // kept in a field so the garbage collector leaves the callback alone

        /// <summary>Starts listening. If Windows refuses the hook, the video simply has no scroll arrows.</summary>
        public void Start()
        {
            var ready = new ManualResetEventSlim(false);
            _thread = new Thread(() => HookLoop(ready))
            {
                IsBackground = true,
                Name = "Snaphint scroll watcher",
                Priority = ThreadPriority.Highest, // every mouse event waits for the hook
            };
            _thread.Start();
            ready.Wait(1000);
        }

        public void Dispose()
        {
            if (_thread == null) return;
            if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(1000);
            _thread = null;
        }

        private void HookLoop(ManualResetEventSlim ready)
        {
            IntPtr hook = IntPtr.Zero;
            try
            {
                PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // creates the message queue, so WM_QUIT can't get lost
                _threadId = GetCurrentThreadId();
                _proc = OnMouse;
                hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
                if (hook == IntPtr.Zero) Log.Write("Scroll hook failed: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            }
            finally
            {
                ready.Set();
            }
            if (hook == IntPtr.Zero) return;
            while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
            UnhookWindowsHookEx(hook);
        }

        private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0)
            {
                int m = (int)message;
                if (m == WM_MOUSEWHEEL || m == WM_MOUSEHWHEEL)
                {
                    // MSLLHOOKSTRUCT: POINT (8 bytes), then mouseData with the signed delta in its high word.
                    int delta = Marshal.ReadInt32(data, 8) >> 16;
                    if (m == WM_MOUSEWHEEL) Add(delta, 0); else Add(0, delta);
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        /// <summary>One wheel event; 120 is a notch. Vertical: plus is up. Horizontal: plus is right.</summary>
        internal void Add(int vertical, int horizontal)
        {
            if (vertical == 0 && horizontal == 0) return;
            lock (_lock)
            {
                // Turned back: forget the old direction at once instead of averaging the two.
                foreach (var e in _events)
                {
                    if ((long)e.V * vertical < 0 || (long)e.H * horizontal < 0) { _events.Clear(); break; }
                }
                _lastEvent = _clock.Elapsed.TotalSeconds;
                _events.Enqueue((_lastEvent, vertical, horizontal));
            }
        }

        /// <summary>
        /// Draws the scroll mark into 32-bit top-down pixels, if there was a scroll just now: a mouse with a
        /// pulsing wheel and an arrow where the scroll goes. It sits at the right edge like a scroll bar, or at the
        /// bottom for sideways scrolling.
        /// </summary>
        /// <param name="cx">Pointer position inside the video: a scroll outside it is not shown.</param>
        /// <param name="scale">Display scale: 1 at 100%, 1.5 at 150%.</param>
        public void Draw(IntPtr bits, int w, int h, int cx, int cy, double scale)
        {
            double now = _clock.Elapsed.TotalSeconds, quiet;
            int v = 0, hz = 0;
            lock (_lock)
            {
                while (_events.Count > 0 && now - _events.Peek().Time > Window) _events.Dequeue();
                foreach (var e in _events) { v += e.V; hz += e.H; }
                quiet = now - _lastEvent;
            }
            if (quiet > Hold + Fade) { _shownSince = double.NaN; return; }

            // A touchpad drifts sideways a little: show the main direction only.
            bool vertical = Math.Abs(v) >= Math.Abs(hz);
            if (v != 0 || hz != 0)
            {
                _dirX = vertical ? 0 : Math.Sign(hz);
                _dirY = vertical ? -Math.Sign(v) : 0;
            }
            double speed = (vertical ? Math.Abs(v) : Math.Abs(hz)) / 120.0 / Window;
            double target = Math.Max(0, Math.Min(1, (speed - SlowSpeed) / (FastSpeed - SlowSpeed)));

            // Grow fast, shrink slowly: the strength of a short flick stays readable.
            if (double.IsNaN(_shownSince)) { _shownSince = now; _strength = 0; }
            else _strength += (target - _strength) * (1 - Math.Exp(-(now - _lastDraw) / (target > _strength ? 0.05 : 0.3)));
            _lastDraw = now;

            if (cx < 0 || cy < 0 || cx >= w || cy >= h) return; // scrolling something outside the video
            double alpha = Math.Min(1, (now - _shownSince) / Appear + 0.2);
            if (quiet > Hold) alpha *= 1 - (quiet - Hold) / Fade;
            double pulse = 0.5 - 0.5 * Math.Cos(2 * Math.PI * (now - _shownSince) / Pulse);
            DrawMark(bits, w, h, _dirX, _dirY, _strength, pulse, scale, alpha);
        }

        /// <param name="strength">0 for the slowest scroll, 1 for the fastest: the arrow gets longer and bigger.</param>
        /// <param name="pulse">0 to 1: how yellow the wheel is.</param>
        internal static void DrawMark(IntPtr bits, int w, int h, int dirX, int dirY, double strength, double pulse,
            double scale, double alpha)
        {
            bool vertical = dirY != 0;
            // A small video gets a smaller mark, so the mouse and the arrow still fit.
            double s = Math.Min(scale, vertical ? Math.Min(h / 150.0, w / 120.0) : Math.Min(w / 150.0, h / 100.0));
            double mx = vertical ? w - 44 * s : w / 2.0;
            double my = vertical ? h / 2.0 : h - 34 * s;

            double start = (vertical ? MouseHalfHeight : MouseHalfWidth) + 7; // gap between the mouse and the arrow
            double room = (vertical ? h : w) / 2.0 / s - start - 6;
            double length = Math.Min(room, ShortArrow + (LongArrow - ShortArrow) * strength);
            DrawArrow(bits, w, h, mx + dirX * start * s, my + dirY * start * s, dirX, dirY, length, s, alpha * Opacity);
            DrawMouse(bits, w, h, mx, my, s, pulse, alpha * Opacity);
        }

        /// <summary>The same arrow as in the editor (see AnnotationRenderer.DrawArrow), from its tail at (x, y).</summary>
        private static void DrawArrow(IntPtr bits, int w, int h, double x, double y, int dirX, int dirY,
            double length, double scale, double alpha)
        {
            double head = Math.Min(Math.Max(14, Math.Min(44, length * 0.28)), length * 0.7);
            double wing = head * 0.55, shaft = Math.Max(2.5, Math.Min(7, head * 0.18));
            double back = length - head, joint = back + head * 0.30;
            // Arrow space: a runs from the tail to the tip, b across.
            var a = new[] { 0, joint, back, length, back, joint, 0 };
            var b = new[] { -0.5, -shaft, -wing, 0, wing, shaft, 0.5 };

            double ex = x + dirX * length * scale, ey = y + dirY * length * scale, pad = wing * scale + 2;
            Paint(bits, w, h, Math.Min(x, ex) - pad, Math.Min(y, ey) - pad, Math.Max(x, ex) + pad, Math.Max(y, ey) + pad,
                Yellow, alpha, scale, (px, py) =>
                {
                    double dx = (px - x) / scale, dy = (py - y) / scale;
                    return Distance(a, b, dx * dirX + dy * dirY, dx * dirY - dy * dirX);
                });
        }

        /// <summary>The parts overlap, so the mouse is painted solid and then blended with the page as a whole.</summary>
        private static unsafe void DrawMouse(IntPtr bits, int w, int h, double x, double y, double scale, double pulse, double alpha)
        {
            int left = Math.Max(0, (int)(x - MouseHalfWidth * scale) - 3), right = Math.Min(w - 1, (int)(x + MouseHalfWidth * scale) + 3);
            int top = Math.Max(0, (int)(y - MouseHalfHeight * scale) - 3), bottom = Math.Min(h - 1, (int)(y + MouseHalfHeight * scale) + 3);
            if (left > right || top > bottom) return;
            int stride = (right - left + 1) * 4;
            var page = new byte[stride * (bottom - top + 1)];
            for (int r = top; r <= bottom; r++) Marshal.Copy(bits + (r * w + left) * 4, page, (r - top) * stride, stride);

            Pill(MouseHalfWidth, MouseHalfHeight, 0, Dark, 0.85);
            Pill(MouseHalfWidth - 2, MouseHalfHeight - 2, 0, White, 1);
            Pill(5.5, 9, -7, Yellow, pulse * 0.35); // glow
            Pill(2.5 + pulse, 5.5 + pulse, -7, Mix(Dark, Yellow, pulse), 1);

            for (int r = top; r <= bottom; r++)
            {
                byte* row = (byte*)bits + ((long)r * w + left) * 4;
                for (int i = 0, k = (r - top) * stride; i < stride; i++, k++)
                    row[i] = (byte)(page[k] + (row[i] - page[k]) * alpha + 0.5);
            }

            void Pill(double halfW, double halfH, double offsetY, (double B, double G, double R) color, double opacity)
            {
                double cy = y + offsetY * scale, rx = halfW * scale + 2, ry = halfH * scale + 2;
                Paint(bits, w, h, x - rx, cy - ry, x + rx, cy + ry, color, opacity, scale, (px, py) =>
                {
                    double dx = (px - x) / scale, dy = Math.Max(0, Math.Abs(py - cy) / scale - (halfH - halfW));
                    return Math.Sqrt(dx * dx + dy * dy) - halfW;
                });
            }
        }

        private static (double B, double G, double R) Mix((double B, double G, double R) a, (double B, double G, double R) b, double t) =>
            (a.B + (b.B - a.B) * t, a.G + (b.G - a.G) * t, a.R + (b.R - a.R) * t);

        /// <summary>Blends a colour into a shape given by its signed distance (negative inside), with smooth edges.</summary>
        private static unsafe void Paint(IntPtr bits, int w, int h, double left, double top, double right, double bottom,
            (double B, double G, double R) color, double alpha, double scale, Func<double, double, double> distance)
        {
            byte* p = (byte*)bits;
            for (int y = Math.Max(0, (int)top); y <= Math.Min(h - 1, (int)bottom + 1); y++)
            {
                for (int x = Math.Max(0, (int)left); x <= Math.Min(w - 1, (int)right + 1); x++)
                {
                    double cover = Math.Max(0, Math.Min(1, 0.5 - distance(x, y) * scale)) * alpha;
                    if (cover <= 0) continue;
                    byte* px = p + ((long)y * w + x) * 4; // B, G, R
                    px[0] = (byte)(px[0] + (color.B - px[0]) * cover + 0.5);
                    px[1] = (byte)(px[1] + (color.G - px[1]) * cover + 0.5);
                    px[2] = (byte)(px[2] + (color.R - px[2]) * cover + 0.5);
                }
            }
        }

        /// <summary>Distance from a point to the polygon's edge, negative inside.</summary>
        private static double Distance(double[] xs, double[] ys, double x, double y)
        {
            double best = double.MaxValue;
            bool inside = false;
            for (int i = 0, j = xs.Length - 1; i < xs.Length; j = i++)
            {
                double ex = xs[j] - xs[i], ey = ys[j] - ys[i], px = x - xs[i], py = y - ys[i];
                double length2 = ex * ex + ey * ey;
                double t = length2 == 0 ? 0 : Math.Max(0, Math.Min(1, (px * ex + py * ey) / length2));
                double qx = px - ex * t, qy = py - ey * t;
                best = Math.Min(best, qx * qx + qy * qy);
                if (ys[i] > y != ys[j] > y && x < ex * (y - ys[i]) / ey + xs[i]) inside = !inside;
            }
            return inside ? -Math.Sqrt(best) : Math.Sqrt(best);
        }

        // ---------- Win32 ----------

        private const int WH_MOUSE_LL = 14;
        private const int WM_MOUSEWHEEL = 0x020A, WM_MOUSEHWHEEL = 0x020E;
        private const uint WM_QUIT = 0x0012;

        private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam, lParam;
            public uint time;
            public int x, y;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    }
}
