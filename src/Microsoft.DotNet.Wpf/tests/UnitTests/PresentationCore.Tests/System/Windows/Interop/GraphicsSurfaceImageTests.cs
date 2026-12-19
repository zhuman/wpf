// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace PresentationCore.Tests.System.Windows.Interop;

[Collection("GraphicsSurfaceImageTests")]
public sealed unsafe class GraphicsSurfaceImageTests
{
    private sealed class DummySafeHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public DummySafeHandle(IntPtr value, bool owns = false) : base(owns)
        {
            SetHandle(value);
        }

        protected override bool ReleaseHandle() => true;
    }

    private sealed class OwnedNtHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public OwnedNtHandle(IntPtr handle) : base(ownsHandle: true)
        {
            SetHandle(handle);
        }

        protected override bool ReleaseHandle() => NativeInterop.CloseHandle(handle);
    }

    [StaFact]
    public void Constructor_DefaultsAndProperties()
    {
        using var img = new GraphicsSurfaceImage();
        Assert.Equal(GraphicsSurfacePresentMode.FlipChainZeroCopy, img.PresentMode);
        Assert.NotEqual(0L, img.AdapterLuid);
        Assert.True(img.IsFrontBufferAvailable);
        Assert.Equal(0, img.PixelWidth);
        Assert.Equal(0, img.PixelHeight);
        Assert.Equal(0.0, img.Width);
        Assert.Equal(0.0, img.Height);
        Assert.Null(img.Metadata);
        Assert.Null(img.TryAcquireAvailableSlot());
        Assert.Null(img.CopyBackBuffer());
        Assert.Equal(0UL, img.GetCompletedReleaseFenceValue());

        using var copyImg = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.CopyDirtyRects, enableSoftwareFallback: true);
        Assert.Equal(GraphicsSurfacePresentMode.CopyDirtyRects, copyImg.PresentMode);
        Assert.NotEqual(0L, copyImg.AdapterLuid);
    }

    [StaFact]
    public void Constructor_InvalidPresentMode_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new GraphicsSurfaceImage((GraphicsSurfacePresentMode)99));
    }

    [StaFact]
    public void Freezable_CannotFreeze_AndCloneProducesDistinctInstance()
    {
        using var img = new GraphicsSurfaceImage();
        Assert.False(img.CanFreeze);
        Assert.Throws<InvalidOperationException>(() => img.Freeze());

        using var clone = (GraphicsSurfaceImage)img.Clone();
        Assert.NotSame(img, clone);
        Assert.Equal(img.PresentMode, clone.PresentMode);
    }

    [StaFact]
    public void DuplicateReleaseFenceHandle_ReturnsValidHandle()
    {
        using var img = new GraphicsSurfaceImage();
        using SafeHandle fenceHandle = img.DuplicateReleaseFenceHandle();
        Assert.NotNull(fenceHandle);
        Assert.False(fenceHandle.IsInvalid);
        Assert.False(fenceHandle.IsClosed);
    }

    [StaFact]
    public void Validation_NullAndInvalidArguments_ThrowExpectedExceptions()
    {
        using var img = new GraphicsSurfaceImage();
        using var invalidHandle = new DummySafeHandle(IntPtr.Zero);
        using var closedHandle = new DummySafeHandle(new IntPtr(0x1234));
        closedHandle.Dispose();

        var validDesc = new GraphicsSurfaceDescriptor
        {
            PixelWidth = 64,
            PixelHeight = 64,
            Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
            AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
            SampleCount = 1,
            DpiX = 96.0,
            DpiY = 96.0,
        };

        Assert.Throws<ArgumentNullException>(() => img.SetProducerFenceHandle(null!));
        Assert.Throws<ArgumentException>(() => img.SetProducerFenceHandle(invalidHandle));
        Assert.Throws<ArgumentException>(() => img.SetProducerFenceHandle(closedHandle));

        Assert.Throws<ArgumentNullException>(() => img.RegisterSurfaceHandle(null!, in validDesc));
        Assert.Throws<ArgumentException>(() => img.RegisterSurfaceHandle(invalidHandle, in validDesc));
        Assert.Throws<ArgumentException>(() => img.RegisterSurfaceHandle(closedHandle, in validDesc));

        Assert.Throws<ArgumentException>(() => img.RegisterDirect3D12Resource(IntPtr.Zero, in validDesc));

        Assert.Throws<ArgumentNullException>(() => img.Present(null!, 0));
        Assert.Throws<ArgumentNullException>(() => img.UnregisterSurface(null!));
    }

    [StaTheory]
    [InlineData(0, 64, GraphicsSurfaceFormat.B8G8R8A8_UNorm, GraphicsSurfaceAlphaMode.Premultiplied, 1, 96.0, 96.0)]
    [InlineData(-4, 64, GraphicsSurfaceFormat.B8G8R8A8_UNorm, GraphicsSurfaceAlphaMode.Premultiplied, 1, 96.0, 96.0)]
    [InlineData(64, 0, GraphicsSurfaceFormat.B8G8R8A8_UNorm, GraphicsSurfaceAlphaMode.Premultiplied, 1, 96.0, 96.0)]
    [InlineData(64, 64, (GraphicsSurfaceFormat)999, GraphicsSurfaceAlphaMode.Premultiplied, 1, 96.0, 96.0)]
    [InlineData(64, 64, GraphicsSurfaceFormat.B8G8R8A8_UNorm, (GraphicsSurfaceAlphaMode)99, 1, 96.0, 96.0)]
    [InlineData(64, 64, GraphicsSurfaceFormat.B8G8R8A8_UNorm, GraphicsSurfaceAlphaMode.Premultiplied, 3, 96.0, 96.0)]
    [InlineData(64, 64, GraphicsSurfaceFormat.B8G8R8A8_UNorm, GraphicsSurfaceAlphaMode.Premultiplied, -1, 96.0, 96.0)]
    [InlineData(64, 64, GraphicsSurfaceFormat.B8G8R8A8_UNorm, GraphicsSurfaceAlphaMode.Premultiplied, 1, -96.0, 96.0)]
    [InlineData(64, 64, GraphicsSurfaceFormat.B8G8R8A8_UNorm, GraphicsSurfaceAlphaMode.Premultiplied, 1, double.NaN, 96.0)]
    [InlineData(64, 64, GraphicsSurfaceFormat.B8G8R8A8_UNorm, GraphicsSurfaceAlphaMode.Premultiplied, 1, 96.0, double.PositiveInfinity)]
    public void Validation_InvalidDescriptors_ThrowArgumentOutOfRange(
        int width,
        int height,
        GraphicsSurfaceFormat format,
        GraphicsSurfaceAlphaMode alpha,
        int samples,
        double dpiX,
        double dpiY)
    {
        using var img = new GraphicsSurfaceImage();
        var badDesc = new GraphicsSurfaceDescriptor
        {
            PixelWidth = width,
            PixelHeight = height,
            Format = format,
            AlphaMode = alpha,
            SampleCount = samples,
            DpiX = dpiX,
            DpiY = dpiY,
        };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            img.RegisterDirect3D12Resource(new IntPtr(0x1234), in badDesc));
    }

    [StaFact]
    public void Dispose_IsIdempotent_AndSubsequentOperationsThrow()
    {
        var img = new GraphicsSurfaceImage();
        img.Dispose();
        img.Dispose(); // Idempotent

        var validDesc = new GraphicsSurfaceDescriptor
        {
            PixelWidth = 32,
            PixelHeight = 32,
            Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
        };

        Assert.Throws<ObjectDisposedException>(() => img.DuplicateReleaseFenceHandle());
        Assert.Throws<ObjectDisposedException>(() => img.RegisterDirect3D12Resource(new IntPtr(0x1234), in validDesc));
        Assert.Throws<ObjectDisposedException>(() => img.Present(null!, 0));
        Assert.Null(img.TryAcquireAvailableSlot());
        Assert.Null(img.CopyBackBuffer());
        Assert.Equal(0UL, img.GetCompletedReleaseFenceValue());
    }

    [StaFact]
    public void D3D12_TripleBuffered_FlipChainZeroCopy_RoundTripAndFenceRecycle()
    {
        using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
        using var producer = D3D12Producer.CreateForAdapter(img.AdapterLuid);

        using SafeHandle producerFenceHandle = producer.CreateProducerFenceSharedHandle();
        img.SetProducerFenceHandle(producerFenceHandle);

        using SafeHandle releaseFenceHandle = img.DuplicateReleaseFenceHandle();
        producer.OpenReleaseFence(releaseFenceHandle);

        const int W = 64;
        const int H = 64;

        // Intentionally leave SampleCount=0 and DpiX/Y=0 to verify normalization (1, 96.0).
        var rawDesc = new GraphicsSurfaceDescriptor
        {
            PixelWidth = W,
            PixelHeight = H,
            Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
            AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
        };

        var textures = new IntPtr[3];
        var slots = new GraphicsSurfaceSlot[3];
        try
        {
            for (int i = 0; i < 3; i++)
            {
                textures[i] = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
                using SafeHandle texHandle = producer.CreateSharedHandle(textures[i]);
                slots[i] = img.RegisterSurfaceHandle(texHandle, in rawDesc);
                Assert.Equal(i, slots[i].SlotIndex);
                Assert.Equal(1, slots[i].Descriptor.SampleCount);
                Assert.Equal(96.0, slots[i].Descriptor.DpiX);
                Assert.Equal(96.0, slots[i].Descriptor.DpiY);
                Assert.Equal(0UL, slots[i].LastReleaseFenceValue);
            }

            Assert.Equal(W, img.PixelWidth);
            Assert.Equal(H, img.PixelHeight);

            // Frame 1: Red into slot 0
            ulong prod1 = producer.ClearAndSignal(textures[0], 1f, 0f, 0f, 1f);
            ulong rel1 = img.Present(slots[0], prod1);
            Assert.Equal(0UL, rel1); // First frame supersedes no prior slot
            Assert.Equal(ulong.MaxValue, slots[0].LastReleaseFenceValue);

            BitmapSource? snap1 = img.CopyBackBuffer();
            Assert.NotNull(snap1);
            AssertPixelApprox(snap1!, 32, 32, expectedB: 0, expectedG: 0, expectedR: 255, expectedA: 255);

            // Frame 2: Green into slot 1 -> supersedes slot 0
            GraphicsSurfaceSlot? acquired = img.TryAcquireAvailableSlot();
            Assert.NotNull(acquired);
            Assert.NotSame(slots[0], acquired); // Active zero-copy slot 0 must stay pinned

            ulong prod2 = producer.ClearAndSignal(textures[1], 0f, 1f, 0f, 1f);
            ulong rel2 = img.Present(slots[1], prod2);
            Assert.True(rel2 > 0);
            Assert.Equal(rel2, slots[0].LastReleaseFenceValue);
            Assert.Equal(ulong.MaxValue, slots[1].LastReleaseFenceValue);

            BitmapSource? snap2 = img.CopyBackBuffer();
            Assert.NotNull(snap2);
            AssertPixelApprox(snap2!, 32, 32, expectedB: 0, expectedG: 255, expectedR: 0, expectedA: 255);

            // Wait on ReleaseFence for slot 0 to retire and become reusable
            producer.WaitReleaseFence(rel2);
            Assert.True(img.GetCompletedReleaseFenceValue() >= rel2);

            // Frame 3: Blue into slot 2 -> supersedes slot 1
            ulong prod3 = producer.ClearAndSignal(textures[2], 0f, 0f, 1f, 1f);
            ulong rel3 = img.Present(slots[2], prod3);
            Assert.True(rel3 > rel2);
            Assert.Equal(rel3, slots[1].LastReleaseFenceValue);

            BitmapSource? snap3 = img.CopyBackBuffer();
            Assert.NotNull(snap3);
            AssertPixelApprox(snap3!, 32, 32, expectedB: 255, expectedG: 0, expectedR: 0, expectedA: 255);

            producer.WaitReleaseFence(rel3);
            Assert.True(img.GetCompletedReleaseFenceValue() >= rel3);

            // Both slot 0 and slot 1 should be acquirable now; slot 2 remains pinned.
            var avail1 = img.TryAcquireAvailableSlot();
            var avail2 = img.TryAcquireAvailableSlot();
            Assert.NotNull(avail1);
            Assert.NotNull(avail2);
            Assert.NotSame(slots[2], avail1);
            Assert.NotSame(slots[2], avail2);
        }
        finally
        {
            for (int i = 0; i < 3; i++)
            {
                slots[i]?.Dispose();
                NativeInterop.ReleaseCom(textures[i]);
            }
        }
    }

    [StaFact]
    public void D3D12_SameDevice_RegisterDirect3D12Resource_RoundTrip()
    {
        using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
        IntPtr wpfDevice = NativeInterop.GetWpfD3D12Device();
        Assert.NotEqual(IntPtr.Zero, wpfDevice);

        try
        {
            using var producer = D3D12Producer.WrapExistingDevice(wpfDevice);
            using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
            img.SetProducerFenceHandle(prodFence);

            const int W = 48;
            const int H = 48;
            IntPtr tex = producer.CreateTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1, shared: false);
            try
            {
                var desc = new GraphicsSurfaceDescriptor
                {
                    PixelWidth = W,
                    PixelHeight = H,
                    Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                    AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
                    SampleCount = 1,
                    DpiX = 144.0,
                    DpiY = 144.0,
                };

                using GraphicsSurfaceSlot slot = img.RegisterDirect3D12Resource(tex, in desc);
                Assert.Equal(144.0, slot.Descriptor.DpiX);
                Assert.Equal(W * 96.0 / 144.0, img.Width, precision: 3);

                ulong fenceVal = producer.ClearAndSignal(tex, 0.25f, 0.5f, 1.0f, 1.0f);
                img.Present(slot, fenceVal);

                BitmapSource? snap = img.CopyBackBuffer();
                Assert.NotNull(snap);
                AssertPixelApprox(snap!, 24, 24, expectedB: 255, expectedG: 128, expectedR: 64, expectedA: 255, tolerance: 2);
            }
            finally
            {
                NativeInterop.ReleaseCom(tex);
            }
        }
        finally
        {
            NativeInterop.ReleaseCom(wpfDevice);
        }
    }

    [StaFact]
    public void D3D12_CopyDirtyRects_PreservesUntouchedRegion()
    {
        using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.CopyDirtyRects);
        using var producer = D3D12Producer.CreateForAdapter(img.AdapterLuid);

        using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
        img.SetProducerFenceHandle(prodFence);
        using SafeHandle relFence = img.DuplicateReleaseFenceHandle();
        producer.OpenReleaseFence(relFence);

        const int W = 64;
        const int H = 64;
        IntPtr tex = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
        try
        {
            using SafeHandle texHandle = producer.CreateSharedHandle(tex);
            var desc = new GraphicsSurfaceDescriptor
            {
                PixelWidth = W,
                PixelHeight = H,
                Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
            };

            using GraphicsSurfaceSlot slot = img.RegisterSurfaceHandle(texHandle, in desc);

            // Present full solid Red first
            ulong f1 = producer.ClearAndSignal(tex, 1f, 0f, 0f, 1f);
            ulong r1 = img.Present(slot, f1);
            Assert.True(r1 > 0);
            BitmapSource? snap1 = img.CopyBackBuffer();
            Assert.NotNull(snap1);
            AssertPixelApprox(snap1!, 4, 4, expectedB: 0, expectedG: 0, expectedR: 255, expectedA: 255);
            producer.WaitReleaseFence(r1);

            // Clear entire source texture to Green, but pass only dirty rect [16,16,32,32]
            ulong f2 = producer.ClearAndSignal(tex, 0f, 1f, 0f, 1f);
            ReadOnlySpan<Int32Rect> dirty = stackalloc Int32Rect[] { new Int32Rect(16, 16, 32, 32) };
            ulong r2 = img.Present(slot, f2, dirty);
            Assert.True(r2 > r1);

            BitmapSource? snap2 = img.CopyBackBuffer();
            Assert.NotNull(snap2);
            // Inside dirty rect -> Green; outside dirty rect -> preserved Red!
            AssertPixelApprox(snap2!, 24, 24, expectedB: 0, expectedG: 255, expectedR: 0, expectedA: 255);
            AssertPixelApprox(snap2!, 4, 4, expectedB: 0, expectedG: 0, expectedR: 255, expectedA: 255);
            AssertPixelApprox(snap2!, 60, 60, expectedB: 0, expectedG: 0, expectedR: 255, expectedA: 255);
        }
        finally
        {
            NativeInterop.ReleaseCom(tex);
        }
    }

    [StaFact]
    public void D3D12_Msaa4x_AutoResolvesToCrispPixels()
    {
        using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
        using var producer = D3D12Producer.CreateForAdapter(img.AdapterLuid);

        using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
        img.SetProducerFenceHandle(prodFence);
        using SafeHandle relFence = img.DuplicateReleaseFenceHandle();
        producer.OpenReleaseFence(relFence);

        const int W = 64;
        const int H = 64;
        IntPtr msaaTex = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 4);
        try
        {
            using SafeHandle texHandle = producer.CreateSharedHandle(msaaTex);
            var desc = new GraphicsSurfaceDescriptor
            {
                PixelWidth = W,
                PixelHeight = H,
                Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
                SampleCount = 4,
            };

            using GraphicsSurfaceSlot slot = img.RegisterSurfaceHandle(texHandle, in desc);
            Assert.Equal(4, slot.Descriptor.SampleCount);

            // CornflowerBlue: R=100, G=149, B=237, A=255
            ulong f1 = producer.ClearAndSignal(msaaTex, 100f / 255f, 149f / 255f, 237f / 255f, 1f, sampleCount: 4);
            ulong r1 = img.Present(slot, f1);
            Assert.True(r1 > 0); // MSAA resolves into internal copy and signals release fence immediately

            BitmapSource? snap = img.CopyBackBuffer();
            Assert.NotNull(snap);
            AssertPixelApprox(snap!, 32, 32, expectedB: 237, expectedG: 149, expectedR: 100, expectedA: 255, tolerance: 2);

            producer.WaitReleaseFence(r1);
            Assert.True(img.GetCompletedReleaseFenceValue() >= r1);
        }
        finally
        {
            NativeInterop.ReleaseCom(msaaTex);
        }
    }

    [StaFact]
    public void D3D12_AlphaModeStraight_PremultipliesOnGpu_AndPreservesDirtyRects()
    {
        using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
        using var producer = D3D12Producer.CreateForAdapter(img.AdapterLuid);

        using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
        img.SetProducerFenceHandle(prodFence);
        using SafeHandle relFence = img.DuplicateReleaseFenceHandle();
        producer.OpenReleaseFence(relFence);

        const int W = 64;
        const int H = 64;
        IntPtr tex = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
        try
        {
            using SafeHandle texHandle = producer.CreateSharedHandle(tex);
            var desc = new GraphicsSurfaceDescriptor
            {
                PixelWidth = W,
                PixelHeight = H,
                Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                AlphaMode = GraphicsSurfaceAlphaMode.Straight,
            };

            using GraphicsSurfaceSlot slot = img.RegisterSurfaceHandle(texHandle, in desc);

            // Straight RGBA (1.0, 0.5, 0.0, 0.5) -> Premultiplied BGRA (0, 64, 128, 128)
            ulong f1 = producer.ClearAndSignal(tex, 1.0f, 0.5f, 0.0f, 0.5f);
            ulong r1 = img.Present(slot, f1);
            Assert.True(r1 > 0);

            BitmapSource? snap1 = img.CopyBackBuffer();
            Assert.NotNull(snap1);
            AssertPixelApprox(snap1!, 32, 32, expectedB: 0, expectedG: 64, expectedR: 128, expectedA: 128, tolerance: 3);
            producer.WaitReleaseFence(r1);

            // Partial dirty rect update with Straight RGBA (0.0, 1.0, 0.5, 0.5) -> Premultiplied BGRA (64, 128, 0, 128)
            ulong f2 = producer.ClearAndSignal(tex, 0.0f, 1.0f, 0.5f, 0.5f);
            ReadOnlySpan<Int32Rect> dirty = stackalloc Int32Rect[] { new Int32Rect(16, 16, 32, 32) };
            ulong r2 = img.Present(slot, f2, dirty);

            BitmapSource? snap2 = img.CopyBackBuffer();
            Assert.NotNull(snap2);
            AssertPixelApprox(snap2!, 24, 24, expectedB: 64, expectedG: 128, expectedR: 0, expectedA: 128, tolerance: 3);
            AssertPixelApprox(snap2!, 4, 4, expectedB: 0, expectedG: 64, expectedR: 128, expectedA: 128, tolerance: 3);
        }
        finally
        {
            NativeInterop.ReleaseCom(tex);
        }
    }

    [StaFact]
    public void D3D12_RenderTargetBitmap_CompositesGraphicsSurfaceImage()
    {
        using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
        using var producer = D3D12Producer.CreateForAdapter(img.AdapterLuid);

        using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
        img.SetProducerFenceHandle(prodFence);

        const int W = 64;
        const int H = 64;
        IntPtr tex = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
        try
        {
            using SafeHandle texHandle = producer.CreateSharedHandle(tex);
            var desc = new GraphicsSurfaceDescriptor
            {
                PixelWidth = W,
                PixelHeight = H,
                Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
            };

            using GraphicsSurfaceSlot slot = img.RegisterSurfaceHandle(texHandle, in desc);
            ulong f1 = producer.ClearAndSignal(tex, 0.0f, 0.75f, 1.0f, 1.0f);
            img.Present(slot, f1);

            var dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                dc.DrawRectangle(global::System.Windows.Media.Brushes.Black, null, new Rect(0, 0, 96, 96));
                dc.DrawImage(img, new Rect(16, 16, 64, 64));
            }

            var rtb = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);

            // Border pixel is black; center pixel is cyan (B=255, G=191, R=0, A=255)
            AssertPixelApprox(rtb, 4, 4, expectedB: 0, expectedG: 0, expectedR: 0, expectedA: 255);
            AssertPixelApprox(rtb, 48, 48, expectedB: 255, expectedG: 191, expectedR: 0, expectedA: 255, tolerance: 3);
        }
        finally
        {
            NativeInterop.ReleaseCom(tex);
        }
    }

    [StaFact]
    public void D3D12_UnregisterSurface_SignalsReleaseFenceAndRejectsReuse()
    {
        using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
        using var producer = D3D12Producer.CreateForAdapter(img.AdapterLuid);

        using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
        img.SetProducerFenceHandle(prodFence);
        using SafeHandle relFence = img.DuplicateReleaseFenceHandle();
        producer.OpenReleaseFence(relFence);

        IntPtr tex = producer.CreateSharedTexture2D(32, 32, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
        try
        {
            using SafeHandle texHandle = producer.CreateSharedHandle(tex);
            var desc = new GraphicsSurfaceDescriptor
            {
                PixelWidth = 32,
                PixelHeight = 32,
                Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
            };

            GraphicsSurfaceSlot slot = img.RegisterSurfaceHandle(texHandle, in desc);
            ulong f1 = producer.ClearAndSignal(tex, 1f, 1f, 0f, 1f);
            img.Present(slot, f1);
            Assert.Equal(ulong.MaxValue, slot.LastReleaseFenceValue);

            img.UnregisterSurface(slot);
            Assert.True(slot.IsDisposed);
            Assert.True(slot.LastReleaseFenceValue is > 0 and < ulong.MaxValue);

            producer.WaitReleaseFence(slot.LastReleaseFenceValue);
            Assert.True(img.GetCompletedReleaseFenceValue() >= slot.LastReleaseFenceValue);

            // Re-unregistering is a no-op; presenting a disposed slot throws ArgumentException.
            img.UnregisterSurface(slot);
            Assert.Throws<ArgumentException>(() => img.Present(slot, f1 + 1));
        }
        finally
        {
            NativeInterop.ReleaseCom(tex);
        }
    }

    [StaFact]
    public void D3D11_Producer_SharedTextureAndFence_ZeroCopyRoundTrip()
    {
        using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
        using var producer = D3D11Producer.CreateForAdapter(img.AdapterLuid);

        using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
        img.SetProducerFenceHandle(prodFence);
        using SafeHandle relFence = img.DuplicateReleaseFenceHandle();
        producer.OpenReleaseFence(relFence);

        const int W = 64;
        const int H = 64;
        IntPtr tex0 = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm);
        IntPtr tex1 = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm);
        try
        {
            using SafeHandle h0 = producer.CreateSharedHandle(tex0);
            using SafeHandle h1 = producer.CreateSharedHandle(tex1);
            var desc = new GraphicsSurfaceDescriptor
            {
                PixelWidth = W,
                PixelHeight = H,
                Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
            };

            using GraphicsSurfaceSlot slot0 = img.RegisterSurfaceHandle(h0, in desc);
            using GraphicsSurfaceSlot slot1 = img.RegisterSurfaceHandle(h1, in desc);

            // Magenta via D3D11
            ulong f1 = producer.ClearAndSignal(tex0, 1.0f, 0.0f, 1.0f, 1.0f);
            img.Present(slot0, f1);

            BitmapSource? snap1 = img.CopyBackBuffer();
            Assert.NotNull(snap1);
            AssertPixelApprox(snap1!, 32, 32, expectedB: 255, expectedG: 0, expectedR: 255, expectedA: 255);

            // Supersede with Yellow via D3D11 and confirm ReleaseFence fires on D3D11 side
            ulong f2 = producer.ClearAndSignal(tex1, 1.0f, 1.0f, 0.0f, 1.0f);
            ulong rel = img.Present(slot1, f2);
            Assert.True(rel > 0);

            BitmapSource? snap2 = img.CopyBackBuffer();
            Assert.NotNull(snap2);
            AssertPixelApprox(snap2!, 32, 32, expectedB: 0, expectedG: 255, expectedR: 255, expectedA: 255);

            producer.WaitReleaseFence(rel);
            Assert.True(img.GetCompletedReleaseFenceValue() >= rel);
        }
        finally
        {
            NativeInterop.ReleaseCom(tex0);
            NativeInterop.ReleaseCom(tex1);
        }
    }

    [StaTheory]
    [InlineData(GraphicsSurfaceFormat.B8G8R8A8_UNorm)]
    [InlineData(GraphicsSurfaceFormat.B8G8R8A8_UNorm_SRgb)]
    [InlineData(GraphicsSurfaceFormat.R8G8B8A8_UNorm)]
    [InlineData(GraphicsSurfaceFormat.R10G10B10A2_UNorm)]
    [InlineData(GraphicsSurfaceFormat.R16G16B16A16_Float)]
    public void D3D12_AllSupportedPixelFormats_RoundTripAndComposite(GraphicsSurfaceFormat format)
    {
        using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
        using var producer = D3D12Producer.CreateForAdapter(img.AdapterLuid);

        using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
        img.SetProducerFenceHandle(prodFence);
        using SafeHandle relFence = img.DuplicateReleaseFenceHandle();
        producer.OpenReleaseFence(relFence);

        const int W = 64;
        const int H = 64;
        IntPtr tex = producer.CreateSharedTexture2D(W, H, (uint)format, sampleCount: 1);
        try
        {
            using SafeHandle texHandle = producer.CreateSharedHandle(tex);
            var desc = new GraphicsSurfaceDescriptor
            {
                PixelWidth = W,
                PixelHeight = H,
                Format = format,
                AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
            };

            using GraphicsSurfaceSlot slot = img.RegisterSurfaceHandle(texHandle, in desc);

            // Pure Orange-Red using 0.0 / 1.0 channels so linear and sRGB encode identically: R=255, G=0, B=255, A=255 (Magenta)
            ulong f1 = producer.ClearAndSignal(tex, 1.0f, 0.0f, 1.0f, 1.0f);
            img.Present(slot, f1);

            BitmapSource? snap = img.CopyBackBuffer();
            Assert.NotNull(snap);
            AssertPixelApprox(snap!, 32, 32, expectedB: 255, expectedG: 0, expectedR: 255, expectedA: 255, tolerance: 2);

            // Also verify Direct2D GPU composition through RenderTargetBitmap for every format
            var dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                dc.DrawImage(img, new Rect(0, 0, W, H));
            }
            var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            AssertPixelApprox(rtb, 32, 32, expectedB: 255, expectedG: 0, expectedR: 255, expectedA: 255, tolerance: 3);
        }
        finally
        {
            NativeInterop.ReleaseCom(tex);
        }
    }

    [StaFact]
    public void D3D12_AlphaModeIgnore_ForcesOpaqueAlpha()
    {
        using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
        using var producer = D3D12Producer.CreateForAdapter(img.AdapterLuid);

        using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
        img.SetProducerFenceHandle(prodFence);

        const int W = 64;
        const int H = 64;
        IntPtr tex = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
        try
        {
            using SafeHandle texHandle = producer.CreateSharedHandle(tex);
            var desc = new GraphicsSurfaceDescriptor
            {
                PixelWidth = W,
                PixelHeight = H,
                Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                AlphaMode = GraphicsSurfaceAlphaMode.Ignore,
            };

            using GraphicsSurfaceSlot slot = img.RegisterSurfaceHandle(texHandle, in desc);
            ulong f1 = producer.ClearAndSignal(tex, 0.25f, 0.75f, 0.5f, 0.1f);
            img.Present(slot, f1);

            BitmapSource? snap = img.CopyBackBuffer();
            Assert.NotNull(snap);
            AssertPixelApprox(snap!, 32, 32, expectedB: 128, expectedG: 191, expectedR: 64, expectedA: 255, tolerance: 2);
        }
        finally
        {
            NativeInterop.ReleaseCom(tex);
        }
    }

    [StaFact]
    public void D3D12_DebugLayer_ZeroErrorsOrCorruptionsOnWpfDevice()
    {
        using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
        IntPtr wpfDevice = NativeInterop.GetWpfD3D12Device();
        try
        {
            var errors = NativeInterop.DrainD3D12InfoQueueErrors(wpfDevice);
            Assert.Empty(errors);
        }
        finally
        {
            NativeInterop.ReleaseCom(wpfDevice);
        }
    }

    [StaFact]
    public void LiveAsyncChannel_AttachedBeforeFirstPresent_MultipleImagesAppearWithoutSecondPresent()
    {
        const int W = 80;
        const int H = 80;

        using var imgA = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
        using var imgB = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
        using var producer = D3D12Producer.CreateForAdapter(imgA.AdapterLuid);

        using SafeHandle prodFenceA = producer.CreateProducerFenceSharedHandle();
        using SafeHandle prodFenceB = producer.CreateProducerFenceSharedHandle();
        imgA.SetProducerFenceHandle(prodFenceA);
        imgB.SetProducerFenceHandle(prodFenceB);

        var root = new ContainerVisual();
        var dvA = new DrawingVisual();
        using (DrawingContext dc = dvA.RenderOpen())
        {
            dc.DrawImage(imgA, new Rect(0, 0, W, H));
        }
        var dvB = new DrawingVisual();
        using (DrawingContext dc = dvB.RenderOpen())
        {
            dc.DrawImage(imgB, new Rect(W, 0, W, H));
        }
        root.Children.Add(dvA);
        root.Children.Add(dvB);

        // Attach BOTH images to a live async DUCE channel BEFORE registering or presenting any surface.
        using LiveHwndHost host = LiveHwndHost.Create(W * 2, H, root);

        // Pump initial frame so both GraphicsSurfaceImages are bound on the async channel with HasContent == false.
        PumpDispatcherFor(100);
        Assert.Null(imgA.CopyBackBuffer());
        Assert.Null(imgB.CopyBackBuffer());

        IntPtr texA = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
        IntPtr texB = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
        try
        {
            using SafeHandle hA = producer.CreateSharedHandle(texA);
            using SafeHandle hB = producer.CreateSharedHandle(texB);
            var desc = new GraphicsSurfaceDescriptor
            {
                PixelWidth = W,
                PixelHeight = H,
                Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
            };

            using GraphicsSurfaceSlot slotA = imgA.RegisterSurfaceHandle(hA, in desc);
            using GraphicsSurfaceSlot slotB = imgB.RegisterSurfaceHandle(hB, in desc);

            // Present ONCE per image (no second Present, no user input, no detach/reattach).
            ulong fA = producer.ClearAndSignal(texA, 1.0f, 0.0f, 0.0f, 1.0f); // Red
            imgA.Present(slotA, fA);

            ulong fB = producer.ClearAndSignal(texB, 0.0f, 1.0f, 0.0f, 1.0f); // Green
            imgB.Present(slotB, fB);

            bool arrived = WaitUntil(
                () => imgA.CopyBackBuffer() != null && imgB.CopyBackBuffer() != null,
                timeoutMs: 1500);
            Assert.True(arrived, "First Present() on attached GraphicsSurfaceImages was never flushed to the async composition channel.");

            BitmapSource snapA = imgA.CopyBackBuffer()!;
            BitmapSource snapB = imgB.CopyBackBuffer()!;
            AssertPixelApprox(snapA, W / 2, H / 2, expectedB: 0, expectedG: 0, expectedR: 255, expectedA: 255);
            AssertPixelApprox(snapB, W / 2, H / 2, expectedB: 0, expectedG: 255, expectedR: 0, expectedA: 255);

            // Also verify actual composed HWND output pixels when PrintWindow succeeds.
            if (TryCaptureHwndPixels(host.Handle, W * 2, H, out byte[] windowPixels))
            {
                bool windowMatched = WaitUntil(() =>
                {
                    if (!TryCaptureHwndPixels(host.Handle, W * 2, H, out byte[] px))
                    {
                        return false;
                    }
                    windowPixels = px;
                    return IsBgraApprox(px, W * 2, W / 2, H / 2, expectedB: 0, expectedG: 0, expectedR: 255, tolerance: 4) &&
                           IsBgraApprox(px, W * 2, W + W / 2, H / 2, expectedB: 0, expectedG: 255, expectedR: 0, tolerance: 4);
                }, timeoutMs: 1500);

                Assert.True(windowMatched, "Live HWND swapchain output did not display the first presented frames.");
            }
        }
        finally
        {
            NativeInterop.ReleaseCom(texA);
            NativeInterop.ReleaseCom(texB);
        }
    }

    [StaFact]
    public void LiveAsyncChannel_SingleFrameResize_UpdatesWithoutSecondPresent()
    {
        using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
        using var producer = D3D12Producer.CreateForAdapter(img.AdapterLuid);

        using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
        img.SetProducerFenceHandle(prodFence);
        using SafeHandle relFence = img.DuplicateReleaseFenceHandle();
        producer.OpenReleaseFence(relFence);

        var dv = new DrawingVisual();
        using (DrawingContext dc = dv.RenderOpen())
        {
            dc.DrawImage(img, new Rect(0, 0, 128, 128));
        }

        using LiveHwndHost host = LiveHwndHost.Create(128, 128, dv);
        PumpDispatcherFor(100);

        IntPtr tex64 = producer.CreateSharedTexture2D(64, 64, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
        IntPtr tex96 = producer.CreateSharedTexture2D(96, 96, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
        IntPtr tex128 = producer.CreateSharedTexture2D(128, 64, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
        try
        {
            using SafeHandle h64 = producer.CreateSharedHandle(tex64);
            var desc64 = new GraphicsSurfaceDescriptor
            {
                PixelWidth = 64,
                PixelHeight = 64,
                Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
            };
            using GraphicsSurfaceSlot slot64 = img.RegisterSurfaceHandle(h64, in desc64);

            // Frame 1: 64x64 Red
            ulong f1 = producer.ClearAndSignal(tex64, 1.0f, 0.0f, 0.0f, 1.0f);
            img.Present(slot64, f1);
            Assert.True(WaitUntil(() => img.CopyBackBuffer() is { PixelWidth: 64, PixelHeight: 64 }, 1500),
                "Initial 64x64 frame did not reach composition thread.");
            AssertPixelApprox(img.CopyBackBuffer()!, 32, 32, expectedB: 0, expectedG: 0, expectedR: 255, expectedA: 255);

            // Resize pattern A: Unregister old slot first, then register & Present new 96x96 slot ONCE.
            img.UnregisterSurface(slot64);
            Assert.True(WaitUntil(() => img.CopyBackBuffer() == null, 1500),
                "UnregisterSurface did not clear old slot on composition thread.");

            using SafeHandle h96 = producer.CreateSharedHandle(tex96);
            var desc96 = new GraphicsSurfaceDescriptor
            {
                PixelWidth = 96,
                PixelHeight = 96,
                Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
            };
            using GraphicsSurfaceSlot slot96 = img.RegisterSurfaceHandle(h96, in desc96);

            ulong f2 = producer.ClearAndSignal(tex96, 0.0f, 0.0f, 1.0f, 1.0f); // Blue
            img.Present(slot96, f2);
            Assert.True(WaitUntil(() => img.CopyBackBuffer() is { PixelWidth: 96, PixelHeight: 96 }, 1500),
                "Single-frame resize (unregister-then-present) 96x96 Blue frame never flushed to async channel.");
            AssertPixelApprox(img.CopyBackBuffer()!, 48, 48, expectedB: 255, expectedG: 0, expectedR: 0, expectedA: 255);

            // Resize pattern B: In-place resize — register & Present 128x64 Green ONCE while 96x96 is still active.
            using SafeHandle h128 = producer.CreateSharedHandle(tex128);
            var desc128 = new GraphicsSurfaceDescriptor
            {
                PixelWidth = 128,
                PixelHeight = 64,
                Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
            };
            using GraphicsSurfaceSlot slot128 = img.RegisterSurfaceHandle(h128, in desc128);

            ulong f3 = producer.ClearAndSignal(tex128, 0.0f, 1.0f, 0.0f, 1.0f); // Green
            ulong rel96 = img.Present(slot128, f3);
            Assert.True(rel96 > 0);
            Assert.True(WaitUntil(() => img.CopyBackBuffer() is { PixelWidth: 128, PixelHeight: 64 }, 1500),
                "Single-frame in-place resize 128x64 Green frame never flushed to async channel.");
            AssertPixelApprox(img.CopyBackBuffer()!, 64, 32, expectedB: 0, expectedG: 255, expectedR: 0, expectedA: 255);

            producer.WaitReleaseFence(rel96);
            Assert.True(img.GetCompletedReleaseFenceValue() >= rel96);
        }
        finally
        {
            NativeInterop.ReleaseCom(tex64);
            NativeInterop.ReleaseCom(tex96);
            NativeInterop.ReleaseCom(tex128);
        }
    }

    [StaFact]
    public void LiveAsyncChannel_D3D11_CopyDirtyRects_FirstFrameAppearsAndSignalsReleaseFence()
    {
        const int W = 64;
        const int H = 64;

        using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.CopyDirtyRects);
        using var producer = D3D11Producer.CreateForAdapter(img.AdapterLuid);

        using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
        img.SetProducerFenceHandle(prodFence);
        using SafeHandle relFence = img.DuplicateReleaseFenceHandle();
        producer.OpenReleaseFence(relFence);

        var dv = new DrawingVisual();
        using (DrawingContext dc = dv.RenderOpen())
        {
            dc.DrawImage(img, new Rect(0, 0, W, H));
        }

        using LiveHwndHost host = LiveHwndHost.Create(W, H, dv);
        PumpDispatcherFor(100);
        Assert.Null(img.CopyBackBuffer());

        IntPtr tex = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm);
        try
        {
            using SafeHandle hTex = producer.CreateSharedHandle(tex);
            var desc = new GraphicsSurfaceDescriptor
            {
                PixelWidth = W,
                PixelHeight = H,
                Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
            };

            using GraphicsSurfaceSlot slot = img.RegisterSurfaceHandle(hTex, in desc);
            ulong f1 = producer.ClearAndSignal(tex, 1.0f, 1.0f, 0.0f, 1.0f); // Yellow
            ulong rel = img.Present(slot, f1);
            Assert.True(rel > 0);

            Assert.True(WaitUntil(() => img.CopyBackBuffer() != null, 1500),
                "D3D11 CopyDirtyRects first Present() on attached GraphicsSurfaceImage never reached composition thread.");
            AssertPixelApprox(img.CopyBackBuffer()!, W / 2, H / 2, expectedB: 0, expectedG: 255, expectedR: 255, expectedA: 255);

            producer.WaitReleaseFence(rel);
            Assert.True(img.GetCompletedReleaseFenceValue() >= rel);
        }
        finally
        {
            NativeInterop.ReleaseCom(tex);
        }
    }

    [StaFact]
    public void UnregisterSurface_And_Dispose_ReapD3D12ResourceReferencesPromptly()
    {
        const int W = 64;
        const int H = 64;

        using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
        IntPtr wpfDevice = NativeInterop.GetWpfD3D12Device();
        using var producer = D3D12Producer.WrapExistingDevice(wpfDevice);
        NativeInterop.ReleaseCom(wpfDevice);

        using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
        img.SetProducerFenceHandle(prodFence);
        using SafeHandle relFence = img.DuplicateReleaseFenceHandle();
        producer.OpenReleaseFence(relFence);

        IntPtr tex0 = producer.CreateTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1, shared: false);
        try
        {
            Assert.Equal(1u, NativeInterop.GetComRefCount(tex0));

            var desc = new GraphicsSurfaceDescriptor
            {
                PixelWidth = W,
                PixelHeight = H,
                Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
            };

            GraphicsSurfaceSlot slot0 = img.RegisterDirect3D12Resource(tex0, in desc);
            Assert.True(NativeInterop.GetComRefCount(tex0) > 1u);

            ulong f1 = producer.ClearAndSignal(tex0, 0.0f, 1.0f, 1.0f, 1.0f);
            img.Present(slot0, f1);
            Assert.NotNull(img.CopyBackBuffer());

            // Unregister the active slot, wait for ReleaseFence, and poll GetCompletedReleaseFenceValue()
            // WITHOUT calling any further Present/Register/Unregister. WPF must reap its retired COM refs.
            img.UnregisterSurface(slot0);
            ulong relVal = slot0.LastReleaseFenceValue;
            Assert.True(relVal is > 0 and < ulong.MaxValue);
            producer.WaitReleaseFence(relVal);

            // Polling GetCompletedReleaseFenceValue should trigger reaping of retired slots.
            Assert.True(img.GetCompletedReleaseFenceValue() >= relVal);
            Assert.Equal(1u, NativeInterop.GetComRefCount(tex0));

            // Also verify Dispose() while attached to a live async channel cleanly releases resource refs.
            GraphicsSurfaceSlot slot1 = img.RegisterDirect3D12Resource(tex0, in desc);
            var dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                dc.DrawImage(img, new Rect(0, 0, W, H));
            }
            using LiveHwndHost host = LiveHwndHost.Create(W, H, dv);
            PumpDispatcherFor(80);

            ulong f2 = producer.ClearAndSignal(tex0, 1.0f, 0.0f, 1.0f, 1.0f);
            img.Present(slot1, f2);
            WaitUntil(() => img.CopyBackBuffer() != null, 1500);

            img.Dispose();
            Assert.Equal(1u, NativeInterop.GetComRefCount(tex0));
            PumpDispatcherFor(80);
        }
        finally
        {
            NativeInterop.ReleaseCom(tex0);
        }
    }

    [Fact]
    public void LiveHwndClose_WithPendingUnsignaledProducerFence_RecoversAndLeavesQueueHealthy()
    {
        RunStaWithTimeout(() =>
        {
            const int W = 64;
            const int H = 64;

            using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
            using var producer = D3D12Producer.CreateForAdapter(img.AdapterLuid);

            using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
            img.SetProducerFenceHandle(prodFence);
            using SafeHandle relFence = img.DuplicateReleaseFenceHandle();
            producer.OpenReleaseFence(relFence);

            var dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                dc.DrawImage(img, new Rect(0, 0, W, H));
            }

            IntPtr tex0 = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
            IntPtr tex1 = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
            LiveHwndHost? host = null;
            try
            {
                host = LiveHwndHost.Create(W, H, dv);
                PumpDispatcherFor(80);

                using SafeHandle h0 = producer.CreateSharedHandle(tex0);
                using SafeHandle h1 = producer.CreateSharedHandle(tex1);
                var desc = new GraphicsSurfaceDescriptor
                {
                    PixelWidth = W,
                    PixelHeight = H,
                    Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                    AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
                };

                using GraphicsSurfaceSlot slot0 = img.RegisterSurfaceHandle(h0, in desc);
                using GraphicsSurfaceSlot slot1 = img.RegisterSurfaceHandle(h1, in desc);

                // Frame 1: healthy present proves live async pipeline works.
                ulong f1 = producer.ClearAndSignal(tex0, 1.0f, 0.0f, 0.0f, 1.0f);
                img.Present(slot0, f1);
                Assert.True(WaitUntil(() => img.CopyBackBuffer() != null, 1500),
                    "Healthy frame did not arrive on composition thread.");

                // Frame 2 + Frame 3: wait on unsignaled producer fence values.
                // Frame 2 signals rel2 BEFORE queuing Wait(producerFence, unsignaled1).
                // Frame 3 signals rel3 AFTER Frame 2's Wait, so rel2 completing while rel3
                // stays incomplete proves WPF's shared D3D12 queue is actively blocked.
                ulong unsignaled1 = f1 + 10;
                ulong unsignaled2 = f1 + 11;
                ulong rel2 = img.Present(slot1, unsignaled1);
                ulong rel3 = img.Present(slot0, unsignaled2);
                Assert.True(rel2 > 0 && rel3 > rel2);

                Assert.True(WaitUntil(() => img.GetCompletedReleaseFenceValue() >= rel2, 1500),
                    "Frame 2 did not reach composition thread.");
                PumpDispatcherFor(150);

                Assert.True(producer.ProducerFenceCompletedValue < unsignaled1,
                    "Producer fence should not be signaled before HWND close.");
                Assert.True(img.GetCompletedReleaseFenceValue() < rel3,
                    "WPF command queue should be actively blocked behind the unsignaled producer fence.");

                // Close ONLY the HWND while the Dispatcher stays alive and without disposing img.
                // HwndTarget.ReleaseUCEResources queues the release on both channel and outOfBandChannel;
                // creating host2 commits outOfBandChannel while pumping commits channel, so host's
                // native CD3D12HwndRenderTarget / CD3D12WucHost tears down on the composition thread.
                host.Dispose();
                host = null;

                var dv2 = new DrawingVisual();
                using (DrawingContext dc = dv2.RenderOpen())
                {
                    dc.DrawRectangle(new SolidColorBrush(Colors.Lime), null, new Rect(0, 0, W, H));
                }
                using LiveHwndHost host2 = LiveHwndHost.Create(W, H, dv2);

                Assert.True(
                    WaitUntil(
                        () => producer.ProducerFenceCompletedValue >= unsignaled2 &&
                              producer.ReleaseFenceCompletedValue >= rel3,
                        6000),
                    "Stall recovery during HWND close did not unblock pending producer waits and drain the shared D3D12 queue.");

                // Verify WPF's D3D12 rendering remains healthy for subsequent targets after recovery.
                PumpDispatcherFor(120);
                var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv2);
                byte[] pixels = new byte[W * H * 4];
                rtb.CopyPixels(pixels, W * 4, 0);
                Assert.Equal(0, pixels[0]);
                Assert.Equal(255, pixels[1]);
                Assert.Equal(0, pixels[2]);
                Assert.Equal(255, pixels[3]);

                IntPtr wpfDevice = NativeInterop.GetWpfD3D12Device();
                try
                {
                    Assert.Empty(NativeInterop.DrainD3D12InfoQueueErrors(wpfDevice));
                }
                finally
                {
                    NativeInterop.ReleaseCom(wpfDevice);
                }
            }
            finally
            {
                host?.Dispose();
                NativeInterop.ReleaseCom(tex0);
                NativeInterop.ReleaseCom(tex1);
            }
        }, timeoutMs: 15000, nameof(LiveHwndClose_WithPendingUnsignaledProducerFence_RecoversAndLeavesQueueHealthy));
    }

    [Fact]
    public void DispatcherShutdown_WithPendingUnsignaledProducerFence_OpensHatchesBeforeTimeout()
    {
        RunStaWithTimeout(() =>
        {
            const int W = 64;
            const int H = 64;

            using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
            using var producer = D3D12Producer.CreateForAdapter(img.AdapterLuid);

            using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
            img.SetProducerFenceHandle(prodFence);
            using SafeHandle relFence = img.DuplicateReleaseFenceHandle();
            producer.OpenReleaseFence(relFence);

            var dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                dc.DrawImage(img, new Rect(0, 0, W, H));
            }

            IntPtr tex0 = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
            IntPtr tex1 = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
            LiveHwndHost? host = null;
            try
            {
                host = LiveHwndHost.Create(W, H, dv);
                PumpDispatcherFor(80);

                using SafeHandle h0 = producer.CreateSharedHandle(tex0);
                using SafeHandle h1 = producer.CreateSharedHandle(tex1);
                var desc = new GraphicsSurfaceDescriptor
                {
                    PixelWidth = W,
                    PixelHeight = H,
                    Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                    AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
                };

                using GraphicsSurfaceSlot slot0 = img.RegisterSurfaceHandle(h0, in desc);
                using GraphicsSurfaceSlot slot1 = img.RegisterSurfaceHandle(h1, in desc);

                ulong f1 = producer.ClearAndSignal(tex0, 0.0f, 0.0f, 1.0f, 1.0f);
                img.Present(slot0, f1);
                Assert.True(WaitUntil(() => img.CopyBackBuffer() != null, 1500),
                    "Healthy frame did not arrive on composition thread.");

                ulong unsignaled1 = f1 + 10;
                ulong unsignaled2 = f1 + 11;
                ulong rel2 = img.Present(slot1, unsignaled1);
                ulong rel3 = img.Present(slot0, unsignaled2);

                Assert.True(WaitUntil(() => img.GetCompletedReleaseFenceValue() >= rel2, 1500),
                    "Frame 2 did not reach composition thread.");
                PumpDispatcherFor(150);

                Assert.True(producer.ProducerFenceCompletedValue < unsignaled1);
                Assert.True(img.GetCompletedReleaseFenceValue() < rel3);
                Assert.True(img.IsFrontBufferAvailable);

                // Shut down the Dispatcher without manually disposing img or closing host first.
                // ShutdownStarted must open hatches proactively so teardown does NOT wait for the 2s GPU stall timeout.
                var sw = global::System.Diagnostics.Stopwatch.StartNew();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
                sw.Stop();

                Assert.True(sw.ElapsedMilliseconds < 1500,
                    $"Dispatcher shutdown took {sw.ElapsedMilliseconds} ms; hatches should have opened before the 2s stall timeout.");
                Assert.True(producer.ProducerFenceCompletedValue >= unsignaled2,
                    "Dispatcher shutdown did not unblock pending producer fence waits.");
                Assert.True(producer.ReleaseFenceCompletedValue >= (1UL << 62),
                    "Dispatcher shutdown did not open release fence hatch.");
                Assert.False(img.IsFrontBufferAvailable);
                Assert.Equal(0UL, img.Present(slot0, unsignaled2 + 1));
            }
            finally
            {
                host?.Dispose();
                NativeInterop.ReleaseCom(tex0);
                NativeInterop.ReleaseCom(tex1);
            }
        }, timeoutMs: 12000, nameof(DispatcherShutdown_WithPendingUnsignaledProducerFence_OpensHatchesBeforeTimeout), shutdownDispatcherAtEnd: false);
    }

    [Fact]
    public void SetProducerFenceHandle_WhileEarlierPresentQueued_UsesPreviousFenceAndDoesNotStall()
    {
        RunStaWithTimeout(() =>
        {
            const int W = 64;
            const int H = 64;

            using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
            using var producer = D3D12Producer.CreateForAdapter(img.AdapterLuid);
            using SafeHandle relFence = img.DuplicateReleaseFenceHandle();
            producer.OpenReleaseFence(relFence);

            IntPtr fenceA = producer.CreateSharedFence(initialValue: 0);
            IntPtr fenceB = producer.CreateSharedFence(initialValue: 0);
            IntPtr tex0 = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
            IntPtr tex1 = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
            try
            {
                using SafeHandle hFenceA = producer.CreateSharedHandle(fenceA);
                using SafeHandle hFenceB = producer.CreateSharedHandle(fenceB);
                using SafeHandle h0 = producer.CreateSharedHandle(tex0);
                using SafeHandle h1 = producer.CreateSharedHandle(tex1);

                var dv = new DrawingVisual();
                using (DrawingContext dc = dv.RenderOpen())
                {
                    dc.DrawImage(img, new Rect(0, 0, W, H));
                }

                using LiveHwndHost host = LiveHwndHost.Create(W, H, dv);
                PumpDispatcherFor(80);

                var desc = new GraphicsSurfaceDescriptor
                {
                    PixelWidth = W,
                    PixelHeight = H,
                    Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                    AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
                };

                using GraphicsSurfaceSlot slot0 = img.RegisterSurfaceHandle(h0, in desc);
                using GraphicsSurfaceSlot slot1 = img.RegisterSurfaceHandle(h1, in desc);

                // Bind fenceA, signal it to 100, queue Present(slot0, 100), and IMMEDIATELY swap
                // to fenceB (which is at 0) BEFORE pumping the Dispatcher.
                img.SetProducerFenceHandle(hFenceA);
                D3D12Producer.SignalFenceCpu(fenceA, 100);
                img.Present(slot0, producerFenceValue: 100);

                img.SetProducerFenceHandle(hFenceB);
                ulong rel2 = img.Present(slot1, producerFenceValue: 0);
                Assert.True(rel2 > 0);

                // Must complete well under the 2s stall recovery timeout, proving WPF waited on
                // retired fenceA (already at 100) rather than fenceB (still at 0).
                var sw = global::System.Diagnostics.Stopwatch.StartNew();
                Assert.True(WaitUntil(() => img.GetCompletedReleaseFenceValue() >= rel2, 1200),
                    "Present queued before SetProducerFenceHandle swap stalled instead of waiting on previous fence.");
                sw.Stop();

                Assert.Equal(0UL, D3D12Producer.GetFenceCompletedValue(fenceB));

                sw.Restart();
                host.Dispose();
                sw.Stop();
                Assert.True(sw.ElapsedMilliseconds < 1200,
                    $"HWND close took {sw.ElapsedMilliseconds} ms after fence swap; expected no stall.");
                Assert.Equal(0UL, D3D12Producer.GetFenceCompletedValue(fenceB));
            }
            finally
            {
                NativeInterop.ReleaseCom(tex0);
                NativeInterop.ReleaseCom(tex1);
                NativeInterop.ReleaseCom(fenceA);
                NativeInterop.ReleaseCom(fenceB);
            }
        }, timeoutMs: 12000, nameof(SetProducerFenceHandle_WhileEarlierPresentQueued_UsesPreviousFenceAndDoesNotStall));
    }

    [Fact]
    public void Dispose_WithPendingUnsignaledProducerFence_UnblocksPromptlyAndLeavesQueueHealthy()
    {
        RunStaWithTimeout(() =>
        {
            const int W = 64;
            const int H = 64;

            using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
            using var producer = D3D12Producer.CreateForAdapter(img.AdapterLuid);

            using SafeHandle prodFence = producer.CreateProducerFenceSharedHandle();
            img.SetProducerFenceHandle(prodFence);
            using SafeHandle relFence = img.DuplicateReleaseFenceHandle();
            producer.OpenReleaseFence(relFence);

            var dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                dc.DrawImage(img, new Rect(0, 0, W, H));
            }

            IntPtr tex0 = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
            IntPtr tex1 = producer.CreateSharedTexture2D(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 1);
            try
            {
                using LiveHwndHost host = LiveHwndHost.Create(W, H, dv);
                PumpDispatcherFor(80);

                using SafeHandle h0 = producer.CreateSharedHandle(tex0);
                using SafeHandle h1 = producer.CreateSharedHandle(tex1);
                var desc = new GraphicsSurfaceDescriptor
                {
                    PixelWidth = W,
                    PixelHeight = H,
                    Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm,
                    AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied,
                };

                using GraphicsSurfaceSlot slot0 = img.RegisterSurfaceHandle(h0, in desc);
                using GraphicsSurfaceSlot slot1 = img.RegisterSurfaceHandle(h1, in desc);

                ulong f1 = producer.ClearAndSignal(tex0, 0.0f, 1.0f, 0.0f, 1.0f);
                img.Present(slot0, f1);
                Assert.True(WaitUntil(() => img.CopyBackBuffer() != null, 1500));

                ulong unsignaled1 = f1 + 10;
                ulong unsignaled2 = f1 + 11;
                ulong rel2 = img.Present(slot1, unsignaled1);
                ulong rel3 = img.Present(slot0, unsignaled2);

                Assert.True(WaitUntil(() => img.GetCompletedReleaseFenceValue() >= rel2, 1500));
                PumpDispatcherFor(150);
                Assert.True(producer.ProducerFenceCompletedValue < unsignaled1);
                Assert.True(img.GetCompletedReleaseFenceValue() < rel3);

                // Disposing the image with a stalled producer must unblock its waits cleanly
                // so neither Dispose() nor subsequent HWND close hangs.
                img.Dispose();

                Assert.True(producer.ProducerFenceCompletedValue >= unsignaled2,
                    "Dispose() did not unblock stalled producer fence waits.");
                Assert.True(producer.ReleaseFenceCompletedValue >= rel3,
                    "WPF command queue did not drain after stalled GraphicsSurfaceImage.Dispose().");

                var sw = global::System.Diagnostics.Stopwatch.StartNew();
                host.Dispose();
                sw.Stop();
                Assert.True(sw.ElapsedMilliseconds < 1500,
                    $"HWND close took {sw.ElapsedMilliseconds} ms after stalled image Dispose().");

                IntPtr wpfDevice = NativeInterop.GetWpfD3D12Device();
                try
                {
                    Assert.Empty(NativeInterop.DrainD3D12InfoQueueErrors(wpfDevice));
                }
                finally
                {
                    NativeInterop.ReleaseCom(wpfDevice);
                }
            }
            finally
            {
                NativeInterop.ReleaseCom(tex0);
                NativeInterop.ReleaseCom(tex1);
            }
        }, timeoutMs: 12000, nameof(Dispose_WithPendingUnsignaledProducerFence_UnblocksPromptlyAndLeavesQueueHealthy));
    }

    private static void RunStaWithTimeout(
        Action body,
        int timeoutMs,
        string scenarioName,
        bool shutdownDispatcherAtEnd = true)
    {
        global::System.Runtime.ExceptionServices.ExceptionDispatchInfo? captured = null;
        var thread = new global::System.Threading.Thread(() =>
        {
            Dispatcher? dispatcher = null;
            try
            {
                dispatcher = Dispatcher.CurrentDispatcher;
                body();
            }
            catch (Exception ex)
            {
                captured = global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                if (shutdownDispatcherAtEnd && dispatcher != null && !dispatcher.HasShutdownStarted)
                {
                    dispatcher.InvokeShutdown();
                }
            }
        })
        {
            IsBackground = true,
            Name = scenarioName,
        };
        thread.SetApartmentState(global::System.Threading.ApartmentState.STA);
        thread.Start();

        if (!thread.Join(timeoutMs))
        {
            Assert.Fail($"{scenarioName} hung for more than {timeoutMs} ms.");
        }

        captured?.Throw();
    }

    private sealed class LiveHwndHost : IDisposable
    {
        private readonly HwndTarget _target;
        private IntPtr _hwnd;

        private LiveHwndHost(IntPtr hwnd, Visual rootVisual)
        {
            _hwnd = hwnd;
            _target = new HwndTarget(hwnd)
            {
                BackgroundColor = Colors.Black,
                RootVisual = rootVisual,
            };
        }

        public IntPtr Handle => _hwnd;

        public static LiveHwndHost Create(int width, int height, Visual rootVisual)
        {
            const uint WS_POPUP = 0x80000000;
            const uint WS_VISIBLE = 0x10000000;
            const uint WS_EX_TOOLWINDOW = 0x00000080;
            const uint WS_EX_NOACTIVATE = 0x08000000;

            IntPtr hwnd = NativeInterop.CreateWindowExW(
                WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                "STATIC",
                "GraphicsSurfaceImageTest",
                WS_POPUP | WS_VISIBLE,
                20,
                20,
                width,
                height,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, hwnd);
            return new LiveHwndHost(hwnd, rootVisual);
        }

        public void Dispose()
        {
            _target.Dispose();
            if (_hwnd != IntPtr.Zero)
            {
                NativeInterop.DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }
        }
    }

    private static void PumpDispatcherOnce()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            new DispatcherOperationCallback(_ =>
            {
                frame.Continue = false;
                return null;
            }),
            null);
        Dispatcher.PushFrame(frame);
    }

    private static void PumpDispatcherFor(int milliseconds)
    {
        var sw = global::System.Diagnostics.Stopwatch.StartNew();
        do
        {
            PumpDispatcherOnce();
            if (sw.ElapsedMilliseconds < milliseconds)
            {
                global::System.Threading.Thread.Sleep(10);
            }
        }
        while (sw.ElapsedMilliseconds < milliseconds);
    }

    private static bool WaitUntil(Func<bool> predicate, int timeoutMs)
    {
        var sw = global::System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            PumpDispatcherOnce();
            if (predicate())
            {
                return true;
            }
            global::System.Threading.Thread.Sleep(10);
        }
        PumpDispatcherOnce();
        return predicate();
    }

    private static bool TryCaptureHwndPixels(IntPtr hwnd, int width, int height, out byte[] bgraPixels)
    {
        bgraPixels = Array.Empty<byte>();
        IntPtr hdcScreen = NativeInterop.GetDC(IntPtr.Zero);
        if (hdcScreen == IntPtr.Zero)
        {
            return false;
        }
        IntPtr hdcMem = NativeInterop.CreateCompatibleDC(hdcScreen);
        IntPtr hBmp = IntPtr.Zero;
        IntPtr hOld = IntPtr.Zero;
        try
        {
            var bmi = new NativeInterop.BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(NativeInterop.BITMAPINFOHEADER),
                biWidth = width,
                biHeight = -height, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
            };

            hBmp = NativeInterop.CreateDIBSection(hdcMem, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (hBmp == IntPtr.Zero || bits == IntPtr.Zero)
            {
                return false;
            }

            hOld = NativeInterop.SelectObject(hdcMem, hBmp);
            if (!NativeInterop.PrintWindow(hwnd, hdcMem, 2 /* PW_RENDERFULLCONTENT */))
            {
                return false;
            }

            bgraPixels = new byte[width * height * 4];
            Marshal.Copy(bits, bgraPixels, 0, bgraPixels.Length);
            return true;
        }
        finally
        {
            if (hOld != IntPtr.Zero) NativeInterop.SelectObject(hdcMem, hOld);
            if (hBmp != IntPtr.Zero) NativeInterop.DeleteObject(hBmp);
            if (hdcMem != IntPtr.Zero) NativeInterop.DeleteDC(hdcMem);
            NativeInterop.ReleaseDC(IntPtr.Zero, hdcScreen);
        }
    }

    private static bool IsBgraApprox(
        byte[] pixels,
        int stridePixels,
        int x,
        int y,
        byte expectedB,
        byte expectedG,
        byte expectedR,
        int tolerance)
    {
        int offset = (y * stridePixels + x) * 4;
        return Math.Abs(pixels[offset + 0] - expectedB) <= tolerance &&
               Math.Abs(pixels[offset + 1] - expectedG) <= tolerance &&
               Math.Abs(pixels[offset + 2] - expectedR) <= tolerance;
    }

    private static void AssertPixelApprox(
        BitmapSource bmp,
        int x,
        int y,
        byte expectedB,
        byte expectedG,
        byte expectedR,
        byte expectedA,
        int tolerance = 1)
    {
        var pixel = new byte[4];
        bmp.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        Assert.InRange(Math.Abs(pixel[0] - expectedB), 0, tolerance);
        Assert.InRange(Math.Abs(pixel[1] - expectedG), 0, tolerance);
        Assert.InRange(Math.Abs(pixel[2] - expectedR), 0, tolerance);
        Assert.InRange(Math.Abs(pixel[3] - expectedA), 0, tolerance);
    }

    // =========================================================================
    // Minimal raw COM D3D12 / D3D11.4 producer helpers (zero external packages)
    // =========================================================================

    private static class NativeInterop
    {
        public static readonly Guid s_iidIDXGIFactory4 = new("1bc6ea02-ef36-464f-bf0c-21ca39e5168a");
        public static readonly Guid s_iidIDXGIAdapter1 = new("29038f61-3839-4626-91fd-086879011a05");
        public static readonly Guid s_iidIDXGIResource1 = new("30961379-4609-4a41-998e-54fe567ee0c1");
        public static readonly Guid s_iidID3D12Device = new("189819f1-1db6-4b57-be54-1821339b85f7");
        public static readonly Guid s_iidID3D12InfoQueue = new("0742a90b-c387-483f-b946-30a7e4e61458");
        public static readonly Guid s_iidID3D12CommandQueue = new("0ec870a6-5d7e-4c22-8cfc-5baae07616ed");
        public static readonly Guid s_iidID3D12CommandAllocator = new("6102dee4-af59-4b09-b999-b44d73f09b24");
        public static readonly Guid s_iidID3D12GraphicsCommandList = new("5b160d0f-ac1b-4185-8ba8-b3ae42a5a455");
        public static readonly Guid s_iidID3D12Resource = new("696442be-a72e-4059-bc79-5b5c98040fad");
        public static readonly Guid s_iidID3D12Fence = new("0a753dcf-c4d8-4b91-adf6-be5a60d95a76");
        public static readonly Guid s_iidID3D12DescriptorHeap = new("8efb471d-616c-4f49-90f7-127bb763fa51");
        public static readonly Guid s_iidID3D11Device5 = new("8ffde202-a0e7-45df-9e01-e837801b5ea0");
        public static readonly Guid s_iidID3D11DeviceContext4 = new("917600da-f58c-4c33-98d8-3e15b390fa24");
        public static readonly Guid s_iidID3D11Fence = new("affde9d1-1df7-4bb7-8a34-0f46251dab80");

        public const uint GENERIC_ALL = 0x10000000;
        public const uint D3D_FEATURE_LEVEL_11_0 = 0xb000;
        public const uint D3D_DRIVER_TYPE_UNKNOWN = 0;

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern IntPtr CreateEventW(IntPtr lpEventAttributes, bool bManualReset, bool bInitialState, IntPtr lpName);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("dxgi.dll", ExactSpelling = true)]
        public static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

        [DllImport("d3d12.dll", ExactSpelling = true)]
        public static extern int D3D12CreateDevice(IntPtr pAdapter, uint MinimumFeatureLevel, ref Guid riid, out IntPtr ppDevice);

        [DllImport("d3d11.dll", ExactSpelling = true)]
        public static extern int D3D11CreateDevice(
            IntPtr pAdapter,
            uint DriverType,
            IntPtr Software,
            uint Flags,
            uint* pFeatureLevels,
            uint FeatureLevels,
            uint SDKVersion,
            out IntPtr ppDevice,
            out uint pFeatureLevel,
            out IntPtr ppImmediateContext);

        [DllImport("wpfgfx_cor3.dll", EntryPoint = "GraphicsSurfaceImage_GetNativeDevice", ExactSpelling = true)]
        private static extern int GraphicsSurfaceImage_GetNativeDevice(IntPtr pSurfaceSet, out IntPtr ppD3D12Device);

        public static IntPtr GetWpfD3D12Device()
        {
            CheckHr(GraphicsSurfaceImage_GetNativeDevice(IntPtr.Zero, out IntPtr dev), nameof(GraphicsSurfaceImage_GetNativeDevice));
            return dev;
        }

        public static List<string> DrainD3D12InfoQueueErrors(IntPtr d3d12Device)
        {
            var result = new List<string>();
            if (d3d12Device == IntPtr.Zero)
            {
                return result;
            }

            var vtbl = *(void***)d3d12Device;
            Guid iid = s_iidID3D12InfoQueue;
            IntPtr infoQueue = IntPtr.Zero;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtbl[0])(d3d12Device, &iid, &infoQueue);
            if (hr < 0 || infoQueue == IntPtr.Zero)
            {
                // Debug layer not enabled on this run
                return result;
            }

            try
            {
                var qVtbl = *(void***)infoQueue;
                ulong count = ((delegate* unmanaged[Stdcall]<IntPtr, ulong>)qVtbl[8])(infoQueue);
                for (ulong i = 0; i < count; i++)
                {
                    nuint byteLen = 0;
                    ((delegate* unmanaged[Stdcall]<IntPtr, ulong, IntPtr, nuint*, int>)qVtbl[5])(infoQueue, i, IntPtr.Zero, &byteLen);
                    if (byteLen < 32)
                    {
                        continue;
                    }

                    IntPtr buf = Marshal.AllocHGlobal((int)byteLen);
                    try
                    {
                        if (((delegate* unmanaged[Stdcall]<IntPtr, ulong, IntPtr, nuint*, int>)qVtbl[5])(infoQueue, i, buf, &byteLen) >= 0)
                        {
                            int severity = Marshal.ReadInt32(buf, 4);
                            int id = Marshal.ReadInt32(buf, 8);
                            if (severity <= 1) // CORRUPTION (0) or ERROR (1)
                            {
                                IntPtr descPtr = Marshal.ReadIntPtr(buf, 16);
                                string msg = descPtr != IntPtr.Zero ? (Marshal.PtrToStringAnsi(descPtr) ?? string.Empty) : string.Empty;
                                result.Add($"[Severity={severity} ID={id}] {msg}");
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buf);
                    }
                }
            }
            finally
            {
                ReleaseCom(infoQueue);
            }

            return result;
        }

        public static IntPtr EnumAdapterByLuid(long luid)
        {
            Guid factoryIid = s_iidIDXGIFactory4;
            CheckHr(CreateDXGIFactory1(ref factoryIid, out IntPtr factory), nameof(CreateDXGIFactory1));
            try
            {
                Guid adapterIid = s_iidIDXGIAdapter1;
                var vtbl = *(void***)factory;
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, long, Guid*, IntPtr*, int>)vtbl[26];
                IntPtr adapter = IntPtr.Zero;
                CheckHr(fn(factory, luid, &adapterIid, &adapter), "IDXGIFactory4::EnumAdapterByLuid");
                return adapter;
            }
            finally
            {
                ReleaseCom(factory);
            }
        }

        public static IntPtr QueryInterface(IntPtr unk, Guid iid)
        {
            var vtbl = *(void***)unk;
            var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtbl[0];
            IntPtr result = IntPtr.Zero;
            CheckHr(qi(unk, &iid, &result), "IUnknown::QueryInterface");
            return result;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateWindowExW(
            uint dwExStyle,
            string lpClassName,
            string lpWindowName,
            uint dwStyle,
            int x,
            int y,
            int nWidth,
            int nHeight,
            IntPtr hWndParent,
            IntPtr hMenu,
            IntPtr hInstance,
            IntPtr lpParam);

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        public static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        public static extern IntPtr CreateDIBSection(
            IntPtr hdc,
            ref BITMAPINFOHEADER pbmi,
            uint usage,
            out IntPtr ppvBits,
            IntPtr hSection,
            uint offset);

        public static uint GetComRefCount(IntPtr unk)
        {
            if (unk == IntPtr.Zero) return 0;
            var vtbl = *(void***)unk;
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[1])(unk);
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[2])(unk);
        }

        public static void AddRefCom(IntPtr unk)
        {
            if (unk != IntPtr.Zero)
            {
                var vtbl = *(void***)unk;
                ((delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[1])(unk);
            }
        }

        public static void ReleaseCom(IntPtr unk)
        {
            if (unk != IntPtr.Zero)
            {
                var vtbl = *(void***)unk;
                ((delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[2])(unk);
            }
        }

        public static void CheckHr(int hr, string op)
        {
            if (hr < 0)
            {
                throw new InvalidOperationException($"{op} failed with HRESULT 0x{(uint)hr:X8}");
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D12_COMMAND_QUEUE_DESC
    {
        public int Type;
        public int Priority;
        public int Flags;
        public uint NodeMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D12_HEAP_PROPERTIES
    {
        public int Type;
        public int CPUPageProperty;
        public int MemoryPoolPreference;
        public uint CreationNodeMask;
        public uint VisibleNodeMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D12_RESOURCE_DESC
    {
        public int Dimension;
        public ulong Alignment;
        public ulong Width;
        public uint Height;
        public ushort DepthOrArraySize;
        public ushort MipLevels;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public int Layout;
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D12_DESCRIPTOR_HEAP_DESC
    {
        public int Type;
        public uint NumDescriptors;
        public int Flags;
        public uint NodeMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D12_RESOURCE_BARRIER
    {
        public int Type;
        public int Flags;
        public IntPtr pResource;
        public uint Subresource;
        public uint StateBefore;
        public uint StateAfter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    private sealed class D3D12Producer : IDisposable
    {
        private readonly IntPtr _device;
        private readonly IntPtr _queue;
        private readonly IntPtr _allocator;
        private readonly IntPtr _cmdList;
        private readonly IntPtr _rtvHeap;
        private readonly IntPtr _producerFence;
        private IntPtr _releaseFence;
        private IntPtr _fenceEvent;
        private ulong _fenceValue;

        private D3D12Producer(IntPtr device)
        {
            _device = device;
            _fenceEvent = NativeInterop.CreateEventW(IntPtr.Zero, false, false, IntPtr.Zero);

            var devVtbl = *(void***)_device;

            var qDesc = new D3D12_COMMAND_QUEUE_DESC { Type = 0 /* DIRECT */ };
            Guid qIid = NativeInterop.s_iidID3D12CommandQueue;
            IntPtr queue = IntPtr.Zero;
            NativeInterop.CheckHr(
                ((delegate* unmanaged[Stdcall]<IntPtr, D3D12_COMMAND_QUEUE_DESC*, Guid*, IntPtr*, int>)devVtbl[8])(_device, &qDesc, &qIid, &queue),
                "CreateCommandQueue");
            _queue = queue;

            Guid allocIid = NativeInterop.s_iidID3D12CommandAllocator;
            IntPtr allocator = IntPtr.Zero;
            NativeInterop.CheckHr(
                ((delegate* unmanaged[Stdcall]<IntPtr, int, Guid*, IntPtr*, int>)devVtbl[9])(_device, 0, &allocIid, &allocator),
                "CreateCommandAllocator");
            _allocator = allocator;

            Guid listIid = NativeInterop.s_iidID3D12GraphicsCommandList;
            IntPtr cmdList = IntPtr.Zero;
            NativeInterop.CheckHr(
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, IntPtr, IntPtr, Guid*, IntPtr*, int>)devVtbl[12])(_device, 0, 0, _allocator, IntPtr.Zero, &listIid, &cmdList),
                "CreateCommandList");
            _cmdList = cmdList;

            // Close command list initially
            var listVtbl = *(void***)_cmdList;
            NativeInterop.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, int>)listVtbl[9])(_cmdList), "CommandList::Close");

            var heapDesc = new D3D12_DESCRIPTOR_HEAP_DESC { Type = 2 /* RTV */, NumDescriptors = 1 };
            Guid heapIid = NativeInterop.s_iidID3D12DescriptorHeap;
            IntPtr rtvHeap = IntPtr.Zero;
            NativeInterop.CheckHr(
                ((delegate* unmanaged[Stdcall]<IntPtr, D3D12_DESCRIPTOR_HEAP_DESC*, Guid*, IntPtr*, int>)devVtbl[14])(_device, &heapDesc, &heapIid, &rtvHeap),
                "CreateDescriptorHeap");
            _rtvHeap = rtvHeap;

            Guid fenceIid = NativeInterop.s_iidID3D12Fence;
            IntPtr producerFence = IntPtr.Zero;
            NativeInterop.CheckHr(
                ((delegate* unmanaged[Stdcall]<IntPtr, ulong, int, Guid*, IntPtr*, int>)devVtbl[36])(_device, 0, 1 /* D3D12_FENCE_FLAG_SHARED */, &fenceIid, &producerFence),
                "CreateFence");
            _producerFence = producerFence;
        }

        public static D3D12Producer CreateForAdapter(long adapterLuid)
        {
            IntPtr adapter = NativeInterop.EnumAdapterByLuid(adapterLuid);
            try
            {
                Guid devIid = NativeInterop.s_iidID3D12Device;
                NativeInterop.CheckHr(
                    NativeInterop.D3D12CreateDevice(adapter, NativeInterop.D3D_FEATURE_LEVEL_11_0, ref devIid, out IntPtr device),
                    nameof(NativeInterop.D3D12CreateDevice));
                return new D3D12Producer(device);
            }
            finally
            {
                NativeInterop.ReleaseCom(adapter);
            }
        }

        public static D3D12Producer WrapExistingDevice(IntPtr existingDevice)
        {
            NativeInterop.AddRefCom(existingDevice);
            return new D3D12Producer(existingDevice);
        }

        public SafeHandle CreateProducerFenceSharedHandle() => CreateSharedHandle(_producerFence);

        public ulong ProducerFenceCompletedValue => GetFenceCompletedValue(_producerFence);

        public ulong ReleaseFenceCompletedValue => GetFenceCompletedValue(_releaseFence);

        public IntPtr CreateSharedFence(ulong initialValue = 0)
        {
            var devVtbl = *(void***)_device;
            Guid fenceIid = NativeInterop.s_iidID3D12Fence;
            IntPtr fence = IntPtr.Zero;
            NativeInterop.CheckHr(
                ((delegate* unmanaged[Stdcall]<IntPtr, ulong, int, Guid*, IntPtr*, int>)devVtbl[36])(
                    _device, initialValue, 1 /* D3D12_FENCE_FLAG_SHARED */, &fenceIid, &fence),
                "ID3D12Device::CreateFence");
            return fence;
        }

        public static ulong GetFenceCompletedValue(IntPtr fence)
        {
            if (fence == IntPtr.Zero) return 0;
            var fVtbl = *(void***)fence;
            return ((delegate* unmanaged[Stdcall]<IntPtr, ulong>)fVtbl[8])(fence);
        }

        public static void SignalFenceCpu(IntPtr fence, ulong value)
        {
            Assert.NotEqual(IntPtr.Zero, fence);
            var fVtbl = *(void***)fence;
            NativeInterop.CheckHr(
                ((delegate* unmanaged[Stdcall]<IntPtr, ulong, int>)fVtbl[10])(fence, value),
                "ID3D12Fence::Signal");
        }

        public SafeHandle CreateSharedHandle(IntPtr d3d12Object)
        {
            var devVtbl = *(void***)_device;
            IntPtr handle = IntPtr.Zero;
            NativeInterop.CheckHr(
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, IntPtr, IntPtr*, int>)devVtbl[31])(
                    _device, d3d12Object, IntPtr.Zero, NativeInterop.GENERIC_ALL, IntPtr.Zero, &handle),
                "ID3D12Device::CreateSharedHandle");
            return new OwnedNtHandle(handle);
        }

        public void OpenReleaseFence(SafeHandle releaseFenceHandle)
        {
            bool added = false;
            try
            {
                releaseFenceHandle.DangerousAddRef(ref added);
                var devVtbl = *(void***)_device;
                Guid fenceIid = NativeInterop.s_iidID3D12Fence;
                IntPtr releaseFence = IntPtr.Zero;
                NativeInterop.CheckHr(
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)devVtbl[32])(
                        _device, releaseFenceHandle.DangerousGetHandle(), &fenceIid, &releaseFence),
                    "ID3D12Device::OpenSharedHandle(ReleaseFence)");
                _releaseFence = releaseFence;
            }
            finally
            {
                if (added) releaseFenceHandle.DangerousRelease();
            }
        }

        public IntPtr CreateSharedTexture2D(uint width, uint height, uint dxgiFormat, uint sampleCount) =>
            CreateTexture2D(width, height, dxgiFormat, sampleCount, shared: true);

        public IntPtr CreateTexture2D(uint width, uint height, uint dxgiFormat, uint sampleCount, bool shared)
        {
            var heapProps = new D3D12_HEAP_PROPERTIES { Type = 1 /* DEFAULT */ };
            var desc = new D3D12_RESOURCE_DESC
            {
                Dimension = 3 /* TEXTURE2D */,
                Width = width,
                Height = height,
                DepthOrArraySize = 1,
                MipLevels = 1,
                Format = dxgiFormat,
                SampleCount = sampleCount,
                SampleQuality = 0,
                Layout = 0 /* UNKNOWN */,
                Flags = 1 /* D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET */,
            };

            int heapFlags = shared ? 1 /* D3D12_HEAP_FLAG_SHARED */ : 0;
            Guid resIid = NativeInterop.s_iidID3D12Resource;
            IntPtr resource = IntPtr.Zero;
            var devVtbl = *(void***)_device;
            NativeInterop.CheckHr(
                ((delegate* unmanaged[Stdcall]<IntPtr, D3D12_HEAP_PROPERTIES*, int, D3D12_RESOURCE_DESC*, uint, IntPtr, Guid*, IntPtr*, int>)devVtbl[27])(
                    _device, &heapProps, heapFlags, &desc, 0 /* COMMON */, IntPtr.Zero, &resIid, &resource),
                "ID3D12Device::CreateCommittedResource");
            return resource;
        }

        public ulong ClearAndSignal(IntPtr resource, float r, float g, float b, float a, uint sampleCount = 1)
        {
            // Wait for our previous command list to finish before resetting allocator
            WaitFence(_producerFence, _fenceValue);

            var devVtbl = *(void***)_device;
            var heapVtbl = *(void***)_rtvHeap;
            nuint rtvCpuHandle = 0;
            ((delegate* unmanaged[Stdcall]<IntPtr, nuint*, nuint*>)heapVtbl[9])(_rtvHeap, &rtvCpuHandle);

            // Create RTV (null desc works for both 1x and MSAA textures!)
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, nuint, void>)devVtbl[20])(_device, resource, IntPtr.Zero, rtvCpuHandle);

            var allocVtbl = *(void***)_allocator;
            NativeInterop.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, int>)allocVtbl[8])(_allocator), "Allocator::Reset");

            var listVtbl = *(void***)_cmdList;
            NativeInterop.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)listVtbl[10])(_cmdList, _allocator, IntPtr.Zero), "CommandList::Reset");

            // COMMON (0) -> RENDER_TARGET (4)
            var toRt = new D3D12_RESOURCE_BARRIER
            {
                Type = 0,
                Flags = 0,
                pResource = resource,
                Subresource = 0xFFFFFFFF,
                StateBefore = 0,
                StateAfter = 4,
            };
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, D3D12_RESOURCE_BARRIER*, void>)listVtbl[26])(_cmdList, 1, &toRt);

            float* color = stackalloc float[4] { r, g, b, a };
            ((delegate* unmanaged[Stdcall]<IntPtr, nuint, float*, uint, IntPtr, void>)listVtbl[48])(_cmdList, rtvCpuHandle, color, 0, IntPtr.Zero);

            // RENDER_TARGET (4) -> COMMON (0) (required before sharing to WPF)
            var toCommon = new D3D12_RESOURCE_BARRIER
            {
                Type = 0,
                Flags = 0,
                pResource = resource,
                Subresource = 0xFFFFFFFF,
                StateBefore = 4,
                StateAfter = 0,
            };
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, D3D12_RESOURCE_BARRIER*, void>)listVtbl[26])(_cmdList, 1, &toCommon);

            NativeInterop.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, int>)listVtbl[9])(_cmdList), "CommandList::Close");

            var qVtbl = *(void***)_queue;
            IntPtr listPtr = _cmdList;
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, void>)qVtbl[10])(_queue, 1, &listPtr);

            _fenceValue++;
            NativeInterop.CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, ulong, int>)qVtbl[14])(_queue, _producerFence, _fenceValue), "CommandQueue::Signal");
            return _fenceValue;
        }

        public void WaitReleaseFence(ulong value)
        {
            Assert.NotEqual(IntPtr.Zero, _releaseFence);
            WaitFence(_releaseFence, value);
        }

        private void WaitFence(IntPtr fence, ulong value)
        {
            if (value == 0 || fence == IntPtr.Zero) return;
            var fVtbl = *(void***)fence;
            ulong completed = ((delegate* unmanaged[Stdcall]<IntPtr, ulong>)fVtbl[8])(fence);
            if (completed < value)
            {
                NativeInterop.CheckHr(
                    ((delegate* unmanaged[Stdcall]<IntPtr, ulong, IntPtr, int>)fVtbl[9])(fence, value, _fenceEvent),
                    "ID3D12Fence::SetEventOnCompletion");
                uint wait = NativeInterop.WaitForSingleObject(_fenceEvent, 5000);
                Assert.Equal(0u, wait);
            }
        }

        public void Dispose()
        {
            WaitFence(_producerFence, _fenceValue);
            NativeInterop.ReleaseCom(_releaseFence);
            NativeInterop.ReleaseCom(_producerFence);
            NativeInterop.ReleaseCom(_rtvHeap);
            NativeInterop.ReleaseCom(_cmdList);
            NativeInterop.ReleaseCom(_allocator);
            NativeInterop.ReleaseCom(_queue);
            NativeInterop.ReleaseCom(_device);
            if (_fenceEvent != IntPtr.Zero)
            {
                NativeInterop.CloseHandle(_fenceEvent);
                _fenceEvent = IntPtr.Zero;
            }
        }
    }

    private sealed class D3D11Producer : IDisposable
    {
        private readonly IntPtr _device;
        private readonly IntPtr _device5;
        private readonly IntPtr _context;
        private readonly IntPtr _context4;
        private readonly IntPtr _producerFence;
        private IntPtr _releaseFence;
        private ulong _fenceValue;

        private D3D11Producer(IntPtr device, IntPtr context)
        {
            _device = device;
            _context = context;
            _device5 = NativeInterop.QueryInterface(_device, NativeInterop.s_iidID3D11Device5);
            _context4 = NativeInterop.QueryInterface(_context, NativeInterop.s_iidID3D11DeviceContext4);

            var dev5Vtbl = *(void***)_device5;
            Guid fenceIid = NativeInterop.s_iidID3D11Fence;
            IntPtr producerFence = IntPtr.Zero;
            NativeInterop.CheckHr(
                ((delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, Guid*, IntPtr*, int>)dev5Vtbl[68])(
                    _device5, 0, 2 /* D3D11_FENCE_FLAG_SHARED */, &fenceIid, &producerFence),
                "ID3D11Device5::CreateFence");
            _producerFence = producerFence;
        }

        public static D3D11Producer CreateForAdapter(long adapterLuid)
        {
            IntPtr adapter = NativeInterop.EnumAdapterByLuid(adapterLuid);
            try
            {
                uint fl = NativeInterop.D3D_FEATURE_LEVEL_11_0;
                NativeInterop.CheckHr(
                    NativeInterop.D3D11CreateDevice(
                        adapter,
                        NativeInterop.D3D_DRIVER_TYPE_UNKNOWN,
                        IntPtr.Zero,
                        0x20 /* D3D11_CREATE_DEVICE_BGRA_SUPPORT */,
                        &fl,
                        1,
                        7 /* D3D11_SDK_VERSION */,
                        out IntPtr device,
                        out _,
                        out IntPtr context),
                    nameof(NativeInterop.D3D11CreateDevice));
                return new D3D11Producer(device, context);
            }
            finally
            {
                NativeInterop.ReleaseCom(adapter);
            }
        }

        public SafeHandle CreateProducerFenceSharedHandle()
        {
            var fVtbl = *(void***)_producerFence;
            IntPtr handle = IntPtr.Zero;
            NativeInterop.CheckHr(
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr, IntPtr*, int>)fVtbl[7])(
                    _producerFence, IntPtr.Zero, NativeInterop.GENERIC_ALL, IntPtr.Zero, &handle),
                "ID3D11Fence::CreateSharedHandle");
            return new OwnedNtHandle(handle);
        }

        public void OpenReleaseFence(SafeHandle releaseFenceHandle)
        {
            bool added = false;
            try
            {
                releaseFenceHandle.DangerousAddRef(ref added);
                var dev5Vtbl = *(void***)_device5;
                Guid fenceIid = NativeInterop.s_iidID3D11Fence;
                IntPtr releaseFence = IntPtr.Zero;
                NativeInterop.CheckHr(
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)dev5Vtbl[67])(
                        _device5, releaseFenceHandle.DangerousGetHandle(), &fenceIid, &releaseFence),
                    "ID3D11Device5::OpenSharedFence");
                _releaseFence = releaseFence;
            }
            finally
            {
                if (added) releaseFenceHandle.DangerousRelease();
            }
        }

        public IntPtr CreateSharedTexture2D(uint width, uint height, uint dxgiFormat)
        {
            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = dxgiFormat,
                SampleCount = 1,
                SampleQuality = 0,
                Usage = 0 /* DEFAULT */,
                BindFlags = 0x20 /* RENDER_TARGET */ | 0x08 /* SHADER_RESOURCE */,
                CPUAccessFlags = 0,
                MiscFlags = 0x2 /* SHARED */ | 0x800 /* SHARED_NTHANDLE */,
            };

            var devVtbl = *(void***)_device;
            IntPtr tex = IntPtr.Zero;
            NativeInterop.CheckHr(
                ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr, IntPtr*, int>)devVtbl[5])(
                    _device, &desc, IntPtr.Zero, &tex),
                "ID3D11Device::CreateTexture2D");
            return tex;
        }

        public SafeHandle CreateSharedHandle(IntPtr texture)
        {
            IntPtr res1 = NativeInterop.QueryInterface(texture, NativeInterop.s_iidIDXGIResource1);
            try
            {
                var rVtbl = *(void***)res1;
                IntPtr handle = IntPtr.Zero;
                NativeInterop.CheckHr(
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr, IntPtr*, int>)rVtbl[13])(
                        res1, IntPtr.Zero, NativeInterop.GENERIC_ALL, IntPtr.Zero, &handle),
                    "IDXGIResource1::CreateSharedHandle");
                return new OwnedNtHandle(handle);
            }
            finally
            {
                NativeInterop.ReleaseCom(res1);
            }
        }

        public ulong ClearAndSignal(IntPtr texture, float r, float g, float b, float a)
        {
            var devVtbl = *(void***)_device;
            IntPtr rtv = IntPtr.Zero;
            NativeInterop.CheckHr(
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)devVtbl[9])(_device, texture, IntPtr.Zero, &rtv),
                "ID3D11Device::CreateRenderTargetView");
            try
            {
                var ctxVtbl = *(void***)_context;
                float* color = stackalloc float[4] { r, g, b, a };
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, void>)ctxVtbl[50])(_context, rtv, color);

                _fenceValue++;
                var ctx4Vtbl = *(void***)_context4;
                NativeInterop.CheckHr(
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, ulong, int>)ctx4Vtbl[147])(_context4, _producerFence, _fenceValue),
                    "ID3D11DeviceContext4::Signal");

                ((delegate* unmanaged[Stdcall]<IntPtr, void>)ctxVtbl[111])(_context);
                return _fenceValue;
            }
            finally
            {
                NativeInterop.ReleaseCom(rtv);
            }
        }

        public void WaitReleaseFence(ulong value)
        {
            Assert.NotEqual(IntPtr.Zero, _releaseFence);
            var fVtbl = *(void***)_releaseFence;
            var sw = global::System.Diagnostics.Stopwatch.StartNew();
            while (((delegate* unmanaged[Stdcall]<IntPtr, ulong>)fVtbl[8])(_releaseFence) < value)
            {
                Assert.True(sw.ElapsedMilliseconds < 5000, $"Timed out waiting for D3D11 ReleaseFence {value}");
                global::System.Threading.Thread.Sleep(1);
            }
        }

        public void Dispose()
        {
            NativeInterop.ReleaseCom(_releaseFence);
            NativeInterop.ReleaseCom(_producerFence);
            NativeInterop.ReleaseCom(_context4);
            NativeInterop.ReleaseCom(_context);
            NativeInterop.ReleaseCom(_device5);
            NativeInterop.ReleaseCom(_device);
        }
    }
}
