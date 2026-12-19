// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12DeviceManager.h"
#include "D3D12SurfaceSharing.h"
#include "D3D12ShaderEffectPipeline.h"
#include "D3D12Mesh3DPipeline.h"

using Microsoft::WRL::ComPtr;

CD3D12DeviceManager &CD3D12DeviceManager::GetInstance()
{
    static CD3D12DeviceManager s_instance;
    return s_instance;
}

CD3D12DeviceManager::CD3D12DeviceManager()
    : m_fInitialized(false)
    , m_fIsWarp(false)
    , m_backend(WpfRenderBackend::D3D12)
    , m_ulDisplayUniqueness(1)
    , m_adapterLuid{}
    , m_fenceValue(0)
    , m_hFenceEvent(nullptr)
    , m_wucThreadId(0)
    , m_fMfStarted(false)
    , m_videoDxgiResetToken(0)
    , m_videoProdFenceValue(0)
    , m_videoConsFenceValue(0)
{
    InitializeCriticalSection(&m_cs);
    InitializeCriticalSection(&m_wucCs);
    InitializeCriticalSection(&m_videoCs);
}

CD3D12DeviceManager::~CD3D12DeviceManager()
{
    // Avoid GPU waits or cross-thread WinRT teardown under OS loader lock during process exit.
    if (m_hFenceEvent)
    {
        CloseHandle(m_hFenceEvent);
        m_hFenceEvent = nullptr;
    }
    DeleteCriticalSection(&m_videoCs);
    DeleteCriticalSection(&m_wucCs);
    DeleteCriticalSection(&m_cs);
}

bool CD3D12DeviceManager::IsInitialized() const
{
    EnterCriticalSection(&m_cs);
    bool initialized = m_fInitialized;
    LeaveCriticalSection(&m_cs);
    return initialized;
}

LUID CD3D12DeviceManager::GetAdapterLuid() const
{
    EnterCriticalSection(&m_cs);
    LUID luid = m_adapterLuid;
    LeaveCriticalSection(&m_cs);
    return luid;
}

INT64 CD3D12DeviceManager::GetAdapterLuidInt64() const
{
    LUID luid = GetAdapterLuid();
    return (static_cast<INT64>(luid.HighPart) << 32) | static_cast<UINT32>(luid.LowPart);
}

HRESULT CD3D12DeviceManager::EnsureInitialized(WpfRenderBackend backend)
{
    EnterCriticalSection(&m_cs);

    HRESULT hr = S_OK;
    if (!m_fInitialized)
    {
        hr = InitializeLocked(backend);
    }
    else if (m_backend != backend)
    {
        ReleaseDeviceObjectsLocked();
        hr = InitializeLocked(backend);
    }
    else if (m_spD3D12Device && FAILED(m_spD3D12Device->GetDeviceRemovedReason()))
    {
        ReleaseDeviceObjectsLocked();
        hr = InitializeLocked(backend);
    }

    LeaveCriticalSection(&m_cs);
    return hr;
}

