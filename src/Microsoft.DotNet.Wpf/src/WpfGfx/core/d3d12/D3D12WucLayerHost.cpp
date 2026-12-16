// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12DeviceManager.h"
#include "D3D12HwndRenderTarget.h"
#include "D3D12WucLayerHost.h"

using Microsoft::WRL::ComPtr;

WucPromotedLayerState::WucPromotedLayerState()
    : layerId(0)
    , kind(WucPromotedLayerKind::None)
    , width(1)
    , height(1)
    , fallbackArgb(0x00000000u)
    , visualArgb(0xFF2563EBu)
    , cornerRadius(0.0f)
    , fAnimatePulse(false)
    , fHitTestVisible(true)
    , contentVersion(1)
    , hSurfaceHandle(nullptr)
    , fallbackWidth(0)
    , fallbackHeight(0)
{
    InitializeCriticalSection(&cs);
}

WucPromotedLayerState::~WucPromotedLayerState()
{
    if (hSurfaceHandle && hSurfaceHandle != INVALID_HANDLE_VALUE)
    {
        CloseHandle(hSurfaceHandle);
        hSurfaceHandle = nullptr;
    }

    if (spCustomVisual)
    {
        auto visualToRelease = spCustomVisual;
        spCustomVisual.Reset();
        CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
        if (mgr.IsInitialized())
        {
            mgr.InvokeOnWucThread([visualToRelease](ABI::Windows::UI::Composition::ICompositor *) mutable -> HRESULT
            {
                visualToRelease.Reset();
                return S_OK;
            });
        }
    }

    spSwapChain.Reset();
    DeleteCriticalSection(&cs);
}

namespace
{
    // Helper to convert straight ARGB32 into premultiplied PBGRA32 pixel bytes.
    inline void ArgbToPremulPbgra(UINT32 argb, BYTE outPbgra[4])
    {
        UINT32 a = (argb >> 24) & 0xFF;
        UINT32 r = (argb >> 16) & 0xFF;
        UINT32 g = (argb >> 8) & 0xFF;
        UINT32 b = argb & 0xFF;
        outPbgra[0] = static_cast<BYTE>((b * a + 127) / 255);
        outPbgra[1] = static_cast<BYTE>((g * a + 127) / 255);
        outPbgra[2] = static_cast<BYTE>((r * a + 127) / 255);
        outPbgra[3] = static_cast<BYTE>(a);
    }

    // IWICBitmapLock backed by an owned PBGRA32 pixel buffer for RTB / D3D9 / VisualBrush fallback.
    class CWucPromotedFallbackLock final : public IWICBitmapLock
    {
    public:
        CWucPromotedFallbackLock(UINT w, UINT h, std::vector<BYTE> &&pixels)
            : m_refCount(1)
            , m_width(w)
            , m_height(h)
            , m_pixels(std::move(pixels))
        {
        }

        STDMETHODIMP QueryInterface(REFIID riid, void **ppv) override
        {
            if (!ppv) return E_POINTER;
            if (riid == IID_IUnknown || riid == IID_IWICBitmapLock)
            {
                *ppv = static_cast<IWICBitmapLock *>(this);
                AddRef();
                return S_OK;
            }
            *ppv = nullptr;
            return E_NOINTERFACE;
        }

        STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&m_refCount); }
        STDMETHODIMP_(ULONG) Release() override
        {
            ULONG r = InterlockedDecrement(&m_refCount);
            if (r == 0) delete this;
            return r;
        }

        STDMETHODIMP GetSize(UINT *puiWidth, UINT *puiHeight) override
        {
            if (!puiWidth || !puiHeight) return E_INVALIDARG;
            *puiWidth = m_width;
            *puiHeight = m_height;
            return S_OK;
        }

        STDMETHODIMP GetStride(UINT *pcbStride) override
        {
            if (!pcbStride) return E_INVALIDARG;
            *pcbStride = m_width * 4;
            return S_OK;
        }

        STDMETHODIMP GetDataPointer(UINT *pcbBufferSize, WICInProcPointer *ppbData) override
        {
            if (!pcbBufferSize || !ppbData) return E_INVALIDARG;
            *pcbBufferSize = static_cast<UINT>(m_pixels.size());
            *ppbData = m_pixels.empty() ? nullptr : m_pixels.data();
            return S_OK;
        }

        STDMETHODIMP GetPixelFormat(WICPixelFormatGUID *pPixelFormat) override
        {
            if (!pPixelFormat) return E_INVALIDARG;
            *pPixelFormat = GUID_WICPixelFormat32bppPBGRA;
            return S_OK;
        }

    private:
        volatile LONG m_refCount;
        UINT m_width;
        UINT m_height;
        std::vector<BYTE> m_pixels;
    };

    // IWICBitmap wrapped inside CWICWrapperBitmap so it travels through WPF's standard
    // TYPE_BITMAPSOURCE DUCE pipeline with zero DUCE schema changes. When drawn onto a
    // CD3D12HwndRenderTarget, CD3D12WucLayerRegistry intercepts it for Stage 2 WUC promotion;
    // when drawn onto RenderTargetBitmap, VisualBrush, or D3D9, it serves fallback pixels cleanly.
    class CWucPromotedLayerWicBitmap final : public IWICBitmap
    {
    public:
        explicit CWucPromotedLayerWicBitmap(std::shared_ptr<WucPromotedLayerState> spState)
            : m_refCount(1)
            , m_spState(std::move(spState))
            , m_pRegisteredWrapper(nullptr)
            , m_dpiX(96.0)
            , m_dpiY(96.0)
        {
        }

        ~CWucPromotedLayerWicBitmap()
        {
            if (m_pRegisteredWrapper)
            {
                CD3D12WucLayerRegistry::GetInstance().UnregisterBitmapPointer(m_pRegisteredWrapper);
                m_pRegisteredWrapper = nullptr;
            }
        }

        void SetRegisteredWrapper(IWGXBitmapSource *pWrapper)
        {
            m_pRegisteredWrapper = pWrapper;
        }

        STDMETHODIMP QueryInterface(REFIID riid, void **ppv) override
        {
            if (!ppv) return E_POINTER;
            if (riid == IID_IUnknown || riid == IID_IWICBitmapSource || riid == IID_IWICBitmap)
            {
                *ppv = static_cast<IWICBitmap *>(this);
                AddRef();
                return S_OK;
            }
            *ppv = nullptr;
            return E_NOINTERFACE;
        }

        STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&m_refCount); }
        STDMETHODIMP_(ULONG) Release() override
        {
            ULONG r = InterlockedDecrement(&m_refCount);
            if (r == 0) delete this;
            return r;
        }

        STDMETHODIMP GetSize(UINT *puiWidth, UINT *puiHeight) override
        {
            if (!puiWidth || !puiHeight) return E_INVALIDARG;
            EnterCriticalSection(&m_spState->cs);
            *puiWidth = std::max<UINT>(1u, m_spState->width);
            *puiHeight = std::max<UINT>(1u, m_spState->height);
            LeaveCriticalSection(&m_spState->cs);
            return S_OK;
        }

        STDMETHODIMP GetPixelFormat(WICPixelFormatGUID *pPixelFormat) override
        {
            if (!pPixelFormat) return E_INVALIDARG;
            *pPixelFormat = GUID_WICPixelFormat32bppPBGRA;
            return S_OK;
        }

        STDMETHODIMP GetResolution(double *pDpiX, double *pDpiY) override
        {
            if (!pDpiX || !pDpiY) return E_INVALIDARG;
            *pDpiX = m_dpiX;
            *pDpiY = m_dpiY;
            return S_OK;
        }

        STDMETHODIMP CopyPalette(IWICPalette *) override
        {
            return WINCODEC_ERR_PALETTEUNAVAILABLE;
        }

        void MaterializeFallbackBuffer(UINT &outW, UINT &outH, std::vector<BYTE> &outPixels)
        {
            UINT32 fillArgb = 0;
            EnterCriticalSection(&m_spState->cs);
            outW = std::max<UINT>(1u, m_spState->width);
            outH = std::max<UINT>(1u, m_spState->height);
            if (!m_spState->fallbackPixels.empty() &&
                m_spState->fallbackWidth == outW &&
                m_spState->fallbackHeight == outH)
            {
                outPixels = m_spState->fallbackPixels;
                LeaveCriticalSection(&m_spState->cs);
                return;
            }
            fillArgb = (m_spState->kind == WucPromotedLayerKind::SolidColorVisual)
                ? m_spState->visualArgb
                : m_spState->fallbackArgb;
            LeaveCriticalSection(&m_spState->cs);

            outPixels.resize(static_cast<size_t>(outW) * outH * 4);
            BYTE pbgra[4] = {};
            ArgbToPremulPbgra(fillArgb, pbgra);
            UINT32 packed = 0;
            memcpy(&packed, pbgra, sizeof(UINT32));
            UINT32 *pDst = reinterpret_cast<UINT32 *>(outPixels.data());
            size_t totalPixels = static_cast<size_t>(outW) * outH;
            for (size_t i = 0; i < totalPixels; ++i)
            {
                pDst[i] = packed;
            }
        }

        STDMETHODIMP CopyPixels(
            const WICRect *prc,
            UINT cbStride,
            UINT cbBufferSize,
            BYTE *pbBuffer) override
        {
            if (!pbBuffer) return E_INVALIDARG;

            UINT w = 1, h = 1;
            std::vector<BYTE> pixels;
            MaterializeFallbackBuffer(w, h, pixels);

            WICRect rc = { 0, 0, static_cast<INT>(w), static_cast<INT>(h) };
            if (prc)
            {
                rc = *prc;
            }
            if (rc.X < 0 || rc.Y < 0 || rc.Width < 0 || rc.Height < 0 ||
                static_cast<UINT>(rc.X + rc.Width) > w ||
                static_cast<UINT>(rc.Y + rc.Height) > h)
            {
                return E_INVALIDARG;
            }
            UINT rowBytes = static_cast<UINT>(rc.Width) * 4;
            if (cbStride < rowBytes ||
                (rc.Height > 0 && static_cast<size_t>(rc.Height - 1) * cbStride + rowBytes > cbBufferSize))
            {
                return E_INVALIDARG;
            }

            for (INT y = 0; y < rc.Height; ++y)
            {
                const BYTE *pSrc = pixels.data() + (static_cast<size_t>(rc.Y + y) * w + rc.X) * 4;
                memcpy(pbBuffer + static_cast<size_t>(y) * cbStride, pSrc, rowBytes);
            }
            return S_OK;
        }

        STDMETHODIMP Lock(
            const WICRect *prcLock,
            DWORD,
            IWICBitmapLock **ppILock) override
        {
            if (!ppILock) return E_INVALIDARG;
            UINT w = 1, h = 1;
            std::vector<BYTE> pixels;
            MaterializeFallbackBuffer(w, h, pixels);

            WICRect rc = { 0, 0, static_cast<INT>(w), static_cast<INT>(h) };
            if (prcLock)
            {
                rc = *prcLock;
            }
            if (rc.X < 0 || rc.Y < 0 || rc.Width <= 0 || rc.Height <= 0 ||
                static_cast<UINT>(rc.X + rc.Width) > w ||
                static_cast<UINT>(rc.Y + rc.Height) > h)
            {
                return E_INVALIDARG;
            }

            UINT subW = static_cast<UINT>(rc.Width);
            UINT subH = static_cast<UINT>(rc.Height);
            std::vector<BYTE> subPixels(static_cast<size_t>(subW) * subH * 4);
            for (UINT y = 0; y < subH; ++y)
            {
                const BYTE *pSrc = pixels.data() + (static_cast<size_t>(rc.Y + y) * w + rc.X) * 4;
                memcpy(subPixels.data() + static_cast<size_t>(y) * subW * 4, pSrc, static_cast<size_t>(subW) * 4);
            }

            auto *pLock = new (std::nothrow) CWucPromotedFallbackLock(subW, subH, std::move(subPixels));
            if (!pLock) return E_OUTOFMEMORY;
            *ppILock = pLock;
            return S_OK;
        }

        STDMETHODIMP SetPalette(IWICPalette *) override { return S_OK; }
        STDMETHODIMP SetResolution(double dpiX, double dpiY) override
        {
            m_dpiX = dpiX;
            m_dpiY = dpiY;
            return S_OK;
        }

    private:
        volatile LONG m_refCount;
        std::shared_ptr<WucPromotedLayerState> m_spState;
        IWGXBitmapSource *m_pRegisteredWrapper;
        double m_dpiX;
        double m_dpiY;
    };
}

