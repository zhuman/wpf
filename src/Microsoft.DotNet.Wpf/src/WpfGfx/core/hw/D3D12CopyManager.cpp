#include "precomp.hpp"
#include "D3D12CopyManager.h"

using namespace Microsoft::WRL;

std::shared_ptr<ID3DUserProvidedSharedSurface> CD3D12CopyManager::TryWrapUserSurface(IUnknown* pUserSurface)
{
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
    else
    {
        return nullptr;
    }
}

HRESULT CD3D12CopyManager::CopySurfaceRegionsCrossDevice(UINT cDirtyRects, const CMilRectU* prgDirtyRects, IDirect3DSurface9* pIDstSurface, IDirect3DSurface9* pISrcSurface)
{
    ComPtr<ID3D12Device> pID3D12SrcDevice;
    ComPtr<IDirect3DDevice9> pID3DSrcDevice;
    ComPtr<IDirect3DDevice9On12> pID3DSrcDevice9on12;

    ComPtr<ID3D12Device> pID3D12DestDevice;
    ComPtr<IDirect3DDevice9> pID3DDestDevice;
    ComPtr<IDirect3DDevice9On12> pID3DDestDevice9on12;

    ComPtr<ID3D12Resource2> pD3D12SrcResource;
    ComPtr<ID3D12Resource2> pD3D12DestResource;

    RETURN_IF_FAILED(pIDstSurface->GetDevice(&pID3DDestDevice));
    RETURN_IF_FAILED(pID3DDestDevice->QueryInterface(IID_PPV_ARGS(&pID3DDestDevice9on12)));
    RETURN_IF_FAILED(pID3DDestDevice9on12->GetD3D12Device(IID_PPV_ARGS(&pID3D12DestDevice)));

    // The underlying D3D12 device must match ours
    if (m_pD3D12Device.Get() != pID3D12DestDevice.Get())
    {
        RRETURN(D3DERR_INVALIDDEVICE);
    }

    RETURN_IF_FAILED(pISrcSurface->GetDevice(&pID3DSrcDevice));
    RETURN_IF_FAILED(pID3DSrcDevice->QueryInterface(IID_PPV_ARGS(&pID3DSrcDevice9on12)));
    RETURN_IF_FAILED(pID3DSrcDevice9on12->GetD3D12Device(IID_PPV_ARGS(&pID3D12SrcDevice)));

    // The underlying D3D12 device must match ours
    if (m_pD3D12Device.Get() != pID3D12SrcDevice.Get())
    {
        RRETURN(D3DERR_INVALIDDEVICE);
    }

    // Unwrap both surfaces, which places fences down as needed
    RETURN_IF_FAILED(pID3DDestDevice9on12->UnwrapUnderlyingResource(pIDstSurface, m_pD3D12CopyQueue.Get(), IID_PPV_ARGS(&pD3D12DestResource)));
    RETURN_IF_FAILED(pID3DSrcDevice9on12->UnwrapUnderlyingResource(pISrcSurface, m_pD3D12CopyQueue.Get(), IID_PPV_ARGS(&pD3D12SrcResource)));

    // Queue the copy operation
    UINT64 nextFenceValue = 0;
    RETURN_IF_FAILED(CopySurfaceRegionsCrossDeviceInternal(cDirtyRects, prgDirtyRects, pD3D12DestResource.Get(), pD3D12SrcResource.Get(), nextFenceValue));

    // Return the textures back to their 9on12 devices with a wait scheduled on the target queue
    UINT64 SignalValues[] = { nextFenceValue };
    ID3D12Fence* Fences[] = { m_pD3D12CopyFence.Get() };
    RETURN_IF_FAILED(pID3DSrcDevice9on12->ReturnUnderlyingResource(pISrcSurface, 1, SignalValues, Fences));
    RETURN_IF_FAILED(pID3DDestDevice9on12->ReturnUnderlyingResource(pIDstSurface, 1, SignalValues, Fences));

    return S_OK;
}

