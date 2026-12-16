// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12DeviceManager.h"
#include "D3D12BitmapRenderTarget.h"

using Microsoft::WRL::ComPtr;

// ============================================================================
// CD3D12ReadbackBitmap
// ============================================================================

CD3D12ReadbackBitmap::CD3D12ReadbackBitmap()
    : m_pOwnerNoRef(nullptr)
    , m_ulDeviceGeneration(0)
    , m_fHasAlpha(true)
    , m_width(0)
    , m_height(0)
    , m_pixelFormat(MilPixelFormat::PBGRA32bpp)
    , m_dpiX(96.0)
    , m_dpiY(96.0)
    , m_fGpuDirty(true)
    , m_pCpuShadow(nullptr)
{
}

CD3D12ReadbackBitmap::~CD3D12ReadbackBitmap()
{
    ReleaseInterfaceNoNULL(m_pCpuShadow);
    m_spCommandList.Reset();
    m_spStagingTex.Reset();
    if (m_spGpuTexture)
    {
        CD3D12DeviceManager::GetInstance().ReturnRenderTargetTexture(
            m_ulDeviceGeneration,
            m_width,
            m_height,
            std::move(m_spGpuTexture));
    }
}

HRESULT CD3D12ReadbackBitmap::Create(
    CD3D12BitmapRenderTarget *pOwnerNoRef,
    ID3D11Texture2D *pGpuTexture,
    ULONG ulDeviceGeneration,
    bool fHasAlpha,
    UINT width,
    UINT height,
    MilPixelFormat::Enum pixelFormat,
    FLOAT dpiX,
    FLOAT dpiY,
    CD3D12ReadbackBitmap **ppBitmap)
{
    if (!ppBitmap || !pGpuTexture || width == 0 || height == 0)
    {
        return E_INVALIDARG;
    }

    auto *pBmp = new CD3D12ReadbackBitmap();
    if (!pBmp)
    {
        return E_OUTOFMEMORY;
    }

    pBmp->AddRef();
    pBmp->m_pOwnerNoRef = pOwnerNoRef;
    pBmp->m_spGpuTexture = pGpuTexture;
    pBmp->m_ulDeviceGeneration = ulDeviceGeneration;
    pBmp->m_fHasAlpha = fHasAlpha;
    pBmp->m_width = width;
    pBmp->m_height = height;
    pBmp->m_pixelFormat = (pixelFormat == MilPixelFormat::BGR32bpp)
        ? MilPixelFormat::BGR32bpp
        : MilPixelFormat::PBGRA32bpp;
    pBmp->m_dpiX = (dpiX > 0.0f) ? dpiX : 96.0;
    pBmp->m_dpiY = (dpiY > 0.0f) ? dpiY : 96.0;
    pBmp->m_fGpuDirty = true;

    *ppBitmap = pBmp;
    return S_OK;
}

HRESULT CD3D12ReadbackBitmap::CreateFromCommandList(
    CD3D12BitmapRenderTarget *pOwnerNoRef,
    ID2D1CommandList *pCommandList,
    ULONG ulDeviceGeneration,
    bool fHasAlpha,
    UINT width,
    UINT height,
    MilPixelFormat::Enum pixelFormat,
    FLOAT dpiX,
    FLOAT dpiY,
    CD3D12ReadbackBitmap **ppBitmap)
{
    if (!ppBitmap || !pCommandList || width == 0 || height == 0)
    {
        return E_INVALIDARG;
    }

    auto *pBmp = new CD3D12ReadbackBitmap();
    if (!pBmp)
    {
        return E_OUTOFMEMORY;
    }

    pBmp->AddRef();
    pBmp->m_pOwnerNoRef = pOwnerNoRef;
    pBmp->m_spCommandList = pCommandList;
    pBmp->m_ulDeviceGeneration = ulDeviceGeneration;
    pBmp->m_fHasAlpha = fHasAlpha;
    pBmp->m_width = width;
    pBmp->m_height = height;
    pBmp->m_pixelFormat = (pixelFormat == MilPixelFormat::BGR32bpp)
        ? MilPixelFormat::BGR32bpp
        : MilPixelFormat::PBGRA32bpp;
    pBmp->m_dpiX = (dpiX > 0.0f) ? dpiX : 96.0;
    pBmp->m_dpiY = (dpiY > 0.0f) ? dpiY : 96.0;
    pBmp->m_fGpuDirty = true;

    *ppBitmap = pBmp;
    return S_OK;
}