HRESULT CD3D12DeviceManager::InitializeLocked(WpfRenderBackend backend)
{
    HRESULT hr = S_OK;

    ReleaseDeviceObjectsLocked();

    m_backend = backend;
    m_fIsWarp = false;

    // 1. Create DXGI 1.4+ factory
    hr = CreateDXGIFactory2(0, IID_PPV_ARGS(&m_spDxgiFactory));
    if (FAILED(hr))
    {
        return hr;
    }

    // 2. Select adapter and create WPF-owned ID3D12Device
    ComPtr<IDXGIAdapter1> spSelectedAdapter;
    bool forceWarp = (backend == WpfRenderBackend::D3D12Warp);

    if (!forceWarp)
    {
        ComPtr<IDXGIFactory6> spFactory6;
        if (SUCCEEDED(m_spDxgiFactory.As(&spFactory6)))
        {
            for (UINT i = 0; ; ++i)
            {
                ComPtr<IDXGIAdapter1> spCandidate;
                // Use UNSPECIFIED so DXGI selects the primary display/DWM adapter (avoiding
                // waking a discrete GPU on hybrid laptops) while honoring OS per-app Graphics Settings.
                if (FAILED(spFactory6->EnumAdapterByGpuPreference(
                        i,
                        DXGI_GPU_PREFERENCE_UNSPECIFIED,
                        IID_PPV_ARGS(&spCandidate))))
                {
                    break;
                }

                DXGI_ADAPTER_DESC1 desc = {};
                if (SUCCEEDED(spCandidate->GetDesc1(&desc)) &&
                    (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) == 0)
                {
                    if (SUCCEEDED(D3D12CreateDevice(
                            spCandidate.Get(),
                            D3D_FEATURE_LEVEL_11_0,
                            IID_PPV_ARGS(&m_spD3D12Device))))
                    {
                        spSelectedAdapter = spCandidate;
                        break;
                    }
                }
            }
        }
        else
        {
            for (UINT i = 0; ; ++i)
            {
                ComPtr<IDXGIAdapter1> spCandidate;
                if (FAILED(m_spDxgiFactory->EnumAdapters1(i, &spCandidate)))
                {
                    break;
                }

                DXGI_ADAPTER_DESC1 desc = {};
                if (SUCCEEDED(spCandidate->GetDesc1(&desc)) &&
                    (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) == 0)
                {
                    if (SUCCEEDED(D3D12CreateDevice(
                            spCandidate.Get(),
                            D3D_FEATURE_LEVEL_11_0,
                            IID_PPV_ARGS(&m_spD3D12Device))))
                    {
                        spSelectedAdapter = spCandidate;
                        break;
                    }
                }
            }
        }
    }

    // Fallback to OS WARP12 software adapter (unified GPU/CPU path)
    if (!m_spD3D12Device)
    {
        ComPtr<IDXGIAdapter> spWarpAdapter;
        hr = m_spDxgiFactory->EnumWarpAdapter(IID_PPV_ARGS(&spWarpAdapter));
        if (FAILED(hr))
        {
            ReleaseDeviceObjectsLocked();
            return hr;
        }

        hr = D3D12CreateDevice(
            spWarpAdapter.Get(),
            D3D_FEATURE_LEVEL_11_0,
            IID_PPV_ARGS(&m_spD3D12Device));
        if (FAILED(hr))
        {
            ReleaseDeviceObjectsLocked();
            return hr;
        }

        m_fIsWarp = true;
    }

    m_adapterLuid = m_spD3D12Device->GetAdapterLuid();

    // 3. Create primary DIRECT command queue
    D3D12_COMMAND_QUEUE_DESC queueDesc = {};
    queueDesc.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
    queueDesc.Priority = D3D12_COMMAND_QUEUE_PRIORITY_NORMAL;
    queueDesc.Flags = D3D12_COMMAND_QUEUE_FLAG_NONE;
    queueDesc.NodeMask = 0;

    hr = m_spD3D12Device->CreateCommandQueue(&queueDesc, IID_PPV_ARGS(&m_spCommandQueue));
    if (FAILED(hr))
    {
        ReleaseDeviceObjectsLocked();
        return hr;
    }

    // 4. Create fence for synchronization and clean shutdown
    hr = m_spD3D12Device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&m_spFence));
    if (FAILED(hr))
    {
        ReleaseDeviceObjectsLocked();
        return hr;
    }

    m_fenceValue = 0;
    m_hFenceEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    if (!m_hFenceEvent)
    {
        hr = HRESULT_FROM_WIN32(GetLastError());
        ReleaseDeviceObjectsLocked();
        return hr;
    }

    // 5. Create D3D11On12 bridge device on top of the WPF-owned D3D12 device and queue
    IUnknown *pQueues[] = { m_spCommandQueue.Get() };
    D3D_FEATURE_LEVEL requestedLevels[] = { D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0 };
    UINT d3d11Flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
    {
        wchar_t debugEnv[16] = {};
        if (GetEnvironmentVariableW(L"DOTNET_WPF_D3D12_DEBUG", debugEnv, ARRAYSIZE(debugEnv)) > 0 &&
            debugEnv[0] != L'0')
        {
            d3d11Flags |= D3D11_CREATE_DEVICE_DEBUG;
        }
    }

    hr = D3D11On12CreateDevice(
        m_spD3D12Device.Get(),
        d3d11Flags,
        requestedLevels,
        ARRAYSIZE(requestedLevels),
        pQueues,
        1,
        0,
        &m_spD3D11Device,
        &m_spD3D11Context,
        nullptr);
    if (FAILED(hr) && (d3d11Flags & D3D11_CREATE_DEVICE_DEBUG) != 0)
    {
        d3d11Flags &= ~D3D11_CREATE_DEVICE_DEBUG;
        hr = D3D11On12CreateDevice(
            m_spD3D12Device.Get(),
            d3d11Flags,
            requestedLevels,
            ARRAYSIZE(requestedLevels),
            pQueues,
            1,
            0,
            &m_spD3D11Device,
            &m_spD3D11Context,
            nullptr);
    }
    if (FAILED(hr))
    {
        ReleaseDeviceObjectsLocked();
        return hr;
    }

    hr = m_spD3D11Device.As(&m_spD3D11On12Device);
    if (FAILED(hr))
    {
        ReleaseDeviceObjectsLocked();
        return hr;
    }

    // WPF renders HWNDs on the composition thread while RenderTargetBitmap.Render() runs on UI threads;
    // both share this D3D11On12 immediate context through D2D1 and direct staging copies.
    ComPtr<ID3D10Multithread> spMultithread;
    if (SUCCEEDED(m_spD3D11Device.As(&spMultithread)) && spMultithread)
    {
        spMultithread->SetMultithreadProtected(TRUE);
    }

    // 6. Reuse or create multithreaded Direct2D 1.1+ factory and bind D2D device to D3D11On12 DXGI device.
    // Keeping a single shared ID2D1Factory1 lets device-independent geometries cached during
    // UI-thread hit-testing be drawn directly on composition-thread ID2D1DeviceContexts.
    if (!m_spD2DFactory)
    {
        D2D1_FACTORY_OPTIONS d2dOptions = {};
        hr = D2D1CreateFactory(
            D2D1_FACTORY_TYPE_MULTI_THREADED,
            __uuidof(ID2D1Factory1),
            &d2dOptions,
            reinterpret_cast<void **>(m_spD2DFactory.GetAddressOf()));
        if (FAILED(hr))
        {
            ReleaseDeviceObjectsLocked();
            return hr;
        }
    }

    ComPtr<IDXGIDevice> spDxgiDevice;
    hr = m_spD3D11Device.As(&spDxgiDevice);
    if (FAILED(hr))
    {
        ReleaseDeviceObjectsLocked();
        return hr;
    }

    hr = m_spD2DFactory->CreateDevice(spDxgiDevice.Get(), &m_spD2DDevice);
    if (FAILED(hr))
    {
        ReleaseDeviceObjectsLocked();
        return hr;
    }

    // 7. Create shared DirectWrite factory
    hr = DWriteCreateFactory(
        DWRITE_FACTORY_TYPE_SHARED,
        __uuidof(IDWriteFactory),
        reinterpret_cast<IUnknown **>(m_spDWriteFactory.GetAddressOf()));
    if (FAILED(hr))
    {
        ReleaseDeviceObjectsLocked();
        return hr;
    }

    // 8. Create native GPU ShaderEffect translation & execution pipeline
    m_spShaderEffectPipeline = std::make_unique<CD3D12ShaderEffectPipeline>();
    hr = m_spShaderEffectPipeline->Initialize(m_spD3D11Device.Get(), m_spD3D11Context.Get());
    if (FAILED(hr))
    {
        // Non-fatal: ShaderEffects will fall back to ApplyEffectSw if pipeline init fails.
        m_spShaderEffectPipeline.reset();
    }

    // 9. Create native GPU 3D mesh pipeline (D3D11On12 SM 5.0 shaders + VB/IB & texture caches)
    m_spMesh3DPipeline = std::make_unique<CD3D12Mesh3DPipeline>();
    hr = m_spMesh3DPipeline->EnsureInitialized(m_spD3D11Device.Get(), m_spD3D11Context.Get());
    if (FAILED(hr))
    {
        m_spMesh3DPipeline.reset();
    }

    m_fInitialized = true;
    ++m_ulDisplayUniqueness;
    return S_OK;
}

void CD3D12DeviceManager::ReleaseDeviceObjectsLocked()
{
    EnterCriticalSection(&m_videoCs);
    if (m_spVideoD3D11Context)
    {
        m_spVideoD3D11Context->ClearState();
        m_spVideoD3D11Context->Flush();
    }
    m_spVideoConsD12Fence.Reset();
    m_spVideoConsD11Fence.Reset();
    m_spVideoProdD12Fence.Reset();
    m_spVideoProdD11Fence.Reset();
    m_spVideoD3D11Context4.Reset();
    m_spVideoD3D11Device5.Reset();
    m_spVideoDxgiManager.Reset();
    m_spVideoD3D11Context.Reset();
    m_spVideoD3D11Device.Reset();
    m_videoDxgiResetToken = 0;
    m_videoProdFenceValue = 0;
    m_videoConsFenceValue = 0;
    LeaveCriticalSection(&m_videoCs);

    m_solidBrushCache.clear();
    m_gradientStopCache.clear();
    m_d2dContextPool.clear();
    m_rtTexturePool.clear();

    if (m_spMesh3DPipeline)
    {
        m_spMesh3DPipeline->Reset();
        m_spMesh3DPipeline.reset();
    }

    if (m_spShaderEffectPipeline)
    {
        m_spShaderEffectPipeline->ReleaseDeviceResources();
        m_spShaderEffectPipeline.reset();
    }

    if (m_spD3D11Context)
    {
        m_spD3D11Context->ClearState();
        m_spD3D11Context->Flush();
    }

    if (m_spCommandQueue && m_spFence && m_hFenceEvent)
    {
        ++m_fenceValue;
        if (SUCCEEDED(m_spCommandQueue->Signal(m_spFence.Get(), m_fenceValue)))
        {
            WaitForFenceLocked(m_fenceValue, 1000, 1000);
        }
    }

    m_spDWriteFactory.Reset();
    m_spD2DDevice.Reset();
    // Keep m_spD2DFactory alive across device-lost so CD3D12GeometryCache's device-independent
    // ID2D1PathGeometry and ID2D1StrokeStyle objects remain valid.
    m_spD3D11On12Device.Reset();
    m_spD3D11Context.Reset();
    m_spD3D11Device.Reset();
    m_spFence.Reset();
    m_spCommandQueue.Reset();
    m_spD3D12Device.Reset();
    m_spDxgiFactory.Reset();

    if (m_hFenceEvent)
    {
        CloseHandle(m_hFenceEvent);
        m_hFenceEvent = nullptr;
    }

    m_fenceValue = 0;
    m_fInitialized = false;
}

