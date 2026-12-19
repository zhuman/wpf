// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12DeviceManager.h"
#include "D3D12HwndRenderTarget.h"
#include "D3D12MediaEnginePlayer.h"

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
    , m_overlayTexWidth(0)
    , m_overlayTexHeight(0)
    , m_fOverlayActiveThisFrame(false)
    , m_fOverlayClearedThisFrame(false)
    , m_fOverlayDrawnThisFrame(false)
    , m_fContentDirtyThisFrame(false)
    , m_fHadPromotedLayersLastFrame(false)
    , m_sandwichSplitCount(0)
{
    SetRectEmpty(&m_rcPosition);
}

CD3D12HwndRenderTarget::~CD3D12HwndRenderTarget()
{
    if (m_hwnd)
    {
        CD3D12WucLayerRegistry::GetInstance().UnregisterHwndTarget(m_hwnd, this);
    }
    RestoreBackdropTarget();
    ReleaseOverlayRenderTarget();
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
        CD3D12WucLayerRegistry::GetInstance().RegisterHwndTarget(hwnd, this);
    }

    m_fWholeTargetInvalid = true;
    return S_OK;
}

void CD3D12HwndRenderTarget::OnContentModified()
{
    m_fContentDirtyThisFrame = true;
    if (m_fOverlayActiveThisFrame)
    {
        m_fOverlayDrawnThisFrame = true;
    }
}

void CD3D12HwndRenderTarget::GetLayeredRegionStats(__out MilWucLayeredRegionStats *pStats) const
{
    m_wucHost.GetLayeredRegionStats(pStats);
}

void CD3D12HwndRenderTarget::GetWindowDiagnostics(__out MilWucWindowDiagnostics *pDiag) const
{
    m_wucHost.GetWindowDiagnostics(pDiag, m_sandwichSplitCount);
}

HRESULT CD3D12HwndRenderTarget::EnsureOverlayRenderTarget()
{
    if (m_spOverlayRenderTargetTex &&
        m_spOverlayTargetBitmap &&
        m_overlayTexWidth == m_uWidth &&
        m_overlayTexHeight == m_uHeight)
    {
        return S_OK;
    }

    ReleaseOverlayRenderTarget();

    if (!m_spD2DContext || m_uWidth == 0 || m_uHeight == 0)
    {
        return E_UNEXPECTED;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<ID3D11Device> spD3D11 = mgr.GetD3D11Device();
    if (!spD3D11)
    {
        return E_UNEXPECTED;
    }

    D3D11_TEXTURE2D_DESC desc = {};
    desc.Width = m_uWidth;
    desc.Height = m_uHeight;
    desc.MipLevels = 1;
    desc.ArraySize = 1;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.SampleDesc.Count = 1;
    desc.Usage = D3D11_USAGE_DEFAULT;
    desc.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;

    EnterCriticalSection(&mgr.GetDeviceLock());
    HRESULT hr = spD3D11->CreateTexture2D(&desc, nullptr, &m_spOverlayRenderTargetTex);
    LeaveCriticalSection(&mgr.GetDeviceLock());
    if (FAILED(hr))
    {
        return hr;
    }

    ComPtr<IDXGISurface> spDxgiSurface;
    hr = m_spOverlayRenderTargetTex.As(&spDxgiSurface);
    if (FAILED(hr))
    {
        ReleaseOverlayRenderTarget();
        return hr;
    }

    D2D1_BITMAP_PROPERTIES1 bmpProps = D2D1::BitmapProperties1(
        D2D1_BITMAP_OPTIONS_TARGET,
        D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED),
        96.0f,
        96.0f);

    hr = m_spD2DContext->CreateBitmapFromDxgiSurface(
        spDxgiSurface.Get(),
        &bmpProps,
        &m_spOverlayTargetBitmap);
    if (FAILED(hr))
    {
        ReleaseOverlayRenderTarget();
        return hr;
    }

    m_overlayTexWidth = m_uWidth;
    m_overlayTexHeight = m_uHeight;
    return S_OK;
}

