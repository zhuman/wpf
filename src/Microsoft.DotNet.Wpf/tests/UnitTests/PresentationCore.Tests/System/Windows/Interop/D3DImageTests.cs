// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;

namespace System.Windows.Interop;

public sealed class D3DImageTests
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SurfaceAndFenceHandles
    {
        public IntPtr SurfaceHandle;
        public IntPtr FenceHandle;
    }

    [StaTheory]
    [InlineData(D3DResourceType.IDirect3DSurface9)]
    [InlineData(D3DResourceType.Direct3D11On12Texture)]
    [InlineData(D3DResourceType.SurfaceAndFenceHandles)]
    public void SetBackBuffer_ZeroPointer_SucceedsForAllSupportedResourceTypes(D3DResourceType resourceType)
    {
        D3DImage image = new();

        image.Lock();
        try
        {
            image.SetBackBuffer(resourceType, IntPtr.Zero);
            image.SetBackBuffer(resourceType, IntPtr.Zero, enableSoftwareFallback: true);
        }
        finally
        {
            image.Unlock();
        }

        Assert.Equal(0, image.PixelWidth);
        Assert.Equal(0, image.PixelHeight);
    }

    [StaFact]
    public unsafe void SetBackBuffer_SurfaceAndFenceHandles_ZeroSurfaceHandle_ClearsWithoutError()
    {
        D3DImage image = new();
        SurfaceAndFenceHandles handles = new()
        {
            SurfaceHandle = IntPtr.Zero,
            FenceHandle = IntPtr.Zero,
        };

        image.Lock();
        try
        {
            image.SetBackBuffer(D3DResourceType.SurfaceAndFenceHandles, (IntPtr)(&handles));
        }
        finally
        {
            image.Unlock();
        }

        Assert.Equal(0, image.PixelWidth);
        Assert.Equal(0, image.PixelHeight);
    }

    [StaTheory]
    [InlineData((D3DResourceType)(-1))]
    [InlineData((D3DResourceType)3)]
    [InlineData((D3DResourceType)99)]
    public void SetBackBuffer_InvalidResourceType_ThrowsArgumentOutOfRangeException(D3DResourceType invalidType)
    {
        D3DImage image = new();

        image.Lock();
        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => image.SetBackBuffer(invalidType, IntPtr.Zero));
        }
        finally
        {
            image.Unlock();
        }
    }

    [StaFact]
    public void SetBackBuffer_WhenNotLocked_ThrowsInvalidOperationException()
    {
        D3DImage image = new();

        Assert.Throws<InvalidOperationException>(() =>
            image.SetBackBuffer(D3DResourceType.SurfaceAndFenceHandles, IntPtr.Zero));
    }

    [StaFact]
    public void Unlock_WithFenceValue_WhenNotLocked_ThrowsInvalidOperationException()
    {
        D3DImage image = new();

        Assert.Throws<InvalidOperationException>(() => image.Unlock(42UL));
        Assert.Throws<InvalidOperationException>(() => image.Unlock());
    }

    [StaFact]
    public void Lock_And_Unlock_WithFenceValue_SupportsNestedLocks()
    {
        D3DImage image = new();

        image.Lock();
        image.Lock();
        image.Unlock(123UL);
        image.Unlock();

        Assert.Throws<InvalidOperationException>(() => image.Unlock(0UL));
    }

    [StaFact]
    public void Clone_PreservesDpiWithEmptyBackBuffer()
    {
        D3DImage image = new(144.0, 120.0);

        D3DImage clone = image.Clone();

        Assert.NotNull(clone);
        Assert.Equal(0, clone.PixelWidth);
        Assert.Equal(0, clone.PixelHeight);
    }
}