HRESULT CD3D12CopyManager::CopySurfaceRegionsCrossDevice(UINT cDirtyRects, const CMilRectU* prgDirtyRects, IDirect3DSurface9* pIDstSurface, ID3D11Texture2D* pISrcSurface)
{
    ComPtr<ID3D12Device> pID3D12SrcDevice;
    ComPtr<ID3D11Device> pID3DSrcDevice;
    ComPtr<ID3D11On12Device2> pID3DSrcDevice11on12;

    ComPtr<ID3D12Device> pID3D12DestDevice;
    ComPtr<IDirect3DDevice9> pID3DDestDevice;
    ComPtr<IDirect3DDevice9On12> pID3DDestDevice9on12;

    ComPtr<ID3D12Resource2> pD3D12SrcResource;
    ComPtr<ID3D12Resource2> pD3D12DestResource;

    RETURN_IF_FAILED(pIDstSurface->GetDevice(&pID3DDestDevice));
    RETURN_IF_FAILED(pID3DDestDevice->QueryInterface(IID_PPV_ARGS(&pID3DDestDevice9on12)));
    RETURN_IF_FAILED(pID3DDestDevice9on12->GetD3D12Device(IID_PPV_ARGS(&pID3D12DestDevice)));

    if (m_pD3D12Device.Get() != pID3D12DestDevice.Get())
    {
        RRETURN(D3DERR_INVALIDDEVICE);
    }

    pISrcSurface->GetDevice(&pID3DSrcDevice);
    RETURN_IF_FAILED(pID3DSrcDevice->QueryInterface(IID_PPV_ARGS(&pID3DSrcDevice11on12)));
    RETURN_IF_FAILED(pID3DSrcDevice11on12->GetD3D12Device(IID_PPV_ARGS(&pID3D12SrcDevice)));

    if (m_pD3D12Device.Get() != pID3D12SrcDevice.Get())
    {
        RRETURN(D3DERR_INVALIDDEVICE);
    }

    // Unwrap both surfaces, which places fences down as needed
    RETURN_IF_FAILED(pID3DDestDevice9on12->UnwrapUnderlyingResource(pIDstSurface, m_pD3D12CopyQueue.Get(), IID_PPV_ARGS(&pD3D12DestResource)));
    RETURN_IF_FAILED(pID3DSrcDevice11on12->UnwrapUnderlyingResource(pISrcSurface, m_pD3D12CopyQueue.Get(), IID_PPV_ARGS(&pD3D12SrcResource)));

    // Queue the copy operation
    UINT64 nextFenceValue = 0;
    RETURN_IF_FAILED(CopySurfaceRegionsCrossDeviceInternal(cDirtyRects, prgDirtyRects, pD3D12DestResource.Get(), pD3D12SrcResource.Get(), nextFenceValue));

    // Return the textures back to their 9on12 devices with a wait scheduled on the target queue
    UINT64 SignalValues[] = { nextFenceValue };
    ID3D12Fence* Fences[] = { m_pD3D12CopyFence.Get() };
    RETURN_IF_FAILED(pID3DSrcDevice11on12->ReturnUnderlyingResource(pISrcSurface, 1, SignalValues, Fences));
    RETURN_IF_FAILED(pID3DDestDevice9on12->ReturnUnderlyingResource(pIDstSurface, 1, SignalValues, Fences));

    return S_OK;
}

