// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12DeviceManager.h"
#include "D3D12GeometryCache.h"
#include "D3D12Mesh3DPipeline.h"
#include "D3D12ShaderEffectPipeline.h"
#include "D3D12RenderTargetBase.h"
#include "D3D12BitmapRenderTarget.h"

using Microsoft::WRL::ComPtr;

namespace
{
    inline uint32_t FloatBits(float v)
    {
        if (v == 0.0f) v = 0.0f;
        uint32_t bits = 0;
        memcpy(&bits, &v, sizeof(bits));
        return bits;
    }

    inline uint64_t HashU32(uint64_t h, uint32_t v)
    {
        const BYTE *p = reinterpret_cast<const BYTE *>(&v);
        for (size_t i = 0; i < sizeof(v); ++i)
        {
            h ^= static_cast<uint64_t>(p[i]);
            h *= 1099511628211ULL;
        }
        return h;
    }

    inline bool ComputeRealizationTolerance(const D2D1_MATRIX_3X2_F &m, FLOAT &outTol, FLOAT &outMaxScale)
    {
        FLOAT sx = sqrtf(m._11 * m._11 + m._12 * m._12);
        FLOAT sy = sqrtf(m._21 * m._21 + m._22 * m._22);
        FLOAT maxScale = (sx > sy) ? sx : sy;
        if (!std::isfinite(maxScale) || maxScale < 0.05f || maxScale > 64.0f)
        {
            return false;
        }
        outMaxScale = maxScale;
        FLOAT desired = D2D1_DEFAULT_FLATTENING_TOLERANCE / maxScale;
        int exp = 0;
        frexpf(desired, &exp);
        outTol = ldexpf(0.5f, exp);
        if (outTol < 1e-4f) outTol = 1e-4f;
        return true;
    }

    // Decide whether a geometry is complex enough on HW D3D11On12 to overcome the
    // unbatched DrawGeometryRealization draw-call floor (~20-25 us/draw vs ~1.5-4 us
    // batched FillGeometry/DrawGeometry for small UI primitives).
    inline bool ShouldRealizeGeometry(
        const D3D12GeometryComplexity &c,
        FLOAT maxScale,
        bool fIsStroke,
        bool fIsDashed)
    {
        if (c.segmentCount < 8u)
        {
            return false;
        }

        FLOAT devExtent = c.localExtent * maxScale;
        if (!std::isfinite(devExtent))
        {
            return false;
        }

        if (!fIsStroke)
        {
            if (c.curveCount >= 8u)
            {
                return (devExtent >= 150.0f) || (c.segmentCount >= 192u);
            }
            return (devExtent >= 150.0f && c.segmentCount >= 64u) || (c.segmentCount >= 128u);
        }

        if (c.curveCount >= 8u)
        {
            return (devExtent >= 150.0f) || (c.curveCount >= 24u);
        }

        UINT32 smallThreshold = fIsDashed ? 128u : 192u;
        return (devExtent >= 150.0f && c.segmentCount >= 48u) || (c.segmentCount >= smallThreshold);
    }

    inline float Clamp01(float v)
    {
        if (!(v > 0.0f)) return 0.0f;
        if (v >= 1.0f) return 1.0f;
        return v;
    }

    // WPF MilColorF channels are linear scRGB; D2D B8G8R8A8_UNORM targets expect sRGB.
    inline float ScRgbToSRgbChannel(float c)
    {
        if (!(c > 0.0f)) return 0.0f;
        if (c >= 1.0f) return 1.0f;
        return (c <= 0.0031308f) ? (c * 12.92f) : (1.055f * powf(c, 1.0f / 2.4f) - 0.055f);
    }

    inline D2D1_POINT_2F SnapPointToWorldSpace(
        const MilPoint2F &pt,
        const D2D1_MATRIX_3X2_F *pWorldToDevice,
        const D2D1_MATRIX_3X2_F *pDeviceToWorld,
        CSnappingFrame *pSnapping)
    {
        if (!pSnapping || !pWorldToDevice || !pDeviceToWorld)
        {
            return D2D1::Point2F(pt.X, pt.Y);
        }

        MilPoint2F dev = {
            pt.X * pWorldToDevice->m11 + pt.Y * pWorldToDevice->m21 + pWorldToDevice->dx,
            pt.X * pWorldToDevice->m12 + pt.Y * pWorldToDevice->m22 + pWorldToDevice->dy
        };
        pSnapping->SnapPoint(dev);
        return D2D1::Point2F(
            dev.X * pDeviceToWorld->m11 + dev.Y * pDeviceToWorld->m21 + pDeviceToWorld->dx,
            dev.X * pDeviceToWorld->m12 + dev.Y * pDeviceToWorld->m22 + pDeviceToWorld->dy);
    }

    D2D1_EXTEND_MODE ToD2DGradientExtendMode(MilGradientWrapMode::Enum wrap)
    {
        switch (wrap)
        {
        case MilGradientWrapMode::Tile:   return D2D1_EXTEND_MODE_WRAP;
        case MilGradientWrapMode::Flip:   return D2D1_EXTEND_MODE_MIRROR;
        case MilGradientWrapMode::Extend:
        default:                          return D2D1_EXTEND_MODE_CLAMP;
        }
    }

    void ToD2DBitmapExtendModes(
        MilBitmapWrapMode::Enum wrap,
        D2D1_EXTEND_MODE &extendX,
        D2D1_EXTEND_MODE &extendY)
    {
        switch (wrap)
        {
        case MilBitmapWrapMode::Tile:
            extendX = D2D1_EXTEND_MODE_WRAP;
            extendY = D2D1_EXTEND_MODE_WRAP;
            break;
        case MilBitmapWrapMode::FlipX:
            extendX = D2D1_EXTEND_MODE_MIRROR;
            extendY = D2D1_EXTEND_MODE_WRAP;
            break;
        case MilBitmapWrapMode::FlipY:
            extendX = D2D1_EXTEND_MODE_WRAP;
            extendY = D2D1_EXTEND_MODE_MIRROR;
            break;
        case MilBitmapWrapMode::FlipXY:
            extendX = D2D1_EXTEND_MODE_MIRROR;
            extendY = D2D1_EXTEND_MODE_MIRROR;
            break;
        case MilBitmapWrapMode::Extend:
        case MilBitmapWrapMode::Border:
        default:
            extendX = D2D1_EXTEND_MODE_CLAMP;
            extendY = D2D1_EXTEND_MODE_CLAMP;
            break;
        }
    }

    D2D1_INTERPOLATION_MODE ToD2DInterpolationMode(MilBitmapInterpolationMode::Enum mode)
    {
        switch (mode)
        {
        case MilBitmapInterpolationMode::NearestNeighbor:
            return D2D1_INTERPOLATION_MODE_NEAREST_NEIGHBOR;
        case MilBitmapInterpolationMode::Fant:
            return D2D1_INTERPOLATION_MODE_HIGH_QUALITY_CUBIC;
        case MilBitmapInterpolationMode::TriLinear:
        case MilBitmapInterpolationMode::Anisotropic:
            return D2D1_INTERPOLATION_MODE_ANISOTROPIC;
        case MilBitmapInterpolationMode::Linear:
        default:
            return D2D1_INTERPOLATION_MODE_LINEAR;
        }
    }

    D2D1_BITMAP_INTERPOLATION_MODE ToD2DBrushInterpolationMode(MilBitmapInterpolationMode::Enum mode)
    {
        return (mode == MilBitmapInterpolationMode::NearestNeighbor)
            ? D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR
            : D2D1_BITMAP_INTERPOLATION_MODE_LINEAR;
    }

    bool InvertMatrix3x2(const D2D1_MATRIX_3X2_F &m, D2D1_MATRIX_3X2_F &inv)
    {
        double det = static_cast<double>(m._11) * m._22 - static_cast<double>(m._12) * m._21;
        if (fabs(det) < 1e-12)
        {
            return false;
        }
        double invDet = 1.0 / det;
        inv._11 = static_cast<FLOAT>( m._22 * invDet);
        inv._12 = static_cast<FLOAT>(-m._12 * invDet);
        inv._21 = static_cast<FLOAT>(-m._21 * invDet);
        inv._22 = static_cast<FLOAT>( m._11 * invDet);
        inv._31 = static_cast<FLOAT>((static_cast<double>(m._21) * m._32 - static_cast<double>(m._22) * m._31) * invDet);
        inv._32 = static_cast<FLOAT>((static_cast<double>(m._12) * m._31 - static_cast<double>(m._11) * m._32) * invDet);
        return true;
    }

    D2D1_MATRIX_3X2_F MultiplyMatrix3x2(const D2D1_MATRIX_3X2_F &a, const D2D1_MATRIX_3X2_F &b)
    {
        D2D1_MATRIX_3X2_F r;
        r._11 = a._11 * b._11 + a._12 * b._21;
        r._12 = a._11 * b._12 + a._12 * b._22;
        r._21 = a._21 * b._11 + a._22 * b._21;
        r._22 = a._21 * b._12 + a._22 * b._22;
        r._31 = a._31 * b._11 + a._32 * b._21 + b._31;
        r._32 = a._31 * b._12 + a._32 * b._22 + b._32;
        return r;
    }
}

CD3D12RenderTargetBase::CD3D12RenderTargetBase(DisplayId associatedDisplay)
    : CBaseRenderTarget()
    , m_associatedDisplay(associatedDisplay)
    , m_fHasAlpha(true)
    , m_fClearTypeHint(false)
    , m_fInDraw(false)
    , m_fStateValid(false)
    , m_fReturnTextureToPool(false)
    , m_fCommandListMode(false)
    , m_fCommandListClosed(false)
    , m_fCommandListRootClipPushed(false)
    , m_fHasRecordedContent(false)
    , m_ulSurfaceGeneration(0)
    , m_uEffectsComposedSinceFlush(0)
    , m_lastAAMode(D2D1_ANTIALIAS_MODE_PER_PRIMITIVE)
    , m_lastBlendMode(D2D1_PRIMITIVE_BLEND_SOURCE_OVER)
    , m_lastTextAAMode(D2D1_TEXT_ANTIALIAS_MODE_DEFAULT)
    , m_dpiX(96.0f)
    , m_dpiY(96.0f)
    , m_realizationClock(0)
    , m_fIn3D(false)
    , m_f3DCleared(false)
    , m_f3DHasContent(false)
    , m_f3DUseZBuffer(true)
    , m_f3DResolvedBoundInD2D(false)
    , m_fl3DClearZ(1.0f)
    , m_rc3DBounds{}
    , m_u3DDesiredSampleCount(4)
    , m_u3DSampleCount(0)
    , m_u3DTargetWidth(0)
    , m_u3DTargetHeight(0)
    , m_u3DBrushScratchWidth(0)
    , m_u3DBrushScratchHeight(0)
    , m_uVideoBmpWidth(0)
    , m_uVideoBmpHeight(0)
    , m_videoBmpAlphaMode(D2D1_ALPHA_MODE_PREMULTIPLIED)
    , m_fVideoBitmapUsedSinceFlush(false)
{
    m_fmtTarget = MilPixelFormat::PBGRA32bpp;
}

CD3D12RenderTargetBase::~CD3D12RenderTargetBase()
{
    ReleaseRenderTargetSurface();
}

D2D1_COLOR_F CD3D12RenderTargetBase::MilColorFToD2D(const MilColorF &c, float alphaScale)
{
    return D2D1::ColorF(
        ScRgbToSRgbChannel(c.r),
        ScRgbToSRgbChannel(c.g),
        ScRgbToSRgbChannel(c.b),
        Clamp01(c.a * alphaScale));
}

D2D1_MATRIX_3X2_F CD3D12RenderTargetBase::MatrixToD2D(const CBaseMatrix &m)
{
    return D2D1::Matrix3x2F(
        m.GetM11(), m.GetM12(),
        m.GetM21(), m.GetM22(),
        m.GetDx(),  m.GetDy());
}

HRESULT CD3D12RenderTargetBase::EnsureRenderTargetSurface(
    UINT width,
    UINT height,
    MilPixelFormat::Enum fmtTarget,
    bool fAllowAlpha)
{
    UINT safeW = std::max<UINT>(1u, width);
    UINT safeH = std::max<UINT>(1u, height);

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    if (m_spRenderTargetTex && m_spD2DContext && m_spTargetBitmap &&
        m_uWidth == safeW && m_uHeight == safeH &&
        m_fmtTarget == fmtTarget && m_fHasAlpha == fAllowAlpha &&
        m_ulSurfaceGeneration != 0 && m_ulSurfaceGeneration == mgr.GetDisplayUniqueness())
    {
        return S_OK;
    }

    ReleaseRenderTargetSurface();

    HRESULT hr = mgr.EnsureInitialized(GetWpfRenderBackend());
    if (FAILED(hr))
    {
        return hr;
    }

    ULONG texGen = 0;
    hr = mgr.AcquireRenderTargetTexture(safeW, safeH, m_spRenderTargetTex, texGen);
    if (FAILED(hr))
    {
        ReleaseRenderTargetSurface();
        return hr;
    }
    m_ulSurfaceGeneration = texGen;
    m_fReturnTextureToPool = true;

    ULONG ctxGen = 0;
    hr = mgr.AcquireD2DDeviceContext(m_spD2DContext, ctxGen);
    if (FAILED(hr) || ctxGen != texGen)
    {
        ReleaseRenderTargetSurface();
        return FAILED(hr) ? hr : WGXERR_DISPLAYSTATEINVALID;
    }

    // WPF passes coordinates already in target pixel space via WorldToDevice, so keep D2D at 96 DPI (1 DIP = 1 pixel).
    m_spD2DContext->SetDpi(96.0f, 96.0f);
    m_spD2DContext->SetUnitMode(D2D1_UNIT_MODE_PIXELS);

    ComPtr<IDXGISurface> spDxgiSurface;
    hr = m_spRenderTargetTex.As(&spDxgiSurface);
    if (FAILED(hr))
    {
        ReleaseRenderTargetSurface();
        return hr;
    }

    D2D1_BITMAP_PROPERTIES1 bmpProps = D2D1::BitmapProperties1(
        D2D1_BITMAP_OPTIONS_TARGET,
        D2D1::PixelFormat(
            DXGI_FORMAT_B8G8R8A8_UNORM,
            fAllowAlpha ? D2D1_ALPHA_MODE_PREMULTIPLIED : D2D1_ALPHA_MODE_IGNORE),
        96.0f,
        96.0f);

    hr = m_spD2DContext->CreateBitmapFromDxgiSurface(spDxgiSurface.Get(), &bmpProps, &m_spTargetBitmap);
    if (FAILED(hr))
    {
        ReleaseRenderTargetSurface();
        return hr;
    }

    m_spD2DContext.As(&m_spD2DContext1);
    m_spD2DContext.As(&m_spD2DContext4);
    m_spD2DContext.As(&m_spD2DContext7);
    m_spD2DContext->SetTarget(m_spTargetBitmap.Get());
    m_spD2DContext->CreateSolidColorBrush(D2D1::ColorF(0, 0, 0, 1), &m_spReusableSolidBrush);
    m_spD2DContext->CreateSolidColorBrush(D2D1::ColorF(0, 0, 0, 1), &m_spReusableStrokeSolidBrush);

    m_uWidth = safeW;
    m_uHeight = safeH;
    m_rcBounds = CMILSurfaceRect(0, 0, static_cast<INT>(safeW), static_cast<INT>(safeH), XYWH_Parameters);
    m_fmtTarget = fmtTarget;
    m_fHasAlpha = fAllowAlpha;
    m_fInDraw = false;
    m_fStateValid = false;
    m_fCommandListMode = false;
    m_fCommandListClosed = false;
    m_fCommandListRootClipPushed = false;
    m_fHasRecordedContent = false;
    m_layerStack.clear();

    return S_OK;
}

HRESULT CD3D12RenderTargetBase::EnsureCommandListTarget(
    UINT width,
    UINT height,
    MilPixelFormat::Enum fmtTarget,
    bool fAllowAlpha)
{
    UINT safeW = std::max<UINT>(1u, width);
    UINT safeH = std::max<UINT>(1u, height);

    ReleaseRenderTargetSurface();

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    HRESULT hr = mgr.EnsureInitialized(GetWpfRenderBackend());
    if (FAILED(hr))
    {
        return hr;
    }

    ULONG ctxGen = 0;
    hr = mgr.AcquireD2DDeviceContext(m_spD2DContext, ctxGen);
    if (FAILED(hr))
    {
        ReleaseRenderTargetSurface();
        return hr;
    }
    m_ulSurfaceGeneration = ctxGen;

    m_spD2DContext->SetDpi(96.0f, 96.0f);
    m_spD2DContext->SetUnitMode(D2D1_UNIT_MODE_PIXELS);

    hr = m_spD2DContext->CreateCommandList(&m_spCommandList);
    if (FAILED(hr))
    {
        ReleaseRenderTargetSurface();
        return hr;
    }

    m_spD2DContext.As(&m_spD2DContext1);
    m_spD2DContext.As(&m_spD2DContext4);
    m_spD2DContext.As(&m_spD2DContext7);
    m_spD2DContext->SetTarget(m_spCommandList.Get());

    m_uWidth = safeW;
    m_uHeight = safeH;
    m_rcBounds = CMILSurfaceRect(0, 0, static_cast<INT>(safeW), static_cast<INT>(safeH), XYWH_Parameters);
    m_fmtTarget = fmtTarget;
    m_fHasAlpha = fAllowAlpha;
    m_fInDraw = false;
    m_fStateValid = false;
    m_fCommandListMode = true;
    m_fCommandListClosed = false;
    m_fCommandListRootClipPushed = false;
    m_fHasRecordedContent = false;
    m_layerStack.clear();

    return S_OK;
}

HRESULT CD3D12RenderTargetBase::MaterializeCommandListToTexture()
{
    if (!m_fCommandListMode)
    {
        return S_OK;
    }

    if (!m_spD2DContext || !m_spCommandList)
    {
        return E_UNEXPECTED;
    }

    // Close the current command list cleanly before replaying it onto a GPU texture.
    HRESULT hr = FlushD2D();
    if (FAILED(hr))
    {
        return hr;
    }

    ComPtr<ID2D1CommandList> spRecorded = std::move(m_spCommandList);
    const bool fHadContent = m_fHasRecordedContent;

    m_spD2DContext->SetTarget(nullptr);
    m_fCommandListMode = false;
    m_fCommandListClosed = false;
    m_fCommandListRootClipPushed = false;

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ULONG texGen = 0;
    hr = mgr.AcquireRenderTargetTexture(m_uWidth, m_uHeight, m_spRenderTargetTex, texGen);
    if (FAILED(hr))
    {
        return hr;
    }
    if (texGen != m_ulSurfaceGeneration)
    {
        mgr.ReturnRenderTargetTexture(texGen, m_uWidth, m_uHeight, std::move(m_spRenderTargetTex));
        return WGXERR_DISPLAYSTATEINVALID;
    }
    m_fReturnTextureToPool = true;

    ComPtr<IDXGISurface> spDxgiSurface;
    hr = m_spRenderTargetTex.As(&spDxgiSurface);
    if (FAILED(hr))
    {
        return hr;
    }

    D2D1_BITMAP_PROPERTIES1 bmpProps = D2D1::BitmapProperties1(
        D2D1_BITMAP_OPTIONS_TARGET,
        D2D1::PixelFormat(
            DXGI_FORMAT_B8G8R8A8_UNORM,
            m_fHasAlpha ? D2D1_ALPHA_MODE_PREMULTIPLIED : D2D1_ALPHA_MODE_IGNORE),
        96.0f,
        96.0f);

    hr = m_spD2DContext->CreateBitmapFromDxgiSurface(spDxgiSurface.Get(), &bmpProps, &m_spTargetBitmap);
    if (FAILED(hr))
    {
        return hr;
    }

    m_spD2DContext->SetTarget(m_spTargetBitmap.Get());
    m_spD2DContext->CreateSolidColorBrush(D2D1::ColorF(0, 0, 0, 1), &m_spReusableSolidBrush);
    m_spD2DContext->CreateSolidColorBrush(D2D1::ColorF(0, 0, 0, 1), &m_spReusableStrokeSolidBrush);

    m_spD2DContext->BeginDraw();
    m_spD2DContext->Clear(D2D1::ColorF(0.0f, 0.0f, 0.0f, m_fHasAlpha ? 0.0f : 1.0f));
    if (fHadContent && spRecorded)
    {
        m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
        m_spD2DContext->DrawImage(spRecorded.Get());
    }
    hr = m_spD2DContext->EndDraw();
    m_fInDraw = false;
    m_fStateValid = false;

    if (SUCCEEDED(hr))
    {
        OnCommandListMaterialized(m_spRenderTargetTex.Get(), texGen);
    }

    return hr;
}

bool CD3D12RenderTargetBase::HasOnlyClipLayers() const
{
    for (const auto &entry : m_layerStack)
    {
        if (!entry.fIsClip)
        {
            return false;
        }
    }
    return true;
}

