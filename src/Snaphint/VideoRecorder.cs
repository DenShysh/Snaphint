using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Snaphint
{
    /// <summary>
    /// Records a screen area to an H.264 MP4 with Media Foundation. One thread grabs frames on a fixed
    /// clock (with the mouse cursor, a mark while a button is down and an arrow while scrolling), another encodes them, so a slow
    /// encoder only drops frames and never shifts the timing.
    /// </summary>
    public sealed class VideoRecorder
    {
        /// <summary>Encoders take sizes up to about 4K; larger areas are refused before recording.</summary>
        public const int MaxWidth = 4096, MaxHeight = 2304;

        private readonly Int32Rect _area;
        private readonly int _fps;
        private readonly TimeSpan _maxLength;
        private readonly string _target;
        private readonly BlockingCollection<Frame> _frames;
        private readonly ConcurrentBag<byte[]> _pool = new();
        private readonly ManualResetEventSlim _stop = new(false);
        private readonly Stopwatch _clock = new();
        private readonly TaskCompletionSource<string> _done = new();
        private int _started;
        private int _captured, _dropped;

        /// <summary>Frames grabbed, and frames skipped because capture or encoding fell behind.</summary>
        public int FramesCaptured => _captured;
        public int FramesDropped => _dropped;

        /// <summary>True when frames come from DXGI Desktop Duplication rather than the slower GDI fallback.</summary>
        public bool UsesDuplication { get; private set; }

        private readonly struct Frame
        {
            public Frame(byte[] pixels, long time) { Pixels = pixels; Time = time; }
            public byte[] Pixels { get; }
            public long Time { get; } // 100 ns units
        }

        /// <param name="area">Screen area in physical pixels; width and height are rounded down to even numbers.</param>
        public VideoRecorder(Int32Rect area, int fps, TimeSpan maxLength, string target)
        {
            _area = new Int32Rect(area.X, area.Y, area.Width & ~1, area.Height & ~1);
            if (_area.Width < 2 || _area.Height < 2) throw new ArgumentException("Area too small", nameof(area));
            _fps = fps;
            _maxLength = maxLength;
            _target = target;
            long frameBytes = (long)_area.Width * _area.Height * 4;
            // Room for about a second of frames, but no more than ~300 MB of memory.
            int capacity = (int)Math.Max(4, Math.Min(fps, 300L * 1024 * 1024 / frameBytes));
            _frames = new BlockingCollection<Frame>(capacity);
        }

        /// <summary>The area actually recorded (even size).</summary>
        public Int32Rect Area => _area;

        public TimeSpan Elapsed => _clock.Elapsed;

        /// <summary>Completes with the saved file path, or fails with the reason.</summary>
        public Task<string> Completion => _done.Task;

        public void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) == 1) return;
            var encoder = new Thread(EncodeLoop) { IsBackground = true, Name = "Snaphint video encoder" };
            encoder.SetApartmentState(ApartmentState.MTA);
            encoder.Start();
            var capture = new Thread(CaptureLoop) { IsBackground = true, Name = "Snaphint video capture", Priority = ThreadPriority.AboveNormal };
            capture.Start();
        }

        public void Stop() => _stop.Set();

        // ---------- Capture ----------

        private void CaptureLoop()
        {
            int w = _area.Width, h = _area.Height;
            IntPtr screen = IntPtr.Zero, memDc = IntPtr.Zero, dib = IntPtr.Zero, old = IntPtr.Zero;
            var cursors = new Dictionary<IntPtr, (int X, int Y)>();
            DesktopDuplication? duplication = null;
            using var scroll = new ScrollMark();
            timeBeginPeriod(1);
            try
            {
                scroll.Start();
                screen = GetDC(IntPtr.Zero);
                double scale = Math.Max(1, GetDeviceCaps(screen, LOGPIXELSX) / 96.0);
                memDc = CreateCompatibleDC(screen);
                var info = new BITMAPINFOHEADER
                {
                    biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h, // top-down
                    biPlanes = 1,
                    biBitCount = 32,
                };
                dib = CreateDIBSection(memDc, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero) throw new InvalidOperationException("CreateDIBSection failed");
                old = SelectObject(memDc, dib);
                duplication = DesktopDuplication.TryCreate(_area);
                UsesDuplication = duplication != null;

                long interval = 10_000_000L / _fps;
                long total = (long)(_maxLength.Ticks / interval);
                long lastPress = long.MinValue;
                _clock.Start();

                for (long slot = 0; slot < total && !_stop.IsSet;)
                {
                    long now = _clock.Elapsed.Ticks;
                    long due = slot * interval;
                    if (now < due)
                    {
                        int waitMs = (int)((due - now) / 10_000);
                        if (waitMs > 1) _stop.Wait(waitMs - 1);
                        else Thread.SpinWait(200);
                        continue;
                    }
                    // Late by more than a frame: skip the missed slots, the player holds the last picture.
                    if (now - due >= interval)
                    {
                        _dropped += (int)(now / interval - slot);
                        slot = now / interval;
                    }
                    if (slot >= total) break;

                    if (duplication == null || !duplication.Grab(bits, w * 4))
                    {
                        // Fallback (area across monitors, old driver). CAPTUREBLT includes layered windows:
                        // tooltips, menus, hover pop-ups.
                        BitBlt(memDc, 0, 0, w, h, screen, _area.X, _area.Y, SRCCOPY | CAPTUREBLT);
                    }
                    DrawPointer(memDc, bits, w, h, cursors, ref lastPress, scroll, scale);

                    if (!_pool.TryTake(out var buffer)) buffer = new byte[w * h * 4];
                    Marshal.Copy(bits, buffer, 0, buffer.Length);
                    if (_frames.TryAdd(new Frame(buffer, slot * interval)))
                    {
                        _captured++;
                    }
                    else
                    {
                        _pool.Add(buffer); // encoder busy: drop the frame
                        _dropped++;
                    }
                    slot++;
                }
            }
            catch (Exception ex)
            {
                _done.TrySetException(ex);
            }
            finally
            {
                _clock.Stop();
                _frames.CompleteAdding();
                timeEndPeriod(1);
                if (old != IntPtr.Zero) SelectObject(memDc, old);
                duplication?.Dispose();
                if (dib != IntPtr.Zero) DeleteObject(dib);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
            }
        }

        private const int ClickRadius = 18;
        private const long ClickAfterglow = 2_500_000; // a quick click stays visible for 0.25 s

        /// <summary>Draws a yellow mark while a mouse button is down (and briefly after), the scroll arrow, then the cursor.</summary>
        private unsafe void DrawPointer(IntPtr memDc, IntPtr bits, int w, int h,
            Dictionary<IntPtr, (int X, int Y)> hotspots, ref long lastPress, ScrollMark scroll, double scale)
        {
            var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            if (!GetCursorInfo(ref ci)) return;
            int cx = ci.ptScreenPos.X - _area.X, cy = ci.ptScreenPos.Y - _area.Y;

            long now = _clock.Elapsed.Ticks;
            bool down = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0 || (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0;
            if (down) lastPress = now;
            if (lastPress != long.MinValue && now - lastPress <= ClickAfterglow)
            {
                // Blend 45% yellow into a disc around the pointer.
                byte* p = (byte*)bits;
                int r2 = ClickRadius * ClickRadius;
                for (int y = Math.Max(0, cy - ClickRadius); y <= Math.Min(h - 1, cy + ClickRadius); y++)
                {
                    for (int x = Math.Max(0, cx - ClickRadius); x <= Math.Min(w - 1, cx + ClickRadius); x++)
                    {
                        int dx = x - cx, dy = y - cy;
                        if (dx * dx + dy * dy > r2) continue;
                        byte* px = p + ((long)y * w + x) * 4; // B, G, R
                        px[0] = (byte)(px[0] * 0.55 + 0x20 * 0.45);
                        px[1] = (byte)(px[1] * 0.55 + 0xD0 * 0.45);
                        px[2] = (byte)(px[2] * 0.55 + 0xFF * 0.45);
                    }
                }
            }

            scroll.Draw(bits, w, h, cx, cy, scale);

            if ((ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero) return;
            if (!hotspots.TryGetValue(ci.hCursor, out var hot))
            {
                hot = (0, 0);
                if (GetIconInfo(ci.hCursor, out var ii))
                {
                    hot = (ii.xHotspot, ii.yHotspot);
                    if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                    if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
                }
                hotspots[ci.hCursor] = hot;
            }
            DrawIconEx(memDc, cx - hot.X, cy - hot.Y, ci.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
        }

        // ---------- Encoding ----------

        private void EncodeLoop()
        {
            var temp = Path.Combine(Path.GetTempPath(), "Snaphint", Guid.NewGuid().ToString("N") + ".mp4");
            bool started = false;
            IMFSinkWriter? writer = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
                MF.MFStartup(MF.Version, 0);
                started = true;

                int stream;
                try
                {
                    writer = CreateWriter(temp, hardware: true, out stream);
                }
                catch (COMException)
                {
                    // Some hardware encoders refuse a size or format: the built-in software encoder takes anything.
                    TryDelete(temp);
                    writer = CreateWriter(temp, hardware: false, out stream);
                }

                int w = _area.Width, h = _area.Height, stride = w * 4, length = stride * h;
                long duration = 10_000_000L / _fps;
                int written = 0;
                foreach (var frame in _frames.GetConsumingEnumerable())
                {
                    MF.MFCreateMemoryBuffer(length, out var buffer);
                    buffer.Lock(out var dst, out _, out _);
                    try
                    {
                        // Media Foundation expects RGB32 bottom-up: copy the rows in reverse.
                        for (int y = 0; y < h; y++)
                            Marshal.Copy(frame.Pixels, (h - 1 - y) * stride, dst + y * stride, stride);
                    }
                    finally
                    {
                        buffer.Unlock();
                    }
                    buffer.SetCurrentLength(length);
                    _pool.Add(frame.Pixels);

                    MF.MFCreateSample(out var sample);
                    sample.AddBuffer(buffer);
                    sample.SetSampleTime(frame.Time);
                    sample.SetSampleDuration(duration);
                    writer.WriteSample(stream, sample);
                    Marshal.ReleaseComObject(sample);
                    Marshal.ReleaseComObject(buffer);
                    written++;
                }

                if (written == 0) throw new InvalidOperationException(Loc.S("Не записано жодного кадру.", "No frames were recorded."));
                writer.Finalize_();
                Marshal.ReleaseComObject(writer);
                writer = null;

                Directory.CreateDirectory(Path.GetDirectoryName(_target)!);
                if (File.Exists(_target)) File.Delete(_target);
                File.Move(temp, _target);
                _done.TrySetResult(_target);
            }
            catch (Exception ex)
            {
                _stop.Set();
                // Keep draining so the capture thread never blocks.
                foreach (var _ in _frames.GetConsumingEnumerable()) { }
                _done.TrySetException(ex);
            }
            finally
            {
                if (writer != null) Marshal.ReleaseComObject(writer);
                if (started) MF.MFShutdown();
                TryDelete(temp);
            }
        }

        private IMFSinkWriter CreateWriter(string path, bool hardware, out int stream)
        {
            int w = _area.Width, h = _area.Height;
            MF.MFCreateAttributes(out var attributes, 1);
            var key = MF.READWRITE_ENABLE_HARDWARE_TRANSFORMS;
            attributes.SetUINT32(ref key, hardware ? 1 : 0);
            MF.MFCreateSinkWriterFromURL(path, IntPtr.Zero, attributes, out var writer);
            Marshal.ReleaseComObject(attributes);

            try
            {
                // Screen content needs a generous bitrate to keep small text sharp while scrolling.
                long bitrate = Math.Max(4_000_000L, Math.Min(40_000_000L, (long)(w * (long)h * _fps * 0.15)));
                var output = VideoType(MF.VideoFormat_H264, w, h);
                Set(output, MF.MT_AVG_BITRATE, (int)bitrate);
                Set(output, MF.MT_MPEG2_PROFILE, MF.H264ProfileHigh);
                writer.AddStream(output, out stream);
                Marshal.ReleaseComObject(output);

                var input = VideoType(MF.VideoFormat_RGB32, w, h);
                writer.SetInputMediaType(stream, input, IntPtr.Zero);
                Marshal.ReleaseComObject(input);

                writer.BeginWriting();
                return writer;
            }
            catch
            {
                Marshal.ReleaseComObject(writer);
                throw;
            }
        }

        private IMFMediaType VideoType(Guid subtype, int w, int h)
        {
            MF.MFCreateMediaType(out var type);
            var major = MF.MediaType_Video;
            var k1 = MF.MT_MAJOR_TYPE;
            type.SetGUID(ref k1, ref major);
            var k2 = MF.MT_SUBTYPE;
            type.SetGUID(ref k2, ref subtype);
            Set(type, MF.MT_INTERLACE_MODE, MF.InterlaceProgressive);
            var k3 = MF.MT_FRAME_SIZE;
            type.SetUINT64(ref k3, MF.Pack(w, h));
            var k4 = MF.MT_FRAME_RATE;
            type.SetUINT64(ref k4, MF.Pack(_fps, 1));
            var k5 = MF.MT_PIXEL_ASPECT_RATIO;
            type.SetUINT64(ref k5, MF.Pack(1, 1));
            return type;
        }

        private static void Set(IMFMediaType type, Guid key, int value) => type.SetUINT32(ref key, value);

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { /* temp file, not important */ }
        }

        // ---------- Win32 ----------

        private const int SRCCOPY = 0x00CC0020;
        private const int CAPTUREBLT = 0x40000000;
        private const int CURSOR_SHOWING = 0x1;
        private const int DI_NORMAL = 0x3;
        private const int LOGPIXELSX = 88;
        private const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02;

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct CURSORINFO
        {
            public int cbSize, flags;
            public IntPtr hCursor;
            public POINT ptScreenPos;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ICONINFO
        {
            public bool fIcon;
            public int xHotspot, yHotspot;
            public IntPtr hbmMask, hbmColor;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO info);
        [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out ICONINFO info);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")]
        private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int cx, int cy, int step, IntPtr brush, int flags);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr dc, int index);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER info, int usage, out IntPtr bits, IntPtr section, int offset);
        [DllImport("gdi32.dll")]
        private static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        [DllImport("winmm.dll")] private static extern int timeBeginPeriod(int ms);
        [DllImport("winmm.dll")] private static extern int timeEndPeriod(int ms);
    }
}