HRESULT CD3D12CopyManager::CopySurfaceRegionsCrossDevice(UINT cDirtyRects, const CMilRectU* prgDirtyRects, IDirect3DSurface9* pIDstSurface, ID3D12Resource* pISrcSurface)
{
    ComPtr<ID3D12Device> pID3D12DestDevice;
    ComPtr<IDirect3DDevice9> pID3DDestDevice;
    ComPtr<IDirect3DDevice9On12> pID3DDestDevice9on12;

    ComPtr<ID3D12Resource2> pD3D12DestResource;

    RETURN_IF_FAILED(pIDstSurface->GetDevice(&pID3DDestDevice));
    RETURN_IF_FAILED(pID3DDestDevice->QueryInterface(IID_PPV_ARGS(&pID3DDestDevice9on12)));
    RETURN_IF_FAILED(pID3DDestDevice9on12->GetD3D12Device(IID_PPV_ARGS(&pID3D12DestDevice)));

    if (m_pD3D12Device.Get() != pID3D12DestDevice.Get())
    {
        return D3DERR_INVALIDDEVICE;
    }

    // Unwrap destination surface, which places fences down as needed
    RETURN_IF_FAILED(pID3DDestDevice9on12->UnwrapUnderlyingResource(pIDstSurface, m_pD3D12CopyQueue.Get(), IID_PPV_ARGS(&pD3D12DestResource)));

    // Queue the copy operation
    UINT64 nextFenceValue = 0;
    RETURN_IF_FAILED(CopySurfaceRegionsCrossDeviceInternal(cDirtyRects, prgDirtyRects, pD3D12DestResource.Get(), pISrcSurface, nextFenceValue));

    // Return the destination texture back to its 9on12 devices with a wait scheduled on the target queue
    UINT64 SignalValues[] = { nextFenceValue };
    ID3D12Fence* Fences[] = { m_pD3D12CopyFence.Get() };
    RETURN_IF_FAILED(pID3DDestDevice9on12->ReturnUnderlyingResource(pIDstSurface, 1, SignalValues, Fences));

    return S_OK;
}

HRESULT CD3D12CopyManager::Init(IDirect3DDevice9On12* pD3DDevice9on12)
{
    RETURN_IF_FAILED(pD3DDevice9on12->GetD3D12Device(IID_PPV_ARGS(&m_pD3D12Device)));

    // Create the copy fence as shared in case we want to use it for D3D11<->D3D9on12 interop
    RETURN_IF_FAILED(m_pD3D12Device->CreateFence(0, D3D12_FENCE_FLAG_SHARED, IID_PPV_ARGS(&m_pD3D12CopyFence)));

    // Create the copy command queue
    D3D12_COMMAND_QUEUE_DESC CopyQueueDesc = {};
    CopyQueueDesc.Type = D3D12_COMMAND_LIST_TYPE_COPY;
    RETURN_IF_FAILED(m_pD3D12Device->CreateCommandQueue(&CopyQueueDesc, IID_PPV_ARGS(&m_pD3D12CopyQueue)));

    // Create the command allocator
    RETURN_IF_FAILED(m_pD3D12Device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_COPY, IID_PPV_ARGS(&m_pD3D12CommandAllocator)));

    return S_OK;
}

HRESULT CD3D12CopyManager::CopySurfaceRegionsCrossDeviceInternal(UINT cDirtyRects, const CMilRectU* prgDirtyRects, ID3D12Resource* pIDstSurface, ID3D12Resource* pISrcSurface, UINT64& nextFenceValue)
{
    ComPtr<ID3D12GraphicsCommandList> pD3D12CopyList;

    // Create the command list for this copy operation
    RETURN_IF_FAILED(m_pD3D12Device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_COPY, m_pD3D12CommandAllocator.Get(), nullptr, IID_PPV_ARGS(&pD3D12CopyList)));

    // Describe the copy operations to take place
    for (UINT i = 0; i < cDirtyRects; ++i)
    {
        // There is an unsigned -> signed cast going on here, but our texture can't be
        // bigger than INT_MAX and the dirty rect has been checked to be in bounds
        const RECT* prc = reinterpret_cast<const RECT*>(&prgDirtyRects[i]);

        D3D12_TEXTURE_COPY_LOCATION SrcLocation = {};
        SrcLocation.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        SrcLocation.pResource = pISrcSurface;

        D3D12_TEXTURE_COPY_LOCATION DestLocation = {};
        DestLocation.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        DestLocation.pResource = pIDstSurface;

        D3D12_BOX CopyBox = {};
        CopyBox.left = prc->left;
        CopyBox.top = prc->top;
        CopyBox.right = prc->right;
        CopyBox.bottom = prc->bottom;
        CopyBox.back = 1;

        pD3D12CopyList->CopyTextureRegion(&DestLocation, prc->left, prc->top, 0, &SrcLocation, &CopyBox);
    }

    RETURN_IF_FAILED(pD3D12CopyList->Close());

    // Queue the copy command list
    ID3D12CommandList* Lists[] = { pD3D12CopyList.Get() };
    m_pD3D12CopyQueue->ExecuteCommandLists(1, Lists);

    // Schedule the fence to signal upon completion of the copy
    nextFenceValue = InterlockedIncrement(&m_copyFenceValue);
    RETURN_IF_FAILED(m_pD3D12CopyQueue->Signal(m_pD3D12CopyFence.Get(), nextFenceValue));

    return S_OK;
}

