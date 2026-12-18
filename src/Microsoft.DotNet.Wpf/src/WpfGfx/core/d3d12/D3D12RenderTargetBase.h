// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

struct D3D12GeometryComplexity;

// Private interface exposed by CD3D12ReadbackBitmap (the IWGXBitmap of CD3D12BitmapRenderTarget)
// so that drawing or brushing a D3D12 intermediate RenderTargetBitmap onto another D3D12 target
// samples the GPU D3D11on12 texture or recorded ID2D1CommandList directly with zero CPU readback.
MIDL_INTERFACE("7F9B4E21-D312-4A8E-9C1B-5E2A7F8D1012")
ID3D12BackedBitmap : public IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE GetD2DBitmapForContext(
        ID2D1DeviceContext *pContext,
        ID2D1Bitmap1 **ppBitmap
        ) = 0;

    virtual HRESULT STDMETHODCALLTYPE GetD2DImageForContext(
        ID2D1DeviceContext *pContext,
        ID2D1Image **ppImage,
        bool *pfIsCommandList
        ) = 0;

    virtual HRESULT STDMETHODCALLTYPE GetD3D11Texture(
        ID3D11Texture2D **ppTexture
        ) = 0;

    virtual HRESULT STDMETHODCALLTYPE FlushSourceRenderTarget() = 0;
};