void CD3D12HwndRenderTarget::ReleaseOverlayRenderTarget()
{
    m_spOverlayTargetBitmap.Reset();
    m_spOverlayRenderTargetTex.Reset();
    m_overlayTexWidth = 0;
    m_overlayTexHeight = 0;
}

HRESULT CD3D12HwndRenderTarget::SwitchToOverlayTarget()
{
    if (m_fOverlayActiveThisFrame)
    {
        return S_OK;
    }

    HRESULT hr = EnsureOverlayRenderTarget();
    if (FAILED(hr))
    {
        return hr;
    }

    // Preserve any active axis-aligned clip entries across the target switch so EndLayer() balances cleanly.
    std::vector<LayerStackEntry> savedClips = m_layerStack;

    if (m_fInDraw && m_spD2DContext)
    {
        while (!m_layerStack.empty())
        {
            PopTopLayerEntry();
        }
        hr = m_spD2DContext->EndDraw();
        m_fInDraw = false;
        m_fStateValid = false;
        if (FAILED(hr))
        {
            return hr;
        }
    }

    m_spD2DContext->SetTarget(m_spOverlayTargetBitmap.Get());
    m_spD2DContext->BeginDraw();
    m_fInDraw = true;
    m_fStateValid = false;

    if (!m_fOverlayClearedThisFrame)
    {
        m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
        m_spD2DContext->Clear(D2D1::ColorF(0.0f, 0.0f, 0.0f, 0.0f));
        m_fOverlayClearedThisFrame = true;
    }

    // Re-push saved axis-aligned clips onto the overlay context so matching EndLayer() calls succeed.
    m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
    for (const auto &entry : savedClips)
    {
        if (entry.fIsClip)
        {
            m_spD2DContext->PushAxisAlignedClip(entry.clipRect, entry.aaMode);
            m_layerStack.push_back(entry);
        }
    }

    m_fOverlayActiveThisFrame = true;
    ++m_sandwichSplitCount;
    return S_OK;
}

void CD3D12HwndRenderTarget::RestoreBackdropTarget()
{
    if (!m_fOverlayActiveThisFrame)
    {
        return;
    }

    if (m_spD2DContext)
    {
        if (m_fInDraw)
        {
            while (!m_layerStack.empty())
            {
                PopTopLayerEntry();
            }
            m_spD2DContext->EndDraw();
            m_fInDraw = false;
            m_fStateValid = false;
        }
        m_spD2DContext->SetTarget(m_spTargetBitmap.Get());
    }

    m_fOverlayActiveThisFrame = false;
}

bool CD3D12HwndRenderTarget::ExtractSimpleOpacityFromEffect(IMILEffectList *pIEffect, FLOAT &outOpacity)
{
    outOpacity = 1.0f;
    if (!pIEffect)
    {
        return true;
    }

    UINT count = 0;
    if (FAILED(pIEffect->GetCount(&count)) || count == 0)
    {
        return true;
    }

    for (UINT i = 0; i < count; ++i)
    {
        CLSID clsid = {};
        UINT cbSize = 0;
        UINT cResources = 0;
        if (FAILED(pIEffect->GetCLSID(i, &clsid)) ||
            FAILED(pIEffect->GetParameterSize(i, &cbSize)) ||
            FAILED(pIEffect->GetResourceCount(i, &cResources)))
        {
            return false;
        }

        if (clsid == CLSID_MILEffectAlphaScale && cbSize == sizeof(AlphaScaleParams) && cResources == 0)
        {
            AlphaScaleParams params = {};
            if (FAILED(pIEffect->GetParameters(i, cbSize, &params)))
            {
                return false;
            }
            FLOAT s = std::max<FLOAT>(0.0f, std::min<FLOAT>(1.0f, params.scale));
            outOpacity *= s;
        }
        else
        {
            // OpacityMask or unsupported effect: demote gracefully to inline D2D.
            return false;
        }
    }

    return true;
}