void CD3D12DeviceManager::Shutdown()
{
    // Unblock any GraphicsSurfaceImage producer waits before acquiring m_cs and draining
    // the shared command queue during teardown.
    CD3D12SharedSurfaceSet::OpenAllHatches();

    EnterCriticalSection(&m_cs);
    ReleaseDeviceObjectsLocked();
    m_spD2DFactory.Reset();
    bool fNeedMfShutdown = m_fMfStarted;
    m_fMfStarted = false;
    LeaveCriticalSection(&m_cs);

    if (fNeedMfShutdown)
    {
        MFShutdown();
    }
}

HRESULT CD3D12DeviceManager::CheckDeviceHealth()
{
    EnterCriticalSection(&m_cs);
    HRESULT hr = S_OK;
    if (!m_fInitialized || !m_spD3D12Device)
    {
        hr = DXGI_ERROR_DEVICE_REMOVED;
    }
    else
    {
        hr = m_spD3D12Device->GetDeviceRemovedReason();
    }
    LeaveCriticalSection(&m_cs);
    return hr;
}

HRESULT CD3D12DeviceManager::RecoverFromDeviceLost()
{
    EnterCriticalSection(&m_cs);
    WpfRenderBackend backend = m_backend;
    ReleaseDeviceObjectsLocked();
    HRESULT hr = InitializeLocked(backend);
    LeaveCriticalSection(&m_cs);
    return hr;
}

HRESULT CD3D12DeviceManager::WaitForFenceLocked(
    UINT64 targetFenceValue,
    DWORD initialTimeoutMs,
    DWORD recoveryTimeoutMs)
{
    if (!m_spFence || !m_hFenceEvent)
    {
        return S_OK;
    }

    auto waitUntilComplete = [&](DWORD timeoutMs) -> DWORD
    {
        if (m_spFence->GetCompletedValue() >= targetFenceValue)
        {
            return WAIT_OBJECT_0;
        }

        // Clear any stale signal left by a previously timed-out wait on m_hFenceEvent
        // before re-arming SetEventOnCompletion.
        ResetEvent(m_hFenceEvent);
        HRESULT hrEvent = m_spFence->SetEventOnCompletion(targetFenceValue, m_hFenceEvent);
        if (FAILED(hrEvent))
        {
            return WAIT_FAILED;
        }

        const ULONGLONG deadline = GetTickCount64() + timeoutMs;
        for (;;)
        {
            if (m_spFence->GetCompletedValue() >= targetFenceValue)
            {
                return WAIT_OBJECT_0;
            }

            const ULONGLONG now = GetTickCount64();
            const DWORD remaining = (now < deadline) ? static_cast<DWORD>(deadline - now) : 0;
            DWORD waitResult = WaitForSingleObject(m_hFenceEvent, remaining);
            if (m_spFence->GetCompletedValue() >= targetFenceValue)
            {
                return WAIT_OBJECT_0;
            }
            if (waitResult != WAIT_OBJECT_0)
            {
                return waitResult;
            }
            if (remaining == 0)
            {
                return WAIT_TIMEOUT;
            }
        }
    };

    DWORD result = waitUntilComplete(initialTimeoutMs);
    if (result == WAIT_OBJECT_0)
    {
        return S_OK;
    }

    if (result == WAIT_TIMEOUT)
    {
        // A GraphicsSurfaceImage producer may have stalled or shut down without signaling a
        // producer fence that WPF's shared command queue is waiting on. Unblock all pending
        // producer waits and perform one bounded drain; never block indefinitely.
        CD3D12SharedSurfaceSet::UnblockAllPendingProducerWaits();

        if (m_spD3D12Device)
        {
            HRESULT hrRemoved = m_spD3D12Device->GetDeviceRemovedReason();
            if (FAILED(hrRemoved))
            {
                return hrRemoved;
            }
        }

        result = waitUntilComplete(recoveryTimeoutMs);
        if (result == WAIT_OBJECT_0)
        {
            return S_OK;
        }

        return HRESULT_FROM_WIN32(WAIT_TIMEOUT);
    }

    return E_FAIL;
}

HRESULT CD3D12DeviceManager::FlushAndWaitForGpu()
{
    EnterCriticalSection(&m_cs);

    HRESULT hr = S_OK;
    if (m_spD3D11Context)
    {
        m_spD3D11Context->Flush();
    }

    if (m_spCommandQueue && m_spFence && m_hFenceEvent)
    {
        ++m_fenceValue;
        hr = m_spCommandQueue->Signal(m_spFence.Get(), m_fenceValue);
        if (SUCCEEDED(hr))
        {
            constexpr DWORD c_flushGpuInitialTimeoutMs = 2000;
            constexpr DWORD c_flushGpuRecoveryTimeoutMs = 2000;
            hr = WaitForFenceLocked(
                m_fenceValue,
                c_flushGpuInitialTimeoutMs,
                c_flushGpuRecoveryTimeoutMs);
        }
    }

    LeaveCriticalSection(&m_cs);
    return hr;
}

HRESULT CD3D12DeviceManager::ThrottleInFlightGpuWork(UINT maxInFlight)
{
    ComPtr<ID3D12Fence> spFence;
    UINT64 targetValue = 0;

    EnterCriticalSection(&m_cs);
    HRESULT hr = S_OK;
    if (m_spCommandQueue && m_spFence)
    {
        ++m_fenceValue;
        hr = m_spCommandQueue->Signal(m_spFence.Get(), m_fenceValue);
        if (SUCCEEDED(hr) && m_fenceValue > maxInFlight)
        {
            targetValue = m_fenceValue - maxInFlight;
            spFence = m_spFence;
        }
    }
    LeaveCriticalSection(&m_cs);

    if (SUCCEEDED(hr) && spFence && spFence->GetCompletedValue() < targetValue)
    {
        HANDLE hWait = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (hWait)
        {
            hr = spFence->SetEventOnCompletion(targetValue, hWait);
            if (SUCCEEDED(hr))
            {
                if (WaitForSingleObject(hWait, 5000) == WAIT_TIMEOUT)
                {
                    CD3D12SharedSurfaceSet::UnblockAllPendingProducerWaits();
                }
            }
            CloseHandle(hWait);
        }
    }

    return hr;
}