CD3D12WucLayerRegistry &CD3D12WucLayerRegistry::GetInstance()
{
    static CD3D12WucLayerRegistry s_instance;
    return s_instance;
}

CD3D12WucLayerRegistry::CD3D12WucLayerRegistry()
    : m_nextLayerId(1)
    , m_activeBitmapCount(0)
{
    InitializeSRWLock(&m_lock);
}

CD3D12WucLayerRegistry::~CD3D12WucLayerRegistry() = default;

HRESULT CD3D12WucLayerRegistry::CreatePromotedLayer(
    UINT width,
    UINT height,
    UINT32 fallbackArgb,
    __out UINT64 *pLayerId,
    __deref_out IWICBitmapSource **ppWicBitmap,
    __deref_out IWICBitmapSource **ppDuceWrapper)
{
    if (!pLayerId || !ppWicBitmap || !ppDuceWrapper)
    {
        return E_INVALIDARG;
    }

    *pLayerId = 0;
    *ppWicBitmap = nullptr;
    *ppDuceWrapper = nullptr;

    auto spState = std::make_shared<WucPromotedLayerState>();
    spState->layerId = m_nextLayerId.fetch_add(1, std::memory_order_relaxed);
    spState->width = std::max<UINT>(1u, width);
    spState->height = std::max<UINT>(1u, height);
    spState->fallbackArgb = fallbackArgb;

    auto *pInnerWic = new (std::nothrow) CWucPromotedLayerWicBitmap(spState);
    if (!pInnerWic)
    {
        return E_OUTOFMEMORY;
    }

    IWGXBitmap *pWgxWrapper = nullptr;
    HRESULT hr = CWICWrapperBitmap::Create(pInnerWic, &pWgxWrapper);
    if (FAILED(hr))
    {
        pInnerWic->Release();
        return hr;
    }

    IWGXBitmapSource *pBitmapKey = static_cast<IWGXBitmapSource *>(pWgxWrapper);
    pInnerWic->SetRegisteredWrapper(pBitmapKey);

    AcquireSRWLockExclusive(&m_lock);
    m_layersById[spState->layerId] = spState;
    m_layersByBitmap[pBitmapKey] = spState;
    m_activeBitmapCount.fetch_add(1, std::memory_order_relaxed);
    ReleaseSRWLockExclusive(&m_lock);

    // Caller receives one ref on pInnerWic (IWICBitmapSource for BitmapSource.WicSourceHandle)
    // and one ref on CWICWrapperBitmap's IWICBitmapSource subobject (matching
    // MilResource_CreateCWICWrapperBitmap / CMilSlaveBitmap::ProcessSource).
    // CWICWrapperBitmap also holds its own ref on pInnerWic.
    *pLayerId = spState->layerId;
    *ppWicBitmap = static_cast<IWICBitmapSource *>(pInnerWic);
    *ppDuceWrapper = static_cast<IWICBitmapSource *>(static_cast<CWICWrapperBitmap *>(pWgxWrapper));
    return S_OK;
}

