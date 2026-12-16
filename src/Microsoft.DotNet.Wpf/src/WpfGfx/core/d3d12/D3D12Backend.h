// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

enum class WpfRenderBackend
{
    D3D9 = 0,
    D3D12 = 1,
    D3D12Warp = 2,
};

WpfRenderBackend GetWpfRenderBackend();
bool IsD3D12BackendEnabled();

HRESULT D3D12UpdateDisplayState(
    __out_ecount(1) bool *pDisplayStateChanged,
    __out_ecount(1) int *pDisplayCount
    );

void D3D12QueryGraphicsAccelerationCaps(
    bool fReturnCommonMinimum,
    __out_ecount(1) ULONG *pulDisplayUniqueness,
    __out_ecount(1) MilGraphicsAccelerationCaps *pCaps
    );

HRESULT D3D12CreateDesktopRenderTarget(
    __in_opt HWND hwnd,
    MilWindowLayerType::Enum eWindowLayerType,
    MilRTInitialization::Flags dwFlags,
    __deref_out_ecount(1) IMILRenderTargetHWND **ppIRenderTarget
    );

HRESULT D3D12CreateBitmapRenderTarget(
    UINT width,
    UINT height,
    MilPixelFormat::Enum format,
    FLOAT dpiX,
    FLOAT dpiY,
    MilRTInitialization::Flags dwFlags,
    __deref_out_ecount(1) IMILRenderTargetBitmap **ppIRenderTargetBitmap
    );

HRESULT D3D12CreateBitmapRenderTargetForExistingBitmap(
    __inout_ecount(1) IWGXBitmap *pIBitmap,
    __deref_out_ecount(1) IMILRenderTargetBitmap **ppIRenderTargetBitmap
    );

void D3D12ShutdownBackend();
