// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12DeviceManager.h"
#include "D3D12LayeredRegionTracker.h"

using Microsoft::WRL::ComPtr;

namespace
{
    inline bool IsRowPixelOpaque(
        const BYTE *pBackdropRow,
        const BYTE *pOverlayRow,
        UINT x)
    {
        if (pBackdropRow && pBackdropRow[x * 4 + 3] != 0)
        {
            return true;
        }
        if (pOverlayRow && pOverlayRow[x * 4 + 3] != 0)
        {
            return true;
        }
        return false;
    }

    // Fast skip over 2 consecutive BGRA pixels (8 bytes) whose alpha bytes are both 0.
    inline bool AreTwoPixelsTransparent(
        const BYTE *pBackdropRow,
        const BYTE *pOverlayRow,
        UINT x)
    {
        constexpr UINT64 kAlphaMask64 = 0xFF000000FF000000ULL;
        UINT64 acc = 0;
        if (pBackdropRow)
        {
            UINT64 v = 0;
            memcpy(&v, pBackdropRow + static_cast<size_t>(x) * 4, sizeof(UINT64));
            acc |= (v & kAlphaMask64);
        }
        if (pOverlayRow)
        {
            UINT64 v = 0;
            memcpy(&v, pOverlayRow + static_cast<size_t>(x) * 4, sizeof(UINT64));
            acc |= (v & kAlphaMask64);
        }
        return acc == 0;
    }

    inline bool RectsEqual(const RECT &a, const RECT &b)
    {
        return a.left == b.left && a.top == b.top && a.right == b.right && a.bottom == b.bottom;
    }

    inline bool RectsVectorEqual(const std::vector<RECT> &a, const std::vector<RECT> &b)
    {
        if (a.size() != b.size())
        {
            return false;
        }
        for (size_t i = 0; i < a.size(); ++i)
        {
            if (!RectsEqual(a[i], b[i]))
            {
                return false;
            }
        }
        return true;
    }

    inline RECT ClampRectToSize(const RECT &rc, UINT width, UINT height)
    {
        RECT out = {};
        out.left = std::max<LONG>(0, std::min<LONG>(rc.left, static_cast<LONG>(width)));
        out.top = std::max<LONG>(0, std::min<LONG>(rc.top, static_cast<LONG>(height)));
        out.right = std::max<LONG>(0, std::min<LONG>(rc.right, static_cast<LONG>(width)));
        out.bottom = std::max<LONG>(0, std::min<LONG>(rc.bottom, static_cast<LONG>(height)));
        return out;
    }

    inline RECT InflateClamped(const RECT &rc, LONG pad, UINT width, UINT height)
    {
        RECT inflated = {
            rc.left - pad,
            rc.top - pad,
            rc.right + pad,
            rc.bottom + pad
        };
        return ClampRectToSize(inflated, width, height);
    }
}

CD3D12LayeredRegionTracker::CD3D12LayeredRegionTracker()
    : m_hwnd(nullptr)
    , m_width(0)
    , m_height(0)
    , m_minIntervalMs(kDefaultMinIntervalMs)
    , m_fInitialized(false)
    , m_fShutdown(false)
    , m_fForceImmediate(true)
    , m_fHasCustomRegion(false)
    , m_fRegionExpandedForMotion(false)
    , m_fTrailingTimerArmed(false)
    , m_lastUpdateTickMs(0)
    , m_throttledSinceLastReadback(0)
    , m_pTrailingTimer(nullptr)
    , m_backdropStagingW(0)
    , m_backdropStagingH(0)
    , m_overlayStagingW(0)
    , m_overlayStagingH(0)
    , m_lastAppliedHash(0)
    , m_lastExactHash(0)
    , m_hPendingRgn(nullptr)
    , m_fHasPendingRgn(false)
    , m_fPendingClearRgn(false)
    , m_fApplyMsgPosted(false)
    , m_regionUpdateCount(0)
    , m_setWindowRgnCount(0)
    , m_skippedUnchangedCount(0)
    , m_throttledFrameCount(0)
    , m_lastUpdateDurationUs(0)
{
    InitializeCriticalSection(&m_cs);
}

CD3D12LayeredRegionTracker::~CD3D12LayeredRegionTracker()
{
    Shutdown();
    DeleteCriticalSection(&m_cs);
}

UINT32 CD3D12LayeredRegionTracker::ReadConfiguredIntervalMs()
{
    wchar_t buf[32] = {};
    DWORD len = GetEnvironmentVariableW(L"DOTNET_WPF_LAYERED_RGN_INTERVAL_MS", buf, ARRAYSIZE(buf));
    if (len > 0 && len < ARRAYSIZE(buf))
    {
        wchar_t *endPtr = nullptr;
        unsigned long val = wcstoul(buf, &endPtr, 10);
        if (endPtr && *endPtr == L'\0' && val >= 16 && val <= 5000)
        {
            return static_cast<UINT32>(val);
        }
    }
    return kDefaultMinIntervalMs;
}

void CD3D12LayeredRegionTracker::Initialize(HWND hwnd, UINT width, UINT height)
{
    Shutdown();

    EnterCriticalSection(&m_cs);
    m_hwnd = hwnd;
    m_width = width;
    m_height = height;
    m_minIntervalMs = ReadConfiguredIntervalMs();
    m_fInitialized = (hwnd != nullptr && IsWindow(hwnd));
    m_fShutdown = false;
    m_fForceImmediate = true;
    m_fHasCustomRegion = false;
    m_fRegionExpandedForMotion = false;
    m_fTrailingTimerArmed = false;
    m_lastUpdateTickMs = 0;
    m_throttledSinceLastReadback = 0;
    m_lastAppliedRects.clear();
    m_lastAppliedHash = 0;
    m_componentBounds.clear();
    m_lastExactRects.clear();
    m_lastExactHash = 0;
    m_regionUpdateCount = 0;
    m_setWindowRgnCount = 0;
    m_skippedUnchangedCount = 0;
    m_throttledFrameCount = 0;
    m_lastUpdateDurationUs = 0;

    if (m_fInitialized)
    {
        m_pTrailingTimer = CreateThreadpoolTimer(&CD3D12LayeredRegionTracker::TrailingTimerCallback, this, nullptr);
    }
    LeaveCriticalSection(&m_cs);
}

void CD3D12LayeredRegionTracker::OnResize(UINT width, UINT height)
{
    EnterCriticalSection(&m_cs);
    m_width = width;
    m_height = height;
    m_fForceImmediate = true;
    LeaveCriticalSection(&m_cs);
}

