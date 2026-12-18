// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12DeviceManager.h"
#include "D3D12WucHost.h"
#include "D3D12MediaEnginePlayer.h"

using Microsoft::WRL::ComPtr;

namespace
{
    typedef HRESULT(WINAPI *PFN_WindowsCreateStringReference)(
        PCWSTR sourceString,
        UINT32 length,
        HSTRING_HEADER *hstringHeader,
        HSTRING *string);

    HRESULT CreateHStringRef(PCWSTR sz, HSTRING_HEADER *pHeader, HSTRING *pStr)
    {
        static PFN_WindowsCreateStringReference s_pfn = []() -> PFN_WindowsCreateStringReference
        {
            HMODULE hCombase = GetModuleHandleW(L"combase.dll");
            if (!hCombase)
            {
                hCombase = LoadLibraryW(L"combase.dll");
            }
            return hCombase
                ? reinterpret_cast<PFN_WindowsCreateStringReference>(
                    GetProcAddress(hCombase, "WindowsCreateStringReference"))
                : nullptr;
        }();

        if (!s_pfn)
        {
            return E_NOTIMPL;
        }
        return s_pfn(sz, static_cast<UINT32>(wcslen(sz)), pHeader, pStr);
    }

    ABI::Windows::UI::Color ArgbToWucColor(UINT32 argb)
    {
        ABI::Windows::UI::Color c = {};
        c.A = static_cast<BYTE>((argb >> 24) & 0xFF);
        c.R = static_cast<BYTE>((argb >> 16) & 0xFF);
        c.G = static_cast<BYTE>((argb >> 8) & 0xFF);
        c.B = static_cast<BYTE>(argb & 0xFF);
        return c;
    }

    void ApplyTransformAndClipToWrapper(
        ABI::Windows::UI::Composition::ICompositor *pCompositor,
        ABI::Windows::UI::Composition::IContainerVisual *pWrapper,
        ABI::Windows::UI::Composition::ISpriteVisual *pInnerSprite,
        ComPtr<ABI::Windows::UI::Composition::IInsetClip> &spInsetClip,
        const D2D1_MATRIX_3X2_F &worldToDevice,
        FLOAT srcW,
        FLOAT srcH,
        FLOAT opacity,
        bool fHasClip,
        const D2D1_RECT_F &clipRect)
    {
        using namespace ABI::Windows::UI::Composition;
        using namespace ABI::Windows::Foundation::Numerics;

        ComPtr<IVisual> spWrapVis;
        if (!pWrapper || FAILED(pWrapper->QueryInterface(IID_PPV_ARGS(&spWrapVis))))
        {
            return;
        }

        const bool fAxisAligned =
            fabsf(worldToDevice._12) < 1e-4f &&
            fabsf(worldToDevice._21) < 1e-4f &&
            worldToDevice._11 > 0.0f &&
            worldToDevice._22 > 0.0f;

        FLOAT visualW = std::max<FLOAT>(1.0f, srcW);
        FLOAT visualH = std::max<FLOAT>(1.0f, srcH);

        if (fAxisAligned)
        {
            FLOAT devX = worldToDevice._31;
            FLOAT devY = worldToDevice._32;
            FLOAT devW = std::max<FLOAT>(1.0f, visualW * worldToDevice._11);
            FLOAT devH = std::max<FLOAT>(1.0f, visualH * worldToDevice._22);

            Matrix4x4 identity = {
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 1, 0,
                0, 0, 0, 1
            };
            spWrapVis->put_TransformMatrix(identity);
            spWrapVis->put_Offset({ devX, devY, 0.0f });
            spWrapVis->put_Size({ devW, devH });

            if (pInnerSprite)
            {
                ComPtr<IVisual> spSpriteVis;
                if (SUCCEEDED(pInnerSprite->QueryInterface(IID_PPV_ARGS(&spSpriteVis))))
                {
                    spSpriteVis->put_Offset({ 0.0f, 0.0f, 0.0f });
                    spSpriteVis->put_Size({ devW, devH });
                }
            }

            if (fHasClip && pCompositor)
            {
                FLOAT leftInset = std::max<FLOAT>(0.0f, clipRect.left - devX);
                FLOAT topInset = std::max<FLOAT>(0.0f, clipRect.top - devY);
                FLOAT rightInset = std::max<FLOAT>(0.0f, (devX + devW) - clipRect.right);
                FLOAT bottomInset = std::max<FLOAT>(0.0f, (devY + devH) - clipRect.bottom);
                if (leftInset > 0.0f || topInset > 0.0f || rightInset > 0.0f || bottomInset > 0.0f)
                {
                    if (!spInsetClip)
                    {
                        pCompositor->CreateInsetClip(&spInsetClip);
                    }
                    if (spInsetClip)
                    {
                        spInsetClip->put_LeftInset(leftInset);
                        spInsetClip->put_TopInset(topInset);
                        spInsetClip->put_RightInset(rightInset);
                        spInsetClip->put_BottomInset(bottomInset);
                        ComPtr<ICompositionClip> spClipBase;
                        if (SUCCEEDED(spInsetClip.As(&spClipBase)))
                        {
                            spWrapVis->put_Clip(spClipBase.Get());
                        }
                    }
                }
                else
                {
                    spWrapVis->put_Clip(nullptr);
                }
            }
            else
            {
                spWrapVis->put_Clip(nullptr);
            }
        }
        else
        {
            Matrix4x4 mat = {
                worldToDevice._11, worldToDevice._12, 0.0f, 0.0f,
                worldToDevice._21, worldToDevice._22, 0.0f, 0.0f,
                0.0f,              0.0f,              1.0f, 0.0f,
                worldToDevice._31, worldToDevice._32, 0.0f, 1.0f
            };
            spWrapVis->put_Offset({ 0.0f, 0.0f, 0.0f });
            spWrapVis->put_Size({ visualW, visualH });
            spWrapVis->put_TransformMatrix(mat);
            spWrapVis->put_Clip(nullptr);

            if (pInnerSprite)
            {
                ComPtr<IVisual> spSpriteVis;
                if (SUCCEEDED(pInnerSprite->QueryInterface(IID_PPV_ARGS(&spSpriteVis))))
                {
                    spSpriteVis->put_Offset({ 0.0f, 0.0f, 0.0f });
                    spSpriteVis->put_Size({ visualW, visualH });
                }
            }
        }

        FLOAT clampedOpacity = std::max<FLOAT>(0.0f, std::min<FLOAT>(1.0f, opacity));
        spWrapVis->put_Opacity(clampedOpacity);
        spWrapVis->put_IsVisible(TRUE);
    }
}

CD3D12WucHost::CD3D12WucHost()
    : m_hwnd(nullptr)
    , m_width(0)
    , m_height(0)
    , m_fSupportsAlpha(false)
    , m_fUsingWuc(false)
    , m_fUseLayeredPresenter(false)
    , m_fHasNoRedirectionBitmap(false)
    , m_fOverlayAllocated(false)
    , m_fOverlayVisible(false)
    , m_opaqueBackgroundArgb(0xFF000000u)
    , m_activePromotedLayerCount(0)
    , m_activePromotedVideoCount(0)
    , m_hdcLayered(nullptr)
    , m_hbmLayered(nullptr)
    , m_hbmLayeredOld(nullptr)
    , m_pLayeredBits(nullptr)
    , m_layeredWidth(0)
    , m_layeredHeight(0)
{
}

CD3D12WucHost::~CD3D12WucHost()
{
    Shutdown();
}

HRESULT CD3D12WucHost::Initialize(HWND hwnd, UINT width, UINT height, bool fSupportsAlpha)
{
    Shutdown();

    if (!hwnd || !IsWindow(hwnd))
    {
        return E_INVALIDARG;
    }

    m_hwnd = hwnd;
    m_fSupportsAlpha = fSupportsAlpha;

    UINT safeW = std::max<UINT>(1u, width);
    UINT safeH = std::max<UINT>(1u, height);

    LONG_PTR exStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
    m_fHasNoRedirectionBitmap = (exStyle & WS_EX_NOREDIRECTIONBITMAP) != 0;
    if ((exStyle & WS_EX_LAYERED) != 0 && !m_fHasNoRedirectionBitmap)
    {
        // Legacy WS_EX_LAYERED HWND without WS_EX_NOREDIRECTIONBITMAP: present via UpdateLayeredWindow.
        m_fUseLayeredPresenter = true;
        m_width = safeW;
        m_height = safeH;
        return S_OK;
    }

    HRESULT hr = CreateSwapChain(safeW, safeH);
    if (FAILED(hr))
    {
        Shutdown();
        return hr;
    }

    hr = WrapSwapChainBuffers();
    if (FAILED(hr))
    {
        Shutdown();
        return hr;
    }

    m_width = safeW;
    m_height = safeH;

    // Bind Windows.UI.Composition Stage 1+2 tree on the dedicated CoreMessaging pump thread first,
    // falling back to DirectComposition if WinRT WUC activation is unavailable.
    hr = BindToWuc();
    if (SUCCEEDED(hr))
    {
        m_fUsingWuc = true;
    }
    else
    {
        m_fUsingWuc = false;
        hr = BindToDCompFallback();
        if (FAILED(hr))
        {
            // Keep swap chain alive for headless service sessions.
            hr = S_OK;
        }
    }

    // For GPU-flipped AllowsTransparency="True" (WS_EX_NOREDIRECTIONBITMAP) windows,
    // initialize the throttled (<= 10 fps) SetWindowRgn hit-test tracker.
    if (m_fSupportsAlpha && !m_fUseLayeredPresenter)
    {
        m_layeredRegionTracker.Initialize(m_hwnd, safeW, safeH);
    }

    return hr;
}

