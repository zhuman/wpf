#include "precomp.hpp"
#include "D3D12CopyManager.h"

using namespace Microsoft::WRL;

namespace
{
    bool AreSameComObject(_In_opt_ IUnknown* pLeft, _In_opt_ IUnknown* pRight)
    {
        if (pLeft == pRight)
        {
            return true;
        }

        if (!pLeft || !pRight)
        {
            return false;
        }

        ComPtr<IUnknown> unkLeft;
        ComPtr<IUnknown> unkRight;
        if (FAILED(pLeft->QueryInterface(IID_PPV_ARGS(&unkLeft))) ||
            FAILED(pRight->QueryInterface(IID_PPV_ARGS(&unkRight))))
        {
            return false;
        }

        return unkLeft.Get() == unkRight.Get();
    }

    bool AreSameLuid(const LUID& a, const LUID& b)
    {
        return a.LowPart == b.LowPart && a.HighPart == b.HighPart;
    }

    bool IsSupportedDxgiFormat(DXGI_FORMAT format)
    {
        switch (format)
        {
        case DXGI_FORMAT_B8G8R8A8_UNORM:
        case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB:
        case DXGI_FORMAT_B8G8R8A8_TYPELESS:
        case DXGI_FORMAT_B8G8R8X8_UNORM:
        case DXGI_FORMAT_B8G8R8X8_UNORM_SRGB:
        case DXGI_FORMAT_B8G8R8X8_TYPELESS:
            return true;

        default:
            return false;
        }
    }

    MilPixelFormat::Enum DxgiFormatToMilPixelFormat(DXGI_FORMAT format)
    {
        switch (format)
        {
        case DXGI_FORMAT_B8G8R8A8_UNORM:
        case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB:
        case DXGI_FORMAT_B8G8R8A8_TYPELESS:
            return MilPixelFormat::PBGRA32bpp;

        case DXGI_FORMAT_B8G8R8X8_UNORM:
        case DXGI_FORMAT_B8G8R8X8_UNORM_SRGB:
        case DXGI_FORMAT_B8G8R8X8_TYPELESS:
            return MilPixelFormat::BGR32bpp;

        default:
            return MilPixelFormat::Undefined;
        }
    }

    DXGI_FORMAT GetConcreteResolveFormat(DXGI_FORMAT srcFormat, DXGI_FORMAT dstFormat)
    {
        switch (srcFormat)
        {
        case DXGI_FORMAT_B8G8R8A8_TYPELESS:
            return (dstFormat == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB)
                ? DXGI_FORMAT_B8G8R8A8_UNORM_SRGB
                : DXGI_FORMAT_B8G8R8A8_UNORM;

        case DXGI_FORMAT_B8G8R8X8_TYPELESS:
            return (dstFormat == DXGI_FORMAT_B8G8R8X8_UNORM_SRGB)
                ? DXGI_FORMAT_B8G8R8X8_UNORM_SRGB
                : DXGI_FORMAT_B8G8R8X8_UNORM;

        case DXGI_FORMAT_R8G8B8A8_TYPELESS:
            return (dstFormat == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB)
                ? DXGI_FORMAT_R8G8B8A8_UNORM_SRGB
                : DXGI_FORMAT_R8G8B8A8_UNORM;

        default:
            return srcFormat;
        }
    }

    D3D12_RESOURCE_BARRIER MakeTransitionBarrier(
        _In_ ID3D12Resource* pResource,
        D3D12_RESOURCE_STATES stateBefore,
        D3D12_RESOURCE_STATES stateAfter)
    {
        D3D12_RESOURCE_BARRIER barrier = {};
        barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        barrier.Flags = D3D12_RESOURCE_BARRIER_FLAG_NONE;
        barrier.Transition.pResource = pResource;
        barrier.Transition.Subresource = 0;
        barrier.Transition.StateBefore = stateBefore;
        barrier.Transition.StateAfter = stateAfter;
        return barrier;
    }
}

CD3D12CopyManager::CommandQueueRing::~CommandQueueRing()
{
    DrainAndReset();
}

HRESULT CD3D12CopyManager::CommandQueueRing::Init(
    _In_ ID3D12Device* pDevice,
    D3D12_COMMAND_LIST_TYPE type,
    _In_opt_ ID3D12CommandQueue* pExistingQueue)
{
    if (!pDevice)
    {
        return E_INVALIDARG;
    }

    DrainAndReset();
    Type = type;

    if (pExistingQueue)
    {
        Queue = pExistingQueue;
    }
    else
    {
        D3D12_COMMAND_QUEUE_DESC queueDesc = {};
        queueDesc.Type = type;
        queueDesc.Priority = D3D12_COMMAND_QUEUE_PRIORITY_NORMAL;
        queueDesc.Flags = D3D12_COMMAND_QUEUE_FLAG_NONE;
        queueDesc.NodeMask = 0;
        RETURN_IF_FAILED(pDevice->CreateCommandQueue(&queueDesc, IID_PPV_ARGS(&Queue)));
    }

    // Create the fence as shared in case external interop consumers wait on it.
    RETURN_IF_FAILED(pDevice->CreateFence(0, D3D12_FENCE_FLAG_SHARED, IID_PPV_ARGS(&Fence)));

    FenceEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    if (!FenceEvent)
    {
        HRESULT hr = HRESULT_FROM_WIN32(GetLastError());
        DrainAndReset();
        return hr;
    }

    for (UINT i = 0; i < c_commandAllocatorRingSize; ++i)
    {
        HRESULT hr = pDevice->CreateCommandAllocator(type, IID_PPV_ARGS(&Slots[i].Allocator));
        if (FAILED(hr))
        {
            DrainAndReset();
            return hr;
        }
        Slots[i].FenceValue = 0;
    }

    HRESULT hr = pDevice->CreateCommandList(
        0,
        type,
        Slots[0].Allocator.Get(),
        nullptr,
        IID_PPV_ARGS(&CommandList));
    if (FAILED(hr))
    {
        DrainAndReset();
        return hr;
    }

    // Leave the reusable command list closed so every BeginRecording resets cleanly.
    hr = CommandList->Close();
    if (FAILED(hr))
    {
        DrainAndReset();
        return hr;
    }

    IGNORE_HR(CommandList.As(&CommandList1));

    NextSlotIndex = 0;
    LastSignaledFenceValue = 0;
    Initialized = true;
    return S_OK;
}

