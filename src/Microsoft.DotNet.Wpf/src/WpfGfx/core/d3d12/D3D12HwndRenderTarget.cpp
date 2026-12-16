// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12DeviceManager.h"
#include "D3D12HwndRenderTarget.h"

using Microsoft::WRL::ComPtr;

CD3D12HwndRenderTarget::CD3D12HwndRenderTarget()
    : CD3D12RenderTargetBase(DisplayId::None)
    , m_hwnd(nullptr)
    , m_eWindowLayerType(MilWindowLayerType::NotLayered)
    , m_dwFlags(MilRTInitialization::Default)
    , m_transparencyFlags(MilTransparency::Opaque)
    , m_constantAlpha(1.0f)
    , m_colorKey{ 0.0f, 0.0f, 0.0f, 0.0f }
    , m_fWholeTargetInvalid(true)
{
    SetRectEmpty(&m_rcPosition);
}

CD3D12HwndRenderTarget::~CD3D12HwndRenderTarget()
{
    m_wucHost.Shutdown();
}

HRESULT CD3D12HwndRenderTarget::Create(
    __in_opt HWND hwnd,
    MilWindowLayerType::Enum eWindowLayerType,
    MilRTInitialization::Flags dwFlags,
    __deref_out_ecount(1) IMILRenderTargetHWND **ppIRenderTarget)
{
    if (!ppIRenderTarget)
    {
        return E_INVALIDARG;
    }

    auto *pRT = new CD3D12HwndRenderTarget();
    if (!pRT)
    {
        return E_OUTOFMEMORY;
    }

    pRT->AddRef();
    HRESULT hr = pRT->Initialize(hwnd, eWindowLayerType, dwFlags);
    if (FAILED(hr))
    {
        pRT->Release();
        return hr;
    }

    *ppIRenderTarget = pRT;
    return S_OK;
}

HRESULT CD3D12HwndRenderTarget::Initialize(
    __in_opt HWND hwnd,
    MilWindowLayerType::Enum eWindowLayerType,
    MilRTInitialization::Flags dwFlags)
{
    m_hwnd = hwnd;
    m_eWindowLayerType = eWindowLayerType;
    m_dwFlags = dwFlags;

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    HRESULT hr = mgr.EnsureInitialized(GetWpfRenderBackend());
    if (FAILED(hr))
    {
        return hr;
    }

    UINT width = 1;
    UINT height = 1;
    if (hwnd && IsWindow(hwnd))
    {
        RECT rcClient = {};
        if (GetClientRect(hwnd, &rcClient))
        {
            width = std::max<UINT>(1u, static_cast<UINT>(std::max<LONG>(0, rcClient.right - rcClient.left)));
            height = std::max<UINT>(1u, static_cast<UINT>(std::max<LONG>(0, rcClient.bottom - rcClient.top)));
            m_rcPosition = rcClient;
        }
    }

    bool fSupportsAlpha = (eWindowLayerType != MilWindowLayerType::NotLayered);

    hr = EnsureRenderTargetSurface(width, height, MilPixelFormat::PBGRA32bpp, fSupportsAlpha);
    if (FAILED(hr))
    {
        return hr;
    }

    if (hwnd && IsWindow(hwnd))
    {
        hr = m_wucHost.Initialize(hwnd, width, height, fSupportsAlpha);
        if (FAILED(hr))
        {
            return hr;
        }
    }

    m_fWholeTargetInvalid = true;
    return S_OK;
}

STDMETHODIMP CD3D12HwndRenderTarget::HrFindInterface(
    __in_ecount(1) REFIID riid,
    __deref_out void **ppv)
{
    if (!ppv)
    {
        return E_INVALIDARG;
    }

    if (riid == IID_IMILRenderTargetHWND)
    {
        *ppv = static_cast<IMILRenderTargetHWND *>(this);
        return S_OK;
    }

    return CBaseRenderTarget::HrFindInterface(riid, ppv);
}

