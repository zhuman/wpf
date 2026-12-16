// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12MediaEnginePlayer.h"
#include "D3D12DeviceManager.h"

using Microsoft::WRL::ComPtr;

namespace
{
    constexpr double kTicksPerSecond = 10000000.0;
    constexpr ULONGLONG kFrameServerIdleTimeoutMs = 500;
    constexpr DWORD kFramePumpIntervalMs = 8; // ~120 Hz wake cadence when Frame Server is active

    std::atomic<UINT64> g_nextPlayerId{ 1 };

    bool IsDirectCompositionMediaEnabled()
    {
        wchar_t buf[16] = {};
        DWORD len = GetEnvironmentVariableW(L"DOTNET_WPF_MEDIA_DIRECT_COMPOSITION", buf, ARRAYSIZE(buf));
        if (len > 0 && len < ARRAYSIZE(buf) &&
            (_wcsicmp(buf, L"0") == 0 || _wcsicmp(buf, L"false") == 0))
        {
            return false;
        }
        return true;
    }

    // Single process-wide lightweight frame pump that wakes WPF's composition thread ONLY while
    // one or more IMFMediaEngine players are actively playing AND being consumed via Frame Server
    // (VisualBrush, DrawingBrush, RenderTargetBitmap, Effects, 3D, or non-promotable visuals).
    // Pure Direct Composition players do not register here, keeping WPF at 0% idle CPU.
    class CD3D12MediaFramePump
    {
    public:
        static CD3D12MediaFramePump &GetInstance()
        {
            static CD3D12MediaFramePump s_instance;
            return s_instance;
        }

        void Register(CD3D12MediaEnginePlayer *pPlayer)
        {
            if (!pPlayer)
            {
                return;
            }

            EnterCriticalSection(&m_cs);
            if (m_fShutdown)
            {
                LeaveCriticalSection(&m_cs);
                return;
            }

            bool fFound = false;
            for (const auto &sp : m_players)
            {
                if (sp.Get() == pPlayer)
                {
                    fFound = true;
                    break;
                }
            }

            if (!fFound)
            {
                ComPtr<CD3D12MediaEnginePlayer> spPlayer(pPlayer);
                m_players.push_back(std::move(spPlayer));
            }

            EnsureThreadLocked();
            if (m_hWakeEvent)
            {
                SetEvent(m_hWakeEvent);
            }
            LeaveCriticalSection(&m_cs);
        }

        void Unregister(CD3D12MediaEnginePlayer *pPlayer)
        {
            if (!pPlayer)
            {
                return;
            }

            ComPtr<CD3D12MediaEnginePlayer> spReleaseOutsideLock;
            EnterCriticalSection(&m_cs);
            for (auto it = m_players.begin(); it != m_players.end(); ++it)
            {
                if (it->Get() == pPlayer)
                {
                    spReleaseOutsideLock = std::move(*it);
                    m_players.erase(it);
                    break;
                }
            }
            LeaveCriticalSection(&m_cs);
        }

        void Shutdown()
        {
            HANDLE hThread = nullptr;
            std::vector<ComPtr<CD3D12MediaEnginePlayer>> toRelease;

            EnterCriticalSection(&m_cs);
            m_fShutdown = true;
            toRelease.swap(m_players);
            hThread = m_hThread;
            m_hThread = nullptr;
            if (m_hWakeEvent)
            {
                SetEvent(m_hWakeEvent);
            }
            LeaveCriticalSection(&m_cs);

            toRelease.clear();

            if (hThread)
            {
                WaitForSingleObject(hThread, 2000);
                CloseHandle(hThread);
            }

            EnterCriticalSection(&m_cs);
            if (m_hWakeEvent)
            {
                CloseHandle(m_hWakeEvent);
                m_hWakeEvent = nullptr;
            }
            LeaveCriticalSection(&m_cs);
        }

    private:
        CD3D12MediaFramePump()
            : m_fShutdown(false)
            , m_hThread(nullptr)
            , m_hWakeEvent(nullptr)
        {
            InitializeCriticalSection(&m_cs);
        }

        ~CD3D12MediaFramePump()
        {
            // Avoid thread joins under loader lock on process exit; explicit Shutdown() is called
            // by D3D12ShutdownBackend().
            DeleteCriticalSection(&m_cs);
        }

        void EnsureThreadLocked()
        {
            if (m_hThread)
            {
                return;
            }
            if (!m_hWakeEvent)
            {
                m_hWakeEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
                if (!m_hWakeEvent)
                {
                    return;
                }
            }
            m_hThread = CreateThread(nullptr, 0, &ThreadProc, this, 0, nullptr);
        }

        static DWORD WINAPI ThreadProc(LPVOID pParam)
        {
            static_cast<CD3D12MediaFramePump *>(pParam)->RunLoop();
            return 0;
        }

        void RunLoop()
        {
            std::vector<ComPtr<CD3D12MediaEnginePlayer>> snapshot;
            std::vector<CD3D12MediaEnginePlayer *> toDrop;

            for (;;)
            {
                bool fEmpty = false;
                bool fShuttingDown = false;
                HANDLE hWake = nullptr;

                EnterCriticalSection(&m_cs);
                fShuttingDown = m_fShutdown;
                fEmpty = m_players.empty();
                hWake = m_hWakeEvent;
                if (!fShuttingDown && !fEmpty)
                {
                    snapshot = m_players;
                }
                LeaveCriticalSection(&m_cs);

                if (fShuttingDown)
                {
                    break;
                }

                if (fEmpty)
                {
                    if (hWake)
                    {
                        WaitForSingleObject(hWake, INFINITE);
                    }
                    else
                    {
                        Sleep(16);
                    }
                    continue;
                }

                toDrop.clear();
                for (const auto &spPlayer : snapshot)
                {
                    if (!spPlayer->PollFrameServerTick())
                    {
                        toDrop.push_back(spPlayer.Get());
                    }
                }
                snapshot.clear();

                if (!toDrop.empty())
                {
                    std::vector<ComPtr<CD3D12MediaEnginePlayer>> droppedRefs;
                    EnterCriticalSection(&m_cs);
                    for (CD3D12MediaEnginePlayer *pDrop : toDrop)
                    {
                        for (auto it = m_players.begin(); it != m_players.end(); ++it)
                        {
                            if (it->Get() == pDrop)
                            {
                                droppedRefs.push_back(std::move(*it));
                                m_players.erase(it);
                                break;
                            }
                        }
                    }
                    LeaveCriticalSection(&m_cs);
                    droppedRefs.clear();
                }

                if (hWake)
                {
                    WaitForSingleObject(hWake, kFramePumpIntervalMs);
                }
                else
                {
                    Sleep(kFramePumpIntervalMs);
                }
            }
        }

    private:
        CRITICAL_SECTION m_cs;
        bool m_fShutdown;
        HANDLE m_hThread;
        HANDLE m_hWakeEvent;
        std::vector<ComPtr<CD3D12MediaEnginePlayer>> m_players;
    };
}

// ============================================================================
// CD3D12MediaFrameBitmap
// ============================================================================

/* static */ HRESULT CD3D12MediaFrameBitmap::Create(
    UINT width,
    UINT height,
    ID3D11Texture2D *pWrapped11On12Tex,
    ID3D11Device *pVideoD3D11Device,
    ID3D11DeviceContext *pVideoD3D11Context,
    ID3D11Texture2D *pVideoD3D11Tex,
    CD3D12MediaFrameBitmap **ppBitmap)
{
    if (!ppBitmap || width == 0 || height == 0 || !pWrapped11On12Tex)
    {
        return E_INVALIDARG;
    }

    *ppBitmap = nullptr;
    CD3D12MediaFrameBitmap *pObj = new (std::nothrow) CD3D12MediaFrameBitmap(
        width,
        height,
        pWrapped11On12Tex,
        pVideoD3D11Device,
        pVideoD3D11Context,
        pVideoD3D11Tex);
    if (!pObj)
    {
        return E_OUTOFMEMORY;
    }

    pObj->AddRef();
    *ppBitmap = pObj;
    return S_OK;
}

CD3D12MediaFrameBitmap::CD3D12MediaFrameBitmap(
    UINT width,
    UINT height,
    ID3D11Texture2D *pWrapped11On12Tex,
    ID3D11Device *pVideoD3D11Device,
    ID3D11DeviceContext *pVideoD3D11Context,
    ID3D11Texture2D *pVideoD3D11Tex)
    : m_width(width)
    , m_height(height)
    , m_spWrapped11On12Tex(pWrapped11On12Tex)
    , m_spVideoD3D11Device(pVideoD3D11Device)
    , m_spVideoD3D11Context(pVideoD3D11Context)
    , m_spVideoD3D11Tex(pVideoD3D11Tex)
{
    InitializeCriticalSection(&m_cs);
}

CD3D12MediaFrameBitmap::~CD3D12MediaFrameBitmap()
{
    m_spD2DBitmap.Reset();
    m_spWrapped11On12Tex.Reset();
    m_spStagingTex.Reset();
    m_spVideoD3D11Tex.Reset();
    m_spVideoD3D11Context.Reset();
    m_spVideoD3D11Device.Reset();
    DeleteCriticalSection(&m_cs);
}

void CD3D12MediaFrameBitmap::ResetCachedD2DBitmap()
{
    EnterCriticalSection(&m_cs);
    m_spD2DBitmap.Reset();
    LeaveCriticalSection(&m_cs);
}

STDMETHODIMP CD3D12MediaFrameBitmap::HrFindInterface(
    __in_ecount(1) REFIID riid,
    __deref_out void **ppv)
{
    if (!ppv)
    {
        return E_INVALIDARG;
    }

    if (riid == IID_IWGXBitmapSource)
    {
        *ppv = static_cast<IWGXBitmapSource *>(this);
        return S_OK;
    }
    if (riid == __uuidof(ID3D12BackedBitmap))
    {
        *ppv = static_cast<ID3D12BackedBitmap *>(this);
        return S_OK;
    }

    *ppv = nullptr;
    return E_NOINTERFACE;
}

STDMETHODIMP CD3D12MediaFrameBitmap::GetSize(
    __out_ecount(1) UINT *puWidth,
    __out_ecount(1) UINT *puHeight)
{
    if (!puWidth || !puHeight)
    {
        return E_INVALIDARG;
    }
    *puWidth = m_width;
    *puHeight = m_height;
    return S_OK;
}