HRESULT CD3D12CopyManager::CommandQueueRing::BeginRecording(
    _Outptr_ ID3D12GraphicsCommandList** ppCommandList,
    _Out_ UINT& slotIndex)
{
    *ppCommandList = nullptr;
    slotIndex = 0;

    if (!Initialized)
    {
        return E_UNEXPECTED;
    }

    UINT candidateSlot = NextSlotIndex;
    CommandAllocatorSlot& slot = Slots[candidateSlot];

    if (slot.FenceValue > 0)
    {
        RETURN_IF_FAILED(WaitForFenceValue(slot.FenceValue, INFINITE));
    }

    RETURN_IF_FAILED(slot.Allocator->Reset());
    RETURN_IF_FAILED(CommandList->Reset(slot.Allocator.Get(), nullptr));

    slotIndex = candidateSlot;
    *ppCommandList = CommandList.Get();
    return S_OK;
}

HRESULT CD3D12CopyManager::CommandQueueRing::SubmitAndSignal(
    UINT slotIndex,
    _Out_ UINT64& signaledFenceValue)
{
    signaledFenceValue = 0;

    RETURN_IF_FAILED(CommandList->Close());

    ID3D12CommandList* lists[] = { CommandList.Get() };
    Queue->ExecuteCommandLists(1, lists);

    UINT64 nextValue = LastSignaledFenceValue + 1;
    RETURN_IF_FAILED(Queue->Signal(Fence.Get(), nextValue));

    LastSignaledFenceValue = nextValue;
    Slots[slotIndex].FenceValue = nextValue;
    NextSlotIndex = (slotIndex + 1) % c_commandAllocatorRingSize;
    signaledFenceValue = nextValue;
    return S_OK;
}

HRESULT CD3D12CopyManager::CommandQueueRing::WaitForFenceValue(UINT64 fenceValue, DWORD timeoutMs)
{
    if (fenceValue == 0 || !Fence)
    {
        return S_OK;
    }

    UINT64 completed = Fence->GetCompletedValue();
    if (completed == UINT64_MAX)
    {
        return DXGI_ERROR_DEVICE_REMOVED;
    }

    if (completed >= fenceValue)
    {
        return S_OK;
    }

    if (!FenceEvent)
    {
        return E_UNEXPECTED;
    }

    RETURN_IF_FAILED(Fence->SetEventOnCompletion(fenceValue, FenceEvent));

    DWORD waitResult = WaitForSingleObject(FenceEvent, timeoutMs);
    if (waitResult == WAIT_OBJECT_0)
    {
        if (Fence->GetCompletedValue() == UINT64_MAX)
        {
            return DXGI_ERROR_DEVICE_REMOVED;
        }
        return S_OK;
    }
    else if (waitResult == WAIT_TIMEOUT)
    {
        return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
    }

    return HRESULT_FROM_WIN32(GetLastError());
}

void CD3D12CopyManager::CommandQueueRing::DrainAndReset()
{
    if (Initialized && Fence && LastSignaledFenceValue > 0)
    {
        IGNORE_HR(WaitForFenceValue(LastSignaledFenceValue, c_rawD3D12WaitTimeoutMs));
    }

    CommandList1.Reset();
    CommandList.Reset();
    for (UINT i = 0; i < c_commandAllocatorRingSize; ++i)
    {
        Slots[i].Allocator.Reset();
        Slots[i].FenceValue = 0;
    }
    Fence.Reset();
    Queue.Reset();

    if (FenceEvent)
    {
        CloseHandle(FenceEvent);
        FenceEvent = nullptr;
    }

    NextSlotIndex = 0;
    LastSignaledFenceValue = 0;
    Initialized = false;
}

CD3D12CopyManager::~CD3D12CopyManager()
{
    m_directRing.DrainAndReset();
    m_copyRing.DrainAndReset();
    m_pOwnedDirectQueue.Reset();
    m_pD3D12Device.Reset();
    m_cs.DeInit();
}

HRESULT CD3D12CopyManager::Create(
    _In_ IDirect3DDevice9On12* pD3DDevice9on12,
    _In_opt_ ID3D12CommandQueue* pDirectQueue,
    _Out_ std::shared_ptr<CD3D12CopyManager>& pCopyManager)
{
    pCopyManager.reset();

    if (!pD3DDevice9on12)
    {
        return E_INVALIDARG;
    }

    std::shared_ptr<CD3D12CopyManager> manager(new (std::nothrow) CD3D12CopyManager());
    if (!manager)
    {
        return E_OUTOFMEMORY;
    }

    RETURN_IF_FAILED(manager->Init(pD3DDevice9on12, pDirectQueue));

    pCopyManager = std::move(manager);
    return S_OK;
}

std::shared_ptr<ID3DUserProvidedSharedSurface> CD3D12CopyManager::TryWrapUserSurface(_In_ IUnknown* pUserSurface)
{
    if (!pUserSurface)
    {
        return nullptr;
    }

    ComPtr<ID3D12Resource> d3d12Resource;
    ComPtr<ID3D11Texture2D> d3d11Texture;
    ComPtr<IDirect3DSurface9> d3d9Surface;

    if (SUCCEEDED(pUserSurface->QueryInterface(IID_PPV_ARGS(&d3d9Surface))))
    {
        return std::make_shared<UserProvidedD3D9Surface>(d3d9Surface.Get());
    }
    else if (SUCCEEDED(pUserSurface->QueryInterface(IID_PPV_ARGS(&d3d11Texture))))
    {
        return std::make_shared<UserProvidedD3D11Surface>(d3d11Texture.Get());
    }
    else if (SUCCEEDED(pUserSurface->QueryInterface(IID_PPV_ARGS(&d3d12Resource))))
    {
        return std::make_shared<UserProvidedD3D12Surface>(d3d12Resource.Get());
    }

    return nullptr;
}

std::shared_ptr<ID3DUserProvidedSharedSurface> CD3D12CopyManager::WrapD3D12SurfaceWithFence(
    _In_ ID3D12Resource* pResource,
    _In_opt_ ID3D12Fence* pFence)
{
    if (!pResource)
    {
        return nullptr;
    }

    return std::make_shared<UserProvidedD3D12Surface>(pResource, pFence);
}