std::shared_ptr<WucPromotedLayerState> CD3D12WucLayerRegistry::FindById(UINT64 layerId)
{
    if (layerId == 0) return nullptr;
    AcquireSRWLockShared(&m_lock);
    auto it = m_layersById.find(layerId);
    std::shared_ptr<WucPromotedLayerState> spResult = (it != m_layersById.end()) ? it->second : nullptr;
    ReleaseSRWLockShared(&m_lock);
    return spResult;
}

std::shared_ptr<WucPromotedLayerState> CD3D12WucLayerRegistry::LookupByBitmapSource(IWGXBitmapSource *pBitmapSource)
{
    if (!pBitmapSource || m_activeBitmapCount.load(std::memory_order_relaxed) == 0)
    {
        return nullptr;
    }

    AcquireSRWLockShared(&m_lock);
    auto it = m_layersByBitmap.find(pBitmapSource);
    std::shared_ptr<WucPromotedLayerState> spResult = (it != m_layersByBitmap.end()) ? it->second.lock() : nullptr;
    ReleaseSRWLockShared(&m_lock);
    return spResult;
}

void CD3D12WucLayerRegistry::UnregisterBitmapPointer(IWGXBitmapSource *pBitmapSource)
{
    if (!pBitmapSource) return;
    AcquireSRWLockExclusive(&m_lock);
    auto it = m_layersByBitmap.find(pBitmapSource);
    if (it != m_layersByBitmap.end())
    {
        m_layersByBitmap.erase(it);
        m_activeBitmapCount.fetch_sub(1, std::memory_order_relaxed);
    }
    ReleaseSRWLockExclusive(&m_lock);
}