STDMETHODIMP CD3D12MediaFrameBitmap::GetPixelFormat(
    __out_ecount(1) MilPixelFormat::Enum *pPixelFormat)
{
    if (!pPixelFormat)
    {
        return E_INVALIDARG;
    }
    *pPixelFormat = MilPixelFormat::BGR32bpp;
    return S_OK;
}

STDMETHODIMP CD3D12MediaFrameBitmap::GetResolution(
    __out_ecount(1) double *pDpiX,
    __out_ecount(1) double *pDpiY)
{
    if (!pDpiX || !pDpiY)
    {
        return E_INVALIDARG;
    }
    *pDpiX = 96.0;
    *pDpiY = 96.0;
    return S_OK;
}

STDMETHODIMP CD3D12MediaFrameBitmap::CopyPalette(__in_ecount(1) IWICPalette *pIPalette)
{
    UNREFERENCED_PARAMETER(pIPalette);
    return WINCODEC_ERR_PALETTEUNAVAILABLE;
}

STDMETHODIMP CD3D12MediaFrameBitmap::CopyPixels(
    __in_ecount_opt(1) const WICRect *prc,
    __in UINT cbStride,
    __in UINT cbBufferSize,
    __out_ecount(cbBufferSize) BYTE *pvPixels)
{
    if (!pvPixels)
    {
        return E_INVALIDARG;
    }

    UINT srcX = 0, srcY = 0, copyW = m_width, copyH = m_height;
    if (prc)
    {
        if (prc->X < 0 || prc->Y < 0 || prc->Width <= 0 || prc->Height <= 0 ||
            static_cast<UINT>(prc->X + prc->Width) > m_width ||
            static_cast<UINT>(prc->Y + prc->Height) > m_height)
        {
            return E_INVALIDARG;
        }
        srcX = static_cast<UINT>(prc->X);
        srcY = static_cast<UINT>(prc->Y);
        copyW = static_cast<UINT>(prc->Width);
        copyH = static_cast<UINT>(prc->Height);
    }

    const UINT rowBytes = copyW * 4u;
    if (cbStride < rowBytes || static_cast<UINT64>(cbStride) * copyH > cbBufferSize)
    {
        return WINCODEC_ERR_INSUFFICIENTBUFFER;
    }

    EnterCriticalSection(&m_cs);
    if (!m_spVideoD3D11Device || !m_spVideoD3D11Context || !m_spVideoD3D11Tex)
    {
        LeaveCriticalSection(&m_cs);
        return E_UNEXPECTED;
    }

    if (!m_spStagingTex)
    {
        D3D11_TEXTURE2D_DESC stgDesc = {};
        stgDesc.Width = m_width;
        stgDesc.Height = m_height;
        stgDesc.MipLevels = 1;
        stgDesc.ArraySize = 1;
        stgDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        stgDesc.SampleDesc.Count = 1;
        stgDesc.Usage = D3D11_USAGE_STAGING;
        stgDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;

        HRESULT hrCreate = m_spVideoD3D11Device->CreateTexture2D(&stgDesc, nullptr, &m_spStagingTex);
        if (FAILED(hrCreate))
        {
            LeaveCriticalSection(&m_cs);
            return hrCreate;
        }
    }

    m_spVideoD3D11Context->CopyResource(m_spStagingTex.Get(), m_spVideoD3D11Tex.Get());

    D3D11_MAPPED_SUBRESOURCE mapped = {};
    HRESULT hr = m_spVideoD3D11Context->Map(m_spStagingTex.Get(), 0, D3D11_MAP_READ, 0, &mapped);
    if (SUCCEEDED(hr))
    {
        const BYTE *pSrcBase = static_cast<const BYTE *>(mapped.pData) +
            static_cast<size_t>(srcY) * mapped.RowPitch +
            static_cast<size_t>(srcX) * 4u;
        for (UINT y = 0; y < copyH; ++y)
        {
            memcpy(
                pvPixels + static_cast<size_t>(y) * cbStride,
                pSrcBase + static_cast<size_t>(y) * mapped.RowPitch,
                rowBytes);
        }
        m_spVideoD3D11Context->Unmap(m_spStagingTex.Get(), 0);
    }

    LeaveCriticalSection(&m_cs);
    return hr;
}

STDMETHODIMP CD3D12MediaFrameBitmap::GetD2DBitmapForContext(
    ID2D1DeviceContext *pContext,
    ID2D1Bitmap1 **ppBitmap)
{
    if (!ppBitmap)
    {
        return E_INVALIDARG;
    }
    *ppBitmap = nullptr;

    if (!pContext || !m_spWrapped11On12Tex)
    {
        return E_UNEXPECTED;
    }

    EnterCriticalSection(&m_cs);
    if (!m_spD2DBitmap)
    {
        ComPtr<IDXGISurface> spSurface;
        HRESULT hr = m_spWrapped11On12Tex.As(&spSurface);
        if (FAILED(hr))
        {
            LeaveCriticalSection(&m_cs);
            return hr;
        }

        D2D1_BITMAP_PROPERTIES1 props = D2D1::BitmapProperties1(
            D2D1_BITMAP_OPTIONS_NONE,
            D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_IGNORE),
            96.0f,
            96.0f);

        hr = pContext->CreateBitmapFromDxgiSurface(spSurface.Get(), &props, &m_spD2DBitmap);
        if (FAILED(hr))
        {
            LeaveCriticalSection(&m_cs);
            return hr;
        }
    }

    m_spD2DBitmap.CopyTo(ppBitmap);
    LeaveCriticalSection(&m_cs);
    return S_OK;
}

STDMETHODIMP CD3D12MediaFrameBitmap::GetD2DImageForContext(
    ID2D1DeviceContext *pContext,
    ID2D1Image **ppImage,
    bool *pfIsCommandList)
{
    if (pfIsCommandList)
    {
        *pfIsCommandList = false;
    }
    if (!ppImage)
    {
        return E_INVALIDARG;
    }
    *ppImage = nullptr;

    ComPtr<ID2D1Bitmap1> spBmp;
    HRESULT hr = GetD2DBitmapForContext(pContext, &spBmp);
    if (FAILED(hr))
    {
        return hr;
    }
    return spBmp.CopyTo(ppImage);
}

STDMETHODIMP CD3D12MediaFrameBitmap::GetD3D11Texture(ID3D11Texture2D **ppTexture)
{
    if (!ppTexture)
    {
        return E_INVALIDARG;
    }
    *ppTexture = nullptr;
    if (!m_spWrapped11On12Tex)
    {
        return E_UNEXPECTED;
    }
    return m_spWrapped11On12Tex.CopyTo(ppTexture);
}

STDMETHODIMP CD3D12MediaFrameBitmap::FlushSourceRenderTarget()
{
    return S_OK;
}

// ============================================================================
// CD3D12MediaEnginePlayer::CMediaEngineNotifyProxy
// ============================================================================

// Detachable COM callback wrapper so IMFMediaEngine never holds a strong reference cycle
// back to CD3D12MediaEnginePlayer.
class CD3D12MediaEnginePlayer::CMediaEngineNotifyProxy : public IMFMediaEngineNotify
{
public:
    explicit CMediaEngineNotifyProxy(CD3D12MediaEnginePlayer *pOwner)
        : m_cRef(1)
        , m_pOwner(pOwner)
    {
        InitializeCriticalSection(&m_cs);
    }