HRESULT CD3D12CopyManager::CopySurfaceRegionsCrossDevice(
    UINT cDirtyRects,
    __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
    _In_ IDirect3DSurface9* pIDstSurface,
    __in_ecount(1) IDirect3DSurface9* pISrcSurface)
{
    if (!pIDstSurface || !pISrcSurface || !prgDirtyRects || cDirtyRects == 0)
    {
        return E_INVALIDARG;
    }

    CGuard<CCriticalSection> oGuard(m_cs);

    ComPtr<ID3D12Device> pID3D12SrcDevice;
    ComPtr<IDirect3DDevice9> pID3DSrcDevice;
    ComPtr<IDirect3DDevice9On12> pID3DSrcDevice9on12;

    ComPtr<ID3D12Device> pID3D12DestDevice;
    ComPtr<IDirect3DDevice9> pID3DDestDevice;
    ComPtr<IDirect3DDevice9On12> pID3DDestDevice9on12;

    ComPtr<ID3D12Resource> pD3D12SrcResource;
    ComPtr<ID3D12Resource> pD3D12DestResource;

    RETURN_IF_FAILED(pIDstSurface->GetDevice(&pID3DDestDevice));
    RETURN_IF_FAILED(pID3DDestDevice->QueryInterface(IID_PPV_ARGS(&pID3DDestDevice9on12)));
    RETURN_IF_FAILED(pID3DDestDevice9on12->GetD3D12Device(IID_PPV_ARGS(&pID3D12DestDevice)));

    // The underlying D3D12 device must match ours
    if (!AreSameComObject(m_pD3D12Device.Get(), pID3D12DestDevice.Get()))
    {
        RRETURN(D3DERR_INVALIDDEVICE);
    }

    RETURN_IF_FAILED(pISrcSurface->GetDevice(&pID3DSrcDevice));
    RETURN_IF_FAILED(pID3DSrcDevice->QueryInterface(IID_PPV_ARGS(&pID3DSrcDevice9on12)));
    RETURN_IF_FAILED(pID3DSrcDevice9on12->GetD3D12Device(IID_PPV_ARGS(&pID3D12SrcDevice)));

    // The underlying D3D12 device must match ours
    if (!AreSameComObject(m_pD3D12Device.Get(), pID3D12SrcDevice.Get()))
    {
        RRETURN(D3DERR_INVALIDDEVICE);
    }

    D3DSURFACE_DESC srcDesc9 = {};
    RETURN_IF_FAILED(pISrcSurface->GetDesc(&srcDesc9));

    CommandQueueRing* pRing = &m_copyRing;
    if (srcDesc9.MultiSampleType != D3DMULTISAMPLE_NONE)
    {
        RETURN_IF_FAILED(EnsureDirectRingInitialized());
        pRing = &m_directRing;
    }

    HRESULT hr = S_OK;
    bool destUnwrapped = false;
    bool srcUnwrapped = false;
    bool copySubmitted = false;
    UINT64 nextFenceValue = 0;
    ID3D12Fence* pSignaledFence = nullptr;

    // Unwrap both surfaces onto the exact queue that will execute the copy/resolve.
    hr = pID3DDestDevice9on12->UnwrapUnderlyingResource(pIDstSurface, pRing->Queue.Get(), IID_PPV_ARGS(&pD3D12DestResource));
    if (SUCCEEDED(hr))
    {
        destUnwrapped = true;
        hr = pID3DSrcDevice9on12->UnwrapUnderlyingResource(pISrcSurface, pRing->Queue.Get(), IID_PPV_ARGS(&pD3D12SrcResource));
    }

    if (SUCCEEDED(hr))
    {
        srcUnwrapped = true;
        hr = CopySurfaceRegionsCrossDeviceInternal(
            *pRing,
            cDirtyRects,
            prgDirtyRects,
            pD3D12DestResource.Get(),
            pD3D12SrcResource.Get(),
            nullptr,
            0,
            nextFenceValue,
            &pSignaledFence);
        if (SUCCEEDED(hr))
        {
            copySubmitted = true;
        }
    }

    // Always return unwrapped resources to their owning 9on12 devices.
    if (srcUnwrapped)
    {
        HRESULT hrReturnSrc = copySubmitted
            ? pID3DSrcDevice9on12->ReturnUnderlyingResource(pISrcSurface, 1, &nextFenceValue, &pSignaledFence)
            : pID3DSrcDevice9on12->ReturnUnderlyingResource(pISrcSurface, 0, nullptr, nullptr);
        if (SUCCEEDED(hr))
        {
            hr = hrReturnSrc;
        }
    }

    if (destUnwrapped)
    {
        HRESULT hrReturnDst = copySubmitted
            ? pID3DDestDevice9on12->ReturnUnderlyingResource(pIDstSurface, 1, &nextFenceValue, &pSignaledFence)
            : pID3DDestDevice9on12->ReturnUnderlyingResource(pIDstSurface, 0, nullptr, nullptr);
        if (SUCCEEDED(hr))
        {
            hr = hrReturnDst;
        }
    }

    RRETURN(hr);
}