HRESULT CD3D12WucHost::CreateCompositionSwapChain(
    UINT width,
    UINT height,
    bool fPremultipliedAlpha,
    ComPtr<IDXGISwapChain3> &spOutSwapChain)
{
    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<IDXGIFactory4> spFactory = mgr.GetDxgiFactory();
    ComPtr<ID3D12CommandQueue> spQueue = mgr.GetCommandQueue();
    if (!spFactory || !spQueue)
    {
        return E_UNEXPECTED;
    }

    DXGI_SWAP_CHAIN_DESC1 desc = {};
    desc.Width = std::max<UINT>(1u, width);
    desc.Height = std::max<UINT>(1u, height);
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.Stereo = FALSE;
    desc.SampleDesc.Count = 1;
    desc.SampleDesc.Quality = 0;
    desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    desc.BufferCount = kBufferCount;
    // CreateSwapChainForComposition requires DXGI_SCALING_STRETCH; non-scaled presentation
    // is controlled by CompositionStretch_None + top-left alignment on the WUC SurfaceBrush.
    desc.Scaling = DXGI_SCALING_STRETCH;
    desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
    desc.AlphaMode = fPremultipliedAlpha ? DXGI_ALPHA_MODE_PREMULTIPLIED : DXGI_ALPHA_MODE_IGNORE;
    desc.Flags = 0;

    ComPtr<IDXGISwapChain1> spSwapChain1;
    HRESULT hr = spFactory->CreateSwapChainForComposition(
        spQueue.Get(),
        &desc,
        nullptr,
        &spSwapChain1);
    if (FAILED(hr) && !fPremultipliedAlpha)
    {
        desc.AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED;
        hr = spFactory->CreateSwapChainForComposition(
            spQueue.Get(),
            &desc,
            nullptr,
            &spSwapChain1);
    }
    if (FAILED(hr))
    {
        return hr;
    }

    return spSwapChain1.As(&spOutSwapChain);
}

