// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12DeviceManager.h"
#include "D3D12GeometryCache.h"
#include "D3D12HwndRenderTarget.h"
#include "D3D12BitmapRenderTarget.h"

namespace
{
    volatile LONG g_backendInitialized = 0;
    WpfRenderBackend g_configuredBackend = WpfRenderBackend::D3D12;

    WpfRenderBackend ParseBackendEnvVar()
    {
        wchar_t buf[64] = {};
        DWORD len = GetEnvironmentVariableW(L"DOTNET_WPF_RENDER_BACKEND", buf, ARRAYSIZE(buf));
        if (len == 0 || len >= ARRAYSIZE(buf))
        {
            return WpfRenderBackend::D3D12;
        }

        if (_wcsicmp(buf, L"d3d9") == 0)
        {
            return WpfRenderBackend::D3D9;
        }
        if (_wcsicmp(buf, L"d3d12-warp") == 0 || _wcsicmp(buf, L"d3d12_warp") == 0 || _wcsicmp(buf, L"warp") == 0)
        {
            return WpfRenderBackend::D3D12Warp;
        }
        if (_wcsicmp(buf, L"d3d12") == 0)
        {
            return WpfRenderBackend::D3D12;
        }
        return WpfRenderBackend::D3D12;
    }

    WpfRenderBackend GetConfiguredWpfRenderBackend()
    {
        if (InterlockedCompareExchange(&g_backendInitialized, 0, 0) == 0)
        {
            WpfRenderBackend parsed = ParseBackendEnvVar();
            g_configuredBackend = parsed;
            InterlockedExchange(&g_backendInitialized, 1);
        }
        return g_configuredBackend;
    }
}

WpfRenderBackend GetWpfRenderBackend()
{
    WpfRenderBackend configured = GetConfiguredWpfRenderBackend();
    if (configured == WpfRenderBackend::D3D12 &&
        RenderOptions::IsSoftwareRenderingForcedForProcess())
    {
        return WpfRenderBackend::D3D12Warp;
    }
    return configured;
}

bool IsD3D12BackendEnabled()
{
    WpfRenderBackend b = GetWpfRenderBackend();
    return (b == WpfRenderBackend::D3D12 || b == WpfRenderBackend::D3D12Warp);
}

bool IsD3D12MediaEngineEnabled()
{
    wchar_t buf[16] = {};
    DWORD len = GetEnvironmentVariableW(L"DOTNET_WPF_MEDIA_ENGINE", buf, ARRAYSIZE(buf));
    if (len > 0 && len < ARRAYSIZE(buf) &&
        (_wcsicmp(buf, L"0") == 0 || _wcsicmp(buf, L"false") == 0))
    {
        return false;
    }
    return true;
}

HRESULT D3D12UpdateDisplayState(
    __out_ecount(1) bool *pDisplayStateChanged,
    __out_ecount(1) int *pDisplayCount)
{
    if (!pDisplayStateChanged || !pDisplayCount)
    {
        return E_INVALIDARG;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    bool wasInitialized = mgr.IsInitialized();
    ULONG prevUniqueness = mgr.GetDisplayUniqueness();

    HRESULT hr = mgr.EnsureInitialized(GetWpfRenderBackend());
    if (FAILED(hr))
    {
        *pDisplayStateChanged = false;
        *pDisplayCount = 0;
        return hr;
    }

    *pDisplayStateChanged = !wasInitialized || (mgr.GetDisplayUniqueness() != prevUniqueness);
    *pDisplayCount = 1;
    return S_OK;
}

void D3D12QueryGraphicsAccelerationCaps(
    bool fReturnCommonMinimum,
    __out_ecount(1) ULONG *pulDisplayUniqueness,
    __out_ecount(1) MilGraphicsAccelerationCaps *pCaps)
{
    UNREFERENCED_PARAMETER(fReturnCommonMinimum);

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    mgr.EnsureInitialized(GetWpfRenderBackend());

    if (pulDisplayUniqueness)
    {
        *pulDisplayUniqueness = mgr.GetDisplayUniqueness();
    }

    if (pCaps)
    {
        ZeroMemory(pCaps, sizeof(*pCaps));
        // Report Tier 2 caps with native PS/VS 3.0 support on both HW D3D12 and WARP12
        // (ShaderEffects translate ps_2_0/ps_3_0 to SM5 via the vendored D3D9On12 ShaderConverter).
        pCaps->TierValue = MIL_TIER(2, 0);
        pCaps->HasWDDMSupport = TRUE;
        pCaps->PixelShaderVersion = D3DPS_VERSION(3, 0);
        pCaps->VertexShaderVersion = D3DVS_VERSION(3, 0);
        pCaps->MaxTextureWidth = 16384;
        pCaps->MaxTextureHeight = 16384;
        pCaps->WindowCompatibleMode = TRUE;
        pCaps->BitsPerPixel = 32;
        pCaps->HasSSE2Support = CCPUInfo::HasSSE2ForEffects();
    }
}

HRESULT D3D12CreateDesktopRenderTarget(
    __in_opt HWND hwnd,
    MilWindowLayerType::Enum eWindowLayerType,
    MilRTInitialization::Flags dwFlags,
    __deref_out_ecount(1) IMILRenderTargetHWND **ppIRenderTarget)
{
    return CD3D12HwndRenderTarget::Create(hwnd, eWindowLayerType, dwFlags, ppIRenderTarget);
}

HRESULT D3D12CreateBitmapRenderTarget(
    UINT width,
    UINT height,
    MilPixelFormat::Enum format,
    FLOAT dpiX,
    FLOAT dpiY,
    MilRTInitialization::Flags dwFlags,
    __deref_out_ecount(1) IMILRenderTargetBitmap **ppIRenderTargetBitmap)
{
    return CD3D12BitmapRenderTarget::Create(width, height, format, dpiX, dpiY, dwFlags, ppIRenderTargetBitmap);
}

HRESULT D3D12CreateBitmapRenderTargetForExistingBitmap(
    __inout_ecount(1) IWGXBitmap *pIBitmap,
    __deref_out_ecount(1) IMILRenderTargetBitmap **ppIRenderTargetBitmap)
{
    if (!pIBitmap || !ppIRenderTargetBitmap)
    {
        return E_INVALIDARG;
    }

    UINT w = 0, h = 0;
    MilPixelFormat::Enum fmt = MilPixelFormat::PBGRA32bpp;
    double dpiX = 96.0, dpiY = 96.0;

    HRESULT hr = pIBitmap->GetSize(&w, &h);
    if (FAILED(hr)) return hr;
    hr = pIBitmap->GetPixelFormat(&fmt);
    if (FAILED(hr)) return hr;
    pIBitmap->GetResolution(&dpiX, &dpiY);

    return CD3D12BitmapRenderTarget::Create(
        w, h, fmt,
        static_cast<FLOAT>(dpiX),
        static_cast<FLOAT>(dpiY),
        MilRTInitialization::Default,
        ppIRenderTargetBitmap);
}

void D3D12ShutdownBackend()
{
    D3D12ShutdownMediaEngine();
    CD3D12GeometryCache::GetInstance().Clear();
    CD3D12DeviceManager::GetInstance().Shutdown();
}