void CD3D12WucLayerRegistry::DestroyLayer(UINT64 layerId)
{
    if (layerId == 0) return;
    std::shared_ptr<WucPromotedLayerState> spRemoved;
    AcquireSRWLockExclusive(&m_lock);
    auto it = m_layersById.find(layerId);
    if (it != m_layersById.end())
    {
        spRemoved = std::move(it->second);
        m_layersById.erase(it);
    }
    ReleaseSRWLockExclusive(&m_lock);
}

void CD3D12WucLayerRegistry::RegisterHwndTarget(HWND hwnd, CD3D12HwndRenderTarget *pTarget)
{
    if (!hwnd || !pTarget) return;
    AcquireSRWLockExclusive(&m_lock);
    m_hwndTargets[hwnd] = pTarget;
    ReleaseSRWLockExclusive(&m_lock);
}

void CD3D12WucLayerRegistry::UnregisterHwndTarget(HWND hwnd, CD3D12HwndRenderTarget *pTarget)
{
    if (!hwnd) return;
    AcquireSRWLockExclusive(&m_lock);
    auto it = m_hwndTargets.find(hwnd);
    if (it != m_hwndTargets.end() && it->second == pTarget)
    {
        m_hwndTargets.erase(it);
    }
    ReleaseSRWLockExclusive(&m_lock);
}

HRESULT CD3D12WucLayerRegistry::GetLayeredRegionStats(HWND hwnd, __out MilWucLayeredRegionStats *pStats)
{
    if (!hwnd || !pStats || pStats->StructSize < sizeof(MilWucLayeredRegionStats))
    {
        return E_INVALIDARG;
    }

    AcquireSRWLockShared(&m_lock);
    auto it = m_hwndTargets.find(hwnd);
    if (it == m_hwndTargets.end() || !it->second)
    {
        ReleaseSRWLockShared(&m_lock);
        return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
    }
    it->second->GetLayeredRegionStats(pStats);
    ReleaseSRWLockShared(&m_lock);
    return S_OK;
}

HRESULT CD3D12WucLayerRegistry::GetWindowDiagnostics(HWND hwnd, __out MilWucWindowDiagnostics *pDiag)
{
    if (!hwnd || !pDiag || pDiag->StructSize < sizeof(MilWucWindowDiagnostics))
    {
        return E_INVALIDARG;
    }

    AcquireSRWLockShared(&m_lock);
    auto it = m_hwndTargets.find(hwnd);
    if (it == m_hwndTargets.end() || !it->second)
    {
        ReleaseSRWLockShared(&m_lock);
        return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
    }
    it->second->GetWindowDiagnostics(pDiag);
    ReleaseSRWLockShared(&m_lock);
    return S_OK;
}

HRESULT CD3D12WucLayerRegistry::ApplyPendingLayeredRegion(HWND hwnd)
{
    if (!hwnd)
    {
        return E_INVALIDARG;
    }

    CD3D12HwndRenderTarget *pTarget = nullptr;
    AcquireSRWLockShared(&m_lock);
    auto it = m_hwndTargets.find(hwnd);
    if (it != m_hwndTargets.end() && it->second)
    {
        pTarget = it->second;
        pTarget->AddRef();
    }
    ReleaseSRWLockShared(&m_lock);

    if (!pTarget)
    {
        return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
    }

    pTarget->ApplyPendingLayeredRegionOnUiThread();
    pTarget->Release();
    return S_OK;
}

