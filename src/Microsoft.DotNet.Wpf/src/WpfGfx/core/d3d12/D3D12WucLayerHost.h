// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

#include "D3D12LayeredRegionTracker.h"

enum class WucPromotedLayerKind : UINT32
{
    None = 0,
    SwapChain = 1,
    SurfaceHandle = 2,
    CustomVisual = 3,
    SolidColorVisual = 4,
};

// Thread-safe shared state for one managed SwapChainSurfaceHost or CompositionVisualHost layer.
// Created by PresentationCore/PresentationFramework via MilWuc_* exports and discovered by
// CD3D12HwndRenderTarget::DrawBitmap through its CWICWrapperBitmap identity.
struct WucPromotedLayerState
{
    CRITICAL_SECTION cs;
    UINT64 layerId;
    WucPromotedLayerKind kind;
    UINT width;
    UINT height;
    UINT32 fallbackArgb;
    UINT32 visualArgb;
    FLOAT cornerRadius;
    bool fAnimatePulse;
    bool fHitTestVisible;
    UINT64 contentVersion;

    // Kind-specific payloads (protected by cs)
    Microsoft::WRL::ComPtr<IDXGISwapChain1> spSwapChain;
    HANDLE hSurfaceHandle; // duplicated NT handle owned by this state
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::IVisual> spCustomVisual;

    // Optional CPU fallback snapshot (PBGRA32) for RenderTargetBitmap / D3D9 / VisualBrush
    std::vector<BYTE> fallbackPixels;
    UINT fallbackWidth;
    UINT fallbackHeight;

    WucPromotedLayerState();
    ~WucPromotedLayerState();
};

// Snapshot captured by CD3D12HwndRenderTarget during DrawBitmap to synchronize a WUC visual
// on the WUC thread in exact WPF painter's order.
struct WucFramePromotedLayer
{
    UINT64 layerId;
    std::shared_ptr<WucPromotedLayerState> spState;
    D2D1_MATRIX_3X2_F worldToDevice;
    FLOAT sourceWidth;
    FLOAT sourceHeight;
    FLOAT opacity;
    bool fHasClip;
    D2D1_RECT_F clipRect;
    RECT deviceBounds;
    bool fHitTestVisible;
};

// Snapshot for automatically promoted streaming video (DrawVideo -> WUC composition visual).
// Supports both Media Foundation zero-copy Direct Composition surface handles (fExternalDcompSurface)
// and legacy DXGI composition swapchains (e.g. CWmpPlayer fallback).
struct WucFramePromotedVideo
{
    UINT32 slotIndex;
    D2D1_MATRIX_3X2_F worldToDevice;
    FLOAT sourceWidth;
    FLOAT sourceHeight;
    FLOAT opacity;
    bool fHasClip;
    D2D1_RECT_F clipRect;
    RECT deviceBounds;
    bool fExternalDcompSurface;
    UINT64 externalPlayerId;
    UINT64 externalSurfaceVersion;
    Microsoft::WRL::ComPtr<IUnknown> spExternalHandleProvider;
};

// Global thread-safe registry mapping layerId and CWICWrapperBitmap* -> WucPromotedLayerState,
// plus HWND -> CD3D12HwndRenderTarget* for diagnostics and WUC interop queries.
class CD3D12HwndRenderTarget;

class CD3D12WucLayerRegistry
{
public:
    static CD3D12WucLayerRegistry &GetInstance();

    HRESULT CreatePromotedLayer(
        UINT width,
        UINT height,
        UINT32 fallbackArgb,
        __out UINT64 *pLayerId,
        __deref_out IWICBitmapSource **ppWicBitmap,
        __deref_out IWICBitmapSource **ppDuceWrapper);

    std::shared_ptr<WucPromotedLayerState> FindById(UINT64 layerId);
    std::shared_ptr<WucPromotedLayerState> LookupByBitmapSource(IWGXBitmapSource *pBitmapSource);
    void UnregisterBitmapPointer(IWGXBitmapSource *pBitmapSource);
    void DestroyLayer(UINT64 layerId);

    bool HasAnyLayers() const
    {
        return m_activeBitmapCount.load(std::memory_order_relaxed) > 0;
    }

    // HWND -> CD3D12HwndRenderTarget* diagnostics registry
    void RegisterHwndTarget(HWND hwnd, CD3D12HwndRenderTarget *pTarget);
    void UnregisterHwndTarget(HWND hwnd, CD3D12HwndRenderTarget *pTarget);
    HRESULT GetLayeredRegionStats(HWND hwnd, __out MilWucLayeredRegionStats *pStats);
    HRESULT GetWindowDiagnostics(HWND hwnd, __out MilWucWindowDiagnostics *pDiag);
    HRESULT ApplyPendingLayeredRegion(HWND hwnd);

private:
    CD3D12WucLayerRegistry();
    ~CD3D12WucLayerRegistry();

    SRWLOCK m_lock;
    std::atomic<UINT64> m_nextLayerId;
    std::atomic<UINT32> m_activeBitmapCount;
    std::unordered_map<UINT64, std::shared_ptr<WucPromotedLayerState>> m_layersById;
    std::unordered_map<IWGXBitmapSource *, std::weak_ptr<WucPromotedLayerState>> m_layersByBitmap;
    std::unordered_map<HWND, CD3D12HwndRenderTarget *> m_hwndTargets;
};

// Helper queries for WS_EX_NOREDIRECTIONBITMAP windows, GPU-flipped AllowsTransparency,
// and automatic DrawVideo WUC promotion.
bool IsWucNoRedirectionWindowEnabled();
bool IsWucGpuLayeredPresentEnabled();
bool IsWucVideoPromotionEnabled();
