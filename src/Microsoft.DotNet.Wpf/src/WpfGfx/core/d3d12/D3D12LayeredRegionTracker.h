// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

// Diagnostics snapshot returned by MilWuc_GetLayeredRegionStats.
struct MilWucLayeredRegionStats
{
    UINT32 StructSize;
    UINT32 RegionUpdateCount;
    UINT32 SetWindowRgnCount;
    UINT32 SkippedUnchangedCount;
    UINT32 ThrottledFrameCount;
    UINT32 LastRectCount;
    UINT32 MinIntervalMs;
    UINT32 HasCustomRegion;
    UINT32 IsGpuLayeredActive;
    UINT32 LastUpdateDurationUs;
    UINT64 LastUpdateTickMs;
};

// Diagnostics snapshot returned by MilWuc_GetWindowDiagnostics.
struct MilWucWindowDiagnostics
{
    UINT32 StructSize;
    UINT32 IsUsingWuc;
    UINT32 IsGpuLayeredActive;
    UINT32 IsLegacyLayeredFallback;
    UINT32 PromotedLayerCount;
    UINT32 PromotedVideoCount;
    UINT32 IsOverlayAllocated;
    UINT32 IsOverlayVisible;
    UINT32 SandwichSplitCount;
    UINT32 HasNoRedirectionBitmap;
    UINT32 HasOpaqueBackgroundVisual;
};

// Computes and applies minimal Win32 HRGN hit-test regions via ExtCreateRegion + SetWindowRgn
// for GPU-flipped AllowsTransparency="True" (WS_EX_NOREDIRECTIONBITMAP) windows.
//
// Invariants:
// - Pixel-accurate compatibility with legacy UpdateLayeredWindow: alpha > 0 is hit-testable
//   (preserving 100% of anti-aliased edges and soft shadows); alpha == 0 clicks through.
// - Updates are rare and throttled to <= 10 fps (>= 100 ms default interval):
//   * Skipped completely when WS_EX_TRANSPARENT is set or content is not dirty.
//   * Immediate on first present and after resize.
//   * Throttled during continuous animation with a single coalesced trailing threadpool timer
//     so the final settled frame always updates accurately once animation stops.
//   * Diffed by 64-bit hash + exact RECT list against the last applied region to avoid
//     redundant SetWindowRgn calls.
class CD3D12LayeredRegionTracker
{
public:
    CD3D12LayeredRegionTracker();
    ~CD3D12LayeredRegionTracker();

    void Initialize(HWND hwnd, UINT width, UINT height);
    void OnResize(UINT width, UINT height);
    void Shutdown();

    // Called from CD3D12WucHost::PresentStage2Frame immediately BEFORE DXGI Present1().
    // Pure CPU on fast paths: if a dirty or promoted area extends outside the currently installed
    // HRGN (both inside AND outside the <= 10 fps throttle window), immediately computes/expands
    // and applies the new HRGN synchronously on the UI thread (via SendMessageTimeoutW with
    // PostMessageW fallback) BEFORE Present1() flips so DWM never visually clips newly drawn pixels.
    // Returns true if this frame's region update was already handled before Present1().
    bool EnsureCoverageBeforePresent(
        ID3D11Texture2D *pBackdropTexture,
        ID3D11Texture2D *pOverlayTexture,
        const std::vector<RECT> &dirtyRects,
        const std::vector<RECT> &promotedHitTestRects);

    // Called from CD3D12HwndRenderTarget::Present after backdrop/overlay rendering completes.
    // pOverlayTexture may be null when no sandwich overlay was rendered this frame.
    // dirtyRects lists device-pixel cleared dirty bounds for this frame (may be empty).
    // promotedHitTestRects lists device-pixel bounding rects of hit-testable WUC Stage 2 visuals.
    void NotifyFramePresented(
        ID3D11Texture2D *pBackdropTexture,
        ID3D11Texture2D *pOverlayTexture,
        const std::vector<RECT> &dirtyRects,
        const std::vector<RECT> &promotedHitTestRects,
        bool fContentDirty);

    void GetStats(__out MilWucLayeredRegionStats *pStats) const;

    // Applies any queued HRGN on the HWND's owning UI thread (deadlock-free SetWindowRgn).
    void ApplyPendingRegionOnUiThread();

    // Returns the registered window message posted to the HWND when a new HRGN is ready.
    static UINT GetApplyLayeredRegionWindowMessage();

    // Pure CPU helper exposed for unit testing / reuse: builds vertically merged alpha > 0 RECTs.
    static void BuildAlphaRects(
        const BYTE *pBackdropData,
        UINT backdropPitch,
        const BYTE *pOverlayData,
        UINT overlayPitch,
        UINT width,
        UINT height,
        const std::vector<RECT> &promotedHitTestRects,
        std::vector<RECT> &outRects);

private:
    static VOID CALLBACK TrailingTimerCallback(
        PTP_CALLBACK_INSTANCE pInstance,
        PVOID pContext,
        PTP_TIMER pTimer);

    void OnTrailingTimer();