bool CD3D12HwndRenderTarget::ComputePromotedClipAndBounds(
    const CContextState *pContextState,
    const D2D1_MATRIX_3X2_F &worldToDevice,
    FLOAT srcW,
    FLOAT srcH,
    bool &fOutHasClip,
    D2D1_RECT_F &outClipRect,
    RECT &outDeviceBounds) const
{
    D2D1_MATRIX_3X2_F m = worldToDevice;

    // Transform the 4 corners of [0, srcW] x [0, srcH] to compute device bounding box.
    FLOAT xs[4] = {
        m._31,
        srcW * m._11 + m._31,
        srcH * m._21 + m._31,
        srcW * m._11 + srcH * m._21 + m._31
    };
    FLOAT ys[4] = {
        m._32,
        srcW * m._12 + m._32,
        srcH * m._22 + m._32,
        srcW * m._12 + srcH * m._22 + m._32
    };

    FLOAT minX = std::min(std::min(xs[0], xs[1]), std::min(xs[2], xs[3]));
    FLOAT maxX = std::max(std::max(xs[0], xs[1]), std::max(xs[2], xs[3]));
    FLOAT minY = std::min(std::min(ys[0], ys[1]), std::min(ys[2], ys[3]));
    FLOAT maxY = std::max(std::max(ys[0], ys[1]), std::max(ys[2], ys[3]));

    fOutHasClip = false;
    outClipRect = D2D1::RectF(0.0f, 0.0f, static_cast<FLOAT>(m_uWidth), static_cast<FLOAT>(m_uHeight));

    if (!pContextState->AliasedClip.IsNullClip())
    {
        CMilRectF rcClip;
        pContextState->AliasedClip.GetAsCMilRectF(&rcClip);
        outClipRect = D2D1::RectF(rcClip.left, rcClip.top, rcClip.right, rcClip.bottom);
        fOutHasClip = true;
    }

    D2D1_RECT_F layerClip = {};
    if (ComputeCombinedLayerClip(layerClip))
    {
        if (!fOutHasClip)
        {
            outClipRect = layerClip;
            fOutHasClip = true;
        }
        else
        {
            outClipRect.left = std::max<FLOAT>(outClipRect.left, layerClip.left);
            outClipRect.top = std::max<FLOAT>(outClipRect.top, layerClip.top);
            outClipRect.right = std::min<FLOAT>(outClipRect.right, layerClip.right);
            outClipRect.bottom = std::min<FLOAT>(outClipRect.bottom, layerClip.bottom);
            if (outClipRect.right < outClipRect.left) outClipRect.right = outClipRect.left;
            if (outClipRect.bottom < outClipRect.top) outClipRect.bottom = outClipRect.top;
        }
    }

    if (fOutHasClip)
    {
        minX = std::max<FLOAT>(minX, outClipRect.left);
        minY = std::max<FLOAT>(minY, outClipRect.top);
        maxX = std::min<FLOAT>(maxX, outClipRect.right);
        maxY = std::min<FLOAT>(maxY, outClipRect.bottom);
    }

    outDeviceBounds.left = static_cast<LONG>(floorf(std::max<FLOAT>(0.0f, minX)));
    outDeviceBounds.top = static_cast<LONG>(floorf(std::max<FLOAT>(0.0f, minY)));
    outDeviceBounds.right = static_cast<LONG>(ceilf(std::min<FLOAT>(static_cast<FLOAT>(m_uWidth), maxX)));
    outDeviceBounds.bottom = static_cast<LONG>(ceilf(std::min<FLOAT>(static_cast<FLOAT>(m_uHeight), maxY)));
    return (outDeviceBounds.right > outDeviceBounds.left && outDeviceBounds.bottom > outDeviceBounds.top);
}

