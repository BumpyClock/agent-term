using System;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Composition;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using WinRT;

namespace AgentTerm_App;

public sealed partial class TerminalSurface
{
    private sealed unsafe class SwapChainSink : IPanePresenter
    {
        private readonly CanvasDevice _device;
        private readonly CanvasSwapChain _swapChain;
        private nint _dxgiSwapChain;
        private CanvasRenderTarget? _backBuffer;

        public ICompositionSurface Surface { get; }

        internal SwapChainSink(CanvasDevice device, Compositor compositor)
        {
            _device = device;
            _swapChain = new CanvasSwapChain(device, 1, 1, 96, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, CanvasAlphaMode.Premultiplied);
            var iid = new Guid("790A45F7-0D42-4876-983A-0A55CFE6F4AA"); // IDXGISwapChain1
            try
            {
                _swapChain.As<ICanvasResourceWrapperNative>().GetNativeResource(0, 0, in iid, out _dxgiSwapChain);
                Surface = CreateSurface(compositor);
            }
            catch
            {
                if (_dxgiSwapChain != 0) Marshal.Release(_dxgiSwapChain);
                _swapChain.Dispose();
                throw;
            }
        }

        private ICompositionSurface CreateSurface(Compositor compositor)
        {
            compositor.As<ICompositorSwapChainInterop>().CreateCompositionSurfaceForSwapChain(_dxgiSwapChain, out var surface);
            try { return MarshalInterface<ICompositionSurface>.FromAbi(surface); }
            finally { Marshal.Release(surface); }
        }

        public CanvasRenderTarget CreateRaster(float width, float height, float dpi)
        {
            var raster = new CanvasRenderTarget(_device, width, height, dpi);
            try
            {
                _backBuffer?.Dispose();
                _backBuffer = null;
                var size = raster.SizeInPixels;
                _swapChain.ResizeBuffers(size.Width, size.Height, 96);
                _backBuffer = OpenBackBuffer();
                return raster;
            }
            catch
            {
                raster.Dispose();
                throw;
            }
        }

        private CanvasRenderTarget OpenBackBuffer()
        {
            var iid = new Guid("CAFCB56C-6AC3-4889-BF47-9E23BBD260EC"); // IDXGISurface
            nint dxgiSurface;
            var getBuffer = (delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)(*(nint**)_dxgiSwapChain)[9];
            Marshal.ThrowExceptionForHR(getBuffer(_dxgiSwapChain, 0, &iid, &dxgiSurface));
            try
            {
                using var surface = Direct3DSurface(dxgiSurface);
                return CanvasRenderTarget.CreateFromDirect3D11Surface(_device, surface, 96);
            }
            finally { Marshal.Release(dxgiSurface); }
        }

        public bool Present(CanvasRenderTarget raster, Rect dirtyPixels)
        {
            var left = (int)dirtyPixels.X;
            var top = (int)dirtyPixels.Y;
            var width = (int)dirtyPixels.Width;
            var height = (int)dirtyPixels.Height;
            _backBuffer!.CopyPixelsFromBitmap(raster, left, top, left, top, width, height);

            // Present1 requires every pixel of the reported rectangle, including transparent pixels, to be current.
            var dirty = stackalloc int[4] { left, top, left + width, top + height };
            var parameters = new PresentParameters { DirtyRectCount = 1, DirtyRects = dirty };
            var present = (delegate* unmanaged[Stdcall]<nint, uint, uint, PresentParameters*, int>)(*(nint**)_dxgiSwapChain)[22];
            Marshal.ThrowExceptionForHR(present(_dxgiSwapChain, 0, 0, &parameters));
            return true;
        }

        public bool TryCompletePresent() => true;
        public bool IsDeviceLost(int hresult) => _device.IsDeviceLost(hresult);

        public void Dispose()
        {
            _backBuffer?.Dispose();
            _backBuffer = null;
            if (_dxgiSwapChain != 0) Marshal.Release(_dxgiSwapChain);
            _dxgiSwapChain = 0;
            _swapChain.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PresentParameters
        {
            public uint DirtyRectCount;
            public int* DirtyRects;
            public nint ScrollRect;
            public nint ScrollOffset;
        }

        [ComImport, Guid("5F10688D-EA55-4D55-A3B0-4DDB55C0C20A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICanvasResourceWrapperNative
        {
            void GetNativeResource(nint device, float dpi, in Guid iid, out nint resource);
        }

        [ComImport, Guid("FC084699-67D8-40E1-ADE7-08901D84FFDA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICompositorSwapChainInterop
        {
            void CreateGraphicsDevice(nint device, out nint graphicsDevice);
            void CreateCompositionSurfaceForHandle(nint handle, out nint surface);
            void CreateCompositionSurfaceForSwapChain(nint swapChain, out nint surface);
        }
    }
}
