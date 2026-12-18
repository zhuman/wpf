// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

#include "D3D12LayeredRegionTracker.h"
#include "D3D12WucLayerHost.h"

// Windows.UI.Composition Stage 1 + Stage 2 host for a WPF HWND render target.
//
// Stage 1 (default when 0 promoted layers):
//   DesktopWindowTarget -> m_spWucRootVisual
//     [0] m_spWucBackgroundVisual   (non-layered windows only: stretched opaque SpriteVisual via RelativeSizeAdjustment={1,1})
//     [1] m_spWucMainSprite         (DXGI Flip-Model swap chain, presented non-scaled top-left via CompositionStretch_None)
//
// Stage 2 (selective promotion & sandwich compositing, zero airspace):
//   DesktopWindowTarget -> m_spWucRootVisual
//     [0] m_spWucBackgroundVisual   (non-layered windows only: stretched opaque SpriteVisual always filling window)
//     [1] m_spWucMainSprite         (WPF backdrop swap chain, presented non-scaled top-left via CompositionStretch_None)
//     [2] m_spWucPromotedContainer  (promoted SwapChainSurfaceHost / CompositionVisualHost / Video SpriteVisuals)
//     [3] m_spWucOverlaySprite      (lazily allocated premultiplied-alpha swap chain, non-scaled top-left via CompositionStretch_None)
//
// GPU-flipped AllowsTransparency="True" (WS_EX_NOREDIRECTIONBITMAP):
//   Presents directly via DXGI_ALPHA_MODE_PREMULTIPLIED composition swap chain(s) and maintains
//   pixel-accurate click-through hit-testing via CD3D12LayeredRegionTracker (<= 10 fps SetWindowRgn).
class CD3D12WucHost
{
public:
    CD3D12WucHost();
    ~CD3D12WucHost();

    HRESULT Initialize(HWND hwnd, UINT width, UINT height, bool fSupportsAlpha);
    HRESULT Resize(UINT width, UINT height);
    HRESULT PresentFromTexture(ID3D11Texture2D *pSourceTexture, bool fWaitForVBlank);
    HRESULT PresentStage2Frame(
        ID3D11Texture2D *pBackdropTexture,
        ID3D11Texture2D *pOverlayTexture,
        bool fHasOverlayContent,
        const std::vector<WucFramePromotedLayer> &promotedLayers,
        const std::vector<WucFramePromotedVideo> &promotedVideos,
        const std::vector<RECT> &dirtyRects,
        bool fContentDirty,
        bool fWaitForVBlank);
    HRESULT PresentPromotedVideoSlot(
        UINT32 slotIndex,
        ID2D1DeviceContext *pD2DContext,
        ID2D1Bitmap1 *pVideoBitmap,
        UINT videoWidth,
        UINT videoHeight);
    void Shutdown();

    bool IsUsingWuc() const { return m_fUsingWuc; }
    bool IsInitialized() const { return m_spSwapChain != nullptr || m_fUseLayeredPresenter; }
    bool IsGpuLayeredActive() const { return m_fSupportsAlpha && !m_fUseLayeredPresenter && m_spSwapChain != nullptr; }
    bool IsLegacyLayeredFallback() const { return m_fUseLayeredPresenter; }
    bool HasActivePromotedLayers() const { return m_activePromotedLayerCount > 0 || m_activePromotedVideoCount > 0; }
    UINT GetWidth() const { return m_width; }
    UINT GetHeight() const { return m_height; }

    void GetLayeredRegionStats(__out MilWucLayeredRegionStats *pStats) const;
    void GetWindowDiagnostics(__out MilWucWindowDiagnostics *pDiag, UINT32 sandwichSplitCount) const;
    void ApplyPendingLayeredRegionOnUiThread() { m_layeredRegionTracker.ApplyPendingRegionOnUiThread(); }
    HRESULT SetOpaqueBackgroundColor(UINT32 rgbColor);

    // Stage 2 extension hook: root ContainerVisual for selective WUC layer promotion
    ABI::Windows::UI::Composition::IContainerVisual *GetRootVisualNoRef() const
    {
        return m_spWucRootVisual.Get();
    }

    ABI::Windows::UI::Composition::ICompositor *GetCompositorNoRef() const
    {
        return m_spWucCompositor.Get();
    }

private:
    static const UINT kBufferCount = 3;

    struct PromotedLayerVisualEntry
    {
        UINT64 layerId = 0;
        UINT64 boundContentVersion = 0;
        WucPromotedLayerKind boundKind = WucPromotedLayerKind::None;
        Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::IContainerVisual> spWrapperVisual;
        Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ISpriteVisual> spSpriteVisual;
        Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositionSurface> spSurface;
        Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositionSurfaceBrush> spSurfaceBrush;
        Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositionColorBrush> spColorBrush;
        Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::IVisual> spAttachedCustomVisual;
        Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::IInsetClip> spInsetClip;
        bool fAnimationStarted = false;
    };

    struct PromotedVideoSlot
    {
        UINT width = 0;
        UINT height = 0;
        bool fBoundExternal = false;
        UINT64 boundExternalPlayerId = 0;
        UINT64 boundExternalSurfaceVersion = 0;
        Microsoft::WRL::ComPtr<IDXGISwapChain3> spSwapChain;
        Microsoft::WRL::ComPtr<ID3D12Resource> spBackBuffers[kBufferCount];
        Microsoft::WRL::ComPtr<ID3D11Texture2D> spWrappedBackBuffers[kBufferCount];
        Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::IContainerVisual> spWrapperVisual;
        Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ISpriteVisual> spSpriteVisual;
        Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositionSurface> spSurface;
        Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositionSurfaceBrush> spSurfaceBrush;
        Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::IInsetClip> spInsetClip;
    };