void CD3D12LayeredRegionTracker::Shutdown()
{
    PTP_TIMER pTimerToClose = nullptr;

    EnterCriticalSection(&m_cs);
    m_fShutdown = true;
    m_fInitialized = false;
    m_fTrailingTimerArmed = false;
    m_spPendingBackdropTex.Reset();
    m_spPendingOverlayTex.Reset();
    m_pendingPromotedRects.clear();
    pTimerToClose = m_pTrailingTimer;
    m_pTrailingTimer = nullptr;
    LeaveCriticalSection(&m_cs);

    if (pTimerToClose)
    {
        SetThreadpoolTimer(pTimerToClose, nullptr, 0, 0);
        WaitForThreadpoolTimerCallbacks(pTimerToClose, TRUE);
        CloseThreadpoolTimer(pTimerToClose);
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    if (mgr.IsInitialized())
    {
        EnterCriticalSection(&mgr.GetDeviceLock());
        m_spBackdropStagingTex.Reset();
        m_spOverlayStagingTex.Reset();
        m_backdropStagingW = 0;
        m_backdropStagingH = 0;
        m_overlayStagingW = 0;
        m_overlayStagingH = 0;
        LeaveCriticalSection(&mgr.GetDeviceLock());
    }
    else
    {
        m_spBackdropStagingTex.Reset();
        m_spOverlayStagingTex.Reset();
        m_backdropStagingW = 0;
        m_backdropStagingH = 0;
        m_overlayStagingW = 0;
        m_overlayStagingH = 0;
    }

    EnterCriticalSection(&m_cs);
    m_lastAppliedRects.clear();
    m_lastAppliedHash = 0;
    m_componentBounds.clear();
    m_lastExactRects.clear();
    m_lastExactHash = 0;
    m_fRegionExpandedForMotion = false;
    m_throttledSinceLastReadback = 0;
    if (m_hPendingRgn)
    {
        DeleteObject(m_hPendingRgn);
        m_hPendingRgn = nullptr;
    }
    m_fHasPendingRgn = false;
    m_fPendingClearRgn = false;
    m_fApplyMsgPosted = false;
    m_hwnd = nullptr;
    m_fHasCustomRegion = false;
    LeaveCriticalSection(&m_cs);
}

UINT CD3D12LayeredRegionTracker::GetApplyLayeredRegionWindowMessage()
{
    static const UINT s_msg = RegisterWindowMessageW(L"WPF_D3D12_APPLY_LAYERED_RGN");
    return s_msg;
}

void CD3D12LayeredRegionTracker::ApplyPendingRegionOnUiThread()
{
    HWND hwnd = nullptr;
    HRGN hRgn = nullptr;
    bool fHasPending = false;
    bool fClear = false;

    EnterCriticalSection(&m_cs);
    if (!m_fShutdown && m_fInitialized && m_fHasPendingRgn)
    {
        hwnd = m_hwnd;
        hRgn = m_hPendingRgn;
        fHasPending = true;
        fClear = m_fPendingClearRgn;
        m_hPendingRgn = nullptr;
        m_fHasPendingRgn = false;
        m_fPendingClearRgn = false;
        m_fApplyMsgPosted = false;
    }
    else
    {
        m_fApplyMsgPosted = false;
    }
    LeaveCriticalSection(&m_cs);

    if (!fHasPending)
    {
        return;
    }

    if (hwnd && IsWindow(hwnd))
    {
        // bRedraw = FALSE: DWM flips GPU swapchains independently; never trigger GDI WM_PAINT.
        if (SetWindowRgn(hwnd, fClear ? nullptr : hRgn, FALSE) != 0)
        {
            // Win32 now owns hRgn (if non-null).
            EnterCriticalSection(&m_cs);
            ++m_setWindowRgnCount;
            LeaveCriticalSection(&m_cs);
            hRgn = nullptr;
        }
    }

    if (hRgn)
    {
        DeleteObject(hRgn);
    }
}

VOID CALLBACK CD3D12LayeredRegionTracker::TrailingTimerCallback(
    PTP_CALLBACK_INSTANCE,
    PVOID pContext,
    PTP_TIMER)
{
    auto *pSelf = static_cast<CD3D12LayeredRegionTracker *>(pContext);
    if (pSelf)
    {
        pSelf->OnTrailingTimer();
    }
}

void CD3D12LayeredRegionTracker::QueueRegionOnUiThreadLocked(
    HRGN hRgn,
    bool fClearToNull,
    bool fForceDeliver,
    __out HWND *pPostHwnd)
{
    if (pPostHwnd)
    {
        *pPostHwnd = nullptr;
    }

    if (!m_hwnd || !IsWindow(m_hwnd))
    {
        if (hRgn)
        {
            DeleteObject(hRgn);
        }
        return;
    }

    const bool fOnUiThread = (GetCurrentThreadId() == GetWindowThreadProcessId(m_hwnd, nullptr));
    if (fOnUiThread)
    {
        if (SetWindowRgn(m_hwnd, fClearToNull ? nullptr : hRgn, FALSE) != 0)
        {
            ++m_setWindowRgnCount;
            hRgn = nullptr; // Owned by Win32 on success.
        }
        if (hRgn)
        {
            DeleteObject(hRgn);
        }
        return;
    }

    if (m_hPendingRgn)
    {
        DeleteObject(m_hPendingRgn);
        m_hPendingRgn = nullptr;
    }
    m_hPendingRgn = fClearToNull ? nullptr : hRgn;
    m_fHasPendingRgn = true;
    m_fPendingClearRgn = fClearToNull;
    if ((!m_fApplyMsgPosted || fForceDeliver) && pPostHwnd)
    {
        m_fApplyMsgPosted = true;
        *pPostHwnd = m_hwnd;
    }
}

void CD3D12LayeredRegionTracker::DeliverPendingRegionToUiThread(HWND hwnd, bool fSyncBeforePresent)
{
    if (!hwnd || !IsWindow(hwnd))
    {
        return;
    }

    UINT wmApply = GetApplyLayeredRegionWindowMessage();
    if (wmApply == 0)
    {
        return;
    }

    if (fSyncBeforePresent)
    {
        // Execute SetWindowRgn synchronously on the UI thread BEFORE DXGI Present1() flips so DWM
        // never composites new pixels against a stale HRGN. Never call SetWindowRgn cross-thread
        // on timeout because Win32 SetWindowRgn synchronously sends to the UI thread and can stall
        // Present1() or deadlock with a synchronous UI->render flush; fall back to PostMessageW.
        DWORD_PTR dwResult = 0;
        if (SendMessageTimeoutW(hwnd, wmApply, 0, 0, SMTO_ABORTIFHUNG | SMTO_NORMAL, 16, &dwResult) != 0)
        {
            return;
        }
    }

    PostMessageW(hwnd, wmApply, 0, 0);
}

void CD3D12LayeredRegionTracker::ArmTrailingTimerLocked(
    ID3D11Texture2D *pBackdropTexture,
    ID3D11Texture2D *pOverlayTexture,
    const std::vector<RECT> &promotedHitTestRects,
    ULONGLONG delayMs,
    bool fResetIfArmed)
{
    if (m_fShutdown || !m_fInitialized || !m_pTrailingTimer)
    {
        return;
    }

    m_spPendingBackdropTex = pBackdropTexture;
    m_spPendingOverlayTex = pOverlayTexture;
    m_pendingPromotedRects = promotedHitTestRects;

    if (!m_fTrailingTimerArmed || fResetIfArmed)
    {
        ULONGLONG clampedDelay = std::max<ULONGLONG>(1, delayMs);
        LARGE_INTEGER due = {};
        due.QuadPart = -static_cast<LONGLONG>(clampedDelay) * 10000LL;
        FILETIME ft = {};
        ft.dwLowDateTime = due.LowPart;
        ft.dwHighDateTime = static_cast<DWORD>(due.HighPart);
        SetThreadpoolTimer(m_pTrailingTimer, &ft, 0, 10);
        m_fTrailingTimerArmed = true;
    }
}

HRGN CD3D12LayeredRegionTracker::CreateRegionFromRects(const std::vector<RECT> &rects)
{
    if (rects.empty())
    {
        return CreateRectRgn(0, 0, 0, 0);
    }

    size_t rgnDataBytes = sizeof(RGNDATAHEADER) + rects.size() * sizeof(RECT);
    std::vector<BYTE> rgnBuf(rgnDataBytes);
    auto *pData = reinterpret_cast<RGNDATA *>(rgnBuf.data());
    pData->rdh.dwSize = sizeof(RGNDATAHEADER);
    pData->rdh.iType = RDH_RECTANGLES;
    pData->rdh.nCount = static_cast<DWORD>(rects.size());
    pData->rdh.nRgnSize = static_cast<DWORD>(rects.size() * sizeof(RECT));

    RECT bounds = rects[0];
    for (size_t i = 1; i < rects.size(); ++i)
    {
        bounds.left = std::min<LONG>(bounds.left, rects[i].left);
        bounds.top = std::min<LONG>(bounds.top, rects[i].top);
        bounds.right = std::max<LONG>(bounds.right, rects[i].right);
        bounds.bottom = std::max<LONG>(bounds.bottom, rects[i].bottom);
    }
    pData->rdh.rcBound = bounds;
    memcpy(pData->Buffer, rects.data(), rects.size() * sizeof(RECT));

    HRGN hRgn = ExtCreateRegion(nullptr, static_cast<DWORD>(rgnDataBytes), pData);
    if (!hRgn)
    {
        // Defensive fallback if Win32 rejects non-canonical rect ordering.
        hRgn = CreateRectRgn(0, 0, 0, 0);
        if (hRgn)
        {
            for (const RECT &rc : rects)
            {
                if (rc.right > rc.left && rc.bottom > rc.top)
                {
                    HRGN hPart = CreateRectRgnIndirect(&rc);
                    if (hPart)
                    {
                        CombineRgn(hRgn, hRgn, hPart, RGN_OR);
                        DeleteObject(hPart);
                    }
                }
            }
        }
    }
    return hRgn;
}

void CD3D12LayeredRegionTracker::ExtractRectsFromRegion(HRGN hRgn, std::vector<RECT> &outRects)
{
    outRects.clear();
    if (!hRgn)
    {
        return;
    }

    DWORD bytes = GetRegionData(hRgn, 0, nullptr);
    if (bytes < sizeof(RGNDATAHEADER))
    {
        return;
    }

    std::vector<BYTE> buf(bytes);
    if (GetRegionData(hRgn, bytes, reinterpret_cast<RGNDATA *>(buf.data())) == 0)
    {
        return;
    }

    auto *pData = reinterpret_cast<const RGNDATA *>(buf.data());
    auto *pRects = reinterpret_cast<const RECT *>(pData->Buffer);
    outRects.assign(pRects, pRects + pData->rdh.nCount);
}

bool CD3D12LayeredRegionTracker::IsRectCoveredByRects(const RECT &rc, const std::vector<RECT> &coverRects)
{
    if (rc.right <= rc.left || rc.bottom <= rc.top)
    {
        return true;
    }
    if (coverRects.empty())
    {
        return false;
    }

    // Collect distinct sorted Y-breakpoints inside [rc.top, rc.bottom] from intersecting coverRects.
    std::vector<LONG> ys;
    ys.reserve(16);
    ys.push_back(rc.top);
    ys.push_back(rc.bottom);

    std::vector<RECT> overlapping;
    overlapping.reserve(16);
    for (const RECT &c : coverRects)
    {
        if (c.right <= rc.left || c.left >= rc.right || c.bottom <= rc.top || c.top >= rc.bottom)
        {
            continue;
        }
        // Fast single-rect containment check.
        if (c.left <= rc.left && c.top <= rc.top && c.right >= rc.right && c.bottom >= rc.bottom)
        {
            return true;
        }
        overlapping.push_back(c);
        if (c.top > rc.top && c.top < rc.bottom)
        {
            ys.push_back(c.top);
        }
        if (c.bottom > rc.top && c.bottom < rc.bottom)
        {
            ys.push_back(c.bottom);
        }
    }

    if (overlapping.empty())
    {
        return false;
    }

    std::sort(ys.begin(), ys.end());
    ys.erase(std::unique(ys.begin(), ys.end()), ys.end());

    std::vector<std::pair<LONG, LONG>> spans;
    spans.reserve(overlapping.size());

    for (size_t i = 0; i + 1 < ys.size(); ++i)
    {
        LONG y0 = ys[i];
        LONG y1 = ys[i + 1];
        if (y1 <= y0)
        {
            continue;
        }

        spans.clear();
        for (const RECT &c : overlapping)
        {
            if (c.top <= y0 && c.bottom >= y1)
            {
                spans.emplace_back(std::max<LONG>(c.left, rc.left), std::min<LONG>(c.right, rc.right));
            }
        }
        if (spans.empty())
        {
            return false;
        }

        std::sort(spans.begin(), spans.end());
        LONG coveredRight = rc.left;
        for (const auto &sp : spans)
        {
            if (sp.first > coveredRight)
            {
                return false;
            }
            if (sp.second > coveredRight)
            {
                coveredRight = sp.second;
            }
            if (coveredRight >= rc.right)
            {
                break;
            }
        }
        if (coveredRight < rc.right)
        {
            return false;
        }
    }

    return true;
}

bool CD3D12LayeredRegionTracker::AreAllRectsCoveredByRects(
    const std::vector<RECT> &testRects,
    const std::vector<RECT> &coverRects)
{
    for (const RECT &rc : testRects)
    {
        if (!IsRectCoveredByRects(rc, coverRects))
        {
            return false;
        }
    }
    return true;
}

void CD3D12LayeredRegionTracker::BuildComponentBounds(
    const std::vector<RECT> &rects,
    std::vector<RECT> &outComponents)
{
    outComponents.clear();
    if (rects.empty())
    {
        return;
    }

    // Group touching/overlapping rects into axis-aligned connected component bounding boxes.
    // Scanline-emitted rects are top-sorted, so iterative merging converges quickly.
    outComponents.reserve(16);
    for (const RECT &rc : rects)
    {
        RECT cur = rc;
        bool fMergedAny = true;
        while (fMergedAny)
        {
            fMergedAny = false;
            for (size_t i = 0; i < outComponents.size(); )
            {
                const RECT &c = outComponents[i];
                // Touching or overlapping (1px adjacency merges contiguous shapes cleanly).
                if (cur.left <= c.right + 1 && cur.right + 1 >= c.left &&
                    cur.top <= c.bottom + 1 && cur.bottom + 1 >= c.top)
                {
                    cur.left = std::min<LONG>(cur.left, c.left);
                    cur.top = std::min<LONG>(cur.top, c.top);
                    cur.right = std::max<LONG>(cur.right, c.right);
                    cur.bottom = std::max<LONG>(cur.bottom, c.bottom);
                    outComponents[i] = outComponents.back();
                    outComponents.pop_back();
                    fMergedAny = true;
                }
                else
                {
                    ++i;
                }
            }
        }
        outComponents.push_back(cur);
    }
}

bool CD3D12LayeredRegionTracker::IsRectInsideAnyComponentWithTolerance(
    const RECT &rc,
    const std::vector<RECT> &components,
    LONG tolerancePx)
{
    for (const RECT &c : components)
    {
        if (rc.left >= c.left - tolerancePx &&
            rc.top >= c.top - tolerancePx &&
            rc.right <= c.right + tolerancePx &&
            rc.bottom <= c.bottom + tolerancePx)
        {
            return true;
        }
    }
    return false;
}

bool CD3D12LayeredRegionTracker::EnsureCoverageBeforePresent(
    ID3D11Texture2D *pBackdropTexture,
    ID3D11Texture2D *pOverlayTexture,
    const std::vector<RECT> &dirtyRects,
    const std::vector<RECT> &promotedHitTestRects)
{
    if (!pBackdropTexture)
    {
        return false;
    }

    HWND hwndToDeliver = nullptr;
    bool fNeedBorderlineCheck = false;
    bool fNeedExactBeforePresent = false;
    bool fContinuousMotion = false;
    bool fHandledFrame = false;

    EnterCriticalSection(&m_cs);
    if (m_fShutdown || !m_fInitialized || !m_hwnd)
    {
        LeaveCriticalSection(&m_cs);
        return false;
    }

    HWND hwnd = m_hwnd;
    if (!IsWindow(hwnd) || ((GetWindowLongPtrW(hwnd, GWL_EXSTYLE) & WS_EX_TRANSPARENT) != 0))
    {
        LeaveCriticalSection(&m_cs);
        return false;
    }

    // If a prior expansion/relaxation HRGN is still queued on the UI thread, drain it before Present1().
    HWND hwndPendingDrain = m_fHasPendingRgn ? hwnd : nullptr;

    if (m_fForceImmediate || !m_fHasCustomRegion)
    {
        LeaveCriticalSection(&m_cs);
        if (hwndPendingDrain)
        {
            DeliverPendingRegionToUiThread(hwndPendingDrain, /*fSyncBeforePresent*/ true);
        }
        return false;
    }

    ULONGLONG nowMs = GetTickCount64();
    const bool fInThrottle = (m_lastUpdateTickMs != 0 && (nowMs - m_lastUpdateTickMs) < m_minIntervalMs);

    std::vector<RECT> candidates;
    candidates.reserve(dirtyRects.size() + promotedHitTestRects.size() + 1);
    if (dirtyRects.empty())
    {
        if (m_width > 0 && m_height > 0)
        {
            candidates.push_back({ 0, 0, static_cast<LONG>(m_width), static_cast<LONG>(m_height) });
        }
    }
    else
    {
        for (const RECT &rc : dirtyRects)
        {
            RECT clamped = ClampRectToSize(rc, m_width, m_height);
            if (clamped.right > clamped.left && clamped.bottom > clamped.top)
            {
                candidates.push_back(clamped);
            }
        }
    }
    for (const RECT &rc : promotedHitTestRects)
    {
        RECT clamped = ClampRectToSize(rc, m_width, m_height);
        if (clamped.right > clamped.left && clamped.bottom > clamped.top)
        {
            candidates.push_back(clamped);
        }
    }

    bool fAnyUncovered = false;
    bool fNeedClearToNull = false;
    std::vector<RECT> expandBoxes;
    const INT64 winArea = static_cast<INT64>(m_width) * static_cast<INT64>(m_height);

    for (const RECT &rc : candidates)
    {
        // Tier A: already covered by currently installed HRGN (0 GPU work, 0 SetWindowRgn).
        if (IsRectCoveredByRects(rc, m_lastAppliedRects))
        {
            continue;
        }

        fAnyUncovered = true;

        if (!fInThrottle)
        {
            // Outside throttle window: run exact readback + synchronous SetWindowRgn BEFORE Present1().
            // Unchanged silhouettes skip SetWindowRgn cleanly; genuinely new pixels never clip.
            fNeedExactBeforePresent = true;
            break;
        }

        // Tier B (inside throttle): localized dirty rect clearly outside all existing components
        // (and < 50% of window area) -> pure-CPU runway expansion (+96 px), 0 GPU readbacks.
        INT64 rcArea = static_cast<INT64>(rc.right - rc.left) * static_cast<INT64>(rc.bottom - rc.top);
        if (winArea > 0 && rcArea * 2 < winArea &&
            !IsRectInsideAnyComponentWithTolerance(rc, m_componentBounds, 48))
        {
            if (m_fRegionExpandedForMotion)
            {
                // Already expanded once inside this throttle window (very fast jump > runway):
                // relax to NULL once so all subsequent fast frames incur 0 SetWindowRgn calls and 0 clipping.
                fNeedClearToNull = true;
                break;
            }
            expandBoxes.push_back(InflateClamped(rc, kMotionRunwayPx, m_width, m_height));
        }
        else
        {
            // Tier C (inside throttle): full-window dirty rect OR dirty rect near an existing
            // component (e.g. DropShadowEffect AABB on a color-only change). Verify exact alpha
            // so static-alpha repaints perform 0 SetWindowRgn calls while genuine growth expands immediately.
            fNeedBorderlineCheck = true;
        }
    }

    if (fNeedExactBeforePresent)
    {
        fContinuousMotion = (m_throttledSinceLastReadback > 0) || m_fRegionExpandedForMotion;
        m_throttledSinceLastReadback = 0;
        m_spPendingBackdropTex.Reset();
        m_spPendingOverlayTex.Reset();
        m_pendingPromotedRects.clear();
        if (m_pTrailingTimer && m_fTrailingTimerArmed)
        {
            SetThreadpoolTimer(m_pTrailingTimer, nullptr, 0, 0);
            m_fTrailingTimerArmed = false;
        }
    }
    else if (fNeedClearToNull)
    {
        m_fHasCustomRegion = false;
        m_fRegionExpandedForMotion = true;
        m_lastUpdateTickMs = nowMs;
        ++m_regionUpdateCount;
        m_lastAppliedRects.clear();
        m_lastAppliedHash = 0;
        m_componentBounds.clear();
        QueueRegionOnUiThreadLocked(nullptr, /*fClearToNull*/ true, /*fForceDeliver*/ true, &hwndToDeliver);
        ArmTrailingTimerLocked(pBackdropTexture, pOverlayTexture, promotedHitTestRects, m_minIntervalMs, /*fResetIfArmed*/ true);
        fNeedBorderlineCheck = false;
        fHandledFrame = true;
    }
    else if (!expandBoxes.empty())
    {
        HRGN hUnion = CreateRegionFromRects(m_lastAppliedRects);
        if (hUnion)
        {
            for (const RECT &box : expandBoxes)
            {
                HRGN hBox = CreateRectRgnIndirect(&box);
                if (hBox)
                {
                    CombineRgn(hUnion, hUnion, hBox, RGN_OR);
                    DeleteObject(hBox);
                }
            }

            std::vector<RECT> mergedRects;
            ExtractRectsFromRegion(hUnion, mergedRects);
            m_fHasCustomRegion = true;
            m_fRegionExpandedForMotion = true;
            m_lastUpdateTickMs = nowMs;
            ++m_regionUpdateCount;
            m_lastAppliedRects = mergedRects;
            m_lastAppliedHash = HashRects(mergedRects);
            BuildComponentBounds(mergedRects, m_componentBounds);
            QueueRegionOnUiThreadLocked(hUnion, /*fClearToNull*/ false, /*fForceDeliver*/ true, &hwndToDeliver);
            ArmTrailingTimerLocked(pBackdropTexture, pOverlayTexture, promotedHitTestRects, m_minIntervalMs, /*fResetIfArmed*/ true);
            fNeedBorderlineCheck = false;
            fHandledFrame = true;
        }
    }

    LeaveCriticalSection(&m_cs);

    if (fNeedExactBeforePresent)
    {
        return UpdateRegionFromTextures(
            pBackdropTexture,
            pOverlayTexture,
            promotedHitTestRects,
            /*fAllowBlockingMap*/ true,
            /*fIsTrailingSettle*/ false,
            fContinuousMotion,
            &dirtyRects,
            /*fExpandOnlyIfUncovered*/ false,
            /*fSyncBeforePresent*/ true);
    }

    if (hwndToDeliver)
    {
        DeliverPendingRegionToUiThread(hwndToDeliver, /*fSyncBeforePresent*/ true);
        return fHandledFrame;
    }

    if (fNeedBorderlineCheck)
    {
        // Exact alpha verification: 0 SetWindowRgn calls if silhouette is unchanged or shrinking;
        // immediate runway-padded expansion if silhouette genuinely grew outside applied HRGN.
        UpdateRegionFromTextures(
            pBackdropTexture,
            pOverlayTexture,
            promotedHitTestRects,
            /*fAllowBlockingMap*/ true,
            /*fIsTrailingSettle*/ false,
            /*fContinuousMotion*/ true,
            &dirtyRects,
            /*fExpandOnlyIfUncovered*/ true,
            /*fSyncBeforePresent*/ true);
        return false;
    }

    if (!fAnyUncovered && hwndPendingDrain)
    {
        DeliverPendingRegionToUiThread(hwndPendingDrain, /*fSyncBeforePresent*/ true);
    }

    return false;
}

void CD3D12LayeredRegionTracker::OnTrailingTimer()
{
    ComPtr<ID3D11Texture2D> spBackdrop;
    ComPtr<ID3D11Texture2D> spOverlay;
    std::vector<RECT> promotedRects;
    HWND hwnd = nullptr;

    EnterCriticalSection(&m_cs);
    m_fTrailingTimerArmed = false;
    if (m_fShutdown || !m_fInitialized || !m_hwnd)
    {
        LeaveCriticalSection(&m_cs);
        return;
    }
    hwnd = m_hwnd;
    spBackdrop = m_spPendingBackdropTex;
    spOverlay = m_spPendingOverlayTex;
    promotedRects = m_pendingPromotedRects;
    m_spPendingBackdropTex.Reset();
    m_spPendingOverlayTex.Reset();
    m_pendingPromotedRects.clear();
    m_throttledSinceLastReadback = 0;
    LeaveCriticalSection(&m_cs);

    if (!IsWindow(hwnd) || !spBackdrop)
    {
        return;
    }

    LONG_PTR exStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
    if ((exStyle & WS_EX_TRANSPARENT) != 0)
    {
        return;
    }

    UpdateRegionFromTextures(
        spBackdrop.Get(),
        spOverlay.Get(),
        promotedRects,
        /*fAllowBlockingMap*/ true,
        /*fIsTrailingSettle*/ true,
        /*fContinuousMotion*/ false,
        nullptr,
        /*fExpandOnlyIfUncovered*/ false);
}

void CD3D12LayeredRegionTracker::NotifyFramePresented(
    ID3D11Texture2D *pBackdropTexture,
    ID3D11Texture2D *pOverlayTexture,
    const std::vector<RECT> &dirtyRects,
    const std::vector<RECT> &promotedHitTestRects,
    bool fContentDirty)
{
    if (!pBackdropTexture)
    {
        return;
    }

    HWND hwnd = nullptr;
    bool fForceImmediate = false;
    UINT32 minIntervalMs = kDefaultMinIntervalMs;
    ULONGLONG lastTick = 0;
    bool fExpandedForMotion = false;

    EnterCriticalSection(&m_cs);
    if (m_fShutdown || !m_fInitialized || !m_hwnd)
    {
        LeaveCriticalSection(&m_cs);
        return;
    }
    hwnd = m_hwnd;
    fForceImmediate = m_fForceImmediate;
    minIntervalMs = m_minIntervalMs;
    lastTick = m_lastUpdateTickMs;
    fExpandedForMotion = m_fRegionExpandedForMotion;
    LeaveCriticalSection(&m_cs);

    if (!IsWindow(hwnd))
    {
        return;
    }

    // WS_EX_TRANSPARENT windows pass all pointer input through unconditionally; no HRGN needed.
    LONG_PTR exStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
    if ((exStyle & WS_EX_TRANSPARENT) != 0)
    {
        return;
    }

    if (!fForceImmediate && !fContentDirty)
    {
        return;
    }

    ULONGLONG nowMs = GetTickCount64();
    if (!fForceImmediate && lastTick != 0 && (nowMs - lastTick) < minIntervalMs)
    {
        // Throttled: zero GPU readback, zero CPU scan, zero SetWindowRgn.
        // Coalesce a trailing timer so the settled exact region applies once motion pauses.
        EnterCriticalSection(&m_cs);
        if (!m_fShutdown && m_fInitialized)
        {
            ++m_throttledFrameCount;
            ++m_throttledSinceLastReadback;
            ULONGLONG elapsed = nowMs - m_lastUpdateTickMs;
            ULONGLONG remainingMs = (elapsed < m_minIntervalMs) ? (m_minIntervalMs - elapsed) : 1;
            // While expanded for motion, debounce the settle timer to minIntervalMs so we don't
            // prematurely tighten mid-animation.
            ULONGLONG delayMs = m_fRegionExpandedForMotion ? m_minIntervalMs : remainingMs;
            ArmTrailingTimerLocked(
                pBackdropTexture,
                pOverlayTexture,
                promotedHitTestRects,
                delayMs,
                /*fResetIfArmed*/ m_fRegionExpandedForMotion);
        }
        LeaveCriticalSection(&m_cs);
        return;
    }

    // Outside throttle window: cancel pending trailing timer and evaluate exact readback.
    bool fContinuousMotion = false;
    bool fMayExpand = false;
    EnterCriticalSection(&m_cs);
    fContinuousMotion = (m_throttledSinceLastReadback > 0) || m_fRegionExpandedForMotion;
    m_throttledSinceLastReadback = 0;
    if (m_fHasCustomRegion)
    {
        if (dirtyRects.empty())
        {
            fMayExpand = true;
        }
        else
        {
            for (const RECT &rc : dirtyRects)
            {
                RECT clamped = ClampRectToSize(rc, m_width, m_height);
                if (clamped.right > clamped.left && clamped.bottom > clamped.top &&
                    !IsRectCoveredByRects(clamped, m_lastAppliedRects))
                {
                    fMayExpand = true;
                    break;
                }
            }
        }
    }
    m_spPendingBackdropTex.Reset();
    m_spPendingOverlayTex.Reset();
    m_pendingPromotedRects.clear();
    if (m_pTrailingTimer && m_fTrailingTimerArmed)
    {
        SetThreadpoolTimer(m_pTrailingTimer, nullptr, 0, 0);
        m_fTrailingTimerArmed = false;
    }
    LeaveCriticalSection(&m_cs);

    // If region is already relaxed to NULL during active continuous animation, keep it NULL
    // with zero GPU readbacks and zero SetWindowRgn calls until motion pauses (trailing settle).
    if (!fForceImmediate && fExpandedForMotion && !fMayExpand)
    {
        EnterCriticalSection(&m_cs);
        if (!m_fShutdown && m_fInitialized && !m_fHasCustomRegion && m_fRegionExpandedForMotion)
        {
            m_lastUpdateTickMs = nowMs;
            ++m_throttledFrameCount;
            ArmTrailingTimerLocked(
                pBackdropTexture,
                pOverlayTexture,
                promotedHitTestRects,
                m_minIntervalMs,
                /*fResetIfArmed*/ true);
            LeaveCriticalSection(&m_cs);
            return;
        }
        LeaveCriticalSection(&m_cs);
    }

    // First frame, resize, or uncovered expansion uses blocking map for zero-clipping immediacy;
    // covered updates prefer non-blocking map and defer to trailing timer if GPU busy.
    bool fUpdated = UpdateRegionFromTextures(
        pBackdropTexture,
        pOverlayTexture,
        promotedHitTestRects,
        /*fAllowBlockingMap*/ (fForceImmediate || fMayExpand),
        /*fIsTrailingSettle*/ false,
        fContinuousMotion,
        &dirtyRects,
        /*fExpandOnlyIfUncovered*/ false);

    if (!fUpdated && !fForceImmediate)
    {
        EnterCriticalSection(&m_cs);
        if (!m_fShutdown && m_fInitialized)
        {
            m_lastUpdateTickMs = nowMs;
            ++m_throttledFrameCount;
            ArmTrailingTimerLocked(
                pBackdropTexture,
                pOverlayTexture,
                promotedHitTestRects,
                16,
                /*fResetIfArmed*/ false);
        }
        LeaveCriticalSection(&m_cs);
    }
}

HRESULT CD3D12LayeredRegionTracker::EnsureStagingTexture(
    ComPtr<ID3D11Texture2D> &spStaging,
    UINT &cachedW,
    UINT &cachedH,
    UINT width,
    UINT height)
{
    if (spStaging && cachedW == width && cachedH == height)
    {
        return S_OK;
    }

    spStaging.Reset();
    cachedW = 0;
    cachedH = 0;

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<ID3D11Device> spD3D11 = mgr.GetD3D11Device();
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
    desc.Usage = D3D11_USAGE_STAGING;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;

    HRESULT hr = spD3D11->CreateTexture2D(&desc, nullptr, &spStaging);
    if (SUCCEEDED(hr))
    {
        cachedW = width;
        cachedH = height;
    }
    return hr;
}

bool CD3D12LayeredRegionTracker::UpdateRegionFromTextures(
    ID3D11Texture2D *pBackdropTexture,
    ID3D11Texture2D *pOverlayTexture,
    const std::vector<RECT> &promotedHitTestRects,
    bool fAllowBlockingMap,
    bool fIsTrailingSettle,
    bool fContinuousMotion,
    const std::vector<RECT> *pDirtyRects,
    bool fExpandOnlyIfUncovered,
    bool fSyncBeforePresent)
{
    LARGE_INTEGER qpcFreq = {};
    LARGE_INTEGER qpcStart = {};
    QueryPerformanceFrequency(&qpcFreq);
    QueryPerformanceCounter(&qpcStart);

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<ID3D11DeviceContext> spCtx = mgr.GetD3D11Context();
    if (!spCtx || !pBackdropTexture)
    {
        return false;
    }

    D3D11_TEXTURE2D_DESC bdDesc = {};
    pBackdropTexture->GetDesc(&bdDesc);
    UINT w = bdDesc.Width;
    UINT h = bdDesc.Height;
    if (w == 0 || h == 0)
    {
        return false;
    }

    bool fUseOverlay = false;
    if (pOverlayTexture)
    {
        D3D11_TEXTURE2D_DESC ovDesc = {};
        pOverlayTexture->GetDesc(&ovDesc);
        if (ovDesc.Width == w && ovDesc.Height == h)
        {
            fUseOverlay = true;
        }
    }

    std::vector<RECT> rects;

    EnterCriticalSection(&mgr.GetDeviceLock());

    HRESULT hr = EnsureStagingTexture(m_spBackdropStagingTex, m_backdropStagingW, m_backdropStagingH, w, h);
    if (SUCCEEDED(hr) && fUseOverlay)
    {
        hr = EnsureStagingTexture(m_spOverlayStagingTex, m_overlayStagingW, m_overlayStagingH, w, h);
    }

    bool fMapped = false;
    if (SUCCEEDED(hr))
    {
        spCtx->CopyResource(m_spBackdropStagingTex.Get(), pBackdropTexture);
        if (fUseOverlay)
        {
            spCtx->CopyResource(m_spOverlayStagingTex.Get(), pOverlayTexture);
        }

        // Flush D3D11On12 commands so the copy executes promptly on the D3D12 queue.
        spCtx->Flush();

        UINT mapFlags = fAllowBlockingMap ? 0u : D3D11_MAP_FLAG_DO_NOT_WAIT;
        D3D11_MAPPED_SUBRESOURCE bdMapped = {};
        hr = spCtx->Map(m_spBackdropStagingTex.Get(), 0, D3D11_MAP_READ, mapFlags, &bdMapped);
        if (hr == DXGI_ERROR_WAS_STILL_DRAWING && !fAllowBlockingMap)
        {
            LeaveCriticalSection(&mgr.GetDeviceLock());
            return false;
        }

        if (SUCCEEDED(hr))
        {
            D3D11_MAPPED_SUBRESOURCE ovMapped = {};
            bool fOvMapped = false;
            if (fUseOverlay)
            {
                HRESULT hrOv = spCtx->Map(m_spOverlayStagingTex.Get(), 0, D3D11_MAP_READ, 0, &ovMapped);
                if (SUCCEEDED(hrOv))
                {
                    fOvMapped = true;
                }
            }

            BuildAlphaRects(
                static_cast<const BYTE *>(bdMapped.pData),
                bdMapped.RowPitch,
                fOvMapped ? static_cast<const BYTE *>(ovMapped.pData) : nullptr,
                fOvMapped ? ovMapped.RowPitch : 0,
                w,
                h,
                promotedHitTestRects,
                rects);

            if (fOvMapped)
            {
                spCtx->Unmap(m_spOverlayStagingTex.Get(), 0);
            }
            spCtx->Unmap(m_spBackdropStagingTex.Get(), 0);
            fMapped = true;
        }
    }

    LeaveCriticalSection(&mgr.GetDeviceLock());

    if (!fMapped)
    {
        return false;
    }

    if (rects.size() > kMaxRegionRects)
    {
        std::vector<RECT> coalesced;
        CoalesceRectsToTiles(rects, w, h, 4, coalesced);
        if (coalesced.size() > kMaxRegionRects)
        {
            std::vector<RECT> coarse;
            CoalesceRectsToTiles(coalesced, w, h, 8, coarse);
            rects.swap(coarse);
        }
        else
        {
            rects.swap(coalesced);
        }
    }

    LARGE_INTEGER qpcEnd = {};
    QueryPerformanceCounter(&qpcEnd);
    UINT32 durationUs = (qpcFreq.QuadPart > 0)
        ? static_cast<UINT32>(((qpcEnd.QuadPart - qpcStart.QuadPart) * 1000000LL) / qpcFreq.QuadPart)
        : 0;
    ULONGLONG nowMs = GetTickCount64();

    HWND hwndToPost = nullptr;
    EnterCriticalSection(&m_cs);
    if (!m_fShutdown && m_fInitialized)
    {
        ApplyRectsToWindowLocked(
            rects,
            w,
            h,
            nowMs,
            durationUs,
            fIsTrailingSettle,
            fContinuousMotion,
            pDirtyRects,
            fExpandOnlyIfUncovered,
            fSyncBeforePresent,
            pBackdropTexture,
            pOverlayTexture,
            promotedHitTestRects,
            &hwndToPost);
    }
    LeaveCriticalSection(&m_cs);

    if (hwndToPost)
    {
        DeliverPendingRegionToUiThread(hwndToPost, fSyncBeforePresent);
    }

    return true;
}

void CD3D12LayeredRegionTracker::BuildAlphaRects(
    const BYTE *pBackdropData,
    UINT backdropPitch,
    const BYTE *pOverlayData,
    UINT overlayPitch,
    UINT width,
    UINT height,
    const std::vector<RECT> &promotedHitTestRects,
    std::vector<RECT> &outRects)
{
    outRects.clear();
    if (width == 0 || height == 0 || (!pBackdropData && !pOverlayData && promotedHitTestRects.empty()))
    {
        return;
    }

    // Clamp promoted WUC visual hit-test bounds to window dimensions once up front.
    std::vector<RECT> validPromoted;
    validPromoted.reserve(promotedHitTestRects.size());
    for (const RECT &rc : promotedHitTestRects)
    {
        RECT clamped = {};
        clamped.left = std::max<LONG>(0, std::min<LONG>(rc.left, static_cast<LONG>(width)));
        clamped.top = std::max<LONG>(0, std::min<LONG>(rc.top, static_cast<LONG>(height)));
        clamped.right = std::max<LONG>(0, std::min<LONG>(rc.right, static_cast<LONG>(width)));
        clamped.bottom = std::max<LONG>(0, std::min<LONG>(rc.bottom, static_cast<LONG>(height)));
        if (clamped.right > clamped.left && clamped.bottom > clamped.top)
        {
            validPromoted.push_back(clamped);
        }
    }

    std::vector<std::pair<LONG, LONG>> prevRowSpans;
    std::vector<std::pair<LONG, LONG>> rowSpans;
    prevRowSpans.reserve(32);
    rowSpans.reserve(32);
    outRects.reserve(64);
    size_t bandStartIdx = 0;

    for (UINT y = 0; y < height; ++y)
    {
        const BYTE *pBdRow = pBackdropData ? (pBackdropData + static_cast<size_t>(y) * backdropPitch) : nullptr;
        const BYTE *pOvRow = pOverlayData ? (pOverlayData + static_cast<size_t>(y) * overlayPitch) : nullptr;

        rowSpans.clear();

        // Scan horizontal spans of alpha > 0 with 8-byte fast zero-alpha skipping.
        UINT x = 0;
        while (x < width)
        {
            while (x + 2 <= width && AreTwoPixelsTransparent(pBdRow, pOvRow, x))
            {
                x += 2;
            }
            while (x < width && !IsRowPixelOpaque(pBdRow, pOvRow, x))
            {
                ++x;
            }
            if (x >= width)
            {
                break;
            }

            UINT xStart = x;
            ++x;
            while (x < width && IsRowPixelOpaque(pBdRow, pOvRow, x))
            {
                ++x;
            }
            rowSpans.emplace_back(static_cast<LONG>(xStart), static_cast<LONG>(x));
        }

        // Union promoted WUC visual spans intersecting this scanline.
        if (!validPromoted.empty())
        {
            bool fAdded = false;
            LONG ly = static_cast<LONG>(y);
            for (const RECT &rc : validPromoted)
            {
                if (ly >= rc.top && ly < rc.bottom)
                {
                    rowSpans.emplace_back(rc.left, rc.right);
                    fAdded = true;
                }
            }
            if (fAdded && rowSpans.size() > 1)
            {
                std::sort(rowSpans.begin(), rowSpans.end());
                size_t writeIdx = 0;
                for (size_t i = 1; i < rowSpans.size(); ++i)
                {
                    if (rowSpans[i].first <= rowSpans[writeIdx].second)
                    {
                        if (rowSpans[i].second > rowSpans[writeIdx].second)
                        {
                            rowSpans[writeIdx].second = rowSpans[i].second;
                        }
                    }
                    else
                    {
                        ++writeIdx;
                        rowSpans[writeIdx] = rowSpans[i];
                    }
                }
                rowSpans.resize(writeIdx + 1);
            }
        }

        // Emit strict Win32 YX-banded rectangles (all rects in a horizontal band share identical
        // top/bottom) so ExtCreateRegion always succeeds via its O(N) canonical fast path.
        if (!rowSpans.empty() && rowSpans == prevRowSpans)
        {
            const LONG nextBottom = static_cast<LONG>(y + 1);
            for (size_t i = bandStartIdx; i < outRects.size(); ++i)
            {
                outRects[i].bottom = nextBottom;
            }
        }
        else
        {
            bandStartIdx = outRects.size();
            for (const auto &sp : rowSpans)
            {
                outRects.push_back({ sp.first, static_cast<LONG>(y), sp.second, static_cast<LONG>(y + 1) });
            }
            prevRowSpans = rowSpans;
        }
    }
}

void CD3D12LayeredRegionTracker::CoalesceRectsToTiles(
    const std::vector<RECT> &inRects,
    UINT width,
    UINT height,
    UINT tileSize,
    std::vector<RECT> &outRects)
{
    outRects.clear();
    if (inRects.empty() || width == 0 || height == 0 || tileSize == 0)
    {
        return;
    }

    UINT gridW = (width + tileSize - 1) / tileSize;
    UINT gridH = (height + tileSize - 1) / tileSize;
    std::vector<BYTE> occupancy(static_cast<size_t>(gridW) * gridH, 0);

    for (const RECT &rc : inRects)
    {
        UINT tx0 = static_cast<UINT>(std::max<LONG>(0, rc.left)) / tileSize;
        UINT ty0 = static_cast<UINT>(std::max<LONG>(0, rc.top)) / tileSize;
        UINT tx1 = std::min<UINT>(gridW, (static_cast<UINT>(std::max<LONG>(0, rc.right)) + tileSize - 1) / tileSize);
        UINT ty1 = std::min<UINT>(gridH, (static_cast<UINT>(std::max<LONG>(0, rc.bottom)) + tileSize - 1) / tileSize);
        for (UINT ty = ty0; ty < ty1; ++ty)
        {
            memset(&occupancy[static_cast<size_t>(ty) * gridW + tx0], 1, tx1 - tx0);
        }
    }

    std::vector<std::pair<LONG, LONG>> prevRowSpans;
    std::vector<std::pair<LONG, LONG>> rowSpans;
    size_t bandStartIdx = 0;

    for (UINT ty = 0; ty < gridH; ++ty)
    {
        LONG y0 = static_cast<LONG>(ty * tileSize);
        LONG y1 = static_cast<LONG>(std::min<UINT>((ty + 1) * tileSize, height));
        rowSpans.clear();

        UINT tx = 0;
        while (tx < gridW)
        {
            while (tx < gridW && occupancy[static_cast<size_t>(ty) * gridW + tx] == 0)
            {
                ++tx;
            }
            if (tx >= gridW)
            {
                break;
            }
            UINT txStart = tx;
            while (tx < gridW && occupancy[static_cast<size_t>(ty) * gridW + tx] != 0)
            {
                ++tx;
            }

            LONG x0 = static_cast<LONG>(txStart * tileSize);
            LONG x1 = static_cast<LONG>(std::min<UINT>(tx * tileSize, width));
            rowSpans.emplace_back(x0, x1);
        }

        if (!rowSpans.empty() && rowSpans == prevRowSpans)
        {
            for (size_t i = bandStartIdx; i < outRects.size(); ++i)
            {
                outRects[i].bottom = y1;
            }
        }
        else
        {
            bandStartIdx = outRects.size();
            for (const auto &sp : rowSpans)
            {
                outRects.push_back({ sp.first, y0, sp.second, y1 });
            }
            prevRowSpans = rowSpans;
        }
    }
}

UINT64 CD3D12LayeredRegionTracker::HashRects(const std::vector<RECT> &rects)
{
    UINT64 h = 14695981039346656037ULL;
    for (const RECT &r : rects)
    {
        const BYTE *p = reinterpret_cast<const BYTE *>(&r);
        for (size_t i = 0; i < sizeof(RECT); ++i)
        {
            h ^= p[i];
            h *= 1099511628211ULL;
        }
    }
    return h;
}

void CD3D12LayeredRegionTracker::ApplyRectsToWindowLocked(
    const std::vector<RECT> &rects,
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
    __out HWND *pPostHwnd)
{
    if (pPostHwnd)
    {
        *pPostHwnd = nullptr;
    }

    m_lastUpdateDurationUs = durationUs;

    if (!m_hwnd || !IsWindow(m_hwnd))
    {
        return;
    }

    const UINT64 exactHash = HashRects(rects);
    const bool fExactUnchanged = (!m_fForceImmediate &&
        exactHash == m_lastExactHash &&
        RectsVectorEqual(rects, m_lastExactRects));

    // Mid-throttle borderline check: only expand if newly visible pixels actually escape the applied HRGN.
    if (fExpandOnlyIfUncovered)
    {
        if (fExactUnchanged)
        {
            ++m_skippedUnchangedCount;
            return;
        }
        if (m_fHasCustomRegion && AreAllRectsCoveredByRects(rects, m_lastAppliedRects))
        {
            // Pure shrink mid-throttle: defer tightening to the trailing settle timer (0 SetWindowRgn calls).
            return;
        }
    }

    m_fForceImmediate = false;
    m_lastUpdateTickMs = nowMs;
    ++m_regionUpdateCount;

    // Check if the window is completely opaque (single rect covering [0, 0, width, height]).
    const bool fFullyOpaque = (rects.size() == 1 &&
        rects[0].left == 0 &&
        rects[0].top == 0 &&
        rects[0].right == static_cast<LONG>(width) &&
        rects[0].bottom == static_cast<LONG>(height));

    if (fFullyOpaque)
    {
        m_lastExactRects = rects;
        m_lastExactHash = exactHash;
        m_fRegionExpandedForMotion = false;

        if (!m_fHasCustomRegion)
        {
            ++m_skippedUnchangedCount;
            m_lastAppliedRects = rects;
            m_lastAppliedHash = exactHash;
            BuildComponentBounds(rects, m_componentBounds);
            return;
        }

        m_fHasCustomRegion = false;
        m_lastAppliedRects = rects;
        m_lastAppliedHash = exactHash;
        BuildComponentBounds(rects, m_componentBounds);
        QueueRegionOnUiThreadLocked(nullptr, /*fClearToNull*/ true, fForceDeliver, pPostHwnd);
        return;
    }

    // Exact silhouette matches the previous exact silhouette.
    if (fExactUnchanged)
    {
        if (!m_fRegionExpandedForMotion && m_fHasCustomRegion)
        {
            ++m_skippedUnchangedCount;
            return;
        }
        // Otherwise we previously expanded/relaxed for motion and motion has now settled:
        // fall through to re-tighten back to the exact pixel-accurate HRGN.
    }
    else
    {
        m_lastExactRects = rects;
        m_lastExactHash = exactHash;
    }

    // During continuous motion (not first frame, not trailing settle), pad newly expanding areas
    // with a motion runway so subsequent throttled frames remain unclipped with 0 SetWindowRgn calls.
    if (fContinuousMotion && !fIsTrailingSettle && !fExactUnchanged)
    {
        if (!m_fHasCustomRegion && m_fRegionExpandedForMotion)
        {
            // Already relaxed to NULL during fast animation: stay NULL with 0 SetWindowRgn calls.
            ArmTrailingTimerLocked(pBackdropTexture, pOverlayTexture, promotedHitTestRects, m_minIntervalMs, /*fResetIfArmed*/ true);
            return;
        }

        // Collect bounding box of any new exact rects not yet covered by m_lastAppliedRects.
        bool fHasUncovered = false;
        RECT uncoveredBounds = { LONG_MAX, LONG_MAX, LONG_MIN, LONG_MIN };
        for (const RECT &rc : rects)
        {
            if (!m_fHasCustomRegion || !IsRectCoveredByRects(rc, m_lastAppliedRects))
            {
                uncoveredBounds.left = std::min<LONG>(uncoveredBounds.left, rc.left);
                uncoveredBounds.top = std::min<LONG>(uncoveredBounds.top, rc.top);
                uncoveredBounds.right = std::max<LONG>(uncoveredBounds.right, rc.right);
                uncoveredBounds.bottom = std::max<LONG>(uncoveredBounds.bottom, rc.bottom);
                fHasUncovered = true;
            }
        }

        if (fHasUncovered)
        {
            RECT runway = InflateClamped(uncoveredBounds, kMotionRunwayPx, width, height);
            INT64 runwayArea = static_cast<INT64>(runway.right - runway.left) * static_cast<INT64>(runway.bottom - runway.top);
            INT64 winArea = static_cast<INT64>(width) * static_cast<INT64>(height);

            if (winArea > 0 && runwayArea * 2 >= winArea)
            {
                m_fHasCustomRegion = false;
                m_fRegionExpandedForMotion = true;
                m_lastAppliedRects.clear();
                m_lastAppliedHash = 0;
                m_componentBounds.clear();
                QueueRegionOnUiThreadLocked(nullptr, /*fClearToNull*/ true, fForceDeliver, pPostHwnd);
                ArmTrailingTimerLocked(pBackdropTexture, pOverlayTexture, promotedHitTestRects, m_minIntervalMs, /*fResetIfArmed*/ true);
                return;
            }

            HRGN hRgn = CreateRegionFromRects(rects);
            if (hRgn)
            {
                HRGN hRunway = CreateRectRgnIndirect(&runway);
                if (hRunway)
                {
                    CombineRgn(hRgn, hRgn, hRunway, RGN_OR);
                    DeleteObject(hRunway);
                }

                std::vector<RECT> mergedRects;
                ExtractRectsFromRegion(hRgn, mergedRects);
                m_fHasCustomRegion = true;
                m_fRegionExpandedForMotion = true;
                m_lastAppliedRects = mergedRects;
                m_lastAppliedHash = HashRects(mergedRects);
                BuildComponentBounds(mergedRects, m_componentBounds);
                QueueRegionOnUiThreadLocked(hRgn, /*fClearToNull*/ false, fForceDeliver, pPostHwnd);
                ArmTrailingTimerLocked(pBackdropTexture, pOverlayTexture, promotedHitTestRects, m_minIntervalMs, /*fResetIfArmed*/ true);
                return;
            }
        }
        else if (m_fRegionExpandedForMotion)
        {
            // All new pixels still fit inside our motion runway; keep it alive until motion pauses.
            ArmTrailingTimerLocked(pBackdropTexture, pOverlayTexture, promotedHitTestRects, m_minIntervalMs, /*fResetIfArmed*/ true);
            return;
        }
    }

    // Install exact pixel-accurate alpha > 0 region (first frame, static change, or trailing settle).
    if (m_fHasCustomRegion &&
        exactHash == m_lastAppliedHash &&
        RectsVectorEqual(rects, m_lastAppliedRects))
    {
        m_fRegionExpandedForMotion = false;
        ++m_skippedUnchangedCount;
        return;
    }

    HRGN hRgn = CreateRegionFromRects(rects);
    if (hRgn)
    {
        m_fHasCustomRegion = true;
        m_fRegionExpandedForMotion = false;
        m_lastAppliedRects = rects;
        m_lastAppliedHash = exactHash;
        BuildComponentBounds(rects, m_componentBounds);
        QueueRegionOnUiThreadLocked(hRgn, /*fClearToNull*/ false, fForceDeliver, pPostHwnd);
    }
}

void CD3D12LayeredRegionTracker::GetStats(__out MilWucLayeredRegionStats *pStats) const
{
    if (!pStats || pStats->StructSize < sizeof(MilWucLayeredRegionStats))
    {
        return;
    }

    EnterCriticalSection(&m_cs);
    pStats->RegionUpdateCount = m_regionUpdateCount;
    pStats->SetWindowRgnCount = m_setWindowRgnCount;
    pStats->SkippedUnchangedCount = m_skippedUnchangedCount;
    pStats->ThrottledFrameCount = m_throttledFrameCount;
    pStats->LastRectCount = static_cast<UINT32>(m_lastAppliedRects.size());
    pStats->MinIntervalMs = m_minIntervalMs;
    pStats->HasCustomRegion = m_fHasCustomRegion ? 1u : 0u;
    pStats->IsGpuLayeredActive = m_fInitialized ? 1u : 0u;
    pStats->LastUpdateDurationUs = m_lastUpdateDurationUs;
    pStats->LastUpdateTickMs = m_lastUpdateTickMs;
    LeaveCriticalSection(&m_cs);
}
