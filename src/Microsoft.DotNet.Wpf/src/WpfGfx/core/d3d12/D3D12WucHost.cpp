// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12DeviceManager.h"
#include "D3D12WucHost.h"

using Microsoft::WRL::ComPtr;

CD3D12WucHost::CD3D12WucHost()
    : m_hwnd(nullptr)
    , m_width(0)
    , m_height(0)
    , m_fSupportsAlpha(false)
    , m_fUsingWuc(false)
    , m_fUseLayeredPresenter(false)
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
    if ((exStyle & WS_EX_LAYERED) != 0 && (exStyle & WS_EX_NOREDIRECTIONBITMAP) == 0)
    {
        // Legacy WS_EX_LAYERED HWND (WPF AllowsTransparency="True"): present with UpdateLayeredWindow
        // so DWM composites per-pixel premultiplied alpha cleanly and hit-testing/PrintWindow work.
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

    // Try Windows.UI.Composition Stage 1 on the dedicated CoreMessaging pump thread first,
    // then fall back to DirectComposition if WinRT WUC activation is unavailable.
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
            // Even without WUC/DComp (e.g., headless service session), keep swap chain
            // alive so offscreen GPU rendering succeeds without failing window creation.
            hr = S_OK;
        }
    }

    return hr;
}

HRESULT CD3D12WucHost::CreateSwapChain(UINT width, UINT height)
{
    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<IDXGIFactory4> spFactory = mgr.GetDxgiFactory();
    ComPtr<ID3D12CommandQueue> spQueue = mgr.GetCommandQueue();
    if (!spFactory || !spQueue)
    {
        return E_UNEXPECTED;
    }

    DXGI_SWAP_CHAIN_DESC1 desc = {};
    desc.Width = width;
    desc.Height = height;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.Stereo = FALSE;
    desc.SampleDesc.Count = 1;
    desc.SampleDesc.Quality = 0;
    desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    desc.BufferCount = kBufferCount;
    desc.Scaling = DXGI_SCALING_STRETCH;
    desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
    desc.AlphaMode = m_fSupportsAlpha ? DXGI_ALPHA_MODE_PREMULTIPLIED : DXGI_ALPHA_MODE_IGNORE;
    desc.Flags = 0;

    ComPtr<IDXGISwapChain1> spSwapChain1;
    HRESULT hr = spFactory->CreateSwapChainForComposition(
        spQueue.Get(),
        &desc,
        nullptr,
        &spSwapChain1);
    if (FAILED(hr))
    {
        // Retry with DXGI_ALPHA_MODE_PREMULTIPLIED if IGNORE is rejected on some drivers
        desc.AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED;
        hr = spFactory->CreateSwapChainForComposition(
            spQueue.Get(),
            &desc,
            nullptr,
            &spSwapChain1);
        if (FAILED(hr))
        {
            return hr;
        }
    }

    return spSwapChain1.As(&m_spSwapChain);
}

HRESULT CD3D12WucHost::WrapSwapChainBuffers()
{
    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ReleaseSwapChainBuffers();

    for (UINT i = 0; i < kBufferCount; ++i)
    {
        HRESULT hr = m_spSwapChain->GetBuffer(i, IID_PPV_ARGS(&m_spBackBuffers[i]));
        if (FAILED(hr))
        {
            ReleaseSwapChainBuffers();
            return hr;
        }

        hr = mgr.WrapD3D12ResourceForD3D11(
            m_spBackBuffers[i].Get(),
            D3D11_BIND_RENDER_TARGET,
            D3D12_RESOURCE_STATE_RENDER_TARGET,
            D3D12_RESOURCE_STATE_PRESENT,
            m_spWrappedBackBuffers[i]);
        if (FAILED(hr))
        {
            ReleaseSwapChainBuffers();
            return hr;
        }
    }

    return S_OK;
}