ComPtr<IDXGIFactory4> CD3D12DeviceManager::GetDxgiFactory() const
{
    EnterCriticalSection(&m_cs);
    ComPtr<IDXGIFactory4> sp = m_spDxgiFactory;
    LeaveCriticalSection(&m_cs);
    return sp;
}

ComPtr<ID3D12Device> CD3D12DeviceManager::GetD3D12Device() const
{
    EnterCriticalSection(&m_cs);
    ComPtr<ID3D12Device> sp = m_spD3D12Device;
    LeaveCriticalSection(&m_cs);
    return sp;
}

ComPtr<ID3D12CommandQueue> CD3D12DeviceManager::GetCommandQueue() const
{
    EnterCriticalSection(&m_cs);
    ComPtr<ID3D12CommandQueue> sp = m_spCommandQueue;
    LeaveCriticalSection(&m_cs);
    return sp;
}

ComPtr<ID3D11Device> CD3D12DeviceManager::GetD3D11Device() const
{
    EnterCriticalSection(&m_cs);
    ComPtr<ID3D11Device> sp = m_spD3D11Device;
    LeaveCriticalSection(&m_cs);
    return sp;
}

ComPtr<ID3D11DeviceContext> CD3D12DeviceManager::GetD3D11Context() const
{
    EnterCriticalSection(&m_cs);
    ComPtr<ID3D11DeviceContext> sp = m_spD3D11Context;
    LeaveCriticalSection(&m_cs);
    return sp;
}

ComPtr<ID3D11On12Device> CD3D12DeviceManager::GetD3D11On12Device() const
{
    EnterCriticalSection(&m_cs);
    ComPtr<ID3D11On12Device> sp = m_spD3D11On12Device;
    LeaveCriticalSection(&m_cs);
    return sp;
}

ComPtr<ID2D1Factory1> CD3D12DeviceManager::GetD2DFactory() const
{
    EnterCriticalSection(&m_cs);
    ComPtr<ID2D1Factory1> sp = m_spD2DFactory;
    LeaveCriticalSection(&m_cs);
    return sp;
}

ComPtr<ID2D1Factory1> CD3D12DeviceManager::GetOrCreateD2DFactory()
{
    EnterCriticalSection(&m_cs);
    if (!m_spD2DFactory)
    {
        D2D1_FACTORY_OPTIONS d2dOptions = {};
        D2D1CreateFactory(
            D2D1_FACTORY_TYPE_MULTI_THREADED,
            __uuidof(ID2D1Factory1),
            &d2dOptions,
            reinterpret_cast<void **>(m_spD2DFactory.GetAddressOf()));
    }
    ComPtr<ID2D1Factory1> sp = m_spD2DFactory;
    LeaveCriticalSection(&m_cs);
    return sp;
}

ComPtr<ID2D1Device> CD3D12DeviceManager::GetD2DDevice() const
{
    EnterCriticalSection(&m_cs);
    ComPtr<ID2D1Device> sp = m_spD2DDevice;
    LeaveCriticalSection(&m_cs);
    return sp;
}

ComPtr<IDWriteFactory> CD3D12DeviceManager::GetDWriteFactory() const
{
    EnterCriticalSection(&m_cs);
    ComPtr<IDWriteFactory> sp = m_spDWriteFactory;
    LeaveCriticalSection(&m_cs);
    return sp;
}

CD3D12ShaderEffectPipeline *CD3D12DeviceManager::GetShaderEffectPipeline()
{
    EnterCriticalSection(&m_cs);
    CD3D12ShaderEffectPipeline *p = m_spShaderEffectPipeline.get();
    LeaveCriticalSection(&m_cs);
    return p;
}

CD3D12Mesh3DPipeline *CD3D12DeviceManager::GetMesh3DPipeline()
{
    EnterCriticalSection(&m_cs);
    CD3D12Mesh3DPipeline *p = m_spMesh3DPipeline.get();
    LeaveCriticalSection(&m_cs);
    return p;
}

HRESULT CD3D12DeviceManager::CreateD2DDeviceContext(ComPtr<ID2D1DeviceContext> &spContext)
{
    ComPtr<ID2D1Device> spD2DDevice = GetD2DDevice();
    if (!spD2DDevice)
    {
        return E_UNEXPECTED;
    }

    return spD2DDevice->CreateDeviceContext(D2D1_DEVICE_CONTEXT_OPTIONS_NONE, &spContext);
}

HRESULT CD3D12DeviceManager::AcquireD2DDeviceContext(
    ComPtr<ID2D1DeviceContext> &spContext,
    ULONG &outGeneration)
{
    spContext.Reset();
    outGeneration = 0;
    ComPtr<ID2D1Device> spD2DDevice;

    EnterCriticalSection(&m_cs);
    outGeneration = m_ulDisplayUniqueness;
    if (!m_d2dContextPool.empty())
    {
        spContext = std::move(m_d2dContextPool.back());
        m_d2dContextPool.pop_back();
        LeaveCriticalSection(&m_cs);
        return S_OK;
    }
    spD2DDevice = m_spD2DDevice;
    LeaveCriticalSection(&m_cs);

    if (!spD2DDevice)
    {
        outGeneration = 0;
        return E_UNEXPECTED;
    }

    return spD2DDevice->CreateDeviceContext(D2D1_DEVICE_CONTEXT_OPTIONS_NONE, &spContext);
}

void CD3D12DeviceManager::ReleaseD2DDeviceContext(
    ULONG generation,
    ComPtr<ID2D1DeviceContext> &&spContext)
{
    if (!spContext)
    {
        return;
    }

    spContext->SetTarget(nullptr);
    spContext->SetTransform(D2D1::Matrix3x2F::Identity());

    EnterCriticalSection(&m_cs);
    constexpr size_t kMaxPooledContexts = 16;
    if (m_fInitialized &&
        generation != 0 &&
        generation == m_ulDisplayUniqueness &&
        m_d2dContextPool.size() < kMaxPooledContexts)
    {
        m_d2dContextPool.push_back(std::move(spContext));
    }
    LeaveCriticalSection(&m_cs);
}

HRESULT CD3D12DeviceManager::AcquireRenderTargetTexture(
    UINT width,
    UINT height,
    ComPtr<ID3D11Texture2D> &spTexture,
    ULONG &outGeneration)
{
    spTexture.Reset();
    outGeneration = 0;
    ComPtr<ID3D11Device> spD3D11;

    EnterCriticalSection(&m_cs);
    outGeneration = m_ulDisplayUniqueness;
    for (size_t i = m_rtTexturePool.size(); i > 0; --i)
    {
        PooledRTTexture &entry = m_rtTexturePool[i - 1];
        if (entry.width == width && entry.height == height && entry.spTexture)
        {
            // Only check out textures with refcount == 1 (no queued D2D ID2D1Bitmap1 or SRV still references it).
            ID3D11Texture2D *pRaw = entry.spTexture.Get();
            pRaw->AddRef();
            const ULONG rc = pRaw->Release();
            if (rc == 1)
            {
                spTexture = std::move(entry.spTexture);
                m_rtTexturePool.erase(m_rtTexturePool.begin() + static_cast<ptrdiff_t>(i - 1));
                LeaveCriticalSection(&m_cs);
                return S_OK;
            }
        }
    }
    spD3D11 = m_spD3D11Device;
    LeaveCriticalSection(&m_cs);

    if (!spD3D11)
    {
        outGeneration = 0;
        return E_UNEXPECTED;
    }

    D3D11_TEXTURE2D_DESC texDesc = {};
    texDesc.Width = width;
    texDesc.Height = height;
    texDesc.MipLevels = 1;
    texDesc.ArraySize = 1;
    texDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    texDesc.SampleDesc.Count = 1;
    texDesc.SampleDesc.Quality = 0;
    texDesc.Usage = D3D11_USAGE_DEFAULT;
    texDesc.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
    texDesc.CPUAccessFlags = 0;
    texDesc.MiscFlags = 0;

    return spD3D11->CreateTexture2D(&texDesc, nullptr, &spTexture);
}

