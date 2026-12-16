using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32.SafeHandles;

namespace WpfRenderBench.Interop
{
    /// <summary>
    /// Live D3D12, D3D11.4, and D3D9Ex GPU producers for Milestone 5 WpfRenderBench visual scenes and benchmarks.
    /// </summary>
    internal static unsafe class NativeD3D
    {
        public static readonly Guid IID_IDXGIFactory4 = new("1bc6ea02-ef36-464f-bf0c-21ca39e5168a");
        public static readonly Guid IID_IDXGIAdapter1 = new("29038f61-3839-4626-91fd-086879011a05");
        public static readonly Guid IID_ID3D12Device = new("189819f1-1db6-4b57-be54-1821339b85f7");
        public static readonly Guid IID_ID3D12CommandQueue = new("0ec870a6-5d7e-4c22-8cfc-5baae07616ed");
        public static readonly Guid IID_ID3D12CommandAllocator = new("6102dee4-af59-4b09-b999-b44d73f09b24");
        public static readonly Guid IID_ID3D12GraphicsCommandList = new("5b160d0f-ac1b-4185-8ba8-b3ae42a5a455");
        public static readonly Guid IID_ID3D12Resource = new("696442be-a72e-4059-bc79-5b5c98040fad");
        public static readonly Guid IID_ID3D12Fence = new("0a753dcf-c4d8-4b91-adf6-be5a60d95a76");
        public static readonly Guid IID_ID3D12DescriptorHeap = new("8efb471d-616c-4f49-90f7-127bb763fa51");
        public static readonly Guid IID_ID3D12InfoQueue = new("0742a90b-c387-483f-b946-30a7e4e61458");

        public static readonly Guid IID_ID3D11Device5 = new("8ffde202-a0e7-45df-9e01-e837801b5ea0");
        public static readonly Guid IID_ID3D11DeviceContext4 = new("917600da-f58c-4c33-98d8-3e15b390fa24");
        public static readonly Guid IID_ID3D11DeviceContext1 = new("bb2c6faa-b5fb-4082-8e6b-388b8cfa90e1");
        public static readonly Guid IID_IDXGIResource1 = new("30961379-4609-4a41-998e-54fe567ee0c1");
        public static readonly Guid IID_ID3D11Fence = new("affde9d1-1df7-4bb7-8a34-0f46251dab80");

        [DllImport("dxgi.dll")]
        public static extern int CreateDXGIFactory1(in Guid riid, out IntPtr ppFactory);

        [DllImport("d3d12.dll")]
        public static extern int D3D12CreateDevice(IntPtr pAdapter, int minimumFeatureLevel, in Guid riid, out IntPtr ppDevice);

        [DllImport("d3d11.dll")]
        public static extern int D3D11CreateDevice(
            IntPtr pAdapter, int driverType, IntPtr software, uint flags,
            int* pFeatureLevels, uint featureLevels, uint sdkVersion,
            out IntPtr ppDevice, out int pFeatureLevel, out IntPtr ppImmediateContext);

        [DllImport("d3d9.dll")]
        public static extern int Direct3DCreate9Ex(uint sdkVersion, out IntPtr ppD3D);

        [DllImport("wpfgfx_cor3.dll")]
        public static extern int GraphicsSurfaceImage_GetNativeDevice(IntPtr pSurfaceSet, out IntPtr ppD3D12Device);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr CreateEventW(IntPtr lpEventAttributes, int bManualReset, int bInitialState, IntPtr lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern int CloseHandle(IntPtr hObject);

        public static void CheckHr(int hr, string context)
        {
            if (hr < 0)
            {
                throw new InvalidOperationException($"{context} failed with HRESULT 0x{hr:X8}");
            }
        }

        public static void ReleaseCom(IntPtr ptr)
        {
            if (ptr != IntPtr.Zero)
            {
                var vtbl = *(void***)ptr;
                ((delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[2])(ptr);
            }
        }

        public static IntPtr QueryInterface(IntPtr ptr, in Guid iid)
        {
            var vtbl = *(void***)ptr;
            Guid local = iid;
            IntPtr result = IntPtr.Zero;
            CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtbl[0])(ptr, &local, &result), "QueryInterface");
            return result;
        }