bool CD3D12RenderTargetBase::ComputeCombinedLayerClip(D2D1_RECT_F &outClip) const
{
    bool fHasAny = false;
    D2D1_RECT_F combined = {};
    for (const auto &entry : m_layerStack)
    {
        if (entry.fIsClip)
        {
            if (!fHasAny)
            {
                combined = entry.clipRect;
                fHasAny = true;
            }
            else
            {
                combined.left = std::max<FLOAT>(combined.left, entry.clipRect.left);
                combined.top = std::max<FLOAT>(combined.top, entry.clipRect.top);
                combined.right = std::min<FLOAT>(combined.right, entry.clipRect.right);
                combined.bottom = std::min<FLOAT>(combined.bottom, entry.clipRect.bottom);
                if (combined.right < combined.left) combined.right = combined.left;
                if (combined.bottom < combined.top) combined.bottom = combined.top;
            }
        }
    }
    if (fHasAny)
    {
        outClip = combined;
    }
    return fHasAny;
}

void CD3D12RenderTargetBase::PopTopLayerEntry()
{
    if (!m_layerStack.empty())
    {
        bool isClip = m_layerStack.back().fIsClip;
        m_layerStack.pop_back();
        if (m_spD2DContext)
        {
            if (isClip)
            {
                m_spD2DContext->PopAxisAlignedClip();
            }
            else
            {
                m_spD2DContext->PopLayer();
            }
        }
    }
}

void CD3D12RenderTargetBase::ReleaseRenderTargetSurface()
{
    if (m_spD2DContext)
    {
        if (m_fInDraw)
        {
            while (!m_layerStack.empty())
            {
                PopTopLayerEntry();
            }
            if (m_fCommandListRootClipPushed)
            {
                m_spD2DContext->PopAxisAlignedClip();
                m_fCommandListRootClipPushed = false;
            }
            m_spD2DContext->EndDraw();
            m_fInDraw = false;
        }
        if (m_fCommandListMode && m_spCommandList && !m_fCommandListClosed)
        {
            m_spCommandList->Close();
            m_fCommandListClosed = true;
        }
        m_spD2DContext->SetTarget(nullptr);
    }

    Release3DSurfaces();
    m_spVideoStreamingBitmap.Reset();
    m_uVideoBmpWidth = 0;
    m_uVideoBmpHeight = 0;
    m_fVideoBitmapUsedSinceFlush = false;
    m_shaderEffectOutputPool.clear();
    m_spDropShadowEffect.Reset();
    m_spBoxBlurVEffect.Reset();
    m_spBoxBlurHEffect.Reset();
    m_spGaussianBlurEffect.Reset();
    m_solidBrushCache.clear();
    m_fillRealizationCache.clear();
    m_strokeRealizationCache.clear();
    m_gradientCache.clear();
    m_fontFaceCache.clear();
    m_bitmapCache.clear();
    m_spColorGlyphBrush.Reset();
    m_spReusableStrokeSolidBrush.Reset();
    m_spReusableSolidBrush.Reset();
    m_spCommandList.Reset();
    m_spTargetBitmap.Reset();
    m_spDWriteFactory4.Reset();
    m_spD2DContext7.Reset();
    m_spD2DContext4.Reset();
    m_spD2DContext1.Reset();
    if (m_spD2DContext)
    {
        CD3D12DeviceManager::GetInstance().ReleaseD2DDeviceContext(
            m_ulSurfaceGeneration,
            std::move(m_spD2DContext));
    }
    if (m_fReturnTextureToPool && m_spRenderTargetTex)
    {
        CD3D12DeviceManager::GetInstance().ReturnRenderTargetTexture(
            m_ulSurfaceGeneration,
            m_uWidth,
            m_uHeight,
            std::move(m_spRenderTargetTex));
    }
    else
    {
        m_spRenderTargetTex.Reset();
    }
    m_fReturnTextureToPool = false;
    m_fCommandListMode = false;
    m_fCommandListClosed = false;
    m_fCommandListRootClipPushed = false;
    m_fHasRecordedContent = false;
    m_ulSurfaceGeneration = 0;
    m_uEffectsComposedSinceFlush = 0;
    m_layerStack.clear();
    m_fStateValid = false;
    m_fInDraw = false;
}

HRESULT CD3D12RenderTargetBase::EnsureBeginDraw()
{
    if (m_ulSurfaceGeneration != 0 &&
        m_ulSurfaceGeneration != CD3D12DeviceManager::GetInstance().GetDisplayUniqueness())
    {
        HRESULT hrRecreate = m_fCommandListMode
            ? EnsureCommandListTarget(m_uWidth, m_uHeight, m_fmtTarget, m_fHasAlpha)
            : EnsureRenderTargetSurface(m_uWidth, m_uHeight, m_fmtTarget, m_fHasAlpha);
        if (FAILED(hrRecreate))
        {
            return hrRecreate;
        }
    }

    if (m_fCommandListMode)
    {
        if (!m_spD2DContext || !m_spCommandList)
        {
            return E_UNEXPECTED;
        }

        if (m_fCommandListClosed)
        {
            // Additional draw arrived after Close(); promote to a pooled texture target.
            HRESULT hrMat = MaterializeCommandListToTexture();
            if (FAILED(hrMat))
            {
                return hrMat;
            }
        }
        else
        {
            if (!m_fInDraw)
            {
                m_spD2DContext->BeginDraw();
                m_spD2DContext->PushAxisAlignedClip(
                    D2D1::RectF(0.0f, 0.0f, static_cast<FLOAT>(m_uWidth), static_cast<FLOAT>(m_uHeight)),
                    D2D1_ANTIALIAS_MODE_ALIASED);
                m_fCommandListRootClipPushed = true;
                m_fInDraw = true;
                m_fStateValid = false;
            }
            return S_OK;
        }
    }

    if (!m_spD2DContext || !m_spTargetBitmap)
    {
        return E_UNEXPECTED;
    }

    if (!m_fInDraw)
    {
        m_spD2DContext->BeginDraw();
        m_fInDraw = true;
        m_fStateValid = false;
    }

    return S_OK;
}

HRESULT CD3D12RenderTargetBase::FlushD2D()
{
    if (!m_spD2DContext)
    {
        return S_OK;
    }

    if (m_fCommandListMode)
    {
        if (!m_spCommandList || m_fCommandListClosed)
        {
            return S_OK;
        }

        HRESULT hr = S_OK;
        if (m_fInDraw)
        {
            while (!m_layerStack.empty())
            {
                PopTopLayerEntry();
            }
            if (m_fCommandListRootClipPushed)
            {
                m_spD2DContext->PopAxisAlignedClip();
                m_fCommandListRootClipPushed = false;
            }
            hr = m_spD2DContext->EndDraw();
            m_fInDraw = false;
            m_fStateValid = false;
        }
        else
        {
            // Empty intermediate: ensure BeginDraw/EndDraw pair before Close().
            m_spD2DContext->BeginDraw();
            hr = m_spD2DContext->EndDraw();
        }

        if (SUCCEEDED(hr))
        {
            hr = m_spCommandList->Close();
        }
        m_fCommandListClosed = true;
        return hr;
    }

    if (!m_fInDraw)
    {
        return S_OK;
    }

    while (!m_layerStack.empty())
    {
        PopTopLayerEntry();
    }

    HRESULT hr = m_spD2DContext->EndDraw();
    m_fInDraw = false;
    m_fStateValid = false;
    m_f3DResolvedBoundInD2D = false;
    m_fVideoBitmapUsedSinceFlush = false;

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    if (m_uEffectsComposedSinceFlush > 0 || mgr.IsWarp())
    {
        m_uEffectsComposedSinceFlush = 0;
        if (ComPtr<ID3D11DeviceContext> spD3D11Ctx = mgr.GetD3D11Context())
        {
            spD3D11Ctx->Flush();
        }
        mgr.ThrottleInFlightGpuWork(mgr.IsWarp() ? 1u : 2u);
    }

    if (hr == D2DERR_RECREATE_TARGET)
    {
        mgr.RecoverFromDeviceLost();
        hr = WGXERR_DISPLAYSTATEINVALID;
    }

    return hr;
}

void CD3D12RenderTargetBase::MaybeFlushEffectsBatch(bool fHasPooledInputTexture)
{
    ++m_uEffectsComposedSinceFlush;
    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();

    // Command-list-coalesced effects hold no intermediate ID3D11Texture2D pool surfaces,
    // so on hardware D3D12 we let all effects batch into a single frame submission
    // (end-of-frame FlushD2D still caps in-flight GPU frames).
    if (!fHasPooledInputTexture && !mgr.IsWarp())
    {
        return;
    }

    // Periodically flush D2D + D3D11On12 and throttle in-flight D3D12 command lists so
    // queued ID2D1Bitmap1 references on intermediate effect textures drop back to refcount == 1
    // for immediate pool reuse, and D2D/WARP12 reclaim internal effect scratch surfaces promptly
    // even in uncapped RenderTargetBitmap.Render() loops.
    constexpr UINT kEffectsPerFlush = 8u;
    if (m_uEffectsComposedSinceFlush >= kEffectsPerFlush && m_spD2DContext && m_fInDraw)
    {
        m_spD2DContext->Flush();
        if (ComPtr<ID3D11DeviceContext> spD3D11Ctx = mgr.GetD3D11Context())
        {
            spD3D11Ctx->Flush();
        }
        mgr.ThrottleInFlightGpuWork(mgr.IsWarp() ? 1u : 2u);
        m_uEffectsComposedSinceFlush = 0;
    }
}

bool CD3D12RenderTargetBase::PushContextClip(const CAliasedClip &aliasedClip)
{
    if (aliasedClip.IsNullClip())
    {
        return false;
    }

    CMilRectF rcClip;
    aliasedClip.GetAsCMilRectF(&rcClip);

    // WPF sets AliasedClip to the full render-target bounds on every draw call.
    // Pushing/popping a redundant full-target PushAxisAlignedClip flushes Direct2D's
    // primitive batch on every single DrawPath/DrawGlyphs call, defeating D2D batching.
    // Note: ID2D1CommandList targets report GetPixelSize() == {0,0}, so use m_uWidth/m_uHeight.
    D2D1_SIZE_U targetSize = m_fCommandListMode
        ? D2D1::SizeU(m_uWidth, m_uHeight)
        : m_spD2DContext->GetPixelSize();
    if (rcClip.left <= 0.0f &&
        rcClip.top <= 0.0f &&
        rcClip.right >= static_cast<FLOAT>(targetSize.width) &&
        rcClip.bottom >= static_cast<FLOAT>(targetSize.height))
    {
        return false;
    }

    m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
    m_spD2DContext->PushAxisAlignedClip(
        D2D1::RectF(rcClip.left, rcClip.top, rcClip.right, rcClip.bottom),
        D2D1_ANTIALIAS_MODE_ALIASED);
    return true;
}

void CD3D12RenderTargetBase::PopContextClip(bool fPushed)
{
    if (fPushed)
    {
        m_spD2DContext->PopAxisAlignedClip();
    }
}

void CD3D12RenderTargetBase::ApplyRenderState(const CContextState *pContextState)
{
    D2D1_ANTIALIAS_MODE aaMode = D2D1_ANTIALIAS_MODE_PER_PRIMITIVE;
    D2D1_PRIMITIVE_BLEND blend = D2D1_PRIMITIVE_BLEND_SOURCE_OVER;

    if (pContextState && pContextState->RenderState)
    {
        const CRenderState *rs = pContextState->RenderState;
        aaMode = (rs->AntiAliasMode == MilAntiAliasMode::None)
            ? D2D1_ANTIALIAS_MODE_ALIASED
            : D2D1_ANTIALIAS_MODE_PER_PRIMITIVE;
        blend = (rs->CompositingMode == MilCompositingMode::SourceCopy)
            ? D2D1_PRIMITIVE_BLEND_COPY
            : D2D1_PRIMITIVE_BLEND_SOURCE_OVER;
    }

    if (!m_fStateValid || aaMode != m_lastAAMode)
    {
        m_spD2DContext->SetAntialiasMode(aaMode);
        m_lastAAMode = aaMode;
    }
    if (!m_fStateValid || blend != m_lastBlendMode)
    {
        m_spD2DContext->SetPrimitiveBlend(blend);
        m_lastBlendMode = blend;
    }
    if (!m_fStateValid)
    {
        m_lastTextAAMode = static_cast<D2D1_TEXT_ANTIALIAS_MODE>(-1);
        m_fStateValid = true;
    }
}

STDMETHODIMP CD3D12RenderTargetBase::Clear(
    __in_ecount_opt(1) const MilColorF *pColor,
    __in_ecount_opt(1) const CAliasedClip *pAliasedClip)
{
    if (!pColor)
    {
        return S_OK;
    }

    if (pAliasedClip && pAliasedClip->IsEmptyClip())
    {
        return S_OK;
    }

    D2D1_COLOR_F clearColor = MilColorFToD2D(*pColor);
    if (!HasAlpha())
    {
        clearColor.a = 1.0f;
    }

    if (m_fCommandListMode)
    {
        // An unclipped ID2D1DeviceContext::Clear() on an ID2D1CommandList produces infinite
        // bounds. Skip redundant initial transparent clears and emulate non-empty clears via
        // a bounded PRIMITIVE_BLEND_COPY rectangle over [0, 0, m_uWidth, m_uHeight].
        if (!m_fHasRecordedContent &&
            clearColor.a == 0.0f &&
            clearColor.r == 0.0f &&
            clearColor.g == 0.0f &&
            clearColor.b == 0.0f)
        {
            return S_OK;
        }

        HRESULT hr = EnsureBeginDraw();
        if (FAILED(hr))
        {
            return hr;
        }

        if (m_fCommandListMode)
        {
            bool fClipPushed = false;
            if (pAliasedClip && !pAliasedClip->IsNullClip())
            {
                fClipPushed = PushContextClip(*pAliasedClip);
            }

            ComPtr<ID2D1Brush> spClearBrush;
            hr = GetOrCreateSolidBrush(clearColor, spClearBrush);
            if (SUCCEEDED(hr) && spClearBrush)
            {
                m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
                m_spD2DContext->SetPrimitiveBlend(D2D1_PRIMITIVE_BLEND_COPY);
                m_lastBlendMode = D2D1_PRIMITIVE_BLEND_COPY;
                m_fStateValid = false;
                m_spD2DContext->FillRectangle(
                    D2D1::RectF(0.0f, 0.0f, static_cast<FLOAT>(m_uWidth), static_cast<FLOAT>(m_uHeight)),
                    spClearBrush.Get());
            }

            PopContextClip(fClipPushed);
            OnContentModified();
            return hr;
        }
    }

    HRESULT hr = EnsureBeginDraw();
    if (FAILED(hr))
    {
        return hr;
    }

    bool fClipPushed = false;
    if (pAliasedClip && !pAliasedClip->IsNullClip())
    {
        fClipPushed = PushContextClip(*pAliasedClip);
    }

    m_spD2DContext->Clear(clearColor);

    PopContextClip(fClipPushed);
    OnContentModified();
    return S_OK;
}

void CD3D12RenderTargetBase::Release3DSurfaces()
{
    m_sp3DResolvedD2DBitmap.Reset();
    m_sp3DDepthDsv.Reset();
    m_sp3DDepthTex.Reset();
    m_sp3DColorRtv.Reset();
    m_sp3DMsaaColorTex.Reset();
    m_sp3DResolvedColorTex.Reset();
    m_sp3DBrushScratchTex.Reset();
    m_u3DSampleCount = 0;
    m_u3DTargetWidth = 0;
    m_u3DTargetHeight = 0;
    m_u3DBrushScratchWidth = 0;
    m_u3DBrushScratchHeight = 0;
    m_f3DResolvedBoundInD2D = false;
    m_fIn3D = false;
    m_f3DCleared = false;
    m_f3DHasContent = false;
}

HRESULT CD3D12RenderTargetBase::Ensure3DSurfaces(UINT desiredSamples)
{
    if (m_uWidth == 0 || m_uHeight == 0 || !m_spD2DContext)
    {
        return E_UNEXPECTED;
    }

    ComPtr<ID3D11Device> spD3D11 = CD3D12DeviceManager::GetInstance().GetD3D11Device();
    if (!spD3D11)
    {
        return E_UNEXPECTED;
    }

    UINT sampleCount = 1u;
    if (desiredSamples > 1u)
    {
        static const UINT kCandidates[] = { 4u, 2u };
        for (UINT cand : kCandidates)
        {
            if (cand > desiredSamples) continue;
            UINT qColor = 0, qDepth = 0;
            if (SUCCEEDED(spD3D11->CheckMultisampleQualityLevels(DXGI_FORMAT_B8G8R8A8_UNORM, cand, &qColor)) &&
                qColor > 0 &&
                SUCCEEDED(spD3D11->CheckMultisampleQualityLevels(DXGI_FORMAT_D24_UNORM_S8_UINT, cand, &qDepth)) &&
                qDepth > 0)
            {
                sampleCount = cand;
                break;
            }
        }
    }

    if (m_sp3DResolvedColorTex &&
        m_sp3DColorRtv &&
        m_sp3DDepthDsv &&
        m_sp3DResolvedD2DBitmap &&
        m_u3DTargetWidth == m_uWidth &&
        m_u3DTargetHeight == m_uHeight &&
        m_u3DSampleCount == sampleCount)
    {
        return S_OK;
    }

    if (m_f3DResolvedBoundInD2D && m_spD2DContext && m_fInDraw)
    {
        m_spD2DContext->Flush();
        m_f3DResolvedBoundInD2D = false;
    }

    m_sp3DResolvedD2DBitmap.Reset();
    m_sp3DDepthDsv.Reset();
    m_sp3DDepthTex.Reset();
    m_sp3DColorRtv.Reset();
    m_sp3DMsaaColorTex.Reset();
    m_sp3DResolvedColorTex.Reset();
    m_u3DSampleCount = 0;
    m_u3DTargetWidth = 0;
    m_u3DTargetHeight = 0;

    // 1x resolved BGRA8 color texture (bound as D2D bitmap for compositing onto m_spD2DContext)
    D3D11_TEXTURE2D_DESC resolvedDesc = {};
    resolvedDesc.Width = m_uWidth;
    resolvedDesc.Height = m_uHeight;
    resolvedDesc.MipLevels = 1;
    resolvedDesc.ArraySize = 1;
    resolvedDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    resolvedDesc.SampleDesc.Count = 1;
    resolvedDesc.SampleDesc.Quality = 0;
    resolvedDesc.Usage = D3D11_USAGE_DEFAULT;
    resolvedDesc.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;

    HRESULT hr = spD3D11->CreateTexture2D(&resolvedDesc, nullptr, &m_sp3DResolvedColorTex);
    if (FAILED(hr))
    {
        return hr;
    }

    ComPtr<IDXGISurface> spDxgiSurface;
    hr = m_sp3DResolvedColorTex.As(&spDxgiSurface);
    if (SUCCEEDED(hr))
    {
        D2D1_BITMAP_PROPERTIES1 bmpProps = D2D1::BitmapProperties1(
            D2D1_BITMAP_OPTIONS_NONE,
            D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED),
            96.0f,
            96.0f);
        hr = m_spD2DContext->CreateBitmapFromDxgiSurface(
            spDxgiSurface.Get(), &bmpProps, &m_sp3DResolvedD2DBitmap);
    }

    if (SUCCEEDED(hr))
    {
        if (sampleCount > 1u)
        {
            D3D11_TEXTURE2D_DESC msaaDesc = resolvedDesc;
            msaaDesc.SampleDesc.Count = sampleCount;
            msaaDesc.BindFlags = D3D11_BIND_RENDER_TARGET;
            hr = spD3D11->CreateTexture2D(&msaaDesc, nullptr, &m_sp3DMsaaColorTex);
            if (SUCCEEDED(hr))
            {
                hr = spD3D11->CreateRenderTargetView(m_sp3DMsaaColorTex.Get(), nullptr, &m_sp3DColorRtv);
            }
        }
        else
        {
            hr = spD3D11->CreateRenderTargetView(m_sp3DResolvedColorTex.Get(), nullptr, &m_sp3DColorRtv);
        }
    }

    if (SUCCEEDED(hr))
    {
        D3D11_TEXTURE2D_DESC depthDesc = {};
        depthDesc.Width = m_uWidth;
        depthDesc.Height = m_uHeight;
        depthDesc.MipLevels = 1;
        depthDesc.ArraySize = 1;
        depthDesc.Format = DXGI_FORMAT_D24_UNORM_S8_UINT;
        depthDesc.SampleDesc.Count = sampleCount;
        depthDesc.SampleDesc.Quality = 0;
        depthDesc.Usage = D3D11_USAGE_DEFAULT;
        depthDesc.BindFlags = D3D11_BIND_DEPTH_STENCIL;
        hr = spD3D11->CreateTexture2D(&depthDesc, nullptr, &m_sp3DDepthTex);
        if (SUCCEEDED(hr))
        {
            hr = spD3D11->CreateDepthStencilView(m_sp3DDepthTex.Get(), nullptr, &m_sp3DDepthDsv);
        }
    }

    if (FAILED(hr))
    {
        m_sp3DResolvedD2DBitmap.Reset();
        m_sp3DDepthDsv.Reset();
        m_sp3DDepthTex.Reset();
        m_sp3DColorRtv.Reset();
        m_sp3DMsaaColorTex.Reset();
        m_sp3DResolvedColorTex.Reset();
        return hr;
    }

    m_u3DSampleCount = sampleCount;
    m_u3DTargetWidth = m_uWidth;
    m_u3DTargetHeight = m_uHeight;
    return S_OK;
}