void CD3D12DeviceManager::ReturnRenderTargetTexture(
    ULONG generation,
    UINT width,
    UINT height,
    ComPtr<ID3D11Texture2D> &&spTexture)
{
    if (!spTexture || width == 0 || height == 0)
    {
        return;
    }

    EnterCriticalSection(&m_cs);
    if (m_fInitialized &&
        generation != 0 &&
        generation == m_ulDisplayUniqueness)
    {
        constexpr size_t kMaxPooledTextures = 64;
        if (m_rtTexturePool.size() >= kMaxPooledTextures)
        {
            // Prefer evicting the oldest idle texture (refcount == 1), otherwise oldest entry.
            size_t evictIdx = 0;
            for (size_t i = 0; i < m_rtTexturePool.size(); ++i)
            {
                ID3D11Texture2D *pRaw = m_rtTexturePool[i].spTexture.Get();
                if (pRaw)
                {
                    pRaw->AddRef();
                    const ULONG rc = pRaw->Release();
                    if (rc == 1)
                    {
                        evictIdx = i;
                        break;
                    }
                }
            }
            m_rtTexturePool.erase(m_rtTexturePool.begin() + static_cast<ptrdiff_t>(evictIdx));
        }

        m_rtTexturePool.push_back({ width, height, std::move(spTexture) });
    }
    LeaveCriticalSection(&m_cs);
}

HRESULT CD3D12DeviceManager::GetOrCreateGradientStopCollection(
    ID2D1DeviceContext *pContext,
    ULONG ulGeneration,
    uint64_t hash,
    bool isLinearGamma,
    D2D1_EXTEND_MODE extendMode,
    const D2D1_GRADIENT_STOP *pStops,
    UINT uStopCount,
    ComPtr<ID2D1GradientStopCollection> &spOutStops)
{
    spOutStops.Reset();
    if (!pContext || !pStops || uStopCount == 0)
    {
        return E_INVALIDARG;
    }

    EnterCriticalSection(&m_cs);
    if (m_fInitialized && ulGeneration != 0 && ulGeneration == m_ulDisplayUniqueness)
    {
        auto range = m_gradientStopCache.equal_range(hash);
        for (auto it = range.first; it != range.second; ++it)
        {
            const CachedGradientStopEntry &e = it->second;
            if (e.isLinearGamma == isLinearGamma &&
                e.extendMode == extendMode &&
                e.stops.size() == uStopCount &&
                memcmp(e.stops.data(), pStops, uStopCount * sizeof(D2D1_GRADIENT_STOP)) == 0)
            {
                spOutStops = e.spStops;
                LeaveCriticalSection(&m_cs);
                return S_OK;
            }
        }
    }
    LeaveCriticalSection(&m_cs);

    ComPtr<ID2D1GradientStopCollection> spStops;
    HRESULT hr = pContext->CreateGradientStopCollection(
        pStops,
        uStopCount,
        isLinearGamma ? D2D1_GAMMA_1_0 : D2D1_GAMMA_2_2,
        extendMode,
        &spStops);
    if (FAILED(hr))
    {
        return hr;
    }

    EnterCriticalSection(&m_cs);
    if (m_fInitialized && ulGeneration != 0 && ulGeneration == m_ulDisplayUniqueness)
    {
        // Re-check in case another thread populated the same entry concurrently
        auto range = m_gradientStopCache.equal_range(hash);
        bool fFound = false;
        for (auto it = range.first; it != range.second; ++it)
        {
            const CachedGradientStopEntry &e = it->second;
            if (e.isLinearGamma == isLinearGamma &&
                e.extendMode == extendMode &&
                e.stops.size() == uStopCount &&
                memcmp(e.stops.data(), pStops, uStopCount * sizeof(D2D1_GRADIENT_STOP)) == 0)
            {
                spOutStops = e.spStops;
                fFound = true;
                break;
            }
        }
        if (!fFound)
        {
            constexpr size_t kMaxCachedGradientStops = 1024;
            if (m_gradientStopCache.size() >= kMaxCachedGradientStops)
            {
                m_gradientStopCache.clear();
            }
            CachedGradientStopEntry entry;
            entry.hash = hash;
            entry.isLinearGamma = isLinearGamma;
            entry.extendMode = extendMode;
            entry.stops.assign(pStops, pStops + uStopCount);
            entry.spStops = spStops;
            m_gradientStopCache.emplace(hash, std::move(entry));
            spOutStops = std::move(spStops);
        }
    }
    else
    {
        spOutStops = std::move(spStops);
    }
    LeaveCriticalSection(&m_cs);
    return S_OK;
}

HRESULT CD3D12DeviceManager::GetOrCreateSolidColorBrush(
    ID2D1DeviceContext *pContext,
    ULONG ulGeneration,
    uint32_t rBits,
    uint32_t gBits,
    uint32_t bBits,
    uint32_t aBits,
    const D2D1_COLOR_F &color,
    ComPtr<ID2D1SolidColorBrush> &spOutBrush)
{
    spOutBrush.Reset();
    if (!pContext)
    {
        return E_INVALIDARG;
    }

    DeviceSolidBrushKey key = { rBits, gBits, bBits, aBits };
    EnterCriticalSection(&m_cs);
    if (m_fInitialized && ulGeneration != 0 && ulGeneration == m_ulDisplayUniqueness)
    {
        auto it = m_solidBrushCache.find(key);
        if (it != m_solidBrushCache.end())
        {
            spOutBrush = it->second;
            LeaveCriticalSection(&m_cs);
            return S_OK;
        }
    }
    LeaveCriticalSection(&m_cs);

    ComPtr<ID2D1SolidColorBrush> spSolid;
    HRESULT hr = pContext->CreateSolidColorBrush(color, &spSolid);
    if (FAILED(hr))
    {
        return hr;
    }

    EnterCriticalSection(&m_cs);
    if (m_fInitialized && ulGeneration != 0 && ulGeneration == m_ulDisplayUniqueness)
    {
        constexpr size_t kMaxCachedSolidBrushes = 1024;
        if (m_solidBrushCache.size() >= kMaxCachedSolidBrushes)
        {
            m_solidBrushCache.clear();
        }
        auto res = m_solidBrushCache.emplace(key, spSolid);
        spOutBrush = res.first->second;
    }
    else
    {
        spOutBrush = std::move(spSolid);
    }
    LeaveCriticalSection(&m_cs);
    return S_OK;
}