STDMETHODIMP CD3D12HwndRenderTarget::Clear(
    __in_ecount_opt(1) const MilColorF *pColor,
    __in_ecount_opt(1) const CAliasedClip *pAliasedClip)
{
    // Always clear on the backdrop surface (frame promoted/overlay state is reset after Present()).
    RestoreBackdropTarget();

    // Record the exact cleared device dirty rect for zero-clipping SetWindowRgn coverage checks.
    if (pColor != nullptr && m_uWidth > 0 && m_uHeight > 0 && (!pAliasedClip || !pAliasedClip->IsEmptyClip()))
    {
        if (pAliasedClip && !pAliasedClip->IsNullClip())
        {
            CMilRectF rcClip;
            pAliasedClip->GetAsCMilRectF(&rcClip);
            RECT rcDirty = {};
            rcDirty.left = static_cast<LONG>(floorf(std::max<FLOAT>(0.0f, rcClip.left)));
            rcDirty.top = static_cast<LONG>(floorf(std::max<FLOAT>(0.0f, rcClip.top)));
            rcDirty.right = static_cast<LONG>(ceilf(std::min<FLOAT>(static_cast<FLOAT>(m_uWidth), rcClip.right)));
            rcDirty.bottom = static_cast<LONG>(ceilf(std::min<FLOAT>(static_cast<FLOAT>(m_uHeight), rcClip.bottom)));
            if (rcDirty.right > rcDirty.left && rcDirty.bottom > rcDirty.top)
            {
                m_frameDirtyRects.push_back(rcDirty);
            }
        }
        else
        {
            m_frameDirtyRects.push_back({ 0, 0, static_cast<LONG>(m_uWidth), static_cast<LONG>(m_uHeight) });
        }
    }

    // Keep the opaque WUC background visual synced with the window's clear color (alpha forced opaque)
    // so non-layered WS_EX_NOREDIRECTIONBITMAP windows never flash a mismatched gutter on resize.
    // Convert linear scRGB MilColorF to sRGB to match D2D's B8G8R8A8_UNORM backbuffer clear exactly.
    if (m_eWindowLayerType == MilWindowLayerType::NotLayered && pColor != nullptr)
    {
        D2D1_COLOR_F srgb = MilColorFToD2D(*pColor);
        auto toByte = [](FLOAT v) -> UINT32
        {
            FLOAT c = std::max<FLOAT>(0.0f, std::min<FLOAT>(1.0f, v));
            return static_cast<UINT32>(c * 255.0f + 0.5f);
        };
        UINT32 argb = 0xFF000000u |
            (toByte(srgb.r) << 16) |
            (toByte(srgb.g) << 8) |
            toByte(srgb.b);
        m_wucHost.SetOpaqueBackgroundColor(argb);
    }

    return CD3D12RenderTargetBase::Clear(pColor, pAliasedClip);
}