HRESULT CD3D12RenderTargetBase::RasterizeBrushToD3D11Texture(
    CMILBrush *pMilBrush,
    CContextState *pContextState,
    UINT width,
    UINT height,
    ComPtr<ID3D11Texture2D> &spOutTex)
{
    spOutTex.Reset();
    if (!pMilBrush || !m_spD2DContext || width == 0 || height == 0)
    {
        return E_INVALIDARG;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<ID3D11Device> spD3D11 = mgr.GetD3D11Device();
    if (!spD3D11)
    {
        return E_UNEXPECTED;
    }

    if (!m_sp3DBrushScratchTex ||
        m_u3DBrushScratchWidth != width ||
        m_u3DBrushScratchHeight != height)
    {
        m_sp3DBrushScratchTex.Reset();
        D3D11_TEXTURE2D_DESC td = {};
        td.Width = width;
        td.Height = height;
        td.MipLevels = 1;
        td.ArraySize = 1;
        td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        td.SampleDesc.Count = 1;
        td.Usage = D3D11_USAGE_DEFAULT;
        td.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        HRESULT hrTex = spD3D11->CreateTexture2D(&td, nullptr, &m_sp3DBrushScratchTex);
        if (FAILED(hrTex))
        {
            return hrTex;
        }
        m_u3DBrushScratchWidth = width;
        m_u3DBrushScratchHeight = height;
    }

    // Create the D2D brush on m_spD2DContext (device-level resource shared across contexts on same ID2D1Device)
    ComPtr<ID2D1Brush> spD2DBrush;
    HRESULT hr = CreateD2DBrushFromMILBrush(
        pMilBrush,
        pContextState,
        D2D1::Matrix3x2F::Identity(),
        spD2DBrush,
        false,
        false);
    if (FAILED(hr) || !spD2DBrush)
    {
        return hr;
    }

    // Acquire a pooled D2D context so we never disturb m_spD2DContext's active BeginDraw/BeginLayer stack
    ComPtr<ID2D1DeviceContext> spTempCtx;
    ULONG tempGen = 0;
    hr = mgr.AcquireD2DDeviceContext(spTempCtx, tempGen);
    if (FAILED(hr) || !spTempCtx)
    {
        return FAILED(hr) ? hr : E_FAIL;
    }

    ComPtr<IDXGISurface> spSurf;
    ComPtr<ID2D1Bitmap1> spTargetBmp;
    hr = m_sp3DBrushScratchTex.As(&spSurf);
    if (SUCCEEDED(hr))
    {
        D2D1_BITMAP_PROPERTIES1 props = D2D1::BitmapProperties1(
            D2D1_BITMAP_OPTIONS_TARGET,
            D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED),
            96.0f,
            96.0f);
        hr = spTempCtx->CreateBitmapFromDxgiSurface(spSurf.Get(), &props, &spTargetBmp);
    }

    if (SUCCEEDED(hr) && spTargetBmp)
    {
        spTempCtx->SetTarget(spTargetBmp.Get());
        spTempCtx->BeginDraw();
        spTempCtx->Clear(D2D1::ColorF(0.0f, 0.0f, 0.0f, 0.0f));
        spTempCtx->SetTransform(D2D1::Matrix3x2F::Scale(
            static_cast<FLOAT>(width),
            static_cast<FLOAT>(height)));
        spTempCtx->FillRectangle(D2D1::RectF(0.0f, 0.0f, 1.0f, 1.0f), spD2DBrush.Get());
        hr = spTempCtx->EndDraw();
        spTempCtx->SetTarget(nullptr);
    }

    mgr.ReleaseD2DDeviceContext(tempGen, std::move(spTempCtx));

    if (SUCCEEDED(hr))
    {
        spOutTex = m_sp3DBrushScratchTex;
    }
    return hr;
}

STDMETHODIMP CD3D12RenderTargetBase::Begin3D(
    __in_ecount(1) MilRectF const &rcBounds,
    MilAntiAliasMode::Enum AntiAliasMode,
    bool fUseZBuffer,
    FLOAT rZ)
{
    if (m_fCommandListMode)
    {
        HRESULT hrMat = MaterializeCommandListToTexture();
        if (FAILED(hrMat))
        {
            return hrMat;
        }
    }

    LONG left   = static_cast<LONG>(floorf(rcBounds.left));
    LONG top    = static_cast<LONG>(floorf(rcBounds.top));
    LONG right  = static_cast<LONG>(ceilf(rcBounds.right));
    LONG bottom = static_cast<LONG>(ceilf(rcBounds.bottom));

    if (left < 0) left = 0;
    if (top < 0) top = 0;
    if (right > static_cast<LONG>(m_uWidth)) right = static_cast<LONG>(m_uWidth);
    if (bottom > static_cast<LONG>(m_uHeight)) bottom = static_cast<LONG>(m_uHeight);

    m_fIn3D = true;
    m_f3DCleared = false;
    m_f3DHasContent = false;
    m_f3DUseZBuffer = fUseZBuffer;
    m_fl3DClearZ = rZ;
    m_rc3DBounds = { left, top, right, bottom };
    m_u3DDesiredSampleCount = (AntiAliasMode == MilAntiAliasMode::None) ? 1u : 4u;
    return S_OK;
}

STDMETHODIMP CD3D12RenderTargetBase::End3D()
{
    if (!m_fIn3D)
    {
        return S_OK;
    }
    m_fIn3D = false;

    if (!m_f3DHasContent || !m_sp3DResolvedD2DBitmap ||
        m_rc3DBounds.left >= m_rc3DBounds.right ||
        m_rc3DBounds.top >= m_rc3DBounds.bottom)
    {
        return S_OK;
    }

    CD3D12Mesh3DPipeline *pPipeline = CD3D12DeviceManager::GetInstance().GetMesh3DPipeline();
    if (m_u3DSampleCount > 1u && m_sp3DMsaaColorTex && m_sp3DResolvedColorTex && pPipeline)
    {
        pPipeline->ResolveMsaaToResolved(m_sp3DResolvedColorTex.Get(), m_sp3DMsaaColorTex.Get());
    }

    HRESULT hr = EnsureBeginDraw();
    if (FAILED(hr))
    {
        return hr;
    }

    // Composite premultiplied 3D buffer onto m_spD2DContext inside any active BeginLayer clip/opacity
    m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
    m_spD2DContext->SetAntialiasMode(D2D1_ANTIALIAS_MODE_ALIASED);
    m_spD2DContext->SetPrimitiveBlend(D2D1_PRIMITIVE_BLEND_SOURCE_OVER);
    m_fStateValid = false;

    const D2D1_RECT_F rc = D2D1::RectF(
        static_cast<FLOAT>(m_rc3DBounds.left),
        static_cast<FLOAT>(m_rc3DBounds.top),
        static_cast<FLOAT>(m_rc3DBounds.right),
        static_cast<FLOAT>(m_rc3DBounds.bottom));

    m_spD2DContext->DrawBitmap(
        m_sp3DResolvedD2DBitmap.Get(),
        &rc,
        1.0f,
        D2D1_INTERPOLATION_MODE_NEAREST_NEIGHBOR,
        &rc,
        nullptr);

    m_f3DResolvedBoundInD2D = true;
    OnContentModified();
    return S_OK;
}

HRESULT CD3D12RenderTargetBase::CreateD2DPathGeometry(
    const IShapeData *pShape,
    ComPtr<ID2D1PathGeometry> &spGeometry,
    const D2D1_MATRIX_3X2_F *pWorldToDevice,
    const D2D1_MATRIX_3X2_F *pDeviceToWorld,
    CSnappingFrame *pSnapping,
    D3D12GeometryComplexity *pOutComplexity)
{
    return CD3D12GeometryCache::GetInstance().GetOrCreateFromShapeData(
        pShape,
        pWorldToDevice,
        pDeviceToWorld,
        pSnapping,
        spGeometry,
        pOutComplexity);
}

HRESULT CD3D12RenderTargetBase::CreateD2DStrokeStyle(
    const CPlainPen *pPen,
    ComPtr<ID2D1StrokeStyle> &spStrokeStyle)
{
    return CD3D12GeometryCache::GetInstance().GetOrCreateStrokeStyle(pPen, spStrokeStyle);
}

HRESULT CD3D12RenderTargetBase::GetOrCreateFontFace(
    IDWriteFont *pFont,
    ComPtr<IDWriteFontFace> &spOutFontFace)
{
    if (!pFont)
    {
        return E_INVALIDARG;
    }

    for (size_t i = 0; i < m_fontFaceCache.size(); ++i)
    {
        if (m_fontFaceCache[i].pKey == pFont)
        {
            spOutFontFace = m_fontFaceCache[i].spFontFace;
            return S_OK;
        }
    }

    HRESULT hr = pFont->CreateFontFace(&spOutFontFace);
    if (FAILED(hr))
    {
        return hr;
    }

    if (m_fontFaceCache.size() >= 64)
    {
        m_fontFaceCache.erase(m_fontFaceCache.begin());
    }
    m_fontFaceCache.push_back({ pFont, pFont, spOutFontFace });
    return S_OK;
}

HRESULT CD3D12RenderTargetBase::GetOrCreateFilledRealization(
    ID2D1PathGeometry *pGeom,
    FLOAT flatteningTolerance,
    bool fAliased,
    ComPtr<ID2D1GeometryRealization> &spOutRealization)
{
    if (!m_spD2DContext1 || !pGeom)
    {
        return E_NOINTERFACE;
    }

    static const size_t kMaxFillRealizations = 8192;
    FillRealizationKey key = { pGeom, FloatBits(flatteningTolerance), fAliased };
    auto it = m_fillRealizationCache.find(key);
    if (it != m_fillRealizationCache.end())
    {
        it->second.lastUsed = ++m_realizationClock;
        if (it->second.hitCount < UINT32_MAX)
        {
            ++it->second.hitCount;
        }
        if (it->second.spRealization)
        {
            spOutRealization = it->second.spRealization;
            return S_OK;
        }
        if (it->second.creationFailed)
        {
            return S_FALSE;
        }

        HRESULT hr = m_spD2DContext1->CreateFilledGeometryRealization(
            pGeom,
            flatteningTolerance,
            &it->second.spRealization);
        if (FAILED(hr))
        {
            it->second.creationFailed = true;
            return hr;
        }
        spOutRealization = it->second.spRealization;
        return S_OK;
    }

    // First draw of this geometry/tolerance: record a reuse marker without paying
    // realization creation cost so transient/morphing paths stay on the direct path.
    if (m_fillRealizationCache.size() >= kMaxFillRealizations)
    {
        size_t evictCount = std::max<size_t>(1u, m_fillRealizationCache.size() / 4u);
        std::vector<std::pair<uint64_t, decltype(m_fillRealizationCache)::iterator>> entries;
        entries.reserve(m_fillRealizationCache.size());
        for (auto eit = m_fillRealizationCache.begin(); eit != m_fillRealizationCache.end(); ++eit)
        {
            entries.emplace_back(eit->second.lastUsed, eit);
        }
        auto split = entries.begin() + evictCount;
        std::nth_element(
            entries.begin(),
            split,
            entries.end(),
            [](const auto &a, const auto &b) { return a.first < b.first; });
        for (auto eit = entries.begin(); eit != split; ++eit)
        {
            m_fillRealizationCache.erase(eit->second);
        }
    }

    m_fillRealizationCache.emplace(key, FillRealizationEntry{ pGeom, nullptr, ++m_realizationClock, 1u, false });
    return S_FALSE;
}

HRESULT CD3D12RenderTargetBase::GetOrCreateStrokedRealization(
    ID2D1PathGeometry *pGeom,
    ID2D1StrokeStyle *pStyle,
    FLOAT strokeWidth,
    FLOAT flatteningTolerance,
    bool fAliased,
    ComPtr<ID2D1GeometryRealization> &spOutRealization)
{
    if (!m_spD2DContext1 || !pGeom)
    {
        return E_NOINTERFACE;
    }

    static const size_t kMaxStrokeRealizations = 4096;
    StrokeRealizationKey key = { pGeom, pStyle, FloatBits(strokeWidth), FloatBits(flatteningTolerance), fAliased };
    auto it = m_strokeRealizationCache.find(key);
    if (it != m_strokeRealizationCache.end())
    {
        it->second.lastUsed = ++m_realizationClock;
        if (it->second.hitCount < UINT32_MAX)
        {
            ++it->second.hitCount;
        }
        if (it->second.spRealization)
        {
            spOutRealization = it->second.spRealization;
            return S_OK;
        }
        if (it->second.creationFailed)
        {
            return S_FALSE;
        }

        HRESULT hr = m_spD2DContext1->CreateStrokedGeometryRealization(
            pGeom,
            flatteningTolerance,
            strokeWidth,
            pStyle,
            &it->second.spRealization);
        if (FAILED(hr))
        {
            it->second.creationFailed = true;
            return hr;
        }
        spOutRealization = it->second.spRealization;
        return S_OK;
    }

    if (m_strokeRealizationCache.size() >= kMaxStrokeRealizations)
    {
        size_t evictCount = std::max<size_t>(1u, m_strokeRealizationCache.size() / 4u);
        std::vector<std::pair<uint64_t, decltype(m_strokeRealizationCache)::iterator>> entries;
        entries.reserve(m_strokeRealizationCache.size());
        for (auto eit = m_strokeRealizationCache.begin(); eit != m_strokeRealizationCache.end(); ++eit)
        {
            entries.emplace_back(eit->second.lastUsed, eit);
        }
        auto split = entries.begin() + evictCount;
        std::nth_element(
            entries.begin(),
            split,
            entries.end(),
            [](const auto &a, const auto &b) { return a.first < b.first; });
        for (auto eit = entries.begin(); eit != split; ++eit)
        {
            m_strokeRealizationCache.erase(eit->second);
        }
    }

    m_strokeRealizationCache.emplace(key, StrokeRealizationEntry{ pGeom, pStyle, nullptr, ++m_realizationClock, 1u, false });
    return S_FALSE;
}

HRESULT CD3D12RenderTargetBase::GetOrCreateGradientCacheEntry(
    CMILBrushGradient *pGrad,
    size_t &outIndex)
{
    CGradientColorData *pColorData = pGrad ? pGrad->GetColorData() : nullptr;
    UINT count = pColorData ? pColorData->GetCount() : 0;
    if (count == 0)
    {
        return S_FALSE;
    }

    const MilColorF *colors = pColorData->GetColorsPtr();
    const FLOAT *positions = pColorData->GetPositionsPtr();
    bool isLinearGamma = (pGrad->GetColorInterpolationMode() == MilColorInterpolationMode::ScRgbLinearInterpolation);
    D2D1_EXTEND_MODE extendMode = ToD2DGradientExtendMode(pGrad->GetWrapMode());

    thread_local std::vector<D2D1_GRADIENT_STOP> tlsStops;
    tlsStops.resize(count);

    uint64_t hash = 14695981039346656037ULL;
    hash = HashU32(hash, isLinearGamma ? 1u : 0u);
    hash = HashU32(hash, static_cast<uint32_t>(extendMode));
    hash = HashU32(hash, count);

    for (UINT i = 0; i < count; ++i)
    {
        tlsStops[i].position = positions[i];
        tlsStops[i].color = isLinearGamma
            ? D2D1::ColorF(Clamp01(colors[i].r), Clamp01(colors[i].g), Clamp01(colors[i].b), Clamp01(colors[i].a))
            : MilColorFToD2D(colors[i]);

        hash = HashU32(hash, FloatBits(tlsStops[i].position));
        hash = HashU32(hash, FloatBits(tlsStops[i].color.r));
        hash = HashU32(hash, FloatBits(tlsStops[i].color.g));
        hash = HashU32(hash, FloatBits(tlsStops[i].color.b));
        hash = HashU32(hash, FloatBits(tlsStops[i].color.a));
    }

    for (size_t i = 0; i < m_gradientCache.size(); ++i)
    {
        const auto &e = m_gradientCache[i];
        if (e.hash == hash &&
            e.isLinearGamma == isLinearGamma &&
            e.extendMode == extendMode &&
            e.stops.size() == count &&
            memcmp(e.stops.data(), tlsStops.data(), count * sizeof(D2D1_GRADIENT_STOP)) == 0)
        {
            outIndex = i;
            return S_OK;
        }
    }

    ComPtr<ID2D1GradientStopCollection> spStops;
    HRESULT hr = CD3D12DeviceManager::GetInstance().GetOrCreateGradientStopCollection(
        m_spD2DContext.Get(),
        m_ulSurfaceGeneration,
        hash,
        isLinearGamma,
        extendMode,
        tlsStops.data(),
        count,
        spStops);
    if (FAILED(hr))
    {
        return hr;
    }

    if (m_gradientCache.size() >= 512)
    {
        m_gradientCache.erase(m_gradientCache.begin());
    }

    GradientCacheEntry entry;
    entry.hash = hash;
    entry.isLinearGamma = isLinearGamma;
    entry.extendMode = extendMode;
    entry.stops = tlsStops;
    entry.spStops = spStops;
    m_gradientCache.push_back(std::move(entry));
    outIndex = m_gradientCache.size() - 1;
    return S_OK;
}

HRESULT CD3D12RenderTargetBase::GetD2DImageForSource(
    IWGXBitmapSource *pSource,
    ComPtr<ID2D1Image> &spOutImage,
    bool &fOutIsCommandList,
    bool fAllowCache)
{
    fOutIsCommandList = false;
    if (!pSource || !m_spD2DContext)
    {
        return E_INVALIDARG;
    }

    ComPtr<ID3D12BackedBitmap> spBacked;
    if (SUCCEEDED(pSource->QueryInterface(__uuidof(ID3D12BackedBitmap), &spBacked)) && spBacked)
    {
        if (SUCCEEDED(spBacked->GetD2DImageForContext(m_spD2DContext.Get(), &spOutImage, &fOutIsCommandList)) &&
            spOutImage)
        {
            return S_OK;
        }
    }

    ComPtr<ID2D1Bitmap1> spBmp;
    HRESULT hr = GetD2DBitmapForSource(pSource, spBmp, fAllowCache);
    if (SUCCEEDED(hr) && spBmp)
    {
        spOutImage = spBmp;
        fOutIsCommandList = false;
    }
    return hr;
}