HRESULT CD3D12CopyManager::CopySurfaceRegionsCrossDevice(
    UINT cDirtyRects,
    __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
    _In_ IDirect3DSurface9* pIDstSurface,
    __in_ecount(1) ID3D11Texture2D* pISrcSurface)
{
    if (!pIDstSurface || !pISrcSurface || !prgDirtyRects || cDirtyRects == 0)
    {
        return E_INVALIDARG;
    }

    CGuard<CCriticalSection> oGuard(m_cs);

    ComPtr<ID3D12Device> pID3D12SrcDevice;
    ComPtr<ID3D11Device> pID3DSrcDevice;
    ComPtr<ID3D11DeviceContext> pID3DSrcContext;
    ComPtr<ID3D11On12Device2> pID3DSrcDevice11on12;

    ComPtr<ID3D12Device> pID3D12DestDevice;
    ComPtr<IDirect3DDevice9> pID3DDestDevice;
    ComPtr<IDirect3DDevice9On12> pID3DDestDevice9on12;

    ComPtr<ID3D12Resource> pD3D12SrcResource;
    ComPtr<ID3D12Resource> pD3D12DestResource;

    RETURN_IF_FAILED(pIDstSurface->GetDevice(&pID3DDestDevice));
    RETURN_IF_FAILED(pID3DDestDevice->QueryInterface(IID_PPV_ARGS(&pID3DDestDevice9on12)));
    RETURN_IF_FAILED(pID3DDestDevice9on12->GetD3D12Device(IID_PPV_ARGS(&pID3D12DestDevice)));

    if (!AreSameComObject(m_pD3D12Device.Get(), pID3D12DestDevice.Get()))
    {
        RRETURN(D3DERR_INVALIDDEVICE);
    }

    pISrcSurface->GetDevice(&pID3DSrcDevice);
    if (!pID3DSrcDevice)
    {
        RRETURN(D3DERR_INVALIDDEVICE);
    }

    RETURN_IF_FAILED(pID3DSrcDevice->QueryInterface(IID_PPV_ARGS(&pID3DSrcDevice11on12)));
    RETURN_IF_FAILED(pID3DSrcDevice11on12->GetD3D12Device(IID_PPV_ARGS(&pID3D12SrcDevice)));

    if (!AreSameComObject(m_pD3D12Device.Get(), pID3D12SrcDevice.Get()))
    {
        RRETURN(D3DERR_INVALIDDEVICE);
    }

    D3D11_TEXTURE2D_DESC srcDesc11 = {};
    pISrcSurface->GetDesc(&srcDesc11);

    CommandQueueRing* pRing = &m_copyRing;
    if (srcDesc11.SampleDesc.Count > 1)
    {
        RETURN_IF_FAILED(EnsureDirectRingInitialized());
        pRing = &m_directRing;
    }

    HRESULT hr = S_OK;
    bool destUnwrapped = false;
    bool srcUnwrapped = false;
    bool copySubmitted = false;
    UINT64 nextFenceValue = 0;
    ID3D12Fence* pSignaledFence = nullptr;

    hr = pID3DDestDevice9on12->UnwrapUnderlyingResource(pIDstSurface, pRing->Queue.Get(), IID_PPV_ARGS(&pD3D12DestResource));
    if (SUCCEEDED(hr))
    {
        destUnwrapped = true;
        hr = pID3DSrcDevice11on12->UnwrapUnderlyingResource(pISrcSurface, pRing->Queue.Get(), IID_PPV_ARGS(&pD3D12SrcResource));
    }

    if (SUCCEEDED(hr))
    {
        srcUnwrapped = true;

        // Per D3D11on12 spec, UnwrapUnderlyingResource does not flush the immediate context;
        // flush now so the transition to COMMON and internal fence signal are queued before our wait.
        pID3DSrcDevice->GetImmediateContext(&pID3DSrcContext);
        if (pID3DSrcContext)
        {
            pID3DSrcContext->Flush();
        }

        hr = CopySurfaceRegionsCrossDeviceInternal(
            *pRing,
            cDirtyRects,
            prgDirtyRects,
            pD3D12DestResource.Get(),
            pD3D12SrcResource.Get(),
            nullptr,
            0,
            nextFenceValue,
            &pSignaledFence);
        if (SUCCEEDED(hr))
        {
            copySubmitted = true;
        }
    }

    if (srcUnwrapped)
    {
        HRESULT hrReturnSrc = copySubmitted
            ? pID3DSrcDevice11on12->ReturnUnderlyingResource(pISrcSurface, 1, &nextFenceValue, &pSignaledFence)
            : pID3DSrcDevice11on12->ReturnUnderlyingResource(pISrcSurface, 0, nullptr, nullptr);
        if (SUCCEEDED(hr))
        {
            hr = hrReturnSrc;
        }
    }

    if (destUnwrapped)
    {
        HRESULT hrReturnDst = copySubmitted
            ? pID3DDestDevice9on12->ReturnUnderlyingResource(pIDstSurface, 1, &nextFenceValue, &pSignaledFence)
            : pID3DDestDevice9on12->ReturnUnderlyingResource(pIDstSurface, 0, nullptr, nullptr);
        if (SUCCEEDED(hr))
        {
            hr = hrReturnDst;
        }
    }

    RRETURN(hr);
}

HRESULT CD3D12CopyManager::CopySurfaceRegionsCrossDevice(
    UINT cDirtyRects,
    __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
    _In_ IDirect3DSurface9* pIDstSurface,
    __in_ecount(1) ID3D12Resource* pISrcSurface,
    _In_opt_ ID3D12Fence* pISrcFence,
    UINT64 waitFenceValue)
{
    if (!pIDstSurface || !pISrcSurface || !prgDirtyRects || cDirtyRects == 0)
    {
        return E_INVALIDARG;
    }

    CGuard<CCriticalSection> oGuard(m_cs);

    ComPtr<ID3D12Device> pID3D12DestDevice;
    ComPtr<IDirect3DDevice9> pID3DDestDevice;
    ComPtr<IDirect3DDevice9On12> pID3DDestDevice9on12;
    ComPtr<ID3D12Resource> pD3D12DestResource;

    RETURN_IF_FAILED(pIDstSurface->GetDevice(&pID3DDestDevice));
    RETURN_IF_FAILED(pID3DDestDevice->QueryInterface(IID_PPV_ARGS(&pID3DDestDevice9on12)));
    RETURN_IF_FAILED(pID3DDestDevice9on12->GetD3D12Device(IID_PPV_ARGS(&pID3D12DestDevice)));

    if (!AreSameComObject(m_pD3D12Device.Get(), pID3D12DestDevice.Get()))
    {
        RRETURN(D3DERR_INVALIDDEVICE);
    }

    // Ensure the source resource (and optional sync fence) belong to our D3D12 device.
    // If created on another D3D12 device on the same adapter, attempt cross-device NT sharing.
    ComPtr<ID3D12Resource> effectiveSrcResource = pISrcSurface;
    ComPtr<ID3D12Device> pID3D12SrcDevice;
    RETURN_IF_FAILED(pISrcSurface->GetDevice(IID_PPV_ARGS(&pID3D12SrcDevice)));

    if (!AreSameComObject(m_pD3D12Device.Get(), pID3D12SrcDevice.Get()))
    {
        if (!AreSameLuid(m_pD3D12Device->GetAdapterLuid(), pID3D12SrcDevice->GetAdapterLuid()))
        {
            RRETURN(D3DERR_INVALIDDEVICE);
        }

        HANDLE hSharedResource = nullptr;
        RETURN_IF_FAILED(pID3D12SrcDevice->CreateSharedHandle(
            pISrcSurface,
            nullptr,
            GENERIC_ALL,
            nullptr,
            &hSharedResource));

        ComPtr<ID3D12Resource> openedResource;
        HRESULT hrOpen = m_pD3D12Device->OpenSharedHandle(hSharedResource, IID_PPV_ARGS(&openedResource));
        CloseHandle(hSharedResource);
        RETURN_IF_FAILED(hrOpen);

        effectiveSrcResource = openedResource;
    }

    ComPtr<ID3D12Fence> effectiveWaitFence = pISrcFence;
    if (pISrcFence && waitFenceValue > 0)
    {
        ComPtr<ID3D12Device> pFenceDevice;
        RETURN_IF_FAILED(pISrcFence->GetDevice(IID_PPV_ARGS(&pFenceDevice)));

        if (!AreSameComObject(m_pD3D12Device.Get(), pFenceDevice.Get()))
        {
            HANDLE hSharedFence = nullptr;
            RETURN_IF_FAILED(pFenceDevice->CreateSharedHandle(
                pISrcFence,
                nullptr,
                GENERIC_ALL,
                nullptr,
                &hSharedFence));

            ComPtr<ID3D12Fence> openedFence;
            HRESULT hrOpen = m_pD3D12Device->OpenSharedHandle(hSharedFence, IID_PPV_ARGS(&openedFence));
            CloseHandle(hSharedFence);
            RETURN_IF_FAILED(hrOpen);

            effectiveWaitFence = openedFence;
        }
    }

    D3D12_RESOURCE_DESC srcDesc12 = effectiveSrcResource->GetDesc();
    CommandQueueRing* pRing = &m_copyRing;
    if (srcDesc12.SampleDesc.Count > 1)
    {
        RETURN_IF_FAILED(EnsureDirectRingInitialized());
        pRing = &m_directRing;
    }

    HRESULT hr = S_OK;
    bool destUnwrapped = false;
    bool copySubmitted = false;
    UINT64 nextFenceValue = 0;
    ID3D12Fence* pSignaledFence = nullptr;

    hr = pID3DDestDevice9on12->UnwrapUnderlyingResource(pIDstSurface, pRing->Queue.Get(), IID_PPV_ARGS(&pD3D12DestResource));
    if (SUCCEEDED(hr))
    {
        destUnwrapped = true;
        hr = CopySurfaceRegionsCrossDeviceInternal(
            *pRing,
            cDirtyRects,
            prgDirtyRects,
            pD3D12DestResource.Get(),
            effectiveSrcResource.Get(),
            effectiveWaitFence.Get(),
            waitFenceValue,
            nextFenceValue,
            &pSignaledFence);
        if (SUCCEEDED(hr))
        {
            copySubmitted = true;
        }
    }

    if (destUnwrapped)
    {
        HRESULT hrReturnDst = copySubmitted
            ? pID3DDestDevice9on12->ReturnUnderlyingResource(pIDstSurface, 1, &nextFenceValue, &pSignaledFence)
            : pID3DDestDevice9on12->ReturnUnderlyingResource(pIDstSurface, 0, nullptr, nullptr);
        if (SUCCEEDED(hr))
        {
            hr = hrReturnDst;
        }
    }

    // Raw/shared D3D12 sources have no translation layer to hold a ReturnUnderlyingResource
    // fence wait before the producer writes the next frame. Wait for our copy/resolve fence
    // to complete before returning so D3DImage's _canWriteEvent safely releases the producer.
    if (SUCCEEDED(hr) && copySubmitted)
    {
        hr = pRing->WaitForFenceValue(nextFenceValue, c_rawD3D12WaitTimeoutMs);
    }

    RRETURN(hr);
}