STDMETHODIMP CD3D12HwndRenderTarget::DrawPath(
    __inout_ecount(1) CContextState *pContextState,
    __inout_ecount_opt(1) BrushContext *pBrushContext,
    __inout_ecount(1) IShapeData *pShape,
    __inout_ecount_opt(1) CPlainPen *pPen,
    __inout_ecount_opt(1) CBrushRealizer *pStrokeBrush,
    __inout_ecount_opt(1) CBrushRealizer *pFillBrush)
{
    // WPF's DrawingContext.DrawImage(BitmapSource, Rect) routes through FillShapeWithBitmap -> DrawPath
    // with a CMILBrushBitmap. Intercept registered Stage 2 promoted layers here with O(1) atomic fast-path.
    if (pContextState && pShape && pFillBrush && !pPen && !pStrokeBrush &&
        CD3D12WucLayerRegistry::GetInstance().HasAnyLayers() &&
        m_wucHost.IsUsingWuc() && !m_wucHost.IsLegacyLayeredFallback())
    {
        HRESULT hrRealize = pFillBrush->EnsureRealization(
            CMILResourceCache::SwRealizationCacheIndex,
            m_associatedDisplay,
            pBrushContext,
            pContextState,
            this);
        if (SUCCEEDED(hrRealize))
        {
            CMILBrush *pMilBrush = pFillBrush->GetRealizedBrushNoRef(false);
            if (pMilBrush && pMilBrush->GetType() == BrushBitmap)
            {
                auto *pBmpBrush = static_cast<CMILBrushBitmap *>(pMilBrush);
                IWGXBitmapSource *pTex = pBmpBrush->GetTextureNoAddRef();
                auto spLayerState = CD3D12WucLayerRegistry::GetInstance().LookupByBitmapSource(pTex);
                if (spLayerState)
                {
                    if (pContextState->AliasedClip.IsEmptyClip())
                    {
                        return S_OK;
                    }

                    IMILEffectList *pFillEffects = nullptr;
                    (void)pFillBrush->GetRealizedEffectsNoRef(&pFillEffects);
                    FLOAT opacity = 1.0f;
                    if (HasOnlyClipLayers() && ExtractSimpleOpacityFromEffect(pFillEffects, opacity))
                    {
                        WucPromotedLayerKind kind = WucPromotedLayerKind::None;
                        UINT srcW = 1, srcH = 1;
                        bool fHitTestVisible = true;
                        EnterCriticalSection(&spLayerState->cs);
                        kind = spLayerState->kind;
                        srcW = std::max<UINT>(1u, spLayerState->width);
                        srcH = std::max<UINT>(1u, spLayerState->height);
                        fHitTestVisible = spLayerState->fHitTestVisible;
                        LeaveCriticalSection(&spLayerState->cs);

                        if (kind != WucPromotedLayerKind::None)
                        {
                            CMatrix<CoordinateSpace::RealizationSampling, CoordinateSpace::Device> matBitmapToDevice;
                            pBmpBrush->GetBitmapToSampleSpaceTransform(
                                ReinterpretLocalRenderingAsBaseSampling(pContextState->WorldToDevice),
                                matBitmapToDevice);
                            D2D1_MATRIX_3X2_F bmpToDevice = MatrixToD2D(matBitmapToDevice);
                            FLOAT brushAlpha = std::max<FLOAT>(0.0f, std::min<FLOAT>(1.0f, pBmpBrush->GetOpacity()));

                            WucFramePromotedLayer frameLayer = {};
                            frameLayer.layerId = spLayerState->layerId;
                            frameLayer.spState = spLayerState;
                            frameLayer.worldToDevice = bmpToDevice;
                            frameLayer.sourceWidth = static_cast<FLOAT>(srcW);
                            frameLayer.sourceHeight = static_cast<FLOAT>(srcH);
                            frameLayer.opacity = opacity * brushAlpha;
                            frameLayer.fHitTestVisible = fHitTestVisible;
                            ComputePromotedClipAndBounds(
                                pContextState,
                                bmpToDevice,
                                frameLayer.sourceWidth,
                                frameLayer.sourceHeight,
                                frameLayer.fHasClip,
                                frameLayer.clipRect,
                                frameLayer.deviceBounds);

                            m_framePromotedLayers.push_back(std::move(frameLayer));
                            m_fContentDirtyThisFrame = true;

                            // Switch active D2D target to the premultiplied sandwich overlay so all
                            // subsequent WPF elements draw cleanly ABOVE this promoted WUC visual.
                            SwitchToOverlayTarget();
                            return S_OK;
                        }
                    }
                }
            }
        }
    }

    return CD3D12RenderTargetBase::DrawPath(pContextState, pBrushContext, pShape, pPen, pStrokeBrush, pFillBrush);
}