HRESULT CD3D12RenderTargetBase::GetD2DBitmapForSource(
    IWGXBitmapSource *pSource,
    ComPtr<ID2D1Bitmap1> &spOutBitmap,
    bool fAllowCache)
{
    if (!pSource || !m_spD2DContext)
    {
        return E_INVALIDARG;
    }

    // Fast path: zero-copy GPU texture sharing when source is a CD3D12BitmapRenderTarget's bitmap
    ComPtr<ID3D12BackedBitmap> spBacked;
    if (SUCCEEDED(pSource->QueryInterface(__uuidof(ID3D12BackedBitmap), &spBacked)))
    {
        spBacked->FlushSourceRenderTarget();
        if (SUCCEEDED(spBacked->GetD2DBitmapForContext(m_spD2DContext.Get(), &spOutBitmap)) && spOutBitmap)
        {
            return S_OK;
        }
    }

    UINT w = 0, h = 0;
    HRESULT hr = pSource->GetSize(&w, &h);
    if (FAILED(hr) || w == 0 || h == 0)
    {
        return FAILED(hr) ? hr : E_INVALIDARG;
    }

    // Check small per-RT bitmap cache keyed by source pointer + uniqueness token
    UINT uniqueness = 0;
    bool hasUniqueness = false;
    ComPtr<IMILResourceCache> spResCache;
    if (SUCCEEDED(pSource->QueryInterface(IID_IMILResourceCache, &spResCache)))
    {
        spResCache->GetUniquenessToken(&uniqueness);
        hasUniqueness = true;
    }

    if (fAllowCache && hasUniqueness)
    {
        for (size_t i = 0; i < m_bitmapCache.size(); ++i)
        {
            if (m_bitmapCache[i].pKey == pSource &&
                m_bitmapCache[i].uniqueness == uniqueness &&
                m_bitmapCache[i].width == w &&
                m_bitmapCache[i].height == h)
            {
                spOutBitmap = m_bitmapCache[i].spBitmap;
                return S_OK;
            }
        }
    }

    MilPixelFormat::Enum fmt = MilPixelFormat::Undefined;
    hr = pSource->GetPixelFormat(&fmt);
    if (FAILED(hr))
    {
        return hr;
    }

    const UINT stride = w * 4;
    const size_t totalBytes = static_cast<size_t>(stride) * h;
    if (m_uploadScratch.size() < totalBytes)
    {
        m_uploadScratch.resize(totalBytes);
    }

    D2D1_ALPHA_MODE alphaMode = D2D1_ALPHA_MODE_PREMULTIPLIED;
    WICRect rcFull = { 0, 0, static_cast<INT>(w), static_cast<INT>(h) };

    if (fmt == MilPixelFormat::PBGRA32bpp)
    {
        hr = pSource->CopyPixels(&rcFull, stride, static_cast<UINT>(totalBytes), m_uploadScratch.data());
        alphaMode = D2D1_ALPHA_MODE_PREMULTIPLIED;
    }
    else if (fmt == MilPixelFormat::BGR32bpp)
    {
        hr = pSource->CopyPixels(&rcFull, stride, static_cast<UINT>(totalBytes), m_uploadScratch.data());
        alphaMode = D2D1_ALPHA_MODE_IGNORE;
    }
    else if (fmt == MilPixelFormat::BGRA32bpp)
    {
        hr = pSource->CopyPixels(&rcFull, stride, static_cast<UINT>(totalBytes), m_uploadScratch.data());
        if (SUCCEEDED(hr))
        {
            BYTE *p = m_uploadScratch.data();
            for (size_t i = 0; i < totalBytes; i += 4)
            {
                UINT a = p[i + 3];
                if (a < 255)
                {
                    p[i + 0] = static_cast<BYTE>((p[i + 0] * a + 127) / 255);
                    p[i + 1] = static_cast<BYTE>((p[i + 1] * a + 127) / 255);
                    p[i + 2] = static_cast<BYTE>((p[i + 2] * a + 127) / 255);
                }
            }
        }
        alphaMode = D2D1_ALPHA_MODE_PREMULTIPLIED;
    }
    else
    {
        // Generic WIC conversion path for BGR24, RGB24, Gray8, indexed, high-bit-depth formats, etc.
        IWICBitmapSource *pWicSrc = nullptr;
        IWICImagingFactory *pWicFactory = nullptr;
        IWICFormatConverter *pConverter = nullptr;

        hr = WrapInClosestBitmapInterface(pSource, &pWicSrc);
        if (SUCCEEDED(hr))
        {
            hr = CoCreateInstance(
                CLSID_WICImagingFactory,
                nullptr,
                CLSCTX_INPROC_SERVER,
                IID_IWICImagingFactory,
                reinterpret_cast<void **>(&pWicFactory));
        }
        if (SUCCEEDED(hr))
        {
            hr = pWicFactory->CreateFormatConverter(&pConverter);
        }
        if (SUCCEEDED(hr))
        {
            hr = pConverter->Initialize(
                pWicSrc,
                GUID_WICPixelFormat32bppPBGRA,
                WICBitmapDitherTypeNone,
                nullptr,
                0.0,
                WICBitmapPaletteTypeCustom);
        }
        if (SUCCEEDED(hr))
        {
            hr = pConverter->CopyPixels(&rcFull, stride, static_cast<UINT>(totalBytes), m_uploadScratch.data());
        }

        ReleaseInterfaceNoNULL(pConverter);
        ReleaseInterfaceNoNULL(pWicFactory);
        ReleaseInterfaceNoNULL(pWicSrc);
        alphaMode = D2D1_ALPHA_MODE_PREMULTIPLIED;
    }

    if (FAILED(hr))
    {
        return hr;
    }

    D2D1_BITMAP_PROPERTIES1 props = D2D1::BitmapProperties1(
        D2D1_BITMAP_OPTIONS_NONE,
        D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, alphaMode),
        96.0f,
        96.0f);

    hr = m_spD2DContext->CreateBitmap(
        D2D1::SizeU(w, h),
        m_uploadScratch.data(),
        stride,
        &props,
        &spOutBitmap);
    if (FAILED(hr))
    {
        return hr;
    }

    if (fAllowCache && hasUniqueness)
    {
        // Keep cache bounded to 64 entries per render target
        for (size_t i = 0; i < m_bitmapCache.size(); ++i)
        {
            if (m_bitmapCache[i].pKey == pSource)
            {
                m_bitmapCache[i].uniqueness = uniqueness;
                m_bitmapCache[i].width = w;
                m_bitmapCache[i].height = h;
                m_bitmapCache[i].spBitmap = spOutBitmap;
                return S_OK;
            }
        }
        if (m_bitmapCache.size() >= 64)
        {
            m_bitmapCache.erase(m_bitmapCache.begin());
        }
        m_bitmapCache.push_back({ pSource, uniqueness, w, h, spOutBitmap });
    }

    return S_OK;
}

HRESULT CD3D12RenderTargetBase::GetOrCreateSolidBrush(
    const D2D1_COLOR_F &col,
    ComPtr<ID2D1Brush> &spOutBrush)
{
    if (!m_spD2DContext)
    {
        return E_UNEXPECTED;
    }

    SolidBrushKey key = { FloatBits(col.r), FloatBits(col.g), FloatBits(col.b), FloatBits(col.a) };
    auto it = m_solidBrushCache.find(key);
    if (it != m_solidBrushCache.end())
    {
        spOutBrush = it->second;
        return S_OK;
    }

    ComPtr<ID2D1SolidColorBrush> spSolid;
    HRESULT hr = CD3D12DeviceManager::GetInstance().GetOrCreateSolidColorBrush(
        m_spD2DContext.Get(),
        m_ulSurfaceGeneration,
        key.rBits,
        key.gBits,
        key.bBits,
        key.aBits,
        col,
        spSolid);
    if (FAILED(hr))
    {
        return hr;
    }

    if (m_solidBrushCache.size() >= 512)
    {
        m_solidBrushCache.clear();
    }
    m_solidBrushCache.emplace(key, spSolid);
    spOutBrush = spSolid;
    return S_OK;
}

HRESULT CD3D12RenderTargetBase::ApplyBrushAlpha(
    ComPtr<ID2D1Brush> &spBrush,
    float flAlpha)
{
    if (!spBrush || flAlpha >= 1.0f)
    {
        return S_OK;
    }

    ComPtr<ID2D1SolidColorBrush> spSolid;
    if (SUCCEEDED(spBrush.As(&spSolid)))
    {
        D2D1_COLOR_F c = spSolid->GetColor();
        c.a *= flAlpha;
        return GetOrCreateSolidBrush(c, spBrush);
    }

    spBrush->SetOpacity(spBrush->GetOpacity() * flAlpha);
    return S_OK;
}

HRESULT CD3D12RenderTargetBase::CreateD2DBrushFromMILBrush(
    CMILBrush *pMilBrush,
    CContextState *pContextState,
    const D2D1_MATRIX_3X2_F &worldToDevice,
    ComPtr<ID2D1Brush> &spOutBrush,
    bool fUseAltSolidSlot,
    bool fAllowReusableSlot)
{
    if (!pMilBrush || !m_spD2DContext)
    {
        return E_INVALIDARG;
    }

    switch (pMilBrush->GetType())
    {
    case BrushSolid:
    {
        auto *pSolid = static_cast<CMILBrushSolid *>(pMilBrush);
        D2D1_COLOR_F col = MilColorFToD2D(pSolid->m_SolidColor);
        if (fAllowReusableSlot)
        {
            return GetOrCreateSolidBrush(col, spOutBrush);
        }
        ComPtr<ID2D1SolidColorBrush> spSolid;
        HRESULT hr = m_spD2DContext->CreateSolidColorBrush(col, &spSolid);
        if (SUCCEEDED(hr))
        {
            spOutBrush = spSolid;
        }
        return hr;
    }

    case BrushGradientLinear:
    case BrushGradientRadial:
    {
        auto *pGrad = static_cast<CMILBrushGradient *>(pMilBrush);
        size_t gradIdx = 0;
        HRESULT hr = GetOrCreateGradientCacheEntry(pGrad, gradIdx);
        if (hr == S_FALSE)
        {
            ComPtr<ID2D1SolidColorBrush> spEmpty;
            hr = m_spD2DContext->CreateSolidColorBrush(D2D1::ColorF(0, 0, 0, 0), &spEmpty);
            if (SUCCEEDED(hr)) spOutBrush = spEmpty;
            return hr;
        }
        if (FAILED(hr))
        {
            return hr;
        }

        GradientCacheEntry &entry = m_gradientCache[gradIdx];

        MilPoint2F p0 = {}, p1 = {}, p2 = {};
        pGrad->GetEndPoints(&p0, &p1, &p2);

        // Affine basis mapping unit gradient space: (0,0)->p0, (1,0)->p1, (0,1)->p2
        D2D1_MATRIX_3X2_F basis = D2D1::Matrix3x2F(
            p1.X - p0.X, p1.Y - p0.Y,
            p2.X - p0.X, p2.Y - p0.Y,
            p0.X,        p0.Y);

        if (pMilBrush->GetType() == BrushGradientLinear)
        {
            double det = static_cast<double>(basis._11) * basis._22 - static_cast<double>(basis._12) * basis._21;
            bool fNonDegenerate = fabs(det) > 1e-9;
            D2D1_POINT_2F startPt = fNonDegenerate ? D2D1::Point2F(0.0f, 0.0f) : D2D1::Point2F(p0.X, p0.Y);
            D2D1_POINT_2F endPt   = fNonDegenerate ? D2D1::Point2F(1.0f, 0.0f) : D2D1::Point2F(p1.X, p1.Y);
            D2D1_MATRIX_3X2_F xform = fNonDegenerate ? basis : D2D1::Matrix3x2F::Identity();

            // ID2D1CommandList retains brush COM pointers until playback; never mutate a shared slot.
            if (fAllowReusableSlot && !m_fCommandListMode)
            {
                ComPtr<ID2D1LinearGradientBrush> &spSlot = fUseAltSolidSlot ? entry.spStrokeLinear : entry.spFillLinear;
                if (!spSlot)
                {
                    hr = m_spD2DContext->CreateLinearGradientBrush(
                        D2D1::LinearGradientBrushProperties(startPt, endPt),
                        D2D1::BrushProperties(1.0f, xform),
                        entry.spStops.Get(),
                        &spSlot);
                    if (FAILED(hr)) return hr;
                }
                else
                {
                    spSlot->SetStartPoint(startPt);
                    spSlot->SetEndPoint(endPt);
                    spSlot->SetTransform(xform);
                    spSlot->SetOpacity(1.0f);
                }
                spOutBrush = spSlot;
                return S_OK;
            }

            ComPtr<ID2D1LinearGradientBrush> spLin;
            hr = m_spD2DContext->CreateLinearGradientBrush(
                D2D1::LinearGradientBrushProperties(startPt, endPt),
                D2D1::BrushProperties(1.0f, xform),
                entry.spStops.Get(),
                &spLin);
            if (SUCCEEDED(hr)) spOutBrush = spLin;
            return hr;
        }
        else
        {
            auto *pRadial = static_cast<CMILBrushRadialGradient *>(pMilBrush);
            D2D1_POINT_2F originOffset = D2D1::Point2F(0.0f, 0.0f);
            if (pRadial->HasSeparateOriginFromCenter())
            {
                const MilPoint2F &orig = pRadial->GetGradientOrigin();
                D2D1_MATRIX_3X2_F invBasis;
                if (InvertMatrix3x2(basis, invBasis))
                {
                    float dx = orig.X - p0.X;
                    float dy = orig.Y - p0.Y;
                    originOffset.x = dx * invBasis._11 + dy * invBasis._21;
                    originOffset.y = dx * invBasis._12 + dy * invBasis._22;
                }
            }

            if (fAllowReusableSlot && !m_fCommandListMode)
            {
                ComPtr<ID2D1RadialGradientBrush> &spSlot = fUseAltSolidSlot ? entry.spStrokeRadial : entry.spFillRadial;
                if (!spSlot)
                {
                    hr = m_spD2DContext->CreateRadialGradientBrush(
                        D2D1::RadialGradientBrushProperties(D2D1::Point2F(0.0f, 0.0f), originOffset, 1.0f, 1.0f),
                        D2D1::BrushProperties(1.0f, basis),
                        entry.spStops.Get(),
                        &spSlot);
                    if (FAILED(hr)) return hr;
                }
                else
                {
                    spSlot->SetCenter(D2D1::Point2F(0.0f, 0.0f));
                    spSlot->SetGradientOriginOffset(originOffset);
                    spSlot->SetRadiusX(1.0f);
                    spSlot->SetRadiusY(1.0f);
                    spSlot->SetTransform(basis);
                    spSlot->SetOpacity(1.0f);
                }
                spOutBrush = spSlot;
                return S_OK;
            }

            ComPtr<ID2D1RadialGradientBrush> spRad;
            hr = m_spD2DContext->CreateRadialGradientBrush(
                D2D1::RadialGradientBrushProperties(D2D1::Point2F(0.0f, 0.0f), originOffset, 1.0f, 1.0f),
                D2D1::BrushProperties(1.0f, basis),
                entry.spStops.Get(),
                &spRad);
            if (SUCCEEDED(hr)) spOutBrush = spRad;
            return hr;
        }
    }

    case BrushBitmap:
    {
        auto *pBmpBrush = static_cast<CMILBrushBitmap *>(pMilBrush);
        IWGXBitmapSource *pTex = pBmpBrush->GetTextureNoAddRef();
        if (!pTex)
        {
            return S_FALSE;
        }

        ComPtr<ID2D1Bitmap1> spD2DBmp;
        HRESULT hr = GetD2DBitmapForSource(pTex, spD2DBmp);
        if (FAILED(hr))
        {
            return hr;
        }

        D2D1_EXTEND_MODE extX = D2D1_EXTEND_MODE_CLAMP;
        D2D1_EXTEND_MODE extY = D2D1_EXTEND_MODE_CLAMP;
        ToD2DBitmapExtendModes(pBmpBrush->GetWrapMode(), extX, extY);

        D2D1_BITMAP_INTERPOLATION_MODE interpMode = D2D1_BITMAP_INTERPOLATION_MODE_LINEAR;
        if (pContextState && pContextState->RenderState)
        {
            interpMode = ToD2DBrushInterpolationMode(pContextState->RenderState->InterpolationMode);
        }

        D2D1_MATRIX_3X2_F brushTransform = D2D1::Matrix3x2F::Identity();
        if (pContextState)
        {
            CMatrix<CoordinateSpace::RealizationSampling, CoordinateSpace::Device> matBitmapToDevice;
            pBmpBrush->GetBitmapToSampleSpaceTransform(
                ReinterpretLocalRenderingAsBaseSampling(pContextState->WorldToDevice),
                matBitmapToDevice);

            D2D1_MATRIX_3X2_F d2dBmpToDevice = MatrixToD2D(matBitmapToDevice);
            D2D1_MATRIX_3X2_F invWorldToDevice;
            if (InvertMatrix3x2(worldToDevice, invWorldToDevice))
            {
                brushTransform = MultiplyMatrix3x2(d2dBmpToDevice, invWorldToDevice);
            }
            else
            {
                brushTransform = d2dBmpToDevice;
            }
        }

        ComPtr<ID2D1BitmapBrush> spBmpD2D;
        hr = m_spD2DContext->CreateBitmapBrush(
            spD2DBmp.Get(),
            D2D1::BitmapBrushProperties(extX, extY, interpMode),
            D2D1::BrushProperties(Clamp01(pBmpBrush->GetOpacity()), brushTransform),
            &spBmpD2D);
        if (SUCCEEDED(hr))
        {
            spOutBrush = spBmpD2D;
        }
        return hr;
    }

    default:
        return S_FALSE;
    }
}

HRESULT CD3D12RenderTargetBase::RealizeD2DBrush(
    CBrushRealizer *pBrushRealizer,
    BrushContext *pBrushContext,
    CContextState *pContextState,
    const D2D1_MATRIX_3X2_F &worldToDevice,
    ComPtr<ID2D1Brush> &spOutBrush,
    bool fUseAltSolidSlot,
    bool fAllowReusableSlot)
{
    if (!pBrushRealizer)
    {
        return S_FALSE;
    }

    HRESULT hr = pBrushRealizer->EnsureRealization(
        CMILResourceCache::SwRealizationCacheIndex,
        m_associatedDisplay,
        pBrushContext,
        pContextState,
        this);
    if (FAILED(hr))
    {
        return hr;
    }

    CMILBrush *pMilBrush = pBrushRealizer->GetRealizedBrushNoRef(false);
    if (!pMilBrush)
    {
        return S_FALSE;
    }

    return CreateD2DBrushFromMILBrush(pMilBrush, pContextState, worldToDevice, spOutBrush, fUseAltSolidSlot, fAllowReusableSlot);
}

HRESULT CD3D12RenderTargetBase::ExtractEffectsFromList(
    IMILEffectList *pEffectList,
    const D2D1_MATRIX_3X2_F &worldToDevice,
    float &flOutAlphaScale,
    ComPtr<ID2D1Brush> &spOutOpacityMask)
{
    flOutAlphaScale = 1.0f;
    spOutOpacityMask.Reset();

    if (!pEffectList || !m_spD2DContext)
    {
        return S_OK;
    }

    UINT count = 0;
    HRESULT hr = pEffectList->GetCount(&count);
    if (FAILED(hr) || count == 0)
    {
        return hr;
    }

    for (UINT i = 0; i < count; ++i)
    {
        CLSID clsid = {};
        UINT cbSize = 0;
        UINT cResources = 0;
        hr = pEffectList->GetCLSID(i, &clsid);
        if (FAILED(hr)) return hr;
        hr = pEffectList->GetParameterSize(i, &cbSize);
        if (FAILED(hr)) return hr;
        hr = pEffectList->GetResourceCount(i, &cResources);
        if (FAILED(hr)) return hr;

        if (clsid == CLSID_MILEffectAlphaScale && cbSize == sizeof(AlphaScaleParams) && cResources == 0)
        {
            AlphaScaleParams alphaScale = {};
            hr = pEffectList->GetParameters(i, cbSize, &alphaScale);
            if (FAILED(hr)) return hr;
            flOutAlphaScale *= Clamp01(alphaScale.scale);
        }
        else if (clsid == CLSID_MILEffectAlphaMask && cbSize == sizeof(AlphaMaskParams) && cResources == 1)
        {
            AlphaMaskParams alphaMask = {};
            hr = pEffectList->GetParameters(i, cbSize, &alphaMask);
            if (FAILED(hr)) return hr;

            IUnknown *pUnk = nullptr;
            hr = pEffectList->GetResources(i, 1, &pUnk);
            if (FAILED(hr) || !pUnk) return hr;

            ComPtr<IWGXBitmapSource> spMaskSrc;
            hr = pUnk->QueryInterface(IID_IWGXBitmapSource, &spMaskSrc);
            pUnk->Release();
            if (FAILED(hr) || !spMaskSrc) return hr;

            ComPtr<ID2D1Bitmap1> spMaskBmp;
            hr = GetD2DBitmapForSource(spMaskSrc.Get(), spMaskBmp);
            if (FAILED(hr) || !spMaskBmp) return hr;

            D2D1_MATRIX_3X2_F maskToDevice = MultiplyMatrix3x2(
                MatrixToD2D(alphaMask.matTransform),
                worldToDevice);

            ComPtr<ID2D1BitmapBrush> spMaskBrush;
            hr = m_spD2DContext->CreateBitmapBrush(
                spMaskBmp.Get(),
                D2D1::BitmapBrushProperties(
                    D2D1_EXTEND_MODE_CLAMP,
                    D2D1_EXTEND_MODE_CLAMP,
                    D2D1_BITMAP_INTERPOLATION_MODE_LINEAR),
                D2D1::BrushProperties(1.0f, maskToDevice),
                &spMaskBrush);
            if (FAILED(hr)) return hr;

            spOutOpacityMask = spMaskBrush;
        }
    }

    return S_OK;
}

