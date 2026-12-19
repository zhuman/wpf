// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12DeviceManager.h"
#include "D3D12SurfaceSharing.h"

using Microsoft::WRL::ComPtr;

namespace
{
    inline float HalfToFloat(UINT16 h)
    {
        UINT32 sign = (static_cast<UINT32>(h & 0x8000u)) << 16;
        UINT32 exp = (h >> 10) & 0x1Fu;
        UINT32 mant = h & 0x03FFu;

        UINT32 fBits = 0;
        if (exp == 0)
        {
            if (mant == 0)
            {
                fBits = sign;
            }
            else
            {
                // Subnormal
                exp = 1;
                while ((mant & 0x0400u) == 0)
                {
                    mant <<= 1;
                    --exp;
                }
                mant &= 0x03FFu;
                fBits = sign | ((exp + (127 - 15)) << 23) | (mant << 13);
            }
        }
        else if (exp == 31)
        {
            // Inf / NaN
            fBits = sign | 0x7F800000u | (mant << 13);
        }
        else
        {
            fBits = sign | ((exp + (127 - 15)) << 23) | (mant << 13);
        }

        float result = 0.0f;
        std::memcpy(&result, &fBits, sizeof(result));
        return result;
    }

    inline BYTE FloatToByteClamped(float v)
    {
        if (!(v > 0.0f))
        {
            return 0;
        }
        if (v >= 1.0f)
        {
            return 255;
        }
        return static_cast<BYTE>(v * 255.0f + 0.5f);
    }

    inline WpfRenderBackend GetEffectiveD3D12Backend()
    {
        WpfRenderBackend backend = GetWpfRenderBackend();
        return (backend == WpfRenderBackend::D3D12Warp)
            ? WpfRenderBackend::D3D12Warp
            : WpfRenderBackend::D3D12;
    }

    // Monotonic release fence value signaled on CPU when hatches open so any
    // producer awaiting release of active/superseded slots unblocks immediately.
    constexpr UINT64 c_hatchOpenReleaseFenceValue = (1ULL << 62);
    constexpr DWORD c_detachInitialWaitMs = 500;
    constexpr DWORD c_detachRecoveryWaitMs = 1000;

    // Draining a released D3D11On12 wrapped resource requires two Flushes: the first flushes
    // D3D11's deferred-destruction list into D3D11On12's DestroyResource DDI (which queues the
    // underlying ID3D12Resource in D3D12TranslationLayer), and the second runs the deferred-deletion
    // pass that releases completed ID3D12Resource references immediately.
    inline void FlushD3D11DeferredDestruction(ID3D11DeviceContext *pCtx)
    {
        if (pCtx)
        {
            pCtx->Flush();
            pCtx->Flush();
        }
    }
}

SRWLOCK CD3D12SharedSurfaceSet::s_registryLock = SRWLOCK_INIT;
std::vector<CD3D12SharedSurfaceSet *> CD3D12SharedSurfaceSet::s_instances;

/* static */ void CD3D12SharedSurfaceSet::RegisterInstance(CD3D12SharedSurfaceSet *pInstance)
{
    AcquireSRWLockExclusive(&s_registryLock);
    s_instances.push_back(pInstance);
    ReleaseSRWLockExclusive(&s_registryLock);
}

/* static */ void CD3D12SharedSurfaceSet::UnregisterInstance(CD3D12SharedSurfaceSet *pInstance)
{
    AcquireSRWLockExclusive(&s_registryLock);
    auto it = std::find(s_instances.begin(), s_instances.end(), pInstance);
    if (it != s_instances.end())
    {
        s_instances.erase(it);
    }
    ReleaseSRWLockExclusive(&s_registryLock);
}

/* static */ void CD3D12SharedSurfaceSet::SignalFenceTargets(
    const std::vector<FenceSignalTarget> &targets)
{
    bool hasReleaseFence = false;

    for (const FenceSignalTarget &target : targets)
    {
        if (target.spFence && target.targetValue > 0)
        {
            if (target.isReleaseFence)
            {
                hasReleaseFence = true;
            }
            UINT64 completed = target.spFence->GetCompletedValue();
            if (completed != UINT64_MAX && completed < target.targetValue)
            {
                target.spFence->Signal(target.targetValue);
            }
        }
    }

    // Re-signal release fences on WPF's shared command queue after CPU-signaling producer waits:
    // an already-queued CommandQueue::Signal(releaseFence, relN) executes once the queue unblocks
    // and would otherwise regress m_spReleaseFence back below c_hatchOpenReleaseFenceValue.
    if (hasReleaseFence)
    {
        CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
        if (mgr.IsInitialized())
        {
            EnterCriticalSection(&mgr.GetDeviceLock());
            ComPtr<ID3D12CommandQueue> spQueue = mgr.GetCommandQueue();
            if (spQueue)
            {
                for (const FenceSignalTarget &target : targets)
                {
                    if (target.isReleaseFence && target.spFence && target.targetValue > 0)
                    {
                        spQueue->Signal(target.spFence.Get(), target.targetValue);
                    }
                }
            }
            LeaveCriticalSection(&mgr.GetDeviceLock());
        }
    }
}

CD3D12SharedSurfaceSet::CD3D12SharedSurfaceSet()
    : m_hatchLock(SRWLOCK_INIT)
    , m_dpiX(96.0)
    , m_dpiY(96.0)
    , m_uVersion(0)
    , m_pfnAvailable(nullptr)
    , m_pfnAdapterChanged(nullptr)
    , m_fEnableSoftwareFallback(false)
    , m_fDetached(false)
    , m_fHatchesOpen(false)
    , m_fFrontBufferAvailable(false)
    , m_ulDeviceGeneration(0)
    , m_adapterLuid(0)
    , m_fIsSoftwareAdapter(false)
    , m_uMaxProducerWaitValue(0)
    , m_uLastSignaledReleaseFence(0)
    , m_uLastProcessedPresentSeq(0)
    , m_fHasActiveSlot(false)
    , m_activeSlotId(0)
    , m_fActiveSlotAcquired(false)
    , m_fActiveUsesInternalFront(false)
    , m_activeDesc{}
    , m_internalFrontDesc{}
    , m_stagingFormat(DXGI_FORMAT_UNKNOWN)
    , m_stagingWidth(0)
    , m_stagingHeight(0)
    , m_pCpuShadow(nullptr)
    , m_fCpuShadowDirty(true)
{
    InitializeCriticalSection(&m_cs);
    RegisterInstance(this);
}

CD3D12SharedSurfaceSet::~CD3D12SharedSurfaceSet()
{
    Detach();
    UnregisterInstance(this);

    // Evict cached HW bitmap realizations (such as D3D9 system-memory ref surfaces)
    // before freeing m_pCpuShadow's backing bits.
    ReleaseResources();

    EnterCriticalSection(&m_cs);
    ReleaseInterface(m_pCpuShadow);
    m_spStagingTex.Reset();
    m_spInternalFrontD2DBitmap.Reset();
    m_spInternalFrontTex.Reset();
    m_slots.clear();
    m_retiredSlots.clear();
    m_spProducerFence.Reset();
    m_retiredProducerFences.clear();
    m_spReleaseFence.Reset();
    LeaveCriticalSection(&m_cs);

    DeleteCriticalSection(&m_cs);
}

/* static */ HRESULT CD3D12SharedSurfaceSet::Create(
    double dpiX,
    double dpiY,
    UINT uVersion,
    PFN_FrontBufferAvailableCallback pfnAvailable,
    PFN_AdapterChangedCallback pfnAdapterChanged,
    bool fEnableSoftwareFallback,
    CD3D12SharedSurfaceSet **ppSurfaceSet)
{
    if (!ppSurfaceSet || dpiX <= 0.0 || dpiY <= 0.0)
    {
        return E_INVALIDARG;
    }

    *ppSurfaceSet = nullptr;

    CD3D12SharedSurfaceSet *pSet = new CD3D12SharedSurfaceSet();
    if (!pSet)
    {
        return E_OUTOFMEMORY;
    }
    pSet->AddRef();

    HRESULT hr = pSet->Initialize(
        dpiX,
        dpiY,
        uVersion,
        pfnAvailable,
        pfnAdapterChanged,
        fEnableSoftwareFallback);
    if (FAILED(hr))
    {
        pSet->Release();
        return hr;
    }

    *ppSurfaceSet = pSet;
    return S_OK;
}

HRESULT CD3D12SharedSurfaceSet::Initialize(
    double dpiX,
    double dpiY,
    UINT uVersion,
    PFN_FrontBufferAvailableCallback pfnAvailable,
    PFN_AdapterChangedCallback pfnAdapterChanged,
    bool fEnableSoftwareFallback)
{
    EnterCriticalSection(&m_cs);

    m_dpiX = dpiX;
    m_dpiY = dpiY;
    m_uVersion = uVersion;
    m_pfnAvailable = pfnAvailable;
    m_pfnAdapterChanged = pfnAdapterChanged;
    m_fEnableSoftwareFallback = fEnableSoftwareFallback;

    HRESULT hr = EnsureDeviceStateLocked();

    LeaveCriticalSection(&m_cs);
    return hr;
}