STDMETHODIMP CD3D12HwndRenderTarget::DrawBitmap(
    __inout_ecount(1) CContextState *pContextState,
    __inout_ecount(1) IWGXBitmapSource *pIBitmap,
    __inout_ecount_opt(1) IMILEffectList *pIEffect)
{
    if (pContextState && pIBitmap && m_wucHost.IsUsingWuc() && !m_wucHost.IsLegacyLayeredFallback())
    {
        auto spLayerState = CD3D12WucLayerRegistry::GetInstance().LookupByBitmapSource(pIBitmap);
        if (spLayerState)
        {
            if (pContextState->AliasedClip.IsEmptyClip())
            {
                return S_OK;
            }

            FLOAT opacity = 1.0f;
            if (HasOnlyClipLayers() && ExtractSimpleOpacityFromEffect(pIEffect, opacity))
            {
                WucPromotedLayerKind kind = WucPromotedLayerKind::None;
                UINT srcW = 1, srcH = 1;
                bool fHitTestVisible = true;
                EnterCriticalSection(&spLayerState->cs);
                kind = spLayerState->kind;
                srcW = std::max<UINT>(1u, spLayerState->width);
                srcH = std::max<UINT>(1u, spLayerState->height);
                fHitTestVisible = spLayerState->fHitTestVisible;
                LeaveCriticalSection(&spLayerState->cs);

                if (kind != WucPromotedLayerKind::None)
                {
                    D2D1_MATRIX_3X2_F worldToDevice = MatrixToD2D(pContextState->WorldToDevice);
                    WucFramePromotedLayer frameLayer = {};
                    frameLayer.layerId = spLayerState->layerId;
                    frameLayer.spState = spLayerState;
                    frameLayer.worldToDevice = worldToDevice;
                    frameLayer.sourceWidth = static_cast<FLOAT>(srcW);
                    frameLayer.sourceHeight = static_cast<FLOAT>(srcH);
                    frameLayer.opacity = opacity;
                    frameLayer.fHitTestVisible = fHitTestVisible;
                    ComputePromotedClipAndBounds(
                        pContextState,
                        worldToDevice,
                        frameLayer.sourceWidth,
                        frameLayer.sourceHeight,
                        frameLayer.fHasClip,
                        frameLayer.clipRect,
                        frameLayer.deviceBounds);

                    m_framePromotedLayers.push_back(std::move(frameLayer));
                    m_fContentDirtyThisFrame = true;

                    // Switch active D2D target to the premultiplied sandwich overlay so all
                    // subsequent WPF elements draw cleanly ABOVE this promoted WUC visual.
                    SwitchToOverlayTarget();
                    return S_OK;
                }
            }
        }
    }

    return CD3D12RenderTargetBase::DrawBitmap(pContextState, pIBitmap, pIEffect);
}