STDMETHODIMP CD3D12RenderTargetBase::DrawPath(
    __inout_ecount(1) CContextState *pContextState,
    __inout_ecount_opt(1) BrushContext *pBrushContext,
    __inout_ecount(1) IShapeData *pPath,
    __inout_ecount_opt(1) CPlainPen *pPen,
    __inout_ecount_opt(1) CBrushRealizer *pStrokeBrush,
    __inout_ecount_opt(1) CBrushRealizer *pFillBrush)
{
    if (!pContextState || !pPath)
    {
        return E_INVALIDARG;
    }

    if (pContextState->AliasedClip.IsEmptyClip())
    {
        return S_OK;
    }

    if (!pFillBrush && !(pPen && pStrokeBrush))
    {
        return S_OK;
    }

    HRESULT hr = EnsureBeginDraw();
    if (FAILED(hr))
    {
        return hr;
    }

    D2D1_MATRIX_3X2_F worldToDevice = MatrixToD2D(pContextState->WorldToDevice);

    // Realize brushes and any attached brush effects (OpacityMask / AlphaScale) BEFORE pushing clip
    ComPtr<ID2D1Brush> spFillD2D;
    float flFillAlpha = 1.0f;
    ComPtr<ID2D1Brush> spFillMask;
    if (pFillBrush)
    {
        hr = RealizeD2DBrush(pFillBrush, pBrushContext, pContextState, worldToDevice, spFillD2D, false);
        if (FAILED(hr))
        {
            return hr;
        }
        if (spFillD2D)
        {
            IMILEffectList *pFillEffects = nullptr;
            hr = pFillBrush->GetRealizedEffectsNoRef(&pFillEffects);
            if (SUCCEEDED(hr) && pFillEffects)
            {
                hr = ExtractEffectsFromList(pFillEffects, worldToDevice, flFillAlpha, spFillMask);
            }
            if (FAILED(hr))
            {
                return hr;
            }
            if (!spFillMask && flFillAlpha < 1.0f)
            {
                hr = ApplyBrushAlpha(spFillD2D, flFillAlpha);
                if (FAILED(hr)) return hr;
            }
        }
    }

    ComPtr<ID2D1Brush> spStrokeD2D;
    ComPtr<ID2D1StrokeStyle> spStrokeStyle;
    float flStrokeAlpha = 1.0f;
    ComPtr<ID2D1Brush> spStrokeMask;
    if (pPen && pStrokeBrush)
    {
        hr = RealizeD2DBrush(pStrokeBrush, pBrushContext, pContextState, worldToDevice, spStrokeD2D, true);
        if (FAILED(hr))
        {
            return hr;
        }
        if (spStrokeD2D)
        {
            IMILEffectList *pStrokeEffects = nullptr;
            hr = pStrokeBrush->GetRealizedEffectsNoRef(&pStrokeEffects);
            if (SUCCEEDED(hr) && pStrokeEffects)
            {
                hr = ExtractEffectsFromList(pStrokeEffects, worldToDevice, flStrokeAlpha, spStrokeMask);
            }
            if (FAILED(hr))
            {
                return hr;
            }
            if (!spStrokeMask && flStrokeAlpha < 1.0f)
            {
                hr = ApplyBrushAlpha(spStrokeD2D, flStrokeAlpha);
                if (FAILED(hr)) return hr;
            }

            // Only allocate a stroke style when non-default caps/joins/dashes are used
            bool needsStyle =
                pPen->GetDashCount() > 0 ||
                pPen->GetStartCap() != MilPenCap::Flat ||
                pPen->GetEndCap() != MilPenCap::Flat ||
                pPen->GetDashCap() != MilPenCap::Flat ||
                pPen->GetJoin() != MilLineJoin::Miter ||
                fabsf(pPen->GetMiterLimit() - 10.0f) > 1e-4f;
            if (needsStyle)
            {
                hr = CreateD2DStrokeStyle(pPen, spStrokeStyle);
                if (FAILED(hr))
                {
                    return hr;
                }
            }
        }
    }

    if (!spFillD2D && !spStrokeD2D)
    {
        return S_OK;
    }

    // Apply WPF GuidelineSet / SnapsToDevicePixels snapping when active
    CSnappingFrame *pSnapping = pContextState->m_pSnappingStack;
    D2D1_MATRIX_3X2_F deviceToWorld = D2D1::Matrix3x2F::Identity();
    const D2D1_MATRIX_3X2_F *pW2DForSnap = nullptr;
    const D2D1_MATRIX_3X2_F *pD2WForSnap = nullptr;
    if (pSnapping && !pSnapping->IsEmpty() && InvertMatrix3x2(worldToDevice, deviceToWorld))
    {
        pW2DForSnap = &worldToDevice;
        pD2WForSnap = &deviceToWorld;
    }
    else
    {
        pSnapping = nullptr;
    }

    bool fClipPushed = PushContextClip(pContextState->AliasedClip);
    ApplyRenderState(pContextState);

    auto drawFill = [&](auto &&drawFn)
    {
        if (spFillMask)
        {
            m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
            m_spD2DContext->PushLayer(
                D2D1::LayerParameters1(
                    D2D1::InfiniteRect(),
                    nullptr,
                    D2D1_ANTIALIAS_MODE_PER_PRIMITIVE,
                    D2D1::IdentityMatrix(),
                    flFillAlpha,
                    spFillMask.Get(),
                    D2D1_LAYER_OPTIONS1_NONE),
                nullptr);
            m_spD2DContext->SetTransform(worldToDevice);
            drawFn();
            m_spD2DContext->PopLayer();
        }
        else
        {
            m_spD2DContext->SetTransform(worldToDevice);
            drawFn();
        }
    };

    auto drawStroke = [&](auto &&drawFn)
    {
        if (spStrokeMask)
        {
            m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
            m_spD2DContext->PushLayer(
                D2D1::LayerParameters1(
                    D2D1::InfiniteRect(),
                    nullptr,
                    D2D1_ANTIALIAS_MODE_PER_PRIMITIVE,
                    D2D1::IdentityMatrix(),
                    flStrokeAlpha,
                    spStrokeMask.Get(),
                    D2D1_LAYER_OPTIONS1_NONE),
                nullptr);
            m_spD2DContext->SetTransform(worldToDevice);
            drawFn();
            m_spD2DContext->PopLayer();
        }
        else
        {
            m_spD2DContext->SetTransform(worldToDevice);
            drawFn();
        }
    };

    // Fast path for single axis-aligned rectangles (zero ID2D1PathGeometry allocation)
    MilRectF rrBounds = {};
    float rrRadiusX = 0.0f;
    float rrRadiusY = 0.0f;
    if (pPath->GetFigureCount() == 1 && pPath->GetFigure(0).IsAxisAlignedRectangle())
    {
        const IFigureData &fig = pPath->GetFigure(0);
        MilRectF rc = {};
        fig.GetAsWellOrderedRectangle(rc);
        D2D1_POINT_2F p0 = SnapPointToWorldSpace({ rc.left, rc.top }, pW2DForSnap, pD2WForSnap, pSnapping);
        D2D1_POINT_2F p1 = SnapPointToWorldSpace({ rc.right, rc.bottom }, pW2DForSnap, pD2WForSnap, pSnapping);
        D2D1_RECT_F d2dRect = D2D1::RectF(p0.x, p0.y, p1.x, p1.y);

        if (spFillD2D && fig.IsFillable())
        {
            drawFill([&]() { m_spD2DContext->FillRectangle(d2dRect, spFillD2D.Get()); });
        }
        if (spStrokeD2D && fig.IsClosed() && !fig.HasGaps())
        {
            drawStroke([&]() { m_spD2DContext->DrawRectangle(d2dRect, spStrokeD2D.Get(), pPen->GetWidth(), spStrokeStyle.Get()); });
        }
        else if (spStrokeD2D)
        {
            ComPtr<ID2D1PathGeometry> spGeom;
            if (SUCCEEDED(CreateD2DPathGeometry(pPath, spGeom, pW2DForSnap, pD2WForSnap, pSnapping)))
            {
                drawStroke([&]() { m_spD2DContext->DrawGeometry(spGeom.Get(), spStrokeD2D.Get(), pPen->GetWidth(), spStrokeStyle.Get()); });
            }
        }
    }
    // Fast path for single axis-aligned rounded rectangles (bypasses Key B serialization and ID2D1PathGeometry)
    else if (!pSnapping &&
             pPath->GetFigureCount() == 1 &&
             pPath->GetFigure(0).TryGetAxisAlignedRoundedRectangle(rrBounds, rrRadiusX, rrRadiusY) &&
             std::isfinite(rrBounds.left) && std::isfinite(rrBounds.top) &&
             std::isfinite(rrBounds.right) && std::isfinite(rrBounds.bottom) &&
             std::isfinite(rrRadiusX) && std::isfinite(rrRadiusY))
    {
        const IFigureData &fig = pPath->GetFigure(0);
        FLOAT width = rrBounds.right - rrBounds.left;
        FLOAT height = rrBounds.bottom - rrBounds.top;
        FLOAT rx = std::min(fabsf(rrRadiusX), width * 0.5f);
        FLOAT ry = std::min(fabsf(rrRadiusY), height * 0.5f);
        D2D1_ROUNDED_RECT d2dRoundRect = D2D1::RoundedRect(
            D2D1::RectF(rrBounds.left, rrBounds.top, rrBounds.right, rrBounds.bottom),
            rx,
            ry);

        if (spFillD2D && fig.IsFillable())
        {
            drawFill([&]() { m_spD2DContext->FillRoundedRectangle(d2dRoundRect, spFillD2D.Get()); });
        }
        if (spStrokeD2D && fig.IsClosed() && !fig.HasGaps() && pPen->GetDashCount() == 0)
        {
            drawStroke([&]() { m_spD2DContext->DrawRoundedRectangle(d2dRoundRect, spStrokeD2D.Get(), pPen->GetWidth(), spStrokeStyle.Get()); });
        }
        else if (spStrokeD2D)
        {
            ComPtr<ID2D1PathGeometry> spGeom;
            if (SUCCEEDED(CreateD2DPathGeometry(pPath, spGeom, pW2DForSnap, pD2WForSnap, pSnapping)))
            {
                drawStroke([&]() { m_spD2DContext->DrawGeometry(spGeom.Get(), spStrokeD2D.Get(), pPen->GetWidth(), spStrokeStyle.Get()); });
            }
        }
    }
    else
    {
        ComPtr<ID2D1PathGeometry> spGeom;
        D3D12GeometryComplexity complexity = {};
        hr = CreateD2DPathGeometry(pPath, spGeom, pW2DForSnap, pD2WForSnap, pSnapping, &complexity);
        if (SUCCEEDED(hr) && spGeom)
        {
            FLOAT realizationTol = 0.0f;
            FLOAT maxScale = 1.0f;
            bool fCanUseRealization = !m_fCommandListMode &&
                                      !CD3D12DeviceManager::GetInstance().IsWarp() &&
                                      (m_spD2DContext1 != nullptr) &&
                                      ComputeRealizationTolerance(worldToDevice, realizationTol, maxScale);
            bool fAliased = (m_lastAAMode == D2D1_ANTIALIAS_MODE_ALIASED);

            if (spFillD2D)
            {
                ComPtr<ID2D1GeometryRealization> spFillRealization;
                if (fCanUseRealization &&
                    ShouldRealizeGeometry(complexity, maxScale, /*fIsStroke*/ false, /*fIsDashed*/ false) &&
                    SUCCEEDED(GetOrCreateFilledRealization(spGeom.Get(), realizationTol, fAliased, spFillRealization)) &&
                    spFillRealization)
                {
                    drawFill([&]() { m_spD2DContext1->DrawGeometryRealization(spFillRealization.Get(), spFillD2D.Get()); });
                }
                else
                {
                    drawFill([&]() { m_spD2DContext->FillGeometry(spGeom.Get(), spFillD2D.Get()); });
                }
            }
            if (spStrokeD2D)
            {
                ComPtr<ID2D1GeometryRealization> spStrokeRealization;
                bool fIsDashed = (pPen->GetDashCount() > 0);
                if (fCanUseRealization &&
                    ShouldRealizeGeometry(complexity, maxScale, /*fIsStroke*/ true, fIsDashed) &&
                    SUCCEEDED(GetOrCreateStrokedRealization(spGeom.Get(), spStrokeStyle.Get(), pPen->GetWidth(), realizationTol, fAliased, spStrokeRealization)) &&
                    spStrokeRealization)
                {
                    drawStroke([&]() { m_spD2DContext1->DrawGeometryRealization(spStrokeRealization.Get(), spStrokeD2D.Get()); });
                }
                else
                {
                    drawStroke([&]() { m_spD2DContext->DrawGeometry(spGeom.Get(), spStrokeD2D.Get(), pPen->GetWidth(), spStrokeStyle.Get()); });
                }
            }
        }
    }

    PopContextClip(fClipPushed);
    OnContentModified();
    return hr;
}

STDMETHODIMP CD3D12RenderTargetBase::DrawInfinitePath(
    __inout_ecount(1) CContextState *pContextState,
    __inout_ecount(1) BrushContext *pBrushContext,
    __inout_ecount(1) CBrushRealizer *pFillBrush)
{
    if (!pContextState || !pFillBrush)
    {
        return E_INVALIDARG;
    }

    if (pContextState->AliasedClip.IsEmptyClip())
    {
        return S_OK;
    }

    HRESULT hr = EnsureBeginDraw();
    if (FAILED(hr))
    {
        return hr;
    }

    D2D1_MATRIX_3X2_F worldToDevice = MatrixToD2D(pContextState->WorldToDevice);
    ComPtr<ID2D1Brush> spFillD2D;
    hr = RealizeD2DBrush(pFillBrush, pBrushContext, pContextState, worldToDevice, spFillD2D);
    if (FAILED(hr) || !spFillD2D)
    {
        return hr;
    }

    float flAlpha = 1.0f;
    ComPtr<ID2D1Brush> spMask;
    {
        IMILEffectList *pEffects = nullptr;
        hr = pFillBrush->GetRealizedEffectsNoRef(&pEffects);
        if (SUCCEEDED(hr) && pEffects)
        {
            hr = ExtractEffectsFromList(pEffects, worldToDevice, flAlpha, spMask);
        }
        if (FAILED(hr))
        {
            return hr;
        }
    }
    if (!spMask && flAlpha < 1.0f)
    {
        hr = ApplyBrushAlpha(spFillD2D, flAlpha);
        if (FAILED(hr)) return hr;
    }

    bool fClipPushed = PushContextClip(pContextState->AliasedClip);
    ApplyRenderState(pContextState);

    // Fill the entire target bounds in device space; transform non-solid brushes by WorldToDevice so patterns stay aligned.
    // On an ID2D1CommandList target, non-solid brushes are non-shared per-draw instances and must NOT have their transform restored.
    bool fRestoreBrushXform = false;
    D2D1_MATRIX_3X2_F existingBrushXform = D2D1::Matrix3x2F::Identity();
    ComPtr<ID2D1SolidColorBrush> spSolidCheck;
    if (FAILED(spFillD2D.As(&spSolidCheck)))
    {
        spFillD2D->GetTransform(&existingBrushXform);
        spFillD2D->SetTransform(MultiplyMatrix3x2(existingBrushXform, worldToDevice));
        fRestoreBrushXform = !m_fCommandListMode;
    }

    m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
    if (spMask)
    {
        m_spD2DContext->PushLayer(
            D2D1::LayerParameters1(
                D2D1::InfiniteRect(),
                nullptr,
                D2D1_ANTIALIAS_MODE_PER_PRIMITIVE,
                D2D1::IdentityMatrix(),
                flAlpha,
                spMask.Get(),
                D2D1_LAYER_OPTIONS1_NONE),
            nullptr);
        m_spD2DContext->FillRectangle(
            D2D1::RectF(0.0f, 0.0f, static_cast<FLOAT>(m_uWidth), static_cast<FLOAT>(m_uHeight)),
            spFillD2D.Get());
        m_spD2DContext->PopLayer();
    }
    else
    {
        m_spD2DContext->FillRectangle(
            D2D1::RectF(0.0f, 0.0f, static_cast<FLOAT>(m_uWidth), static_cast<FLOAT>(m_uHeight)),
            spFillD2D.Get());
    }

    if (fRestoreBrushXform)
    {
        spFillD2D->SetTransform(existingBrushXform);
    }

    PopContextClip(fClipPushed);
    OnContentModified();
    return S_OK;
}

HRESULT CD3D12RenderTargetBase::UploadVideoFrameToStreamingBitmap(
    IWGXBitmapSource *pSource,
    ComPtr<ID2D1Bitmap1> &spOutBitmap,
    UINT &uOutWidth,
    UINT &uOutHeight)
{
    spOutBitmap.Reset();
    uOutWidth = 0;
    uOutHeight = 0;

    if (!pSource || !m_spD2DContext)
    {
        return E_INVALIDARG;
    }

    UINT w = 0, h = 0;
    HRESULT hr = pSource->GetSize(&w, &h);
    if (FAILED(hr) || w == 0 || h == 0)
    {
        return FAILED(hr) ? hr : S_FALSE;
    }

    // Zero-copy fast path if the video frame is already D3D12-backed
    ComPtr<ID3D12BackedBitmap> spBacked;
    if (SUCCEEDED(pSource->QueryInterface(__uuidof(ID3D12BackedBitmap), &spBacked)) && spBacked)
    {
        spBacked->FlushSourceRenderTarget();
        if (SUCCEEDED(spBacked->GetD2DBitmapForContext(m_spD2DContext.Get(), &spOutBitmap)) && spOutBitmap)
        {
            uOutWidth = w;
            uOutHeight = h;
            return S_OK;
        }
    }

    MilPixelFormat::Enum fmt = MilPixelFormat::Undefined;
    hr = pSource->GetPixelFormat(&fmt);
    if (FAILED(hr))
    {
        return hr;
    }

    const UINT stride = w * 4u;
    const size_t totalBytes = static_cast<size_t>(stride) * h;
    if (m_uploadScratch.size() < totalBytes)
    {
        m_uploadScratch.resize(totalBytes);
    }

    D2D1_ALPHA_MODE alphaMode = D2D1_ALPHA_MODE_PREMULTIPLIED;
    WICRect rcFull = { 0, 0, static_cast<INT>(w), static_cast<INT>(h) };

    if (fmt == MilPixelFormat::PBGRA32bpp)
    {
        hr = pSource->CopyPixels(&rcFull, stride, static_cast<UINT>(totalBytes), m_uploadScratch.data());
        alphaMode = D2D1_ALPHA_MODE_PREMULTIPLIED;
    }
    else if (fmt == MilPixelFormat::BGR32bpp)
    {
        hr = pSource->CopyPixels(&rcFull, stride, static_cast<UINT>(totalBytes), m_uploadScratch.data());
        alphaMode = D2D1_ALPHA_MODE_IGNORE;
    }
    else if (fmt == MilPixelFormat::BGRA32bpp)
    {
        hr = pSource->CopyPixels(&rcFull, stride, static_cast<UINT>(totalBytes), m_uploadScratch.data());
        if (SUCCEEDED(hr))
        {
            BYTE *p = m_uploadScratch.data();
            for (size_t i = 0; i < totalBytes; i += 4)
            {
                const UINT a = p[i + 3];
                if (a < 255)
                {
                    p[i + 0] = static_cast<BYTE>((p[i + 0] * a + 127) / 255);
                    p[i + 1] = static_cast<BYTE>((p[i + 1] * a + 127) / 255);
                    p[i + 2] = static_cast<BYTE>((p[i + 2] * a + 127) / 255);
                }
            }
        }
        alphaMode = D2D1_ALPHA_MODE_PREMULTIPLIED;
    }
    else
    {
        IWICBitmapSource *pWicSrc = nullptr;
        IWICImagingFactory *pWicFactory = nullptr;
        IWICFormatConverter *pConverter = nullptr;
        hr = WrapInClosestBitmapInterface(pSource, &pWicSrc);
        if (SUCCEEDED(hr))
        {
            hr = CoCreateInstance(
                CLSID_WICImagingFactory,
                nullptr,
                CLSCTX_INPROC_SERVER,
                IID_IWICImagingFactory,
                reinterpret_cast<void **>(&pWicFactory));
        }
        if (SUCCEEDED(hr))
        {
            hr = pWicFactory->CreateFormatConverter(&pConverter);
        }
        if (SUCCEEDED(hr))
        {
            hr = pConverter->Initialize(
                pWicSrc,
                GUID_WICPixelFormat32bppPBGRA,
                WICBitmapDitherTypeNone,
                nullptr,
                0.0,
                WICBitmapPaletteTypeCustom);
        }
        if (SUCCEEDED(hr))
        {
            hr = pConverter->CopyPixels(&rcFull, stride, static_cast<UINT>(totalBytes), m_uploadScratch.data());
        }
        ReleaseInterfaceNoNULL(pConverter);
        ReleaseInterfaceNoNULL(pWicFactory);
        ReleaseInterfaceNoNULL(pWicSrc);
        alphaMode = D2D1_ALPHA_MODE_PREMULTIPLIED;
    }

    if (FAILED(hr))
    {
        return hr;
    }

    // Reuse streaming GPU bitmap in-place across 60fps video frames to avoid per-frame VRAM churn
    if (m_spVideoStreamingBitmap &&
        m_uVideoBmpWidth == w &&
        m_uVideoBmpHeight == h &&
        m_videoBmpAlphaMode == alphaMode)
    {
        if (m_fVideoBitmapUsedSinceFlush && m_fInDraw)
        {
            m_spD2DContext->Flush();
            m_fVideoBitmapUsedSinceFlush = false;
        }
        const D2D1_RECT_U rcDest = D2D1::RectU(0, 0, w, h);
        hr = m_spVideoStreamingBitmap->CopyFromMemory(&rcDest, m_uploadScratch.data(), stride);
    }
    else
    {
        m_spVideoStreamingBitmap.Reset();
        m_uVideoBmpWidth = 0;
        m_uVideoBmpHeight = 0;
        m_fVideoBitmapUsedSinceFlush = false;

        D2D1_BITMAP_PROPERTIES1 props = D2D1::BitmapProperties1(
            D2D1_BITMAP_OPTIONS_NONE,
            D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, alphaMode),
            96.0f,
            96.0f);
        hr = m_spD2DContext->CreateBitmap(
            D2D1::SizeU(w, h),
            m_uploadScratch.data(),
            stride,
            &props,
            &m_spVideoStreamingBitmap);
        if (SUCCEEDED(hr))
        {
            m_uVideoBmpWidth = w;
            m_uVideoBmpHeight = h;
            m_videoBmpAlphaMode = alphaMode;
        }
    }

    if (SUCCEEDED(hr))
    {
        spOutBitmap = m_spVideoStreamingBitmap;
        uOutWidth = w;
        uOutHeight = h;
    }
    return hr;
}