    HRESULT CreateCompositionSwapChain(
        UINT width,
        UINT height,
        bool fPremultipliedAlpha,
        Microsoft::WRL::ComPtr<IDXGISwapChain3> &spOutSwapChain);
    HRESULT WrapSwapChainBuffersArray(
        IDXGISwapChain3 *pSwapChain,
        Microsoft::WRL::ComPtr<ID3D12Resource> (&backBuffers)[kBufferCount],
        Microsoft::WRL::ComPtr<ID3D11Texture2D> (&wrappedBuffers)[kBufferCount]);
    void ReleaseSwapChainBuffersArray(
        Microsoft::WRL::ComPtr<ID3D12Resource> (&backBuffers)[kBufferCount],
        Microsoft::WRL::ComPtr<ID3D11Texture2D> (&wrappedBuffers)[kBufferCount]);
    HRESULT CopyAndPresentToSwapChain(
        IDXGISwapChain3 *pSwapChain,
        Microsoft::WRL::ComPtr<ID3D11Texture2D> (&wrappedBuffers)[kBufferCount],
        UINT swapChainWidth,
        UINT swapChainHeight,
        ID3D11Texture2D *pSourceTexture,
        bool fWaitForVBlank);

    HRESULT CreateSwapChain(UINT width, UINT height);
    HRESULT WrapSwapChainBuffers();
    void ReleaseSwapChainBuffers();

    HRESULT EnsureOverlaySwapChain();
    HRESULT ResizeOverlaySwapChain(UINT width, UINT height);
    void ReleaseOverlaySwapChain();

    HRESULT BindToWuc();
    HRESULT BindOverlayToWuc();
    HRESULT BindToDCompFallback();
    HRESULT UpdateVisualSize(UINT width, UINT height);

    HRESULT SyncPromotedVisualsOnWucThread(
        const std::vector<WucFramePromotedLayer> &promotedLayers,
        const std::vector<WucFramePromotedVideo> &promotedVideos,
        bool fShowOverlay);
    void ReleasePromotedVisualsOnWucThread();
    void ReleaseVideoSlotGpuResources(PromotedVideoSlot &slot);

    HRESULT PresentLayeredWindow(ID3D11Texture2D *pSourceTexture);
    void ReleaseLayeredResources();

private:
    HWND m_hwnd;
    UINT m_width;
    UINT m_height;
    bool m_fSupportsAlpha;
    bool m_fUsingWuc;
    bool m_fUseLayeredPresenter;
    bool m_fHasNoRedirectionBitmap;
    bool m_fOverlayAllocated;
    bool m_fOverlayVisible;
    UINT32 m_opaqueBackgroundArgb;
    UINT32 m_activePromotedLayerCount;
    UINT32 m_activePromotedVideoCount;

    // Backdrop (main) swap chain
    Microsoft::WRL::ComPtr<IDXGISwapChain3> m_spSwapChain;
    Microsoft::WRL::ComPtr<ID3D12Resource> m_spBackBuffers[kBufferCount];
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spWrappedBackBuffers[kBufferCount];

    // Stage 2 lazy sandwich overlay swap chain (premultiplied alpha)
    Microsoft::WRL::ComPtr<IDXGISwapChain3> m_spOverlaySwapChain;
    Microsoft::WRL::ComPtr<ID3D12Resource> m_spOverlayBackBuffers[kBufferCount];
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spWrappedOverlayBackBuffers[kBufferCount];

    // Windows.UI.Composition Stage 1 + Stage 2 objects (owned & mutated on WUC thread)
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositor> m_spWucCompositor;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::Desktop::IDesktopWindowTarget> m_spWucTarget;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::IContainerVisual> m_spWucRootVisual;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ISpriteVisual> m_spWucBackgroundVisual;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositionColorBrush> m_spWucBackgroundBrush;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ISpriteVisual> m_spWucMainSprite;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositionSurface> m_spWucSurface;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositionSurfaceBrush> m_spWucSurfaceBrush;

    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::IContainerVisual> m_spWucPromotedContainer;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ISpriteVisual> m_spWucOverlaySprite;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositionSurface> m_spWucOverlaySurface;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositionSurfaceBrush> m_spWucOverlaySurfaceBrush;

    std::unordered_map<UINT64, PromotedLayerVisualEntry> m_promotedLayerVisuals;
    std::vector<std::unique_ptr<PromotedVideoSlot>> m_promotedVideoSlots;

    // Fallback DirectComposition objects (if WinRT WUC activation is unavailable)
    Microsoft::WRL::ComPtr<IDCompositionDevice> m_spDCompDevice;
    Microsoft::WRL::ComPtr<IDCompositionTarget> m_spDCompTarget;
    Microsoft::WRL::ComPtr<IDCompositionVisual> m_spDCompVisual;

    // Legacy WS_EX_LAYERED presenter resources (AllowsTransparency without WS_EX_NOREDIRECTIONBITMAP)
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spLayeredStagingTex;
    HDC m_hdcLayered;
    HBITMAP m_hbmLayered;
    HGDIOBJ m_hbmLayeredOld;
    BYTE *m_pLayeredBits;
    UINT m_layeredWidth;
    UINT m_layeredHeight;

    // GPU-flipped AllowsTransparency throttled SetWindowRgn hit-test tracker (<= 10 fps)
    CD3D12LayeredRegionTracker m_layeredRegionTracker;
};