HRESULT CD3D12CopyManager::Init(
    _In_ IDirect3DDevice9On12* pD3DDevice9on12,
    _In_opt_ ID3D12CommandQueue* pDirectQueue)
{
    RETURN_IF_FAILED(m_cs.Init());
    RETURN_IF_FAILED(pD3DDevice9on12->GetD3D12Device(IID_PPV_ARGS(&m_pD3D12Device)));

    if (pDirectQueue)
    {
        ComPtr<ID3D12Device> pQueueDevice;
        if (SUCCEEDED(pDirectQueue->GetDevice(IID_PPV_ARGS(&pQueueDevice))) &&
            AreSameComObject(m_pD3D12Device.Get(), pQueueDevice.Get()))
        {
            m_pOwnedDirectQueue = pDirectQueue;
        }
    }

    RETURN_IF_FAILED(m_copyRing.Init(m_pD3D12Device.Get(), D3D12_COMMAND_LIST_TYPE_COPY, nullptr));

    return S_OK;
}

HRESULT CD3D12CopyManager::EnsureDirectRingInitialized()
{
    if (m_directRing.Initialized)
    {
        return S_OK;
    }

    // Reuse WPF's primary DIRECT command queue when available to avoid creating an extra DIRECT queue.
    return m_directRing.Init(
        m_pD3D12Device.Get(),
        D3D12_COMMAND_LIST_TYPE_DIRECT,
        m_pOwnedDirectQueue.Get());
}