HRESULT CD3D12RenderTargetBase::DrawD2DBitmapInternal(
    CContextState *pContextState,
    ID2D1Bitmap1 *pBitmap,
    UINT uBmpWidth,
    UINT uBmpHeight,
    IMILEffectList *pIEffect)
{
    if (!pContextState || !pBitmap)
    {
        return E_INVALIDARG;
    }

    D2D1_MATRIX_3X2_F worldToDevice = MatrixToD2D(pContextState->WorldToDevice);
    float flAlpha = 1.0f;
    ComPtr<ID2D1Brush> spMask;
    if (pIEffect)
    {
        HRESULT hr = ExtractEffectsFromList(pIEffect, worldToDevice, flAlpha, spMask);
        if (FAILED(hr))
        {
            return hr;
        }
    }

    D2D1_RECT_F srcRect = D2D1::RectF(0.0f, 0.0f, static_cast<FLOAT>(uBmpWidth), static_cast<FLOAT>(uBmpHeight));
    if (pContextState->RenderState && pContextState->RenderState->Options.SourceRectValid)
    {
        const MilPointAndSizeL &sr = pContextState->RenderState->SourceRect;
        srcRect = D2D1::RectF(
            static_cast<FLOAT>(sr.X),
            static_cast<FLOAT>(sr.Y),
            static_cast<FLOAT>(sr.X + sr.Width),
            static_cast<FLOAT>(sr.Y + sr.Height));
    }

    D2D1_RECT_F destRect = srcRect;
    D2D1_INTERPOLATION_MODE interp = D2D1_INTERPOLATION_MODE_LINEAR;
    if (pContextState->RenderState)
    {
        interp = ToD2DInterpolationMode(pContextState->RenderState->InterpolationMode);
    }

    bool fClipPushed = PushContextClip(pContextState->AliasedClip);
    ApplyRenderState(pContextState);

    if (spMask)
    {
        m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
        m_spD2DContext->PushLayer(
            D2D1::LayerParameters1(
                D2D1::InfiniteRect(),
                nullptr,
                D2D1_ANTIALIAS_MODE_PER_PRIMITIVE,
                D2D1::IdentityMatrix(),
                flAlpha,
                spMask.Get(),
                D2D1_LAYER_OPTIONS1_NONE),
            nullptr);
        m_spD2DContext->SetTransform(worldToDevice);
        m_spD2DContext->DrawBitmap(pBitmap, &destRect, 1.0f, interp, &srcRect, nullptr);
        m_spD2DContext->PopLayer();
    }
    else
    {
        m_spD2DContext->SetTransform(worldToDevice);
        m_spD2DContext->DrawBitmap(pBitmap, &destRect, flAlpha, interp, &srcRect, nullptr);
    }

    PopContextClip(fClipPushed);
    OnContentModified();
    return S_OK;
}

HRESULT CD3D12RenderTargetBase::DrawD2DImageInternal(
    CContextState *pContextState,
    ID2D1Image *pImage,
    UINT uImgWidth,
    UINT uImgHeight,
    IMILEffectList *pIEffect)
{
    if (!pContextState || !pImage)
    {
        return E_INVALIDARG;
    }

    D2D1_MATRIX_3X2_F worldToDevice = MatrixToD2D(pContextState->WorldToDevice);
    float flAlpha = 1.0f;
    ComPtr<ID2D1Brush> spMask;
    if (pIEffect)
    {
        HRESULT hr = ExtractEffectsFromList(pIEffect, worldToDevice, flAlpha, spMask);
        if (FAILED(hr))
        {
            return hr;
        }
    }

    D2D1_RECT_F srcRect = D2D1::RectF(0.0f, 0.0f, static_cast<FLOAT>(uImgWidth), static_cast<FLOAT>(uImgHeight));
    if (pContextState->RenderState && pContextState->RenderState->Options.SourceRectValid)
    {
        const MilPointAndSizeL &sr = pContextState->RenderState->SourceRect;
        srcRect = D2D1::RectF(
            static_cast<FLOAT>(sr.X),
            static_cast<FLOAT>(sr.Y),
            static_cast<FLOAT>(sr.X + sr.Width),
            static_cast<FLOAT>(sr.Y + sr.Height));
    }

    D2D1_POINT_2F targetOffset = D2D1::Point2F(srcRect.left, srcRect.top);
    D2D1_INTERPOLATION_MODE interp = D2D1_INTERPOLATION_MODE_LINEAR;
    if (pContextState->RenderState)
    {
        interp = ToD2DInterpolationMode(pContextState->RenderState->InterpolationMode);
    }

    bool fClipPushed = PushContextClip(pContextState->AliasedClip);
    ApplyRenderState(pContextState);

    if (spMask || flAlpha < 1.0f)
    {
        m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
        m_spD2DContext->PushLayer(
            D2D1::LayerParameters1(
                D2D1::InfiniteRect(),
                nullptr,
                D2D1_ANTIALIAS_MODE_PER_PRIMITIVE,
                D2D1::IdentityMatrix(),
                flAlpha,
                spMask.Get(),
                D2D1_LAYER_OPTIONS1_NONE),
            nullptr);
        m_spD2DContext->SetTransform(worldToDevice);
        m_spD2DContext->DrawImage(pImage, &targetOffset, &srcRect, interp, D2D1_COMPOSITE_MODE_SOURCE_OVER);
        m_spD2DContext->PopLayer();
    }
    else
    {
        m_spD2DContext->SetTransform(worldToDevice);
        m_spD2DContext->DrawImage(pImage, &targetOffset, &srcRect, interp, D2D1_COMPOSITE_MODE_SOURCE_OVER);
    }

    PopContextClip(fClipPushed);
    OnContentModified();
    return S_OK;
}

STDMETHODIMP CD3D12RenderTargetBase::DrawBitmap(
    __inout_ecount(1) CContextState *pContextState,
    __inout_ecount(1) IWGXBitmapSource *pIBitmap,
    __inout_ecount_opt(1) IMILEffectList *pIEffect)
{
    if (!pContextState || !pIBitmap)
    {
        return E_INVALIDARG;
    }

    if (pContextState->AliasedClip.IsEmptyClip())
    {
        return S_OK;
    }

    HRESULT hr = EnsureBeginDraw();
    if (FAILED(hr))
    {
        return hr;
    }

    UINT w = 0, h = 0;
    pIBitmap->GetSize(&w, &h);

    ComPtr<ID2D1Image> spImg;
    bool fIsCommandList = false;
    hr = GetD2DImageForSource(pIBitmap, spImg, fIsCommandList);
    if (FAILED(hr) || !spImg)
    {
        return hr;
    }

    if (fIsCommandList)
    {
        return DrawD2DImageInternal(pContextState, spImg.Get(), w, h, pIEffect);
    }

    ComPtr<ID2D1Bitmap1> spBmp;
    hr = spImg.As(&spBmp);
    if (FAILED(hr) || !spBmp)
    {
        return FAILED(hr) ? hr : E_FAIL;
    }

    return DrawD2DBitmapInternal(pContextState, spBmp.Get(), w, h, pIEffect);
}

namespace
{
    bool IsEnvFlagEnabled(const wchar_t *pszName)
    {
        wchar_t buf[16] = {};
        DWORD len = GetEnvironmentVariableW(pszName, buf, _countof(buf));
        return (len > 0 && len < _countof(buf) && (buf[0] == L'1' || buf[0] == L't' || buf[0] == L'T'));
    }

    bool ForceWin10ColorFontFallback()
    {
        static const bool s_forceWin10 = IsEnvFlagEnabled(L"DOTNET_WPF_D3D12_FORCE_WIN10_COLOR_FONT");
        return s_forceWin10;
    }

    bool ForceEnableColorFonts()
    {
        static const bool s_forceColorFonts = IsEnvFlagEnabled(L"DOTNET_WPF_D3D12_COLOR_FONTS");
        return s_forceColorFonts;
    }
}

void CD3D12RenderTargetBase::DrawGlyphRunColorAware(
    D2D1_POINT_2F origin,
    const DWRITE_GLYPH_RUN &run,
    ID2D1Brush *pForegroundBrush,
    DWRITE_MEASURING_MODE measuringMode,
    const D2D1_MATRIX_3X2_F &worldToDevice,
    bool fEnableColorFont,
    UINT32 colorPaletteIndex)
{
    if (!fEnableColorFont)
    {
        m_spD2DContext->DrawGlyphRun(origin, &run, pForegroundBrush, measuringMode);
        return;
    }

    // Windows 11+ fast path: ID2D1DeviceContext7::DrawGlyphRunWithColorSupport natively renders
    // COLR v0, COLR v1 paint trees (Fluent 3D gradients), SVG, and CBDT/CBLC/sbix bitmaps.
    if (m_spD2DContext7 && !ForceWin10ColorFontFallback())
    {
        m_spD2DContext7->DrawGlyphRunWithColorSupport(
            origin,
            &run,
            nullptr,
            pForegroundBrush,
            nullptr,
            colorPaletteIndex,
            measuringMode,
            D2D1_COLOR_BITMAP_GLYPH_SNAP_OPTION_DEFAULT);
        return;
    }

    // Windows 10 (1607+) fallback: decompose via IDWriteFactory4::TranslateColorGlyphRun and
    // dispatch COLR layers, SVG glyphs, and color bitmap glyphs to ID2D1DeviceContext4.
    if (!m_spDWriteFactory4)
    {
        ComPtr<IDWriteFactory> spDWrite = CD3D12DeviceManager::GetInstance().GetDWriteFactory();
        if (spDWrite)
        {
            spDWrite.As(&m_spDWriteFactory4);
        }
    }

    if (m_spDWriteFactory4)
    {
        DWRITE_MATRIX dwMatrix = {
            worldToDevice.m11, worldToDevice.m12,
            worldToDevice.m21, worldToDevice.m22,
            worldToDevice.dx,  worldToDevice.dy
        };

        const DWRITE_GLYPH_IMAGE_FORMATS desiredFormats =
            DWRITE_GLYPH_IMAGE_FORMATS_TRUETYPE |
            DWRITE_GLYPH_IMAGE_FORMATS_CFF |
            DWRITE_GLYPH_IMAGE_FORMATS_COLR |
            DWRITE_GLYPH_IMAGE_FORMATS_SVG |
            DWRITE_GLYPH_IMAGE_FORMATS_PNG |
            DWRITE_GLYPH_IMAGE_FORMATS_JPEG |
            DWRITE_GLYPH_IMAGE_FORMATS_TIFF |
            DWRITE_GLYPH_IMAGE_FORMATS_PREMULTIPLIED_B8G8R8A8;

        ComPtr<IDWriteColorGlyphRunEnumerator1> spEnumerator;
        HRESULT hrTranslate = m_spDWriteFactory4->TranslateColorGlyphRun(
            origin,
            &run,
            nullptr,
            desiredFormats,
            measuringMode,
            &dwMatrix,
            colorPaletteIndex,
            &spEnumerator);

        if (SUCCEEDED(hrTranslate) && spEnumerator)
        {
            BOOL hasRun = FALSE;
            while (SUCCEEDED(spEnumerator->MoveNext(&hasRun)) && hasRun)
            {
                const DWRITE_COLOR_GLYPH_RUN1 *pColorRun = nullptr;
                if (FAILED(spEnumerator->GetCurrentRun(&pColorRun)) || !pColorRun)
                {
                    break;
                }

                D2D1_POINT_2F layerOrigin = D2D1::Point2F(
                    pColorRun->baselineOriginX,
                    pColorRun->baselineOriginY);

                switch (pColorRun->glyphImageFormat)
                {
                case DWRITE_GLYPH_IMAGE_FORMATS_PNG:
                case DWRITE_GLYPH_IMAGE_FORMATS_JPEG:
                case DWRITE_GLYPH_IMAGE_FORMATS_TIFF:
                case DWRITE_GLYPH_IMAGE_FORMATS_PREMULTIPLIED_B8G8R8A8:
                    if (m_spD2DContext4)
                    {
                        m_spD2DContext4->DrawColorBitmapGlyphRun(
                            pColorRun->glyphImageFormat,
                            layerOrigin,
                            &pColorRun->glyphRun,
                            pColorRun->measuringMode,
                            D2D1_COLOR_BITMAP_GLYPH_SNAP_OPTION_DEFAULT);
                    }
                    break;

                case DWRITE_GLYPH_IMAGE_FORMATS_SVG:
                    if (m_spD2DContext4)
                    {
                        m_spD2DContext4->DrawSvgGlyphRun(
                            layerOrigin,
                            &pColorRun->glyphRun,
                            pForegroundBrush,
                            nullptr,
                            colorPaletteIndex,
                            pColorRun->measuringMode);
                    }
                    break;

                case DWRITE_GLYPH_IMAGE_FORMATS_TRUETYPE:
                case DWRITE_GLYPH_IMAGE_FORMATS_CFF:
                case DWRITE_GLYPH_IMAGE_FORMATS_COLR:
                default:
                {
                    ID2D1Brush *pLayerBrush = pForegroundBrush;
                    if (pColorRun->paletteIndex != 0xFFFF)
                    {
                        if (!m_spColorGlyphBrush)
                        {
                            m_spD2DContext->CreateSolidColorBrush(
                                D2D1::ColorF(0, 0, 0, 1),
                                &m_spColorGlyphBrush);
                        }
                        if (m_spColorGlyphBrush)
                        {
                            m_spColorGlyphBrush->SetColor(D2D1::ColorF(
                                pColorRun->runColor.r,
                                pColorRun->runColor.g,
                                pColorRun->runColor.b,
                                pColorRun->runColor.a));
                            pLayerBrush = m_spColorGlyphBrush.Get();
                        }
                    }

                    m_spD2DContext->DrawGlyphRun(
                        layerOrigin,
                        &pColorRun->glyphRun,
                        pLayerBrush,
                        pColorRun->measuringMode);
                    break;
                }
                }
            }
            return;
        }
    }

    m_spD2DContext->DrawGlyphRun(origin, &run, pForegroundBrush, measuringMode);
}

STDMETHODIMP CD3D12RenderTargetBase::DrawGlyphs(
    __inout_ecount(1) DrawGlyphsParameters &pars)
{
    if (!pars.pContextState || !pars.pGlyphRun || !pars.pBrushRealizer)
    {
        return E_INVALIDARG;
    }

    if (pars.pContextState->AliasedClip.IsEmptyClip())
    {
        return S_OK;
    }

    CGlyphRunResource *pGlyphRun = pars.pGlyphRun;
    UINT16 glyphCount = pGlyphRun->GetGlyphCount();
    if (glyphCount == 0)
    {
        return S_OK;
    }

    IDWriteFont *pDWriteFont = pGlyphRun->GetIDWriteFontNoRef();
    if (!pDWriteFont)
    {
        return S_OK;
    }

    HRESULT hr = EnsureBeginDraw();
    if (FAILED(hr))
    {
        return hr;
    }

    D2D1_MATRIX_3X2_F worldToDevice = MatrixToD2D(pars.pContextState->WorldToDevice);
    ComPtr<ID2D1Brush> spBrush;
    hr = RealizeD2DBrush(pars.pBrushRealizer, pars.pBrushContext, pars.pContextState, worldToDevice, spBrush);
    if (FAILED(hr) || !spBrush)
    {
        return hr;
    }

    const bool fEnableColorFont =
        ForceEnableColorFonts() ||
        (pars.pContextState->RenderState &&
         pars.pContextState->RenderState->ColorFontMode == MilColorFontMode::Enabled);
    const UINT32 colorPaletteIndex =
        pars.pContextState->RenderState ? pars.pContextState->RenderState->ColorFontPaletteIndex : 0u;

    float flAlpha = 1.0f;
    ComPtr<ID2D1Brush> spMask;
    {
        IMILEffectList *pEffects = nullptr;
        hr = pars.pBrushRealizer->GetRealizedEffectsNoRef(&pEffects);
        if (SUCCEEDED(hr) && pEffects)
        {
            hr = ExtractEffectsFromList(pEffects, worldToDevice, flAlpha, spMask);
        }
        if (FAILED(hr))
        {
            return hr;
        }
    }

    // For color glyphs, OpenType CPAL palette colors ignore foreground brush opacity,
    // so attenuate via a D2D layer when flAlpha < 1 instead of folding alpha into spBrush.
    const bool fNeedOpacityLayer = (spMask != nullptr) || (fEnableColorFont && flAlpha < 1.0f);
    if (!fNeedOpacityLayer && flAlpha < 1.0f)
    {
        hr = ApplyBrushAlpha(spBrush, flAlpha);
        if (FAILED(hr)) return hr;
    }

    ComPtr<IDWriteFontFace> spFontFace;
    hr = GetOrCreateFontFace(pDWriteFont, spFontFace);
    if (FAILED(hr))
    {
        return hr;
    }

    DWRITE_GLYPH_RUN run = {};
    run.fontFace = spFontFace.Get();
    run.fontEmSize = pGlyphRun->GetFontSize();
    run.glyphCount = glyphCount;
    run.glyphIndices = pGlyphRun->GetGlyphIndices();
    run.glyphAdvances = pGlyphRun->GetGlyphAdvances();
    run.glyphOffsets = reinterpret_cast<const DWRITE_GLYPH_OFFSET *>(pGlyphRun->GetGlyphOffsets());
    run.isSideways = pGlyphRun->IsSideways() ? TRUE : FALSE;
    run.bidiLevel = pGlyphRun->GetBidiLevel();

    D2D1_TEXT_ANTIALIAS_MODE textAA = D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE;
    if (pars.pContextState->RenderState)
    {
        switch (pars.pContextState->RenderState->TextRenderingMode)
        {
        case MilTextRenderingMode::Aliased:
            textAA = D2D1_TEXT_ANTIALIAS_MODE_ALIASED;
            break;
        case MilTextRenderingMode::ClearType:
            textAA = (m_fClearTypeHint || !HasAlpha())
                ? D2D1_TEXT_ANTIALIAS_MODE_CLEARTYPE
                : D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE;
            break;
        case MilTextRenderingMode::Grayscale:
            textAA = D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE;
            break;
        case MilTextRenderingMode::Auto:
        default:
            textAA = (m_fClearTypeHint || !HasAlpha())
                ? D2D1_TEXT_ANTIALIAS_MODE_CLEARTYPE
                : D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE;
            break;
        }
    }

    bool fClipPushed = PushContextClip(pars.pContextState->AliasedClip);
    ApplyRenderState(pars.pContextState);
    if (textAA != m_lastTextAAMode)
    {
        m_spD2DContext->SetTextAntialiasMode(textAA);
        m_lastTextAAMode = textAA;
    }

    const MilPoint2F &origin = pGlyphRun->GetOrigin();
    const D2D1_POINT_2F d2dOrigin = D2D1::Point2F(origin.X, origin.Y);
    if (fNeedOpacityLayer)
    {
        m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
        m_spD2DContext->PushLayer(
            D2D1::LayerParameters1(
                D2D1::InfiniteRect(),
                nullptr,
                D2D1_ANTIALIAS_MODE_PER_PRIMITIVE,
                D2D1::IdentityMatrix(),
                flAlpha,
                spMask.Get(),
                D2D1_LAYER_OPTIONS1_NONE),
            nullptr);
        m_spD2DContext->SetTransform(worldToDevice);
        DrawGlyphRunColorAware(
            d2dOrigin,
            run,
            spBrush.Get(),
            pGlyphRun->GetMeasuringMode(),
            worldToDevice,
            fEnableColorFont,
            colorPaletteIndex);
        m_spD2DContext->PopLayer();
    }
    else
    {
        m_spD2DContext->SetTransform(worldToDevice);
        DrawGlyphRunColorAware(
            d2dOrigin,
            run,
            spBrush.Get(),
            pGlyphRun->GetMeasuringMode(),
            worldToDevice,
            fEnableColorFont,
            colorPaletteIndex);
    }

    PopContextClip(fClipPushed);
    OnContentModified();
    return S_OK;
}

HRESULT CD3D12RenderTargetBase::ResolveImplicitInputBitmap(
    IMILRenderTargetBitmap *pImplicitInputRTB,
    IWGXBitmap **ppOutBitmap)
{
    if (!ppOutBitmap)
    {
        return E_INVALIDARG;
    }

    *ppOutBitmap = nullptr;
    if (!pImplicitInputRTB)
    {
        return S_OK;
    }

    HRESULT hr = S_OK;
    CMetaBitmapRenderTarget *pMetaRT = nullptr;
    if (SUCCEEDED(pImplicitInputRTB->QueryInterface(
            IID_CMetaBitmapRenderTarget,
            reinterpret_cast<void **>(&pMetaRT))) && pMetaRT)
    {
        IMILRenderTargetBitmap *pSubRT = nullptr;
        hr = pMetaRT->GetCompatibleSubRenderTargetNoRef(
            GetRealizationCacheIndex(),
            m_associatedDisplay,
            &pSubRT);
        if (SUCCEEDED(hr) && pSubRT)
        {
            hr = pSubRT->GetBitmap(ppOutBitmap);
        }
        pMetaRT->Release();
        return hr;
    }

    return pImplicitInputRTB->GetBitmap(ppOutBitmap);
}