#pragma region ID3DUserProvidedSharedSurface implementations

CD3D12CopyManager::UserProvidedD3D9Surface::UserProvidedD3D9Surface(IDirect3DSurface9* pSrcResource) :
    m_SrcResource(pSrcResource)
{
}

HRESULT CD3D12CopyManager::UserProvidedD3D9Surface::GetSize(_Out_ SIZE& size) const
{
    D3DSURFACE_DESC desc = {};
    RETURN_IF_FAILED(m_SrcResource->GetDesc(&desc));

    size.cx = desc.Width;
    size.cy = desc.Height;
    return S_OK;
}

LUID CD3D12CopyManager::UserProvidedD3D9Surface::GetAdapterLuid() const
{
    ComPtr<IDirect3DDevice9> device;
    ComPtr<IDirect3D9> d3dFactory;
    ComPtr<IDirect3D9Ex> d3dFactoryEx;

    FAIL_FAST_IF_FAILED(m_SrcResource->GetDevice(&device));
    FAIL_FAST_IF_FAILED(device->GetDirect3D(&d3dFactory));

    D3DCAPS9 caps = {};
    FAIL_FAST_IF_FAILED(device->GetDeviceCaps(&caps));

    FAIL_FAST_IF_FAILED(d3dFactory.As(&d3dFactoryEx));

    LUID result = {};
    FAIL_FAST_IF_FAILED(d3dFactoryEx->GetAdapterLUID(caps.AdapterOrdinal, &result));

    return result;
}

bool CD3D12CopyManager::UserProvidedD3D9Surface::IsOnD3D12() const
{
    ComPtr<IDirect3DDevice9> device9;
    m_SrcResource->GetDevice(&device9);

    // The D3D9 device must actually be 9on12 in order to qualify for optimized copies
    ComPtr<IDirect3DDevice9On12> deviceOn12;
    if (SUCCEEDED(device9.As(&deviceOn12)))
    {
        return true;
    }

    return false;
}