        public static IntPtr FindAdapterByLuid(long luid)
        {
            CheckHr(CreateDXGIFactory1(IID_IDXGIFactory4, out IntPtr factory), "CreateDXGIFactory1");
            try
            {
                var fVtbl = *(void***)factory;
                if (luid != 0)
                {
                    Guid iid = IID_IDXGIAdapter1;
                    IntPtr adapter = IntPtr.Zero;
                    int hr = ((delegate* unmanaged[Stdcall]<IntPtr, long, Guid*, IntPtr*, int>)fVtbl[26])(factory, luid, &iid, &adapter);
                    if (hr >= 0 && adapter != IntPtr.Zero) return adapter;
                }
                IntPtr fallback = IntPtr.Zero;
                CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)fVtbl[12])(factory, 0, &fallback), "EnumAdapters1(0)");
                return fallback;
            }
            finally
            {
                ReleaseCom(factory);
            }
        }

        public static List<string> CheckWpfD3D12InfoQueueErrors()
        {
            var errors = new List<string>();
            if (GraphicsSurfaceImage_GetNativeDevice(IntPtr.Zero, out IntPtr dev) < 0 || dev == IntPtr.Zero)
            {
                return errors;
            }
            try
            {
                var vtbl = *(void***)dev;
                Guid iid = IID_ID3D12InfoQueue;
                IntPtr infoQueue = IntPtr.Zero;
                if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtbl[0])(dev, &iid, &infoQueue) < 0 || infoQueue == IntPtr.Zero)
                {
                    return errors;
                }
                try
                {
                    var qVtbl = *(void***)infoQueue;
                    ulong count = ((delegate* unmanaged[Stdcall]<IntPtr, ulong>)qVtbl[8])(infoQueue);
                    for (ulong i = 0; i < count; i++)
                    {
                        nuint byteLen = 0;
                        ((delegate* unmanaged[Stdcall]<IntPtr, ulong, IntPtr, nuint*, int>)qVtbl[5])(infoQueue, i, IntPtr.Zero, &byteLen);
                        if (byteLen < 32) continue;
                        IntPtr buf = Marshal.AllocHGlobal((int)byteLen);
                        try
                        {
                            if (((delegate* unmanaged[Stdcall]<IntPtr, ulong, IntPtr, nuint*, int>)qVtbl[5])(infoQueue, i, buf, &byteLen) >= 0)
                            {
                                int severity = Marshal.ReadInt32(buf, 4);
                                int id = Marshal.ReadInt32(buf, 8);
                                if (severity <= 1)
                                {
                                    IntPtr descPtr = Marshal.ReadIntPtr(buf, 16);
                                    string msg = descPtr != IntPtr.Zero ? (Marshal.PtrToStringAnsi(descPtr) ?? "") : "";
                                    errors.Add($"[Sev={severity} ID={id}] {msg}");
                                }
                            }
                        }
                        finally { Marshal.FreeHGlobal(buf); }
                    }
                }
                finally { ReleaseCom(infoQueue); }
            }
            finally { ReleaseCom(dev); }
            return errors;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D12CommandQueueDesc { public int Type; public int Priority; public int Flags; public uint NodeMask; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D12HeapProperties { public int Type; public int CPUPageProperty; public int MemoryPoolPreference; public uint CreationNodeMask; public uint VisibleNodeMask; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D12ResourceDesc { public int Dimension; public ulong Alignment; public ulong Width; public uint Height; public ushort DepthOrArraySize; public ushort MipLevels; public uint Format; public uint SampleCount; public uint SampleQuality; public int Layout; public int Flags; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D12DescriptorHeapDesc { public int Type; public uint NumDescriptors; public int Flags; public uint NodeMask; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D12CpuDescriptorHandle { public nuint Ptr; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D12ResourceBarrier { public int Type; public int Flags; public IntPtr Resource; public uint Subresource; public int StateBefore; public int StateAfter; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Win32Rect { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D11Texture2DDesc
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality;
        public int Usage;
        public uint BindFlags, CPUAccessFlags, MiscFlags;
    }

    internal sealed unsafe class BenchD3D12Producer : IDisposable
    {
        private const int RING = 4;
        private IntPtr _device, _queue, _cmdList, _rtvHeap, _fence, _releaseFence, _event;
        private readonly IntPtr[] _allocators = new IntPtr[RING];
        private readonly ulong[] _allocFence = new ulong[RING];
        private int _allocIdx;
        private ulong _fenceValue;
        private bool _disposed;

        private BenchD3D12Producer() { }

        public static BenchD3D12Producer Create(long adapterLuid)
        {
            var p = new BenchD3D12Producer();
            IntPtr adapter = NativeD3D.FindAdapterByLuid(adapterLuid);
            try
            {
                NativeD3D.CheckHr(NativeD3D.D3D12CreateDevice(adapter, 0xb000, NativeD3D.IID_ID3D12Device, out p._device), "D3D12CreateDevice");
            }
            finally { NativeD3D.ReleaseCom(adapter); }

            var dVtbl = *(void***)p._device;
            var qDesc = new D3D12CommandQueueDesc { Type = 0 };
            Guid qIid = NativeD3D.IID_ID3D12CommandQueue;
            IntPtr queue = IntPtr.Zero;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, D3D12CommandQueueDesc*, Guid*, IntPtr*, int>)dVtbl[8])(p._device, &qDesc, &qIid, &queue), "CreateCommandQueue");
            p._queue = queue;

            Guid aIid = NativeD3D.IID_ID3D12CommandAllocator;
            for (int i = 0; i < RING; i++)
            {
                IntPtr alloc = IntPtr.Zero;
                NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, int, Guid*, IntPtr*, int>)dVtbl[9])(p._device, 0, &aIid, &alloc), "CreateCommandAllocator");
                p._allocators[i] = alloc;
            }

            Guid clIid = NativeD3D.IID_ID3D12GraphicsCommandList;
            IntPtr cmdList = IntPtr.Zero;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, uint, int, IntPtr, IntPtr, Guid*, IntPtr*, int>)dVtbl[12])(p._device, 0, 0, p._allocators[0], IntPtr.Zero, &clIid, &cmdList), "CreateCommandList");
            p._cmdList = cmdList;
            var clVtbl = *(void***)p._cmdList;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, int>)clVtbl[9])(p._cmdList), "Close");

            var hDesc = new D3D12DescriptorHeapDesc { Type = 2, NumDescriptors = 1 };
            Guid hIid = NativeD3D.IID_ID3D12DescriptorHeap;
            IntPtr rtvHeap = IntPtr.Zero;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, D3D12DescriptorHeapDesc*, Guid*, IntPtr*, int>)dVtbl[14])(p._device, &hDesc, &hIid, &rtvHeap), "CreateDescriptorHeap");
            p._rtvHeap = rtvHeap;

            Guid fIid = NativeD3D.IID_ID3D12Fence;
            IntPtr fence = IntPtr.Zero;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, ulong, int, Guid*, IntPtr*, int>)dVtbl[36])(p._device, 0, 1, &fIid, &fence), "CreateFence(SHARED)");
            p._fence = fence;
            p._event = NativeD3D.CreateEventW(IntPtr.Zero, 0, 0, IntPtr.Zero);
            return p;
        }

        public SafeFileHandle CreateProducerFenceHandle() => CreateSharedHandle(_fence);

        public void OpenReleaseFence(SafeHandle releaseHandle)
        {
            var dVtbl = *(void***)_device;
            Guid fIid = NativeD3D.IID_ID3D12Fence;
            IntPtr rel = IntPtr.Zero;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)dVtbl[32])(_device, releaseHandle.DangerousGetHandle(), &fIid, &rel), "OpenSharedHandle(releaseFence)");
            _releaseFence = rel;
        }

        public void WaitQueueReleaseFence(ulong value)
        {
            if (_releaseFence == IntPtr.Zero || value == 0) return;
            var qVtbl = *(void***)_queue;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, ulong, int>)qVtbl[15])(_queue, _releaseFence, value), "Queue.Wait(releaseFence)");
        }

        public IntPtr CreateSharedTexture(int width, int height, uint dxgiFormat, uint sampleCount = 1)
        {
            var dVtbl = *(void***)_device;
            var heap = new D3D12HeapProperties { Type = 1 };
            var desc = new D3D12ResourceDesc
            {
                Dimension = 3,
                Width = (ulong)width,
                Height = (uint)height,
                DepthOrArraySize = 1,
                MipLevels = 1,
                Format = dxgiFormat,
                SampleCount = sampleCount,
                SampleQuality = 0,
                Layout = 0,
                Flags = sampleCount > 1 ? 1 : (1 | 4), // MSAA cannot combine with ALLOW_SIMULTANEOUS_ACCESS
            };
            Guid rIid = NativeD3D.IID_ID3D12Resource;
            IntPtr res = IntPtr.Zero;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, D3D12HeapProperties*, int, D3D12ResourceDesc*, int, IntPtr, Guid*, IntPtr*, int>)dVtbl[27])(
                _device, &heap, 1 /* SHARED */, &desc, 0 /* COMMON */, IntPtr.Zero, &rIid, &res), "CreateCommittedResource");
            return res;
        }

        public SafeFileHandle CreateSharedHandle(IntPtr obj)
        {
            var dVtbl = *(void***)_device;
            IntPtr h = IntPtr.Zero;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, IntPtr, IntPtr*, int>)dVtbl[31])(
                _device, obj, IntPtr.Zero, 0x10000000u, IntPtr.Zero, &h), "CreateSharedHandle");
            return new SafeFileHandle(h, ownsHandle: true);
        }

        public ulong RenderBarsAndSignal(IntPtr resource, int width, int height, int frameIdx, float alpha = 1.0f, bool straightAlpha = false, ulong waitReleaseValue = 0)
        {
            if (waitReleaseValue > 0)
            {
                WaitQueueReleaseFence(waitReleaseValue);
            }

            int idx = _allocIdx++ % RING;
            if (_allocFence[idx] != 0)
            {
                WaitProducerFence(_allocFence[idx]);
            }

            var dVtbl = *(void***)_device;
            var hVtbl = *(void***)_rtvHeap;
            D3D12CpuDescriptorHandle rtv;
            ((delegate* unmanaged[Stdcall]<IntPtr, D3D12CpuDescriptorHandle*, D3D12CpuDescriptorHandle*>)hVtbl[9])(_rtvHeap, &rtv);
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, D3D12CpuDescriptorHandle, void>)dVtbl[20])(_device, resource, IntPtr.Zero, rtv);

            var aVtbl = *(void***)_allocators[idx];
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, int>)aVtbl[8])(_allocators[idx]), "Allocator.Reset");
            var clVtbl = *(void***)_cmdList;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)clVtbl[10])(_cmdList, _allocators[idx], IntPtr.Zero), "CmdList.Reset");

            var b0 = new D3D12ResourceBarrier { Type = 0, Flags = 0, Resource = resource, Subresource = 0xFFFFFFFFu, StateBefore = 0, StateAfter = 4 };
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, D3D12ResourceBarrier*, void>)clVtbl[26])(_cmdList, 1, &b0);

            float mul = straightAlpha ? 1.0f : alpha;
            float* bg = stackalloc float[4] { 0.08f * mul, 0.14f * mul, 0.28f * mul, straightAlpha ? 0.35f : alpha };
            ((delegate* unmanaged[Stdcall]<IntPtr, D3D12CpuDescriptorHandle, float*, uint, Win32Rect*, void>)clVtbl[48])(_cmdList, rtv, bg, 0, null);

            float phase = (frameIdx % 60) / 60.0f;
            int barW = Math.Max(4, width / 6);
            int shift = (int)(phase * barW);
            float* c = stackalloc float[4];
            for (int b = 0; b < 6; b++)
            {
                c[0] = ((b == 0 || b == 3 || b == 4) ? 0.92f : 0.15f) * mul;
                c[1] = ((b == 1 || b == 3 || b == 5) ? 0.88f : 0.20f) * mul;
                c[2] = ((b == 2 || b == 4 || b == 5) ? 0.95f : 0.18f) * mul;
                c[3] = alpha;
                int x0 = (b * barW + shift) % width;
                int x1 = Math.Min(width, x0 + barW - 8);
                if (x1 > x0)
                {
                    var rc = new Win32Rect { Left = x0, Top = height / 6, Right = x1, Bottom = height - height / 6 };
                    ((delegate* unmanaged[Stdcall]<IntPtr, D3D12CpuDescriptorHandle, float*, uint, Win32Rect*, void>)clVtbl[48])(_cmdList, rtv, c, 1, &rc);
                }
            }

            var b1 = new D3D12ResourceBarrier { Type = 0, Flags = 0, Resource = resource, Subresource = 0xFFFFFFFFu, StateBefore = 4, StateAfter = 0 };
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, D3D12ResourceBarrier*, void>)clVtbl[26])(_cmdList, 1, &b1);

            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, int>)clVtbl[9])(_cmdList), "CmdList.Close");

            var qVtbl = *(void***)_queue;
            IntPtr list = _cmdList;
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, void>)qVtbl[10])(_queue, 1, &list);

            ulong nextVal = ++_fenceValue;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, ulong, int>)qVtbl[14])(_queue, _fence, nextVal), "Queue.Signal");
            _allocFence[idx] = nextVal;
            return nextVal;
        }

        public void WaitProducerFence(ulong value)
        {
            var fVtbl = *(void***)_fence;
            if (((delegate* unmanaged[Stdcall]<IntPtr, ulong>)fVtbl[8])(_fence) >= value) return;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, ulong, IntPtr, int>)fVtbl[9])(_fence, value, _event), "SetEventOnCompletion");
            NativeD3D.WaitForSingleObject(_event, 5000);
        }

        public void Drain()
        {
            if (_fenceValue > 0) WaitProducerFence(_fenceValue);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Drain();
            if (_event != IntPtr.Zero) { NativeD3D.CloseHandle(_event); _event = IntPtr.Zero; }
            NativeD3D.ReleaseCom(_releaseFence);
            NativeD3D.ReleaseCom(_fence);
            NativeD3D.ReleaseCom(_rtvHeap);
            NativeD3D.ReleaseCom(_cmdList);
            for (int i = 0; i < RING; i++) NativeD3D.ReleaseCom(_allocators[i]);
            NativeD3D.ReleaseCom(_queue);
            NativeD3D.ReleaseCom(_device);
        }
    }

    internal sealed unsafe class BenchD3D11Producer : IDisposable
    {
        private IntPtr _device, _device5, _ctx, _ctx4, _ctx1, _fence, _releaseFence;
        private ulong _fenceValue;
        private bool _disposed;

        private BenchD3D11Producer() { }

        public static BenchD3D11Producer Create(long adapterLuid)
        {
            var p = new BenchD3D11Producer();
            IntPtr adapter = NativeD3D.FindAdapterByLuid(adapterLuid);
            try
            {
                int fl = 0xb000;
                NativeD3D.CheckHr(NativeD3D.D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20u, &fl, 1, 7, out p._device, out _, out p._ctx), "D3D11CreateDevice");
            }
            finally { NativeD3D.ReleaseCom(adapter); }

            p._device5 = NativeD3D.QueryInterface(p._device, NativeD3D.IID_ID3D11Device5);
            p._ctx4 = NativeD3D.QueryInterface(p._ctx, NativeD3D.IID_ID3D11DeviceContext4);
            p._ctx1 = NativeD3D.QueryInterface(p._ctx, NativeD3D.IID_ID3D11DeviceContext1);

            var d5Vtbl = *(void***)p._device5;
            Guid fIid = NativeD3D.IID_ID3D11Fence;
            IntPtr fence = IntPtr.Zero;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, ulong, int, Guid*, IntPtr*, int>)d5Vtbl[68])(p._device5, 0, 2 /* D3D11_FENCE_FLAG_SHARED */, &fIid, &fence), "ID3D11Device5.CreateFence");
            p._fence = fence;
            return p;
        }

        public SafeFileHandle CreateProducerFenceHandle()
        {
            var fVtbl = *(void***)_fence;
            IntPtr h = IntPtr.Zero;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr, IntPtr*, int>)fVtbl[7])(_fence, IntPtr.Zero, 0x10000000u, IntPtr.Zero, &h), "ID3D11Fence.CreateSharedHandle");
            return new SafeFileHandle(h, ownsHandle: true);
        }

        public void OpenReleaseFence(SafeHandle releaseHandle)
        {
            var d5Vtbl = *(void***)_device5;
            Guid fIid = NativeD3D.IID_ID3D11Fence;
            IntPtr rel = IntPtr.Zero;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)d5Vtbl[67])(_device5, releaseHandle.DangerousGetHandle(), &fIid, &rel), "OpenSharedFence");
            _releaseFence = rel;
        }

        public IntPtr CreateSharedTexture(int width, int height, uint dxgiFormat)
        {
            var dVtbl = *(void***)_device;
            var desc = new D3D11Texture2DDesc
            {
                Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
                Format = dxgiFormat, SampleCount = 1, SampleQuality = 0, Usage = 0,
                BindFlags = 0x20u | 0x08u, CPUAccessFlags = 0, MiscFlags = 0x800u | 0x2u,
            };
            IntPtr tex = IntPtr.Zero;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, D3D11Texture2DDesc*, IntPtr, IntPtr*, int>)dVtbl[5])(_device, &desc, IntPtr.Zero, &tex), "CreateTexture2D");
            return tex;
        }

        public SafeFileHandle CreateSharedTextureHandle(IntPtr tex)
        {
            IntPtr res1 = NativeD3D.QueryInterface(tex, NativeD3D.IID_IDXGIResource1);
            try
            {
                var rVtbl = *(void***)res1;
                IntPtr h = IntPtr.Zero;
                NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr, IntPtr*, int>)rVtbl[13])(res1, IntPtr.Zero, 0x10000000u, IntPtr.Zero, &h), "CreateSharedHandle(D3D11)");
                return new SafeFileHandle(h, ownsHandle: true);
            }
            finally { NativeD3D.ReleaseCom(res1); }
        }

        public ulong RenderQuadrantsAndSignal(IntPtr tex, int width, int height, int frameIdx, ulong waitReleaseValue = 0)
        {
            var c4Vtbl = *(void***)_ctx4;
            if (_releaseFence != IntPtr.Zero && waitReleaseValue > 0)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, ulong, int>)c4Vtbl[148])(_ctx4, _releaseFence, waitReleaseValue);
            }

            var dVtbl = *(void***)_device;
            IntPtr rtv = IntPtr.Zero;
            NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)dVtbl[9])(_device, tex, IntPtr.Zero, &rtv), "CreateRenderTargetView");
            try
            {
                var cVtbl = *(void***)_ctx;
                var c1Vtbl = *(void***)_ctx1;
                float* bg = stackalloc float[4] { 0.05f, 0.22f, 0.16f, 1.0f };
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, void>)cVtbl[50])(_ctx, rtv, bg);

                int offset = (frameIdx * 6) % Math.Max(1, width / 2);
                float* q1 = stackalloc float[4] { 0.12f, 0.85f, 0.55f, 1.0f };
                float* q2 = stackalloc float[4] { 0.95f, 0.68f, 0.12f, 1.0f };
                float* q3 = stackalloc float[4] { 0.35f, 0.55f, 0.95f, 1.0f };
                var r1 = new Win32Rect { Left = 16 + offset / 2, Top = 16, Right = Math.Max(20, width / 2 - 8), Bottom = Math.Max(20, height / 2 - 8) };
                var r2 = new Win32Rect { Left = width / 2 + 8, Top = height / 2 + 8, Right = Math.Max(width / 2 + 12, width - 16 - offset / 2), Bottom = height - 16 };
                var r3 = new Win32Rect { Left = 16, Top = height / 2 + 8, Right = width / 2 - 8, Bottom = height - 16 };
                // ID3D11DeviceContext1::ClearView is vtable slot 132
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, Win32Rect*, uint, void>)c1Vtbl[132])(_ctx1, rtv, q1, &r1, 1);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, Win32Rect*, uint, void>)c1Vtbl[132])(_ctx1, rtv, q2, &r2, 1);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, Win32Rect*, uint, void>)c1Vtbl[132])(_ctx1, rtv, q3, &r3, 1);

                ulong nextVal = ++_fenceValue;
                NativeD3D.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, ulong, int>)c4Vtbl[147])(_ctx4, _fence, nextVal), "ID3D11DeviceContext4.Signal");
                ((delegate* unmanaged[Stdcall]<IntPtr, void>)cVtbl[111])(_ctx);
                return nextVal;
            }
            finally { NativeD3D.ReleaseCom(rtv); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            NativeD3D.ReleaseCom(_releaseFence);
            NativeD3D.ReleaseCom(_fence);
            NativeD3D.ReleaseCom(_ctx1);
            NativeD3D.ReleaseCom(_ctx4);
            NativeD3D.ReleaseCom(_ctx);
            NativeD3D.ReleaseCom(_device5);
            NativeD3D.ReleaseCom(_device);
        }
    }

    /// <summary>
    /// Legacy D3D9Ex producer for apples-to-apples D3DImage v1 vs GraphicsSurfaceImage v2 benchmarking.
    /// </summary>
    internal sealed unsafe class BenchD3D9LegacyProducer : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct D3DPresentParameters
        {
            public uint BackBufferWidth, BackBufferHeight, BackBufferFormat, BackBufferCount;
            public uint MultiSampleType, MultiSampleQuality, SwapEffect;
            public IntPtr hDeviceWindow;
            public int Windowed, EnableAutoDepthStencil;
            public uint AutoDepthStencilFormat, Flags, FullScreen_RefreshRateInHz, PresentationInterval;
        }

        private IntPtr _d3d9Ex, _deviceEx, _surface;
        private bool _disposed;

        public IntPtr Surface => _surface;

        public static BenchD3D9LegacyProducer? TryCreate(IntPtr hwnd, int width, int height)
        {
            if (NativeD3D.Direct3DCreate9Ex(32, out IntPtr d3d9Ex) < 0 || d3d9Ex == IntPtr.Zero)
            {
                return null;
            }

            var p = new BenchD3D9LegacyProducer { _d3d9Ex = d3d9Ex };
            var d3dVtbl = *(void***)d3d9Ex;
            var pp = new D3DPresentParameters
            {
                BackBufferWidth = 1, BackBufferHeight = 1, BackBufferFormat = 21,
                BackBufferCount = 1, SwapEffect = 1, hDeviceWindow = hwnd, Windowed = 1,
            };
            IntPtr devEx = IntPtr.Zero;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, IntPtr, uint, D3DPresentParameters*, IntPtr, IntPtr*, int>)d3dVtbl[20])(
                d3d9Ex, 0, 1, hwnd, 0x40 | 0x04 | 0x02, &pp, IntPtr.Zero, &devEx);
            p._deviceEx = devEx;
            if (hr < 0 || p._deviceEx == IntPtr.Zero)
            {
                p.Dispose();
                return null;
            }

            var devVtbl = *(void***)p._deviceEx;
            IntPtr surf = IntPtr.Zero;
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, uint, int, IntPtr*, IntPtr*, int>)devVtbl[28])(
                p._deviceEx, (uint)width, (uint)height, 21, 0, 0, 0, &surf, null);
            p._surface = surf;
            if (hr < 0 || p._surface == IntPtr.Zero)
            {
                p.Dispose();
                return null;
            }

            return p;
        }

        public void RenderFrame(int frameIdx)
        {
            var devVtbl = *(void***)_deviceEx;
            uint argb = 0xFF000000u | ((uint)((frameIdx * 17) & 0xFF) << 16) | ((uint)((frameIdx * 7 + 80) & 0xFF) << 8) | 0xC0u;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, int>)devVtbl[35])(_deviceEx, _surface, IntPtr.Zero, argb);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            NativeD3D.ReleaseCom(_surface);
            NativeD3D.ReleaseCom(_deviceEx);
            NativeD3D.ReleaseCom(_d3d9Ex);
        }
    }
}