HRESULT CD3D12DeviceManager::WrapD3D12ResourceForD3D11(
    ID3D12Resource *pD3D12Resource,
    UINT bindFlags,
    D3D12_RESOURCE_STATES inState,
    D3D12_RESOURCE_STATES outState,
    ComPtr<ID3D11Texture2D> &spOutTexture
    )
{
    if (!pD3D12Resource)
    {
        return E_INVALIDARG;
    }

    ComPtr<ID3D11On12Device> sp11On12 = GetD3D11On12Device();
    if (!sp11On12)
    {
        return E_UNEXPECTED;
    }

    D3D11_RESOURCE_FLAGS flags = {};
    flags.BindFlags = bindFlags;

    return sp11On12->CreateWrappedResource(
        pD3D12Resource,
        &flags,
        inState,
        outState,
        IID_PPV_ARGS(&spOutTexture));
}

HRESULT CD3D12DeviceManager::EnsureMediaFoundationVideoDevice(
    ComPtr<ID3D11Device> &spOutVideoD3D11Device,
    ComPtr<ID3D11DeviceContext> &spOutVideoD3D11Context,
    ComPtr<IMFDXGIDeviceManager> &spOutDxgiManager,
    ULONG &outGeneration)
{
    spOutVideoD3D11Device.Reset();
    spOutVideoD3D11Context.Reset();
    spOutDxgiManager.Reset();
    outGeneration = 0;

    HRESULT hr = EnsureInitialized(GetWpfRenderBackend());
    if (FAILED(hr))
    {
        return hr;
    }

    EnterCriticalSection(&m_cs);
    if (!m_fInitialized || !m_spD3D12Device || !m_spDxgiFactory)
    {
        LeaveCriticalSection(&m_cs);
        return E_UNEXPECTED;
    }

    // Fast path if already created for the current device generation
    EnterCriticalSection(&m_videoCs);
    if (m_spVideoD3D11Device && m_spVideoD3D11Context && m_spVideoDxgiManager)
    {
        spOutVideoD3D11Device = m_spVideoD3D11Device;
        spOutVideoD3D11Context = m_spVideoD3D11Context;
        spOutDxgiManager = m_spVideoDxgiManager;
        outGeneration = m_ulDisplayUniqueness;
        LeaveCriticalSection(&m_videoCs);
        LeaveCriticalSection(&m_cs);
        return S_OK;
    }
    LeaveCriticalSection(&m_videoCs);

    // Gracefully verify mfplat.dll is installed (absent on Windows N editions without Media Feature Pack)
    // before touching any delay-loaded Media Foundation exports.
    if (!m_fMfStarted)
    {
        HMODULE hMfPlat = LoadLibraryW(L"mfplat.dll");
        if (!hMfPlat)
        {
            LeaveCriticalSection(&m_cs);
            return HRESULT_FROM_WIN32(ERROR_MOD_NOT_FOUND);
        }
        hr = MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET);
        FreeLibrary(hMfPlat);
        if (FAILED(hr))
        {
            LeaveCriticalSection(&m_cs);
            return hr;
        }
        m_fMfStarted = true;
    }

    // Match the exact DXGI adapter LUID used by m_spD3D12Device so NT shared handles and
    // cross-device fences stay 100% same-GPU zero-copy (and WARP matches WARP).
    ComPtr<IDXGIAdapter> spAdapter;
    if (m_fIsWarp)
    {
        hr = m_spDxgiFactory->EnumWarpAdapter(IID_PPV_ARGS(&spAdapter));
    }
    else
    {
        hr = m_spDxgiFactory->EnumAdapterByLuid(m_adapterLuid, IID_PPV_ARGS(&spAdapter));
        if (FAILED(hr))
        {
            ComPtr<IDXGIAdapter1> spAdapter1;
            hr = m_spDxgiFactory->EnumAdapters1(0, &spAdapter1);
            if (SUCCEEDED(hr))
            {
                spAdapter = spAdapter1;
            }
        }
    }
    if (FAILED(hr) || !spAdapter)
    {
        LeaveCriticalSection(&m_cs);
        return FAILED(hr) ? hr : E_FAIL;
    }

    D3D_FEATURE_LEVEL featureLevels[] = { D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0 };
    ComPtr<ID3D11Device> spVideoDev;
    ComPtr<ID3D11DeviceContext> spVideoCtx;

    // Hardware GPUs support BGRA + VIDEO_SUPPORT for DXVA decode + hardware VideoProcessor;
    // WARP omits VIDEO_SUPPORT and falls back cleanly to BGRA_SUPPORT.
    hr = D3D11CreateDevice(
        spAdapter.Get(),
        D3D_DRIVER_TYPE_UNKNOWN,
        nullptr,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT,
        featureLevels,
        ARRAYSIZE(featureLevels),
        D3D11_SDK_VERSION,
        &spVideoDev,
        nullptr,
        &spVideoCtx);
    if (FAILED(hr))
    {
        hr = D3D11CreateDevice(
            spAdapter.Get(),
            D3D_DRIVER_TYPE_UNKNOWN,
            nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            featureLevels,
            ARRAYSIZE(featureLevels),
            D3D11_SDK_VERSION,
            &spVideoDev,
            nullptr,
            &spVideoCtx);
    }
    if (FAILED(hr))
    {
        LeaveCriticalSection(&m_cs);
        return hr;
    }

    // Mandatory for IMFDXGIDeviceManager (MF decodes and converts frames on worker threads).
    ComPtr<ID3D10Multithread> spMultithread;
    if (SUCCEEDED(spVideoDev.As(&spMultithread)) && spMultithread)
    {
        spMultithread->SetMultithreadProtected(TRUE);
    }

    UINT resetToken = 0;
    ComPtr<IMFDXGIDeviceManager> spDxgiMgr;
    hr = MFCreateDXGIDeviceManager(&resetToken, &spDxgiMgr);
    if (FAILED(hr))
    {
        LeaveCriticalSection(&m_cs);
        return hr;
    }

    hr = spDxgiMgr->ResetDevice(spVideoDev.Get(), resetToken);
    if (FAILED(hr))
    {
        LeaveCriticalSection(&m_cs);
        return hr;
    }

    // Best-effort bidirectional shared fences between native D3D11 video device and WPF D3D12 queue.
    ComPtr<ID3D11Device5> spDev5;
    ComPtr<ID3D11DeviceContext4> spCtx4;
    ComPtr<ID3D11Fence> spProd11, spCons11;
    ComPtr<ID3D12Fence> spProd12, spCons12;

    if (SUCCEEDED(spVideoDev.As(&spDev5)) && SUCCEEDED(spVideoCtx.As(&spCtx4)))
    {
        HANDLE hProd = nullptr;
        HANDLE hCons = nullptr;
        if (SUCCEEDED(spDev5->CreateFence(0, D3D11_FENCE_FLAG_SHARED, IID_PPV_ARGS(&spProd11))) &&
            SUCCEEDED(spProd11->CreateSharedHandle(nullptr, GENERIC_ALL, nullptr, &hProd)) &&
            SUCCEEDED(m_spD3D12Device->OpenSharedHandle(hProd, IID_PPV_ARGS(&spProd12))) &&
            SUCCEEDED(spDev5->CreateFence(0, D3D11_FENCE_FLAG_SHARED, IID_PPV_ARGS(&spCons11))) &&
            SUCCEEDED(spCons11->CreateSharedHandle(nullptr, GENERIC_ALL, nullptr, &hCons)) &&
            SUCCEEDED(m_spD3D12Device->OpenSharedHandle(hCons, IID_PPV_ARGS(&spCons12))))
        {
            // Both fences created and shared across native D3D11 and WPF D3D12.
        }
        else
        {
            spProd11.Reset();
            spProd12.Reset();
            spCons11.Reset();
            spCons12.Reset();
        }
        if (hProd) CloseHandle(hProd);
        if (hCons) CloseHandle(hCons);
    }

    EnterCriticalSection(&m_videoCs);
    m_spVideoD3D11Device = spVideoDev;
    m_spVideoD3D11Context = spVideoCtx;
    m_spVideoDxgiManager = spDxgiMgr;
    m_videoDxgiResetToken = resetToken;
    m_spVideoD3D11Device5 = spDev5;
    m_spVideoD3D11Context4 = spCtx4;
    m_spVideoProdD11Fence = spProd11;
    m_spVideoProdD12Fence = spProd12;
    m_videoProdFenceValue = 0;
    m_spVideoConsD11Fence = spCons11;
    m_spVideoConsD12Fence = spCons12;
    m_videoConsFenceValue = 0;

    spOutVideoD3D11Device = m_spVideoD3D11Device;
    spOutVideoD3D11Context = m_spVideoD3D11Context;
    spOutDxgiManager = m_spVideoDxgiManager;
    outGeneration = m_ulDisplayUniqueness;
    LeaveCriticalSection(&m_videoCs);
    LeaveCriticalSection(&m_cs);
    return S_OK;
}