    void Detach()
    {
        EnterCriticalSection(&m_cs);
        m_pOwner = nullptr;
        LeaveCriticalSection(&m_cs);
    }

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void **ppv) override
    {
        if (!ppv)
        {
            return E_INVALIDARG;
        }
        if (riid == IID_IUnknown || riid == __uuidof(IMFMediaEngineNotify))
        {
            *ppv = static_cast<IMFMediaEngineNotify *>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    STDMETHODIMP_(ULONG) AddRef() override
    {
        return static_cast<ULONG>(InterlockedIncrement(&m_cRef));
    }

    STDMETHODIMP_(ULONG) Release() override
    {
        ULONG c = static_cast<ULONG>(InterlockedDecrement(&m_cRef));
        if (c == 0)
        {
            delete this;
        }
        return c;
    }

    // IMFMediaEngineNotify
    STDMETHODIMP EventNotify(DWORD event, DWORD_PTR param1, DWORD param2) override
    {
        EnterCriticalSection(&m_cs);
        CD3D12MediaEnginePlayer *pOwner = m_pOwner;
        if (pOwner)
        {
            // Keep owner alive for the duration of the callback; Detach() is always called
            // before final destruction so m_pOwner is guaranteed to have refcount >= 1 here.
            pOwner->AddRef();
        }
        LeaveCriticalSection(&m_cs);

        if (pOwner)
        {
            pOwner->OnMediaEngineEvent(event, param1, param2);
            pOwner->Release();
        }
        return S_OK;
    }

private:
    ~CMediaEngineNotifyProxy()
    {
        DeleteCriticalSection(&m_cs);
    }

    volatile LONG m_cRef;
    CRITICAL_SECTION m_cs;
    CD3D12MediaEnginePlayer *m_pOwner;
};

// ============================================================================
// CD3D12MediaEnginePlayer
// ============================================================================

/* static */ HRESULT CD3D12MediaEnginePlayer::Create(
    __in MediaInstance *pMediaInstance,
    __in bool canOpenAnyMedia,
    __deref_out IMILMedia **ppMedia)
{
    if (!pMediaInstance || !ppMedia)
    {
        return E_INVALIDARG;
    }
    *ppMedia = nullptr;

    CD3D12MediaEnginePlayer *pPlayer = new (std::nothrow) CD3D12MediaEnginePlayer(
        pMediaInstance,
        canOpenAnyMedia);
    if (!pPlayer)
    {
        return E_OUTOFMEMORY;
    }
    pPlayer->AddRef();

    HRESULT hr = pPlayer->Initialize();
    if (FAILED(hr))
    {
        pPlayer->Release();
        return hr;
    }

    *ppMedia = static_cast<IMILMedia *>(pPlayer);
    return S_OK;
}

CD3D12MediaEnginePlayer::CD3D12MediaEnginePlayer(
    __in MediaInstance *pMediaInstance,
    __in bool canOpenAnyMedia)
    : m_pMediaInstance(pMediaInstance)
    , m_canOpenAnyMedia(canOpenAnyMedia)
    , m_fMfStarted(false)
    , m_fShutdown(false)
    , m_playerId(g_nextPlayerId.fetch_add(1, std::memory_order_relaxed))
    , m_engineDeviceGeneration(0)
    , m_volume(0.5)
    , m_balance(0.0)
    , m_desiredRate(0.0)
    , m_isScrubbingEnabled(false)
    , m_hasPendingPosition(false)
    , m_pendingPosition100ns(0)
    , m_fMetadataLoaded(false)
    , m_fOpenedEventSent(false)
    , m_fPrerolledEventSent(false)
    , m_fEndedEventSent(false)
    , m_fIsBuffering(false)
    , m_fHasVideo(false)
    , m_fHasAudio(false)
    , m_naturalWidth(0)
    , m_naturalHeight(0)
    , m_duration100ns(0)
    , m_fDcompModeEnabled(false)
    , m_hDcompSwapChain(nullptr)
    , m_dcompSurfaceVersion(0)
    , m_dcompDestWidth(0)
    , m_dcompDestHeight(0)
    , m_activeSlotIndex(-1)
    , m_fHasTransferredFrame(false)
    , m_fFrameDirty(false)
    , m_lastKnownPts(-1)
    , m_lastTransferredPts(-1)
    , m_lastFrameServerTickMs(0)
    , m_fPumpRegistered(false)
{
    InitializeCriticalSection(&m_cs);
    InitializeCriticalSection(&m_transferCs);
    AvMediaInstanceAddRef(m_pMediaInstance);
}

CD3D12MediaEnginePlayer::~CD3D12MediaEnginePlayer()
{
    CD3D12MediaFramePump::GetInstance().Unregister(this);

    ComPtr<IMFMediaEngineEx> spEngine;
    ComPtr<CMediaEngineNotifyProxy> spNotify;
    EnterCriticalSection(&m_cs);
    spEngine.Swap(m_spMediaEngine);
    spNotify.Swap(m_spNotifyProxy);
    ReleaseDcompHandleLocked();
    LeaveCriticalSection(&m_cs);

    ShutdownEngineOutsideLock(spEngine, spNotify);

    EnterCriticalSection(&m_transferCs);
    ReleaseAllRingSlotsLocked();
    LeaveCriticalSection(&m_transferCs);

    if (m_fMfStarted)
    {
        MFShutdown();
        m_fMfStarted = false;
    }

    AvMediaInstanceRelease(m_pMediaInstance);
    m_pMediaInstance = nullptr;

    DeleteCriticalSection(&m_transferCs);
    DeleteCriticalSection(&m_cs);
}

HRESULT CD3D12MediaEnginePlayer::Initialize()
{
    // Verify Media Foundation + native D3D11 video-decode device are available up front so
    // CMILAV::ChoosePlayer can fall back to CWmpPlayer cleanly on Windows N without Media Feature Pack.
    ComPtr<ID3D11Device> spVideoDev;
    ComPtr<ID3D11DeviceContext> spVideoCtx;
    ComPtr<IMFDXGIDeviceManager> spDxgiMgr;
    ULONG gen = 0;

    HRESULT hr = CD3D12DeviceManager::GetInstance().EnsureMediaFoundationVideoDevice(
        spVideoDev,
        spVideoCtx,
        spDxgiMgr,
        gen);
    if (FAILED(hr))
    {
        return hr;
    }

    // Hold our own MFStartup refcount so MF stays initialized for the full lifetime of this player.
    hr = MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET);
    if (FAILED(hr))
    {
        return hr;
    }
    m_fMfStarted = true;
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::HrFindInterface(
    __in_ecount(1) REFIID riid,
    __deref_out void **ppv)
{
    if (!ppv)
    {
        return E_INVALIDARG;
    }

    if (riid == IID_IMILMedia)
    {
        *ppv = static_cast<IMILMedia *>(this);
        return S_OK;
    }
    if (riid == IID_IMILSurfaceRendererProvider)
    {
        *ppv = static_cast<IMILSurfaceRendererProvider *>(this);
        return S_OK;
    }
    if (riid == IID_IAVSurfaceRenderer)
    {
        *ppv = static_cast<IAVSurfaceRenderer *>(this);
        return S_OK;
    }
    if (riid == __uuidof(ID3D12MediaEngineSurfaceRenderer))
    {
        *ppv = static_cast<ID3D12MediaEngineSurfaceRenderer *>(this);
        return S_OK;
    }

    *ppv = nullptr;
    return E_NOINTERFACE;
}

HRESULT CD3D12MediaEnginePlayer::CreateMediaEngineInstanceLocked(
    ComPtr<IMFMediaEngineEx> &spOldEngine,
    ComPtr<CMediaEngineNotifyProxy> &spOldNotify)
{
    spOldEngine.Swap(m_spMediaEngine);
    spOldNotify.Swap(m_spNotifyProxy);
    ReleaseDcompHandleLocked();
    m_fDcompModeEnabled = false;
    m_dcompDestWidth = 0;
    m_dcompDestHeight = 0;
    ++m_dcompSurfaceVersion;

    ComPtr<ID3D11Device> spVideoDev;
    ComPtr<ID3D11DeviceContext> spVideoCtx;
    ComPtr<IMFDXGIDeviceManager> spDxgiMgr;
    ULONG gen = 0;

    HRESULT hr = CD3D12DeviceManager::GetInstance().EnsureMediaFoundationVideoDevice(
        spVideoDev,
        spVideoCtx,
        spDxgiMgr,
        gen);
    if (FAILED(hr))
    {
        return hr;
    }

    ComPtr<IMFMediaEngineClassFactory> spFactory;
    hr = CoCreateInstance(
        CLSID_MFMediaEngineClassFactory,
        nullptr,
        CLSCTX_INPROC_SERVER,
        IID_PPV_ARGS(&spFactory));
    if (FAILED(hr))
    {
        return hr;
    }

    ComPtr<IMFAttributes> spAttrs;
    hr = MFCreateAttributes(&spAttrs, 4);
    if (FAILED(hr))
    {
        return hr;
    }

    ComPtr<CMediaEngineNotifyProxy> spNotify;
    spNotify.Attach(new (std::nothrow) CMediaEngineNotifyProxy(this));
    if (!spNotify)
    {
        return E_OUTOFMEMORY;
    }

    hr = spAttrs->SetUnknown(MF_MEDIA_ENGINE_CALLBACK, spNotify.Get());
    if (FAILED(hr))
    {
        spNotify->Detach();
        return hr;
    }

    hr = spAttrs->SetUnknown(MF_MEDIA_ENGINE_DXGI_MANAGER, spDxgiMgr.Get());
    if (FAILED(hr))
    {
        spNotify->Detach();
        return hr;
    }

    hr = spAttrs->SetUINT32(MF_MEDIA_ENGINE_VIDEO_OUTPUT_FORMAT, DXGI_FORMAT_B8G8R8A8_UNORM);
    if (FAILED(hr))
    {
        spNotify->Detach();
        return hr;
    }

    ComPtr<IMFMediaEngine> spEngine;
    hr = spFactory->CreateInstance(0, spAttrs.Get(), &spEngine);
    if (FAILED(hr))
    {
        spNotify->Detach();
        return hr;
    }

    ComPtr<IMFMediaEngineEx> spEngineEx;
    hr = spEngine.As(&spEngineEx);
    if (FAILED(hr))
    {
        spNotify->Detach();
        spEngine->Shutdown();
        return hr;
    }

    spEngineEx->SetAutoPlay(FALSE);
    spEngineEx->SetPreload(MF_MEDIA_ENGINE_PRELOAD_AUTOMATIC);
    spEngineEx->SetVolume(m_volume);
    spEngineEx->SetBalance(m_balance);

    m_spMediaEngine = spEngineEx;
    m_spNotifyProxy = spNotify;
    m_engineDeviceGeneration = gen;
    return S_OK;
}

void CD3D12MediaEnginePlayer::ShutdownEngineOutsideLock(
    ComPtr<IMFMediaEngineEx> &spEngine,
    ComPtr<CMediaEngineNotifyProxy> &spNotify)
{
    if (spNotify)
    {
        spNotify->Detach();
        spNotify.Reset();
    }
    if (spEngine)
    {
        spEngine->Shutdown();
        spEngine.Reset();
    }
}

void CD3D12MediaEnginePlayer::RefreshMetadataFromEngine(IMFMediaEngineEx *pEngine)
{
    if (!pEngine)
    {
        return;
    }

    // Query IMFMediaEngine strictly outside m_cs to prevent AB-BA lock inversion with
    // IMFMediaEngine's internal critical section during IMFMediaEngineNotify::EventNotify.
    bool fHasVideo = (pEngine->HasVideo() != FALSE);
    bool fHasAudio = (pEngine->HasAudio() != FALSE);

    UINT natW = 0, natH = 0;
    DWORD w = 0, h = 0;
    if (fHasVideo && SUCCEEDED(pEngine->GetNativeVideoSize(&w, &h)) && w > 0 && h > 0)
    {
        natW = static_cast<UINT>(w);
        natH = static_cast<UINT>(h);
    }

    LONGLONG dur100ns = 0;
    double durSec = pEngine->GetDuration();
    if (std::isfinite(durSec) && durSec > 0.0)
    {
        dur100ns = static_cast<LONGLONG>(llround(durSec * kTicksPerSecond));
    }

    EnterCriticalSection(&m_cs);
    if (m_spMediaEngine.Get() == pEngine)
    {
        m_fHasVideo = fHasVideo;
        m_fHasAudio = fHasAudio;
        if (natW > 0 && natH > 0)
        {
            m_naturalWidth = natW;
            m_naturalHeight = natH;
        }
        m_duration100ns = dur100ns;
    }
    LeaveCriticalSection(&m_cs);
}

void CD3D12MediaEnginePlayer::ReleaseDcompHandleLocked()
{
    if (m_hDcompSwapChain)
    {
        CloseHandle(m_hDcompSwapChain);
        m_hDcompSwapChain = nullptr;
    }
}

void CD3D12MediaEnginePlayer::ReleaseActiveSlotLocked()
{
    if (m_activeSlotIndex < 0 || m_activeSlotIndex >= static_cast<int>(kFrameRingSize))
    {
        return;
    }

    FrameRingSlot &slot = m_slots[m_activeSlotIndex];
    if (!slot.fAcquired)
    {
        return;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<ID3D11On12Device> sp11On12 = mgr.GetD3D11On12Device();
    ComPtr<ID3D11DeviceContext> spWpfCtx = mgr.GetD3D11Context();

    if (slot.spWrapped11On12Tex && sp11On12 && spWpfCtx)
    {
        ID3D11Resource *pRes = slot.spWrapped11On12Tex.Get();
        sp11On12->ReleaseWrappedResources(&pRes, 1);
        spWpfCtx->Flush();
        mgr.SignalVideoConsumerFenceOnD3D12(slot.consumerReleaseFenceValue);
    }
    slot.fAcquired = false;
}

void CD3D12MediaEnginePlayer::ReleaseAllRingSlotsLocked()
{
    ReleaseActiveSlotLocked();

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<ID3D11On12Device> sp11On12 = mgr.GetD3D11On12Device();
    ComPtr<ID3D11DeviceContext> spWpfCtx = mgr.GetD3D11Context();

    for (UINT i = 0; i < kFrameRingSize; ++i)
    {
        FrameRingSlot &slot = m_slots[i];
        if (slot.fAcquired && slot.spWrapped11On12Tex && sp11On12 && spWpfCtx)
        {
            ID3D11Resource *pRes = slot.spWrapped11On12Tex.Get();
            sp11On12->ReleaseWrappedResources(&pRes, 1);
            spWpfCtx->Flush();
            slot.fAcquired = false;
        }
        if (slot.pBitmap)
        {
            slot.pBitmap->ResetCachedD2DBitmap();
            slot.pBitmap->Release();
            slot.pBitmap = nullptr;
        }
        slot.spWrapped11On12Tex.Reset();
        slot.spD3D12Resource.Reset();
        slot.spVideoD3D11Tex.Reset();
        slot.width = 0;
        slot.height = 0;
        slot.deviceGeneration = 0;
        slot.producerFenceValue = 0;
        slot.consumerReleaseFenceValue = 0;
    }

    m_activeSlotIndex = -1;
    m_fHasTransferredFrame = false;
    m_lastTransferredPts = -1;
}

HRESULT CD3D12MediaEnginePlayer::EnsureRingSlotLocked(UINT slotIndex, UINT width, UINT height)
{
    if (slotIndex >= kFrameRingSize || width == 0 || height == 0)
    {
        return E_INVALIDARG;
    }

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ComPtr<ID3D11Device> spVideoDev;
    ComPtr<ID3D11DeviceContext> spVideoCtx;
    ComPtr<IMFDXGIDeviceManager> spDxgiMgr;
    ULONG gen = 0;
    HRESULT hr = mgr.EnsureMediaFoundationVideoDevice(spVideoDev, spVideoCtx, spDxgiMgr, gen);
    if (FAILED(hr))
    {
        return hr;
    }

    FrameRingSlot &slot = m_slots[slotIndex];
    if (slot.spVideoD3D11Tex &&
        slot.spD3D12Resource &&
        slot.spWrapped11On12Tex &&
        slot.pBitmap &&
        slot.width == width &&
        slot.height == height &&
        slot.deviceGeneration == gen)
    {
        return S_OK;
    }

    ComPtr<ID3D12Device> spD3D12 = mgr.GetD3D12Device();
    ComPtr<ID3D11On12Device> sp11On12 = mgr.GetD3D11On12Device();
    ComPtr<ID3D11DeviceContext> spWpfCtx = mgr.GetD3D11Context();
    if (!spD3D12 || !sp11On12 || !spWpfCtx)
    {
        return E_UNEXPECTED;
    }

    // Release any previous resources in this slot first
    if (slot.fAcquired && slot.spWrapped11On12Tex)
    {
        ID3D11Resource *pRes = slot.spWrapped11On12Tex.Get();
        sp11On12->ReleaseWrappedResources(&pRes, 1);
        spWpfCtx->Flush();
        slot.fAcquired = false;
    }
    if (slot.pBitmap)
    {
        slot.pBitmap->ResetCachedD2DBitmap();
        slot.pBitmap->Release();
        slot.pBitmap = nullptr;
    }
    slot.spWrapped11On12Tex.Reset();
    slot.spD3D12Resource.Reset();
    slot.spVideoD3D11Tex.Reset();
    slot.producerFenceValue = 0;
    slot.consumerReleaseFenceValue = 0;

    // 1. Allocate NT-shared BGRA texture on the native D3D11 video-decode device
    D3D11_TEXTURE2D_DESC td = {};
    td.Width = width;
    td.Height = height;
    td.MipLevels = 1;
    td.ArraySize = 1;
    td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    td.SampleDesc.Count = 1;
    td.Usage = D3D11_USAGE_DEFAULT;
    td.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
    td.MiscFlags = D3D11_RESOURCE_MISC_SHARED_NTHANDLE | D3D11_RESOURCE_MISC_SHARED;

    ComPtr<ID3D11Texture2D> spVideoTex;
    hr = spVideoDev->CreateTexture2D(&td, nullptr, &spVideoTex);
    if (FAILED(hr))
    {
        return hr;
    }

    // 2. Open the exact same GPU memory on WPF's D3D12 device via NT shared handle (zero copy)
    ComPtr<IDXGIResource1> spDxgiRes1;
    hr = spVideoTex.As(&spDxgiRes1);
    if (FAILED(hr))
    {
        return hr;
    }

    HANDLE hShared = nullptr;
    hr = spDxgiRes1->CreateSharedHandle(
        nullptr,
        DXGI_SHARED_RESOURCE_READ | DXGI_SHARED_RESOURCE_WRITE,
        nullptr,
        &hShared);
    if (FAILED(hr) || !hShared)
    {
        return FAILED(hr) ? hr : E_FAIL;
    }

    ComPtr<ID3D12Resource> spD3D12Res;
    hr = spD3D12->OpenSharedHandle(hShared, IID_PPV_ARGS(&spD3D12Res));
    CloseHandle(hShared);
    if (FAILED(hr))
    {
        return hr;
    }

    // 3. Wrap the D3D12 resource on WPF's D3D11On12 device for Direct2D / 3D / ShaderEffect sampling.
    // CreateWrappedResource leaves the resource ACQUIRED; immediately release it so every slot
    // starts in D3D12_RESOURCE_STATE_COMMON for clean D3D12 Debug Layer tracking.
    D3D11_RESOURCE_FLAGS rf = {};
    rf.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    ComPtr<ID3D11Texture2D> spWrapped;
    hr = sp11On12->CreateWrappedResource(
        spD3D12Res.Get(),
        &rf,
        D3D12_RESOURCE_STATE_COMMON,
        D3D12_RESOURCE_STATE_COMMON,
        IID_PPV_ARGS(&spWrapped));
    if (FAILED(hr))
    {
        return hr;
    }

    ID3D11Resource *pRes = spWrapped.Get();
    sp11On12->ReleaseWrappedResources(&pRes, 1);
    spWpfCtx->Flush();

    CD3D12MediaFrameBitmap *pBitmap = nullptr;
    hr = CD3D12MediaFrameBitmap::Create(
        width,
        height,
        spWrapped.Get(),
        spVideoDev.Get(),
        spVideoCtx.Get(),
        spVideoTex.Get(),
        &pBitmap);
    if (FAILED(hr))
    {
        return hr;
    }

    slot.width = width;
    slot.height = height;
    slot.deviceGeneration = gen;
    slot.spVideoD3D11Tex = std::move(spVideoTex);
    slot.spD3D12Resource = std::move(spD3D12Res);
    slot.spWrapped11On12Tex = std::move(spWrapped);
    slot.fAcquired = false;
    slot.pBitmap = pBitmap;
    return S_OK;
}

// ============================================================================
// IMILMedia
// ============================================================================

STDMETHODIMP CD3D12MediaEnginePlayer::Open(__in LPCWSTR pwszURL)
{
    if (!pwszURL || pwszURL[0] == L'\0')
    {
        return E_INVALIDARG;
    }

    BSTR bstrUrl = SysAllocString(pwszURL);
    if (!bstrUrl)
    {
        return E_OUTOFMEMORY;
    }

    ComPtr<IMFMediaEngineEx> spOldEngine;
    ComPtr<CMediaEngineNotifyProxy> spOldNotify;
    ComPtr<IMFMediaEngineEx> spNewEngine;

    EnterCriticalSection(&m_cs);
    if (m_fShutdown)
    {
        LeaveCriticalSection(&m_cs);
        SysFreeString(bstrUrl);
        return E_UNEXPECTED;
    }

    // Reset stream state for the new media item (WPF opens in paused/prerolled state).
    m_desiredRate = 0.0;
    m_hasPendingPosition = false;
    m_pendingPosition100ns = 0;
    m_fMetadataLoaded = false;
    m_fOpenedEventSent = false;
    m_fPrerolledEventSent = false;
    m_fEndedEventSent = false;
    m_fIsBuffering = false;
    m_fHasVideo = false;
    m_fHasAudio = false;
    m_naturalWidth = 0;
    m_naturalHeight = 0;
    m_duration100ns = 0;
    m_fFrameDirty = false;
    m_lastKnownPts = -1;

    HRESULT hr = CreateMediaEngineInstanceLocked(spOldEngine, spOldNotify);
    if (SUCCEEDED(hr))
    {
        spNewEngine = m_spMediaEngine;
    }
    LeaveCriticalSection(&m_cs);

    ShutdownEngineOutsideLock(spOldEngine, spOldNotify);

    EnterCriticalSection(&m_transferCs);
    ReleaseAllRingSlotsLocked();
    LeaveCriticalSection(&m_transferCs);

    if (SUCCEEDED(hr) && spNewEngine)
    {
        hr = spNewEngine->SetSource(bstrUrl);
        if (SUCCEEDED(hr))
        {
            spNewEngine->Load();
        }
    }

    SysFreeString(bstrUrl);

    if (FAILED(hr))
    {
        AvMediaInstanceRaiseEvent(m_pMediaInstance, AVMediaFailed, hr);
    }
    else
    {
        AvMediaInstanceInvalidateSampleTime(m_pMediaInstance);
    }

    return hr;
}

STDMETHODIMP CD3D12MediaEnginePlayer::Stop()
{
    ComPtr<IMFMediaEngineEx> spEngine;
    EnterCriticalSection(&m_cs);
    m_desiredRate = 0.0;
    m_hasPendingPosition = true;
    m_pendingPosition100ns = 0;
    m_fEndedEventSent = false;
    m_fFrameDirty = true;
    spEngine = m_spMediaEngine;
    bool fLoaded = m_fMetadataLoaded;
    LeaveCriticalSection(&m_cs);

    if (spEngine)
    {
        spEngine->Pause();
        if (fLoaded)
        {
            spEngine->SetCurrentTime(0.0);
            EnterCriticalSection(&m_cs);
            m_hasPendingPosition = false;
            LeaveCriticalSection(&m_cs);
        }
    }

    AvMediaInstanceInvalidateSampleTime(m_pMediaInstance);
    AvMediaInstanceNotifyComposition(m_pMediaInstance);
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::Close()
{
    m_fPumpRegistered.store(false, std::memory_order_relaxed);
    CD3D12MediaFramePump::GetInstance().Unregister(this);

    ComPtr<IMFMediaEngineEx> spOldEngine;
    ComPtr<CMediaEngineNotifyProxy> spOldNotify;

    EnterCriticalSection(&m_cs);
    spOldEngine.Swap(m_spMediaEngine);
    spOldNotify.Swap(m_spNotifyProxy);
    ReleaseDcompHandleLocked();
    m_fDcompModeEnabled = false;
    m_dcompDestWidth = 0;
    m_dcompDestHeight = 0;
    ++m_dcompSurfaceVersion;
    m_desiredRate = 0.0;
    m_hasPendingPosition = false;
    m_pendingPosition100ns = 0;
    m_fMetadataLoaded = false;
    m_fOpenedEventSent = false;
    m_fPrerolledEventSent = false;
    m_fEndedEventSent = false;
    m_fIsBuffering = false;
    m_fHasVideo = false;
    m_fHasAudio = false;
    m_naturalWidth = 0;
    m_naturalHeight = 0;
    m_duration100ns = 0;
    m_fFrameDirty = false;
    m_lastKnownPts = -1;
    LeaveCriticalSection(&m_cs);

    ShutdownEngineOutsideLock(spOldEngine, spOldNotify);

    EnterCriticalSection(&m_transferCs);
    ReleaseAllRingSlotsLocked();
    LeaveCriticalSection(&m_transferCs);

    AvMediaInstanceInvalidateSampleTime(m_pMediaInstance);
    AvMediaInstanceNotifyComposition(m_pMediaInstance);
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::GetPosition(__out LONGLONG *pllTime)
{
    if (!pllTime)
    {
        return E_INVALIDARG;
    }

    ComPtr<IMFMediaEngineEx> spEngine;
    bool fHasPending = false;
    LONGLONG pendingPos = 0;
    bool fLoaded = false;

    EnterCriticalSection(&m_cs);
    spEngine = m_spMediaEngine;
    fHasPending = m_hasPendingPosition;
    pendingPos = m_pendingPosition100ns;
    fLoaded = m_fMetadataLoaded;
    LeaveCriticalSection(&m_cs);

    if (spEngine && fLoaded && !fHasPending)
    {
        double sec = spEngine->GetCurrentTime();
        if (std::isfinite(sec) && sec >= 0.0)
        {
            *pllTime = static_cast<LONGLONG>(llround(sec * kTicksPerSecond));
            return S_OK;
        }
    }

    *pllTime = fHasPending ? pendingPos : 0;
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::SetPosition(__in LONGLONG llTime)
{
    if (llTime < 0)
    {
        llTime = 0;
    }

    ComPtr<IMFMediaEngineEx> spEngine;
    bool fLoaded = false;

    EnterCriticalSection(&m_cs);
    m_pendingPosition100ns = llTime;
    m_hasPendingPosition = true;
    m_fEndedEventSent = false;
    m_fFrameDirty = true;
    spEngine = m_spMediaEngine;
    fLoaded = m_fMetadataLoaded;
    LeaveCriticalSection(&m_cs);

    if (spEngine && fLoaded)
    {
        double sec = static_cast<double>(llTime) / kTicksPerSecond;
        HRESULT hr = spEngine->SetCurrentTime(sec);
        if (SUCCEEDED(hr))
        {
            EnterCriticalSection(&m_cs);
            m_hasPendingPosition = false;
            LeaveCriticalSection(&m_cs);
        }
        AvMediaInstanceInvalidateSampleTime(m_pMediaInstance);
        AvMediaInstanceNotifyComposition(m_pMediaInstance);
    }

    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::SetRate(__in double dblRate)
{
    ComPtr<IMFMediaEngineEx> spEngine;
    bool fLoaded = false;

    EnterCriticalSection(&m_cs);
    m_desiredRate = dblRate;
    if (dblRate != 0.0)
    {
        m_fEndedEventSent = false;
    }
    spEngine = m_spMediaEngine;
    fLoaded = m_fMetadataLoaded;
    LeaveCriticalSection(&m_cs);

    if (spEngine)
    {
        if (dblRate == 0.0)
        {
            spEngine->Pause();
        }
        else
        {
            spEngine->SetDefaultPlaybackRate(dblRate);
            spEngine->SetPlaybackRate(dblRate);
            spEngine->Play();

            // If this player has been used in Frame Server mode (even before a long pause),
            // refresh its activity window and wake the shared pump; if now pure DComp, the pump
            // automatically unregisters after the 500ms idle window.
            if (m_lastFrameServerTickMs.load(std::memory_order_relaxed) != 0)
            {
                m_lastFrameServerTickMs.store(GetTickCount64(), std::memory_order_relaxed);
                m_fPumpRegistered.store(true, std::memory_order_relaxed);
                CD3D12MediaFramePump::GetInstance().Register(this);
            }
        }
    }

    if (fLoaded)
    {
        AvMediaInstanceNotifyComposition(m_pMediaInstance);
    }
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::SetVolume(__in double dblVolume)
{
    double clamped = (dblVolume < 0.0) ? 0.0 : ((dblVolume > 1.0) ? 1.0 : dblVolume);
    ComPtr<IMFMediaEngineEx> spEngine;

    EnterCriticalSection(&m_cs);
    m_volume = clamped;
    spEngine = m_spMediaEngine;
    LeaveCriticalSection(&m_cs);

    if (spEngine)
    {
        spEngine->SetVolume(clamped);
    }
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::SetBalance(__in double dblBalance)
{
    double clamped = (dblBalance < -1.0) ? -1.0 : ((dblBalance > 1.0) ? 1.0 : dblBalance);
    ComPtr<IMFMediaEngineEx> spEngine;

    EnterCriticalSection(&m_cs);
    m_balance = clamped;
    spEngine = m_spMediaEngine;
    LeaveCriticalSection(&m_cs);

    if (spEngine)
    {
        spEngine->SetBalance(clamped);
    }
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::SetIsScrubbingEnabled(__in bool isScrubbingEnabled)
{
    EnterCriticalSection(&m_cs);
    m_isScrubbingEnabled = isScrubbingEnabled;
    LeaveCriticalSection(&m_cs);
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::IsBuffering(__out_ecount(1) bool *pIsBuffering)
{
    if (!pIsBuffering)
    {
        return E_INVALIDARG;
    }
    EnterCriticalSection(&m_cs);
    *pIsBuffering = m_fIsBuffering;
    LeaveCriticalSection(&m_cs);
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::CanPause(__out_ecount(1) bool *pCanPause)
{
    if (!pCanPause)
    {
        return E_INVALIDARG;
    }
    EnterCriticalSection(&m_cs);
    *pCanPause = m_fMetadataLoaded;
    LeaveCriticalSection(&m_cs);
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::GetDownloadProgress(__out_ecount(1) double *pProgress)
{
    if (!pProgress)
    {
        return E_INVALIDARG;
    }

    ComPtr<IMFMediaEngineEx> spEngine;
    bool fLoaded = false;
    LONGLONG dur100ns = 0;

    EnterCriticalSection(&m_cs);
    spEngine = m_spMediaEngine;
    fLoaded = m_fMetadataLoaded;
    dur100ns = m_duration100ns;
    LeaveCriticalSection(&m_cs);

    if (!spEngine || !fLoaded)
    {
        *pProgress = 0.0;
        return S_OK;
    }

    ComPtr<IMFMediaTimeRange> spBuffered;
    if (SUCCEEDED(spEngine->GetBuffered(&spBuffered)) && spBuffered && dur100ns > 0)
    {
        DWORD count = spBuffered->GetLength();
        if (count > 0)
        {
            double endSec = 0.0;
            if (SUCCEEDED(spBuffered->GetEnd(count - 1, &endSec)) && std::isfinite(endSec))
            {
                double durSec = static_cast<double>(dur100ns) / kTicksPerSecond;
                double pct = (durSec > 0.0) ? (endSec / durSec) : 1.0;
                *pProgress = (pct < 0.0) ? 0.0 : ((pct > 1.0) ? 1.0 : pct);
                return S_OK;
            }
        }
    }

    *pProgress = 1.0;
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::GetBufferingProgress(__out_ecount(1) double *pProgress)
{
    if (!pProgress)
    {
        return E_INVALIDARG;
    }

    EnterCriticalSection(&m_cs);
    *pProgress = m_fIsBuffering ? 0.5 : (m_fOpenedEventSent ? 1.0 : 0.0);
    LeaveCriticalSection(&m_cs);
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::HasVideo(__out_ecount(1) bool *pfHasVideo)
{
    if (!pfHasVideo)
    {
        return E_INVALIDARG;
    }
    ComPtr<IMFMediaEngineEx> spEngine;
    bool fHasVideo = false;
    EnterCriticalSection(&m_cs);
    fHasVideo = m_fHasVideo;
    if (!fHasVideo)
    {
        spEngine = m_spMediaEngine;
    }
    LeaveCriticalSection(&m_cs);

    if (!fHasVideo && spEngine)
    {
        RefreshMetadataFromEngine(spEngine.Get());
        EnterCriticalSection(&m_cs);
        fHasVideo = m_fHasVideo;
        LeaveCriticalSection(&m_cs);
    }
    *pfHasVideo = fHasVideo;
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::HasAudio(__out_ecount(1) bool *pfHasAudio)
{
    if (!pfHasAudio)
    {
        return E_INVALIDARG;
    }
    ComPtr<IMFMediaEngineEx> spEngine;
    bool fHasAudio = false;
    EnterCriticalSection(&m_cs);
    fHasAudio = m_fHasAudio;
    if (!fHasAudio)
    {
        spEngine = m_spMediaEngine;
    }
    LeaveCriticalSection(&m_cs);

    if (!fHasAudio && spEngine)
    {
        RefreshMetadataFromEngine(spEngine.Get());
        EnterCriticalSection(&m_cs);
        fHasAudio = m_fHasAudio;
        LeaveCriticalSection(&m_cs);
    }
    *pfHasAudio = fHasAudio;
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::GetNaturalHeight(__out_ecount(1) UINT *puiHeight)
{
    if (!puiHeight)
    {
        return E_INVALIDARG;
    }
    ComPtr<IMFMediaEngineEx> spEngine;
    UINT natH = 0;
    EnterCriticalSection(&m_cs);
    natH = m_naturalHeight;
    if (natH == 0)
    {
        spEngine = m_spMediaEngine;
    }
    LeaveCriticalSection(&m_cs);

    if (natH == 0 && spEngine)
    {
        RefreshMetadataFromEngine(spEngine.Get());
        EnterCriticalSection(&m_cs);
        natH = m_naturalHeight;
        LeaveCriticalSection(&m_cs);
    }
    *puiHeight = natH;
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::GetNaturalWidth(__out_ecount(1) UINT *puiWidth)
{
    if (!puiWidth)
    {
        return E_INVALIDARG;
    }
    ComPtr<IMFMediaEngineEx> spEngine;
    UINT natW = 0;
    EnterCriticalSection(&m_cs);
    natW = m_naturalWidth;
    if (natW == 0)
    {
        spEngine = m_spMediaEngine;
    }
    LeaveCriticalSection(&m_cs);

    if (natW == 0 && spEngine)
    {
        RefreshMetadataFromEngine(spEngine.Get());
        EnterCriticalSection(&m_cs);
        natW = m_naturalWidth;
        LeaveCriticalSection(&m_cs);
    }
    *puiWidth = natW;
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::GetMediaLength(__out_ecount(1) LONGLONG *pllLength)
{
    if (!pllLength)
    {
        return E_INVALIDARG;
    }
    ComPtr<IMFMediaEngineEx> spEngine;
    LONGLONG dur = 0;
    EnterCriticalSection(&m_cs);
    dur = m_duration100ns;
    if (dur == 0)
    {
        spEngine = m_spMediaEngine;
    }
    LeaveCriticalSection(&m_cs);

    if (dur == 0 && spEngine)
    {
        RefreshMetadataFromEngine(spEngine.Get());
        EnterCriticalSection(&m_cs);
        dur = m_duration100ns;
        LeaveCriticalSection(&m_cs);
    }
    *pllLength = dur;
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::NeedUIFrameUpdate()
{
    AvMediaInstanceNeedUIFrameUpdate(m_pMediaInstance);
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::Shutdown()
{
    EnterCriticalSection(&m_cs);
    m_fShutdown = true;
    LeaveCriticalSection(&m_cs);

    Close();
    AvMediaInstanceShutdownEvents(m_pMediaInstance);
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::ProcessExitHandler()
{
    EnterCriticalSection(&m_cs);
    m_fShutdown = true;
    LeaveCriticalSection(&m_cs);

    m_fPumpRegistered.store(false, std::memory_order_relaxed);
    CD3D12MediaFramePump::GetInstance().Unregister(this);
    AvMediaInstanceShutdownEvents(m_pMediaInstance);
    return S_OK;
}

// ============================================================================
// IMILSurfaceRendererProvider
// ============================================================================

STDMETHODIMP CD3D12MediaEnginePlayer::GetSurfaceRenderer(
    __deref_out IAVSurfaceRenderer **ppSurfaceRenderer)
{
    if (!ppSurfaceRenderer)
    {
        return E_INVALIDARG;
    }
    *ppSurfaceRenderer = static_cast<IAVSurfaceRenderer *>(this);
    AddRef();
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::RegisterResource(__in CMilSlaveVideo *pSlaveVideo)
{
    return AvMediaInstanceRegisterResource(m_pMediaInstance, pSlaveVideo);
}

STDMETHODIMP CD3D12MediaEnginePlayer::UnregisterResource(__in CMilSlaveVideo *pSlaveVideo)
{
    AvMediaInstanceUnregisterResource(m_pMediaInstance, pSlaveVideo);
    return S_OK;
}

// ============================================================================
// IAVSurfaceRenderer
// ============================================================================

STDMETHODIMP CD3D12MediaEnginePlayer::BeginComposition(
    __in CMilSlaveVideo *pCaller,
    __in BOOL displaySetChanged,
    __in BOOL syncChannel,
    __inout LONGLONG *pLastCompositionSampleTime,
    __out BOOL *pbNewFrame)
{
    UNREFERENCED_PARAMETER(pCaller);

    if (!pbNewFrame || !pLastCompositionSampleTime)
    {
        return E_INVALIDARG;
    }
    *pbNewFrame = FALSE;

    if (displaySetChanged)
    {
        EnterCriticalSection(&m_transferCs);
        ReleaseAllRingSlotsLocked();
        LeaveCriticalSection(&m_transferCs);
    }

    ComPtr<IMFMediaEngineEx> spEngine;
    bool fHasVideo = false;
    UINT natW = 0, natH = 0;
    bool fDirty = false;
    LONGLONG lastKnownPts = -1;

    EnterCriticalSection(&m_cs);
    spEngine = m_spMediaEngine;
    fHasVideo = m_fHasVideo;
    natW = m_naturalWidth;
    natH = m_naturalHeight;
    fDirty = m_fFrameDirty;
    lastKnownPts = m_lastKnownPts;
    LeaveCriticalSection(&m_cs);

    if (!spEngine || !fHasVideo || natW == 0 || natH == 0)
    {
        return S_OK;
    }

    // Check if Media Foundation has a new presentation timestamp ready.
    // On syncChannel (RenderTargetBitmap) or when Frame Server has been active, polling
    // OnVideoStreamTick updates lastKnownPts so BeginRender transfers the exact latest frame.
    LONGLONG pts = -1;
    if (spEngine->OnVideoStreamTick(&pts) == S_OK && pts >= 0)
    {
        EnterCriticalSection(&m_cs);
        if (pts != m_lastKnownPts)
        {
            m_lastKnownPts = pts;
            m_fFrameDirty = true;
        }
        lastKnownPts = m_lastKnownPts;
        fDirty = m_fFrameDirty;
        LeaveCriticalSection(&m_cs);
    }
    else if (syncChannel)
    {
        // Always ensure a synchronous RenderTargetBitmap pass gets the current decoded frame.
        fDirty = true;
    }

    LONGLONG sampleMarker = (lastKnownPts >= 0) ? lastKnownPts : 0;
    if (fDirty || *pLastCompositionSampleTime != sampleMarker)
    {
        *pLastCompositionSampleTime = sampleMarker;
        *pbNewFrame = TRUE;
    }

    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::BeginRender(
    __in_opt CD3DDeviceLevel1 *pDeviceLevel1,
    __deref_out IWGXBitmapSource **ppWICBitmapSource)
{
    UNREFERENCED_PARAMETER(pDeviceLevel1);

    if (!ppWICBitmapSource)
    {
        return E_INVALIDARG;
    }
    *ppWICBitmapSource = nullptr;

    ComPtr<IMFMediaEngineEx> spEngine;
    bool fHasVideo = false;
    UINT natW = 0, natH = 0;
    bool fDirty = false;
    LONGLONG knownPts = -1;
    double desiredRate = 0.0;

    EnterCriticalSection(&m_cs);
    spEngine = m_spMediaEngine;
    fHasVideo = m_fHasVideo;
    natW = m_naturalWidth;
    natH = m_naturalHeight;
    fDirty = m_fFrameDirty;
    knownPts = m_lastKnownPts;
    desiredRate = m_desiredRate;
    LeaveCriticalSection(&m_cs);

    if (spEngine && (!fHasVideo || natW == 0 || natH == 0))
    {
        RefreshMetadataFromEngine(spEngine.Get());
        EnterCriticalSection(&m_cs);
        fHasVideo = m_fHasVideo;
        natW = m_naturalWidth;
        natH = m_naturalHeight;
        LeaveCriticalSection(&m_cs);
    }

    if (!spEngine || !fHasVideo || natW == 0 || natH == 0)
    {
        return S_OK;
    }

    // Record Frame Server activity and wake the shared pump if the media is actively playing
    // (VisualBrush / DrawingBrush / Effect / rotated / unpromoted video).
    m_lastFrameServerTickMs.store(GetTickCount64(), std::memory_order_relaxed);
    if (desiredRate != 0.0)
    {
        bool expected = false;
        if (m_fPumpRegistered.compare_exchange_strong(expected, true, std::memory_order_relaxed))
        {
            CD3D12MediaFramePump::GetInstance().Register(this);
        }
    }

    // Advance MF's stream tick if another frame became ready since BeginComposition.
    LONGLONG tickPts = -1;
    if (spEngine->OnVideoStreamTick(&tickPts) == S_OK && tickPts >= 0)
    {
        EnterCriticalSection(&m_cs);
        if (tickPts != m_lastKnownPts)
        {
            m_lastKnownPts = tickPts;
            m_fFrameDirty = true;
        }
        knownPts = m_lastKnownPts;
        fDirty = m_fFrameDirty;
        LeaveCriticalSection(&m_cs);
    }

    EnterCriticalSection(&m_transferCs);

    CD3D12DeviceManager &mgr = CD3D12DeviceManager::GetInstance();
    ULONG currentGen = mgr.GetDisplayUniqueness();

    bool fSlotValid =
        (m_activeSlotIndex >= 0 &&
         m_activeSlotIndex < static_cast<int>(kFrameRingSize) &&
         m_slots[m_activeSlotIndex].pBitmap != nullptr &&
         m_slots[m_activeSlotIndex].width == natW &&
         m_slots[m_activeSlotIndex].height == natH &&
         m_slots[m_activeSlotIndex].deviceGeneration == currentGen);

    bool fNeedTransfer =
        !m_fHasTransferredFrame ||
        !fSlotValid ||
        fDirty ||
        (knownPts >= 0 && knownPts != m_lastTransferredPts);

    if (fNeedTransfer)
    {
        UINT nextIdx = (m_activeSlotIndex < 0)
            ? 0u
            : static_cast<UINT>((m_activeSlotIndex + 1) % kFrameRingSize);

        HRESULT hr = EnsureRingSlotLocked(nextIdx, natW, natH);
        if (FAILED(hr))
        {
            LeaveCriticalSection(&m_transferCs);
            return hr;
        }

        FrameRingSlot &dstSlot = m_slots[nextIdx];

        // If the target slot was somehow still acquired (e.g. missed EndComposition), release it first.
        if (dstSlot.fAcquired)
        {
            ReleaseActiveSlotLocked();
        }

        // GPU-only wait on native video D3D11 device so we never overwrite a slot WPF's D3D12
        // command queue is still reading.
        if (dstSlot.consumerReleaseFenceValue != 0)
        {
            mgr.WaitVideoConsumerFenceOnVideoD3D11(dstSlot.consumerReleaseFenceValue);
        }

        RECT rcDest = { 0, 0, static_cast<LONG>(natW), static_cast<LONG>(natH) };
        MFARGB bgColor = { 0, 0, 0, 255 };
        hr = spEngine->TransferVideoFrame(dstSlot.spVideoD3D11Tex.Get(), nullptr, &rcDest, &bgColor);
        if (FAILED(hr))
        {
            // Before the very first frame is decoded, TransferVideoFrame can transiently fail;
            // reuse the previous valid slot if we have one, otherwise return S_OK with null bitmap.
            if (fSlotValid && m_fHasTransferredFrame)
            {
                hr = S_OK;
            }
            else
            {
                LeaveCriticalSection(&m_transferCs);
                return S_OK;
            }
        }
        else
        {
            // Signal producer fence on native video D3D11 + Flush().
            mgr.SignalVideoProducerFence(dstSlot.producerFenceValue);

            // Release any previously acquired active slot before rotating m_activeSlotIndex.
            ReleaseActiveSlotLocked();

            m_activeSlotIndex = static_cast<int>(nextIdx);
            m_fHasTransferredFrame = true;
            m_lastTransferredPts = knownPts;

            EnterCriticalSection(&m_cs);
            m_fFrameDirty = false;
            LeaveCriticalSection(&m_cs);
        }
    }

    if (m_activeSlotIndex >= 0 &&
        m_activeSlotIndex < static_cast<int>(kFrameRingSize) &&
        m_slots[m_activeSlotIndex].pBitmap != nullptr)
    {
        FrameRingSlot &activeSlot = m_slots[m_activeSlotIndex];
        if (!activeSlot.fAcquired)
        {
            ComPtr<ID3D11On12Device> sp11On12 = mgr.GetD3D11On12Device();
            if (!sp11On12 || !activeSlot.spWrapped11On12Tex)
            {
                LeaveCriticalSection(&m_transferCs);
                return E_UNEXPECTED;
            }

            // Pure GPU-side wait on WPF's D3D12 command queue for native D3D11 TransferVideoFrame completion.
            mgr.WaitVideoProducerFenceOnD3D12(activeSlot.producerFenceValue);

            ID3D11Resource *pRes = activeSlot.spWrapped11On12Tex.Get();
            sp11On12->AcquireWrappedResources(&pRes, 1);
            activeSlot.fAcquired = true;
        }

        activeSlot.pBitmap->AddRef();
        *ppWICBitmapSource = static_cast<IWGXBitmapSource *>(activeSlot.pBitmap);
    }

    LeaveCriticalSection(&m_transferCs);
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::EndRender()
{
    // DrawVideo() flushes D2D before calling EndRender(), so we can immediately release the
    // D3D11On12 wrapped resource back to COMMON and signal the consumer fence here — ensuring
    // clean resource lifetimes across HwndRenderTarget, RenderTargetBitmap, and VisualBrush.
    EnterCriticalSection(&m_transferCs);
    ReleaseActiveSlotLocked();
    LeaveCriticalSection(&m_transferCs);
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::EndComposition(__in CMilSlaveVideo *pCaller)
{
    UNREFERENCED_PARAMETER(pCaller);

    EnterCriticalSection(&m_transferCs);
    ReleaseActiveSlotLocked();
    LeaveCriticalSection(&m_transferCs);
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::GetContentRectF(__out MilPointAndSizeF *prcContent)
{
    if (!prcContent)
    {
        return E_INVALIDARG;
    }

    ComPtr<IMFMediaEngineEx> spEngine;
    UINT natW = 0, natH = 0;
    EnterCriticalSection(&m_cs);
    natW = m_naturalWidth;
    natH = m_naturalHeight;
    if (natW == 0)
    {
        spEngine = m_spMediaEngine;
    }
    LeaveCriticalSection(&m_cs);

    if (natW == 0 && spEngine)
    {
        RefreshMetadataFromEngine(spEngine.Get());
        EnterCriticalSection(&m_cs);
        natW = m_naturalWidth;
        natH = m_naturalHeight;
        LeaveCriticalSection(&m_cs);
    }

    prcContent->X = 0.0f;
    prcContent->Y = 0.0f;
    prcContent->Width = static_cast<FLOAT>(natW);
    prcContent->Height = static_cast<FLOAT>(natH);
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::GetContentRect(__out MilPointAndSizeL *prcContent)
{
    if (!prcContent)
    {
        return E_INVALIDARG;
    }

    ComPtr<IMFMediaEngineEx> spEngine;
    UINT natW = 0, natH = 0;
    EnterCriticalSection(&m_cs);
    natW = m_naturalWidth;
    natH = m_naturalHeight;
    if (natW == 0)
    {
        spEngine = m_spMediaEngine;
    }
    LeaveCriticalSection(&m_cs);

    if (natW == 0 && spEngine)
    {
        RefreshMetadataFromEngine(spEngine.Get());
        EnterCriticalSection(&m_cs);
        natW = m_naturalWidth;
        natH = m_naturalHeight;
        LeaveCriticalSection(&m_cs);
    }

    prcContent->X = 0;
    prcContent->Y = 0;
    prcContent->Width = static_cast<INT>(natW);
    prcContent->Height = static_cast<INT>(natH);
    return S_OK;
}

// ============================================================================
// ID3D12MediaEngineSurfaceRenderer (Zero-Copy Direct Composition Mode)
// ============================================================================

STDMETHODIMP CD3D12MediaEnginePlayer::GetNaturalVideoDimensions(
    __out UINT *pWidth,
    __out UINT *pHeight)
{
    if (!pWidth || !pHeight)
    {
        return E_INVALIDARG;
    }
    ComPtr<IMFMediaEngineEx> spEngine;
    UINT natW = 0, natH = 0;
    EnterCriticalSection(&m_cs);
    natW = m_naturalWidth;
    natH = m_naturalHeight;
    if (natW == 0)
    {
        spEngine = m_spMediaEngine;
    }
    LeaveCriticalSection(&m_cs);

    if (natW == 0 && spEngine)
    {
        RefreshMetadataFromEngine(spEngine.Get());
        EnterCriticalSection(&m_cs);
        natW = m_naturalWidth;
        natH = m_naturalHeight;
        LeaveCriticalSection(&m_cs);
    }
    *pWidth = natW;
    *pHeight = natH;
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::AcquireDirectCompositionSurface(
    UINT destWidth,
    UINT destHeight,
    __out UINT64 *pPlayerId,
    __out UINT64 *pSurfaceVersion,
    __out UINT *pNaturalWidth,
    __out UINT *pNaturalHeight)
{
    if (!pPlayerId || !pSurfaceVersion || !pNaturalWidth || !pNaturalHeight)
    {
        return E_INVALIDARG;
    }
    *pPlayerId = 0;
    *pSurfaceVersion = 0;
    *pNaturalWidth = 0;
    *pNaturalHeight = 0;

    if (!IsDirectCompositionMediaEnabled())
    {
        return S_FALSE;
    }

    ComPtr<IMFMediaEngineEx> spEngine;
    bool fHasVideo = false;
    UINT natW = 0, natH = 0;
    bool fDcompEnabled = false;
    bool fHasHandle = false;
    UINT prevDestW = 0, prevDestH = 0;
    UINT64 playerId = 0;
    UINT64 surfaceVersion = 0;

    EnterCriticalSection(&m_cs);
    spEngine = m_spMediaEngine;
    fHasVideo = m_fHasVideo;
    natW = m_naturalWidth;
    natH = m_naturalHeight;
    fDcompEnabled = m_fDcompModeEnabled;
    fHasHandle = (m_hDcompSwapChain != nullptr);
    prevDestW = m_dcompDestWidth;
    prevDestH = m_dcompDestHeight;
    playerId = m_playerId;
    surfaceVersion = m_dcompSurfaceVersion;
    LeaveCriticalSection(&m_cs);

    if (spEngine && (!fHasVideo || natW == 0 || natH == 0))
    {
        RefreshMetadataFromEngine(spEngine.Get());
        EnterCriticalSection(&m_cs);
        fHasVideo = m_fHasVideo;
        natW = m_naturalWidth;
        natH = m_naturalHeight;
        LeaveCriticalSection(&m_cs);
    }

    if (!spEngine || !fHasVideo || natW == 0 || natH == 0)
    {
        return S_FALSE;
    }

    UINT clampedW = (destWidth == 0) ? natW : ((destWidth > 16384u) ? 16384u : destWidth);
    UINT clampedH = (destHeight == 0) ? natH : ((destHeight > 16384u) ? 16384u : destHeight);

    // 1. Enable windowless Direct Composition swapchain mode lazily on first promotion.
    if (!fDcompEnabled)
    {
        HRESULT hr = spEngine->EnableWindowlessSwapchainMode(TRUE);
        if (FAILED(hr))
        {
            return S_FALSE;
        }
        EnterCriticalSection(&m_cs);
        if (m_spMediaEngine.Get() == spEngine.Get())
        {
            m_fDcompModeEnabled = true;
        }
        LeaveCriticalSection(&m_cs);
    }

    // 2. Size / update the Direct Composition swapchain when first bound or resized.
    if (!fHasHandle || clampedW != prevDestW || clampedH != prevDestH)
    {
        RECT rcDest = { 0, 0, static_cast<LONG>(clampedW), static_cast<LONG>(clampedH) };
        MFARGB bgColor = { 0, 0, 0, 255 };
        HRESULT hr = spEngine->UpdateVideoStream(nullptr, &rcDest, &bgColor);
        if (FAILED(hr))
        {
            return S_FALSE;
        }

        EnterCriticalSection(&m_cs);
        if (m_spMediaEngine.Get() == spEngine.Get())
        {
            m_dcompDestWidth = clampedW;
            m_dcompDestHeight = clampedH;
        }
        LeaveCriticalSection(&m_cs);
    }

    // 3. Query and cache the Direct Composition swapchain handle once per media load.
    if (!fHasHandle)
    {
        HANDLE hSwapChain = nullptr;
        HRESULT hr = spEngine->GetVideoSwapchainHandle(&hSwapChain);
        if (FAILED(hr) || !hSwapChain)
        {
            return S_FALSE;
        }

        EnterCriticalSection(&m_cs);
        if (m_spMediaEngine.Get() == spEngine.Get())
        {
            ReleaseDcompHandleLocked();
            m_hDcompSwapChain = hSwapChain;
            ++m_dcompSurfaceVersion;
            surfaceVersion = m_dcompSurfaceVersion;
        }
        else
        {
            CloseHandle(hSwapChain);
            LeaveCriticalSection(&m_cs);
            return S_FALSE;
        }
        LeaveCriticalSection(&m_cs);
    }

    *pPlayerId = playerId;
    *pSurfaceVersion = surfaceVersion;
    *pNaturalWidth = natW;
    *pNaturalHeight = natH;
    return S_OK;
}

STDMETHODIMP CD3D12MediaEnginePlayer::DuplicateDirectCompositionSurfaceHandle(
    __out HANDLE *phSurface)
{
    if (!phSurface)
    {
        return E_INVALIDARG;
    }
    *phSurface = nullptr;

    EnterCriticalSection(&m_cs);
    if (!m_hDcompSwapChain)
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    HANDLE hDup = nullptr;
    BOOL ok = DuplicateHandle(
        GetCurrentProcess(),
        m_hDcompSwapChain,
        GetCurrentProcess(),
        &hDup,
        0,
        FALSE,
        DUPLICATE_SAME_ACCESS);
    LeaveCriticalSection(&m_cs);

    if (!ok || !hDup)
    {
        return HRESULT_FROM_WIN32(GetLastError());
    }

    *phSurface = hDup;
    return S_OK;
}

// ============================================================================
// MF Event Dispatch & Shared Frame Server Pump
// ============================================================================

void CD3D12MediaEnginePlayer::OnMediaEngineEvent(DWORD event, DWORD_PTR param1, DWORD param2)
{
    UNREFERENCED_PARAMETER(param1);

    ComPtr<IMFMediaEngineEx> spEngine;
    bool fRaiseOpened = false;
    bool fRaisePrerolled = false;
    bool fRaiseEnded = false;
    bool fRaiseBufferingStarted = false;
    bool fRaiseBufferingEnded = false;
    bool fRaiseFailed = false;
    HRESULT failureHr = S_OK;
    bool fNotifyComposition = false;
    bool fInvalidateSampleTime = false;
    bool fApplyPendingSeek = false;
    LONGLONG pendingPos = 0;
    bool fApplyPendingPlay = false;
    double desiredRate = 0.0;
    bool fWakePump = false;
    bool fRefreshMetadata = false;

    EnterCriticalSection(&m_cs);
    if (m_fShutdown || !m_spMediaEngine)
    {
        LeaveCriticalSection(&m_cs);
        return;
    }
    spEngine = m_spMediaEngine;

    switch (event)
    {
    case MF_MEDIA_ENGINE_EVENT_LOADEDMETADATA:
        m_fMetadataLoaded = true;
        fRefreshMetadata = true;
        if (m_hasPendingPosition)
        {
            fApplyPendingSeek = true;
            pendingPos = m_pendingPosition100ns;
            m_hasPendingPosition = false;
        }
        if (m_desiredRate != 0.0)
        {
            fApplyPendingPlay = true;
            desiredRate = m_desiredRate;
        }
        break;

    case MF_MEDIA_ENGINE_EVENT_LOADEDDATA:
    case MF_MEDIA_ENGINE_EVENT_CANPLAY:
    case MF_MEDIA_ENGINE_EVENT_FIRSTFRAMEREADY:
        m_fMetadataLoaded = true;
        fRefreshMetadata = true;
        m_fFrameDirty = true;
        fInvalidateSampleTime = true;
        fNotifyComposition = true;
        if (m_hasPendingPosition)
        {
            fApplyPendingSeek = true;
            pendingPos = m_pendingPosition100ns;
            m_hasPendingPosition = false;
        }
        if (m_desiredRate != 0.0)
        {
            fApplyPendingPlay = true;
            desiredRate = m_desiredRate;
        }
        if (!m_fOpenedEventSent)
        {
            m_fOpenedEventSent = true;
            fRaiseOpened = true;
        }
        if (!m_fPrerolledEventSent)
        {
            m_fPrerolledEventSent = true;
            fRaisePrerolled = true;
        }
        break;

    case MF_MEDIA_ENGINE_EVENT_PLAYING:
        if (m_fIsBuffering)
        {
            m_fIsBuffering = false;
            fRaiseBufferingEnded = true;
        }
        fNotifyComposition = true;
        if (m_desiredRate != 0.0 &&
            m_lastFrameServerTickMs.load(std::memory_order_relaxed) != 0)
        {
            m_lastFrameServerTickMs.store(GetTickCount64(), std::memory_order_relaxed);
            fWakePump = true;
        }
        break;

    case MF_MEDIA_ENGINE_EVENT_WAITING:
        if (!m_fIsBuffering)
        {
            m_fIsBuffering = true;
            fRaiseBufferingStarted = true;
        }
        break;

    case MF_MEDIA_ENGINE_EVENT_CANPLAYTHROUGH:
        if (m_fIsBuffering)
        {
            m_fIsBuffering = false;
            fRaiseBufferingEnded = true;
        }
        break;

    case MF_MEDIA_ENGINE_EVENT_SEEKED:
        m_fFrameDirty = true;
        m_lastKnownPts = -1;
        fInvalidateSampleTime = true;
        fNotifyComposition = true;
        break;

    case MF_MEDIA_ENGINE_EVENT_FORMATCHANGE:
        fRefreshMetadata = true;
        m_fFrameDirty = true;
        fInvalidateSampleTime = true;
        fNotifyComposition = true;
        break;

    case MF_MEDIA_ENGINE_EVENT_ENDED:
        if (!m_fEndedEventSent)
        {
            m_fEndedEventSent = true;
            fRaiseEnded = true;
        }
        break;

    case MF_MEDIA_ENGINE_EVENT_ERROR:
        fRaiseFailed = true;
        failureHr = static_cast<HRESULT>(param2);
        if (SUCCEEDED(failureHr))
        {
            failureHr = MF_E_UNSUPPORTED_BYTESTREAM_TYPE;
        }
        break;

    default:
        break;
    }
    LeaveCriticalSection(&m_cs);

    // Apply metadata refresh, deferred seek/play & dispatch notifications strictly outside m_cs.
    if (spEngine)
    {
        if (fRefreshMetadata)
        {
            RefreshMetadataFromEngine(spEngine.Get());
        }
        if (fApplyPendingSeek)
        {
            spEngine->SetCurrentTime(static_cast<double>(pendingPos) / kTicksPerSecond);
        }
        if (fApplyPendingPlay)
        {
            spEngine->SetDefaultPlaybackRate(desiredRate);
            spEngine->SetPlaybackRate(desiredRate);
            if (spEngine->IsPaused() != FALSE)
            {
                spEngine->Play();
            }
        }
        if (event == MF_MEDIA_ENGINE_EVENT_SEEKED)
        {
            LONGLONG pts = -1;
            if (spEngine->OnVideoStreamTick(&pts) == S_OK && pts >= 0)
            {
                EnterCriticalSection(&m_cs);
                m_lastKnownPts = pts;
                m_fFrameDirty = true;
                LeaveCriticalSection(&m_cs);
            }
        }
    }

    if (fWakePump)
    {
        m_fPumpRegistered.store(true, std::memory_order_relaxed);
        CD3D12MediaFramePump::GetInstance().Register(this);
    }

    if (fInvalidateSampleTime)
    {
        AvMediaInstanceInvalidateSampleTime(m_pMediaInstance);
    }
    if (fNotifyComposition)
    {
        AvMediaInstanceNotifyComposition(m_pMediaInstance);
    }

    if (fRaiseOpened)
    {
        AvMediaInstanceRaiseEvent(m_pMediaInstance, AVMediaOpened, S_OK);
    }
    if (fRaisePrerolled)
    {
        AvMediaInstanceRaiseEvent(m_pMediaInstance, AVMediaPrerolled, S_OK);
    }
    if (fRaiseBufferingStarted)
    {
        AvMediaInstanceRaiseEvent(m_pMediaInstance, AVMediaBufferingStarted, S_OK);
    }
    if (fRaiseBufferingEnded)
    {
        AvMediaInstanceRaiseEvent(m_pMediaInstance, AVMediaBufferingEnded, S_OK);
    }
    if (fRaiseEnded)
    {
        AvMediaInstanceRaiseEvent(m_pMediaInstance, AVMediaEnded, S_OK);
    }
    if (fRaiseFailed)
    {
        AvMediaInstanceRaiseEvent(m_pMediaInstance, AVMediaFailed, failureHr);
    }
}

bool CD3D12MediaEnginePlayer::PollFrameServerTick()
{
    ULONGLONG lastFs = m_lastFrameServerTickMs.load(std::memory_order_relaxed);
    if (lastFs == 0 || (GetTickCount64() - lastFs) > kFrameServerIdleTimeoutMs)
    {
        m_fPumpRegistered.store(false, std::memory_order_relaxed);
        return false;
    }

    ComPtr<IMFMediaEngineEx> spEngine;
    bool fPlaying = false;

    EnterCriticalSection(&m_cs);
    if (!m_fShutdown && m_spMediaEngine && m_fHasVideo && m_desiredRate != 0.0 && !m_fEndedEventSent)
    {
        spEngine = m_spMediaEngine;
        fPlaying = true;
    }
    LeaveCriticalSection(&m_cs);

    if (!fPlaying || !spEngine)
    {
        m_fPumpRegistered.store(false, std::memory_order_relaxed);
        return false;
    }

    LONGLONG pts = -1;
    if (spEngine->OnVideoStreamTick(&pts) == S_OK && pts >= 0)
    {
        bool fChanged = false;
        EnterCriticalSection(&m_cs);
        if (pts != m_lastKnownPts)
        {
            m_lastKnownPts = pts;
            m_fFrameDirty = true;
            fChanged = true;
        }
        LeaveCriticalSection(&m_cs);

        if (fChanged)
        {
            AvMediaInstanceNotifyComposition(m_pMediaInstance);
        }
    }

    return true;
}

// ============================================================================
// Factory / Shutdown entry points declared in D3D12Backend.h
// ============================================================================

HRESULT D3D12CreateMediaEnginePlayer(
    __in MediaInstance *pMediaInstance,
    __in bool canOpenAnyMedia,
    __deref_out IMILMedia **ppMedia)
{
    return CD3D12MediaEnginePlayer::Create(pMediaInstance, canOpenAnyMedia, ppMedia);
}

void D3D12ShutdownMediaEngine()
{
    CD3D12MediaFramePump::GetInstance().Shutdown();
}