bool CD3D12CopyManager::UserProvidedD3D9Surface::IsLegacyD3D9SharingSupported() const
{
    ComPtr<IDirect3DDevice9> device;
    D3DCAPS9 caps;
    ComPtr<IDirect3DDevice9Ex> deviceEx;

    //      Requirements for surface sharing
    //        1) Created on IDirect3DDevice9Ex
    //        2) D3DDEVCAPS2_CAN_STRETCHRECT_FROM_TEXTURES as that's how we'll copy 
    //           across the two devices
    //        3) D3DCAPS2_CANSHARERESOURCE. This should always be true for 9Ex but
    //           we'll double check to be sure.

    if (SUCCEEDED(m_SrcResource->GetDevice(&device)) &&
        SUCCEEDED(device.As(&deviceEx)) &&
        SUCCEEDED(device->GetDeviceCaps(&caps)))
    {
        if ((caps.DevCaps2 & D3DDEVCAPS2_CAN_STRETCHRECT_FROM_TEXTURES) == D3DDEVCAPS2_CAN_STRETCHRECT_FROM_TEXTURES)
        {
            if (deviceEx && (caps.Caps2 & D3DCAPS2_CANSHARERESOURCE) == D3DCAPS2_CANSHARERESOURCE)
            {
                return true;
            }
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
    if (desc.Width > SURFACE_RECT_MAX || desc.Height > SURFACE_RECT_MAX)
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

HRESULT CD3D12CopyManager::UserProvidedD3D9Surface::CopyDirtyRegions(_In_ CD3D12CopyManager* pCopyManager, UINT cDirtyRects, const CMilRectU* prgDirtyRects, IDirect3DSurface9* pIDestSurface)
{
    return pCopyManager->CopySurfaceRegionsCrossDevice(cDirtyRects, prgDirtyRects, pIDestSurface, m_SrcResource.Get());
}

CD3D12CopyManager::UserProvidedD3D11Surface::UserProvidedD3D11Surface(ID3D11Texture2D* pSrcResource) :
    m_SrcResource(pSrcResource)
{
}

HRESULT CD3D12CopyManager::UserProvidedD3D11Surface::GetSize(SIZE& size) const
{
    D3D11_TEXTURE2D_DESC desc = {};
    m_SrcResource->GetDesc(&desc);

    size.cx = desc.Width;
    size.cy = desc.Height;
    return S_OK;
}

LUID CD3D12CopyManager::UserProvidedD3D11Surface::GetAdapterLuid() const
{
    ComPtr<ID3D11Device> device11;
    ComPtr<IDXGIDevice> deviceDxgi;
    ComPtr<IDXGIAdapter> adapter;

    m_SrcResource->GetDevice(&device11);
    
    FAIL_FAST_IF_FAILED(device11.As(&deviceDxgi));
    FAIL_FAST_IF_FAILED(deviceDxgi->GetAdapter(&adapter));

    DXGI_ADAPTER_DESC adapterDesc = {};
    FAIL_FAST_IF_FAILED(adapter->GetDesc(&adapterDesc));

    return adapterDesc.AdapterLuid;
}

bool CD3D12CopyManager::UserProvidedD3D11Surface::IsOnD3D12() const
{
    ComPtr<ID3D11Device> device11;
    m_SrcResource->GetDevice(&device11);

    ComPtr<ID3D11On12Device2> deviceOn12;
    if (SUCCEEDED(device11.As(&deviceOn12)))
    {
        return true;
    }

    return false;
}

IUnknown* CD3D12CopyManager::UserProvidedD3D11Surface::GetUserSurfaceNoRef()
{
    return m_SrcResource.Get();
}

HRESULT CD3D12CopyManager::UserProvidedD3D11Surface::CopyDirtyRegions(_In_ CD3D12CopyManager* pCopyManager, UINT cDirtyRects, const CMilRectU* prgDirtyRects, IDirect3DSurface9* pIDestSurface)
{
    return pCopyManager->CopySurfaceRegionsCrossDevice(cDirtyRects, prgDirtyRects, pIDestSurface, m_SrcResource.Get());
}

CD3D12CopyManager::UserProvidedD3D12Surface::UserProvidedD3D12Surface(ID3D12Resource* pSrcResource) :
    m_SrcResource(pSrcResource)
{
}

HRESULT CD3D12CopyManager::UserProvidedD3D12Surface::GetSize(SIZE& size) const
{
    auto desc = m_SrcResource->GetDesc();

    size.cx = desc.Width;
    size.cy = desc.Height;
    return S_OK;
}

LUID CD3D12CopyManager::UserProvidedD3D12Surface::GetAdapterLuid() const
{
    ComPtr<ID3D12Device> device12;
    FAIL_FAST_IF_FAILED(m_SrcResource->GetDevice(IID_PPV_ARGS(&device12)));

    return device12->GetAdapterLuid();
}

bool CD3D12CopyManager::UserProvidedD3D12Surface::IsOnD3D12() const
{
    return true;
}

IUnknown* CD3D12CopyManager::UserProvidedD3D12Surface::GetUserSurfaceNoRef()
{
    return m_SrcResource.Get();
}

HRESULT CD3D12CopyManager::UserProvidedD3D12Surface::CopyDirtyRegions(_In_ CD3D12CopyManager* pCopyManager, UINT cDirtyRects, const CMilRectU* prgDirtyRects, IDirect3DSurface9* pIDestSurface)
{
    return pCopyManager->CopySurfaceRegionsCrossDevice(cDirtyRects, prgDirtyRects, pIDestSurface, m_SrcResource.Get());
}

#pragma endregion
