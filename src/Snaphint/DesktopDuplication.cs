using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace Snaphint
{
    /// <summary>
    /// Fast screen capture for video through the DXGI Desktop Duplication API (Windows 8+): the GPU hands over
    /// the finished desktop picture, including tooltips and menus, without the slow GDI read-back.
    /// Works when the area lies on one monitor; otherwise <see cref="TryCreate"/> returns null and the
    /// recorder falls back to GDI. COM calls go straight through the vtables, so no interop library is needed.
    /// </summary>
    internal sealed class DesktopDuplication : IDisposable
    {
        private const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
        private const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
        private const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);

        private static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
        private static readonly Guid IID_IDXGIOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
        private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

        private readonly int _x, _y, _w, _h; // area relative to the monitor
        private IntPtr _device, _context, _output1, _dup, _staging;

        private DesktopDuplication(int x, int y, int w, int h)
        {
            _x = x; _y = y; _w = w; _h = h;
        }

        /// <param name="area">Area in physical screen pixels.</param>
        public static DesktopDuplication? TryCreate(Int32Rect area)
        {
            DesktopDuplication? result = null;
            IntPtr factory = IntPtr.Zero;
            try
            {
                var iid = IID_IDXGIFactory1;
                if (CreateDXGIFactory1(ref iid, out factory) != 0) return null;
                for (int a = 0; ; a++)
                {
                    if (Call<EnumFn>(factory, 12)(factory, a, out var adapter) != 0) break; // EnumAdapters1
                    try
                    {
                        for (int o = 0; ; o++)
                        {
                            if (Call<EnumFn>(adapter, 7)(adapter, o, out var output) != 0) break; // EnumOutputs
                            try
                            {
                                Call<GetOutputDescFn>(output, 7)(output, out var desc);
                                var r = desc.DesktopCoordinates;
                                bool inside = desc.AttachedToDesktop && area.X >= r.Left && area.Y >= r.Top &&
                                              area.X + area.Width <= r.Right && area.Y + area.Height <= r.Bottom;
                                bool upright = desc.Rotation is 0 or 1; // unspecified or identity
                                if (!inside || !upright) continue;

                                var d = new DesktopDuplication(area.X - r.Left, area.Y - r.Top, area.Width, area.Height);
                                if (d.Init(adapter, output)) result = d;
                                else d.Dispose();
                                return result;
                            }
                            finally
                            {
                                Marshal.Release(output);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.Release(adapter);
                    }
                }
                return null;
            }
            catch
            {
                result?.Dispose();
                return null;
            }
            finally
            {
                if (factory != IntPtr.Zero) Marshal.Release(factory);
            }
        }

        private bool Init(IntPtr adapter, IntPtr output)
        {
            // Driver type UNKNOWN is required when an adapter is given; BGRA support matches the desktop format.
            if (D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out _device, out _, out _context) != 0)
                return false;
            var iid = IID_IDXGIOutput1;
            if (Marshal.QueryInterface(output, ref iid, out _output1) != 0) return false;
            if (!Duplicate()) return false;

            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = _w, Height = _h, MipLevels = 1, ArraySize = 1,
                Format = 87, // DXGI_FORMAT_B8G8R8A8_UNORM
                SampleCount = 1,
                Usage = 3, // STAGING
                CPUAccessFlags = 0x20000, // READ
            };
            if (Call<CreateTexture2DFn>(_device, 5)(_device, ref desc, IntPtr.Zero, out _staging) != 0) return false;

            // The first frame always carries the whole desktop; wait briefly for it.
            return Acquire(500) is 0;
        }

        private bool Duplicate()
        {
            if (_dup != IntPtr.Zero)
            {
                Marshal.Release(_dup);
                _dup = IntPtr.Zero;
            }
            return Call<DuplicateOutputFn>(_output1, 22)(_output1, _device, out _dup) == 0;
        }

        /// <summary>Copies a new desktop picture into the staging texture if there is one. 0 = new picture.</summary>
        private int Acquire(int timeoutMs)
        {
            int hr = Call<AcquireNextFrameFn>(_dup, 8)(_dup, timeoutMs, out _, out var resource);
            if (hr != 0) return hr;
            try
            {
                var iid = IID_ID3D11Texture2D;
                if (Marshal.QueryInterface(resource, ref iid, out var texture) == 0)
                {
                    var box = new D3D11_BOX { Left = _x, Top = _y, Front = 0, Right = _x + _w, Bottom = _y + _h, Back = 1 };
                    Call<CopySubresourceRegionFn>(_context, 46)(_context, _staging, 0, 0, 0, 0, texture, 0, ref box);
                    Marshal.Release(texture);
                }
            }
            finally
            {
                Marshal.Release(resource);
                Call<ReleaseFrameFn>(_dup, 14)(_dup);
            }
            return 0;
        }

        /// <summary>
        /// Writes the latest picture of the area into <paramref name="dest"/> (32-bit BGRA, top-down).
        /// An unchanged screen simply repeats the previous picture.
        /// </summary>
        public bool Grab(IntPtr dest, int destStride)
        {
            int hr = Acquire(0);
            if (hr == DXGI_ERROR_ACCESS_LOST)
            {
                // Desktop switch (UAC prompt, display mode change): start again, keep the last picture meanwhile.
                if (!Duplicate()) return false;
                Acquire(100);
            }
            else if (hr != 0 && hr != DXGI_ERROR_WAIT_TIMEOUT)
            {
                return false;
            }

            if (Call<MapFn>(_context, 14)(_context, _staging, 0, 1, 0, out var mapped) != 0) return false;
            try
            {
                int row = _w * 4;
                for (int y = 0; y < _h; y++)
                    CopyMemory(dest + y * destStride, mapped.pData + y * mapped.RowPitch, (UIntPtr)row);
            }
            finally
            {
                Call<UnmapFn>(_context, 15)(_context, _staging, 0);
            }
            return true;
        }

        public void Dispose()
        {
            foreach (var p in new[] { _staging, _dup, _output1, _context, _device })
                if (p != IntPtr.Zero) Marshal.Release(p);
            _staging = _dup = _output1 = _context = _device = IntPtr.Zero;
        }

        // ---------- Raw COM ----------

        private static T Call<T>(IntPtr obj, int slot) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size));

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumFn(IntPtr self, int index, out IntPtr item);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetOutputDescFn(IntPtr self, out DXGI_OUTPUT_DESC desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int DuplicateOutputFn(IntPtr self, IntPtr device, out IntPtr duplication);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int AcquireNextFrameFn(IntPtr self, int timeoutMs, out DXGI_OUTDUPL_FRAME_INFO info, out IntPtr resource);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ReleaseFrameFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateTexture2DFn(IntPtr self, ref D3D11_TEXTURE2D_DESC desc, IntPtr initialData, out IntPtr texture);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int MapFn(IntPtr self, IntPtr resource, int subresource, int mapType, int flags, out D3D11_MAPPED_SUBRESOURCE mapped);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void UnmapFn(IntPtr self, IntPtr resource, int subresource);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void CopySubresourceRegionFn(IntPtr self, IntPtr dest, int destSub, int x, int y, int z,
            IntPtr source, int sourceSub, ref D3D11_BOX box);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_OUTPUT_DESC
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public RECT DesktopCoordinates;
            [MarshalAs(UnmanagedType.Bool)] public bool AttachedToDesktop;
            public int Rotation;
            public IntPtr Monitor;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DXGI_OUTDUPL_FRAME_INFO
        {
            public long LastPresentTime, LastMouseUpdateTime;
            public int AccumulatedFrames, RectsCoalesced, ProtectedContentMaskedOut;
            public int PointerX, PointerY, PointerVisible;
            public int TotalMetadataBufferSize, PointerShapeBufferSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D11_TEXTURE2D_DESC
        {
            public int Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D11_MAPPED_SUBRESOURCE
        {
            public IntPtr pData;
            public int RowPitch, DepthPitch;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D11_BOX { public int Left, Top, Front, Right, Bottom, Back; }

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, int flags,
            IntPtr featureLevels, int featureLevelCount, int sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void CopyMemory(IntPtr dest, IntPtr src, UIntPtr count);
    }
}