HRESULT CD3D12DeviceManager::SignalVideoProducerFence(UINT64 &outFenceValue)
{
    outFenceValue = 0;
    EnterCriticalSection(&m_videoCs);
    if (!m_spVideoD3D11Context)
    {
        LeaveCriticalSection(&m_videoCs);
        return E_UNEXPECTED;
    }

    HRESULT hr = S_OK;
    if (m_spVideoD3D11Context4 && m_spVideoProdD11Fence)
    {
        UINT64 nextVal = ++m_videoProdFenceValue;
        hr = m_spVideoD3D11Context4->Signal(m_spVideoProdD11Fence.Get(), nextVal);
        if (SUCCEEDED(hr))
        {
            outFenceValue = nextVal;
        }
    }
    m_spVideoD3D11Context->Flush();
    LeaveCriticalSection(&m_videoCs);
    return hr;
}

HRESULT CD3D12DeviceManager::WaitVideoProducerFenceOnD3D12(UINT64 fenceValue)
{
    if (fenceValue == 0)
    {
        return S_OK;
    }

    ComPtr<ID3D12CommandQueue> spQueue = GetCommandQueue();
    ComPtr<ID3D12Fence> spFence;
    EnterCriticalSection(&m_videoCs);
    spFence = m_spVideoProdD12Fence;
    LeaveCriticalSection(&m_videoCs);

    if (!spQueue || !spFence)
    {
        return S_OK;
    }
    return spQueue->Wait(spFence.Get(), fenceValue);
}

HRESULT CD3D12DeviceManager::SignalVideoConsumerFenceOnD3D12(UINT64 &outFenceValue)
{
    outFenceValue = 0;
    ComPtr<ID3D12CommandQueue> spQueue = GetCommandQueue();
    if (!spQueue)
    {
        return S_OK;
    }

    EnterCriticalSection(&m_videoCs);
    HRESULT hr = S_OK;
    if (m_spVideoConsD12Fence)
    {
        UINT64 nextVal = ++m_videoConsFenceValue;
        hr = spQueue->Signal(m_spVideoConsD12Fence.Get(), nextVal);
        if (SUCCEEDED(hr))
        {
            outFenceValue = nextVal;
        }
    }
    LeaveCriticalSection(&m_videoCs);
    return hr;
}

HRESULT CD3D12DeviceManager::WaitVideoConsumerFenceOnVideoD3D11(UINT64 fenceValue)
{
    if (fenceValue == 0)
    {
        return S_OK;
    }

    EnterCriticalSection(&m_videoCs);
    HRESULT hr = S_OK;
    if (m_spVideoD3D11Context4 && m_spVideoConsD11Fence)
    {
        hr = m_spVideoD3D11Context4->Wait(m_spVideoConsD11Fence.Get(), fenceValue);
    }
    LeaveCriticalSection(&m_videoCs);
    return hr;
}

namespace
{
    typedef HRESULT(WINAPI *PFN_CreateDispatcherQueueController)(
        DispatcherQueueOptions options,
        ABI::Windows::System::IDispatcherQueueController **dispatcherQueueController);

    typedef HRESULT(WINAPI *PFN_RoInitialize)(UINT32 initType);

    typedef HRESULT(WINAPI *PFN_RoActivateInstance)(
        HSTRING activatableClassId,
        IInspectable **instance);

    typedef HRESULT(WINAPI *PFN_WindowsCreateStringReference)(
        PCWSTR sourceString,
        UINT32 length,
        HSTRING_HEADER *hstringHeader,
        HSTRING *string);

    HRESULT ActivateWucCompositorOnCurrentThread(
        ComPtr<ABI::Windows::UI::Composition::ICompositor> &spCompositor)
    {
        HMODULE hCombase = GetModuleHandleW(L"combase.dll");
        if (!hCombase)
        {
            hCombase = LoadLibraryW(L"combase.dll");
        }
        if (!hCombase)
        {
            return HRESULT_FROM_WIN32(GetLastError());
        }

        // Ensure WinRT is initialized on the dedicated DispatcherQueue STA thread before RoActivateInstance.
        auto pfnRoInit = reinterpret_cast<PFN_RoInitialize>(
            GetProcAddress(hCombase, "RoInitialize"));
        if (pfnRoInit)
        {
            // RO_INIT_SINGLETHREADED == 0; S_OK, S_FALSE, or RPC_E_CHANGED_MODE are all valid.
            (void)pfnRoInit(0);
        }

        auto pfnActivate = reinterpret_cast<PFN_RoActivateInstance>(
            GetProcAddress(hCombase, "RoActivateInstance"));
        auto pfnCreateStrRef = reinterpret_cast<PFN_WindowsCreateStringReference>(
            GetProcAddress(hCombase, "WindowsCreateStringReference"));
        if (!pfnActivate || !pfnCreateStrRef)
        {
            return E_NOINTERFACE;
        }

        static const wchar_t kClassName[] = L"Windows.UI.Composition.Compositor";
        HSTRING_HEADER header = {};
        HSTRING hClassName = nullptr;
        HRESULT hr = pfnCreateStrRef(
            kClassName,
            static_cast<UINT32>(ARRAYSIZE(kClassName) - 1),
            &header,
            &hClassName);
        if (FAILED(hr))
        {
            return hr;
        }

        ComPtr<IInspectable> spInspectable;
        hr = pfnActivate(hClassName, &spInspectable);
        if (FAILED(hr))
        {
            return hr;
        }

        return spInspectable.As(&spCompositor);
    }