STDMETHODIMP CD3D12HwndRenderTarget::DrawVideo(
    __inout_ecount(1) CContextState *pContextState,
    __inout_ecount_opt(1) IAVSurfaceRenderer *pSurfaceRenderer,
    __inout_ecount_opt(1) IWGXBitmapSource *pIBitmapSource,
    __inout_ecount_opt(1) IMILEffectList *pIEffect)
{
    if (!pContextState)
    {
        return E_INVALIDARG;
    }

    if (pContextState->AliasedClip.IsEmptyClip())
    {
        return S_OK;
    }

    // Automatic WUC Stage 2 video promotion: promote unmasked, axis-aligned video frames to a
    // dedicated DWM composition swap chain (MPO-eligible) with zero-airspace WPF overlay support.
    D2D1_MATRIX_3X2_F worldToDevice = MatrixToD2D(pContextState->WorldToDevice);
    bool fAxisAligned =
        fabsf(worldToDevice._12) < 1e-4f &&
        fabsf(worldToDevice._21) < 1e-4f &&
        worldToDevice._11 > 0.0f &&
        worldToDevice._22 > 0.0f;

    FLOAT opacity = 1.0f;
    bool fCanPromoteVideo =
        IsWucVideoPromotionEnabled() &&
        m_wucHost.IsUsingWuc() &&
        !m_wucHost.IsLegacyLayeredFallback() &&
        !m_fOverlayDrawnThisFrame &&
        fAxisAligned &&
        HasOnlyClipLayers() &&
        ExtractSimpleOpacityFromEffect(pIEffect, opacity);

    if (fCanPromoteVideo)
    {
        // Zero-copy Media Foundation Direct Composition fast path: bind MF's windowless
        // DComp swapchain directly to a promoted WUC SpriteVisual (no BeginRender / TransferVideoFrame,
        // no WPF video swapchain copy, 0% steady-state WPF composition CPU, zero airspace).
        if (pIBitmapSource == nullptr && pSurfaceRenderer != nullptr)
        {
            ComPtr<ID3D12MediaEngineSurfaceRenderer> spMeRenderer;
            if (SUCCEEDED(pSurfaceRenderer->QueryInterface(
                    __uuidof(ID3D12MediaEngineSurfaceRenderer),
                    reinterpret_cast<void **>(spMeRenderer.GetAddressOf()))) &&
                spMeRenderer)
            {
                UINT natW = 0, natH = 0;
                if (SUCCEEDED(spMeRenderer->GetNaturalVideoDimensions(&natW, &natH)) &&
                    natW > 0 && natH > 0)
                {
                    LONG destWLong = lroundf(static_cast<FLOAT>(natW) * worldToDevice._11);
                    LONG destHLong = lroundf(static_cast<FLOAT>(natH) * worldToDevice._22);
                    UINT destW = (destWLong > 0) ? static_cast<UINT>(destWLong) : 1u;
                    UINT destH = (destHLong > 0) ? static_cast<UINT>(destHLong) : 1u;

                    UINT64 playerId = 0;
                    UINT64 surfaceVersion = 0;
                    UINT outNatW = 0, outNatH = 0;
                    HRESULT hrDcomp = spMeRenderer->AcquireDirectCompositionSurface(
                        destW,
                        destH,
                        &playerId,
                        &surfaceVersion,
                        &outNatW,
                        &outNatH);
                    if (hrDcomp == S_OK && outNatW > 0 && outNatH > 0)
                    {
                        WucFramePromotedVideo vid = {};
                        vid.slotIndex = static_cast<UINT32>(m_framePromotedVideos.size());
                        vid.worldToDevice = worldToDevice;
                        vid.sourceWidth = static_cast<FLOAT>(outNatW);
                        vid.sourceHeight = static_cast<FLOAT>(outNatH);
                        vid.opacity = opacity;
                        vid.fExternalDcompSurface = true;
                        vid.externalPlayerId = playerId;
                        vid.externalSurfaceVersion = surfaceVersion;
                        vid.spExternalHandleProvider = spMeRenderer;
                        ComputePromotedClipAndBounds(
                            pContextState,
                            worldToDevice,
                            vid.sourceWidth,
                            vid.sourceHeight,
                            vid.fHasClip,
                            vid.clipRect,
                            vid.deviceBounds);
                        m_framePromotedVideos.push_back(std::move(vid));
                        m_fContentDirtyThisFrame = true;
                        SwitchToOverlayTarget();
                        return S_OK;
                    }
                }
            }
        }

        HRESULT hr = S_OK;
        IWGXBitmapSource *pFrameBitmap = nullptr;
        bool fEndRenderRequired = false;
        IWGXBitmapSource *pSrc = pIBitmapSource;

        if (pSrc == nullptr && pSurfaceRenderer != nullptr)
        {
            hr = pSurfaceRenderer->BeginRender(nullptr, &pFrameBitmap);
            if (SUCCEEDED(hr))
            {
                fEndRenderRequired = true;
                pSrc = pFrameBitmap;
            }
        }

        bool fPromoted = false;
        if (SUCCEEDED(hr) && pSrc != nullptr)
        {
            hr = EnsureBeginDraw();
            if (SUCCEEDED(hr))
            {
                ComPtr<ID2D1Bitmap1> spVideoBmp;
                UINT w = 0, h = 0;
                hr = UploadVideoFrameToStreamingBitmap(pSrc, spVideoBmp, w, h);
                if (SUCCEEDED(hr) && spVideoBmp && w > 0 && h > 0)
                {
                    UINT32 slotIdx = static_cast<UINT32>(m_framePromotedVideos.size());
                    HRESULT hrVid = m_wucHost.PresentPromotedVideoSlot(
                        slotIdx,
                        m_spD2DContext.Get(),
                        spVideoBmp.Get(),
                        w,
                        h);
                    if (SUCCEEDED(hrVid))
                    {
                        WucFramePromotedVideo vid = {};
                        vid.slotIndex = slotIdx;
                        vid.worldToDevice = worldToDevice;
                        vid.sourceWidth = static_cast<FLOAT>(w);
                        vid.sourceHeight = static_cast<FLOAT>(h);
                        vid.opacity = opacity;
                        ComputePromotedClipAndBounds(
                            pContextState,
                            worldToDevice,
                            vid.sourceWidth,
                            vid.sourceHeight,
                            vid.fHasClip,
                            vid.clipRect,
                            vid.deviceBounds);
                        m_framePromotedVideos.push_back(vid);
                        m_fContentDirtyThisFrame = true;
                        SwitchToOverlayTarget();
                        fPromoted = true;
                    }
                    else
                    {
                        // Demote gracefully to inline D2D if composition video swapchain creation fails.
                        hr = DrawD2DBitmapInternal(pContextState, spVideoBmp.Get(), w, h, pIEffect);
                        if (spVideoBmp.Get() == m_spVideoStreamingBitmap.Get())
                        {
                            m_fVideoBitmapUsedSinceFlush = true;
                        }
                        if (fEndRenderRequired && m_spD2DContext)
                        {
                            m_spD2DContext->Flush();
                        }
                        fPromoted = true;
                    }
                }
                else if (hr == S_FALSE)
                {
                    hr = S_OK;
                    fPromoted = true;
                }
            }
        }

        if (fEndRenderRequired && pSurfaceRenderer != nullptr)
        {
            HRESULT hrEnd = pSurfaceRenderer->EndRender();
            if (SUCCEEDED(hr) && FAILED(hrEnd))
            {
                hr = hrEnd;
            }
        }
        ReleaseInterfaceNoNULL(pFrameBitmap);

        if (fPromoted)
        {
            return hr;
        }
    }

    return CD3D12RenderTargetBase::DrawVideo(pContextState, pSurfaceRenderer, pIBitmapSource, pIEffect);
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
        RestoreBackdropTarget();
        ReleaseOverlayRenderTarget();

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

    // When Stage 2 promoted WUC layers are present, request full-frame traversal so
    // backdrop/promoted/overlay sandwich painter's order stays 100% consistent.
    if (m_fWholeTargetInvalid || m_fHadPromotedLayersLastFrame || m_wucHost.HasActivePromotedLayers())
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
    // Flush whichever D2D target (backdrop or sandwich overlay) is active and restore backdrop target.
    HRESULT hr = FlushD2D();
    RestoreBackdropTarget();
    if (FAILED(hr))
    {
        return hr;
    }

    bool fHasOverlay = m_fOverlayDrawnThisFrame && m_spOverlayRenderTargetTex != nullptr;

    if (m_wucHost.IsInitialized() && m_spRenderTargetTex)
    {
        hr = m_wucHost.PresentStage2Frame(
            m_spRenderTargetTex.Get(),
            fHasOverlay ? m_spOverlayRenderTargetTex.Get() : nullptr,
            fHasOverlay,
            m_framePromotedLayers,
            m_framePromotedVideos,
            m_frameDirtyRects,
            m_fContentDirtyThisFrame,
            false);
        if (hr == DXGI_ERROR_DEVICE_REMOVED || hr == DXGI_ERROR_DEVICE_RESET)
        {
            CD3D12DeviceManager::GetInstance().RecoverFromDeviceLost();
            return WGXERR_DISPLAYSTATEINVALID;
        }
    }

    m_fHadPromotedLayersLastFrame = !m_framePromotedLayers.empty() || !m_framePromotedVideos.empty();
    m_framePromotedLayers.clear();
    m_framePromotedVideos.clear();
    m_frameDirtyRects.clear();
    m_fOverlayClearedThisFrame = false;
    m_fOverlayDrawnThisFrame = false;
    m_fContentDirtyThisFrame = false;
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
    *fCanAccelerateScroll = (m_spRenderTargetTex != nullptr) &&
                            !m_fHadPromotedLayersLastFrame &&
                            !m_wucHost.HasActivePromotedLayers();
    return S_OK;
}