HRESULT CD3D12CopyManager::CopySurfaceRegionsCrossDeviceInternal(
    _Inout_ CommandQueueRing& ring,
    UINT cDirtyRects,
    __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
    _In_ ID3D12Resource* pIDstSurface,
    _In_ ID3D12Resource* pISrcSurface,
    _In_opt_ ID3D12Fence* pWaitFence,
    UINT64 waitFenceValue,
    _Out_ UINT64& nextFenceValue,
    _Outptr_ ID3D12Fence** ppSignaledFence)
{
    nextFenceValue = 0;
    *ppSignaledFence = nullptr;

    if (!pIDstSurface || !pISrcSurface || !prgDirtyRects || cDirtyRects == 0)
    {
        return E_INVALIDARG;
    }

    D3D12_RESOURCE_DESC srcDesc = pISrcSurface->GetDesc();
    D3D12_RESOURCE_DESC dstDesc = pIDstSurface->GetDesc();
    bool needsResolve = (srcDesc.SampleDesc.Count > 1);

    if (needsResolve)
    {
        if (ring.Type != D3D12_COMMAND_LIST_TYPE_DIRECT || dstDesc.SampleDesc.Count != 1)
        {
            return E_INVALIDARG;
        }
    }

    if (pWaitFence && waitFenceValue > 0)
    {
        RETURN_IF_FAILED(ring.Queue->Wait(pWaitFence, waitFenceValue));
    }

    ID3D12GraphicsCommandList* pCmdList = nullptr;
    UINT slotIndex = 0;
    RETURN_IF_FAILED(ring.BeginRecording(&pCmdList, slotIndex));

    if (needsResolve)
    {
        // MSAA sources cannot be copied on a COPY queue; resolve directly on the DIRECT queue
        // with explicit COMMON <-> RESOLVE_SOURCE/RESOLVE_DEST transitions.
        D3D12_RESOURCE_BARRIER preBarriers[2] =
        {
            MakeTransitionBarrier(pISrcSurface, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_RESOLVE_SOURCE),
            MakeTransitionBarrier(pIDstSurface, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_RESOLVE_DEST)
        };
        pCmdList->ResourceBarrier(2, preBarriers);

        DXGI_FORMAT resolveFormat = GetConcreteResolveFormat(srcDesc.Format, dstDesc.Format);

        bool isFullSurfaceRect =
            (cDirtyRects == 1) &&
            (prgDirtyRects[0].left == 0) &&
            (prgDirtyRects[0].top == 0) &&
            (prgDirtyRects[0].right == dstDesc.Width) &&
            (prgDirtyRects[0].bottom == dstDesc.Height) &&
            (srcDesc.Width == dstDesc.Width) &&
            (srcDesc.Height == dstDesc.Height);

        if (isFullSurfaceRect || !ring.CommandList1)
        {
            pCmdList->ResolveSubresource(pIDstSurface, 0, pISrcSurface, 0, resolveFormat);
        }
        else
        {
            for (UINT i = 0; i < cDirtyRects; ++i)
            {
                D3D12_RECT srcRect = {};
                srcRect.left = static_cast<LONG>(prgDirtyRects[i].left);
                srcRect.top = static_cast<LONG>(prgDirtyRects[i].top);
                srcRect.right = static_cast<LONG>(prgDirtyRects[i].right);
                srcRect.bottom = static_cast<LONG>(prgDirtyRects[i].bottom);

                ring.CommandList1->ResolveSubresourceRegion(
                    pIDstSurface,
                    0,
                    prgDirtyRects[i].left,
                    prgDirtyRects[i].top,
                    pISrcSurface,
                    0,
                    &srcRect,
                    resolveFormat,
                    D3D12_RESOLVE_MODE_AVERAGE);
            }
        }

        D3D12_RESOURCE_BARRIER postBarriers[2] =
        {
            MakeTransitionBarrier(pISrcSurface, D3D12_RESOURCE_STATE_RESOLVE_SOURCE, D3D12_RESOURCE_STATE_COMMON),
            MakeTransitionBarrier(pIDstSurface, D3D12_RESOURCE_STATE_RESOLVE_DEST, D3D12_RESOURCE_STATE_COMMON)
        };
        pCmdList->ResourceBarrier(2, postBarriers);
    }
    else
    {
        // Non-MSAA resources in COMMON state implicitly promote to COPY_SOURCE / COPY_DEST
        // and decay back to COMMON on ExecuteCommandLists completion for COPY queues.
        // Emit explicit barriers only when executing on a DIRECT queue.
        if (ring.Type == D3D12_COMMAND_LIST_TYPE_DIRECT)
        {
            D3D12_RESOURCE_BARRIER preBarriers[2] =
            {
                MakeTransitionBarrier(pISrcSurface, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_SOURCE),
                MakeTransitionBarrier(pIDstSurface, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_DEST)
            };
            pCmdList->ResourceBarrier(2, preBarriers);
        }

        for (UINT i = 0; i < cDirtyRects; ++i)
        {
            D3D12_TEXTURE_COPY_LOCATION srcLocation = {};
            srcLocation.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
            srcLocation.pResource = pISrcSurface;
            srcLocation.SubresourceIndex = 0;

            D3D12_TEXTURE_COPY_LOCATION destLocation = {};
            destLocation.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
            destLocation.pResource = pIDstSurface;
            destLocation.SubresourceIndex = 0;

            D3D12_BOX copyBox = {};
            copyBox.left = prgDirtyRects[i].left;
            copyBox.top = prgDirtyRects[i].top;
            copyBox.front = 0;
            copyBox.right = prgDirtyRects[i].right;
            copyBox.bottom = prgDirtyRects[i].bottom;
            copyBox.back = 1;

            pCmdList->CopyTextureRegion(
                &destLocation,
                prgDirtyRects[i].left,
                prgDirtyRects[i].top,
                0,
                &srcLocation,
                &copyBox);
        }

        if (ring.Type == D3D12_COMMAND_LIST_TYPE_DIRECT)
        {
            D3D12_RESOURCE_BARRIER postBarriers[2] =
            {
                MakeTransitionBarrier(pISrcSurface, D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_COMMON),
                MakeTransitionBarrier(pIDstSurface, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COMMON)
            };
            pCmdList->ResourceBarrier(2, postBarriers);
        }
    }

    RETURN_IF_FAILED(ring.SubmitAndSignal(slotIndex, nextFenceValue));
    *ppSignaledFence = ring.Fence.Get();

    return S_OK;
}

#pragma region ID3DUserProvidedSharedSurface implementations

CD3D12CopyManager::UserProvidedD3D9Surface::UserProvidedD3D9Surface(_In_ IDirect3DSurface9* pSrcResource) :
    m_SrcResource(pSrcResource)
{
}

HRESULT CD3D12CopyManager::UserProvidedD3D9Surface::GetSize(_Out_ SIZE& size) const
{
    D3DSURFACE_DESC desc = {};
    RETURN_IF_FAILED(m_SrcResource->GetDesc(&desc));

    size.cx = static_cast<LONG>(desc.Width);
    size.cy = static_cast<LONG>(desc.Height);
    return S_OK;
}

HRESULT CD3D12CopyManager::UserProvidedD3D9Surface::GetAdapterLuid(_Out_ LUID* pAdapterLuid) const
{
    if (!pAdapterLuid)
    {
        return E_INVALIDARG;
    }

    *pAdapterLuid = {};

    ComPtr<IDirect3DDevice9> device;
    ComPtr<IDirect3D9> d3dFactory;
    ComPtr<IDirect3D9Ex> d3dFactoryEx;

    RETURN_IF_FAILED(m_SrcResource->GetDevice(&device));
    RETURN_IF_FAILED(device->GetDirect3D(&d3dFactory));

    D3DCAPS9 caps = {};
    RETURN_IF_FAILED(device->GetDeviceCaps(&caps));

    // Non-Ex D3D9 surfaces do not expose GetAdapterLUID; return E_NOINTERFACE cleanly
    // so callers can fall back to monitor lookup or software copy without crashing.
    RETURN_IF_FAILED(d3dFactory.As(&d3dFactoryEx));
    RETURN_IF_FAILED(d3dFactoryEx->GetAdapterLUID(caps.AdapterOrdinal, pAdapterLuid));

    return S_OK;
}

MilPixelFormat::Enum CD3D12CopyManager::UserProvidedD3D9Surface::GetPixelFormat() const
{
    D3DSURFACE_DESC desc = {};
    if (FAILED(m_SrcResource->GetDesc(&desc)))
    {
        return MilPixelFormat::Undefined;
    }

    return D3DFormatToPixelFormat(desc.Format, TRUE);
}

bool CD3D12CopyManager::UserProvidedD3D9Surface::IsMultisampled() const
{
    D3DSURFACE_DESC desc = {};
    if (FAILED(m_SrcResource->GetDesc(&desc)))
    {
        return false;
    }

    return desc.MultiSampleType != D3DMULTISAMPLE_NONE;
}

bool CD3D12CopyManager::UserProvidedD3D9Surface::IsOnD3D12() const
{
    ComPtr<IDirect3DDevice9> device9;
    if (FAILED(m_SrcResource->GetDevice(&device9)) || !device9)
    {
        return false;
    }

    // The D3D9 device must actually be 9on12 in order to qualify for optimized copies
    ComPtr<IDirect3DDevice9On12> deviceOn12;
    return SUCCEEDED(device9.As(&deviceOn12));
}