HRESULT CD3D12RenderTargetBase::GetOrCreateShaderEffectOutput(
    UINT width,
    UINT height,
    ID3D11RenderTargetView **ppOutRtv,
    ID2D1Bitmap1 **ppOutD2DBitmap)
{
    if (!ppOutRtv || !ppOutD2DBitmap || width == 0 || height == 0 || !m_spD2DContext)
    {
        return E_INVALIDARG;
    }

    for (size_t i = 0; i < m_shaderEffectOutputPool.size(); ++i)
    {
        ShaderEffectOutputEntry &entry = m_shaderEffectOutputPool[i];
        if (entry.width == width && entry.height == height)
        {
            *ppOutRtv = entry.spRtv.Get();
            (*ppOutRtv)->AddRef();
            *ppOutD2DBitmap = entry.spD2DBitmap.Get();
            (*ppOutD2DBitmap)->AddRef();
            return S_OK;
        }
    }

    ComPtr<ID3D11Device> spD3D11 = CD3D12DeviceManager::GetInstance().GetD3D11Device();
    if (!spD3D11)
    {
        return E_UNEXPECTED;
    }

    D3D11_TEXTURE2D_DESC desc = {};
    desc.Width = width;
    desc.Height = height;
    desc.MipLevels = 1;
    desc.ArraySize = 1;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.SampleDesc.Count = 1;
    desc.Usage = D3D11_USAGE_DEFAULT;
    desc.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;

    ShaderEffectOutputEntry entry = {};
    entry.width = width;
    entry.height = height;

    HRESULT hr = spD3D11->CreateTexture2D(&desc, nullptr, &entry.spTex);
    if (FAILED(hr))
    {
        return hr;
    }

    hr = spD3D11->CreateRenderTargetView(entry.spTex.Get(), nullptr, &entry.spRtv);
    if (FAILED(hr))
    {
        return hr;
    }

    ComPtr<IDXGISurface> spDxgiSurface;
    hr = entry.spTex.As(&spDxgiSurface);
    if (FAILED(hr))
    {
        return hr;
    }

    D2D1_BITMAP_PROPERTIES1 bmpProps = D2D1::BitmapProperties1(
        D2D1_BITMAP_OPTIONS_NONE,
        D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED),
        96.0f,
        96.0f);

    hr = m_spD2DContext->CreateBitmapFromDxgiSurface(spDxgiSurface.Get(), &bmpProps, &entry.spD2DBitmap);
    if (FAILED(hr))
    {
        return hr;
    }

    constexpr size_t kMaxEffectOutputPool = 8;
    if (m_shaderEffectOutputPool.size() >= kMaxEffectOutputPool)
    {
        m_shaderEffectOutputPool.erase(m_shaderEffectOutputPool.begin());
    }

    *ppOutRtv = entry.spRtv.Get();
    (*ppOutRtv)->AddRef();
    *ppOutD2DBitmap = entry.spD2DBitmap.Get();
    (*ppOutD2DBitmap)->AddRef();
    m_shaderEffectOutputPool.push_back(std::move(entry));
    return S_OK;
}

HRESULT CD3D12RenderTargetBase::ComposeBlurEffectGpu(
    CContextState *pContextState,
    CMILMatrix *pScaleTransform,
    CMilBlurEffectDuce *pBlurEffect,
    UINT uIntermediateWidth,
    UINT uIntermediateHeight,
    IWGXBitmap *pImplicitInput)
{
    if (!pImplicitInput || uIntermediateWidth == 0 || uIntermediateHeight == 0)
    {
        return S_OK;
    }

    UINT scaledRadius = 0;
    pBlurEffect->GetScaledRadius(pScaleTransform, &scaledRadius);

    const MilKernelType::Enum kernelType = pBlurEffect->GetKernelType();
    if (kernelType == MilKernelType::Box && scaledRadius > 9)
    {
        // D2D1 ConvolveMatrix caps kernel width at 20 (radius <= 9); fall back to SW for huge box blurs.
        return E_NOTIMPL;
    }

    HRESULT hr = EnsureBeginDraw();
    if (FAILED(hr))
    {
        return hr;
    }

    ComPtr<ID2D1Image> spInputImage;
    bool fIsCommandList = false;
    hr = GetD2DImageForSource(pImplicitInput, spInputImage, fIsCommandList, /*fAllowCache*/ false);
    if (FAILED(hr) || !spInputImage)
    {
        return FAILED(hr) ? hr : E_FAIL;
    }

    const FLOAT fW = static_cast<FLOAT>(uIntermediateWidth);
    const FLOAT fH = static_cast<FLOAT>(uIntermediateHeight);
    const D2D1_RECT_F srcRect = D2D1::RectF(0.0f, 0.0f, fW, fH);
    const D2D1_MATRIX_3X2_F worldToDevice = MatrixToD2D(pContextState->WorldToDevice);

    D2D1_INTERPOLATION_MODE interpMode = D2D1_INTERPOLATION_MODE_LINEAR;
    if (pContextState->RenderState &&
        pContextState->RenderState->InterpolationMode == MilBitmapInterpolationMode::NearestNeighbor &&
        pContextState->WorldToDevice.IsTranslateOrScale())
    {
        interpMode = D2D1_INTERPOLATION_MODE_NEAREST_NEIGHBOR;
    }

    bool fClipPushed = PushContextClip(pContextState->AliasedClip);
    ApplyRenderState(pContextState);
    m_spD2DContext->SetTransform(worldToDevice);

    if (scaledRadius == 0)
    {
        if (fIsCommandList)
        {
            const D2D1_POINT_2F zeroOffset = D2D1::Point2F(0.0f, 0.0f);
            m_spD2DContext->DrawImage(
                spInputImage.Get(),
                &zeroOffset,
                &srcRect,
                interpMode,
                D2D1_COMPOSITE_MODE_SOURCE_OVER);
        }
        else
        {
            ComPtr<ID2D1Bitmap1> spInputD2D;
            if (SUCCEEDED(spInputImage.As(&spInputD2D)) && spInputD2D)
            {
                m_spD2DContext->DrawBitmap(
                    spInputD2D.Get(),
                    &srcRect,
                    1.0f,
                    interpMode,
                    &srcRect,
                    nullptr);
            }
        }
        PopContextClip(fClipPushed);
        OnContentModified();
        return S_OK;
    }

    if (kernelType == MilKernelType::Box)
    {
        if (!m_spBoxBlurHEffect)
        {
            hr = m_spD2DContext->CreateEffect(CLSID_D2D1ConvolveMatrix, &m_spBoxBlurHEffect);
            if (FAILED(hr))
            {
                PopContextClip(fClipPushed);
                return hr;
            }
        }
        if (!m_spBoxBlurVEffect)
        {
            hr = m_spD2DContext->CreateEffect(CLSID_D2D1ConvolveMatrix, &m_spBoxBlurVEffect);
            if (FAILED(hr))
            {
                PopContextClip(fClipPushed);
                return hr;
            }
        }

        const UINT32 kernelLen = 2u * scaledRadius + 1u;
        const FLOAT weight = 1.0f / static_cast<FLOAT>(kernelLen);
        std::vector<FLOAT> kernel(kernelLen, weight);

        m_spBoxBlurHEffect->SetInput(0, spInputImage.Get());
        m_spBoxBlurHEffect->SetValue(D2D1_CONVOLVEMATRIX_PROP_KERNEL_SIZE_X, kernelLen);
        m_spBoxBlurHEffect->SetValue(D2D1_CONVOLVEMATRIX_PROP_KERNEL_SIZE_Y, 1u);
        m_spBoxBlurHEffect->SetValue(D2D1_CONVOLVEMATRIX_PROP_KERNEL_MATRIX, reinterpret_cast<const BYTE *>(kernel.data()), static_cast<UINT32>(kernel.size() * sizeof(FLOAT)));
        m_spBoxBlurHEffect->SetValue(D2D1_CONVOLVEMATRIX_PROP_BORDER_MODE, D2D1_BORDER_MODE_SOFT);
        m_spBoxBlurHEffect->SetValue(D2D1_CONVOLVEMATRIX_PROP_CLAMP_OUTPUT, FALSE);

        m_spBoxBlurVEffect->SetInputEffect(0, m_spBoxBlurHEffect.Get());
        m_spBoxBlurVEffect->SetValue(D2D1_CONVOLVEMATRIX_PROP_KERNEL_SIZE_X, 1u);
        m_spBoxBlurVEffect->SetValue(D2D1_CONVOLVEMATRIX_PROP_KERNEL_SIZE_Y, kernelLen);
        m_spBoxBlurVEffect->SetValue(D2D1_CONVOLVEMATRIX_PROP_KERNEL_MATRIX, reinterpret_cast<const BYTE *>(kernel.data()), static_cast<UINT32>(kernel.size() * sizeof(FLOAT)));
        m_spBoxBlurVEffect->SetValue(D2D1_CONVOLVEMATRIX_PROP_BORDER_MODE, D2D1_BORDER_MODE_SOFT);
        m_spBoxBlurVEffect->SetValue(D2D1_CONVOLVEMATRIX_PROP_CLAMP_OUTPUT, FALSE);

        const D2D1_POINT_2F zeroOffset = D2D1::Point2F(0.0f, 0.0f);
        m_spD2DContext->DrawImage(
            m_spBoxBlurVEffect.Get(),
            &zeroOffset,
            &srcRect,
            interpMode,
            D2D1_COMPOSITE_MODE_SOURCE_OVER);

        m_spBoxBlurVEffect->SetInput(0, nullptr);
        m_spBoxBlurHEffect->SetInput(0, nullptr);
    }
    else
    {
        if (!m_spGaussianBlurEffect)
        {
            hr = m_spD2DContext->CreateEffect(CLSID_D2D1GaussianBlur, &m_spGaussianBlurEffect);
            if (FAILED(hr))
            {
                PopContextClip(fClipPushed);
                return hr;
            }
        }

        const FLOAT stdDev = static_cast<FLOAT>(scaledRadius) / 3.0f;
        const D2D1_GAUSSIANBLUR_OPTIMIZATION opt =
            (pBlurEffect->GetRenderingBias() == MilEffectRenderingBias::Quality)
                ? D2D1_GAUSSIANBLUR_OPTIMIZATION_QUALITY
                : D2D1_GAUSSIANBLUR_OPTIMIZATION_BALANCED;

        m_spGaussianBlurEffect->SetInput(0, spInputImage.Get());
        m_spGaussianBlurEffect->SetValue(D2D1_GAUSSIANBLUR_PROP_STANDARD_DEVIATION, stdDev);
        m_spGaussianBlurEffect->SetValue(D2D1_GAUSSIANBLUR_PROP_BORDER_MODE, D2D1_BORDER_MODE_SOFT);
        m_spGaussianBlurEffect->SetValue(D2D1_GAUSSIANBLUR_PROP_OPTIMIZATION, opt);

        const D2D1_POINT_2F zeroOffset = D2D1::Point2F(0.0f, 0.0f);
        m_spD2DContext->DrawImage(
            m_spGaussianBlurEffect.Get(),
            &zeroOffset,
            &srcRect,
            interpMode,
            D2D1_COMPOSITE_MODE_SOURCE_OVER);

        m_spGaussianBlurEffect->SetInput(0, nullptr);
    }

    PopContextClip(fClipPushed);
    OnContentModified();
    MaybeFlushEffectsBatch(!fIsCommandList);
    return S_OK;
}

HRESULT CD3D12RenderTargetBase::ComposeDropShadowEffectGpu(
    CContextState *pContextState,
    CMILMatrix *pScaleTransform,
    CMilDropShadowEffectDuce *pDropShadow,
    UINT uIntermediateWidth,
    UINT uIntermediateHeight,
    IWGXBitmap *pImplicitInput)
{
    if (!pImplicitInput || uIntermediateWidth == 0 || uIntermediateHeight == 0)
    {
        return S_OK;
    }

    HRESULT hr = EnsureBeginDraw();
    if (FAILED(hr))
    {
        return hr;
    }

    ComPtr<ID2D1Image> spInputImage;
    bool fIsCommandList = false;
    hr = GetD2DImageForSource(pImplicitInput, spInputImage, fIsCommandList, /*fAllowCache*/ false);
    if (FAILED(hr) || !spInputImage)
    {
        return FAILED(hr) ? hr : E_FAIL;
    }

    const FLOAT fW = static_cast<FLOAT>(uIntermediateWidth);
    const FLOAT fH = static_cast<FLOAT>(uIntermediateHeight);
    const D2D1_RECT_F srcRect = D2D1::RectF(0.0f, 0.0f, fW, fH);
    const D2D1_MATRIX_3X2_F worldToDevice = MatrixToD2D(pContextState->WorldToDevice);

    D2D1_INTERPOLATION_MODE interpMode = D2D1_INTERPOLATION_MODE_LINEAR;
    if (pContextState->RenderState &&
        pContextState->RenderState->InterpolationMode == MilBitmapInterpolationMode::NearestNeighbor &&
        pContextState->WorldToDevice.IsTranslateOrScale())
    {
        interpMode = D2D1_INTERPOLATION_MODE_NEAREST_NEIGHBOR;
    }

    const float opacity = Clamp01(static_cast<float>(pDropShadow->GetOpacity()));
    bool fClipPushed = PushContextClip(pContextState->AliasedClip);
    ApplyRenderState(pContextState);
    m_spD2DContext->SetTransform(worldToDevice);

    if (opacity > 0.0f)
    {
        if (!m_spDropShadowEffect)
        {
            hr = m_spD2DContext->CreateEffect(CLSID_D2D1Shadow, &m_spDropShadowEffect);
            if (FAILED(hr))
            {
                PopContextClip(fClipPushed);
                return hr;
            }
        }

        double blurRadiusD = pDropShadow->GetBlurRadius();
        UINT localRadius = (blurRadiusD > 0.0) ? static_cast<UINT>(ceil(blurRadiusD)) : 0u;
        UINT scaledRadius = 0;
        CMilBlurEffectDuce::ApplyRadiusScaling(pScaleTransform, localRadius, &scaledRadius);

        // NOTE: DropShadowEffect::GetColor() is already in sRGB [0..1] (NOT scRGB),
        // matching DropShadowEffect.cpp::SetupShader and ConvertColor.
        const MilColorF srgbColor = pDropShadow->GetColor();
        const D2D1_VECTOR_4F shadowColor = D2D1::Vector4F(
            Clamp01(srgbColor.r),
            Clamp01(srgbColor.g),
            Clamp01(srgbColor.b),
            opacity);

        const D2D1_SHADOW_OPTIMIZATION opt =
            (pDropShadow->GetRenderingBias() == MilEffectRenderingBias::Quality)
                ? D2D1_SHADOW_OPTIMIZATION_QUALITY
                : D2D1_SHADOW_OPTIMIZATION_BALANCED;

        m_spDropShadowEffect->SetInput(0, spInputImage.Get());
        m_spDropShadowEffect->SetValue(D2D1_SHADOW_PROP_BLUR_STANDARD_DEVIATION, static_cast<FLOAT>(scaledRadius) / 3.0f);
        m_spDropShadowEffect->SetValue(D2D1_SHADOW_PROP_COLOR, shadowColor);
        m_spDropShadowEffect->SetValue(D2D1_SHADOW_PROP_OPTIMIZATION, opt);

        // CalculateOffset returns +Y UP; negate Y for Direct2D (+Y DOWN).
        // Shifting the shadow by (+offsetX, -offsetY) and clipping to [0, 0, fW, fH]
        // is equivalent to sampling the shadow image at [-offsetX, +offsetY, fW - offsetX, fH + offsetY]
        // with targetOffset (0, 0) — eliminating an entire CLSID_D2D12DAffineTransform pass.
        float offsetX = 0.0f;
        float offsetY = 0.0f;
        pDropShadow->CalculateOffset(true, pScaleTransform, &offsetX, &offsetY);

        const D2D1_POINT_2F zeroOffset = D2D1::Point2F(0.0f, 0.0f);
        const D2D1_RECT_F shadowSrcRect = D2D1::RectF(-offsetX, offsetY, fW - offsetX, fH + offsetY);
        m_spD2DContext->DrawImage(
            m_spDropShadowEffect.Get(),
            &zeroOffset,
            &shadowSrcRect,
            interpMode,
            D2D1_COMPOSITE_MODE_SOURCE_OVER);

        m_spDropShadowEffect->SetInput(0, nullptr);
    }

    if (fIsCommandList)
    {
        const D2D1_POINT_2F zeroOffset = D2D1::Point2F(0.0f, 0.0f);
        m_spD2DContext->DrawImage(
            spInputImage.Get(),
            &zeroOffset,
            &srcRect,
            interpMode,
            D2D1_COMPOSITE_MODE_SOURCE_OVER);
    }
    else
    {
        ComPtr<ID2D1Bitmap1> spInputD2D;
        if (SUCCEEDED(spInputImage.As(&spInputD2D)) && spInputD2D)
        {
            m_spD2DContext->DrawBitmap(
                spInputD2D.Get(),
                &srcRect,
                1.0f,
                interpMode,
                &srcRect,
                nullptr);
        }
    }

    PopContextClip(fClipPushed);
    OnContentModified();
    MaybeFlushEffectsBatch(!fIsCommandList);
    return S_OK;
}

HRESULT CD3D12RenderTargetBase::ComposeShaderEffectGpu(
    CContextState *pContextState,
    CMILMatrix *pScaleTransform,
    CMilShaderEffectDuce *pShaderEffect,
    UINT uIntermediateWidth,
    UINT uIntermediateHeight,
    IWGXBitmap *pImplicitInput)
{
    if (uIntermediateWidth == 0 || uIntermediateHeight == 0)
    {
        return S_OK;
    }

    CD3D12ShaderEffectPipeline *pPipeline = CD3D12DeviceManager::GetInstance().GetShaderEffectPipeline();
    if (!pPipeline)
    {
        return E_NOTIMPL;
    }

    HRESULT hr = EnsureBeginDraw();
    if (FAILED(hr))
    {
        return hr;
    }

    // Resolve implicit input texture (zero-copy when backed by CD3D12BitmapRenderTarget)
    ComPtr<ID3D11Texture2D> spImplicitInputTex;
    if (pImplicitInput)
    {
        ComPtr<ID3D12BackedBitmap> spBacked;
        if (SUCCEEDED(pImplicitInput->QueryInterface(
                __uuidof(ID3D12BackedBitmap),
                reinterpret_cast<void **>(spBacked.GetAddressOf()))) && spBacked)
        {
            hr = spBacked->GetD3D11Texture(&spImplicitInputTex);
            if (FAILED(hr))
            {
                return hr;
            }
        }
        else
        {
            // Non-D3D12 IWGXBitmap fallback: upload into a temporary D3D11 texture
            UINT bw = 0, bh = 0;
            if (SUCCEEDED(pImplicitInput->GetSize(&bw, &bh)) && bw > 0 && bh > 0)
            {
                UINT stride = bw * 4u;
                std::vector<BYTE> pixels(static_cast<size_t>(stride) * bh);
                if (SUCCEEDED(pImplicitInput->CopyPixels(nullptr, stride, static_cast<UINT>(pixels.size()), pixels.data())))
                {
                    ComPtr<ID3D11Device> spD3D11 = CD3D12DeviceManager::GetInstance().GetD3D11Device();
                    if (spD3D11)
                    {
                        D3D11_TEXTURE2D_DESC td = {};
                        td.Width = bw;
                        td.Height = bh;
                        td.MipLevels = 1;
                        td.ArraySize = 1;
                        td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
                        td.SampleDesc.Count = 1;
                        td.Usage = D3D11_USAGE_IMMUTABLE;
                        td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
                        D3D11_SUBRESOURCE_DATA init = { pixels.data(), stride, 0 };
                        hr = spD3D11->CreateTexture2D(&td, &init, &spImplicitInputTex);
                        if (FAILED(hr))
                        {
                            return hr;
                        }
                    }
                }
            }
        }
    }

    ComPtr<ID3D11RenderTargetView> spOutputRtv;
    ComPtr<ID2D1Bitmap1> spOutputBmp;
    hr = GetOrCreateShaderEffectOutput(uIntermediateWidth, uIntermediateHeight, &spOutputRtv, &spOutputBmp);
    if (FAILED(hr))
    {
        return hr;
    }

    // Flush queued D2D commands on this RT so prior draws into pImplicitInput or reads of
    // spOutputBmp complete before the isolated D3D11 ShaderEffect pass runs.
    hr = m_spD2DContext->Flush();
    if (FAILED(hr))
    {
        return hr;
    }

    hr = pPipeline->ExecuteShaderEffect(
        pShaderEffect,
        pContextState,
        this,
        pScaleTransform,
        uIntermediateWidth,
        uIntermediateHeight,
        spImplicitInputTex.Get(),
        spOutputRtv.Get());
    if (FAILED(hr))
    {
        return hr;
    }

    // Composite the shader's GPU output texture onto this D2D target under WorldToDevice & AliasedClip
    const FLOAT fW = static_cast<FLOAT>(uIntermediateWidth);
    const FLOAT fH = static_cast<FLOAT>(uIntermediateHeight);
    const D2D1_RECT_F srcRect = D2D1::RectF(0.0f, 0.0f, fW, fH);
    const D2D1_MATRIX_3X2_F worldToDevice = MatrixToD2D(pContextState->WorldToDevice);

    D2D1_INTERPOLATION_MODE interpMode = D2D1_INTERPOLATION_MODE_LINEAR;
    if (pContextState->RenderState &&
        pContextState->RenderState->InterpolationMode == MilBitmapInterpolationMode::NearestNeighbor &&
        pContextState->WorldToDevice.IsTranslateOrScale())
    {
        interpMode = D2D1_INTERPOLATION_MODE_NEAREST_NEIGHBOR;
    }

    bool fClipPushed = PushContextClip(pContextState->AliasedClip);
    ApplyRenderState(pContextState);
    m_spD2DContext->SetTransform(worldToDevice);
    m_spD2DContext->DrawBitmap(
        spOutputBmp.Get(),
        &srcRect,
        1.0f,
        interpMode,
        &srcRect,
        nullptr);
    PopContextClip(fClipPushed);
    OnContentModified();
    MaybeFlushEffectsBatch();
    return S_OK;
}