    bool UpdateRegionFromTextures(
        ID3D11Texture2D *pBackdropTexture,
        ID3D11Texture2D *pOverlayTexture,
        const std::vector<RECT> &promotedHitTestRects,
        bool fAllowBlockingMap,
        bool fIsTrailingSettle,
        bool fContinuousMotion,
        const std::vector<RECT> *pDirtyRects,
        bool fExpandOnlyIfUncovered = false,
        bool fSyncBeforePresent = false);

    HRESULT EnsureStagingTexture(
        Microsoft::WRL::ComPtr<ID3D11Texture2D> &spStaging,
        UINT &cachedW,
        UINT &cachedH,
        UINT width,
        UINT height);

    void QueueRegionOnUiThreadLocked(
        HRGN hRgn,
        bool fClearToNull,
        bool fForceDeliver,
        __out HWND *pPostHwnd);

    void DeliverPendingRegionToUiThread(HWND hwnd, bool fSyncBeforePresent);

    void ArmTrailingTimerLocked(
        ID3D11Texture2D *pBackdropTexture,
        ID3D11Texture2D *pOverlayTexture,
        const std::vector<RECT> &promotedHitTestRects,
        ULONGLONG delayMs,
        bool fResetIfArmed = true);

    void ApplyRectsToWindowLocked(
        const std::vector<RECT> &exactRects,
        UINT width,
        UINT height,
        ULONGLONG nowMs,
        UINT32 durationUs,
        bool fIsTrailingSettle,
        bool fContinuousMotion,
        const std::vector<RECT> *pDirtyRects,
        bool fExpandOnlyIfUncovered,
        bool fForceDeliver,
        ID3D11Texture2D *pBackdropTexture,
        ID3D11Texture2D *pOverlayTexture,
        const std::vector<RECT> &promotedHitTestRects,
        __out HWND *pPostHwnd);

    static UINT64 HashRects(const std::vector<RECT> &rects);
    static void CoalesceRectsToTiles(
        const std::vector<RECT> &inRects,
        UINT width,
        UINT height,
        UINT tileSize,
        std::vector<RECT> &outRects);

    static HRGN CreateRegionFromRects(const std::vector<RECT> &rects);
    static void ExtractRectsFromRegion(HRGN hRgn, std::vector<RECT> &outRects);
    static bool IsRectCoveredByRects(const RECT &target, const std::vector<RECT> &rects);
    static bool AreAllRectsCoveredByRects(const std::vector<RECT> &targets, const std::vector<RECT> &rects);
    static void BuildComponentBounds(const std::vector<RECT> &rects, std::vector<RECT> &outComponents);
    static bool IsRectInsideAnyComponentWithTolerance(
        const RECT &rc,
        const std::vector<RECT> &components,
        LONG tolerancePx);

    static UINT32 ReadConfiguredIntervalMs();

private:
    static const UINT32 kDefaultMinIntervalMs = 100; // <= 10 fps
    static const size_t kMaxRegionRects = 2048;
    static const LONG kMotionRunwayPx = 96;

    mutable CRITICAL_SECTION m_cs;
    HWND m_hwnd;
    UINT m_width;
    UINT m_height;
    UINT32 m_minIntervalMs;
    bool m_fInitialized;
    bool m_fShutdown;
    bool m_fForceImmediate;
    bool m_fHasCustomRegion;
    bool m_fRegionExpandedForMotion;
    bool m_fTrailingTimerArmed;
    ULONGLONG m_lastUpdateTickMs;
    UINT32 m_throttledSinceLastReadback;

    PTP_TIMER m_pTrailingTimer;

    // Snapshot for trailing settle timer (AddRef'd under m_cs, released on Shutdown)
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spPendingBackdropTex;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spPendingOverlayTex;
    std::vector<RECT> m_pendingPromotedRects;

    // Staging readback textures (accessed only under CD3D12DeviceManager::GetDeviceLock())
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spBackdropStagingTex;
    UINT m_backdropStagingW;
    UINT m_backdropStagingH;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spOverlayStagingTex;
    UINT m_overlayStagingW;
    UINT m_overlayStagingH;

    // Last applied HRGN state (may include temporary motion runway padding)
    std::vector<RECT> m_lastAppliedRects;
    UINT64 m_lastAppliedHash;
    std::vector<RECT> m_componentBounds;

    // Last exact alpha > 0 region state (for change detection & static-alpha dedup)
    std::vector<RECT> m_lastExactRects;
    UINT64 m_lastExactHash;

    // Pending HRGN to be applied on the HWND's owning UI thread via PostMessageW
    HRGN m_hPendingRgn;
    bool m_fHasPendingRgn;
    bool m_fPendingClearRgn;
    bool m_fApplyMsgPosted;

    // Diagnostics counters
    UINT32 m_regionUpdateCount;
    UINT32 m_setWindowRgnCount;
    UINT32 m_skippedUnchangedCount;
    UINT32 m_throttledFrameCount;
    UINT32 m_lastUpdateDurationUs;
};