void CD3D12WucHost::ReleaseSwapChainBuffers()
{
    for (UINT i = 0; i < kBufferCount; ++i)
    {
        m_spWrappedBackBuffers[i].Reset();
        m_spBackBuffers[i].Reset();
    }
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

        // isTopmost = TRUE places the WUC visual tree in front of the HWND's GDI client redirection surface.
        hr = spDesktopInterop->CreateDesktopWindowTarget(m_hwnd, TRUE, &m_spWucTarget);
        if (FAILED(hr))
        {
            return hr;
        }

        // Root ContainerVisual allows Stage 2 selective layer promotion to insert sibling
        // SpriteVisuals / CompositionEffectBrushes / app WUC subtrees alongside m_spWucMainSprite.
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

        m_spWucSurfaceBrush->put_Stretch(CompositionStretch_Fill);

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

        Vector2 relSize = { 1.0f, 1.0f };
        ComPtr<IVisual2> spMainSprite2;
        if (SUCCEEDED(m_spWucMainSprite.As(&spMainSprite2)))
        {
            spMainSprite2->put_RelativeSizeAdjustment(relSize);
        }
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

        hr = spChildren->InsertAtTop(spMainSpriteBase.Get());
        if (FAILED(hr))
        {
            return hr;
        }

        Vector2 zero = { 0.0f, 0.0f };
        spMainSpriteBase->put_Size(zero);
        return S_OK;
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
                if (!m_spWucMainSprite)
                {
                    return S_OK;
                }
                ABI::Windows::Foundation::Numerics::Vector2 sz = {
                    static_cast<float>(width),
                    static_cast<float>(height)
                };
                ComPtr<ABI::Windows::UI::Composition::IVisual> spVisual;
                if (SUCCEEDED(m_spWucMainSprite.As(&spVisual)))
                {
                    ComPtr<ABI::Windows::UI::Composition::IVisual2> spVisual2;
                    if (SUCCEEDED(m_spWucMainSprite.As(&spVisual2)))
                    {
                        ABI::Windows::Foundation::Numerics::Vector2 zero = { 0.0f, 0.0f };
                        spVisual->put_Size(zero);
                    }
                    else
                    {
                        spVisual->put_Size(sz);
                    }
                }
                return S_OK;
            });
    }
    return S_OK;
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

    // Flush D3D11On12 + D3D12 queue so DXGI can release all outstanding references to swap chain buffers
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

    LeaveCriticalSection(&mgr.GetDeviceLock());

    if (SUCCEEDED(hr))
    {
        m_width = safeW;
        m_height = safeH;
        UpdateVisualSize(safeW, safeH);
        if (m_spDCompDevice)
        {
            m_spDCompDevice->Commit();
        }
    }

    return hr;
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
    if (!pSourceTexture)
    {
        return E_UNEXPECTED;
    }

    if (m_fUseLayeredPresenter)
    {
        return PresentLayeredWindow(pSourceTexture);
    }

    if (!m_spSwapChain)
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

    UINT idx = m_spSwapChain->GetCurrentBackBufferIndex();
    if (idx >= kBufferCount || !m_spWrappedBackBuffers[idx])
    {
        return E_UNEXPECTED;
    }

    ID3D11Resource *pWrappedRes = m_spWrappedBackBuffers[idx].Get();

    EnterCriticalSection(&mgr.GetDeviceLock());

    sp11On12->AcquireWrappedResources(&pWrappedRes, 1);

    D3D11_TEXTURE2D_DESC srcDesc = {};
    pSourceTexture->GetDesc(&srcDesc);

    UINT copyW = std::min<UINT>(srcDesc.Width, m_width);
    UINT copyH = std::min<UINT>(srcDesc.Height, m_height);

    if (srcDesc.Width == m_width && srcDesc.Height == m_height)
    {
        spCtx->CopyResource(m_spWrappedBackBuffers[idx].Get(), pSourceTexture);
    }
    else if (copyW > 0 && copyH > 0)
    {
        D3D11_BOX box = { 0, 0, 0, copyW, copyH, 1 };
        spCtx->CopySubresourceRegion(m_spWrappedBackBuffers[idx].Get(), 0, 0, 0, 0, pSourceTexture, 0, &box);
    }

    // Release transitions the swap chain backbuffer to D3D12_RESOURCE_STATE_PRESENT
    sp11On12->ReleaseWrappedResources(&pWrappedRes, 1);
    spCtx->Flush();

    DXGI_PRESENT_PARAMETERS presentParams = {};
    HRESULT hr = m_spSwapChain->Present1(fWaitForVBlank ? 1 : 0, 0, &presentParams);

    if (m_spDCompDevice)
    {
        m_spDCompDevice->Commit();
    }

    LeaveCriticalSection(&mgr.GetDeviceLock());

    return hr;
}

void CD3D12WucHost::Shutdown()
{
    ReleaseLayeredResources();

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    if (mgr.IsInitialized())
    {
        EnterCriticalSection(&mgr.GetDeviceLock());
        ReleaseSwapChainBuffers();
        mgr.FlushAndWaitForGpu();
        LeaveCriticalSection(&mgr.GetDeviceLock());
    }
    else
    {
        ReleaseSwapChainBuffers();
    }

    if (m_fUsingWuc || m_spWucTarget || m_spWucRootVisual || m_spWucMainSprite || m_spWucSurface || m_spWucSurfaceBrush)
    {
        mgr.InvokeOnWucThread([this](ABI::Windows::UI::Composition::ICompositor *) -> HRESULT
        {
            if (m_spWucTarget)
            {
                ComPtr<ABI::Windows::Foundation::IClosable> spClosable;
                if (SUCCEEDED(m_spWucTarget.As(&spClosable)))
                {
                    spClosable->Close();
                }
            }
            m_spWucSurfaceBrush.Reset();
            m_spWucSurface.Reset();
            m_spWucMainSprite.Reset();
            m_spWucRootVisual.Reset();
            m_spWucTarget.Reset();
            m_spWucCompositor.Reset();
            return S_OK;
        });
    }

    m_spDCompVisual.Reset();
    m_spDCompTarget.Reset();
    m_spDCompDevice.Reset();

    m_spSwapChain.Reset();
    m_hwnd = nullptr;
    m_width = 0;
    m_height = 0;
    m_fUsingWuc = false;
    m_fUseLayeredPresenter = false;
}