STDMETHODIMP CD3D12SharedSurfaceSet::HrFindInterface(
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

/* static */ bool CD3D12SharedSurfaceSet::IsSupportedDxgiFormat(UINT32 dxgiFormat)
{
    switch (static_cast<DXGI_FORMAT>(dxgiFormat))
    {
    case DXGI_FORMAT_B8G8R8A8_UNORM:
    case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB:
    case DXGI_FORMAT_R8G8B8A8_UNORM:
    case DXGI_FORMAT_R16G16B16A16_FLOAT:
    case DXGI_FORMAT_R10G10B10A2_UNORM:
        return true;
    default:
        return false;
    }
}

/* static */ bool CD3D12SharedSurfaceSet::IsSupportedSampleCount(UINT32 sampleCount)
{
    return sampleCount == 1 || sampleCount == 2 || sampleCount == 4 || sampleCount == 8;
}

/* static */ D2D1_ALPHA_MODE CD3D12SharedSurfaceSet::ToD2DAlphaMode(UINT32 alphaMode)
{
    switch (static_cast<AlphaMode>(alphaMode))
    {
    case AlphaMode::Ignore:
        return D2D1_ALPHA_MODE_IGNORE;
    case AlphaMode::Straight:
        return D2D1_ALPHA_MODE_STRAIGHT;
    case AlphaMode::Premultiplied:
    default:
        return D2D1_ALPHA_MODE_PREMULTIPLIED;
    }
}

/* static */ DXGI_FORMAT CD3D12SharedSurfaceSet::ResolveInternalFormat(UINT32 dxgiFormat)
{
    return static_cast<DXGI_FORMAT>(dxgiFormat);
}

HRESULT CD3D12SharedSurfaceSet::EnsureDeviceStateLocked()
{
    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    HRESULT hr = mgr.EnsureInitialized(GetEffectiveD3D12Backend());
    if (FAILED(hr))
    {
        m_fFrontBufferAvailable = false;
        return hr;
    }

    ULONG currentGen = mgr.GetDisplayUniqueness();
    if (m_ulDeviceGeneration == currentGen && m_spReleaseFence)
    {
        m_fFrontBufferAvailable = true;
        return S_OK;
    }

    // First initialization or device recovery after reset/adapter change
    m_slots.clear();
    m_retiredSlots.clear();
    {
        ComPtr<ID3D12Fence> spOldProducerFence;
        ComPtr<ID3D12Fence> spOldReleaseFence;
        std::vector<RetiredProducerFence> oldRetiredFences;

        AcquireSRWLockExclusive(&m_hatchLock);
        spOldProducerFence = std::move(m_spProducerFence);
        spOldReleaseFence = std::move(m_spReleaseFence);
        oldRetiredFences = std::move(m_retiredProducerFences);
        m_uMaxProducerWaitValue = 0;
        ReleaseSRWLockExclusive(&m_hatchLock);
    }
    m_spInternalFrontD2DBitmap.Reset();
    m_spInternalFrontTex.Reset();
    m_spStagingTex.Reset();
    m_fHasActiveSlot = false;
    m_activeSlotId = 0;
    m_fActiveSlotAcquired = false;
    m_fActiveUsesInternalFront = false;
    m_fCpuShadowDirty = true;

    ComPtr<ID3D12Device> spDevice = mgr.GetD3D12Device();
    if (!spDevice)
    {
        m_fFrontBufferAvailable = false;
        return E_FAIL;
    }

    ComPtr<ID3D12Fence> spNewReleaseFence;
    hr = spDevice->CreateFence(0, D3D12_FENCE_FLAG_SHARED, IID_PPV_ARGS(&spNewReleaseFence));
    if (FAILED(hr))
    {
        m_fFrontBufferAvailable = false;
        return hr;
    }

    bool fHatchesOpen = false;
    AcquireSRWLockExclusive(&m_hatchLock);
    m_spReleaseFence = spNewReleaseFence;
    fHatchesOpen = m_fHatchesOpen;
    ReleaseSRWLockExclusive(&m_hatchLock);

    if (fHatchesOpen)
    {
        spNewReleaseFence->Signal(c_hatchOpenReleaseFenceValue);
    }

    m_ulDeviceGeneration = currentGen;
    m_adapterLuid = mgr.GetAdapterLuidInt64();
    m_fIsSoftwareAdapter = mgr.IsWarp();
    m_uLastSignaledReleaseFence = 0;
    m_fFrontBufferAvailable = true;

    return S_OK;
}

bool CD3D12SharedSurfaceSet::AreHatchesOpen() const
{
    AcquireSRWLockShared(&m_hatchLock);
    bool open = m_fHatchesOpen;
    ReleaseSRWLockShared(&m_hatchLock);
    return open;
}

void CD3D12SharedSurfaceSet::CollectPendingProducerSignalsHatchLocked(
    std::vector<FenceSignalTarget> &outTargets)
{
    if (m_spProducerFence && m_uMaxProducerWaitValue > 0)
    {
        outTargets.push_back({ m_spProducerFence, m_uMaxProducerWaitValue, false });
    }

    for (const RetiredProducerFence &retired : m_retiredProducerFences)
    {
        if (retired.spFence && retired.maxQueuedWaitValue > 0)
        {
            outTargets.push_back({ retired.spFence, retired.maxQueuedWaitValue, false });
        }
    }
}

void CD3D12SharedSurfaceSet::CollectOpenHatchSignalsHatchLocked(
    std::vector<FenceSignalTarget> &outTargets)
{
    m_fHatchesOpen = true;
    CollectPendingProducerSignalsHatchLocked(outTargets);

    if (m_spReleaseFence)
    {
        outTargets.push_back({ m_spReleaseFence, c_hatchOpenReleaseFenceValue, true });
    }
}

void CD3D12SharedSurfaceSet::ReapRetiredProducerFencesHatchLocked(
    UINT64 lastProcessedPresentSeq,
    std::vector<ComPtr<ID3D12Fence>> &outExpiredFences)
{
    if (m_retiredProducerFences.empty())
    {
        return;
    }

    auto it = m_retiredProducerFences.begin();
    while (it != m_retiredProducerFences.end())
    {
        bool allPresentsProcessed = (lastProcessedPresentSeq >= it->lastPresentSequence);
        bool allWaitsComplete =
            (it->maxQueuedWaitValue == 0) ||
            !it->spFence ||
            (it->spFence->GetCompletedValue() >= it->maxQueuedWaitValue);

        if (allPresentsProcessed && allWaitsComplete)
        {
            if (it->spFence)
            {
                outExpiredFences.push_back(std::move(it->spFence));
            }
            it = m_retiredProducerFences.erase(it);
        }
        else
        {
            ++it;
        }
    }
}

bool CD3D12SharedSurfaceSet::PrepareProducerWait(
    UINT64 presentSequence,
    UINT64 producerFenceValue,
    ComPtr<ID3D12Fence> &spOutFence)
{
    spOutFence.Reset();
    if (producerFenceValue == 0)
    {
        return false;
    }

    AcquireSRWLockExclusive(&m_hatchLock);

    if (m_fHatchesOpen)
    {
        ReleaseSRWLockExclusive(&m_hatchLock);
        return false;
    }

    bool fSelected = false;
    for (RetiredProducerFence &retired : m_retiredProducerFences)
    {
        if (!fSelected && presentSequence > 0 && presentSequence <= retired.lastPresentSequence)
        {
            spOutFence = retired.spFence;
            if (producerFenceValue > retired.maxQueuedWaitValue)
            {
                retired.maxQueuedWaitValue = producerFenceValue;
            }
            fSelected = true;
            break;
        }
    }

    if (!fSelected && m_spProducerFence)
    {
        spOutFence = m_spProducerFence;
        if (producerFenceValue > m_uMaxProducerWaitValue)
        {
            m_uMaxProducerWaitValue = producerFenceValue;
        }
    }

    ReleaseSRWLockExclusive(&m_hatchLock);
    return spOutFence != nullptr;
}

void CD3D12SharedSurfaceSet::UnblockPendingProducerWaits()
{
    std::vector<FenceSignalTarget> targets;
    AcquireSRWLockShared(&m_hatchLock);
    CollectPendingProducerSignalsHatchLocked(targets);
    ReleaseSRWLockShared(&m_hatchLock);

    SignalFenceTargets(targets);
}

void CD3D12SharedSurfaceSet::OpenHatches()
{
    std::vector<FenceSignalTarget> targets;
    AcquireSRWLockExclusive(&m_hatchLock);
    CollectOpenHatchSignalsHatchLocked(targets);
    ReleaseSRWLockExclusive(&m_hatchLock);

    SignalFenceTargets(targets);
}

/* static */ void CD3D12SharedSurfaceSet::UnblockAllPendingProducerWaits()
{
    std::vector<FenceSignalTarget> targets;
    AcquireSRWLockShared(&s_registryLock);
    for (CD3D12SharedSurfaceSet *pSet : s_instances)
    {
        if (pSet)
        {
            AcquireSRWLockShared(&pSet->m_hatchLock);
            pSet->CollectPendingProducerSignalsHatchLocked(targets);
            ReleaseSRWLockShared(&pSet->m_hatchLock);
        }
    }
    ReleaseSRWLockShared(&s_registryLock);

    SignalFenceTargets(targets);
}

/* static */ void CD3D12SharedSurfaceSet::OpenAllHatches()
{
    std::vector<FenceSignalTarget> targets;
    AcquireSRWLockShared(&s_registryLock);
    for (CD3D12SharedSurfaceSet *pSet : s_instances)
    {
        if (pSet)
        {
            AcquireSRWLockExclusive(&pSet->m_hatchLock);
            pSet->CollectOpenHatchSignalsHatchLocked(targets);
            ReleaseSRWLockExclusive(&pSet->m_hatchLock);
        }
    }
    ReleaseSRWLockShared(&s_registryLock);

    SignalFenceTargets(targets);
}

void CD3D12SharedSurfaceSet::Detach()
{
    EnterCriticalSection(&m_cs);

    if (m_fDetached)
    {
        LeaveCriticalSection(&m_cs);
        return;
    }

    m_fDetached = true;
    m_pfnAvailable = nullptr;
    m_pfnAdapterChanged = nullptr;

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    if (mgr.IsInitialized() && m_ulDeviceGeneration == mgr.GetDisplayUniqueness())
    {
        EnterCriticalSection(&mgr.GetDeviceLock());

        ComPtr<ID3D11On12Device> sp11On12 = mgr.GetD3D11On12Device();
        ComPtr<ID3D11DeviceContext> spD3D11Ctx = mgr.GetD3D11Context();
        ComPtr<ID3D12CommandQueue> spQueue = mgr.GetCommandQueue();

        if (m_fActiveSlotAcquired && sp11On12 && spD3D11Ctx)
        {
            auto it = m_slots.find(m_activeSlotId);
            if (it != m_slots.end() && it->second.spWrappedTex)
            {
                ID3D11Resource *pRes = it->second.spWrappedTex.Get();
                sp11On12->ReleaseWrappedResources(&pRes, 1);
                spD3D11Ctx->Flush();
            }
            m_fActiveSlotAcquired = false;
        }

        const bool fHatchesOpen = AreHatchesOpen();

        // Signal release fence so any producer awaiting release of the last active slot wakes up cleanly.
        if (!fHatchesOpen && spQueue && m_spReleaseFence)
        {
            UINT64 finalSignal = m_uLastSignaledReleaseFence + 1;
            if (SUCCEEDED(spQueue->Signal(m_spReleaseFence.Get(), finalSignal)))
            {
                m_uLastSignaledReleaseFence = finalSignal;
            }
        }

        // Wait for GPU to finish referencing any wrapped textures before dropping ComPtrs.
        if (fHatchesOpen || AreHatchesOpen())
        {
            // Hatches already unblocked producer waits and CPU-signaled m_spReleaseFence, so drain
            // WPF's command queue directly to avoid releasing resources still referenced on the GPU.
            mgr.FlushAndWaitForGpu();
        }
        else if (m_spReleaseFence && m_uLastSignaledReleaseFence > 0)
        {
            UINT64 completed = m_spReleaseFence->GetCompletedValue();
            if (completed >= c_hatchOpenReleaseFenceValue || AreHatchesOpen())
            {
                mgr.FlushAndWaitForGpu();
            }
            else if (completed < m_uLastSignaledReleaseFence)
            {
                HANDLE hEvt = CreateEventW(nullptr, FALSE, FALSE, nullptr);
                if (hEvt)
                {
                    if (SUCCEEDED(m_spReleaseFence->SetEventOnCompletion(m_uLastSignaledReleaseFence, hEvt)))
                    {
                        if (WaitForSingleObject(hEvt, c_detachInitialWaitMs) == WAIT_TIMEOUT)
                        {
                            UnblockPendingProducerWaits();
                            if (WaitForSingleObject(hEvt, c_detachRecoveryWaitMs) == WAIT_TIMEOUT)
                            {
                                UnblockAllPendingProducerWaits();
                                WaitForSingleObject(hEvt, c_detachRecoveryWaitMs);
                            }
                        }
                    }
                    CloseHandle(hEvt);
                }

                // If hatches opened mid-wait and CPU-signaled m_spReleaseFence early, drain WPF's
                // command queue directly before releasing wrapped resources.
                if (AreHatchesOpen())
                {
                    mgr.FlushAndWaitForGpu();
                }
            }
        }

        m_slots.clear();
        m_retiredSlots.clear();
        m_spInternalFrontD2DBitmap.Reset();
        m_spInternalFrontTex.Reset();
        m_spStagingTex.Reset();
        {
            ComPtr<ID3D12Fence> spOldProducerFence;
            std::vector<RetiredProducerFence> oldRetiredFences;
            AcquireSRWLockExclusive(&m_hatchLock);
            spOldProducerFence = std::move(m_spProducerFence);
            oldRetiredFences = std::move(m_retiredProducerFences);
            m_uMaxProducerWaitValue = 0;
            ReleaseSRWLockExclusive(&m_hatchLock);
        }

        FlushD3D11DeferredDestruction(spD3D11Ctx.Get());

        LeaveCriticalSection(&mgr.GetDeviceLock());
    }
    else
    {
        m_fActiveSlotAcquired = false;
        m_slots.clear();
        m_retiredSlots.clear();
        m_spInternalFrontD2DBitmap.Reset();
        m_spInternalFrontTex.Reset();
        m_spStagingTex.Reset();
        {
            ComPtr<ID3D12Fence> spOldProducerFence;
            std::vector<RetiredProducerFence> oldRetiredFences;
            AcquireSRWLockExclusive(&m_hatchLock);
            spOldProducerFence = std::move(m_spProducerFence);
            oldRetiredFences = std::move(m_retiredProducerFences);
            m_uMaxProducerWaitValue = 0;
            ReleaseSRWLockExclusive(&m_hatchLock);
        }
    }

    m_internalFrontDesc = {};
    m_stagingWidth = 0;
    m_stagingHeight = 0;
    m_stagingFormat = DXGI_FORMAT_UNKNOWN;
    ReleaseInterface(m_pCpuShadow);
    m_fHasActiveSlot = false;
    m_fActiveUsesInternalFront = false;
    LeaveCriticalSection(&m_cs);
}

HRESULT CD3D12SharedSurfaceSet::GetAdapterInfo(
    INT64 *pAdapterLuid,
    BOOL *pfIsSoftwareAdapter,
    BOOL *pfIsAvailable)
{
    if (!pAdapterLuid || !pfIsSoftwareAdapter || !pfIsAvailable)
    {
        return E_INVALIDARG;
    }

    EnterCriticalSection(&m_cs);

    HRESULT hr = S_OK;
    if (!m_fDetached)
    {
        hr = EnsureDeviceStateLocked();
    }

    *pAdapterLuid = m_adapterLuid;
    *pfIsSoftwareAdapter = m_fIsSoftwareAdapter ? TRUE : FALSE;
    *pfIsAvailable = (!m_fDetached && m_fFrontBufferAvailable) ? TRUE : FALSE;

    LeaveCriticalSection(&m_cs);
    return hr;
}

HRESULT CD3D12SharedSurfaceSet::GetNativeDevice(ID3D12Device **ppDevice)
{
    if (!ppDevice)
    {
        return E_INVALIDARG;
    }
    *ppDevice = nullptr;

    EnterCriticalSection(&m_cs);

    if (m_fDetached)
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    HRESULT hr = EnsureDeviceStateLocked();
    if (SUCCEEDED(hr))
    {
        CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
        ComPtr<ID3D12Device> spDevice = mgr.GetD3D12Device();
        if (spDevice)
        {
            *ppDevice = spDevice.Detach();
        }
        else
        {
            hr = E_FAIL;
        }
    }

    LeaveCriticalSection(&m_cs);
    return hr;
}

HRESULT CD3D12SharedSurfaceSet::SetProducerFenceHandle(
    HANDLE hFenceNtHandle,
    UINT64 lastPresentSequenceOnPreviousFence)
{
    EnterCriticalSection(&m_cs);

    if (m_fDetached)
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    HRESULT hr = EnsureDeviceStateLocked();
    if (FAILED(hr))
    {
        LeaveCriticalSection(&m_cs);
        return hr;
    }

    ComPtr<ID3D12Fence> spNewFence;
    if (hFenceNtHandle != nullptr && hFenceNtHandle != INVALID_HANDLE_VALUE)
    {
        CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
        ComPtr<ID3D12Device> spDevice = mgr.GetD3D12Device();
        if (!spDevice)
        {
            LeaveCriticalSection(&m_cs);
            return E_FAIL;
        }

        hr = spDevice->OpenSharedHandle(hFenceNtHandle, IID_PPV_ARGS(&spNewFence));
        if (FAILED(hr))
        {
            LeaveCriticalSection(&m_cs);
            return hr;
        }
    }

    // Retire the previous fence if earlier Presents on the async DUCE channel or in-flight
    // GPU queue waits still reference it so ProcessPresent waits on the fence those values
    // belong to and stall recovery/hatch open can still signal it.
    std::vector<ComPtr<ID3D12Fence>> expiredFences;
    {
        AcquireSRWLockExclusive(&m_hatchLock);
        if (m_spProducerFence)
        {
            bool hasUnprocessedPresents =
                (lastPresentSequenceOnPreviousFence > m_uLastProcessedPresentSeq);
            bool hasIncompleteWaits =
                (m_uMaxProducerWaitValue > 0) &&
                (m_spProducerFence->GetCompletedValue() < m_uMaxProducerWaitValue);

            if (hasUnprocessedPresents || hasIncompleteWaits)
            {
                RetiredProducerFence retired;
                retired.spFence = std::move(m_spProducerFence);
                retired.lastPresentSequence = lastPresentSequenceOnPreviousFence;
                retired.maxQueuedWaitValue = m_uMaxProducerWaitValue;
                m_retiredProducerFences.push_back(std::move(retired));
            }
            else
            {
                expiredFences.push_back(std::move(m_spProducerFence));
            }
        }

        m_spProducerFence = std::move(spNewFence);
        m_uMaxProducerWaitValue = 0;
        ReapRetiredProducerFencesHatchLocked(m_uLastProcessedPresentSeq, expiredFences);
        ReleaseSRWLockExclusive(&m_hatchLock);
    }

    LeaveCriticalSection(&m_cs);
    return S_OK;
}

HRESULT CD3D12SharedSurfaceSet::DuplicateReleaseFenceHandle(HANDLE *phOutNtHandle)
{
    if (!phOutNtHandle)
    {
        return E_INVALIDARG;
    }
    *phOutNtHandle = nullptr;

    EnterCriticalSection(&m_cs);

    if (m_fDetached)
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    HRESULT hr = EnsureDeviceStateLocked();
    if (FAILED(hr) || !m_spReleaseFence)
    {
        LeaveCriticalSection(&m_cs);
        return FAILED(hr) ? hr : E_FAIL;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<ID3D12Device> spDevice = mgr.GetD3D12Device();
    if (!spDevice)
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    HANDLE hShared = nullptr;
    hr = spDevice->CreateSharedHandle(
        m_spReleaseFence.Get(),
        nullptr,
        GENERIC_ALL,
        nullptr,
        &hShared);
    if (SUCCEEDED(hr))
    {
        *phOutNtHandle = hShared;
    }

    LeaveCriticalSection(&m_cs);
    return hr;
}

UINT64 CD3D12SharedSurfaceSet::GetCompletedReleaseFenceValue()
{
    EnterCriticalSection(&m_cs);
    UINT64 completed = 0;
    if (m_spReleaseFence)
    {
        completed = m_spReleaseFence->GetCompletedValue();
        if (!m_retiredSlots.empty())
        {
            ReapRetiredSlotsLocked();
        }
    }
    LeaveCriticalSection(&m_cs);
    return completed;
}

HRESULT CD3D12SharedSurfaceSet::RegisterSurfaceHandle(
    UINT32 slotId,
    HANDLE hSurfaceNtHandle,
    const SurfaceDescriptor &desc)
{
    if (hSurfaceNtHandle == nullptr || hSurfaceNtHandle == INVALID_HANDLE_VALUE)
    {
        return E_INVALIDARG;
    }

    EnterCriticalSection(&m_cs);

    if (m_fDetached)
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    HRESULT hr = EnsureDeviceStateLocked();
    if (FAILED(hr))
    {
        LeaveCriticalSection(&m_cs);
        return hr;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<ID3D12Device> spDevice = mgr.GetD3D12Device();
    if (!spDevice)
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    ComPtr<ID3D12Resource> spD3D12Res;
    hr = spDevice->OpenSharedHandle(hSurfaceNtHandle, IID_PPV_ARGS(&spD3D12Res));
    if (SUCCEEDED(hr))
    {
        hr = RegisterD3D12ResourceLocked(slotId, spD3D12Res.Get(), desc);
    }

    LeaveCriticalSection(&m_cs);
    return hr;
}

HRESULT CD3D12SharedSurfaceSet::RegisterDirect3D12Resource(
    UINT32 slotId,
    IUnknown *pD3D12Resource,
    const SurfaceDescriptor &desc)
{
    if (!pD3D12Resource)
    {
        return E_INVALIDARG;
    }

    EnterCriticalSection(&m_cs);

    if (m_fDetached)
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    HRESULT hr = EnsureDeviceStateLocked();
    if (FAILED(hr))
    {
        LeaveCriticalSection(&m_cs);
        return hr;
    }

    ComPtr<ID3D12Resource> spD3D12Res;
    hr = pD3D12Resource->QueryInterface(IID_PPV_ARGS(&spD3D12Res));
    if (SUCCEEDED(hr))
    {
        // Verify resource belongs to WPF's D3D12 device
        CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
        ComPtr<ID3D12Device> spWpfDevice = mgr.GetD3D12Device();
        ComPtr<ID3D12Device> spResDevice;
        hr = spD3D12Res->GetDevice(IID_PPV_ARGS(&spResDevice));
        if (SUCCEEDED(hr) && spResDevice.Get() != spWpfDevice.Get())
        {
            hr = E_INVALIDARG;
        }
    }

    if (SUCCEEDED(hr))
    {
        hr = RegisterD3D12ResourceLocked(slotId, spD3D12Res.Get(), desc);
    }

    LeaveCriticalSection(&m_cs);
    return hr;
}

HRESULT CD3D12SharedSurfaceSet::RegisterD3D12ResourceLocked(
    UINT32 slotId,
    ID3D12Resource *pD3D12Res,
    const SurfaceDescriptor &desc)
{
    if (slotId == 0 ||
        !pD3D12Res ||
        desc.Width == 0 ||
        desc.Height == 0 ||
        !IsSupportedDxgiFormat(desc.DxgiFormat) ||
        !IsSupportedSampleCount(desc.SampleCount) ||
        desc.AlphaMode > static_cast<UINT32>(AlphaMode::Straight) ||
        desc.PresentMode > static_cast<UINT32>(PresentMode::CopyDirtyRects))
    {
        return E_INVALIDARG;
    }

    if (m_slots.find(slotId) != m_slots.end())
    {
        return E_INVALIDARG;
    }

    // Validate actual D3D12 resource description against caller descriptor
    D3D12_RESOURCE_DESC resDesc = pD3D12Res->GetDesc();
    if (resDesc.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D ||
        resDesc.Width != desc.Width ||
        resDesc.Height != desc.Height ||
        resDesc.Format != static_cast<DXGI_FORMAT>(desc.DxgiFormat) ||
        resDesc.SampleDesc.Count != desc.SampleCount)
    {
        return E_INVALIDARG;
    }

    bool fNeedsInternalCopy =
        (desc.PresentMode == static_cast<UINT32>(PresentMode::CopyDirtyRects)) ||
        (desc.SampleCount > 1) ||
        (desc.AlphaMode == static_cast<UINT32>(AlphaMode::Straight)) ||
        ((resDesc.Flags & D3D12_RESOURCE_FLAG_DENY_SHADER_RESOURCE) != 0);

    bool fNeedsSrv =
        (!fNeedsInternalCopy ||
         (desc.AlphaMode == static_cast<UINT32>(AlphaMode::Straight) && desc.SampleCount == 1)) &&
        ((resDesc.Flags & D3D12_RESOURCE_FLAG_DENY_SHADER_RESOURCE) == 0);

    D3D11_RESOURCE_FLAGS d3d11Flags = {};
    if (fNeedsSrv)
    {
        d3d11Flags.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    }
    else if (desc.SampleCount > 1)
    {
        // D3D11 requires MSAA textures to declare at least one bind flag (RT or SRV).
        if ((resDesc.Flags & D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET) != 0)
        {
            d3d11Flags.BindFlags = D3D11_BIND_RENDER_TARGET;
        }
        else if ((resDesc.Flags & D3D12_RESOURCE_FLAG_DENY_SHADER_RESOURCE) == 0)
        {
            d3d11Flags.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        }
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    EnterCriticalSection(&mgr.GetDeviceLock());

    ComPtr<ID3D11On12Device> sp11On12 = mgr.GetD3D11On12Device();
    ComPtr<ID3D11DeviceContext> spD3D11Ctx = mgr.GetD3D11Context();
    ComPtr<ID3D11Texture2D> spWrappedTex;
    HRESULT hr = S_OK;

    if (!sp11On12 || !spD3D11Ctx)
    {
        hr = E_FAIL;
    }
    else
    {
        hr = sp11On12->CreateWrappedResource(
            pD3D12Res,
            &d3d11Flags,
            D3D12_RESOURCE_STATE_COMMON,
            D3D12_RESOURCE_STATE_COMMON,
            IID_PPV_ARGS(&spWrappedTex));

        // If SRV binding was rejected by the resource flags, fall back to BindFlags = 0 + internal copy.
        if (FAILED(hr) && !fNeedsInternalCopy)
        {
            fNeedsInternalCopy = true;
            d3d11Flags.BindFlags = 0;
            hr = sp11On12->CreateWrappedResource(
                pD3D12Res,
                &d3d11Flags,
                D3D12_RESOURCE_STATE_COMMON,
                D3D12_RESOURCE_STATE_COMMON,
                IID_PPV_ARGS(&spWrappedTex));
        }

        if (SUCCEEDED(hr) && spWrappedTex)
        {
            // CreateWrappedResource leaves the resource ACQUIRED; immediately release it back to
            // D3D12_RESOURCE_STATE_COMMON so the producer can render into it before the first Present.
            ID3D11Resource *pRes = spWrappedTex.Get();
            sp11On12->ReleaseWrappedResources(&pRes, 1);
            spD3D11Ctx->Flush();
        }
    }

    LeaveCriticalSection(&mgr.GetDeviceLock());

    if (FAILED(hr))
    {
        return hr;
    }

    if (desc.DpiX > 0.0 && desc.DpiY > 0.0)
    {
        m_dpiX = desc.DpiX;
        m_dpiY = desc.DpiY;
    }

    SurfaceSlot slot;
    slot.slotId = slotId;
    slot.desc = desc;
    slot.fUsesInternalCopy = fNeedsInternalCopy;
    slot.spD3D12Resource = pD3D12Res;
    slot.spWrappedTex = spWrappedTex;
    m_slots.emplace(slotId, std::move(slot));

    ReapRetiredSlotsLocked();
    return S_OK;
}

HRESULT CD3D12SharedSurfaceSet::EnsureInternalFrontTextureLocked(
    const SurfaceDescriptor &desc,
    ID3D11Device *pD3D11Device)
{
    if (!pD3D11Device)
    {
        return E_FAIL;
    }

    DXGI_FORMAT targetFmt = ResolveInternalFormat(desc.DxgiFormat);
    if (m_spInternalFrontTex &&
        m_internalFrontDesc.Width == desc.Width &&
        m_internalFrontDesc.Height == desc.Height &&
        m_internalFrontDesc.DxgiFormat == static_cast<UINT32>(targetFmt) &&
        m_internalFrontDesc.AlphaMode == desc.AlphaMode)
    {
        return S_OK;
    }

    m_spInternalFrontD2DBitmap.Reset();
    m_spInternalFrontTex.Reset();

    D3D11_TEXTURE2D_DESC td = {};
    td.Width = desc.Width;
    td.Height = desc.Height;
    td.MipLevels = 1;
    td.ArraySize = 1;
    td.Format = targetFmt;
    td.SampleDesc.Count = 1;
    td.SampleDesc.Quality = 0;
    td.Usage = D3D11_USAGE_DEFAULT;
    td.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;

    HRESULT hr = pD3D11Device->CreateTexture2D(&td, nullptr, &m_spInternalFrontTex);
    if (SUCCEEDED(hr))
    {
        m_internalFrontDesc = desc;
        m_internalFrontDesc.DxgiFormat = static_cast<UINT32>(targetFmt);
        m_internalFrontDesc.SampleCount = 1;
    }

    return hr;
}

HRESULT CD3D12SharedSurfaceSet::SignalReleaseFenceLocked(
    ID3D12CommandQueue *pQueue,
    UINT64 releaseFenceValue)
{
    if (releaseFenceValue == 0 || !pQueue || !m_spReleaseFence || AreHatchesOpen())
    {
        return S_OK;
    }

    if (releaseFenceValue <= m_uLastSignaledReleaseFence)
    {
        return S_OK;
    }

    HRESULT hr = pQueue->Signal(m_spReleaseFence.Get(), releaseFenceValue);
    if (SUCCEEDED(hr))
    {
        m_uLastSignaledReleaseFence = releaseFenceValue;
    }
    return hr;
}

void CD3D12SharedSurfaceSet::ReapRetiredSlotsLocked()
{
    // When hatches are open, m_spReleaseFence was CPU-signaled to c_hatchOpenReleaseFenceValue
    // and no longer reflects GPU completion; Detach() drains WPF's queue before freeing slots.
    if (m_retiredSlots.empty() || !m_spReleaseFence || AreHatchesOpen())
    {
        return;
    }

    UINT64 completed = m_spReleaseFence->GetCompletedValue();
    std::vector<RetiredSlot> toDestroy;
    auto it = m_retiredSlots.begin();
    while (it != m_retiredSlots.end())
    {
        if (completed >= it->retireFenceValue)
        {
            toDestroy.push_back(std::move(*it));
            it = m_retiredSlots.erase(it);
        }
        else
        {
            ++it;
        }
    }

    if (toDestroy.empty())
    {
        return;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    if (mgr.IsInitialized() && m_ulDeviceGeneration == mgr.GetDisplayUniqueness())
    {
        EnterCriticalSection(&mgr.GetDeviceLock());
        ComPtr<ID3D11DeviceContext> spD3D11Ctx = mgr.GetD3D11Context();
        for (RetiredSlot &slot : toDestroy)
        {
            slot.spD2DBitmap.Reset();
            slot.spWrappedTex.Reset();
            slot.spD3D12Resource.Reset();
        }
        toDestroy.clear();
        FlushD3D11DeferredDestruction(spD3D11Ctx.Get());
        LeaveCriticalSection(&mgr.GetDeviceLock());
    }
}

HRESULT CD3D12SharedSurfaceSet::ProcessPresent(
    UINT32 slotId,
    UINT32 prevSlotId,
    UINT64 producerFenceValue,
    UINT64 releaseFenceValue,
    UINT64 presentSequence,
    const MilRectL *pDirtyRects,
    UINT32 dirtyRectCount)
{
    UNREFERENCED_PARAMETER(prevSlotId);

    PFN_FrontBufferAvailableCallback pfnAvailable = nullptr;
    PFN_AdapterChangedCallback pfnAdapterChanged = nullptr;
    INT64 oldLuid = 0;
    INT64 newLuid = 0;
    BOOL newIsSoftware = FALSE;
    UINT version = 0;
    bool notifyUnavailable = false;
    bool notifyAdapterChanged = false;

    EnterCriticalSection(&m_cs);

    if (m_fDetached || AreHatchesOpen())
    {
        LeaveCriticalSection(&m_cs);
        return S_OK;
    }

    // Deduplicate across async + sync channels (e.g., RenderTargetBitmap capturing a live HWND image)
    if (presentSequence != 0 && presentSequence <= m_uLastProcessedPresentSeq)
    {
        LeaveCriticalSection(&m_cs);
        return S_OK;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    if (!mgr.IsInitialized() || m_ulDeviceGeneration != mgr.GetDisplayUniqueness())
    {
        oldLuid = m_adapterLuid;
        HRESULT hrInit = EnsureDeviceStateLocked();
        if (SUCCEEDED(hrInit) && oldLuid != m_adapterLuid)
        {
            notifyAdapterChanged = true;
            newLuid = m_adapterLuid;
            newIsSoftware = m_fIsSoftwareAdapter ? TRUE : FALSE;
            pfnAdapterChanged = m_pfnAdapterChanged;
        }
        notifyUnavailable = true;
        pfnAvailable = m_pfnAvailable;
        version = m_uVersion;

        LeaveCriticalSection(&m_cs);

        if (notifyUnavailable && pfnAvailable)
        {
            pfnAvailable(FALSE, version);
        }
        if (notifyAdapterChanged && pfnAdapterChanged)
        {
            pfnAdapterChanged(oldLuid, newLuid, newIsSoftware);
        }
        return S_OK;
    }

    auto slotIt = m_slots.find(slotId);
    if (slotIt == m_slots.end())
    {
        // Slot was unregistered before this present arrived; still signal releaseFenceValue
        // so producer never deadlocks.
        EnterCriticalSection(&mgr.GetDeviceLock());
        ComPtr<ID3D12CommandQueue> spQueue = mgr.GetCommandQueue();
        SignalReleaseFenceLocked(spQueue.Get(), releaseFenceValue);
        LeaveCriticalSection(&mgr.GetDeviceLock());
        if (presentSequence > m_uLastProcessedPresentSeq)
        {
            m_uLastProcessedPresentSeq = presentSequence;
        }
        {
            std::vector<ComPtr<ID3D12Fence>> expiredFences;
            AcquireSRWLockExclusive(&m_hatchLock);
            ReapRetiredProducerFencesHatchLocked(m_uLastProcessedPresentSeq, expiredFences);
            ReleaseSRWLockExclusive(&m_hatchLock);
        }
        LeaveCriticalSection(&m_cs);
        return S_OK;
    }

    SurfaceSlot &currSlot = slotIt->second;
    const bool prevHasActive = m_fHasActiveSlot;
    const SurfaceDescriptor prevDesc = m_activeDesc;
    HRESULT hr = S_OK;

    EnterCriticalSection(&mgr.GetDeviceLock());

    ComPtr<ID3D12CommandQueue> spQueue = mgr.GetCommandQueue();
    ComPtr<ID3D11Device> spD3D11Device = mgr.GetD3D11Device();
    ComPtr<ID3D11On12Device> sp11On12 = mgr.GetD3D11On12Device();
    ComPtr<ID3D11DeviceContext> spD3D11Ctx = mgr.GetD3D11Context();

    if (!spQueue || !spD3D11Device || !sp11On12 || !spD3D11Ctx)
    {
        hr = E_FAIL;
    }
    else if (!currSlot.fUsesInternalCopy)
    {
        // =========================================================================
        // ZERO-COPY FLIP-CHAIN PATH (FlipChainZeroCopy, 1x, premultiplied/ignore)
        // Strict GPU queue ordering:
        //   1. Release prior active slot + Flush D3D11On12 reads (back to COMMON)
        //   2. Signal ReleaseFence(releaseFenceValue) so producer may reuse prior slot
        //   3. Wait(ProducerFence, producerFenceValue) BEFORE upcoming frame reads
        //   4. Acquire new active slot
        // =========================================================================
        if (m_fActiveSlotAcquired)
        {
            auto prevIt = m_slots.find(m_activeSlotId);
            if (prevIt != m_slots.end() && prevIt->second.spWrappedTex)
            {
                ID3D11Resource *pPrevRes = prevIt->second.spWrappedTex.Get();
                sp11On12->ReleaseWrappedResources(&pPrevRes, 1);
                spD3D11Ctx->Flush();
            }
            m_fActiveSlotAcquired = false;
        }

        if (releaseFenceValue > 0)
        {
            SignalReleaseFenceLocked(spQueue.Get(), releaseFenceValue);
        }

        if (producerFenceValue > 0)
        {
            ComPtr<ID3D12Fence> spWaitFence;
            if (PrepareProducerWait(presentSequence, producerFenceValue, spWaitFence))
            {
                hr = spQueue->Wait(spWaitFence.Get(), producerFenceValue);
            }
        }

        if (SUCCEEDED(hr))
        {
            ID3D11Resource *pCurrRes = currSlot.spWrappedTex.Get();
            sp11On12->AcquireWrappedResources(&pCurrRes, 1);

            m_fHasActiveSlot = true;
            m_activeSlotId = slotId;
            m_fActiveSlotAcquired = true;
            m_fActiveUsesInternalFront = false;
            m_activeDesc = currSlot.desc;
        }
    }
    else
    {
        // =========================================================================
        // COPY / MSAA RESOLVE / STRAIGHT-ALPHA PATH
        //   1. If a previous zero-copy slot was held acquired, release it first.
        //   2. Wait(ProducerFence, producerFenceValue) on WPF's D3D12 queue.
        //   3. Acquire currSlot -> ResolveSubresource / CopySubresourceRegion /
        //      CopyResource / Premultiply into m_spInternalFrontTex -> Release + Flush.
        //   4. Signal ReleaseFence(releaseFenceValue) immediately so producer can
        //      reuse currSlot as soon as the copy completes on the GPU.
        // =========================================================================
        if (m_fActiveSlotAcquired)
        {
            auto prevIt = m_slots.find(m_activeSlotId);
            if (prevIt != m_slots.end() && prevIt->second.spWrappedTex)
            {
                ID3D11Resource *pPrevRes = prevIt->second.spWrappedTex.Get();
                sp11On12->ReleaseWrappedResources(&pPrevRes, 1);
                spD3D11Ctx->Flush();
            }
            m_fActiveSlotAcquired = false;
        }

        hr = EnsureInternalFrontTextureLocked(currSlot.desc, spD3D11Device.Get());
        if (SUCCEEDED(hr) && producerFenceValue > 0)
        {
            ComPtr<ID3D12Fence> spWaitFence;
            if (PrepareProducerWait(presentSequence, producerFenceValue, spWaitFence))
            {
                hr = spQueue->Wait(spWaitFence.Get(), producerFenceValue);
            }
        }

        if (SUCCEEDED(hr))
        {
            ID3D11Resource *pCurrRes = currSlot.spWrappedTex.Get();
            sp11On12->AcquireWrappedResources(&pCurrRes, 1);

            if (currSlot.desc.SampleCount > 1)
            {
                if (currSlot.desc.AlphaMode == static_cast<UINT32>(AlphaMode::Straight))
                {
                    // Resolve MSAA into a temporary 1x SRV texture, then premultiply via D2D into m_spInternalFrontTex
                    D3D11_TEXTURE2D_DESC tmpDesc = {};
                    tmpDesc.Width = currSlot.desc.Width;
                    tmpDesc.Height = currSlot.desc.Height;
                    tmpDesc.MipLevels = 1;
                    tmpDesc.ArraySize = 1;
                    tmpDesc.Format = static_cast<DXGI_FORMAT>(currSlot.desc.DxgiFormat);
                    tmpDesc.SampleDesc.Count = 1;
                    tmpDesc.Usage = D3D11_USAGE_DEFAULT;
                    tmpDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE;

                    ComPtr<ID3D11Texture2D> spResolvedTex;
                    ComPtr<ID2D1DeviceContext> spD2DCtx;
                    ULONG gen = 0;
                    if (SUCCEEDED(spD3D11Device->CreateTexture2D(&tmpDesc, nullptr, &spResolvedTex)) &&
                        SUCCEEDED(mgr.AcquireD2DDeviceContext(spD2DCtx, gen)) && spD2DCtx)
                    {
                        spD3D11Ctx->ResolveSubresource(
                            spResolvedTex.Get(),
                            0,
                            currSlot.spWrappedTex.Get(),
                            0,
                            static_cast<DXGI_FORMAT>(currSlot.desc.DxgiFormat));

                        ComPtr<IDXGISurface> spSrcSurf;
                        ComPtr<IDXGISurface> spDstSurf;
                        ComPtr<ID2D1Bitmap1> spSrcBmp;
                        ComPtr<ID2D1Bitmap1> spDstBmp;
                        ComPtr<ID2D1Effect> spPremul;

                        // Direct2D's CreateBitmapFromDxgiSurface only accepts PREMULTIPLIED or IGNORE;
                        // wrap the raw straight-alpha surface as PREMULTIPLIED and run CLSID_D2D1Premultiply
                        // to compute (R*A, G*A, B*A, A) once on the GPU.
                        D2D1_BITMAP_PROPERTIES1 srcProps = D2D1::BitmapProperties1(
                            D2D1_BITMAP_OPTIONS_NONE,
                            D2D1::PixelFormat(static_cast<DXGI_FORMAT>(currSlot.desc.DxgiFormat), D2D1_ALPHA_MODE_PREMULTIPLIED),
                            static_cast<FLOAT>(m_dpiX),
                            static_cast<FLOAT>(m_dpiY));

                        D2D1_BITMAP_PROPERTIES1 dstProps = D2D1::BitmapProperties1(
                            D2D1_BITMAP_OPTIONS_TARGET,
                            D2D1::PixelFormat(ResolveInternalFormat(currSlot.desc.DxgiFormat), D2D1_ALPHA_MODE_PREMULTIPLIED),
                            static_cast<FLOAT>(m_dpiX),
                            static_cast<FLOAT>(m_dpiY));

                        if (SUCCEEDED(spResolvedTex.As(&spSrcSurf)) &&
                            SUCCEEDED(m_spInternalFrontTex.As(&spDstSurf)) &&
                            SUCCEEDED(spD2DCtx->CreateBitmapFromDxgiSurface(spSrcSurf.Get(), &srcProps, &spSrcBmp)) &&
                            SUCCEEDED(spD2DCtx->CreateBitmapFromDxgiSurface(spDstSurf.Get(), &dstProps, &spDstBmp)) &&
                            SUCCEEDED(spD2DCtx->CreateEffect(CLSID_D2D1Premultiply, &spPremul)))
                        {
                            spPremul->SetInput(0, spSrcBmp.Get());
                            spD2DCtx->SetTarget(spDstBmp.Get());
                            spD2DCtx->SetTransform(D2D1::Matrix3x2F::Identity());
                            spD2DCtx->SetUnitMode(D2D1_UNIT_MODE_PIXELS);
                            spD2DCtx->BeginDraw();
                            spD2DCtx->Clear(D2D1::ColorF(0, 0, 0, 0));
                            spD2DCtx->DrawImage(
                                spPremul.Get(),
                                nullptr,
                                nullptr,
                                D2D1_INTERPOLATION_MODE_NEAREST_NEIGHBOR,
                                D2D1_COMPOSITE_MODE_SOURCE_COPY);
                            spD2DCtx->EndDraw();
                            spD2DCtx->SetUnitMode(D2D1_UNIT_MODE_DIPS);
                            spD2DCtx->SetTarget(nullptr);
                        }
                        else
                        {
                            spD3D11Ctx->CopyResource(m_spInternalFrontTex.Get(), spResolvedTex.Get());
                        }

                        mgr.ReleaseD2DDeviceContext(gen, std::move(spD2DCtx));
                    }
                    else
                    {
                        spD3D11Ctx->ResolveSubresource(
                            m_spInternalFrontTex.Get(),
                            0,
                            currSlot.spWrappedTex.Get(),
                            0,
                            static_cast<DXGI_FORMAT>(currSlot.desc.DxgiFormat));
                    }
                }
                else
                {
                    // GPU MSAA resolve directly into 1x internal front buffer
                    spD3D11Ctx->ResolveSubresource(
                        m_spInternalFrontTex.Get(),
                        0,
                        currSlot.spWrappedTex.Get(),
                        0,
                        static_cast<DXGI_FORMAT>(currSlot.desc.DxgiFormat));
                }
            }
            else if (currSlot.desc.AlphaMode == static_cast<UINT32>(AlphaMode::Straight))
            {
                // GPU premultiply via CLSID_D2D1Premultiply into internal front buffer
                ComPtr<ID2D1DeviceContext> spD2DCtx;
                ULONG gen = 0;
                if (SUCCEEDED(mgr.AcquireD2DDeviceContext(spD2DCtx, gen)) && spD2DCtx)
                {
                    ComPtr<IDXGISurface> spSrcSurf;
                    ComPtr<IDXGISurface> spDstSurf;
                    ComPtr<ID2D1Bitmap1> spSrcBmp;
                    ComPtr<ID2D1Bitmap1> spDstBmp;
                    ComPtr<ID2D1Effect> spPremul;

                    D2D1_BITMAP_PROPERTIES1 srcProps = D2D1::BitmapProperties1(
                        D2D1_BITMAP_OPTIONS_NONE,
                        D2D1::PixelFormat(static_cast<DXGI_FORMAT>(currSlot.desc.DxgiFormat), D2D1_ALPHA_MODE_PREMULTIPLIED),
                        static_cast<FLOAT>(m_dpiX),
                        static_cast<FLOAT>(m_dpiY));

                    D2D1_BITMAP_PROPERTIES1 dstProps = D2D1::BitmapProperties1(
                        D2D1_BITMAP_OPTIONS_TARGET,
                        D2D1::PixelFormat(ResolveInternalFormat(currSlot.desc.DxgiFormat), D2D1_ALPHA_MODE_PREMULTIPLIED),
                        static_cast<FLOAT>(m_dpiX),
                        static_cast<FLOAT>(m_dpiY));

                    if (SUCCEEDED(currSlot.spWrappedTex.As(&spSrcSurf)) &&
                        SUCCEEDED(m_spInternalFrontTex.As(&spDstSurf)) &&
                        SUCCEEDED(spD2DCtx->CreateBitmapFromDxgiSurface(spSrcSurf.Get(), &srcProps, &spSrcBmp)) &&
                        SUCCEEDED(spD2DCtx->CreateBitmapFromDxgiSurface(spDstSurf.Get(), &dstProps, &spDstBmp)) &&
                        SUCCEEDED(spD2DCtx->CreateEffect(CLSID_D2D1Premultiply, &spPremul)))
                    {
                        spPremul->SetInput(0, spSrcBmp.Get());
                        spD2DCtx->SetTarget(spDstBmp.Get());
                        spD2DCtx->SetTransform(D2D1::Matrix3x2F::Identity());
                        spD2DCtx->SetUnitMode(D2D1_UNIT_MODE_PIXELS);
                        spD2DCtx->BeginDraw();

                        if (pDirtyRects && dirtyRectCount > 0)
                        {
                            for (UINT32 i = 0; i < dirtyRectCount; ++i)
                            {
                                const MilRectL &rc = pDirtyRects[i];
                                if (rc.right > rc.left && rc.bottom > rc.top)
                                {
                                    D2D1_RECT_F clipRc = D2D1::RectF(
                                        static_cast<FLOAT>(std::max<LONG>(0, rc.left)),
                                        static_cast<FLOAT>(std::max<LONG>(0, rc.top)),
                                        static_cast<FLOAT>(std::min<UINT>(currSlot.desc.Width, static_cast<UINT>(rc.right))),
                                        static_cast<FLOAT>(std::min<UINT>(currSlot.desc.Height, static_cast<UINT>(rc.bottom))));
                                    if (clipRc.right > clipRc.left && clipRc.bottom > clipRc.top)
                                    {
                                        D2D1_POINT_2F dstPt = D2D1::Point2F(clipRc.left, clipRc.top);
                                        spD2DCtx->PushAxisAlignedClip(clipRc, D2D1_ANTIALIAS_MODE_ALIASED);
                                        spD2DCtx->DrawImage(
                                            spPremul.Get(),
                                            &dstPt,
                                            &clipRc,
                                            D2D1_INTERPOLATION_MODE_NEAREST_NEIGHBOR,
                                            D2D1_COMPOSITE_MODE_SOURCE_COPY);
                                        spD2DCtx->PopAxisAlignedClip();
                                    }
                                }
                            }
                        }
                        else
                        {
                            spD2DCtx->Clear(D2D1::ColorF(0, 0, 0, 0));
                            spD2DCtx->DrawImage(
                                spPremul.Get(),
                                nullptr,
                                nullptr,
                                D2D1_INTERPOLATION_MODE_NEAREST_NEIGHBOR,
                                D2D1_COMPOSITE_MODE_SOURCE_COPY);
                        }

                        spD2DCtx->EndDraw();
                        spD2DCtx->SetUnitMode(D2D1_UNIT_MODE_DIPS);
                        spD2DCtx->SetTarget(nullptr);
                    }
                    else
                    {
                        spD3D11Ctx->CopyResource(m_spInternalFrontTex.Get(), currSlot.spWrappedTex.Get());
                    }

                    mgr.ReleaseD2DDeviceContext(gen, std::move(spD2DCtx));
                }
                else
                {
                    spD3D11Ctx->CopyResource(m_spInternalFrontTex.Get(), currSlot.spWrappedTex.Get());
                }
            }
            else if (pDirtyRects && dirtyRectCount > 0)
            {
                for (UINT32 i = 0; i < dirtyRectCount; ++i)
                {
                    const MilRectL &rc = pDirtyRects[i];
                    if (rc.right > rc.left && rc.bottom > rc.top)
                    {
                        UINT left = static_cast<UINT>(std::max<LONG>(0, rc.left));
                        UINT top = static_cast<UINT>(std::max<LONG>(0, rc.top));
                        UINT right = std::min<UINT>(currSlot.desc.Width, static_cast<UINT>(rc.right));
                        UINT bottom = std::min<UINT>(currSlot.desc.Height, static_cast<UINT>(rc.bottom));
                        if (right > left && bottom > top)
                        {
                            D3D11_BOX box = { left, top, 0, right, bottom, 1 };
                            spD3D11Ctx->CopySubresourceRegion(
                                m_spInternalFrontTex.Get(),
                                0,
                                left,
                                top,
                                0,
                                currSlot.spWrappedTex.Get(),
                                0,
                                &box);
                        }
                    }
                }
            }
            else
            {
                spD3D11Ctx->CopyResource(m_spInternalFrontTex.Get(), currSlot.spWrappedTex.Get());
            }

            sp11On12->ReleaseWrappedResources(&pCurrRes, 1);
            spD3D11Ctx->Flush();

            m_fHasActiveSlot = true;
            m_activeSlotId = slotId;
            m_fActiveSlotAcquired = false;
            m_fActiveUsesInternalFront = true;
            m_activeDesc = currSlot.desc;
        }

        if (releaseFenceValue > 0)
        {
            SignalReleaseFenceLocked(spQueue.Get(), releaseFenceValue);
        }
    }

    LeaveCriticalSection(&mgr.GetDeviceLock());

    bool activeShapeChanged = false;
    if (SUCCEEDED(hr))
    {
        if (presentSequence > m_uLastProcessedPresentSeq)
        {
            m_uLastProcessedPresentSeq = presentSequence;
        }

        {
            std::vector<ComPtr<ID3D12Fence>> expiredFences;
            AcquireSRWLockExclusive(&m_hatchLock);
            ReapRetiredProducerFencesHatchLocked(m_uLastProcessedPresentSeq, expiredFences);
            ReleaseSRWLockExclusive(&m_hatchLock);
        }

        activeShapeChanged = prevHasActive &&
            (prevDesc.Width != m_activeDesc.Width ||
             prevDesc.Height != m_activeDesc.Height ||
             prevDesc.AlphaMode != m_activeDesc.AlphaMode);

        m_fCpuShadowDirty = true;

        // Bump CBaseWGXBitmap uniqueness token for any caches tracking IMILResourceCache
        UpdateUniqueCount();
    }

    ReapRetiredSlotsLocked();

    LeaveCriticalSection(&m_cs);

    if (activeShapeChanged)
    {
        // Drop cached D3D9/HW realizations before m_pCpuShadow reallocates for the new size/format.
        ReleaseResources();
    }

    return hr;
}

HRESULT CD3D12SharedSurfaceSet::ProcessUnregister(
    UINT32 slotId,
    UINT64 releaseFenceValue)
{
    EnterCriticalSection(&m_cs);

    if (m_fDetached)
    {
        LeaveCriticalSection(&m_cs);
        return S_OK;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    auto it = m_slots.find(slotId);
    if (it != m_slots.end())
    {
        bool wasActive = (m_fHasActiveSlot && m_activeSlotId == slotId);

        if (mgr.IsInitialized())
        {
            EnterCriticalSection(&mgr.GetDeviceLock());

            ComPtr<ID3D11On12Device> sp11On12 = mgr.GetD3D11On12Device();
            ComPtr<ID3D11DeviceContext> spD3D11Ctx = mgr.GetD3D11Context();
            ComPtr<ID3D12CommandQueue> spQueue = mgr.GetCommandQueue();

            if (wasActive && m_fActiveSlotAcquired && sp11On12 && spD3D11Ctx && it->second.spWrappedTex)
            {
                ID3D11Resource *pRes = it->second.spWrappedTex.Get();
                sp11On12->ReleaseWrappedResources(&pRes, 1);
                spD3D11Ctx->Flush();
                m_fActiveSlotAcquired = false;
            }

            if (releaseFenceValue > 0 && spQueue)
            {
                SignalReleaseFenceLocked(spQueue.Get(), releaseFenceValue);
            }

            LeaveCriticalSection(&mgr.GetDeviceLock());
        }

        if (wasActive)
        {
            m_fHasActiveSlot = false;
            m_activeSlotId = 0;
            m_fActiveSlotAcquired = false;
            m_fActiveUsesInternalFront = false;
            m_fCpuShadowDirty = true;
            UpdateUniqueCount();
        }

        // Defer destruction of wrapped/D3D12 objects until GPU completes the release fence.
        UINT64 retireVal = std::max(releaseFenceValue, m_uLastSignaledReleaseFence);
        RetiredSlot removed;
        removed.retireFenceValue = retireVal;
        removed.spD3D12Resource = std::move(it->second.spD3D12Resource);
        removed.spWrappedTex = std::move(it->second.spWrappedTex);
        removed.spD2DBitmap = std::move(it->second.spD2DBitmap);
        m_slots.erase(it);

        bool releaseInternalBuffers = m_slots.empty() &&
            (m_spInternalFrontD2DBitmap || m_spInternalFrontTex || m_spStagingTex);

        if (AreHatchesOpen() || (m_spReleaseFence && m_spReleaseFence->GetCompletedValue() < retireVal))
        {
            m_retiredSlots.push_back(std::move(removed));
            if (releaseInternalBuffers)
            {
                if (m_spInternalFrontD2DBitmap || m_spInternalFrontTex)
                {
                    RetiredSlot internalFront;
                    internalFront.retireFenceValue = retireVal;
                    internalFront.spD2DBitmap = std::move(m_spInternalFrontD2DBitmap);
                    internalFront.spWrappedTex = std::move(m_spInternalFrontTex);
                    m_retiredSlots.push_back(std::move(internalFront));
                    m_internalFrontDesc = {};
                }
                if (m_spStagingTex)
                {
                    RetiredSlot staging;
                    staging.retireFenceValue = retireVal;
                    staging.spWrappedTex = std::move(m_spStagingTex);
                    m_retiredSlots.push_back(std::move(staging));
                    m_stagingWidth = 0;
                    m_stagingHeight = 0;
                    m_stagingFormat = DXGI_FORMAT_UNKNOWN;
                }
            }
        }
        else if (mgr.IsInitialized() && m_ulDeviceGeneration == mgr.GetDisplayUniqueness())
        {
            EnterCriticalSection(&mgr.GetDeviceLock());
            ComPtr<ID3D11DeviceContext> spD3D11Ctx = mgr.GetD3D11Context();
            removed.spD2DBitmap.Reset();
            removed.spWrappedTex.Reset();
            removed.spD3D12Resource.Reset();
            if (releaseInternalBuffers)
            {
                m_spInternalFrontD2DBitmap.Reset();
                m_spInternalFrontTex.Reset();
                m_spStagingTex.Reset();
                m_internalFrontDesc = {};
                m_stagingWidth = 0;
                m_stagingHeight = 0;
                m_stagingFormat = DXGI_FORMAT_UNKNOWN;
            }
            FlushD3D11DeferredDestruction(spD3D11Ctx.Get());
            LeaveCriticalSection(&mgr.GetDeviceLock());
        }
    }
    else if (releaseFenceValue > 0 && mgr.IsInitialized())
    {
        EnterCriticalSection(&mgr.GetDeviceLock());
        ComPtr<ID3D12CommandQueue> spQueue = mgr.GetCommandQueue();
        SignalReleaseFenceLocked(spQueue.Get(), releaseFenceValue);
        LeaveCriticalSection(&mgr.GetDeviceLock());
    }

    ReapRetiredSlotsLocked();

    LeaveCriticalSection(&m_cs);
    return S_OK;
}

bool CD3D12SharedSurfaceSet::HasContent() const
{
    EnterCriticalSection(&m_cs);
    bool has = (!m_fDetached && m_fHasActiveSlot && m_activeDesc.Width > 0 && m_activeDesc.Height > 0);
    LeaveCriticalSection(&m_cs);
    return has;
}

STDMETHODIMP CD3D12SharedSurfaceSet::GetD2DBitmapForContext(
    ID2D1DeviceContext *pContext,
    ID2D1Bitmap1 **ppBitmap)
{
    if (!pContext || !ppBitmap)
    {
        return E_INVALIDARG;
    }
    *ppBitmap = nullptr;

    EnterCriticalSection(&m_cs);

    if (m_fDetached || !m_fHasActiveSlot)
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    if (!mgr.IsInitialized() || m_ulDeviceGeneration != mgr.GetDisplayUniqueness())
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    if (m_fActiveUsesInternalFront)
    {
        if (!m_spInternalFrontTex)
        {
            LeaveCriticalSection(&m_cs);
            return E_FAIL;
        }

        if (!m_spInternalFrontD2DBitmap)
        {
            ComPtr<IDXGISurface> spDxgiSurface;
            HRESULT hr = m_spInternalFrontTex.As(&spDxgiSurface);
            if (FAILED(hr))
            {
                LeaveCriticalSection(&m_cs);
                return hr;
            }

            D2D1_ALPHA_MODE d2dAlpha = (m_activeDesc.AlphaMode == static_cast<UINT32>(AlphaMode::Ignore))
                ? D2D1_ALPHA_MODE_IGNORE
                : D2D1_ALPHA_MODE_PREMULTIPLIED;

            D2D1_BITMAP_PROPERTIES1 props = D2D1::BitmapProperties1(
                D2D1_BITMAP_OPTIONS_NONE,
                D2D1::PixelFormat(ResolveInternalFormat(m_activeDesc.DxgiFormat), d2dAlpha),
                static_cast<FLOAT>(m_dpiX),
                static_cast<FLOAT>(m_dpiY));

            hr = pContext->CreateBitmapFromDxgiSurface(
                spDxgiSurface.Get(),
                &props,
                &m_spInternalFrontD2DBitmap);
            if (FAILED(hr))
            {
                LeaveCriticalSection(&m_cs);
                return hr;
            }
        }

        *ppBitmap = m_spInternalFrontD2DBitmap.Get();
        (*ppBitmap)->AddRef();
        LeaveCriticalSection(&m_cs);
        return S_OK;
    }

    auto it = m_slots.find(m_activeSlotId);
    if (it == m_slots.end() || !it->second.spWrappedTex)
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    SurfaceSlot &slot = it->second;
    if (!slot.spD2DBitmap)
    {
        ComPtr<IDXGISurface> spDxgiSurface;
        HRESULT hr = slot.spWrappedTex.As(&spDxgiSurface);
        if (FAILED(hr))
        {
            LeaveCriticalSection(&m_cs);
            return hr;
        }

        D2D1_BITMAP_PROPERTIES1 props = D2D1::BitmapProperties1(
            D2D1_BITMAP_OPTIONS_NONE,
            D2D1::PixelFormat(static_cast<DXGI_FORMAT>(slot.desc.DxgiFormat), ToD2DAlphaMode(slot.desc.AlphaMode)),
            static_cast<FLOAT>(m_dpiX),
            static_cast<FLOAT>(m_dpiY));

        hr = pContext->CreateBitmapFromDxgiSurface(
            spDxgiSurface.Get(),
            &props,
            &slot.spD2DBitmap);
        if (FAILED(hr))
        {
            LeaveCriticalSection(&m_cs);
            return hr;
        }
    }

    *ppBitmap = slot.spD2DBitmap.Get();
    (*ppBitmap)->AddRef();
    LeaveCriticalSection(&m_cs);
    return S_OK;
}

STDMETHODIMP CD3D12SharedSurfaceSet::GetD3D11Texture(ID3D11Texture2D **ppTexture)
{
    if (!ppTexture)
    {
        return E_INVALIDARG;
    }
    *ppTexture = nullptr;

    EnterCriticalSection(&m_cs);

    if (m_fDetached || !m_fHasActiveSlot)
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    if (m_fActiveUsesInternalFront)
    {
        if (!m_spInternalFrontTex)
        {
            LeaveCriticalSection(&m_cs);
            return E_FAIL;
        }
        *ppTexture = m_spInternalFrontTex.Get();
        (*ppTexture)->AddRef();
        LeaveCriticalSection(&m_cs);
        return S_OK;
    }

    auto it = m_slots.find(m_activeSlotId);
    if (it == m_slots.end() || !it->second.spWrappedTex)
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    *ppTexture = it->second.spWrappedTex.Get();
    (*ppTexture)->AddRef();
    LeaveCriticalSection(&m_cs);
    return S_OK;
}

STDMETHODIMP CD3D12SharedSurfaceSet::FlushSourceRenderTarget()
{
    return S_OK;
}

STDMETHODIMP CD3D12SharedSurfaceSet::GetD2DImageForContext(
    ID2D1DeviceContext *pContext,
    ID2D1Image **ppImage,
    bool *pfIsCommandList)
{
    if (!ppImage)
    {
        return E_INVALIDARG;
    }
    *ppImage = nullptr;
    if (pfIsCommandList)
    {
        *pfIsCommandList = false;
    }
    ComPtr<ID2D1Bitmap1> spBmp;
    HRESULT hr = GetD2DBitmapForContext(pContext, &spBmp);
    if (SUCCEEDED(hr) && spBmp)
    {
        *ppImage = spBmp.Detach();
    }
    return hr;
}

HRESULT CD3D12SharedSurfaceSet::CopyActiveTextureToSystemBitmapLocked(CSystemMemoryBitmap **ppInOutBitmap)
{
    if (!ppInOutBitmap)
    {
        return E_INVALIDARG;
    }

    if (m_fDetached || !m_fHasActiveSlot || m_activeDesc.Width == 0 || m_activeDesc.Height == 0)
    {
        return E_FAIL;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    if (!mgr.IsInitialized() || m_ulDeviceGeneration != mgr.GetDisplayUniqueness())
    {
        return E_FAIL;
    }

    ComPtr<ID3D11Texture2D> spSrcTex;
    if (m_fActiveUsesInternalFront)
    {
        spSrcTex = m_spInternalFrontTex;
    }
    else
    {
        auto it = m_slots.find(m_activeSlotId);
        if (it != m_slots.end())
        {
            spSrcTex = it->second.spWrappedTex;
        }
    }

    if (!spSrcTex)
    {
        return E_FAIL;
    }

    D3D11_TEXTURE2D_DESC srcDesc = {};
    spSrcTex->GetDesc(&srcDesc);

    HRESULT hr = S_OK;
    CSystemMemoryBitmap *pBitmap = nullptr;
    IWGXBitmapLock *pLock = nullptr;

    MilPixelFormat::Enum outFmt = (m_activeDesc.AlphaMode == static_cast<UINT32>(AlphaMode::Ignore))
        ? MilPixelFormat::BGR32bpp
        : MilPixelFormat::PBGRA32bpp;

    // Reuse an existing shadow bitmap in place when size and pixel format match so that
    // callers like D3D9 CHwBitmapColorSource (which pin the system-memory pointer across
    // frame updates) observe a stable backing buffer address without per-frame allocations.
    bool reusingExisting = false;
    if (*ppInOutBitmap != nullptr)
    {
        UINT existingW = 0;
        UINT existingH = 0;
        MilPixelFormat::Enum existingFmt = MilPixelFormat::Undefined;
        if (SUCCEEDED((*ppInOutBitmap)->GetSize(&existingW, &existingH)) &&
            SUCCEEDED((*ppInOutBitmap)->GetPixelFormat(&existingFmt)) &&
            existingW == srcDesc.Width &&
            existingH == srcDesc.Height &&
            existingFmt == outFmt)
        {
            pBitmap = *ppInOutBitmap;
            reusingExisting = true;
        }
    }

    if (!reusingExisting)
    {
        hr = CSystemMemoryBitmap::Create(
            srcDesc.Width,
            srcDesc.Height,
            outFmt,
            FALSE,
            FALSE,
            &pBitmap);
        if (FAILED(hr))
        {
            return hr;
        }
    }

    EnterCriticalSection(&mgr.GetDeviceLock());

    ComPtr<ID3D11Device> spD3D11Device = mgr.GetD3D11Device();
    ComPtr<ID3D11DeviceContext> spD3D11Ctx = mgr.GetD3D11Context();

    if (!spD3D11Device || !spD3D11Ctx)
    {
        hr = E_FAIL;
    }
    else
    {
        if (!m_spStagingTex ||
            m_stagingWidth != srcDesc.Width ||
            m_stagingHeight != srcDesc.Height ||
            m_stagingFormat != srcDesc.Format)
        {
            m_spStagingTex.Reset();
            D3D11_TEXTURE2D_DESC stDesc = {};
            stDesc.Width = srcDesc.Width;
            stDesc.Height = srcDesc.Height;
            stDesc.MipLevels = 1;
            stDesc.ArraySize = 1;
            stDesc.Format = srcDesc.Format;
            stDesc.SampleDesc.Count = 1;
            stDesc.Usage = D3D11_USAGE_STAGING;
            stDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;

            hr = spD3D11Device->CreateTexture2D(&stDesc, nullptr, &m_spStagingTex);
            if (SUCCEEDED(hr))
            {
                m_stagingWidth = srcDesc.Width;
                m_stagingHeight = srcDesc.Height;
                m_stagingFormat = srcDesc.Format;
            }
        }

        if (SUCCEEDED(hr))
        {
            spD3D11Ctx->CopyResource(m_spStagingTex.Get(), spSrcTex.Get());

            // Drain GPU work with bounded stall recovery before Map(D3D11_MAP_READ) so
            // readback cannot hang indefinitely behind an unsignaled producer fence.
            hr = mgr.FlushAndWaitForGpu();
        }

        if (SUCCEEDED(hr))
        {
            D3D11_MAPPED_SUBRESOURCE mapped = {};
            hr = spD3D11Ctx->Map(m_spStagingTex.Get(), 0, D3D11_MAP_READ, 0, &mapped);
            if (SUCCEEDED(hr))
            {
                hr = pBitmap->Lock(nullptr, MilBitmapLock::Write, &pLock);
                if (SUCCEEDED(hr))
                {
                    UINT dstStride = 0;
                    UINT dstSize = 0;
                    BYTE *pDst = nullptr;
                    pLock->GetStride(&dstStride);
                    pLock->GetDataPointer(&dstSize, &pDst);

                    const bool forceOpaque = (m_activeDesc.AlphaMode == static_cast<UINT32>(AlphaMode::Ignore));

                    for (UINT y = 0; y < srcDesc.Height; ++y)
                    {
                        const BYTE *pSrcRow = static_cast<const BYTE *>(mapped.pData) + static_cast<size_t>(y) * mapped.RowPitch;
                        BYTE *pDstRow = pDst + static_cast<size_t>(y) * dstStride;

                        if (srcDesc.Format == DXGI_FORMAT_B8G8R8A8_UNORM ||
                            srcDesc.Format == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB)
                        {
                            std::memcpy(pDstRow, pSrcRow, static_cast<size_t>(srcDesc.Width) * 4);
                            if (forceOpaque)
                            {
                                for (UINT x = 0; x < srcDesc.Width; ++x)
                                {
                                    pDstRow[x * 4 + 3] = 255;
                                }
                            }
                        }
                        else if (srcDesc.Format == DXGI_FORMAT_R8G8B8A8_UNORM)
                        {
                            for (UINT x = 0; x < srcDesc.Width; ++x)
                            {
                                pDstRow[x * 4 + 0] = pSrcRow[x * 4 + 2];
                                pDstRow[x * 4 + 1] = pSrcRow[x * 4 + 1];
                                pDstRow[x * 4 + 2] = pSrcRow[x * 4 + 0];
                                pDstRow[x * 4 + 3] = forceOpaque ? 255 : pSrcRow[x * 4 + 3];
                            }
                        }
                        else if (srcDesc.Format == DXGI_FORMAT_R10G10B10A2_UNORM)
                        {
                            const UINT32 *pSrc32 = reinterpret_cast<const UINT32 *>(pSrcRow);
                            for (UINT x = 0; x < srcDesc.Width; ++x)
                            {
                                UINT32 v = pSrc32[x];
                                UINT32 r = ((v & 0x3FFu) * 255u + 511u) / 1023u;
                                UINT32 g = (((v >> 10) & 0x3FFu) * 255u + 511u) / 1023u;
                                UINT32 b = (((v >> 20) & 0x3FFu) * 255u + 511u) / 1023u;
                                UINT32 a = forceOpaque ? 255u : (((v >> 30) & 0x3u) * 85u);
                                pDstRow[x * 4 + 0] = static_cast<BYTE>(b);
                                pDstRow[x * 4 + 1] = static_cast<BYTE>(g);
                                pDstRow[x * 4 + 2] = static_cast<BYTE>(r);
                                pDstRow[x * 4 + 3] = static_cast<BYTE>(a);
                            }
                        }
                        else if (srcDesc.Format == DXGI_FORMAT_R16G16B16A16_FLOAT)
                        {
                            const UINT16 *pSrc16 = reinterpret_cast<const UINT16 *>(pSrcRow);
                            for (UINT x = 0; x < srcDesc.Width; ++x)
                            {
                                float r = HalfToFloat(pSrc16[x * 4 + 0]);
                                float g = HalfToFloat(pSrc16[x * 4 + 1]);
                                float b = HalfToFloat(pSrc16[x * 4 + 2]);
                                float a = forceOpaque ? 1.0f : HalfToFloat(pSrc16[x * 4 + 3]);
                                pDstRow[x * 4 + 0] = FloatToByteClamped(b);
                                pDstRow[x * 4 + 1] = FloatToByteClamped(g);
                                pDstRow[x * 4 + 2] = FloatToByteClamped(r);
                                pDstRow[x * 4 + 3] = FloatToByteClamped(a);
                            }
                        }
                    }

                    ReleaseInterface(pLock);
                }

                spD3D11Ctx->Unmap(m_spStagingTex.Get(), 0);
            }
        }
    }

    LeaveCriticalSection(&mgr.GetDeviceLock());

    if (SUCCEEDED(hr))
    {
        pBitmap->SetResolution(m_dpiX, m_dpiY);
        if (!reusingExisting)
        {
            ReleaseInterface(*ppInOutBitmap);
            *ppInOutBitmap = pBitmap;
        }
    }
    else if (!reusingExisting)
    {
        ReleaseInterface(pBitmap);
    }

    return hr;
}

HRESULT CD3D12SharedSurfaceSet::GetAsSoftwareBitmap(IWICBitmapSource **ppIBitmapSource)
{
    if (!ppIBitmapSource)
    {
        return E_INVALIDARG;
    }
    *ppIBitmapSource = nullptr;

    EnterCriticalSection(&m_cs);

    CSystemMemoryBitmap *pBitmap = nullptr;
    HRESULT hr = CopyActiveTextureToSystemBitmapLocked(&pBitmap);

    LeaveCriticalSection(&m_cs);

    if (SUCCEEDED(hr) && pBitmap)
    {
        hr = WrapInClosestBitmapInterface(pBitmap, ppIBitmapSource);
        ReleaseInterface(pBitmap);
    }

    return hr;
}

STDMETHODIMP CD3D12SharedSurfaceSet::GetSize(
    __out_ecount(1) UINT *puWidth,
    __out_ecount(1) UINT *puHeight)
{
    if (!puWidth || !puHeight)
    {
        return E_INVALIDARG;
    }

    EnterCriticalSection(&m_cs);
    *puWidth = m_fHasActiveSlot ? m_activeDesc.Width : 0;
    *puHeight = m_fHasActiveSlot ? m_activeDesc.Height : 0;
    LeaveCriticalSection(&m_cs);
    return S_OK;
}

STDMETHODIMP CD3D12SharedSurfaceSet::GetPixelFormat(
    __out_ecount(1) MilPixelFormat::Enum *pPixelFormat)
{
    if (!pPixelFormat)
    {
        return E_INVALIDARG;
    }

    EnterCriticalSection(&m_cs);
    *pPixelFormat = (m_fHasActiveSlot && m_activeDesc.AlphaMode == static_cast<UINT32>(AlphaMode::Ignore))
        ? MilPixelFormat::BGR32bpp
        : MilPixelFormat::PBGRA32bpp;
    LeaveCriticalSection(&m_cs);
    return S_OK;
}

STDMETHODIMP CD3D12SharedSurfaceSet::GetResolution(
    __out_ecount(1) double *pDpiX,
    __out_ecount(1) double *pDpiY)
{
    if (!pDpiX || !pDpiY)
    {
        return E_INVALIDARG;
    }

    EnterCriticalSection(&m_cs);
    *pDpiX = m_dpiX;
    *pDpiY = m_dpiY;
    LeaveCriticalSection(&m_cs);
    return S_OK;
}

STDMETHODIMP CD3D12SharedSurfaceSet::CopyPalette(__in_ecount(1) IWICPalette *pIPalette)
{
    UNREFERENCED_PARAMETER(pIPalette);
    return WINCODEC_ERR_PALETTEUNAVAILABLE;
}

STDMETHODIMP CD3D12SharedSurfaceSet::CopyPixels(
    __in_ecount_opt(1) const WICRect *prc,
    __in UINT cbStride,
    __in UINT cbBufferSize,
    __out_ecount(cbBufferSize) BYTE *pvPixels)
{
    EnterCriticalSection(&m_cs);

    HRESULT hr = S_OK;
    if (m_fCpuShadowDirty || !m_pCpuShadow)
    {
        hr = CopyActiveTextureToSystemBitmapLocked(&m_pCpuShadow);
        if (SUCCEEDED(hr))
        {
            m_fCpuShadowDirty = false;
        }
    }

    if (SUCCEEDED(hr) && m_pCpuShadow)
    {
        hr = m_pCpuShadow->CopyPixels(prc, cbStride, cbBufferSize, pvPixels);
    }

    LeaveCriticalSection(&m_cs);
    return hr;
}

STDMETHODIMP CD3D12SharedSurfaceSet::Lock(
    __in_ecount_opt(1) const WICRect *prcLock,
    __in DWORD dwFlags,
    __deref_out_ecount(1) IWGXBitmapLock **ppILock)
{
    EnterCriticalSection(&m_cs);

    HRESULT hr = S_OK;
    if (m_fCpuShadowDirty || !m_pCpuShadow)
    {
        hr = CopyActiveTextureToSystemBitmapLocked(&m_pCpuShadow);
        if (SUCCEEDED(hr))
        {
            m_fCpuShadowDirty = false;
        }
    }

    if (SUCCEEDED(hr) && m_pCpuShadow)
    {
        hr = m_pCpuShadow->Lock(prcLock, dwFlags, ppILock);
    }

    LeaveCriticalSection(&m_cs);
    return hr;
}

STDMETHODIMP CD3D12SharedSurfaceSet::SetPalette(__in_ecount(1) IWICPalette *pIPalette)
{
    UNREFERENCED_PARAMETER(pIPalette);
    return E_NOTIMPL;
}

STDMETHODIMP CD3D12SharedSurfaceSet::SetResolution(__in double dpiX, __in double dpiY)
{
    if (dpiX <= 0.0 || dpiY <= 0.0)
    {
        return E_INVALIDARG;
    }

    EnterCriticalSection(&m_cs);
    m_dpiX = dpiX;
    m_dpiY = dpiY;
    LeaveCriticalSection(&m_cs);
    return S_OK;
}

// =========================================================================
// Internal composition-thread bridges declared in D3D12Backend.h
// =========================================================================

IWGXBitmapSource *GraphicsSurfaceSet_ToBitmapSource(__in_opt CD3D12SharedSurfaceSet *pSurfaceSet)
{
    return static_cast<IWGXBitmapSource *>(pSurfaceSet);
}

void GraphicsSurfaceSet_Release(__in_opt CD3D12SharedSurfaceSet *pSurfaceSet)
{
    if (pSurfaceSet)
    {
        pSurfaceSet->Release();
    }
}

HRESULT GraphicsSurfaceSet_ProcessPresent(
    __in_opt CD3D12SharedSurfaceSet *pSurfaceSet,
    UINT32 slotId,
    UINT32 prevSlotId,
    UINT64 producerFenceValue,
    UINT64 releaseFenceValue,
    UINT64 presentSequence,
    __in_ecount_opt(dirtyRectCount) const MilRectL *pDirtyRects,
    UINT32 dirtyRectCount)
{
    if (!pSurfaceSet)
    {
        return S_OK;
    }

    return pSurfaceSet->ProcessPresent(
        slotId,
        prevSlotId,
        producerFenceValue,
        releaseFenceValue,
        presentSequence,
        pDirtyRects,
        dirtyRectCount);
}

HRESULT GraphicsSurfaceSet_ProcessUnregister(
    __in_opt CD3D12SharedSurfaceSet *pSurfaceSet,
    UINT32 slotId,
    UINT64 releaseFenceValue)
{
    if (!pSurfaceSet)
    {
        return S_OK;
    }

    return pSurfaceSet->ProcessUnregister(
        slotId,
        releaseFenceValue);
}

bool GraphicsSurfaceSet_HasContent(__in_opt CD3D12SharedSurfaceSet *pSurfaceSet)
{
    if (!pSurfaceSet)
    {
        return false;
    }

    return pSurfaceSet->HasContent();
}

// =========================================================================
// Exported C APIs for PresentationCore
// =========================================================================

extern "C"
{
    HRESULT WINAPI GraphicsSurfaceImage_Create(
        double dpiX,
        double dpiY,
        UINT uVersion,
        CD3D12SharedSurfaceSet::PFN_FrontBufferAvailableCallback pfnAvailable,
        CD3D12SharedSurfaceSet::PFN_AdapterChangedCallback pfnAdapterChanged,
        BOOL fEnableSoftwareFallback,
        __deref_out CD3D12SharedSurfaceSet **ppSurfaceSet)
    {
        return CD3D12SharedSurfaceSet::Create(
            dpiX,
            dpiY,
            uVersion,
            pfnAvailable,
            pfnAdapterChanged,
            fEnableSoftwareFallback != FALSE,
            ppSurfaceSet);
    }

    void WINAPI GraphicsSurfaceImage_Detach(__in_opt CD3D12SharedSurfaceSet *pSurfaceSet)
    {
        if (pSurfaceSet)
        {
            pSurfaceSet->Detach();
        }
    }

    void WINAPI GraphicsSurfaceImage_OpenHatches(__in_opt CD3D12SharedSurfaceSet *pSurfaceSet)
    {
        if (pSurfaceSet)
        {
            pSurfaceSet->OpenHatches();
        }
    }

    HRESULT WINAPI GraphicsSurfaceImage_GetAdapterInfo(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        __out INT64 *pAdapterLuid,
        __out BOOL *pfIsSoftwareAdapter,
        __out BOOL *pfIsAvailable)
    {
        if (!pSurfaceSet)
        {
            return E_INVALIDARG;
        }
        return pSurfaceSet->GetAdapterInfo(pAdapterLuid, pfIsSoftwareAdapter, pfIsAvailable);
    }

    HRESULT WINAPI GraphicsSurfaceImage_SetProducerFenceHandle(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        HANDLE hFenceNtHandle,
        UINT64 lastPresentSequenceOnPreviousFence)
    {
        if (!pSurfaceSet)
        {
            return E_INVALIDARG;
        }
        return pSurfaceSet->SetProducerFenceHandle(
            hFenceNtHandle,
            lastPresentSequenceOnPreviousFence);
    }

    HRESULT WINAPI GraphicsSurfaceImage_DuplicateReleaseFenceHandle(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        __out HANDLE *phOutNtHandle)
    {
        if (!pSurfaceSet)
        {
            return E_INVALIDARG;
        }
        return pSurfaceSet->DuplicateReleaseFenceHandle(phOutNtHandle);
    }

    HRESULT WINAPI GraphicsSurfaceImage_RegisterSurfaceHandle(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        UINT32 slotId,
        HANDLE hSurfaceNtHandle,
        __in const CD3D12SharedSurfaceSet::SurfaceDescriptor *pDescriptor)
    {
        if (!pSurfaceSet || !pDescriptor)
        {
            return E_INVALIDARG;
        }
        return pSurfaceSet->RegisterSurfaceHandle(slotId, hSurfaceNtHandle, *pDescriptor);
    }

    HRESULT WINAPI GraphicsSurfaceImage_RegisterDirect3D12Resource(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        UINT32 slotId,
        __in IUnknown *pD3D12Resource,
        __in const CD3D12SharedSurfaceSet::SurfaceDescriptor *pDescriptor)
    {
        if (!pSurfaceSet || !pDescriptor)
        {
            return E_INVALIDARG;
        }
        return pSurfaceSet->RegisterDirect3D12Resource(slotId, pD3D12Resource, *pDescriptor);
    }

    HRESULT WINAPI GraphicsSurfaceImage_UnregisterSurfaceDirect(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        UINT32 slotId,
        UINT64 releaseFenceValue)
    {
        if (!pSurfaceSet)
        {
            return E_INVALIDARG;
        }
        return pSurfaceSet->ProcessUnregister(slotId, releaseFenceValue);
    }

    HRESULT WINAPI GraphicsSurfaceImage_PresentImmediate(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        UINT32 slotId,
        UINT32 prevSlotId,
        UINT64 producerFenceValue,
        UINT64 releaseFenceValue,
        UINT64 presentSequence,
        __in_ecount_opt(dirtyRectCount) const MilRectL *pDirtyRects,
        UINT32 dirtyRectCount)
    {
        if (!pSurfaceSet)
        {
            return E_INVALIDARG;
        }
        return pSurfaceSet->ProcessPresent(
            slotId,
            prevSlotId,
            producerFenceValue,
            releaseFenceValue,
            presentSequence,
            pDirtyRects,
            dirtyRectCount);
    }

    UINT64 WINAPI GraphicsSurfaceImage_GetCompletedReleaseFenceValue(
        __in_opt CD3D12SharedSurfaceSet *pSurfaceSet)
    {
        return pSurfaceSet ? pSurfaceSet->GetCompletedReleaseFenceValue() : 0;
    }

    HRESULT WINAPI GraphicsSurfaceImage_GetAsSoftwareBitmap(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        __deref_out IWICBitmapSource **ppIBitmapSource)
    {
        if (!pSurfaceSet)
        {
            return E_INVALIDARG;
        }
        return pSurfaceSet->GetAsSoftwareBitmap(ppIBitmapSource);
    }

    HRESULT WINAPI GraphicsSurfaceImage_GetNativeDevice(
        __in_opt CD3D12SharedSurfaceSet *pSurfaceSet,
        __deref_out ID3D12Device **ppDevice)
    {
        if (!ppDevice)
        {
            return E_INVALIDARG;
        }
        *ppDevice = nullptr;
        if (pSurfaceSet)
        {
            return pSurfaceSet->GetNativeDevice(ppDevice);
        }

        CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
        HRESULT hr = mgr.EnsureInitialized(GetEffectiveD3D12Backend());
        if (FAILED(hr))
        {
            return hr;
        }

        ComPtr<ID3D12Device> spDev = mgr.GetD3D12Device();
        if (!spDev)
        {
            return E_FAIL;
        }
        *ppDevice = spDev.Detach();
        return S_OK;
    }
}