bool CD3D12CopyManager::UserProvidedD3D9Surface::IsLegacyD3D9SharingSupported() const
{
    ComPtr<IDirect3DDevice9> device;
    D3DCAPS9 caps = {};
    ComPtr<IDirect3DDevice9Ex> deviceEx;

    // Requirements for surface sharing:
    //   1) Created on IDirect3DDevice9Ex
    //   2) D3DDEVCAPS2_CAN_STRETCHRECT_FROM_TEXTURES as that's how we'll copy
    //      across the two devices
    //   3) D3DCAPS2_CANSHARERESOURCE. This should always be true for 9Ex but
    //      we'll double check to be sure.
    if (SUCCEEDED(m_SrcResource->GetDevice(&device)) &&
        SUCCEEDED(device.As(&deviceEx)) &&
        SUCCEEDED(device->GetDeviceCaps(&caps)))
    {
        if ((caps.DevCaps2 & D3DDEVCAPS2_CAN_STRETCHRECT_FROM_TEXTURES) == D3DDEVCAPS2_CAN_STRETCHRECT_FROM_TEXTURES &&
            (caps.Caps2 & D3DCAPS2_CANSHARERESOURCE) == D3DCAPS2_CANSHARERESOURCE)
        {
            return true;
        }
    }

    return false;
}

bool CD3D12CopyManager::UserProvidedD3D9Surface::IsSoftwareFallbackSupported() const
{
    return true;
}

IUnknown* CD3D12CopyManager::UserProvidedD3D9Surface::GetUserSurfaceNoRef()
{
    return m_SrcResource.Get();
}

HRESULT CD3D12CopyManager::UserProvidedD3D9Surface::CheckForInteropBitmapConstraints() const
{
    D3DSURFACE_DESC desc = {};
    RETURN_IF_FAILED(m_SrcResource->GetDesc(&desc));

    // Ensuring that the surface isn't bigger than SURFACE_RECT_MAX will allow us to cast unsigned
    // bounds rects to signed bound rects safely
    C_ASSERT(SURFACE_RECT_MAX <= INT_MAX);
    if (desc.Width == 0 || desc.Height == 0 || desc.Width > SURFACE_RECT_MAX || desc.Height > SURFACE_RECT_MAX)
    {
        RRETURN(WGXERR_D3DI_INVALIDSURFACESIZE);
    }

    if (desc.Format != D3DFMT_A8R8G8B8 && desc.Format != D3DFMT_X8R8G8B8)
    {
        RRETURN(WGXERR_UNSUPPORTEDPIXELFORMAT);
    }

    if ((desc.Usage & D3DUSAGE_DEPTHSTENCIL) == D3DUSAGE_DEPTHSTENCIL
        || (desc.Usage & D3DUSAGE_RENDERTARGET) != D3DUSAGE_RENDERTARGET)
    {
        RRETURN(WGXERR_D3DI_INVALIDSURFACEUSAGE);
    }

    if (desc.Pool != D3DPOOL_DEFAULT)
    {
        RRETURN(WGXERR_D3DI_INVALIDSURFACEPOOL);
    }

    // Since we've QI'd to surface, this should always be true
    Assert(desc.Type == D3DRTYPE_SURFACE);

    ComPtr<IDirect3DDevice9> pID3DUserDevice;
    RETURN_IF_FAILED(m_SrcResource->GetDevice(&pID3DUserDevice));

    // Check to see if the user's device is dead. On 9Ex, TestCooperativeLevel always returns
    // S_OK so we must call CheckDeviceState instead
    ComPtr<IDirect3DDevice9Ex> pID3DUserDeviceEx;
    if (SUCCEEDED(pID3DUserDevice->QueryInterface(IID_PPV_ARGS(&pID3DUserDeviceEx))))
    {
        if (FAILED(pID3DUserDeviceEx->CheckDeviceState(/* hWindow = */ NULL)))
        {
            RRETURN(WGXERR_D3DI_INVALIDSURFACEDEVICE);
        }
    }
    else
    {
        if (FAILED(pID3DUserDevice->TestCooperativeLevel()))
        {
            RRETURN(WGXERR_D3DI_INVALIDSURFACEDEVICE);
        }
    }

    return S_OK;
}

HRESULT CD3D12CopyManager::UserProvidedD3D9Surface::CopyDirtyRegions(
    _In_ CD3D12CopyManager* pCopyManager,
    UINT cDirtyRects,
    const CMilRectU* prgDirtyRects,
    IDirect3DSurface9* pIDestSurface,
    UINT64 /*fenceValue*/)
{
    if (!pCopyManager)
    {
        return E_INVALIDARG;
    }

    return pCopyManager->CopySurfaceRegionsCrossDevice(cDirtyRects, prgDirtyRects, pIDestSurface, m_SrcResource.Get());
}

CD3D12CopyManager::UserProvidedD3D11Surface::UserProvidedD3D11Surface(_In_ ID3D11Texture2D* pSrcResource) :
    m_SrcResource(pSrcResource)
{
}

HRESULT CD3D12CopyManager::UserProvidedD3D11Surface::GetSize(_Out_ SIZE& size) const
{
    D3D11_TEXTURE2D_DESC desc = {};
    m_SrcResource->GetDesc(&desc);

    size.cx = static_cast<LONG>(desc.Width);
    size.cy = static_cast<LONG>(desc.Height);
    return S_OK;
}

HRESULT CD3D12CopyManager::UserProvidedD3D11Surface::GetAdapterLuid(_Out_ LUID* pAdapterLuid) const
{
    if (!pAdapterLuid)
    {
        return E_INVALIDARG;
    }

    *pAdapterLuid = {};

    ComPtr<ID3D11Device> device11;
    ComPtr<IDXGIDevice> deviceDxgi;
    ComPtr<IDXGIAdapter> adapter;

    m_SrcResource->GetDevice(&device11);
    if (!device11)
    {
        return E_FAIL;
    }

    RETURN_IF_FAILED(device11.As(&deviceDxgi));
    RETURN_IF_FAILED(deviceDxgi->GetAdapter(&adapter));

    DXGI_ADAPTER_DESC adapterDesc = {};
    RETURN_IF_FAILED(adapter->GetDesc(&adapterDesc));

    *pAdapterLuid = adapterDesc.AdapterLuid;
    return S_OK;
}

MilPixelFormat::Enum CD3D12CopyManager::UserProvidedD3D11Surface::GetPixelFormat() const
{
    D3D11_TEXTURE2D_DESC desc = {};
    m_SrcResource->GetDesc(&desc);
    return DxgiFormatToMilPixelFormat(desc.Format);
}

bool CD3D12CopyManager::UserProvidedD3D11Surface::IsMultisampled() const
{
    D3D11_TEXTURE2D_DESC desc = {};
    m_SrcResource->GetDesc(&desc);
    return desc.SampleDesc.Count > 1;
}