bool IsWucNoRedirectionWindowEnabled()
{
    if (!IsD3D12BackendEnabled())
    {
        return false;
    }

    wchar_t buf[16] = {};
    DWORD len = GetEnvironmentVariableW(L"DOTNET_WPF_WUC_NOREDIRECTION", buf, ARRAYSIZE(buf));
    if (len > 0 && len < ARRAYSIZE(buf))
    {
        if (_wcsicmp(buf, L"0") == 0 || _wcsicmp(buf, L"false") == 0 || _wcsicmp(buf, L"off") == 0)
        {
            return false;
        }
    }

    return true;
}

bool IsWucGpuLayeredPresentEnabled()
{
    if (!IsD3D12BackendEnabled())
    {
        return false;
    }

    wchar_t buf[16] = {};
    DWORD len = GetEnvironmentVariableW(L"DOTNET_WPF_WUC_GPU_LAYERED", buf, ARRAYSIZE(buf));
    if (len > 0 && len < ARRAYSIZE(buf))
    {
        if (_wcsicmp(buf, L"0") == 0 || _wcsicmp(buf, L"false") == 0 || _wcsicmp(buf, L"off") == 0)
        {
            return false;
        }
    }

    return true;
}

bool IsWucVideoPromotionEnabled()
{
    if (!IsD3D12BackendEnabled())
    {
        return false;
    }

    wchar_t buf[16] = {};
    DWORD len = GetEnvironmentVariableW(L"DOTNET_WPF_WUC_PROMOTE_VIDEO", buf, ARRAYSIZE(buf));
    if (len > 0 && len < ARRAYSIZE(buf))
    {
        if (_wcsicmp(buf, L"0") == 0 || _wcsicmp(buf, L"false") == 0 || _wcsicmp(buf, L"off") == 0)
        {
            return false;
        }
    }

    return true;
}

// ============================================================================
// Exported C ABI for PresentationCore / PresentationFramework WUC Stage 2
// ============================================================================

extern "C" BOOL WINAPI MilWuc_IsNoRedirectionWindowEnabled()
{
    return IsWucNoRedirectionWindowEnabled() ? TRUE : FALSE;
}

extern "C" BOOL WINAPI MilWuc_IsGpuLayeredPresentEnabled()
{
    return IsWucGpuLayeredPresentEnabled() ? TRUE : FALSE;
}

extern "C" UINT WINAPI MilWuc_GetApplyLayeredRegionMessage()
{
    return CD3D12LayeredRegionTracker::GetApplyLayeredRegionWindowMessage();
}

extern "C" HRESULT WINAPI MilWuc_ApplyPendingLayeredRegion(HWND hwnd)
{
    return CD3D12WucLayerRegistry::GetInstance().ApplyPendingLayeredRegion(hwnd);
}

extern "C" HRESULT WINAPI MilWuc_GetLayeredRegionStats(
    HWND hwnd,
    __inout MilWucLayeredRegionStats *pStats)
{
    return CD3D12WucLayerRegistry::GetInstance().GetLayeredRegionStats(hwnd, pStats);
}

extern "C" HRESULT WINAPI MilWuc_GetWindowDiagnostics(
    HWND hwnd,
    __inout MilWucWindowDiagnostics *pDiag)
{
    return CD3D12WucLayerRegistry::GetInstance().GetWindowDiagnostics(hwnd, pDiag);
}