void CD3D12ReadbackBitmap::DetachOwner()
{
    // Flush any pending D2D commands (closing m_spCommandList or ending Draw on m_spGpuTexture)
    // before detaching. Both m_spCommandList and m_spGpuTexture are ref-counted here so replay,
    // lazy texture materialization, and lazy CPU readback all continue working after RT destruction.
    if (m_pOwnerNoRef)
    {
        m_pOwnerNoRef->FlushRenderTarget();
    }
    m_pOwnerNoRef = nullptr;
}

void CD3D12ReadbackBitmap::MarkGpuDirty()
{
    m_fGpuDirty = true;
    UpdateUniqueCount();
}

void CD3D12ReadbackBitmap::AdoptMaterializedTexture(
    ID3D11Texture2D *pGpuTexture,
    ULONG ulDeviceGeneration)
{
    if (m_spGpuTexture && m_spGpuTexture.Get() != pGpuTexture)
    {
        CD3D12DeviceManager::GetInstance().ReturnRenderTargetTexture(
            m_ulDeviceGeneration,
            m_width,
            m_height,
            std::move(m_spGpuTexture));
    }
    m_spGpuTexture = pGpuTexture;
    m_ulDeviceGeneration = ulDeviceGeneration;
    m_spStagingTex.Reset();
    m_spCommandList.Reset();
    m_fGpuDirty = true;
    UpdateUniqueCount();
}