    // Implements IAgileObject so IDispatcherQueue::TryEnqueue can invoke this handler from
    // WPF's MTA render thread onto the dedicated STA CoreMessaging thread without proxy/stub lookup.
    class CWucTaskHandler
        : public ABI::Windows::System::IDispatcherQueueHandler
        , public IAgileObject
    {
    public:
        CWucTaskHandler(
            CD3D12DeviceManager *pMgr,
            CD3D12DeviceManager::PFN_WucCallback pfn,
            void *pCtx,
            HANDLE hDoneEvent)
            : m_refCount(1)
            , m_pMgr(pMgr)
            , m_pfn(pfn)
            , m_pCtx(pCtx)
            , m_hDoneEvent(hDoneEvent)
            , m_hrResult(E_FAIL)
        {
        }

        HRESULT GetResult() const { return m_hrResult; }

        STDMETHODIMP QueryInterface(REFIID riid, void **ppv) override
        {
            if (!ppv) return E_POINTER;
            if (riid == IID_IUnknown || riid == __uuidof(ABI::Windows::System::IDispatcherQueueHandler))
            {
                *ppv = static_cast<ABI::Windows::System::IDispatcherQueueHandler *>(this);
                AddRef();
                return S_OK;
            }
            if (riid == __uuidof(IAgileObject))
            {
                *ppv = static_cast<IAgileObject *>(this);
                AddRef();
                return S_OK;
            }
            *ppv = nullptr;
            return E_NOINTERFACE;
        }

        STDMETHODIMP_(ULONG) AddRef() override
        {
            return static_cast<ULONG>(InterlockedIncrement(&m_refCount));
        }

        STDMETHODIMP_(ULONG) Release() override
        {
            ULONG count = static_cast<ULONG>(InterlockedDecrement(&m_refCount));
            if (count == 0)
            {
                delete this;
            }
            return count;
        }

        STDMETHODIMP Invoke() override
        {
            m_hrResult = m_pMgr->ExecuteOnCurrentWucThread(m_pfn, m_pCtx);
            SetEvent(m_hDoneEvent);
            return S_OK;
        }

    private:
        volatile LONG m_refCount;
        CD3D12DeviceManager *m_pMgr;
        CD3D12DeviceManager::PFN_WucCallback m_pfn;
        void *m_pCtx;
        HANDLE m_hDoneEvent;
        HRESULT m_hrResult;
    };
}

HRESULT CD3D12DeviceManager::EnsureWucDispatcherLocked()
{
    if (m_spWucDispatcherQueue)
    {
        return S_OK;
    }

    HMODULE hCoreMsg = LoadLibraryW(L"CoreMessaging.dll");
    if (!hCoreMsg)
    {
        return HRESULT_FROM_WIN32(GetLastError());
    }

    auto pfnCreate = reinterpret_cast<PFN_CreateDispatcherQueueController>(
        GetProcAddress(hCoreMsg, "CreateDispatcherQueueController"));
    if (!pfnCreate)
    {
        return E_NOINTERFACE;
    }

    // Dedicated CoreMessaging thread automatically pumps Win32/CoreMessaging messages
    // so Windows.UI.Composition commits flush promptly to DWM even though WPF's
    // CPartitionThread uses WaitForSingleObjectEx without a message loop.
    DispatcherQueueOptions options = {};
    options.dwSize = sizeof(DispatcherQueueOptions);
    options.threadType = DQTYPE_THREAD_DEDICATED;
    options.apartmentType = DQTAT_COM_STA;

    HRESULT hr = pfnCreate(options, &m_spWucDispatcherController);
    if (FAILED(hr))
    {
        return hr;
    }

    hr = m_spWucDispatcherController->get_DispatcherQueue(&m_spWucDispatcherQueue);
    if (FAILED(hr))
    {
        m_spWucDispatcherController.Reset();
        return hr;
    }

    return S_OK;
}

HRESULT CD3D12DeviceManager::EnsureWucCompositorOnWucThread()
{
    if (m_spWucCompositor)
    {
        return S_OK;
    }

    return ActivateWucCompositorOnCurrentThread(m_spWucCompositor);
}

HRESULT CD3D12DeviceManager::ExecuteOnCurrentWucThread(PFN_WucCallback pfnCallback, void *pContext)
{
    EnterCriticalSection(&m_wucCs);
    m_wucThreadId = GetCurrentThreadId();
    LeaveCriticalSection(&m_wucCs);

    HRESULT hr = EnsureWucCompositorOnWucThread();
    if (FAILED(hr))
    {
        return hr;
    }

    return pfnCallback(m_spWucCompositor.Get(), pContext);
}

HRESULT CD3D12DeviceManager::RunOnWucThread(PFN_WucCallback pfnCallback, void *pContext)
{
    if (!pfnCallback)
    {
        return E_INVALIDARG;
    }

    ComPtr<ABI::Windows::System::IDispatcherQueue> spQueue;
    DWORD wucThreadId = 0;
    {
        EnterCriticalSection(&m_wucCs);
        HRESULT hr = EnsureWucDispatcherLocked();
        if (SUCCEEDED(hr))
        {
            spQueue = m_spWucDispatcherQueue;
            wucThreadId = m_wucThreadId;
        }
        LeaveCriticalSection(&m_wucCs);
        if (FAILED(hr))
        {
            return hr;
        }
    }

    // Already on the dedicated WUC thread: execute directly to avoid self-deadlock.
    if (wucThreadId != 0 && GetCurrentThreadId() == wucThreadId)
    {
        return ExecuteOnCurrentWucThread(pfnCallback, pContext);
    }

    HANDLE hDone = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (!hDone)
    {
        return HRESULT_FROM_WIN32(GetLastError());
    }

    auto *pHandler = new CWucTaskHandler(this, pfnCallback, pContext, hDone);
    if (!pHandler)
    {
        CloseHandle(hDone);
        return E_OUTOFMEMORY;
    }

    boolean enqueued = FALSE;
    HRESULT hr = spQueue->TryEnqueue(pHandler, &enqueued);
    if (SUCCEEDED(hr) && enqueued)
    {
        DWORD waitRes = WaitForSingleObject(hDone, 10000);
        if (waitRes == WAIT_OBJECT_0)
        {
            hr = pHandler->GetResult();
        }
        else
        {
            hr = HRESULT_FROM_WIN32(ERROR_TIMEOUT);
        }
    }
    else if (SUCCEEDED(hr))
    {
        hr = E_FAIL;
    }

    pHandler->Release();
    CloseHandle(hDone);
    return hr;
}