extern "C" HRESULT WINAPI MilWuc_GetCompositor(
    __deref_out void **ppCompositor)
{
    if (!ppCompositor)
    {
        return E_INVALIDARG;
    }
    *ppCompositor = nullptr;

    if (!IsD3D12BackendEnabled())
    {
        return E_NOTIMPL;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    HRESULT hr = mgr.EnsureInitialized(GetWpfRenderBackend());
    if (FAILED(hr))
    {
        return hr;
    }

    return mgr.InvokeOnWucThread([ppCompositor](ABI::Windows::UI::Composition::ICompositor *pCompositor) -> HRESULT
    {
        if (!pCompositor)
        {
            return E_UNEXPECTED;
        }
        pCompositor->AddRef();
        *ppCompositor = pCompositor;
        return S_OK;
    });
}

extern "C" HRESULT WINAPI MilWuc_CreatePromotedLayer(
    UINT width,
    UINT height,
    UINT32 fallbackArgb,
    __out UINT64 *pLayerId,
    __deref_out IWICBitmapSource **ppWicBitmap,
    __deref_out IWICBitmapSource **ppDuceWrapper)
{
    return CD3D12WucLayerRegistry::GetInstance().CreatePromotedLayer(
        width,
        height,
        fallbackArgb,
        pLayerId,
        ppWicBitmap,
        ppDuceWrapper);
}

extern "C" HRESULT WINAPI MilWuc_DestroyPromotedLayer(UINT64 layerId)
{
    CD3D12WucLayerRegistry::GetInstance().DestroyLayer(layerId);
    return S_OK;
}

extern "C" HRESULT WINAPI MilWuc_SetPromotedLayerSize(
    UINT64 layerId,
    UINT width,
    UINT height)
{
    auto spState = CD3D12WucLayerRegistry::GetInstance().FindById(layerId);
    if (!spState)
    {
        return E_HANDLE;
    }

    EnterCriticalSection(&spState->cs);
    spState->width = std::max<UINT>(1u, width);
    spState->height = std::max<UINT>(1u, height);
    ++spState->contentVersion;
    LeaveCriticalSection(&spState->cs);
    return S_OK;
}

extern "C" HRESULT WINAPI MilWuc_SetPromotedLayerHitTestVisible(
    UINT64 layerId,
    BOOL isHitTestVisible)
{
    auto spState = CD3D12WucLayerRegistry::GetInstance().FindById(layerId);
    if (!spState)
    {
        return E_HANDLE;
    }

    EnterCriticalSection(&spState->cs);
    spState->fHitTestVisible = (isHitTestVisible != FALSE);
    LeaveCriticalSection(&spState->cs);
    return S_OK;
}

extern "C" HRESULT WINAPI MilWuc_SetPromotedLayerSwapChain(
    UINT64 layerId,
    __in_opt IUnknown *pSwapChain)
{
    auto spState = CD3D12WucLayerRegistry::GetInstance().FindById(layerId);
    if (!spState)
    {
        return E_HANDLE;
    }

    ComPtr<IDXGISwapChain1> spSc1;
    UINT scWidth = 0;
    UINT scHeight = 0;
    if (pSwapChain)
    {
        HRESULT hr = pSwapChain->QueryInterface(IID_PPV_ARGS(&spSc1));
        if (FAILED(hr))
        {
            return hr;
        }
        DXGI_SWAP_CHAIN_DESC1 desc = {};
        if (SUCCEEDED(spSc1->GetDesc1(&desc)))
        {
            scWidth = desc.Width;
            scHeight = desc.Height;
        }
    }

    EnterCriticalSection(&spState->cs);
    if (spState->hSurfaceHandle && spState->hSurfaceHandle != INVALID_HANDLE_VALUE)
    {
        CloseHandle(spState->hSurfaceHandle);
        spState->hSurfaceHandle = nullptr;
    }
    spState->spCustomVisual.Reset();
    spState->spSwapChain = spSc1;
    spState->kind = spSc1 ? WucPromotedLayerKind::SwapChain : WucPromotedLayerKind::None;
    if (spState->width <= 1 && scWidth > 0) spState->width = scWidth;
    if (spState->height <= 1 && scHeight > 0) spState->height = scHeight;
    ++spState->contentVersion;
    LeaveCriticalSection(&spState->cs);
    return S_OK;
}

extern "C" HRESULT WINAPI MilWuc_SetPromotedLayerSurfaceHandle(
    UINT64 layerId,
    __in_opt HANDLE hSurfaceHandle)
{
    auto spState = CD3D12WucLayerRegistry::GetInstance().FindById(layerId);
    if (!spState)
    {
        return E_HANDLE;
    }

    HANDLE hDup = nullptr;
    if (hSurfaceHandle && hSurfaceHandle != INVALID_HANDLE_VALUE)
    {
        if (!DuplicateHandle(
                GetCurrentProcess(),
                hSurfaceHandle,
                GetCurrentProcess(),
                &hDup,
                0,
                FALSE,
                DUPLICATE_SAME_ACCESS))
        {
            return HRESULT_FROM_WIN32(GetLastError());
        }
    }

    EnterCriticalSection(&spState->cs);
    if (spState->hSurfaceHandle && spState->hSurfaceHandle != INVALID_HANDLE_VALUE)
    {
        CloseHandle(spState->hSurfaceHandle);
        spState->hSurfaceHandle = nullptr;
    }
    spState->spSwapChain.Reset();
    spState->spCustomVisual.Reset();
    spState->hSurfaceHandle = hDup;
    spState->kind = hDup ? WucPromotedLayerKind::SurfaceHandle : WucPromotedLayerKind::None;
    ++spState->contentVersion;
    LeaveCriticalSection(&spState->cs);
    return S_OK;
}

extern "C" HRESULT WINAPI MilWuc_SetPromotedLayerCustomVisual(
    UINT64 layerId,
    __in_opt IUnknown *pVisual)
{
    auto spState = CD3D12WucLayerRegistry::GetInstance().FindById(layerId);
    if (!spState)
    {
        return E_HANDLE;
    }

    ComPtr<ABI::Windows::UI::Composition::IVisual> spVis;
    if (pVisual)
    {
        HRESULT hr = pVisual->QueryInterface(IID_PPV_ARGS(&spVis));
        if (FAILED(hr))
        {
            return hr;
        }
    }

    EnterCriticalSection(&spState->cs);
    if (spState->hSurfaceHandle && spState->hSurfaceHandle != INVALID_HANDLE_VALUE)
    {
        CloseHandle(spState->hSurfaceHandle);
        spState->hSurfaceHandle = nullptr;
    }
    spState->spSwapChain.Reset();
    spState->spCustomVisual = spVis;
    spState->kind = spVis ? WucPromotedLayerKind::CustomVisual : WucPromotedLayerKind::None;
    ++spState->contentVersion;
    LeaveCriticalSection(&spState->cs);
    return S_OK;
}

extern "C" HRESULT WINAPI MilWuc_SetPromotedLayerSolidColorVisual(
    UINT64 layerId,
    UINT32 argbColor,
    FLOAT cornerRadius,
    BOOL animatePulse)
{
    auto spState = CD3D12WucLayerRegistry::GetInstance().FindById(layerId);
    if (!spState)
    {
        return E_HANDLE;
    }

    EnterCriticalSection(&spState->cs);
    if (spState->hSurfaceHandle && spState->hSurfaceHandle != INVALID_HANDLE_VALUE)
    {
        CloseHandle(spState->hSurfaceHandle);
        spState->hSurfaceHandle = nullptr;
    }
    spState->spSwapChain.Reset();
    spState->spCustomVisual.Reset();
    spState->kind = WucPromotedLayerKind::SolidColorVisual;
    spState->visualArgb = argbColor;
    spState->fallbackArgb = argbColor;
    spState->cornerRadius = std::max<FLOAT>(0.0f, cornerRadius);
    spState->fAnimatePulse = (animatePulse != FALSE);
    spState->fallbackPixels.clear();
    spState->fallbackWidth = 0;
    spState->fallbackHeight = 0;
    ++spState->contentVersion;
    LeaveCriticalSection(&spState->cs);
    return S_OK;
}

extern "C" HRESULT WINAPI MilWuc_SetPromotedLayerFallbackPixels(
    UINT64 layerId,
    UINT32 fallbackArgb)
{
    auto spState = CD3D12WucLayerRegistry::GetInstance().FindById(layerId);
    if (!spState)
    {
        return E_HANDLE;
    }

    EnterCriticalSection(&spState->cs);
    spState->fallbackArgb = fallbackArgb;
    spState->fallbackPixels.clear();
    spState->fallbackWidth = 0;
    spState->fallbackHeight = 0;
    ++spState->contentVersion;
    LeaveCriticalSection(&spState->cs);
    return S_OK;
}