HRESULT CD3D12WucHost::WrapSwapChainBuffersArray(
    IDXGISwapChain3 *pSwapChain,
    ComPtr<ID3D12Resource> (&backBuffers)[kBufferCount],
    ComPtr<ID3D11Texture2D> (&wrappedBuffers)[kBufferCount])
{
    if (!pSwapChain)
    {
        return E_INVALIDARG;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ReleaseSwapChainBuffersArray(backBuffers, wrappedBuffers);

    for (UINT i = 0; i < kBufferCount; ++i)
    {
        HRESULT hr = pSwapChain->GetBuffer(i, IID_PPV_ARGS(&backBuffers[i]));
        if (FAILED(hr))
        {
            ReleaseSwapChainBuffersArray(backBuffers, wrappedBuffers);
            return hr;
        }

        hr = mgr.WrapD3D12ResourceForD3D11(
            backBuffers[i].Get(),
            D3D11_BIND_RENDER_TARGET,
            D3D12_RESOURCE_STATE_RENDER_TARGET,
            D3D12_RESOURCE_STATE_PRESENT,
            wrappedBuffers[i]);
        if (FAILED(hr))
        {
            ReleaseSwapChainBuffersArray(backBuffers, wrappedBuffers);
            return hr;
        }
    }

    return S_OK;
}

void CD3D12WucHost::ReleaseSwapChainBuffersArray(
    ComPtr<ID3D12Resource> (&backBuffers)[kBufferCount],
    ComPtr<ID3D11Texture2D> (&wrappedBuffers)[kBufferCount])
{
    for (UINT i = 0; i < kBufferCount; ++i)
    {
        wrappedBuffers[i].Reset();
        backBuffers[i].Reset();
    }
}

HRESULT CD3D12WucHost::CopyAndPresentToSwapChain(
    IDXGISwapChain3 *pSwapChain,
    ComPtr<ID3D11Texture2D> (&wrappedBuffers)[kBufferCount],
    UINT swapChainWidth,
    UINT swapChainHeight,
    ID3D11Texture2D *pSourceTexture,
    bool fWaitForVBlank)
{
    if (!pSwapChain || !pSourceTexture)
    {
        return E_UNEXPECTED;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<ID3D11DeviceContext> spCtx = mgr.GetD3D11Context();
    ComPtr<ID3D11On12Device> sp11On12 = mgr.GetD3D11On12Device();
    if (!spCtx || !sp11On12)
    {
        return E_UNEXPECTED;
    }

    UINT idx = pSwapChain->GetCurrentBackBufferIndex();
    if (idx >= kBufferCount || !wrappedBuffers[idx])
    {
        return E_UNEXPECTED;
    }

    ID3D11Resource *pWrappedRes = wrappedBuffers[idx].Get();

    EnterCriticalSection(&mgr.GetDeviceLock());

    sp11On12->AcquireWrappedResources(&pWrappedRes, 1);

    D3D11_TEXTURE2D_DESC srcDesc = {};
    pSourceTexture->GetDesc(&srcDesc);

    UINT copyW = std::min<UINT>(srcDesc.Width, swapChainWidth);
    UINT copyH = std::min<UINT>(srcDesc.Height, swapChainHeight);

    if (srcDesc.Width == swapChainWidth && srcDesc.Height == swapChainHeight)
    {
        spCtx->CopyResource(wrappedBuffers[idx].Get(), pSourceTexture);
    }
    else if (copyW > 0 && copyH > 0)
    {
        D3D11_BOX box = { 0, 0, 0, copyW, copyH, 1 };
        spCtx->CopySubresourceRegion(wrappedBuffers[idx].Get(), 0, 0, 0, 0, pSourceTexture, 0, &box);
    }

    sp11On12->ReleaseWrappedResources(&pWrappedRes, 1);
    spCtx->Flush();

    DXGI_PRESENT_PARAMETERS presentParams = {};
    HRESULT hr = pSwapChain->Present1(fWaitForVBlank ? 1 : 0, 0, &presentParams);

    if (m_spDCompDevice)
    {
        m_spDCompDevice->Commit();
    }

    LeaveCriticalSection(&mgr.GetDeviceLock());
    return hr;
}

HRESULT CD3D12WucHost::CreateSwapChain(UINT width, UINT height)
{
    return CreateCompositionSwapChain(width, height, m_fSupportsAlpha, m_spSwapChain);
}

HRESULT CD3D12WucHost::WrapSwapChainBuffers()
{
    return WrapSwapChainBuffersArray(m_spSwapChain.Get(), m_spBackBuffers, m_spWrappedBackBuffers);
}

void CD3D12WucHost::ReleaseSwapChainBuffers()
{
    ReleaseSwapChainBuffersArray(m_spBackBuffers, m_spWrappedBackBuffers);
}

HRESULT CD3D12WucHost::EnsureOverlaySwapChain()
{
    if (!m_fUsingWuc || !m_spWucRootVisual || !m_spWucCompositor)
    {
        return E_UNEXPECTED;
    }

    if (m_spOverlaySwapChain && m_spWucOverlaySprite)
    {
        return S_OK;
    }

    HRESULT hr = CreateCompositionSwapChain(m_width, m_height, /*fPremultipliedAlpha*/ true, m_spOverlaySwapChain);
    if (FAILED(hr))
    {
        return hr;
    }

    hr = WrapSwapChainBuffersArray(m_spOverlaySwapChain.Get(), m_spOverlayBackBuffers, m_spWrappedOverlayBackBuffers);
    if (FAILED(hr))
    {
        ReleaseOverlaySwapChain();
        return hr;
    }

    hr = BindOverlayToWuc();
    if (FAILED(hr))
    {
        ReleaseOverlaySwapChain();
        return hr;
    }

    m_fOverlayAllocated = true;
    return S_OK;
}

HRESULT CD3D12WucHost::ResizeOverlaySwapChain(UINT width, UINT height)
{
    if (!m_spOverlaySwapChain)
    {
        return S_OK;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ReleaseSwapChainBuffersArray(m_spOverlayBackBuffers, m_spWrappedOverlayBackBuffers);
    HRESULT hr = mgr.FlushAndWaitForGpu();
    if (SUCCEEDED(hr))
    {
        hr = m_spOverlaySwapChain->ResizeBuffers(
            kBufferCount,
            width,
            height,
            DXGI_FORMAT_B8G8R8A8_UNORM,
            0);
    }
    if (SUCCEEDED(hr))
    {
        hr = WrapSwapChainBuffersArray(
            m_spOverlaySwapChain.Get(),
            m_spOverlayBackBuffers,
            m_spWrappedOverlayBackBuffers);
    }
    return hr;
}

void CD3D12WucHost::ReleaseOverlaySwapChain()
{
    ReleaseSwapChainBuffersArray(m_spOverlayBackBuffers, m_spWrappedOverlayBackBuffers);

    if (m_spWucOverlaySprite || m_spWucOverlaySurface || m_spWucOverlaySurfaceBrush)
    {
        CD3D12DeviceManager::GetInstance().InvokeOnWucThread(
            [this](ABI::Windows::UI::Composition::ICompositor *) -> HRESULT
            {
                if (m_spWucRootVisual && m_spWucOverlaySprite)
                {
                    ComPtr<ABI::Windows::UI::Composition::IVisualCollection> spChildren;
                    ComPtr<ABI::Windows::UI::Composition::IVisual> spOverlayBase;
                    if (SUCCEEDED(m_spWucRootVisual->get_Children(&spChildren)) &&
                        SUCCEEDED(m_spWucOverlaySprite.As(&spOverlayBase)))
                    {
                        spChildren->Remove(spOverlayBase.Get());
                    }
                }
                m_spWucOverlaySurfaceBrush.Reset();
                m_spWucOverlaySurface.Reset();
                m_spWucOverlaySprite.Reset();
                return S_OK;
            });
    }

    m_spOverlaySwapChain.Reset();
    m_fOverlayAllocated = false;
    m_fOverlayVisible = false;
}

HRESULT CD3D12WucHost::BindToWuc()
{
    using namespace ABI::Windows::UI::Composition;
    using namespace ABI::Windows::UI::Composition::Desktop;
    using namespace ABI::Windows::Foundation::Numerics;

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    return mgr.InvokeOnWucThread([this](ICompositor *pCompositor) -> HRESULT
    {
        if (!pCompositor)
        {
            return E_UNEXPECTED;
        }

        m_spWucCompositor = pCompositor;

        ComPtr<ICompositorDesktopInterop> spDesktopInterop;
        HRESULT hr = m_spWucCompositor.As(&spDesktopInterop);
        if (FAILED(hr))
        {
            return hr;
        }

        // When WS_EX_NOREDIRECTIONBITMAP is set, there is no parent GDI redirection surface, so
        // isTopmost = FALSE renders the WUC tree visibly while letting child HwndHost HWNDs
        // composite cleanly above it. Otherwise isTopmost = TRUE places WUC in front of GDI.
        boolean isTopmost = m_fHasNoRedirectionBitmap ? FALSE : TRUE;
        hr = spDesktopInterop->CreateDesktopWindowTarget(m_hwnd, isTopmost, &m_spWucTarget);
        if (FAILED(hr))
        {
            return hr;
        }

        hr = m_spWucCompositor->CreateContainerVisual(&m_spWucRootVisual);
        if (FAILED(hr))
        {
            return hr;
        }

        ComPtr<IVisual> spRootVisualBase;
        hr = m_spWucRootVisual.As(&spRootVisualBase);
        if (FAILED(hr))
        {
            return hr;
        }

        ComPtr<ICompositionTarget> spCompTarget;
        hr = m_spWucTarget.As(&spCompTarget);
        if (FAILED(hr))
        {
            return hr;
        }

        hr = spCompTarget->put_Root(spRootVisualBase.Get());
        if (FAILED(hr))
        {
            return hr;
        }

        Vector2 relSize = { 1.0f, 1.0f };
        Vector2 zero = { 0.0f, 0.0f };
        ComPtr<IVisual2> spRootVisual2;
        if (SUCCEEDED(m_spWucRootVisual.As(&spRootVisual2)))
        {
            spRootVisual2->put_RelativeSizeAdjustment(relSize);
        }

        ComPtr<IVisualCollection> spChildren;
        hr = m_spWucRootVisual->get_Children(&spChildren);
        if (FAILED(hr))
        {
            return hr;
        }

        // For regular non-layered windows, enforce an opaque background visual at the bottom of
        // the WUC tree sized via compositor RelativeSizeAdjustment={1,1} so the window is always
        // fully opaque even with WS_EX_NOREDIRECTIONBITMAP (before first Present and during live resize).
        if (!m_fSupportsAlpha)
        {
            hr = m_spWucCompositor->CreateSpriteVisual(&m_spWucBackgroundVisual);
            if (FAILED(hr))
            {
                return hr;
            }

            hr = m_spWucCompositor->CreateColorBrushWithColor(
                ArgbToWucColor(m_opaqueBackgroundArgb | 0xFF000000u),
                &m_spWucBackgroundBrush);
            if (FAILED(hr))
            {
                return hr;
            }

            ComPtr<ICompositionBrush> spBgBrushBase;
            hr = m_spWucBackgroundBrush.As(&spBgBrushBase);
            if (FAILED(hr))
            {
                return hr;
            }

            hr = m_spWucBackgroundVisual->put_Brush(spBgBrushBase.Get());
            if (FAILED(hr))
            {
                return hr;
            }

            ComPtr<IVisual> spBgBase;
            hr = m_spWucBackgroundVisual.As(&spBgBase);
            if (FAILED(hr))
            {
                return hr;
            }

            ComPtr<IVisual2> spBg2;
            if (SUCCEEDED(m_spWucBackgroundVisual.As(&spBg2)))
            {
                spBg2->put_RelativeSizeAdjustment(relSize);
                spBgBase->put_Size(zero);
            }
            else
            {
                Vector2 sz = { static_cast<float>(m_width), static_cast<float>(m_height) };
                spBgBase->put_Size(sz);
            }

            hr = spChildren->InsertAtBottom(spBgBase.Get());
            if (FAILED(hr))
            {
                return hr;
            }
        }

        hr = m_spWucCompositor->CreateSpriteVisual(&m_spWucMainSprite);
        if (FAILED(hr))
        {
            return hr;
        }

        ComPtr<ICompositorInterop> spInterop;
        hr = m_spWucCompositor.As(&spInterop);
        if (FAILED(hr))
        {
            return hr;
        }

        hr = spInterop->CreateCompositionSurfaceForSwapChain(
            m_spSwapChain.Get(),
            &m_spWucSurface);
        if (FAILED(hr))
        {
            return hr;
        }

        hr = m_spWucCompositor->CreateSurfaceBrushWithSurface(
            m_spWucSurface.Get(),
            &m_spWucSurfaceBrush);
        if (FAILED(hr))
        {
            return hr;
        }

        // Present the main swap chain non-scaled and anchored top-left so interactive HWND
        // resizes do not stretch the previous frame; newly exposed gutters show the stretched
        // m_spWucBackgroundVisual until WPF renders and presents the resized swap chain.
        m_spWucSurfaceBrush->put_Stretch(CompositionStretch_None);
        m_spWucSurfaceBrush->put_HorizontalAlignmentRatio(0.0f);
        m_spWucSurfaceBrush->put_VerticalAlignmentRatio(0.0f);

        ComPtr<ICompositionBrush> spBrushBase;
        hr = m_spWucSurfaceBrush.As(&spBrushBase);
        if (FAILED(hr))
        {
            return hr;
        }

        hr = m_spWucMainSprite->put_Brush(spBrushBase.Get());
        if (FAILED(hr))
        {
            return hr;
        }

        ComPtr<IVisual> spMainSpriteBase;
        hr = m_spWucMainSprite.As(&spMainSpriteBase);
        if (FAILED(hr))
        {
            return hr;
        }

        // Stage 2 promoted-layer container sits directly above m_spWucMainSprite
        // and below the lazily created m_spWucOverlaySprite.
        hr = m_spWucCompositor->CreateContainerVisual(&m_spWucPromotedContainer);
        if (FAILED(hr))
        {
            return hr;
        }

        ComPtr<IVisual> spPromotedBase;
        hr = m_spWucPromotedContainer.As(&spPromotedBase);
        if (FAILED(hr))
        {
            return hr;
        }

        Vector2 initialSz = { static_cast<float>(m_width), static_cast<float>(m_height) };
        ComPtr<IVisual2> spMainSprite2;
        if (SUCCEEDED(m_spWucMainSprite.As(&spMainSprite2)))
        {
            spMainSprite2->put_RelativeSizeAdjustment(relSize);
            spMainSpriteBase->put_Size(zero);
        }
        else
        {
            spMainSpriteBase->put_Size(initialSz);
        }
        ComPtr<IVisual2> spPromoted2;
        if (SUCCEEDED(m_spWucPromotedContainer.As(&spPromoted2)))
        {
            spPromoted2->put_RelativeSizeAdjustment(relSize);
            spPromotedBase->put_Size(zero);
        }
        else
        {
            spPromotedBase->put_Size(initialSz);
        }

        hr = spChildren->InsertAtTop(spMainSpriteBase.Get());
        if (FAILED(hr))
        {
            return hr;
        }

        hr = spChildren->InsertAtTop(spPromotedBase.Get());
        if (FAILED(hr))
        {
            return hr;
        }

        return S_OK;
    });
}

HRESULT CD3D12WucHost::BindOverlayToWuc()
{
    using namespace ABI::Windows::UI::Composition;
    using namespace ABI::Windows::Foundation::Numerics;

    return CD3D12DeviceManager::GetInstance().InvokeOnWucThread([this](ICompositor *pCompositor) -> HRESULT
    {
        if (!pCompositor || !m_spWucRootVisual || !m_spOverlaySwapChain)
        {
            return E_UNEXPECTED;
        }

        ComPtr<ICompositorInterop> spInterop;
        HRESULT hr = pCompositor->QueryInterface(IID_PPV_ARGS(&spInterop));
        if (FAILED(hr))
        {
            return hr;
        }

        hr = pCompositor->CreateSpriteVisual(&m_spWucOverlaySprite);
        if (FAILED(hr))
        {
            return hr;
        }

        hr = spInterop->CreateCompositionSurfaceForSwapChain(
            m_spOverlaySwapChain.Get(),
            &m_spWucOverlaySurface);
        if (FAILED(hr))
        {
            return hr;
        }

        hr = pCompositor->CreateSurfaceBrushWithSurface(
            m_spWucOverlaySurface.Get(),
            &m_spWucOverlaySurfaceBrush);
        if (FAILED(hr))
        {
            return hr;
        }

        // Keep Stage 2 overlay swap chain non-scaled and top-left aligned so overlays remain
        // pixel-locked to the backdrop swap chain during live HWND resize.
        m_spWucOverlaySurfaceBrush->put_Stretch(CompositionStretch_None);
        m_spWucOverlaySurfaceBrush->put_HorizontalAlignmentRatio(0.0f);
        m_spWucOverlaySurfaceBrush->put_VerticalAlignmentRatio(0.0f);

        ComPtr<ICompositionBrush> spBrushBase;
        hr = m_spWucOverlaySurfaceBrush.As(&spBrushBase);
        if (FAILED(hr))
        {
            return hr;
        }

        hr = m_spWucOverlaySprite->put_Brush(spBrushBase.Get());
        if (FAILED(hr))
        {
            return hr;
        }

        ComPtr<IVisual> spOverlayBase;
        hr = m_spWucOverlaySprite.As(&spOverlayBase);
        if (FAILED(hr))
        {
            return hr;
        }

        Vector2 relSize = { 1.0f, 1.0f };
        Vector2 zero = { 0.0f, 0.0f };
        ComPtr<IVisual2> spOverlay2;
        if (SUCCEEDED(m_spWucOverlaySprite.As(&spOverlay2)))
        {
            spOverlay2->put_RelativeSizeAdjustment(relSize);
            spOverlayBase->put_Size(zero);
        }
        else
        {
            Vector2 initialSz = { static_cast<float>(m_width), static_cast<float>(m_height) };
            spOverlayBase->put_Size(initialSz);
        }
        spOverlayBase->put_IsVisible(FALSE);

        ComPtr<IVisualCollection> spChildren;
        hr = m_spWucRootVisual->get_Children(&spChildren);
        if (FAILED(hr))
        {
            return hr;
        }

        return spChildren->InsertAtTop(spOverlayBase.Get());
    });
}

HRESULT CD3D12WucHost::BindToDCompFallback()
{
    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<ID3D11Device> spD3D11 = mgr.GetD3D11Device();
    if (!spD3D11)
    {
        return E_UNEXPECTED;
    }

    ComPtr<IDXGIDevice> spDxgiDevice;
    HRESULT hr = spD3D11.As(&spDxgiDevice);
    if (FAILED(hr))
    {
        return hr;
    }

    hr = DCompositionCreateDevice(spDxgiDevice.Get(), IID_PPV_ARGS(&m_spDCompDevice));
    if (FAILED(hr))
    {
        return hr;
    }

    hr = m_spDCompDevice->CreateTargetForHwnd(m_hwnd, TRUE, &m_spDCompTarget);
    if (FAILED(hr))
    {
        return hr;
    }

    hr = m_spDCompDevice->CreateVisual(&m_spDCompVisual);
    if (FAILED(hr))
    {
        return hr;
    }

    hr = m_spDCompVisual->SetContent(m_spSwapChain.Get());
    if (FAILED(hr))
    {
        return hr;
    }

    hr = m_spDCompTarget->SetRoot(m_spDCompVisual.Get());
    if (FAILED(hr))
    {
        return hr;
    }

    return m_spDCompDevice->Commit();
}

HRESULT CD3D12WucHost::UpdateVisualSize(UINT width, UINT height)
{
    if (m_fUsingWuc && m_spWucMainSprite)
    {
        CD3D12DeviceManager::GetInstance().InvokeOnWucThread(
            [this, width, height](ABI::Windows::UI::Composition::ICompositor *) -> HRESULT
            {
                auto updateOne = [width, height](ABI::Windows::UI::Composition::ISpriteVisual *pSprite)
                {
                    if (!pSprite) return;
                    ABI::Windows::Foundation::Numerics::Vector2 sz = {
                        static_cast<float>(width),
                        static_cast<float>(height)
                    };
                    ComPtr<ABI::Windows::UI::Composition::IVisual> spVisual;
                    if (SUCCEEDED(pSprite->QueryInterface(IID_PPV_ARGS(&spVisual))))
                    {
                        ComPtr<ABI::Windows::UI::Composition::IVisual2> spVisual2;
                        if (SUCCEEDED(pSprite->QueryInterface(IID_PPV_ARGS(&spVisual2))))
                        {
                            ABI::Windows::Foundation::Numerics::Vector2 zero = { 0.0f, 0.0f };
                            spVisual->put_Size(zero);
                        }
                        else
                        {
                            spVisual->put_Size(sz);
                        }
                    }
                };
                updateOne(m_spWucBackgroundVisual.Get());
                updateOne(m_spWucMainSprite.Get());
                updateOne(m_spWucOverlaySprite.Get());
                return S_OK;
            });
    }
    return S_OK;
}

HRESULT CD3D12WucHost::SetOpaqueBackgroundColor(UINT32 rgbColor)
{
    if (m_fSupportsAlpha)
    {
        return S_OK;
    }

    UINT32 argb = rgbColor | 0xFF000000u;
    if (argb == m_opaqueBackgroundArgb)
    {
        return S_OK;
    }

    m_opaqueBackgroundArgb = argb;
    if (!m_fUsingWuc || !m_spWucBackgroundBrush)
    {
        return S_OK;
    }

    return CD3D12DeviceManager::GetInstance().InvokeOnWucThread(
        [this, argb](ABI::Windows::UI::Composition::ICompositor *) -> HRESULT
        {
            if (m_spWucBackgroundBrush)
            {
                return m_spWucBackgroundBrush->put_Color(ArgbToWucColor(argb));
            }
            return S_OK;
        });
}

HRESULT CD3D12WucHost::Resize(UINT width, UINT height)
{
    UINT safeW = std::max<UINT>(1u, width);
    UINT safeH = std::max<UINT>(1u, height);

    if (m_fUseLayeredPresenter)
    {
        if (safeW != m_width || safeH != m_height)
        {
            ReleaseLayeredResources();
            m_width = safeW;
            m_height = safeH;
        }
        return S_OK;
    }

    if (!m_spSwapChain)
    {
        return Initialize(m_hwnd, safeW, safeH, m_fSupportsAlpha);
    }

    if (safeW == m_width && safeH == m_height)
    {
        return S_OK;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    EnterCriticalSection(&mgr.GetDeviceLock());

    ReleaseSwapChainBuffers();
    if (m_spOverlaySwapChain)
    {
        ReleaseSwapChainBuffersArray(m_spOverlayBackBuffers, m_spWrappedOverlayBackBuffers);
    }

    // Flush D3D11On12 + D3D12 queue so DXGI can release all outstanding references to swap chain buffers.
    HRESULT hr = mgr.FlushAndWaitForGpu();
    if (SUCCEEDED(hr))
    {
        hr = m_spSwapChain->ResizeBuffers(
            kBufferCount,
            safeW,
            safeH,
            DXGI_FORMAT_B8G8R8A8_UNORM,
            0);
    }

    if (SUCCEEDED(hr))
    {
        hr = WrapSwapChainBuffers();
    }

    if (SUCCEEDED(hr) && m_spOverlaySwapChain)
    {
        HRESULT hrOv = m_spOverlaySwapChain->ResizeBuffers(
            kBufferCount,
            safeW,
            safeH,
            DXGI_FORMAT_B8G8R8A8_UNORM,
            0);
        if (SUCCEEDED(hrOv))
        {
            hrOv = WrapSwapChainBuffersArray(
                m_spOverlaySwapChain.Get(),
                m_spOverlayBackBuffers,
                m_spWrappedOverlayBackBuffers);
        }
        if (FAILED(hrOv))
        {
            // Non-fatal: discard overlay swap chain; it will reallocate lazily if needed.
            m_spOverlaySwapChain.Reset();
            m_fOverlayAllocated = false;
            m_fOverlayVisible = false;
        }
    }

    LeaveCriticalSection(&mgr.GetDeviceLock());

    if (SUCCEEDED(hr))
    {
        m_width = safeW;
        m_height = safeH;
        UpdateVisualSize(safeW, safeH);
        if (m_fSupportsAlpha && !m_fUseLayeredPresenter)
        {
            m_layeredRegionTracker.OnResize(safeW, safeH);
        }
        if (m_spDCompDevice)
        {
            m_spDCompDevice->Commit();
        }
    }

    return hr;
}

HRESULT CD3D12WucHost::PresentPromotedVideoSlot(
    UINT32 slotIndex,
    ID2D1DeviceContext *pD2DContext,
    ID2D1Bitmap1 *pVideoBitmap,
    UINT videoWidth,
    UINT videoHeight)
{
    if (!m_fUsingWuc || !pVideoBitmap || videoWidth == 0 || videoHeight == 0)
    {
        return E_INVALIDARG;
    }

    if (slotIndex >= m_promotedVideoSlots.size())
    {
        m_promotedVideoSlots.resize(slotIndex + 1);
    }
    if (!m_promotedVideoSlots[slotIndex])
    {
        m_promotedVideoSlots[slotIndex] = std::make_unique<PromotedVideoSlot>();
    }

    PromotedVideoSlot &slot = *m_promotedVideoSlots[slotIndex];
    HRESULT hr = S_OK;

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    if (!slot.spSwapChain)
    {
        hr = CreateCompositionSwapChain(videoWidth, videoHeight, /*fPremultipliedAlpha*/ false, slot.spSwapChain);
        if (FAILED(hr))
        {
            return hr;
        }
        hr = WrapSwapChainBuffersArray(slot.spSwapChain.Get(), slot.spBackBuffers, slot.spWrappedBackBuffers);
        if (FAILED(hr))
        {
            ReleaseVideoSlotGpuResources(slot);
            return hr;
        }
        slot.width = videoWidth;
        slot.height = videoHeight;
    }
    else if (slot.width != videoWidth || slot.height != videoHeight)
    {
        EnterCriticalSection(&mgr.GetDeviceLock());
        ReleaseSwapChainBuffersArray(slot.spBackBuffers, slot.spWrappedBackBuffers);
        hr = mgr.FlushAndWaitForGpu();
        if (SUCCEEDED(hr))
        {
            hr = slot.spSwapChain->ResizeBuffers(
                kBufferCount,
                videoWidth,
                videoHeight,
                DXGI_FORMAT_B8G8R8A8_UNORM,
                0);
        }
        if (SUCCEEDED(hr))
        {
            hr = WrapSwapChainBuffersArray(slot.spSwapChain.Get(), slot.spBackBuffers, slot.spWrappedBackBuffers);
        }
        LeaveCriticalSection(&mgr.GetDeviceLock());
        if (FAILED(hr))
        {
            return hr;
        }
        slot.width = videoWidth;
        slot.height = videoHeight;
    }

    ComPtr<IDXGISurface> spSrcSurface;
    ComPtr<ID3D11Texture2D> spSrcTex;
    if (SUCCEEDED(pVideoBitmap->GetSurface(&spSrcSurface)) &&
        SUCCEEDED(spSrcSurface.As(&spSrcTex)))
    {
        return CopyAndPresentToSwapChain(
            slot.spSwapChain.Get(),
            slot.spWrappedBackBuffers,
            slot.width,
            slot.height,
            spSrcTex.Get(),
            /*fWaitForVBlank*/ false);
    }

    // Fallback when pVideoBitmap is a D2D-managed bitmap without a directly retrievable DXGI surface:
    // copy via D2D CopyFromBitmap onto a temporary DXGI surface wrapping the video swap chain back buffer.
    if (!pD2DContext)
    {
        return E_UNEXPECTED;
    }

    UINT idx = slot.spSwapChain->GetCurrentBackBufferIndex();
    if (idx >= kBufferCount || !slot.spWrappedBackBuffers[idx])
    {
        return E_UNEXPECTED;
    }

    ComPtr<ID3D11On12Device> sp11On12 = mgr.GetD3D11On12Device();
    ComPtr<ID3D11DeviceContext> spCtx = mgr.GetD3D11Context();
    if (!sp11On12 || !spCtx)
    {
        return E_UNEXPECTED;
    }

    ID3D11Resource *pWrappedRes = slot.spWrappedBackBuffers[idx].Get();
    EnterCriticalSection(&mgr.GetDeviceLock());
    sp11On12->AcquireWrappedResources(&pWrappedRes, 1);

    ComPtr<IDXGISurface> spDstSurface;
    hr = slot.spWrappedBackBuffers[idx].As(&spDstSurface);
    if (SUCCEEDED(hr))
    {
        D2D1_BITMAP_PROPERTIES1 props = D2D1::BitmapProperties1(
            D2D1_BITMAP_OPTIONS_NONE,
            D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_IGNORE),
            96.0f,
            96.0f);
        ComPtr<ID2D1Bitmap1> spDstBmp;
        hr = pD2DContext->CreateBitmapFromDxgiSurface(spDstSurface.Get(), &props, &spDstBmp);
        if (SUCCEEDED(hr))
        {
            D2D1_POINT_2U dstPt = { 0, 0 };
            D2D1_RECT_U srcRc = { 0, 0, videoWidth, videoHeight };
            hr = spDstBmp->CopyFromBitmap(&dstPt, pVideoBitmap, &srcRc);
        }
    }

    sp11On12->ReleaseWrappedResources(&pWrappedRes, 1);
    spCtx->Flush();

    if (SUCCEEDED(hr))
    {
        DXGI_PRESENT_PARAMETERS presentParams = {};
        hr = slot.spSwapChain->Present1(0, 0, &presentParams);
    }
    LeaveCriticalSection(&mgr.GetDeviceLock());
    return hr;
}

HRESULT CD3D12WucHost::SyncPromotedVisualsOnWucThread(
    const std::vector<WucFramePromotedLayer> &promotedLayers,
    const std::vector<WucFramePromotedVideo> &promotedVideos,
    bool fShowOverlay)
{
    using namespace ABI::Windows::UI::Composition;
    using namespace ABI::Windows::Foundation::Numerics;

    if (!m_fUsingWuc || !m_spWucPromotedContainer || !m_spWucCompositor)
    {
        return S_OK;
    }

    bool fAnyWork =
        !promotedLayers.empty() ||
        !promotedVideos.empty() ||
        !m_promotedLayerVisuals.empty() ||
        m_activePromotedLayerCount > 0 ||
        m_activePromotedVideoCount > 0 ||
        (m_spWucOverlaySprite != nullptr && m_fOverlayVisible != fShowOverlay);

    if (!fAnyWork)
    {
        return S_OK;
    }

    HRESULT hr = CD3D12DeviceManager::GetInstance().InvokeOnWucThread(
        [this, &promotedLayers, &promotedVideos, fShowOverlay](ICompositor *pCompositor) -> HRESULT
        {
            if (!pCompositor || !m_spWucPromotedContainer)
            {
                return S_OK;
            }

            ComPtr<IVisualCollection> spContainerChildren;
            HRESULT hrInner = m_spWucPromotedContainer->get_Children(&spContainerChildren);
            if (FAILED(hrInner))
            {
                return hrInner;
            }

            // Rebuild child order cleanly to match exact WPF painter's order for this frame.
            spContainerChildren->RemoveAll();

            ComPtr<ICompositorInterop> spInterop;
            pCompositor->QueryInterface(IID_PPV_ARGS(&spInterop));

            std::unordered_map<UINT64, bool> usedThisFrame;
            usedThisFrame.reserve(promotedLayers.size());

            for (const WucFramePromotedLayer &layer : promotedLayers)
            {
                if (!layer.spState)
                {
                    continue;
                }

                usedThisFrame[layer.layerId] = true;

                WucPromotedLayerKind kind = WucPromotedLayerKind::None;
                UINT64 version = 0;
                UINT32 visualArgb = 0;
                FLOAT cornerRadius = 0.0f;
                bool fAnimatePulse = false;
                ComPtr<IDXGISwapChain1> spSc;
                HANDLE hSurfHandle = nullptr;
                ComPtr<IVisual> spCustomVis;

                EnterCriticalSection(&layer.spState->cs);
                kind = layer.spState->kind;
                version = layer.spState->contentVersion;
                visualArgb = layer.spState->visualArgb;
                cornerRadius = layer.spState->cornerRadius;
                fAnimatePulse = layer.spState->fAnimatePulse;
                spSc = layer.spState->spSwapChain;
                hSurfHandle = layer.spState->hSurfaceHandle;
                spCustomVis = layer.spState->spCustomVisual;
                LeaveCriticalSection(&layer.spState->cs);

                if (kind == WucPromotedLayerKind::None)
                {
                    continue;
                }

                PromotedLayerVisualEntry &entry = m_promotedLayerVisuals[layer.layerId];
                entry.layerId = layer.layerId;

                if (!entry.spWrapperVisual)
                {
                    if (FAILED(pCompositor->CreateContainerVisual(&entry.spWrapperVisual)))
                    {
                        continue;
                    }
                }

                if (entry.boundContentVersion != version || entry.boundKind != kind)
                {
                    // Rebind content visual inside wrapper.
                    ComPtr<IVisualCollection> spWrapChildren;
                    if (SUCCEEDED(entry.spWrapperVisual->get_Children(&spWrapChildren)))
                    {
                        spWrapChildren->RemoveAll();
                    }
                    entry.spSpriteVisual.Reset();
                    entry.spSurface.Reset();
                    entry.spSurfaceBrush.Reset();
                    entry.spColorBrush.Reset();
                    entry.spAttachedCustomVisual.Reset();
                    entry.fAnimationStarted = false;

                    if (kind == WucPromotedLayerKind::SwapChain && spSc && spInterop)
                    {
                        if (SUCCEEDED(pCompositor->CreateSpriteVisual(&entry.spSpriteVisual)) &&
                            SUCCEEDED(spInterop->CreateCompositionSurfaceForSwapChain(spSc.Get(), &entry.spSurface)) &&
                            SUCCEEDED(pCompositor->CreateSurfaceBrushWithSurface(entry.spSurface.Get(), &entry.spSurfaceBrush)))
                        {
                            entry.spSurfaceBrush->put_Stretch(CompositionStretch_Fill);
                            ComPtr<ICompositionBrush> spBrushBase;
                            if (SUCCEEDED(entry.spSurfaceBrush.As(&spBrushBase)))
                            {
                                entry.spSpriteVisual->put_Brush(spBrushBase.Get());
                            }
                            ComPtr<IVisual> spSpriteBase;
                            if (spWrapChildren && SUCCEEDED(entry.spSpriteVisual.As(&spSpriteBase)))
                            {
                                spWrapChildren->InsertAtTop(spSpriteBase.Get());
                            }
                        }
                    }
                    else if (kind == WucPromotedLayerKind::SurfaceHandle && hSurfHandle && spInterop)
                    {
                        if (SUCCEEDED(pCompositor->CreateSpriteVisual(&entry.spSpriteVisual)) &&
                            SUCCEEDED(spInterop->CreateCompositionSurfaceForHandle(hSurfHandle, &entry.spSurface)) &&
                            SUCCEEDED(pCompositor->CreateSurfaceBrushWithSurface(entry.spSurface.Get(), &entry.spSurfaceBrush)))
                        {
                            entry.spSurfaceBrush->put_Stretch(CompositionStretch_Fill);
                            ComPtr<ICompositionBrush> spBrushBase;
                            if (SUCCEEDED(entry.spSurfaceBrush.As(&spBrushBase)))
                            {
                                entry.spSpriteVisual->put_Brush(spBrushBase.Get());
                            }
                            ComPtr<IVisual> spSpriteBase;
                            if (spWrapChildren && SUCCEEDED(entry.spSpriteVisual.As(&spSpriteBase)))
                            {
                                spWrapChildren->InsertAtTop(spSpriteBase.Get());
                            }
                        }
                    }
                    else if (kind == WucPromotedLayerKind::CustomVisual && spCustomVis)
                    {
                        entry.spAttachedCustomVisual = spCustomVis;
                        if (spWrapChildren)
                        {
                            spWrapChildren->InsertAtTop(spCustomVis.Get());
                        }
                    }
                    else if (kind == WucPromotedLayerKind::SolidColorVisual)
                    {
                        if (SUCCEEDED(pCompositor->CreateSpriteVisual(&entry.spSpriteVisual)) &&
                            SUCCEEDED(pCompositor->CreateColorBrushWithColor(ArgbToWucColor(visualArgb), &entry.spColorBrush)))
                        {
                            ComPtr<ICompositionBrush> spBrushBase;
                            if (SUCCEEDED(entry.spColorBrush.As(&spBrushBase)))
                            {
                                entry.spSpriteVisual->put_Brush(spBrushBase.Get());
                            }
                            ComPtr<IVisual> spSpriteBase;
                            if (spWrapChildren && SUCCEEDED(entry.spSpriteVisual.As(&spSpriteBase)))
                            {
                                spWrapChildren->InsertAtTop(spSpriteBase.Get());
                            }
                        }
                    }

                    entry.boundKind = kind;
                    entry.boundContentVersion = version;
                }

                ApplyTransformAndClipToWrapper(
                    pCompositor,
                    entry.spWrapperVisual.Get(),
                    entry.spSpriteVisual.Get(),
                    entry.spInsetClip,
                    layer.worldToDevice,
                    layer.sourceWidth,
                    layer.sourceHeight,
                    layer.opacity,
                    layer.fHasClip,
                    layer.clipRect);

                // Apply rounded-corner geometric clip and/or compositor-thread pulse animation for SolidColorVisual.
                if (kind == WucPromotedLayerKind::SolidColorVisual && entry.spSpriteVisual)
                {
                    ComPtr<IVisual> spSpriteVis;
                    if (SUCCEEDED(entry.spSpriteVisual.As(&spSpriteVis)))
                    {
                        if (cornerRadius > 0.5f)
                        {
                            ComPtr<ICompositor5> spComp5;
                            ComPtr<ICompositor6> spComp6;
                            if (SUCCEEDED(pCompositor->QueryInterface(IID_PPV_ARGS(&spComp5))) &&
                                SUCCEEDED(pCompositor->QueryInterface(IID_PPV_ARGS(&spComp6))))
                            {
                                ComPtr<ICompositionRoundedRectangleGeometry> spRoundedGeom;
                                if (SUCCEEDED(spComp5->CreateRoundedRectangleGeometry(&spRoundedGeom)))
                                {
                                    Vector2 sz = {};
                                    spSpriteVis->get_Size(&sz);
                                    spRoundedGeom->put_Size(sz);
                                    spRoundedGeom->put_CornerRadius({ cornerRadius, cornerRadius });
                                    ComPtr<ICompositionGeometry> spGeomBase;
                                    ComPtr<ICompositionGeometricClip> spGeomClip;
                                    ComPtr<ICompositionClip> spClipBase;
                                    if (SUCCEEDED(spRoundedGeom.As(&spGeomBase)) &&
                                        SUCCEEDED(spComp6->CreateGeometricClipWithGeometry(spGeomBase.Get(), &spGeomClip)) &&
                                        SUCCEEDED(spGeomClip.As(&spClipBase)))
                                    {
                                        spSpriteVis->put_Clip(spClipBase.Get());
                                    }
                                }
                            }
                        }
                        else
                        {
                            spSpriteVis->put_Clip(nullptr);
                        }

                        if (fAnimatePulse && !entry.fAnimationStarted)
                        {
                            ComPtr<IScalarKeyFrameAnimation> spAnim;
                            if (SUCCEEDED(pCompositor->CreateScalarKeyFrameAnimation(&spAnim)))
                            {
                                spAnim->InsertKeyFrame(0.0f, 1.0f);
                                spAnim->InsertKeyFrame(0.5f, 0.72f);
                                spAnim->InsertKeyFrame(1.0f, 1.0f);
                                ComPtr<IKeyFrameAnimation> spKf;
                                if (SUCCEEDED(spAnim.As(&spKf)))
                                {
                                    ABI::Windows::Foundation::TimeSpan dur = { 18000000LL }; // 1.8s
                                    spKf->put_Duration(dur);
                                    spKf->put_IterationBehavior(AnimationIterationBehavior_Forever);
                                }
                                ComPtr<ICompositionObject> spCompObj;
                                ComPtr<ICompositionAnimation> spAnimBase;
                                HSTRING_HEADER hHdr = {};
                                HSTRING hProp = nullptr;
                                if (SUCCEEDED(entry.spSpriteVisual.As(&spCompObj)) &&
                                    SUCCEEDED(spAnim.As(&spAnimBase)) &&
                                    SUCCEEDED(CreateHStringRef(L"Opacity", &hHdr, &hProp)))
                                {
                                    if (SUCCEEDED(spCompObj->StartAnimation(hProp, spAnimBase.Get())))
                                    {
                                        entry.fAnimationStarted = true;
                                    }
                                }
                            }
                        }
                    }
                }

                // For CustomVisual, mirror wrapper size onto the child only when it has neither explicit
                // Size nor RelativeSizeAdjustment (otherwise WUC computes parentSize * rel + Size = 2x).
                if (kind == WucPromotedLayerKind::CustomVisual && entry.spAttachedCustomVisual)
                {
                    Vector2 wrapSz = {};
                    ComPtr<IVisual> spWrapBase;
                    if (SUCCEEDED(entry.spWrapperVisual.As(&spWrapBase)) &&
                        SUCCEEDED(spWrapBase->get_Size(&wrapSz)))
                    {
                        Vector2 curSz = {};
                        Vector2 relSz = {};
                        ComPtr<IVisual2> spCustomVis2;
                        if (SUCCEEDED(entry.spAttachedCustomVisual.As(&spCustomVis2)))
                        {
                            spCustomVis2->get_RelativeSizeAdjustment(&relSz);
                        }
                        if (SUCCEEDED(entry.spAttachedCustomVisual->get_Size(&curSz)) &&
                            curSz.X <= 0.0f && curSz.Y <= 0.0f &&
                            relSz.X <= 0.0f && relSz.Y <= 0.0f)
                        {
                            entry.spAttachedCustomVisual->put_Size(wrapSz);
                        }
                    }
                }

                ComPtr<IVisual> spWrapVis;
                if (SUCCEEDED(entry.spWrapperVisual.As(&spWrapVis)))
                {
                    spContainerChildren->InsertAtTop(spWrapVis.Get());
                }
            }

            // Prune promoted layer visuals that were not rendered this frame so removed controls clean up promptly.
            for (auto it = m_promotedLayerVisuals.begin(); it != m_promotedLayerVisuals.end(); )
            {
                if (usedThisFrame.find(it->first) == usedThisFrame.end())
                {
                    it = m_promotedLayerVisuals.erase(it);
                }
                else
                {
                    ++it;
                }
            }

            // Attach and position automatically promoted DrawVideo composition surfaces
            // (zero-copy MF Direct Composition surface handles OR legacy DXGI swapchains).
            for (const WucFramePromotedVideo &vid : promotedVideos)
            {
                if (vid.fExternalDcompSurface && vid.slotIndex >= m_promotedVideoSlots.size())
                {
                    while (m_promotedVideoSlots.size() <= vid.slotIndex)
                    {
                        m_promotedVideoSlots.push_back(std::make_unique<PromotedVideoSlot>());
                    }
                }

                if (vid.slotIndex >= m_promotedVideoSlots.size() || !m_promotedVideoSlots[vid.slotIndex])
                {
                    continue;
                }
                PromotedVideoSlot &slot = *m_promotedVideoSlots[vid.slotIndex];

                if (vid.fExternalDcompSurface)
                {
                    bool fNeedsRebind =
                        !slot.fBoundExternal ||
                        slot.boundExternalPlayerId != vid.externalPlayerId ||
                        slot.boundExternalSurfaceVersion != vid.externalSurfaceVersion ||
                        !slot.spSurface ||
                        !slot.spWrapperVisual ||
                        !slot.spSpriteVisual ||
                        !slot.spSurfaceBrush;

                    if (fNeedsRebind && spInterop && vid.spExternalHandleProvider)
                    {
                        ComPtr<ID3D12MediaEngineSurfaceRenderer> spMeRenderer;
                        HANDLE hSurf = nullptr;
                        ComPtr<ICompositionSurface> spNewSurface;
                        if (SUCCEEDED(vid.spExternalHandleProvider.As(&spMeRenderer)) &&
                            SUCCEEDED(spMeRenderer->DuplicateDirectCompositionSurfaceHandle(&hSurf)) &&
                            hSurf != nullptr)
                        {
                            HRESULT hrBind = spInterop->CreateCompositionSurfaceForHandle(hSurf, &spNewSurface);
                            CloseHandle(hSurf);

                            if (SUCCEEDED(hrBind) && spNewSurface)
                            {
                                // Release any legacy DXGI swapchain previously held by this slot.
                                if (slot.spSwapChain)
                                {
                                    ReleaseVideoSlotGpuResources(slot);
                                }

                                if (!slot.spWrapperVisual)
                                {
                                    pCompositor->CreateContainerVisual(&slot.spWrapperVisual);
                                }
                                if (!slot.spSpriteVisual && slot.spWrapperVisual)
                                {
                                    if (SUCCEEDED(pCompositor->CreateSpriteVisual(&slot.spSpriteVisual)))
                                    {
                                        ComPtr<IVisualCollection> spWrapChildren;
                                        ComPtr<IVisual> spSpriteBase;
                                        if (SUCCEEDED(slot.spWrapperVisual->get_Children(&spWrapChildren)) &&
                                            SUCCEEDED(slot.spSpriteVisual.As(&spSpriteBase)))
                                        {
                                            spWrapChildren->InsertAtTop(spSpriteBase.Get());
                                        }
                                    }
                                }
                                if (!slot.spSurfaceBrush && slot.spSpriteVisual)
                                {
                                    if (SUCCEEDED(pCompositor->CreateSurfaceBrushWithSurface(spNewSurface.Get(), &slot.spSurfaceBrush)))
                                    {
                                        slot.spSurfaceBrush->put_Stretch(CompositionStretch_Fill);
                                        ComPtr<ICompositionBrush> spBrushBase;
                                        if (SUCCEEDED(slot.spSurfaceBrush.As(&spBrushBase)))
                                        {
                                            slot.spSpriteVisual->put_Brush(spBrushBase.Get());
                                        }
                                    }
                                }
                                else if (slot.spSurfaceBrush)
                                {
                                    slot.spSurfaceBrush->put_Surface(spNewSurface.Get());
                                    slot.spSurfaceBrush->put_Stretch(CompositionStretch_Fill);
                                }

                                slot.spSurface = spNewSurface;
                                slot.fBoundExternal = true;
                                slot.boundExternalPlayerId = vid.externalPlayerId;
                                slot.boundExternalSurfaceVersion = vid.externalSurfaceVersion;
                            }
                        }
                    }

                    if (!slot.fBoundExternal || !slot.spSurface)
                    {
                        continue;
                    }
                }
                else
                {
                    if (!slot.spSwapChain)
                    {
                        continue;
                    }

                    bool fNeedsBind =
                        slot.fBoundExternal ||
                        !slot.spWrapperVisual ||
                        !slot.spSpriteVisual ||
                        !slot.spSurface ||
                        !slot.spSurfaceBrush;

                    if (fNeedsBind && spInterop)
                    {
                        ComPtr<ICompositionSurface> spNewSurface;
                        if (SUCCEEDED(spInterop->CreateCompositionSurfaceForSwapChain(slot.spSwapChain.Get(), &spNewSurface)) &&
                            spNewSurface)
                        {
                            if (!slot.spWrapperVisual)
                            {
                                pCompositor->CreateContainerVisual(&slot.spWrapperVisual);
                            }
                            if (!slot.spSpriteVisual && slot.spWrapperVisual)
                            {
                                if (SUCCEEDED(pCompositor->CreateSpriteVisual(&slot.spSpriteVisual)))
                                {
                                    ComPtr<IVisualCollection> spWrapChildren;
                                    ComPtr<IVisual> spSpriteBase;
                                    if (SUCCEEDED(slot.spWrapperVisual->get_Children(&spWrapChildren)) &&
                                        SUCCEEDED(slot.spSpriteVisual.As(&spSpriteBase)))
                                    {
                                        spWrapChildren->InsertAtTop(spSpriteBase.Get());
                                    }
                                }
                            }
                            if (!slot.spSurfaceBrush && slot.spSpriteVisual)
                            {
                                if (SUCCEEDED(pCompositor->CreateSurfaceBrushWithSurface(spNewSurface.Get(), &slot.spSurfaceBrush)))
                                {
                                    slot.spSurfaceBrush->put_Stretch(CompositionStretch_Fill);
                                    ComPtr<ICompositionBrush> spBrushBase;
                                    if (SUCCEEDED(slot.spSurfaceBrush.As(&spBrushBase)))
                                    {
                                        slot.spSpriteVisual->put_Brush(spBrushBase.Get());
                                    }
                                }
                            }
                            else if (slot.spSurfaceBrush)
                            {
                                slot.spSurfaceBrush->put_Surface(spNewSurface.Get());
                                slot.spSurfaceBrush->put_Stretch(CompositionStretch_Fill);
                            }

                            slot.spSurface = spNewSurface;
                            slot.fBoundExternal = false;
                            slot.boundExternalPlayerId = 0;
                            slot.boundExternalSurfaceVersion = 0;
                        }
                    }
                }

                if (slot.spWrapperVisual && slot.spSpriteVisual)
                {
                    ApplyTransformAndClipToWrapper(
                        pCompositor,
                        slot.spWrapperVisual.Get(),
                        slot.spSpriteVisual.Get(),
                        slot.spInsetClip,
                        vid.worldToDevice,
                        vid.sourceWidth,
                        vid.sourceHeight,
                        vid.opacity,
                        vid.fHasClip,
                        vid.clipRect);

                    ComPtr<IVisual> spWrapVis;
                    if (SUCCEEDED(slot.spWrapperVisual.As(&spWrapVis)))
                    {
                        spContainerChildren->InsertAtTop(spWrapVis.Get());
                    }
                }
            }

            // Release DWM references to external Media Foundation Direct Composition surfaces
            // for any video slots that were closed/removed since the previous frame.
            for (size_t i = promotedVideos.size(); i < m_promotedVideoSlots.size(); ++i)
            {
                if (m_promotedVideoSlots[i] && m_promotedVideoSlots[i]->fBoundExternal)
                {
                    PromotedVideoSlot &unusedSlot = *m_promotedVideoSlots[i];
                    if (unusedSlot.spSurfaceBrush)
                    {
                        unusedSlot.spSurfaceBrush->put_Surface(nullptr);
                    }
                    unusedSlot.spSurface.Reset();
                    unusedSlot.fBoundExternal = false;
                    unusedSlot.boundExternalPlayerId = 0;
                    unusedSlot.boundExternalSurfaceVersion = 0;
                }
            }

            // Show or hide the sandwich overlay SpriteVisual.
            if (m_spWucOverlaySprite)
            {
                ComPtr<IVisual> spOverlayVis;
                if (SUCCEEDED(m_spWucOverlaySprite.As(&spOverlayVis)))
                {
                    spOverlayVis->put_IsVisible(fShowOverlay ? TRUE : FALSE);
                }
            }

            return S_OK;
        });

    m_activePromotedLayerCount = static_cast<UINT32>(promotedLayers.size());
    m_activePromotedVideoCount = static_cast<UINT32>(promotedVideos.size());
    m_fOverlayVisible = (m_spWucOverlaySprite != nullptr) && fShowOverlay;
    return hr;
}

void CD3D12WucHost::ReleaseVideoSlotGpuResources(PromotedVideoSlot &slot)
{
    ReleaseSwapChainBuffersArray(slot.spBackBuffers, slot.spWrappedBackBuffers);
    slot.spSwapChain.Reset();
    slot.width = 0;
    slot.height = 0;
}

void CD3D12WucHost::ReleasePromotedVisualsOnWucThread()
{
    if (m_spWucPromotedContainer)
    {
        ComPtr<ABI::Windows::UI::Composition::IVisualCollection> spChildren;
        if (SUCCEEDED(m_spWucPromotedContainer->get_Children(&spChildren)))
        {
            spChildren->RemoveAll();
        }
    }

    m_promotedLayerVisuals.clear();
    for (auto &spSlot : m_promotedVideoSlots)
    {
        if (spSlot)
        {
            spSlot->fBoundExternal = false;
            spSlot->boundExternalPlayerId = 0;
            spSlot->boundExternalSurfaceVersion = 0;
            spSlot->spInsetClip.Reset();
            spSlot->spSurfaceBrush.Reset();
            spSlot->spSurface.Reset();
            spSlot->spSpriteVisual.Reset();
            spSlot->spWrapperVisual.Reset();
        }
    }
}

void CD3D12WucHost::ReleaseLayeredResources()
{
    m_spLayeredStagingTex.Reset();
    if (m_hdcLayered)
    {
        if (m_hbmLayeredOld)
        {
            SelectObject(m_hdcLayered, m_hbmLayeredOld);
            m_hbmLayeredOld = nullptr;
        }
        DeleteDC(m_hdcLayered);
        m_hdcLayered = nullptr;
    }
    if (m_hbmLayered)
    {
        DeleteObject(m_hbmLayered);
        m_hbmLayered = nullptr;
    }
    m_pLayeredBits = nullptr;
    m_layeredWidth = 0;
    m_layeredHeight = 0;
}

HRESULT CD3D12WucHost::PresentLayeredWindow(ID3D11Texture2D *pSourceTexture)
{
    if (!m_hwnd || !IsWindow(m_hwnd) || !pSourceTexture)
    {
        return E_UNEXPECTED;
    }

    D3D11_TEXTURE2D_DESC srcDesc = {};
    pSourceTexture->GetDesc(&srcDesc);
    UINT w = srcDesc.Width;
    UINT h = srcDesc.Height;
    if (w == 0 || h == 0)
    {
        return S_OK;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<ID3D11Device> spD3D11 = mgr.GetD3D11Device();
    ComPtr<ID3D11DeviceContext> spCtx = mgr.GetD3D11Context();
    if (!spD3D11 || !spCtx)
    {
        return E_UNEXPECTED;
    }

    HRESULT hr = S_OK;
    if (w != m_layeredWidth || h != m_layeredHeight || !m_hdcLayered || !m_pLayeredBits || !m_spLayeredStagingTex)
    {
        ReleaseLayeredResources();

        BITMAPINFO bmi = {};
        bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        bmi.bmiHeader.biWidth = static_cast<LONG>(w);
        bmi.bmiHeader.biHeight = -static_cast<LONG>(h); // top-down DIB
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = BI_RGB;

        m_hdcLayered = CreateCompatibleDC(nullptr);
        if (!m_hdcLayered)
        {
            return HRESULT_FROM_WIN32(GetLastError());
        }

        void *pBits = nullptr;
        m_hbmLayered = CreateDIBSection(m_hdcLayered, &bmi, DIB_RGB_COLORS, &pBits, nullptr, 0);
        if (!m_hbmLayered || !pBits)
        {
            ReleaseLayeredResources();
            return E_OUTOFMEMORY;
        }

        m_hbmLayeredOld = SelectObject(m_hdcLayered, m_hbmLayered);
        m_pLayeredBits = static_cast<BYTE *>(pBits);

        D3D11_TEXTURE2D_DESC stgDesc = {};
        stgDesc.Width = w;
        stgDesc.Height = h;
        stgDesc.MipLevels = 1;
        stgDesc.ArraySize = 1;
        stgDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        stgDesc.SampleDesc.Count = 1;
        stgDesc.Usage = D3D11_USAGE_STAGING;
        stgDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;

        EnterCriticalSection(&mgr.GetDeviceLock());
        hr = spD3D11->CreateTexture2D(&stgDesc, nullptr, &m_spLayeredStagingTex);
        LeaveCriticalSection(&mgr.GetDeviceLock());
        if (FAILED(hr))
        {
            ReleaseLayeredResources();
            return hr;
        }

        m_layeredWidth = w;
        m_layeredHeight = h;
    }

    EnterCriticalSection(&mgr.GetDeviceLock());
    spCtx->CopyResource(m_spLayeredStagingTex.Get(), pSourceTexture);
    D3D11_MAPPED_SUBRESOURCE mapped = {};
    hr = spCtx->Map(m_spLayeredStagingTex.Get(), 0, D3D11_MAP_READ, 0, &mapped);
    if (SUCCEEDED(hr))
    {
        UINT rowBytes = w * 4;
        const BYTE *pSrc = static_cast<const BYTE *>(mapped.pData);
        for (UINT y = 0; y < h; ++y)
        {
            memcpy(m_pLayeredBits + static_cast<size_t>(y) * rowBytes,
                   pSrc + static_cast<size_t>(y) * mapped.RowPitch,
                   rowBytes);
        }
        spCtx->Unmap(m_spLayeredStagingTex.Get(), 0);
    }
    LeaveCriticalSection(&mgr.GetDeviceLock());

    if (SUCCEEDED(hr))
    {
        SIZE wndSize = { static_cast<LONG>(w), static_cast<LONG>(h) };
        POINT ptSrc = { 0, 0 };
        BLENDFUNCTION blend = {};
        blend.BlendOp = AC_SRC_OVER;
        blend.BlendFlags = 0;
        blend.SourceConstantAlpha = 255;
        blend.AlphaFormat = AC_SRC_ALPHA;

        UpdateLayeredWindow(
            m_hwnd,
            nullptr,
            nullptr,
            &wndSize,
            m_hdcLayered,
            &ptSrc,
            0,
            &blend,
            ULW_ALPHA);
    }

    return hr;
}

HRESULT CD3D12WucHost::PresentFromTexture(ID3D11Texture2D *pSourceTexture, bool fWaitForVBlank)
{
    static const std::vector<WucFramePromotedLayer> s_emptyLayers;
    static const std::vector<WucFramePromotedVideo> s_emptyVideos;
    static const std::vector<RECT> s_emptyDirtyRects;
    return PresentStage2Frame(
        pSourceTexture,
        nullptr,
        false,
        s_emptyLayers,
        s_emptyVideos,
        s_emptyDirtyRects,
        true,
        fWaitForVBlank);
}

HRESULT CD3D12WucHost::PresentStage2Frame(
    ID3D11Texture2D *pBackdropTexture,
    ID3D11Texture2D *pOverlayTexture,
    bool fHasOverlayContent,
    const std::vector<WucFramePromotedLayer> &promotedLayers,
    const std::vector<WucFramePromotedVideo> &promotedVideos,
    const std::vector<RECT> &dirtyRects,
    bool fContentDirty,
    bool fWaitForVBlank)
{
    if (!pBackdropTexture)
    {
        return E_UNEXPECTED;
    }

    if (m_fUseLayeredPresenter)
    {
        return PresentLayeredWindow(pBackdropTexture);
    }

    if (!m_spSwapChain)
    {
        return E_UNEXPECTED;
    }

    // 1. Lazily allocate overlay swap chain only when WPF drew overlay content above a promoted layer.
    bool fOverlayReady = false;
    if (fHasOverlayContent && pOverlayTexture && m_fUsingWuc)
    {
        if (SUCCEEDED(EnsureOverlaySwapChain()))
        {
            fOverlayReady = true;
        }
    }

    // 2. Sync WUC Stage 2 visual tree order, transforms, clips, and overlay visibility.
    SyncPromotedVisualsOnWucThread(promotedLayers, promotedVideos, fOverlayReady);

    // 2.5. Pre-present zero-clipping guard for GPU-flipped AllowsTransparency windows:
    // If new dirty pixels extend outside the currently installed HRGN (both inside AND outside
    // the <= 10 fps throttle window), compute/expand and apply the HRGN synchronously on the UI
    // thread BEFORE Present1() flips so DWM never visually clips newly drawn pixels.
    std::vector<RECT> hitTestRects;
    const bool fTrackLayeredRegion = (m_fSupportsAlpha && !m_fUseLayeredPresenter);
    bool fRegionHandledBeforePresent = false;
    if (fTrackLayeredRegion)
    {
        hitTestRects.reserve(promotedLayers.size() + promotedVideos.size());
        for (const auto &layer : promotedLayers)
        {
            if (layer.fHitTestVisible)
            {
                hitTestRects.push_back(layer.deviceBounds);
            }
        }
        for (const auto &vid : promotedVideos)
        {
            hitTestRects.push_back(vid.deviceBounds);
        }

        if (fContentDirty)
        {
            fRegionHandledBeforePresent = m_layeredRegionTracker.EnsureCoverageBeforePresent(
                pBackdropTexture,
                fOverlayReady ? pOverlayTexture : nullptr,
                dirtyRects,
                hitTestRects);
        }
    }

    // 3. Present backdrop swap chain.
    HRESULT hr = CopyAndPresentToSwapChain(
        m_spSwapChain.Get(),
        m_spWrappedBackBuffers,
        m_width,
        m_height,
        pBackdropTexture,
        fWaitForVBlank);
    if (FAILED(hr))
    {
        return hr;
    }

    // 4. Present sandwich overlay swap chain when active this frame.
    if (fOverlayReady && m_spOverlaySwapChain)
    {
        HRESULT hrOv = CopyAndPresentToSwapChain(
            m_spOverlaySwapChain.Get(),
            m_spWrappedOverlayBackBuffers,
            m_width,
            m_height,
            pOverlayTexture,
            /*fWaitForVBlank*/ false);
        if (FAILED(hrOv))
        {
            hr = hrOv;
        }
    }

    // 5. Update throttled (<= 10 fps) SetWindowRgn click-through hit-test region for GPU-flipped AllowsTransparency.
    if (fTrackLayeredRegion && !fRegionHandledBeforePresent)
    {
        m_layeredRegionTracker.NotifyFramePresented(
            pBackdropTexture,
            fOverlayReady ? pOverlayTexture : nullptr,
            dirtyRects,
            hitTestRects,
            fContentDirty);
    }

    return hr;
}

void CD3D12WucHost::GetLayeredRegionStats(__out MilWucLayeredRegionStats *pStats) const
{
    m_layeredRegionTracker.GetStats(pStats);
}

void CD3D12WucHost::GetWindowDiagnostics(__out MilWucWindowDiagnostics *pDiag, UINT32 sandwichSplitCount) const
{
    if (!pDiag || pDiag->StructSize < sizeof(MilWucWindowDiagnostics))
    {
        return;
    }

    pDiag->IsUsingWuc = m_fUsingWuc ? 1u : 0u;
    pDiag->IsGpuLayeredActive = IsGpuLayeredActive() ? 1u : 0u;
    pDiag->IsLegacyLayeredFallback = m_fUseLayeredPresenter ? 1u : 0u;
    pDiag->PromotedLayerCount = m_activePromotedLayerCount;
    pDiag->PromotedVideoCount = m_activePromotedVideoCount;
    pDiag->IsOverlayAllocated = m_fOverlayAllocated ? 1u : 0u;
    pDiag->IsOverlayVisible = m_fOverlayVisible ? 1u : 0u;
    pDiag->SandwichSplitCount = sandwichSplitCount;
    pDiag->HasNoRedirectionBitmap = m_fHasNoRedirectionBitmap ? 1u : 0u;
    pDiag->HasOpaqueBackgroundVisual = (m_spWucBackgroundVisual != nullptr) ? 1u : 0u;
}

void CD3D12WucHost::Shutdown()
{
    // Stop trailing SetWindowRgn timer before touching GPU resources or closing WUC target.
    m_layeredRegionTracker.Shutdown();
    ReleaseLayeredResources();

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    if (mgr.IsInitialized())
    {
        EnterCriticalSection(&mgr.GetDeviceLock());
        ReleaseSwapChainBuffers();
        ReleaseSwapChainBuffersArray(m_spOverlayBackBuffers, m_spWrappedOverlayBackBuffers);
        for (auto &spSlot : m_promotedVideoSlots)
        {
            if (spSlot)
            {
                ReleaseVideoSlotGpuResources(*spSlot);
            }
        }
        mgr.FlushAndWaitForGpu();
        LeaveCriticalSection(&mgr.GetDeviceLock());
    }
    else
    {
        ReleaseSwapChainBuffers();
        ReleaseSwapChainBuffersArray(m_spOverlayBackBuffers, m_spWrappedOverlayBackBuffers);
        for (auto &spSlot : m_promotedVideoSlots)
        {
            if (spSlot)
            {
                ReleaseVideoSlotGpuResources(*spSlot);
            }
        }
    }

    if (m_fUsingWuc || m_spWucTarget || m_spWucRootVisual || m_spWucBackgroundVisual || m_spWucMainSprite ||
        m_spWucPromotedContainer || m_spWucOverlaySprite || !m_promotedLayerVisuals.empty())
    {
        mgr.InvokeOnWucThread([this](ABI::Windows::UI::Composition::ICompositor *) -> HRESULT
        {
            ReleasePromotedVisualsOnWucThread();

            if (m_spWucTarget)
            {
                ComPtr<ABI::Windows::Foundation::IClosable> spClosable;
                if (SUCCEEDED(m_spWucTarget.As(&spClosable)))
                {
                    spClosable->Close();
                }
            }
            m_spWucOverlaySurfaceBrush.Reset();
            m_spWucOverlaySurface.Reset();
            m_spWucOverlaySprite.Reset();
            m_spWucPromotedContainer.Reset();
            m_spWucSurfaceBrush.Reset();
            m_spWucSurface.Reset();
            m_spWucMainSprite.Reset();
            m_spWucBackgroundBrush.Reset();
            m_spWucBackgroundVisual.Reset();
            m_spWucRootVisual.Reset();
            m_spWucTarget.Reset();
            m_spWucCompositor.Reset();
            return S_OK;
        });
    }

    m_promotedVideoSlots.clear();
    m_spDCompVisual.Reset();
    m_spDCompTarget.Reset();
    m_spDCompDevice.Reset();

    m_spOverlaySwapChain.Reset();
    m_spSwapChain.Reset();
    m_hwnd = nullptr;
    m_width = 0;
    m_height = 0;
    m_fUsingWuc = false;
    m_fUseLayeredPresenter = false;
    m_fHasNoRedirectionBitmap = false;
    m_fOverlayAllocated = false;
    m_fOverlayVisible = false;
    m_opaqueBackgroundArgb = 0xFF000000u;
    m_activePromotedLayerCount = 0;
    m_activePromotedVideoCount = 0;
}