bool CD3D12CopyManager::UserProvidedD3D11Surface::IsOnD3D12() const
{
    ComPtr<ID3D11Device> device11;
    m_SrcResource->GetDevice(&device11);
    if (!device11)
    {
        return false;
    }

    ComPtr<ID3D11On12Device2> deviceOn12;
    return SUCCEEDED(device11.As(&deviceOn12));
}

IUnknown* CD3D12CopyManager::UserProvidedD3D11Surface::GetUserSurfaceNoRef()
{
    return m_SrcResource.Get();
}

HRESULT CD3D12CopyManager::UserProvidedD3D11Surface::CheckForInteropBitmapConstraints() const
{
    D3D11_TEXTURE2D_DESC desc = {};
    m_SrcResource->GetDesc(&desc);

    C_ASSERT(SURFACE_RECT_MAX <= INT_MAX);
    if (desc.Width == 0 || desc.Height == 0 || desc.Width > SURFACE_RECT_MAX || desc.Height > SURFACE_RECT_MAX)
    {
        RRETURN(WGXERR_D3DI_INVALIDSURFACESIZE);
    }

    if (!IsSupportedDxgiFormat(desc.Format))
    {
        RRETURN(WGXERR_UNSUPPORTEDPIXELFORMAT);
    }

    if ((desc.BindFlags & D3D11_BIND_DEPTH_STENCIL) != 0 ||
        (desc.MiscFlags & (D3D11_RESOURCE_MISC_GDI_COMPATIBLE | D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX)) != 0)
    {
        RRETURN(WGXERR_D3DI_INVALIDSURFACEUSAGE);
    }

    if (desc.Usage == D3D11_USAGE_STAGING)
    {
        RRETURN(WGXERR_D3DI_INVALIDSURFACEPOOL);
    }

    ComPtr<ID3D11Device> device11;
    m_SrcResource->GetDevice(&device11);
    if (!device11 || FAILED(device11->GetDeviceRemovedReason()))
    {
        RRETURN(WGXERR_D3DI_INVALIDSURFACEDEVICE);
    }

    return S_OK;
}

HRESULT CD3D12CopyManager::UserProvidedD3D11Surface::CopyDirtyRegions(
    _In_ CD3D12CopyManager* pCopyManager,
    UINT cDirtyRects,
    const CMilRectU* prgDirtyRects,
    IDirect3DSurface9* pIDestSurface,
    UINT64 /*fenceValue*/)
{
    if (!pCopyManager)
    {
        return E_INVALIDARG;
    }

    return pCopyManager->CopySurfaceRegionsCrossDevice(cDirtyRects, prgDirtyRects, pIDestSurface, m_SrcResource.Get());
}

CD3D12CopyManager::UserProvidedD3D12Surface::UserProvidedD3D12Surface(
    _In_ ID3D12Resource* pSrcResource,
    _In_opt_ ID3D12Fence* pSyncFence) :
    m_SrcResource(pSrcResource),
    m_SyncFence(pSyncFence)
{
}

HRESULT CD3D12CopyManager::UserProvidedD3D12Surface::GetSize(_Out_ SIZE& size) const
{
    D3D12_RESOURCE_DESC desc = m_SrcResource->GetDesc();
    if (desc.Width > SURFACE_RECT_MAX || desc.Height > SURFACE_RECT_MAX)
    {
        return WGXERR_D3DI_INVALIDSURFACESIZE;
    }

    size.cx = static_cast<LONG>(desc.Width);
    size.cy = static_cast<LONG>(desc.Height);
    return S_OK;
}

HRESULT CD3D12CopyManager::UserProvidedD3D12Surface::GetAdapterLuid(_Out_ LUID* pAdapterLuid) const
{
    if (!pAdapterLuid)
    {
        return E_INVALIDARG;
    }

    *pAdapterLuid = {};

    ComPtr<ID3D12Device> device12;
    RETURN_IF_FAILED(m_SrcResource->GetDevice(IID_PPV_ARGS(&device12)));

    *pAdapterLuid = device12->GetAdapterLuid();
    return S_OK;
}

MilPixelFormat::Enum CD3D12CopyManager::UserProvidedD3D12Surface::GetPixelFormat() const
{
    D3D12_RESOURCE_DESC desc = m_SrcResource->GetDesc();
    return DxgiFormatToMilPixelFormat(desc.Format);
}

bool CD3D12CopyManager::UserProvidedD3D12Surface::IsMultisampled() const
{
    D3D12_RESOURCE_DESC desc = m_SrcResource->GetDesc();
    return desc.SampleDesc.Count > 1;
}

bool CD3D12CopyManager::UserProvidedD3D12Surface::IsOnD3D12() const
{
    return true;
}

IUnknown* CD3D12CopyManager::UserProvidedD3D12Surface::GetUserSurfaceNoRef()
{
    return m_SrcResource.Get();
}

HRESULT CD3D12CopyManager::UserProvidedD3D12Surface::CheckForInteropBitmapConstraints() const
{
    D3D12_RESOURCE_DESC desc = m_SrcResource->GetDesc();

    if (desc.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D)
    {
        RRETURN(WGXERR_D3DI_INVALIDSURFACEUSAGE);
    }

    C_ASSERT(SURFACE_RECT_MAX <= INT_MAX);
    if (desc.Width == 0 || desc.Height == 0 || desc.Width > SURFACE_RECT_MAX || desc.Height > SURFACE_RECT_MAX)
    {
        RRETURN(WGXERR_D3DI_INVALIDSURFACESIZE);
    }

    if (!IsSupportedDxgiFormat(desc.Format))
    {
        RRETURN(WGXERR_UNSUPPORTEDPIXELFORMAT);
    }

    if ((desc.Flags & D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL) != 0)
    {
        RRETURN(WGXERR_D3DI_INVALIDSURFACEUSAGE);
    }

    ComPtr<ID3D12Device> device12;
    if (FAILED(m_SrcResource->GetDevice(IID_PPV_ARGS(&device12))) ||
        !device12 ||
        FAILED(device12->GetDeviceRemovedReason()))
    {
        RRETURN(WGXERR_D3DI_INVALIDSURFACEDEVICE);
    }

    return S_OK;
}

HRESULT CD3D12CopyManager::UserProvidedD3D12Surface::CopyDirtyRegions(
    _In_ CD3D12CopyManager* pCopyManager,
    UINT cDirtyRects,
    const CMilRectU* prgDirtyRects,
    IDirect3DSurface9* pIDestSurface,
    UINT64 fenceValue)
{
    if (!pCopyManager)
    {
        return E_INVALIDARG;
    }

    return pCopyManager->CopySurfaceRegionsCrossDevice(
        cDirtyRects,
        prgDirtyRects,
        pIDestSurface,
        m_SrcResource.Get(),
        m_SyncFence.Get(),
        fenceValue);
}

#pragma endregion