class CD3D12RenderTargetBase :
    public CMILCOMBase,
    public CBaseRenderTarget
{
protected:
    CD3D12RenderTargetBase(DisplayId associatedDisplay = DisplayId::None);
    virtual ~CD3D12RenderTargetBase();

public:
    // IMILRenderTarget
    STDMETHOD(Clear)(
        __in_ecount_opt(1) const MilColorF *pColor,
        __in_ecount_opt(1) const CAliasedClip *pAliasedClip
        ) override;

    STDMETHOD(Begin3D)(
        __in_ecount(1) MilRectF const &rcBounds,
        MilAntiAliasMode::Enum AntiAliasMode,
        bool fUseZBuffer,
        FLOAT rZ
        ) override;

    STDMETHOD(End3D)() override;

    DisplayId GetAssociatedDisplay() const { return m_associatedDisplay; }

    HRESULT RasterizeBrushToD3D11Texture(
        CMILBrush *pMilBrush,
        CContextState *pContextState,
        UINT width,
        UINT height,
        Microsoft::WRL::ComPtr<ID3D11Texture2D> &spOutTex
        );

    // IRenderTargetInternal
    STDMETHOD(DrawBitmap)(
        __inout_ecount(1) CContextState *pContextState,
        __inout_ecount(1) IWGXBitmapSource *pIBitmap,
        __inout_ecount_opt(1) IMILEffectList *pIEffect
        ) override;

    STDMETHOD(DrawMesh3D)(
        __inout_ecount(1) CContextState *pContextState,
        __inout_ecount_opt(1) BrushContext *pBrushContext,
        __inout_ecount(1) CMILMesh3D *pMesh3D,
        __inout_ecount_opt(1) CMILShader *pShader,
        __inout_ecount_opt(1) IMILEffectList *pIEffect
        ) override;

    STDMETHOD(DrawPath)(
        __inout_ecount(1) CContextState *pContextState,
        __inout_ecount_opt(1) BrushContext *pBrushContext,
        __inout_ecount(1) IShapeData *pPath,
        __inout_ecount_opt(1) CPlainPen *pPen,
        __inout_ecount_opt(1) CBrushRealizer *pStrokeBrush,
        __inout_ecount_opt(1) CBrushRealizer *pFillBrush
        ) override;

    STDMETHOD(DrawInfinitePath)(
        __inout_ecount(1) CContextState *pContextState,
        __inout_ecount(1) BrushContext *pBrushContext,
        __inout_ecount(1) CBrushRealizer *pFillBrush
        ) override;

    STDMETHOD(ComposeEffect)(
        __inout_ecount(1) CContextState *pContextState,
        __in_ecount(1) CMILMatrix *pScaleTransform,
        __inout_ecount(1) CMilEffectDuce *pEffect,
        UINT uIntermediateWidth,
        UINT uIntermediateHeight,
        __in_opt IMILRenderTargetBitmap *pImplicitInput
        ) override;

    STDMETHOD(DrawGlyphs)(
        __inout_ecount(1) DrawGlyphsParameters &pars
        ) override;

    STDMETHOD(DrawVideo)(
        __inout_ecount(1) CContextState *pContextState,
        __inout_ecount_opt(1) IAVSurfaceRenderer *pSurfaceRenderer,
        __inout_ecount_opt(1) IWGXBitmapSource *pIBitmapSource,
        __inout_ecount_opt(1) IMILEffectList *pIEffect
        ) override;

    STDMETHOD(BeginLayer)(
        __in_ecount(1) MilRectF const &LayerBounds,
        MilAntiAliasMode::Enum AntiAliasMode,
        __in_ecount_opt(1) IShapeData const *pGeometricMask,
        __in_ecount_opt(1) CMILMatrix const *pGeometricMaskToTarget,
        FLOAT flAlphaScale = 1.0f,
        __in_ecount_opt(1) CBrushRealizer *pAlphaMask = NULL
        ) override;

    STDMETHOD(EndLayer)() override;

    STDMETHOD_(void, EndAndIgnoreAllLayers)() override;

    STDMETHOD(GetType)(__out DWORD *pRenderTargetType) override;

    STDMETHOD(SetClearTypeHint)(__in bool forceClearType) override;

    UINT GetRealizationCacheIndex() override;

    STDMETHOD(GetNumQueuedPresents)(__out_ecount(1) UINT *puNumQueuedPresents) override;

    STDMETHOD(Flush)() override { return FlushD2D(); }

    // CIntermediateRTCreator
    STDMETHOD(CreateRenderTargetBitmap)(
        UINT width,
        UINT height,
        IntermediateRTUsage usageInfo,
        MilRTInitialization::Flags dwFlags,
        __deref_out_ecount(1) IMILRenderTargetBitmap **ppIRenderTargetBitmap,
        __in_opt DynArray<bool> const *pActiveDisplays = NULL
        ) override;

    STDMETHOD(ReadEnabledDisplays)(
        __inout DynArray<bool> *pEnabledDisplays
        ) override;

public:
    HRESULT FlushD2D();
    HRESULT MaterializeCommandListToTexture();
    bool IsCommandListTarget() const { return m_fCommandListMode; }

protected:
    HRESULT EnsureRenderTargetSurface(
        UINT width,
        UINT height,
        MilPixelFormat::Enum fmtTarget,
        bool fAllowAlpha
        );

    HRESULT EnsureCommandListTarget(
        UINT width,
        UINT height,
        MilPixelFormat::Enum fmtTarget,
        bool fAllowAlpha
        );

    void ReleaseRenderTargetSurface();
    HRESULT EnsureBeginDraw();
    virtual void OnContentModified() { m_fHasRecordedContent = true; }
    virtual void OnCommandListMaterialized(ID3D11Texture2D *pGpuTexture, ULONG ulDeviceGeneration)
    {
        UNREFERENCED_PARAMETER(pGpuTexture);
        UNREFERENCED_PARAMETER(ulDeviceGeneration);
    }
    virtual bool HasAlpha() const { return m_fHasAlpha; }

    // D2D resource conversion helpers
    HRESULT CreateD2DPathGeometry(
        const IShapeData *pShape,
        Microsoft::WRL::ComPtr<ID2D1PathGeometry> &spGeometry,
        const D2D1_MATRIX_3X2_F *pWorldToDevice = nullptr,
        const D2D1_MATRIX_3X2_F *pDeviceToWorld = nullptr,
        CSnappingFrame *pSnapping = nullptr,
        D3D12GeometryComplexity *pOutComplexity = nullptr
        );

    HRESULT CreateD2DStrokeStyle(
        const CPlainPen *pPen,
        Microsoft::WRL::ComPtr<ID2D1StrokeStyle> &spStrokeStyle
        );

    HRESULT RealizeD2DBrush(
        CBrushRealizer *pBrushRealizer,
        BrushContext *pBrushContext,
        CContextState *pContextState,
        const D2D1_MATRIX_3X2_F &worldToDevice,
        Microsoft::WRL::ComPtr<ID2D1Brush> &spOutBrush,
        bool fUseAltSolidSlot = false,
        bool fAllowReusableSlot = true
        );

    HRESULT CreateD2DBrushFromMILBrush(
        CMILBrush *pMilBrush,
        CContextState *pContextState,
        const D2D1_MATRIX_3X2_F &worldToDevice,
        Microsoft::WRL::ComPtr<ID2D1Brush> &spOutBrush,
        bool fUseAltSolidSlot = false,
        bool fAllowReusableSlot = true
        );

    HRESULT GetOrCreateGradientCacheEntry(
        CMILBrushGradient *pGrad,
        size_t &outIndex
        );

    HRESULT GetOrCreateSolidBrush(
        const D2D1_COLOR_F &col,
        Microsoft::WRL::ComPtr<ID2D1Brush> &spOutBrush
        );

    HRESULT ApplyBrushAlpha(
        Microsoft::WRL::ComPtr<ID2D1Brush> &spBrush,
        float flAlpha
        );

    HRESULT GetOrCreateFontFace(
        IDWriteFont *pFont,
        Microsoft::WRL::ComPtr<IDWriteFontFace> &spOutFontFace
        );

    HRESULT GetOrCreateFilledRealization(
        ID2D1PathGeometry *pGeom,
        FLOAT flatteningTolerance,
        bool fAliased,
        Microsoft::WRL::ComPtr<ID2D1GeometryRealization> &spOutRealization
        );

    HRESULT GetOrCreateStrokedRealization(
        ID2D1PathGeometry *pGeom,
        ID2D1StrokeStyle *pStyle,
        FLOAT strokeWidth,
        FLOAT flatteningTolerance,
        bool fAliased,
        Microsoft::WRL::ComPtr<ID2D1GeometryRealization> &spOutRealization
        );

    void PopTopLayerEntry();

    HRESULT ExtractEffectsFromList(
        IMILEffectList *pEffectList,
        const D2D1_MATRIX_3X2_F &worldToDevice,
        float &flOutAlphaScale,
        Microsoft::WRL::ComPtr<ID2D1Brush> &spOutOpacityMask
        );

    HRESULT GetD2DBitmapForSource(
        IWGXBitmapSource *pSource,
        Microsoft::WRL::ComPtr<ID2D1Bitmap1> &spOutBitmap,
        bool fAllowCache = true
        );

    HRESULT GetD2DImageForSource(
        IWGXBitmapSource *pSource,
        Microsoft::WRL::ComPtr<ID2D1Image> &spOutImage,
        bool &fOutIsCommandList,
        bool fAllowCache = true
        );

    HRESULT UploadVideoFrameToStreamingBitmap(
        IWGXBitmapSource *pSource,
        Microsoft::WRL::ComPtr<ID2D1Bitmap1> &spOutBitmap,
        UINT &uOutWidth,
        UINT &uOutHeight
        );

    HRESULT DrawD2DBitmapInternal(
        CContextState *pContextState,
        ID2D1Bitmap1 *pBitmap,
        UINT uBmpWidth,
        UINT uBmpHeight,
        IMILEffectList *pIEffect
        );

    HRESULT DrawD2DImageInternal(
        CContextState *pContextState,
        ID2D1Image *pImage,
        UINT uImgWidth,
        UINT uImgHeight,
        IMILEffectList *pIEffect
        );

    HRESULT Ensure3DSurfaces(UINT desiredSamples);
    void Release3DSurfaces();

    HRESULT ResolveImplicitInputBitmap(
        IMILRenderTargetBitmap *pImplicitInputRTB,
        IWGXBitmap **ppOutBitmap
        );

    HRESULT ComposeBlurEffectGpu(
        CContextState *pContextState,
        CMILMatrix *pScaleTransform,
        CMilBlurEffectDuce *pBlurEffect,
        UINT uIntermediateWidth,
        UINT uIntermediateHeight,
        IWGXBitmap *pImplicitInput
        );

    HRESULT ComposeDropShadowEffectGpu(
        CContextState *pContextState,
        CMILMatrix *pScaleTransform,
        CMilDropShadowEffectDuce *pDropShadow,
        UINT uIntermediateWidth,
        UINT uIntermediateHeight,
        IWGXBitmap *pImplicitInput
        );

    HRESULT ComposeShaderEffectGpu(
        CContextState *pContextState,
        CMILMatrix *pScaleTransform,
        CMilShaderEffectDuce *pShaderEffect,
        UINT uIntermediateWidth,
        UINT uIntermediateHeight,
        IWGXBitmap *pImplicitInput
        );

    HRESULT ComposeEffectSw(
        CContextState *pContextState,
        CMILMatrix *pScaleTransform,
        CMilEffectDuce *pEffect,
        UINT uIntermediateWidth,
        UINT uIntermediateHeight,
        IWGXBitmap *pImplicitInput
        );

    HRESULT GetOrCreateShaderEffectOutput(
        UINT width,
        UINT height,
        ID3D11RenderTargetView **ppOutRtv,
        ID2D1Bitmap1 **ppOutD2DBitmap
        );

    void MaybeFlushEffectsBatch(bool fHasPooledInputTexture = true);

    bool PushContextClip(const CAliasedClip &aliasedClip);
    void PopContextClip(bool fPushed);

    void ApplyRenderState(const CContextState *pContextState);

    static D2D1_COLOR_F MilColorFToD2D(const MilColorF &c, float alphaScale = 1.0f);
    static D2D1_MATRIX_3X2_F MatrixToD2D(const CBaseMatrix &m);

protected:
    struct BitmapCacheEntry
    {
        IWGXBitmapSource *pKey;
        UINT uniqueness;
        UINT width;
        UINT height;
        Microsoft::WRL::ComPtr<ID2D1Bitmap1> spBitmap;
    };

    struct GradientCacheEntry
    {
        uint64_t hash;
        bool isLinearGamma;
        D2D1_EXTEND_MODE extendMode;
        std::vector<D2D1_GRADIENT_STOP> stops;
        Microsoft::WRL::ComPtr<ID2D1GradientStopCollection> spStops;
        Microsoft::WRL::ComPtr<ID2D1LinearGradientBrush> spFillLinear;
        Microsoft::WRL::ComPtr<ID2D1LinearGradientBrush> spStrokeLinear;
        Microsoft::WRL::ComPtr<ID2D1RadialGradientBrush> spFillRadial;
        Microsoft::WRL::ComPtr<ID2D1RadialGradientBrush> spStrokeRadial;
    };

    struct FontFaceCacheEntry
    {
        IDWriteFont *pKey;
        Microsoft::WRL::ComPtr<IDWriteFont> spFontRef;
        Microsoft::WRL::ComPtr<IDWriteFontFace> spFontFace;
    };

    struct FillRealizationKey
    {
        ID2D1PathGeometry *pGeomKey;
        uint32_t tolBits;
        bool fAliased;

        bool operator==(const FillRealizationKey &other) const noexcept
        {
            return pGeomKey == other.pGeomKey &&
                   tolBits == other.tolBits &&
                   fAliased == other.fAliased;
        }
    };

    struct FillRealizationKeyHash
    {
        size_t operator()(const FillRealizationKey &k) const noexcept
        {
            size_t h = std::hash<const void *>{}(k.pGeomKey);
            h ^= std::hash<uint32_t>{}(k.tolBits) + 0x9e3779b97f4a7c15ULL + (h << 6) + (h >> 2);
            h ^= (k.fAliased ? 1ULL : 0ULL) + 0x9e3779b97f4a7c15ULL + (h << 6) + (h >> 2);
            return h;
        }
    };

    struct FillRealizationEntry
    {
        Microsoft::WRL::ComPtr<ID2D1PathGeometry> spGeomRef;
        Microsoft::WRL::ComPtr<ID2D1GeometryRealization> spRealization;
        uint64_t lastUsed;
        uint32_t hitCount;
        bool creationFailed;
    };

    struct StrokeRealizationKey
    {
        ID2D1PathGeometry *pGeomKey;
        ID2D1StrokeStyle *pStyleKey;
        uint32_t widthBits;
        uint32_t tolBits;
        bool fAliased;

        bool operator==(const StrokeRealizationKey &other) const noexcept
        {
            return pGeomKey == other.pGeomKey &&
                   pStyleKey == other.pStyleKey &&
                   widthBits == other.widthBits &&
                   tolBits == other.tolBits &&
                   fAliased == other.fAliased;
        }
    };

    struct StrokeRealizationKeyHash
    {
        size_t operator()(const StrokeRealizationKey &k) const noexcept
        {
            size_t h = std::hash<const void *>{}(k.pGeomKey);
            h ^= std::hash<const void *>{}(k.pStyleKey) + 0x9e3779b97f4a7c15ULL + (h << 6) + (h >> 2);
            h ^= std::hash<uint32_t>{}(k.widthBits) + 0x9e3779b97f4a7c15ULL + (h << 6) + (h >> 2);
            h ^= std::hash<uint32_t>{}(k.tolBits) + 0x9e3779b97f4a7c15ULL + (h << 6) + (h >> 2);
            h ^= (k.fAliased ? 1ULL : 0ULL) + 0x9e3779b97f4a7c15ULL + (h << 6) + (h >> 2);
            return h;
        }
    };

    struct StrokeRealizationEntry
    {
        Microsoft::WRL::ComPtr<ID2D1PathGeometry> spGeomRef;
        Microsoft::WRL::ComPtr<ID2D1StrokeStyle> spStyleRef;
        Microsoft::WRL::ComPtr<ID2D1GeometryRealization> spRealization;
        uint64_t lastUsed;
        uint32_t hitCount;
        bool creationFailed;
    };

    struct ShaderEffectOutputEntry
    {
        UINT width;
        UINT height;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> spTex;
        Microsoft::WRL::ComPtr<ID3D11RenderTargetView> spRtv;
        Microsoft::WRL::ComPtr<ID2D1Bitmap1> spD2DBitmap;
    };

    DisplayId m_associatedDisplay;
    bool m_fHasAlpha;
    bool m_fClearTypeHint;
    bool m_fInDraw;
    bool m_fStateValid;
    bool m_fReturnTextureToPool;
    bool m_fCommandListMode;
    bool m_fCommandListClosed;
    bool m_fCommandListRootClipPushed;
    bool m_fHasRecordedContent;
    ULONG m_ulSurfaceGeneration;
    UINT m_uEffectsComposedSinceFlush;
    D2D1_ANTIALIAS_MODE m_lastAAMode;
    D2D1_PRIMITIVE_BLEND m_lastBlendMode;
    D2D1_TEXT_ANTIALIAS_MODE m_lastTextAAMode;
    FLOAT m_dpiX;
    FLOAT m_dpiY;

    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spRenderTargetTex;
    Microsoft::WRL::ComPtr<ID2D1DeviceContext> m_spD2DContext;
    Microsoft::WRL::ComPtr<ID2D1DeviceContext1> m_spD2DContext1;
    Microsoft::WRL::ComPtr<ID2D1DeviceContext4> m_spD2DContext4;
    Microsoft::WRL::ComPtr<ID2D1DeviceContext7> m_spD2DContext7;
    Microsoft::WRL::ComPtr<IDWriteFactory4> m_spDWriteFactory4;
    Microsoft::WRL::ComPtr<ID2D1Bitmap1> m_spTargetBitmap;
    Microsoft::WRL::ComPtr<ID2D1CommandList> m_spCommandList;
    Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_spReusableSolidBrush;
    Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_spReusableStrokeSolidBrush;
    Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_spColorGlyphBrush;

    void DrawGlyphRunColorAware(
        D2D1_POINT_2F origin,
        const DWRITE_GLYPH_RUN &run,
        ID2D1Brush *pForegroundBrush,
        DWRITE_MEASURING_MODE measuringMode,
        const D2D1_MATRIX_3X2_F &worldToDevice,
        bool fEnableColorFont,
        UINT32 colorPaletteIndex);

    // Cached D2D1 built-in effects (created lazily on m_spD2DContext, cleared on surface release)
    Microsoft::WRL::ComPtr<ID2D1Effect> m_spGaussianBlurEffect;
    Microsoft::WRL::ComPtr<ID2D1Effect> m_spBoxBlurHEffect;
    Microsoft::WRL::ComPtr<ID2D1Effect> m_spBoxBlurVEffect;
    Microsoft::WRL::ComPtr<ID2D1Effect> m_spDropShadowEffect;
    std::vector<ShaderEffectOutputEntry> m_shaderEffectOutputPool;

    struct LayerStackEntry
    {
        bool fIsClip;
        D2D1_RECT_F clipRect;
        D2D1_ANTIALIAS_MODE aaMode;
    };

    bool HasOnlyClipLayers() const;
    bool ComputeCombinedLayerClip(D2D1_RECT_F &outClip) const;

    struct SolidBrushKey
    {
        uint32_t rBits;
        uint32_t gBits;
        uint32_t bBits;
        uint32_t aBits;

        bool operator==(const SolidBrushKey &other) const noexcept
        {
            return rBits == other.rBits &&
                   gBits == other.gBits &&
                   bBits == other.bBits &&
                   aBits == other.aBits;
        }
    };

    struct SolidBrushKeyHash
    {
        size_t operator()(const SolidBrushKey &k) const noexcept
        {
            size_t h = std::hash<uint32_t>{}(k.rBits);
            h ^= std::hash<uint32_t>{}(k.gBits) + 0x9e3779b97f4a7c15ULL + (h << 6) + (h >> 2);
            h ^= std::hash<uint32_t>{}(k.bBits) + 0x9e3779b97f4a7c15ULL + (h << 6) + (h >> 2);
            h ^= std::hash<uint32_t>{}(k.aBits) + 0x9e3779b97f4a7c15ULL + (h << 6) + (h >> 2);
            return h;
        }
    };

    std::vector<LayerStackEntry> m_layerStack;
    std::vector<BitmapCacheEntry> m_bitmapCache;
    std::vector<GradientCacheEntry> m_gradientCache;
    std::vector<FontFaceCacheEntry> m_fontFaceCache;
    std::unordered_map<SolidBrushKey, Microsoft::WRL::ComPtr<ID2D1SolidColorBrush>, SolidBrushKeyHash> m_solidBrushCache;
    std::unordered_map<FillRealizationKey, FillRealizationEntry, FillRealizationKeyHash> m_fillRealizationCache;
    std::unordered_map<StrokeRealizationKey, StrokeRealizationEntry, StrokeRealizationKeyHash> m_strokeRealizationCache;
    uint64_t m_realizationClock;
    std::vector<BYTE> m_uploadScratch;

    // Native D3D11On12 3D Viewport rendering state & surfaces (Milestone 4)
    bool m_fIn3D;
    bool m_f3DCleared;
    bool m_f3DHasContent;
    bool m_f3DUseZBuffer;
    bool m_f3DResolvedBoundInD2D;
    FLOAT m_fl3DClearZ;
    D3D11_RECT m_rc3DBounds;
    UINT m_u3DDesiredSampleCount;
    UINT m_u3DSampleCount;
    UINT m_u3DTargetWidth;
    UINT m_u3DTargetHeight;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_sp3DMsaaColorTex;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_sp3DResolvedColorTex;
    Microsoft::WRL::ComPtr<ID3D11RenderTargetView> m_sp3DColorRtv;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_sp3DDepthTex;
    Microsoft::WRL::ComPtr<ID3D11DepthStencilView> m_sp3DDepthDsv;
    Microsoft::WRL::ComPtr<ID2D1Bitmap1> m_sp3DResolvedD2DBitmap;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_sp3DBrushScratchTex;
    UINT m_u3DBrushScratchWidth;
    UINT m_u3DBrushScratchHeight;

    // Reusable streaming video bitmap (updated in-place via CopyFromMemory for 60fps MediaElement)
    Microsoft::WRL::ComPtr<ID2D1Bitmap1> m_spVideoStreamingBitmap;
    UINT m_uVideoBmpWidth;
    UINT m_uVideoBmpHeight;
    D2D1_ALPHA_MODE m_videoBmpAlphaMode;
    bool m_fVideoBitmapUsedSinceFlush;
};