STDMETHODIMP CD3D12HwndRenderTarget::SetPosition(__in_ecount(1) MilRectF const *prc)
{
    if (!prc)
    {
        return E_INVALIDARG;
    }

    LONG left = static_cast<LONG>(floorf(prc->left));
    LONG top = static_cast<LONG>(floorf(prc->top));
    LONG right = static_cast<LONG>(ceilf(prc->right));
    LONG bottom = static_cast<LONG>(ceilf(prc->bottom));

    UINT newW = static_cast<UINT>(std::max<LONG>(0, right - left));
    UINT newH = static_cast<UINT>(std::max<LONG>(0, bottom - top));

    m_rcPosition.left = left;
    m_rcPosition.top = top;
    m_rcPosition.right = right;
    m_rcPosition.bottom = bottom;

    if (newW == 0 || newH == 0)
    {
        return S_OK;
    }

    if (newW != m_uWidth || newH != m_uHeight)
    {
        bool fSupportsAlpha = (m_eWindowLayerType != MilWindowLayerType::NotLayered) ||
                              ((m_transparencyFlags & MilTransparency::PerPixelAlpha) != 0);

        HRESULT hr = EnsureRenderTargetSurface(newW, newH, MilPixelFormat::PBGRA32bpp, fSupportsAlpha);
        if (FAILED(hr))
        {
            return hr;
        }

        if (m_hwnd && IsWindow(m_hwnd))
        {
            hr = m_wucHost.Resize(newW, newH);
            if (FAILED(hr))
            {
                return hr;
            }
        }

        m_fWholeTargetInvalid = true;
        m_invalidRegions.clear();
    }

    return S_OK;
}

STDMETHODIMP CD3D12HwndRenderTarget::GetInvalidRegions(
    __deref_out_ecount(*pNumRegions) MilRectF const **prgRegions,
    __out_ecount(1) UINT *pNumRegions,
    __out_ecount(1) bool *fWholeTargetInvalid)
{
    if (!prgRegions || !pNumRegions || !fWholeTargetInvalid)
    {
        return E_INVALIDARG;
    }

    if (m_fWholeTargetInvalid)
    {
        *fWholeTargetInvalid = true;
        *prgRegions = nullptr;
        *pNumRegions = 0;
    }
    else
    {
        *fWholeTargetInvalid = false;
        *prgRegions = m_invalidRegions.empty() ? nullptr : m_invalidRegions.data();
        *pNumRegions = static_cast<UINT>(m_invalidRegions.size());
    }

    return S_OK;
}

STDMETHODIMP CD3D12HwndRenderTarget::UpdatePresentProperties(
    MilTransparency::Flags transparencyFlags,
    FLOAT constantAlpha,
    __in_ecount(1) MilColorF const &colorKey)
{
    m_transparencyFlags = transparencyFlags;
    m_constantAlpha = constantAlpha;
    m_colorKey = colorKey;
    return S_OK;
}

STDMETHODIMP CD3D12HwndRenderTarget::Present()
{
    HRESULT hr = FlushD2D();
    if (FAILED(hr))
    {
        return hr;
    }

    if (m_wucHost.IsInitialized() && m_spRenderTargetTex)
    {
        hr = m_wucHost.PresentFromTexture(m_spRenderTargetTex.Get(), false);
        if (hr == DXGI_ERROR_DEVICE_REMOVED || hr == DXGI_ERROR_DEVICE_RESET)
        {
            CD3D12DeviceManager::GetInstance().RecoverFromDeviceLost();
            return WGXERR_DISPLAYSTATEINVALID;
        }
    }

    m_fWholeTargetInvalid = false;
    m_invalidRegions.clear();
    return hr;
}