HRESULT CD3D12RenderTargetBase::ComposeEffectSw(
    CContextState *pContextState,
    CMILMatrix *pScaleTransform,
    CMilEffectDuce *pEffect,
    UINT uIntermediateWidth,
    UINT uIntermediateHeight,
    IWGXBitmap *pImplicitInput)
{
    IMILRenderTargetBitmap *pSwRTB = nullptr;
    IWGXBitmap *pEffectOutput = nullptr;

    HRESULT hr = CSwRenderTargetBitmap::Create(
        m_uWidth,
        m_uHeight,
        MilPixelFormat::PBGRA32bpp,
        96.0f,
        96.0f,
        DisplayId::None,
        &pSwRTB
        DBG_STEP_RENDERING_COMMA_PARAM(NULL));

    if (SUCCEEDED(hr) && pSwRTB)
    {
        static const MilColorF kTransparent = { 0.0f, 0.0f, 0.0f, 0.0f };
        pSwRTB->Clear(&kTransparent, nullptr);

        CSwRenderTargetBitmap *pSwBitmapRT = static_cast<CSwRenderTargetBitmap *>(pSwRTB);
        hr = pEffect->ApplyEffectSw(
            pContextState,
            pSwBitmapRT,
            pScaleTransform,
            uIntermediateWidth,
            uIntermediateHeight,
            pImplicitInput);

        if (SUCCEEDED(hr))
        {
            hr = pSwRTB->GetBitmap(&pEffectOutput);
        }

        if (SUCCEEDED(hr) && pEffectOutput)
        {
            hr = EnsureBeginDraw();
            if (SUCCEEDED(hr))
            {
                ComPtr<ID2D1Bitmap1> spEffectD2D;
                hr = GetD2DBitmapForSource(pEffectOutput, spEffectD2D, /*fAllowCache*/ false);
                if (SUCCEEDED(hr) && spEffectD2D)
                {
                    D2D1_RECT_F fullRect = D2D1::RectF(
                        0.0f, 0.0f,
                        static_cast<FLOAT>(m_uWidth),
                        static_cast<FLOAT>(m_uHeight));
                    m_spD2DContext->SetAntialiasMode(D2D1_ANTIALIAS_MODE_ALIASED);
                    m_spD2DContext->SetPrimitiveBlend(D2D1_PRIMITIVE_BLEND_SOURCE_OVER);
                    m_fStateValid = false;
                    m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
                    m_spD2DContext->DrawBitmap(
                        spEffectD2D.Get(),
                        &fullRect,
                        1.0f,
                        D2D1_INTERPOLATION_MODE_NEAREST_NEIGHBOR,
                        &fullRect,
                        nullptr);
                }
            }
        }
    }

    ReleaseInterfaceNoNULL(pEffectOutput);
    ReleaseInterfaceNoNULL(pSwRTB);
    OnContentModified();
    return hr;
}

STDMETHODIMP CD3D12RenderTargetBase::ComposeEffect(
    __inout_ecount(1) CContextState *pContextState,
    __in_ecount(1) CMILMatrix *pScaleTransform,
    __inout_ecount(1) CMilEffectDuce *pEffect,
    UINT uIntermediateWidth,
    UINT uIntermediateHeight,
    __in_opt IMILRenderTargetBitmap *pImplicitInputRTB)
{
    if (!pContextState || !pEffect)
    {
        return E_INVALIDARG;
    }

    if (m_uWidth == 0 || m_uHeight == 0 || pContextState->AliasedClip.IsEmptyClip())
    {
        return S_OK;
    }

    // Nested effects recorded onto a command-list RT reuse cached ID2D1Effect instances /
    // shader output textures, so materialize this target to a GPU texture first.
    if (m_fCommandListMode)
    {
        HRESULT hrMat = MaterializeCommandListToTexture();
        if (FAILED(hrMat))
        {
            return hrMat;
        }
    }

    IWGXBitmap *pIImplicitInput = nullptr;
    HRESULT hr = ResolveImplicitInputBitmap(pImplicitInputRTB, &pIImplicitInput);
    if (FAILED(hr))
    {
        return hr;
    }

    // Honor explicit SoftwareOnly render mode on ShaderEffect by running ApplyEffectSw.
    const bool forceSoftware =
        (pEffect->GetShaderRenderMode() == ShaderEffectShaderRenderMode::SoftwareOnly);

    bool handledOnGpu = false;
    if (!forceSoftware)
    {
        if (pEffect->IsOfType(TYPE_BLUREFFECT))
        {
            hr = ComposeBlurEffectGpu(
                pContextState,
                pScaleTransform,
                DYNCAST(CMilBlurEffectDuce, pEffect),
                uIntermediateWidth,
                uIntermediateHeight,
                pIImplicitInput);
            if (SUCCEEDED(hr))
            {
                handledOnGpu = true;
            }
        }
        else if (pEffect->IsOfType(TYPE_DROPSHADOWEFFECT))
        {
            hr = ComposeDropShadowEffectGpu(
                pContextState,
                pScaleTransform,
                DYNCAST(CMilDropShadowEffectDuce, pEffect),
                uIntermediateWidth,
                uIntermediateHeight,
                pIImplicitInput);
            if (SUCCEEDED(hr))
            {
                handledOnGpu = true;
            }
        }
        else if (pEffect->IsOfType(TYPE_SHADEREFFECT))
        {
            hr = ComposeShaderEffectGpu(
                pContextState,
                pScaleTransform,
                DYNCAST(CMilShaderEffectDuce, pEffect),
                uIntermediateWidth,
                uIntermediateHeight,
                pIImplicitInput);
            if (SUCCEEDED(hr))
            {
                handledOnGpu = true;
            }
        }
    }

    if (!handledOnGpu)
    {
        hr = ComposeEffectSw(
            pContextState,
            pScaleTransform,
            pEffect,
            uIntermediateWidth,
            uIntermediateHeight,
            pIImplicitInput);
    }

    ReleaseInterfaceNoNULL(pIImplicitInput);
    return hr;
}

STDMETHODIMP CD3D12RenderTargetBase::DrawMesh3D(
    __inout_ecount(1) CContextState *pContextState,
    __inout_ecount_opt(1) BrushContext *pBrushContext,
    __inout_ecount(1) CMILMesh3D *pMesh3D,
    __inout_ecount_opt(1) CMILShader *pShader,
    __inout_ecount_opt(1) IMILEffectList *pIEffect)
{
    if (!m_fIn3D || !pContextState || !pMesh3D || !pShader)
    {
        return S_OK;
    }

    if (m_rc3DBounds.left >= m_rc3DBounds.right ||
        m_rc3DBounds.top >= m_rc3DBounds.bottom ||
        pContextState->AliasedClip.IsEmptyClip())
    {
        return S_OK;
    }

    HRESULT hr = EnsureBeginDraw();
    if (FAILED(hr))
    {
        return hr;
    }

    CD3D12Mesh3DPipeline *pPipeline = CD3D12DeviceManager::GetInstance().GetMesh3DPipeline();
    if (!pPipeline)
    {
        return S_OK;
    }

    hr = Ensure3DSurfaces(m_u3DDesiredSampleCount);
    if (FAILED(hr))
    {
        return hr;
    }

    if (!m_f3DCleared)
    {
        if (m_f3DResolvedBoundInD2D && m_spD2DContext && m_fInDraw)
        {
            m_spD2DContext->Flush();
            m_f3DResolvedBoundInD2D = false;
        }
        hr = pPipeline->Clear3DTargets(
            m_sp3DColorRtv.Get(),
            m_f3DUseZBuffer ? m_sp3DDepthDsv.Get() : nullptr,
            m_f3DUseZBuffer,
            m_fl3DClearZ);
        if (FAILED(hr))
        {
            return hr;
        }
        m_f3DCleared = true;
    }

    UNREFERENCED_PARAMETER(pIEffect);
    hr = pPipeline->DrawMesh3D(
        this,
        pContextState,
        pBrushContext,
        pMesh3D,
        pShader,
        m_sp3DColorRtv.Get(),
        m_f3DUseZBuffer ? m_sp3DDepthDsv.Get() : nullptr,
        m_uWidth,
        m_uHeight,
        m_rc3DBounds,
        m_f3DUseZBuffer,
        m_u3DSampleCount > 1u);

    if (SUCCEEDED(hr))
    {
        m_f3DHasContent = true;
        OnContentModified();
    }
    return hr;
}

STDMETHODIMP CD3D12RenderTargetBase::DrawVideo(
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

    HRESULT hr = S_OK;
    IWGXBitmapSource *pFrameBitmap = nullptr;
    bool fEndRenderRequired = false;

    if (pIBitmapSource == nullptr && pSurfaceRenderer != nullptr)
    {
        // Request decoded video frame from MediaPlayer / EVR (mirrors CSwRenderTargetSurface::DrawVideo)
        hr = pSurfaceRenderer->BeginRender(nullptr, &pFrameBitmap);
        if (SUCCEEDED(hr))
        {
            fEndRenderRequired = true;
            pIBitmapSource = pFrameBitmap;
        }
    }

    if (SUCCEEDED(hr) && pIBitmapSource != nullptr)
    {
        if (m_fCommandListMode)
        {
            hr = MaterializeCommandListToTexture();
        }
        if (SUCCEEDED(hr))
        {
            hr = EnsureBeginDraw();
        }
        if (SUCCEEDED(hr))
        {
            bool fSavedPrefilter = false;
            if (pContextState->RenderState)
            {
                fSavedPrefilter = pContextState->RenderState->PrefilterEnable;
                pContextState->RenderState->PrefilterEnable = false;
            }

            ComPtr<ID2D1Bitmap1> spVideoBmp;
            UINT w = 0, h = 0;
            hr = UploadVideoFrameToStreamingBitmap(pIBitmapSource, spVideoBmp, w, h);
            if (SUCCEEDED(hr) && spVideoBmp && w > 0 && h > 0)
            {
                hr = DrawD2DBitmapInternal(pContextState, spVideoBmp.Get(), w, h, pIEffect);
                if (spVideoBmp.Get() == m_spVideoStreamingBitmap.Get())
                {
                    m_fVideoBitmapUsedSinceFlush = true;
                }
                if (fEndRenderRequired && m_spD2DContext)
                {
                    // Submit batched D2D DrawBitmap commands to D3D11On12 before EndRender()
                    // releases the wrapped video frame resource back to D3D12_RESOURCE_STATE_COMMON.
                    m_spD2DContext->Flush();
                }
            }
            else if (hr == S_FALSE)
            {
                hr = S_OK;
            }

            if (pContextState->RenderState)
            {
                pContextState->RenderState->PrefilterEnable = fSavedPrefilter;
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
    return hr;
}

STDMETHODIMP CD3D12RenderTargetBase::BeginLayer(
    __in_ecount(1) MilRectF const &LayerBounds,
    MilAntiAliasMode::Enum AntiAliasMode,
    __in_ecount_opt(1) IShapeData const *pGeometricMask,
    __in_ecount_opt(1) CMILMatrix const *pGeometricMaskToTarget,
    FLOAT flAlphaScale,
    __in_ecount_opt(1) CBrushRealizer *pAlphaMask)
{
    HRESULT hr = EnsureBeginDraw();
    if (FAILED(hr))
    {
        return hr;
    }

    D2D1_MATRIX_3X2_F maskTransform = D2D1::Matrix3x2F::Identity();
    if (pGeometricMaskToTarget)
    {
        maskTransform = MatrixToD2D(*pGeometricMaskToTarget);
    }

    D2D1_ANTIALIAS_MODE d2dAA =
        (AntiAliasMode == MilAntiAliasMode::None)
            ? D2D1_ANTIALIAS_MODE_ALIASED
            : D2D1_ANTIALIAS_MODE_PER_PRIMITIVE;

    // Fast path: pure axis-aligned rectangular clip with no opacity/alpha mask avoids allocating
    // an offscreen GPU layer surface entirely.
    if (flAlphaScale >= 1.0f && !pAlphaMask)
    {
        bool fCanUseAxisClip = false;
        D2D1_RECT_F clipRc = D2D1::RectF(
            LayerBounds.left, LayerBounds.top, LayerBounds.right, LayerBounds.bottom);

        if (!pGeometricMask)
        {
            fCanUseAxisClip = true;
        }
        else if (pGeometricMask->GetFigureCount() == 1 &&
                 pGeometricMask->GetFigure(0).IsAxisAlignedRectangle() &&
                 pGeometricMask->GetFigure(0).IsFillable() &&
                 fabsf(maskTransform._12) < 1e-5f &&
                 fabsf(maskTransform._21) < 1e-5f)
        {
            MilRectF rcMask = {};
            pGeometricMask->GetFigure(0).GetAsWellOrderedRectangle(rcMask);
            FLOAT x0 = rcMask.left   * maskTransform._11 + maskTransform._31;
            FLOAT x1 = rcMask.right  * maskTransform._11 + maskTransform._31;
            FLOAT y0 = rcMask.top    * maskTransform._22 + maskTransform._32;
            FLOAT y1 = rcMask.bottom * maskTransform._22 + maskTransform._32;
            if (x0 > x1) std::swap(x0, x1);
            if (y0 > y1) std::swap(y0, y1);

            clipRc.left   = std::max<FLOAT>(clipRc.left,   x0);
            clipRc.top    = std::max<FLOAT>(clipRc.top,    y0);
            clipRc.right  = std::min<FLOAT>(clipRc.right,  x1);
            clipRc.bottom = std::min<FLOAT>(clipRc.bottom, y1);
            if (clipRc.right < clipRc.left) clipRc.right = clipRc.left;
            if (clipRc.bottom < clipRc.top) clipRc.bottom = clipRc.top;
            fCanUseAxisClip = true;
        }

        if (fCanUseAxisClip)
        {
            m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
            m_spD2DContext->PushAxisAlignedClip(clipRc, d2dAA);
            m_layerStack.push_back({ true, clipRc, d2dAA });
            return S_OK;
        }
    }

    ComPtr<ID2D1PathGeometry> spMaskGeom;
    if (pGeometricMask)
    {
        hr = CreateD2DPathGeometry(pGeometricMask, spMaskGeom);
        if (FAILED(hr))
        {
            return hr;
        }
    }

    ComPtr<ID2D1Brush> spOpacityBrush;
    if (pAlphaMask)
    {
        // Opacity mask brush must be dedicated (never a reusable fill/stroke slot) because D2D
        // samples it at PopLayer() after arbitrary inner DrawPath calls.
        CMILBrush *pMilBrush = pAlphaMask->GetRealizedBrushNoRef(false);
        if (pMilBrush)
        {
            CreateD2DBrushFromMILBrush(
                pMilBrush,
                nullptr,
                D2D1::Matrix3x2F::Identity(),
                spOpacityBrush,
                /*fUseAltSolidSlot*/ false,
                /*fAllowReusableSlot*/ false);
        }
    }

    // Direct2D forbids INITIALIZE_FROM_BACKGROUND when opacity < 1 or an opacityBrush is set,
    // because multiplying the copied background by alpha and blending it again corrupts colors.
    D2D1_LAYER_OPTIONS1 layerOptions =
        ((m_fClearTypeHint || !HasAlpha()) && flAlphaScale >= 1.0f && !spOpacityBrush)
            ? D2D1_LAYER_OPTIONS1_INITIALIZE_FROM_BACKGROUND
            : D2D1_LAYER_OPTIONS1_NONE;

    D2D1_LAYER_PARAMETERS1 params = D2D1::LayerParameters1(
        D2D1::RectF(LayerBounds.left, LayerBounds.top, LayerBounds.right, LayerBounds.bottom),
        spMaskGeom.Get(),
        d2dAA,
        maskTransform,
        Clamp01(flAlphaScale),
        spOpacityBrush.Get(),
        layerOptions);

    m_spD2DContext->SetTransform(D2D1::Matrix3x2F::Identity());
    m_spD2DContext->PushLayer(params, nullptr);
    m_layerStack.push_back({ false, D2D1::RectF(0, 0, 0, 0), d2dAA });
    return S_OK;
}

STDMETHODIMP CD3D12RenderTargetBase::EndLayer()
{
    if (m_spD2DContext && m_fInDraw && !m_layerStack.empty())
    {
        PopTopLayerEntry();
        OnContentModified();
    }
    return S_OK;
}

STDMETHODIMP_(void) CD3D12RenderTargetBase::EndAndIgnoreAllLayers()
{
    if (m_spD2DContext && m_fInDraw)
    {
        while (!m_layerStack.empty())
        {
            PopTopLayerEntry();
        }
    }
}

STDMETHODIMP CD3D12RenderTargetBase::GetType(__out DWORD *pRenderTargetType)
{
    if (!pRenderTargetType)
    {
        return E_INVALIDARG;
    }
    *pRenderTargetType = HWRasterRenderTarget;
    return S_OK;
}

STDMETHODIMP CD3D12RenderTargetBase::SetClearTypeHint(__in bool forceClearType)
{
    m_fClearTypeHint = forceClearType;
    return S_OK;
}

UINT CD3D12RenderTargetBase::GetRealizationCacheIndex()
{
    return CMILResourceCache::SwRealizationCacheIndex;
}

STDMETHODIMP CD3D12RenderTargetBase::GetNumQueuedPresents(__out_ecount(1) UINT *puNumQueuedPresents)
{
    if (!puNumQueuedPresents)
    {
        return E_INVALIDARG;
    }
    *puNumQueuedPresents = 0;
    return S_OK;
}

STDMETHODIMP CD3D12RenderTargetBase::CreateRenderTargetBitmap(
    UINT width,
    UINT height,
    IntermediateRTUsage usageInfo,
    MilRTInitialization::Flags dwFlags,
    __deref_out_ecount(1) IMILRenderTargetBitmap **ppIRenderTargetBitmap,
    __in_opt DynArray<bool> const *pActiveDisplays)
{
    UNREFERENCED_PARAMETER(pActiveDisplays);

    SetUsedToCreateHardwareRT();

    // Coalesce 2D effect/blending layer intermediates into Direct2D ID2D1CommandList targets
    // instead of allocating/flushing a separate D3D11on12 texture RT per layer. Consumers that
    // need a GPU texture (custom PS 3.0 ShaderEffect, 3D, tiling brush, CPU readback) lazily
    // materialize on demand via CD3D12ReadbackBitmap::EnsureRasterizedToGpuTexture().
    const bool fUseCommandList =
        ((usageInfo.flags & IntermediateRTUsage::ForBlending) != 0) &&
        ((usageInfo.flags & IntermediateRTUsage::ForUseIn3D) == 0) &&
        (usageInfo.wrapMode == MilBitmapWrapMode::Extend) &&
        (dwFlags != MilRTInitialization::SoftwareOnly);

    return CD3D12BitmapRenderTarget::Create(
        width,
        height,
        MilPixelFormat::PBGRA32bpp,
        m_dpiX,
        m_dpiY,
        dwFlags,
        ppIRenderTargetBitmap,
        fUseCommandList);
}

STDMETHODIMP CD3D12RenderTargetBase::ReadEnabledDisplays(
    __inout DynArray<bool> *pEnabledDisplays)
{
    if (pEnabledDisplays)
    {
        for (UINT i = 0; i < pEnabledDisplays->GetCount(); ++i)
        {
            (*pEnabledDisplays)[i] = true;
        }
    }
    return S_OK;
}