HRESULT CD3D12ReadbackBitmap::EnsureRasterizedToGpuTexture()
{
    if (m_spGpuTexture)
    {
        return S_OK;
    }

    if (m_pOwnerNoRef)
    {
        HRESULT hr = m_pOwnerNoRef->MaterializeCommandListToTexture();
        if (FAILED(hr))
        {
            return hr;
        }
        return m_spGpuTexture ? S_OK : E_UNEXPECTED;
    }

    if (!m_spCommandList)
    {
        return E_UNEXPECTED;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<ID3D11Texture2D> spTex;
    ULONG texGen = 0;
    HRESULT hr = mgr.AcquireRenderTargetTexture(m_width, m_height, spTex, texGen);
    if (FAILED(hr))
    {
        return hr;
    }

    ComPtr<ID2D1DeviceContext> spCtx;
    ULONG ctxGen = 0;
    hr = mgr.AcquireD2DDeviceContext(spCtx, ctxGen);
    if (FAILED(hr) || ctxGen != texGen)
    {
        mgr.ReturnRenderTargetTexture(texGen, m_width, m_height, std::move(spTex));
        if (spCtx)
        {
            mgr.ReleaseD2DDeviceContext(ctxGen, std::move(spCtx));
        }
        return FAILED(hr) ? hr : WGXERR_DISPLAYSTATEINVALID;
    }

    spCtx->SetDpi(96.0f, 96.0f);
    spCtx->SetUnitMode(D2D1_UNIT_MODE_PIXELS);

    ComPtr<IDXGISurface> spDxgiSurface;
    hr = spTex.As(&spDxgiSurface);
    ComPtr<ID2D1Bitmap1> spTargetBmp;
    if (SUCCEEDED(hr))
    {
        D2D1_BITMAP_PROPERTIES1 props = D2D1::BitmapProperties1(
            D2D1_BITMAP_OPTIONS_TARGET,
            D2D1::PixelFormat(
                DXGI_FORMAT_B8G8R8A8_UNORM,
                m_fHasAlpha ? D2D1_ALPHA_MODE_PREMULTIPLIED : D2D1_ALPHA_MODE_IGNORE),
            96.0f,
            96.0f);
        hr = spCtx->CreateBitmapFromDxgiSurface(spDxgiSurface.Get(), &props, &spTargetBmp);
    }

    if (SUCCEEDED(hr))
    {
        spCtx->SetTarget(spTargetBmp.Get());
        spCtx->BeginDraw();
        spCtx->Clear(D2D1::ColorF(0.0f, 0.0f, 0.0f, m_fHasAlpha ? 0.0f : 1.0f));
        spCtx->SetTransform(D2D1::Matrix3x2F::Identity());
        spCtx->DrawImage(m_spCommandList.Get());
        hr = spCtx->EndDraw();
        spCtx->SetTarget(nullptr);
    }

    spTargetBmp.Reset();
    mgr.ReleaseD2DDeviceContext(ctxGen, std::move(spCtx));

    if (FAILED(hr))
    {
        mgr.ReturnRenderTargetTexture(texGen, m_width, m_height, std::move(spTex));
        return hr;
    }

    m_spGpuTexture = std::move(spTex);
    m_ulDeviceGeneration = texGen;
    m_spCommandList.Reset();
    m_fGpuDirty = true;
    return S_OK;
}

STDMETHODIMP CD3D12ReadbackBitmap::HrFindInterface(
    __in_ecount(1) REFIID riid,
    __deref_out void **ppv)
{
    if (!ppv)
    {
        return E_INVALIDARG;
    }

    if (riid == __uuidof(ID3D12BackedBitmap))
    {
        *ppv = static_cast<ID3D12BackedBitmap *>(this);
        return S_OK;
    }

    return CBaseWGXBitmap::HrFindInterface(riid, ppv);
}

HRESULT CD3D12ReadbackBitmap::EnsureCpuSynced()
{
    if (!m_pCpuShadow)
    {
        HRESULT hr = CSystemMemoryBitmap::Create(
            m_width,
            m_height,
            m_pixelFormat,
            TRUE,
            FALSE,
            &m_pCpuShadow);
        if (FAILED(hr))
        {
            return hr;
        }
        m_pCpuShadow->SetResolution(m_dpiX, m_dpiY);
    }

    if (m_fGpuDirty)
    {
        HRESULT hr = EnsureRasterizedToGpuTexture();
        if (FAILED(hr))
        {
            return hr;
        }
        if (m_pOwnerNoRef)
        {
            hr = m_pOwnerNoRef->FlushRenderTarget();
            if (FAILED(hr))
            {
                return hr;
            }
        }
        hr = CopyGpuTextureToSystemBitmap(m_pCpuShadow);
        if (FAILED(hr))
        {
            return hr;
        }
        m_fGpuDirty = false;
    }

    return S_OK;
}

HRESULT CD3D12ReadbackBitmap::CopyGpuTextureToSystemBitmap(CSystemMemoryBitmap *pDestBitmap)
{
    if (!pDestBitmap || !m_spGpuTexture)
    {
        return E_INVALIDARG;
    }

    // Use the texture's own originating D3D11 device so readback remains safe even if
    // CD3D12DeviceManager has switched device generations (e.g., live HW <-> WARP toggle).
    ComPtr<ID3D11Device> spD3D11;
    m_spGpuTexture->GetDevice(&spD3D11);
    ComPtr<ID3D11DeviceContext> spCtx;
    if (spD3D11)
    {
        spD3D11->GetImmediateContext(&spCtx);
    }
    if (!spD3D11 || !spCtx)
    {
        return E_UNEXPECTED;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    HRESULT hr = S_OK;
    EnterCriticalSection(&mgr.GetDeviceLock());

    if (!m_spStagingTex)
    {
        D3D11_TEXTURE2D_DESC desc = {};
        desc.Width = m_width;
        desc.Height = m_height;
        desc.MipLevels = 1;
        desc.ArraySize = 1;
        desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.SampleDesc.Count = 1;
        desc.Usage = D3D11_USAGE_STAGING;
        desc.BindFlags = 0;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;

        hr = spD3D11->CreateTexture2D(&desc, nullptr, &m_spStagingTex);
    }

    if (SUCCEEDED(hr))
    {
        spCtx->CopyResource(m_spStagingTex.Get(), m_spGpuTexture.Get());

        D3D11_MAPPED_SUBRESOURCE mapped = {};
        hr = spCtx->Map(m_spStagingTex.Get(), 0, D3D11_MAP_READ, 0, &mapped);
        if (SUCCEEDED(hr))
        {
            IWGXBitmapLock *pLock = nullptr;
            WICRect rc = { 0, 0, static_cast<INT>(m_width), static_cast<INT>(m_height) };
            hr = pDestBitmap->Lock(&rc, MilBitmapLock::Write, &pLock);
            if (SUCCEEDED(hr))
            {
                UINT dstStride = 0;
                UINT dstBufSize = 0;
                BYTE *pDst = nullptr;
                hr = pLock->GetStride(&dstStride);
                if (SUCCEEDED(hr))
                {
                    hr = pLock->GetDataPointer(&dstBufSize, &pDst);
                }
                if (SUCCEEDED(hr) && pDst)
                {
                    UINT rowBytes = m_width * 4;
                    const BYTE *pSrc = static_cast<const BYTE *>(mapped.pData);
                    for (UINT y = 0; y < m_height; ++y)
                    {
                        memcpy(pDst + static_cast<size_t>(y) * dstStride,
                               pSrc + static_cast<size_t>(y) * mapped.RowPitch,
                               rowBytes);
                    }
                }
                pLock->Release();
            }
            spCtx->Unmap(m_spStagingTex.Get(), 0);
        }
    }

    LeaveCriticalSection(&mgr.GetDeviceLock());
    return hr;
}

STDMETHODIMP CD3D12ReadbackBitmap::GetSize(__out_ecount(1) UINT *puWidth, __out_ecount(1) UINT *puHeight)
{
    if (!puWidth || !puHeight)
    {
        return E_INVALIDARG;
    }
    *puWidth = m_width;
    *puHeight = m_height;
    return S_OK;
}

STDMETHODIMP CD3D12ReadbackBitmap::GetPixelFormat(__out_ecount(1) MilPixelFormat::Enum *pPixelFormat)
{
    if (!pPixelFormat)
    {
        return E_INVALIDARG;
    }
    *pPixelFormat = m_pixelFormat;
    return S_OK;
}

STDMETHODIMP CD3D12ReadbackBitmap::GetResolution(__out_ecount(1) double *pDpiX, __out_ecount(1) double *pDpiY)
{
    if (!pDpiX || !pDpiY)
    {
        return E_INVALIDARG;
    }
    *pDpiX = m_dpiX;
    *pDpiY = m_dpiY;
    return S_OK;
}

STDMETHODIMP CD3D12ReadbackBitmap::CopyPalette(__in_ecount(1) IWICPalette *pIPalette)
{
    UNREFERENCED_PARAMETER(pIPalette);
    return WINCODEC_ERR_PALETTEUNAVAILABLE;
}

STDMETHODIMP CD3D12ReadbackBitmap::CopyPixels(
    __in_ecount_opt(1) const WICRect *prc,
    __in UINT cbStride,
    __in UINT cbBufferSize,
    __out_ecount(cbBufferSize) BYTE *pvPixels)
{
    HRESULT hr = EnsureCpuSynced();
    if (FAILED(hr))
    {
        return hr;
    }
    return m_pCpuShadow->CopyPixels(prc, cbStride, cbBufferSize, pvPixels);
}

STDMETHODIMP CD3D12ReadbackBitmap::Lock(
    __in_ecount_opt(1) const WICRect *prcLock,
    __in DWORD dwFlags,
    __deref_out_ecount(1) IWGXBitmapLock **ppILock)
{
    HRESULT hr = EnsureCpuSynced();
    if (FAILED(hr))
    {
        return hr;
    }
    return m_pCpuShadow->Lock(prcLock, dwFlags, ppILock);
}

STDMETHODIMP CD3D12ReadbackBitmap::SetPalette(__in_ecount(1) IWICPalette *pIPalette)
{
    UNREFERENCED_PARAMETER(pIPalette);
    return WINCODEC_ERR_PALETTEUNAVAILABLE;
}

STDMETHODIMP CD3D12ReadbackBitmap::SetResolution(__in double dpiX, __in double dpiY)
{
    m_dpiX = dpiX;
    m_dpiY = dpiY;
    if (m_pCpuShadow)
    {
        m_pCpuShadow->SetResolution(dpiX, dpiY);
    }
    return S_OK;
}

STDMETHODIMP CD3D12ReadbackBitmap::GetD3D11Texture(
    ID3D11Texture2D **ppTexture)
{
    if (!ppTexture)
    {
        return E_INVALIDARG;
    }

    if (m_ulDeviceGeneration != CD3D12DeviceManager::GetInstance().GetDisplayUniqueness())
    {
        return WGXERR_DISPLAYSTATEINVALID;
    }

    HRESULT hr = EnsureRasterizedToGpuTexture();
    if (FAILED(hr) || !m_spGpuTexture)
    {
        return FAILED(hr) ? hr : E_UNEXPECTED;
    }

    if (m_pOwnerNoRef)
    {
        hr = m_pOwnerNoRef->FlushRenderTarget();
        if (FAILED(hr))
        {
            return hr;
        }
    }

    return m_spGpuTexture.CopyTo(ppTexture);
}

STDMETHODIMP CD3D12ReadbackBitmap::FlushSourceRenderTarget()
{
    if (!m_pOwnerNoRef)
    {
        return S_OK;
    }
    return m_pOwnerNoRef->FlushRenderTarget();
}

STDMETHODIMP CD3D12ReadbackBitmap::GetD2DImageForContext(
    ID2D1DeviceContext *pContext,
    ID2D1Image **ppImage,
    bool *pfIsCommandList)
{
    if (!pContext || !ppImage)
    {
        return E_INVALIDARG;
    }
    *ppImage = nullptr;
    if (pfIsCommandList)
    {
        *pfIsCommandList = false;
    }

    if (m_ulDeviceGeneration != CD3D12DeviceManager::GetInstance().GetDisplayUniqueness())
    {
        return WGXERR_DISPLAYSTATEINVALID;
    }

    if (m_pOwnerNoRef)
    {
        HRESULT hr = m_pOwnerNoRef->FlushRenderTarget();
        if (FAILED(hr))
        {
            return hr;
        }
    }

    if (m_spCommandList && !m_spGpuTexture)
    {
        if (pfIsCommandList)
        {
            *pfIsCommandList = true;
        }
        return m_spCommandList.CopyTo(ppImage);
    }

    ComPtr<ID2D1Bitmap1> spBmp;
    HRESULT hr = GetD2DBitmapForContext(pContext, &spBmp);
    if (SUCCEEDED(hr) && spBmp)
    {
        *ppImage = spBmp.Detach();
    }
    return hr;
}

STDMETHODIMP CD3D12ReadbackBitmap::GetD2DBitmapForContext(
    ID2D1DeviceContext *pContext,
    ID2D1Bitmap1 **ppBitmap)
{
    if (!pContext || !ppBitmap)
    {
        return E_INVALIDARG;
    }

    if (m_ulDeviceGeneration != CD3D12DeviceManager::GetInstance().GetDisplayUniqueness())
    {
        return WGXERR_DISPLAYSTATEINVALID;
    }

    HRESULT hr = EnsureRasterizedToGpuTexture();
    if (FAILED(hr) || !m_spGpuTexture)
    {
        return FAILED(hr) ? hr : E_UNEXPECTED;
    }

    if (m_pOwnerNoRef)
    {
        hr = m_pOwnerNoRef->FlushRenderTarget();
        if (FAILED(hr))
        {
            return hr;
        }
    }

    ComPtr<IDXGISurface> spDxgiSurface;
    hr = m_spGpuTexture.As(&spDxgiSurface);
    if (FAILED(hr))
    {
        return hr;
    }

    D2D1_BITMAP_PROPERTIES1 props = D2D1::BitmapProperties1(
        D2D1_BITMAP_OPTIONS_NONE,
        D2D1::PixelFormat(
            DXGI_FORMAT_B8G8R8A8_UNORM,
            m_fHasAlpha ? D2D1_ALPHA_MODE_PREMULTIPLIED : D2D1_ALPHA_MODE_IGNORE),
        96.0f,
        96.0f);

    return pContext->CreateBitmapFromDxgiSurface(spDxgiSurface.Get(), &props, ppBitmap);
}

// ============================================================================
// CD3D12BitmapRenderTarget
// ============================================================================

CD3D12BitmapRenderTarget::CD3D12BitmapRenderTarget()
    : CD3D12RenderTargetBase(DisplayId::None)
    , m_pReadbackBitmap(nullptr)
{
}

CD3D12BitmapRenderTarget::~CD3D12BitmapRenderTarget()
{
    if (m_pReadbackBitmap)
    {
        m_pReadbackBitmap->DetachOwner();
        ReleaseInterface(m_pReadbackBitmap);
    }
}

HRESULT CD3D12BitmapRenderTarget::Create(
    UINT width,
    UINT height,
    MilPixelFormat::Enum format,
    FLOAT dpiX,
    FLOAT dpiY,
    MilRTInitialization::Flags dwFlags,
    __deref_out_ecount(1) IMILRenderTargetBitmap **ppIRenderTargetBitmap,
    bool fUseCommandList)
{
    if (!ppIRenderTargetBitmap || width == 0 || height == 0)
    {
        return E_INVALIDARG;
    }

    auto *pRT = new CD3D12BitmapRenderTarget();
    if (!pRT)
    {
        return E_OUTOFMEMORY;
    }

    pRT->AddRef();
    HRESULT hr = pRT->Initialize(width, height, format, dpiX, dpiY, dwFlags, fUseCommandList);
    if (FAILED(hr))
    {
        pRT->Release();
        return hr;
    }

    *ppIRenderTargetBitmap = pRT;
    return S_OK;
}

HRESULT CD3D12BitmapRenderTarget::Initialize(
    UINT width,
    UINT height,
    MilPixelFormat::Enum format,
    FLOAT dpiX,
    FLOAT dpiY,
    MilRTInitialization::Flags dwFlags,
    bool fUseCommandList)
{
    UNREFERENCED_PARAMETER(dwFlags);

    m_dpiX = (dpiX > 0.0f) ? dpiX : 96.0f;
    m_dpiY = (dpiY > 0.0f) ? dpiY : 96.0f;

    // Set page-to-device transform according to DPI (WPF RenderTargetBitmap maps 96 DIP/in -> dpiX/dpiY)
    m_DeviceTransform.SetToIdentity();
    m_DeviceTransform.Scale(m_dpiX / 96.0f, m_dpiY / 96.0f);

    bool fAllowAlpha = (format != MilPixelFormat::BGR32bpp);

    if (fUseCommandList && fAllowAlpha)
    {
        HRESULT hr = EnsureCommandListTarget(width, height, format, fAllowAlpha);
        if (FAILED(hr))
        {
            return hr;
        }

        // Empty ID2D1CommandList is implicitly transparent black; skip initial Clear().
        hr = CD3D12ReadbackBitmap::CreateFromCommandList(
            this,
            m_spCommandList.Get(),
            m_ulSurfaceGeneration,
            m_fHasAlpha,
            m_uWidth,
            m_uHeight,
            format,
            m_dpiX,
            m_dpiY,
            &m_pReadbackBitmap);
        if (FAILED(hr))
        {
            return hr;
        }

        return S_OK;
    }

    HRESULT hr = EnsureRenderTargetSurface(width, height, format, fAllowAlpha);
    if (FAILED(hr))
    {
        return hr;
    }

    // Clear initial bitmap contents to transparent black (matching CSwRenderTargetBitmap)
    MilColorF transparent = { 0.0f, 0.0f, 0.0f, 0.0f };
    hr = Clear(&transparent, nullptr);
    if (FAILED(hr))
    {
        return hr;
    }

    hr = CD3D12ReadbackBitmap::Create(
        this,
        m_spRenderTargetTex.Get(),
        m_ulSurfaceGeneration,
        m_fHasAlpha,
        m_uWidth,
        m_uHeight,
        format,
        m_dpiX,
        m_dpiY,
        &m_pReadbackBitmap);
    if (FAILED(hr))
    {
        return hr;
    }

    // Ownership of returning the pooled texture now belongs to m_pReadbackBitmap,
    // which may outlive this render target while downstream effects/D2D sample it.
    m_fReturnTextureToPool = false;

    return S_OK;
}

void CD3D12BitmapRenderTarget::OnContentModified()
{
    CD3D12RenderTargetBase::OnContentModified();
    if (m_pReadbackBitmap)
    {
        m_pReadbackBitmap->MarkGpuDirty();
    }
}

void CD3D12BitmapRenderTarget::OnCommandListMaterialized(
    ID3D11Texture2D *pGpuTexture,
    ULONG ulDeviceGeneration)
{
    if (m_pReadbackBitmap && pGpuTexture)
    {
        m_pReadbackBitmap->AdoptMaterializedTexture(pGpuTexture, ulDeviceGeneration);
        m_fReturnTextureToPool = false;
    }
}

STDMETHODIMP CD3D12BitmapRenderTarget::HrFindInterface(
    __in_ecount(1) REFIID riid,
    __deref_out void **ppv)
{
    if (!ppv)
    {
        return E_INVALIDARG;
    }

    if (riid == IID_IMILRenderTargetBitmap)
    {
        *ppv = static_cast<IMILRenderTargetBitmap *>(this);
        return S_OK;
    }

    return CBaseRenderTarget::HrFindInterface(riid, ppv);
}

STDMETHODIMP CD3D12BitmapRenderTarget::GetBitmapSource(
    __deref_out_ecount(1) IWGXBitmapSource **ppIBitmapSource)
{
    if (!ppIBitmapSource || !m_pReadbackBitmap)
    {
        return E_INVALIDARG;
    }

    FlushD2D();
    m_pReadbackBitmap->AddRef();
    *ppIBitmapSource = m_pReadbackBitmap;
    return S_OK;
}

STDMETHODIMP CD3D12BitmapRenderTarget::GetCacheableBitmapSource(
    __deref_out_ecount(1) IWGXBitmapSource **ppIBitmapSource)
{
    return GetBitmapSource(ppIBitmapSource);
}

STDMETHODIMP CD3D12BitmapRenderTarget::GetBitmap(
    __deref_out_ecount(1) IWGXBitmap **ppIBitmap)
{
    if (!ppIBitmap || !m_pReadbackBitmap)
    {
        return E_INVALIDARG;
    }

    FlushD2D();
    m_pReadbackBitmap->AddRef();
    *ppIBitmap = m_pReadbackBitmap;
    return S_OK;
}