STDMETHODIMP CD3D12HwndRenderTarget::ScrollBlt(
    __in_ecount(1) const RECT *prcSource,
    __in_ecount(1) const RECT *prcDest)
{
    if (!prcSource || !prcDest || !m_spRenderTargetTex)
    {
        return E_INVALIDARG;
    }

    HRESULT hr = FlushD2D();
    if (FAILED(hr))
    {
        return hr;
    }

    LONG srcW = prcSource->right - prcSource->left;
    LONG srcH = prcSource->bottom - prcSource->top;
    if (srcW <= 0 || srcH <= 0)
    {
        return S_OK;
    }

    // Clamp to surface bounds
    LONG sx0 = std::max<LONG>(0, prcSource->left);
    LONG sy0 = std::max<LONG>(0, prcSource->top);
    LONG sx1 = std::min<LONG>(static_cast<LONG>(m_uWidth), prcSource->right);
    LONG sy1 = std::min<LONG>(static_cast<LONG>(m_uHeight), prcSource->bottom);
    LONG dx0 = prcDest->left + (sx0 - prcSource->left);
    LONG dy0 = prcDest->top + (sy0 - prcSource->top);

    if (dx0 < 0) { sx0 -= dx0; dx0 = 0; }
    if (dy0 < 0) { sy0 -= dy0; dy0 = 0; }
    LONG copyW = std::min<LONG>(sx1 - sx0, static_cast<LONG>(m_uWidth) - dx0);
    LONG copyH = std::min<LONG>(sy1 - sy0, static_cast<LONG>(m_uHeight) - dy0);
    if (copyW <= 0 || copyH <= 0)
    {
        return S_OK;
    }

    // Use a temporary GPU copy so overlapping source/dest scroll rects are always exact.
    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<ID3D11Device> spD3D11 = mgr.GetD3D11Device();
    ComPtr<ID3D11DeviceContext> spCtx = mgr.GetD3D11Context();
    if (!spD3D11 || !spCtx)
    {
        return E_UNEXPECTED;
    }

    D3D11_TEXTURE2D_DESC tmpDesc = {};
    tmpDesc.Width = static_cast<UINT>(copyW);
    tmpDesc.Height = static_cast<UINT>(copyH);
    tmpDesc.MipLevels = 1;
    tmpDesc.ArraySize = 1;
    tmpDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    tmpDesc.SampleDesc.Count = 1;
    tmpDesc.Usage = D3D11_USAGE_DEFAULT;

    ComPtr<ID3D11Texture2D> spTemp;
    EnterCriticalSection(&mgr.GetDeviceLock());
    hr = spD3D11->CreateTexture2D(&tmpDesc, nullptr, &spTemp);
    if (SUCCEEDED(hr))
    {
        D3D11_BOX srcBox = {
            static_cast<UINT>(sx0), static_cast<UINT>(sy0), 0,
            static_cast<UINT>(sx0 + copyW), static_cast<UINT>(sy0 + copyH), 1
        };
        spCtx->CopySubresourceRegion(spTemp.Get(), 0, 0, 0, 0, m_spRenderTargetTex.Get(), 0, &srcBox);
        spCtx->CopySubresourceRegion(
            m_spRenderTargetTex.Get(), 0,
            static_cast<UINT>(dx0), static_cast<UINT>(dy0), 0,
            spTemp.Get(), 0, nullptr);
    }
    LeaveCriticalSection(&mgr.GetDeviceLock());

    return hr;
}

STDMETHODIMP CD3D12HwndRenderTarget::Invalidate(__in_ecount_opt(1) MilRectF const *prc)
{
    if (!prc)
    {
        m_fWholeTargetInvalid = true;
        m_invalidRegions.clear();
        return S_OK;
    }

    if (!m_fWholeTargetInvalid)
    {
        m_invalidRegions.push_back(*prc);
        if (m_invalidRegions.size() > 16)
        {
            m_fWholeTargetInvalid = true;
            m_invalidRegions.clear();
        }
    }

    return S_OK;
}

STDMETHODIMP_(VOID) CD3D12HwndRenderTarget::GetIntersectionWithDisplay(
    __in UINT iDisplay,
    __out_ecount(1) MilRectL &rcIntersection)
{
    if (iDisplay == 0)
    {
        rcIntersection.left = 0;
        rcIntersection.top = 0;
        rcIntersection.right = static_cast<LONG>(m_uWidth);
        rcIntersection.bottom = static_cast<LONG>(m_uHeight);
        return;
    }

    rcIntersection = { 0, 0, 0, 0 };
}

STDMETHODIMP CD3D12HwndRenderTarget::WaitForVBlank()
{
    return S_OK;
}

STDMETHODIMP_(VOID) CD3D12HwndRenderTarget::AdvanceFrame(UINT uFrameNumber)
{
    UNREFERENCED_PARAMETER(uFrameNumber);
}

STDMETHODIMP CD3D12HwndRenderTarget::CanAccelerateScroll(__out_ecount(1) bool *fCanAccelerateScroll)
{
    if (!fCanAccelerateScroll)
    {
        return E_POINTER;
    }
    *fCanAccelerateScroll = (m_spRenderTargetTex != nullptr);
    return S_OK;
}
