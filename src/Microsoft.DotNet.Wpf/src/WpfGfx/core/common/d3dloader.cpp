// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.


//+----------------------------------------------------------------------------
//

//
//  Abstract:        Maintains primary references to D3D module and Sw
//                   rasterizer (as needed).
//

#include "precomp.hpp"
#include "osversionhelper.h"
#include <dxgi1_2.h>
#include <wrl/client.h>
#include <vector>

//#define SECONDARY_DOWNLEVEL_RGB9RAST_MODULE TEXT("RGB9Rast_1.dll")


//#define DdQueryDisplaySettingsUniqueness    GdiEntry13
//
extern "C" typedef ULONG
(APIENTRY
*PDdQueryDisplaySettingsUniqueness)(
    VOID
    );

PDdQueryDisplaySettingsUniqueness pDdQueryDisplaySettingsUniqueness =
				(PDdQueryDisplaySettingsUniqueness) GetProcAddress(GetModuleHandle(TEXT("Gdi32.dll")), "GdiEntry13");

//+------------------------------------------------------------------------
//
//  Function:  CD3DLoader::GetLoadRef
//
//  Synopsis:  Increase Direct3D load reference for this module.
//
//-------------------------------------------------------------------------
void
CD3DLoader::GetLoadRef(
    )
{
    g_DisplayManager.IncrementUseRef();
    return;
}

//+------------------------------------------------------------------------
//
//  Function:  CD3DLoader::ReleaseLoadRef
//
//  Synopsis:  Handle release of Direct3D load reference for this module.
//
//-------------------------------------------------------------------------
void
CD3DLoader::ReleaseLoadRef(
    )
{
    g_DisplayManager.DecrementUseRef();
}



class CD3DModuleLoaderInternal
{
public:

    CD3DModuleLoaderInternal();
    ~CD3DModuleLoaderInternal();

private:

    friend CD3DModuleLoader;

    HRESULT Init();

    HRESULT LoadD3DModule();

    void CleanupD3DReferences();

    HRESULT LoadSwRastModule();

    void CleanupSwRastReferences();

    HRESULT CreateD3DObjects(
        __deref_out_ecount(1) IDirect3D9 **ppID3D,
        __deref_out_ecount(1) IDirect3D9Ex **ppID3DEx
        );

    HRESULT CreateD3D9On12Ex(
        __deref_out_ecount(1) IDirect3D9Ex **ppID3DEx
        );

    HRESULT GetOwnedD3D12DirectQueue(
        _In_ ID3D12Device *pD3D12Device,
        _COM_Outptr_ ID3D12CommandQueue **ppDirectQueue
        );

    HRESULT OpenSharedD3D12Handles(
        _In_ HANDLE hSurfaceHandle,
        _In_opt_ HANDLE hFenceHandle,
        _COM_Outptr_ ID3D12Resource **ppResource,
        _COM_Outptr_result_maybenull_ ID3D12Fence **ppFence
        );

    void ReleaseD3DLoadRef();

    HRESULT RegisterSoftwareDevice(
        __inout_ecount(1) IDirect3D9 *pID3D
        );

private:

    typedef IDirect3D9 * (WINAPI *DIRECT3DCREATE9FUNCTION)(UINT SDKVersion);
    typedef HRESULT (WINAPI *DIRECT3DCREATE9EXFUNCTION)(UINT SDKVersion, IDirect3D9Ex**);
    typedef HRESULT (WINAPI *CREATEDXGIFACTORY1FUNCTION)(REFIID riid, _COM_Outptr_ void **ppFactory);

    struct OwnedD3D12Adapter
    {
        LUID AdapterLuid;
        Microsoft::WRL::ComPtr<ID3D12Device> Device;
        Microsoft::WRL::ComPtr<ID3D12CommandQueue> DirectQueue;
    };

    CCriticalSection m_csManagement;

    HRESULT m_hrD3DModuleLoad;
    HMODULE m_hD3D;
    DIRECT3DCREATE9FUNCTION m_pfnDirect3DCreate9;
    DIRECT3DCREATE9EXFUNCTION m_pfnDirect3DCreate9Ex;
    PFN_Direct3DCreate9On12Ex m_pfnDirect3DCreate9On12Ex;
    HMODULE m_hD3D12;
    PFN_D3D12_CREATE_DEVICE m_pfnD3D12CreateDevice;
    HMODULE m_hDXGI;
    CREATEDXGIFACTORY1FUNCTION m_pfnCreateDXGIFactory1;
    std::vector<OwnedD3D12Adapter> m_ownedD3D12Adapters;
    ULONG m_cD3DRefs;

    HRESULT m_hrSwRastModuleLoad;
    HMODULE m_hSwRast;
    FARPROC m_pfnSwRastD3D9GetSWInfo;
};

// This object's scope is limited to this file.  Any interaction
// with it should go through the CD3DModuleLoader class.
static CD3DModuleLoaderInternal g_D3DModuleLoader;


//+------------------------------------------------------------------------
//
//  Function:  CD3DModuleLoader::Startup
//
//  Synopsis:  Initialize global D3D module loader
//
//-------------------------------------------------------------------------
HRESULT
CD3DModuleLoader::Startup()
{
    return g_D3DModuleLoader.Init();
}
    
//+------------------------------------------------------------------------
//
//  Function:  CD3DModuleLoader::Shutdown
//
//  Synopsis:  Uninitialize global D3D module loader
//
//-------------------------------------------------------------------------
void
CD3DModuleLoader::Shutdown()
{
    g_D3DModuleLoader.CleanupD3DReferences();
}

//+------------------------------------------------------------------------
//
//  Function:  CD3DModuleLoader::GetOwnedD3D12DirectQueue
//
//  Synopsis:  Returns the WPF-owned primary DIRECT queue for a WPF-owned
//             ID3D12Device, if one was created for D3D9on12.
//
//-------------------------------------------------------------------------
HRESULT
CD3DModuleLoader::GetOwnedD3D12DirectQueue(
    _In_ ID3D12Device *pD3D12Device,
    _COM_Outptr_ ID3D12CommandQueue **ppDirectQueue
    )
{
    return g_D3DModuleLoader.GetOwnedD3D12DirectQueue(pD3D12Device, ppDirectQueue);
}

//+------------------------------------------------------------------------
//
//  Function:  CD3DModuleLoader::OpenSharedD3D12Handles
//
//  Synopsis:  Opens shared NT D3D12 resource and optional fence handles on
//             the matching WPF-owned ID3D12Device.
//
//-------------------------------------------------------------------------
HRESULT
CD3DModuleLoader::OpenSharedD3D12Handles(
    _In_ HANDLE hSurfaceHandle,
    _In_opt_ HANDLE hFenceHandle,
    _COM_Outptr_ ID3D12Resource **ppResource,
    _COM_Outptr_result_maybenull_ ID3D12Fence **ppFence
    )
{
    return g_D3DModuleLoader.OpenSharedD3D12Handles(hSurfaceHandle, hFenceHandle, ppResource, ppFence);
}


//+------------------------------------------------------------------------
//
//  Member:
//      CD3DModuleLoader::CreateD3DObjects
//
//  Synopsis:
//      Creates top level D3D object.
//      Increments the Direct3D module load count.
//
//-------------------------------------------------------------------------
HRESULT
CD3DModuleLoader::CreateD3DObjects(
    __deref_out_ecount(1) IDirect3D9 **ppID3D,
    __deref_out_ecount(1) IDirect3D9Ex **ppID3DEx
    )
{    
    return g_D3DModuleLoader.CreateD3DObjects(ppID3D, ppID3DEx);
}

//+------------------------------------------------------------------------
//
//  Member:
//      CD3DModuleLoader::ReleaseD3DLoadRef
//
//  Synopsis:
//      Handle release of Direct3D load reference for this module.
//
//-------------------------------------------------------------------------
void
CD3DModuleLoader::ReleaseD3DLoadRef(
    )
{
    g_D3DModuleLoader.ReleaseD3DLoadRef();
}

//+----------------------------------------------------------------------------
//
//  Member:
//      CD3DModuleLoader::RegisterSoftwareDevice
//
//  Synopsis:
//      Register a software rasterizer for given ID3D.
//
//  Note:
//      It is a caller responsibility not to call this method
//      many times against the same pID3D.
//
//-----------------------------------------------------------------------------

HRESULT
CD3DModuleLoader::RegisterSoftwareDevice(
    __inout_ecount(1) IDirect3D9 *pID3D
    )
{
    return g_D3DModuleLoader.RegisterSoftwareDevice(pID3D);
}

//+----------------------------------------------------------------------------
//
//  Function:  CD3DModuleLoader::GetDisplayUniqueness
//
//  Synopsis:  Returns the current display uniqueness value
//
//-----------------------------------------------------------------------------

ULONG
CD3DModuleLoader::GetDisplayUniqueness(
    )
{
    return pDdQueryDisplaySettingsUniqueness();
}

//+------------------------------------------------------------------------
//
//  Function:  CD3DModuleLoaderInternal::CD3DModuleLoaderInternal
//
//  Synopsis:  ctor
//
//-------------------------------------------------------------------------
CD3DModuleLoaderInternal::CD3DModuleLoaderInternal()
{
    m_hrD3DModuleLoad = WGXERR_NOTINITIALIZED;
    m_hD3D = NULL;
    m_pfnDirect3DCreate9 = NULL;
    m_pfnDirect3DCreate9Ex = NULL;
    m_pfnDirect3DCreate9On12Ex = NULL;
    m_hD3D12 = NULL;
    m_pfnD3D12CreateDevice = NULL;
    m_hDXGI = NULL;
    m_pfnCreateDXGIFactory1 = NULL;
    m_cD3DRefs = 0;
    m_hrSwRastModuleLoad = WGXERR_NOTINITIALIZED;
    m_hSwRast = NULL;
    m_pfnSwRastD3D9GetSWInfo = NULL;
}

//+------------------------------------------------------------------------
//
//  Function:  CD3DModuleLoaderInternal::~CD3DModuleLoaderInternal
//
//  Synopsis:  dtor
//
//-------------------------------------------------------------------------
CD3DModuleLoaderInternal::~CD3DModuleLoaderInternal()
{
    CleanupD3DReferences();
    m_csManagement.DeInit();
}

//+------------------------------------------------------------------------
//
//  Function:  CD3DModuleLoaderInternal::Init
//
//  Synopsis:  Initialize basic members
//
//-------------------------------------------------------------------------
HRESULT 
CD3DModuleLoaderInternal::Init()
{
    HRESULT hr = S_OK;

    Assert(!m_csManagement.IsValid());
    Assert(m_hrD3DModuleLoad == WGXERR_NOTINITIALIZED);

    hr = m_csManagement.Init();

    Assert(m_csManagement.IsValid() || FAILED(hr));

    RRETURN(hr);
}

//+------------------------------------------------------------------------
//
//  Function:  CD3DModuleLoaderInternal::LoadD3DModule
//
//  Synopsis:  Initialize static D3D pointers and references
//
//-------------------------------------------------------------------------
#define USE_MESSAGEBOX_FOR_D3DINIT_ERRORS   0

#if USE_MESSAGEBOX_FOR_D3DINIT_ERRORS
#define D3DINIT_ERR(msg) \
    MessageBox(NULL, TEXT(msg), TEXT("Initialization Error"), MB_OK | MB_ICONERROR)
#else
#if DBG
#define D3DINIT_ERR(msg) \
    AssertMsg(0, msg)
#else
#define D3DINIT_ERR(msg) \
    OutputDebugString( TEXT("WARNING: MILCore: ") TEXT(msg) TEXT("\n") )
#endif DBG
#endif USE_MESSAGEBOX_FOR_D3DINIT_ERRORS

HRESULT
CD3DModuleLoaderInternal::LoadD3DModule(
    )
{
    HRESULT hr = S_OK;

    Assert(m_hrD3DModuleLoad == WGXERR_NOTINITIALIZED);

    Assert(!m_hD3D);
    Assert(!m_pfnDirect3DCreate9);
    Assert(!m_pfnDirect3DCreate9Ex);
    
    Assert(!SUCCEEDED(m_hrSwRastModuleLoad));
    Assert(!m_hSwRast);
    Assert(!m_pfnSwRastD3D9GetSWInfo);


    //
    // Load the D3D module
    //

    MIL_TW32_NOSLE(m_hD3D = LoadLibrary(TEXT("d3d9.dll")));
    if (FAILED(hr))
    {
        OutputDebugString(TEXT("WARNING: MILCore: Direct3D 9 is not installed or load failed.\n"));
    }
    else
    {
        Assert(m_hD3D);
    }

    if (SUCCEEDED(hr))
    {
        //
        // Get creation function address
        //

        m_pfnDirect3DCreate9Ex = (DIRECT3DCREATE9EXFUNCTION)GetProcAddress(m_hD3D, "Direct3DCreate9Ex");

        MIL_TW32_NOSLE(m_pfnDirect3DCreate9 =
            (DIRECT3DCREATE9FUNCTION)
                GetProcAddress(m_hD3D, "Direct3DCreate9")
                );

        if (FAILED(hr))
        {
            D3DINIT_ERR("Unable to locate Direct3DCreate9.\nPlease check for proper Direct3D 9 installation.");
        }
        else
        {
            Assert(m_pfnDirect3DCreate9);
        }
    }

    // Remember the result
    m_hrD3DModuleLoad = hr;

    if (FAILED(hr))
    {
        // Clean up for error
        if (m_hD3D)
        {
            IGNORE_W32(0, FreeLibrary(m_hD3D));
            m_hD3D = NULL;
        }
    }
    else
    {
        Assert(m_hD3D);
        Assert(m_pfnDirect3DCreate9);
    }

    if (SUCCEEDED(hr))
    {
        //
        // Get D3D9on12 creation function address and best-effort load D3D12/DXGI
        // so WPF can create and own the underlying ID3D12Device and primary DIRECT
        // command queue per active display adapter.
        //

        m_pfnDirect3DCreate9On12Ex = (PFN_Direct3DCreate9On12Ex)GetProcAddress(m_hD3D, "Direct3DCreate9On12Ex");

        if (m_pfnDirect3DCreate9On12Ex)
        {
            m_hD3D12 = LoadLibrary(TEXT("d3d12.dll"));
            if (m_hD3D12)
            {
                m_pfnD3D12CreateDevice = (PFN_D3D12_CREATE_DEVICE)GetProcAddress(m_hD3D12, "D3D12CreateDevice");
            }

            m_hDXGI = LoadLibrary(TEXT("dxgi.dll"));
            if (m_hDXGI)
            {
                m_pfnCreateDXGIFactory1 = (CREATEDXGIFACTORY1FUNCTION)GetProcAddress(m_hDXGI, "CreateDXGIFactory1");
            }
        }
    }

    Assert(m_hrD3DModuleLoad != WGXERR_NOTINITIALIZED);
    RRETURN(hr);
}

//+------------------------------------------------------------------------
//
//  Member:
//      CD3DModuleLoaderInternal::CreateD3D9On12Ex
//
//  Synopsis:
//      Creates an IDirect3D9Ex backed by D3D9on12, providing WPF-owned
//      ID3D12Device and primary DIRECT ID3D12CommandQueue instances for
//      active hardware DXGI adapters.
//
//-------------------------------------------------------------------------
HRESULT
CD3DModuleLoaderInternal::CreateD3D9On12Ex(
    __deref_out_ecount(1) IDirect3D9Ex **ppID3DEx
    )
{
    Assert(m_pfnDirect3DCreate9On12Ex != NULL);
    *ppID3DEx = NULL;

    std::vector<OwnedD3D12Adapter> candidateAdapters;
    std::vector<D3D9ON12_ARGS> overrideList;

    if (m_pfnD3D12CreateDevice && m_pfnCreateDXGIFactory1)
    {
        Microsoft::WRL::ComPtr<IDXGIFactory1> pDXGIFactory;
        if (SUCCEEDED(m_pfnCreateDXGIFactory1(IID_PPV_ARGS(&pDXGIFactory))))
        {
            std::vector<Microsoft::WRL::ComPtr<IDXGIAdapter1>> activeAdapters;
            Microsoft::WRL::ComPtr<IDXGIAdapter1> pFirstHardwareAdapter;

            for (UINT adapterIndex = 0; ; ++adapterIndex)
            {
                Microsoft::WRL::ComPtr<IDXGIAdapter1> pAdapter;
                if (FAILED(pDXGIFactory->EnumAdapters1(adapterIndex, &pAdapter)))
                {
                    break;
                }

                DXGI_ADAPTER_DESC1 desc = {};
                if (FAILED(pAdapter->GetDesc1(&desc)))
                {
                    continue;
                }

                if ((desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0)
                {
                    continue;
                }

                if (!pFirstHardwareAdapter)
                {
                    pFirstHardwareAdapter = pAdapter;
                }

                // Prefer adapters with attached display outputs so we do not wake
                // idle render-only dGPUs on hybrid systems.
                Microsoft::WRL::ComPtr<IDXGIOutput> pOutput;
                if (SUCCEEDED(pAdapter->EnumOutputs(0, &pOutput)))
                {
                    activeAdapters.push_back(pAdapter);
                }
            }

            if (activeAdapters.empty() && pFirstHardwareAdapter)
            {
                activeAdapters.push_back(pFirstHardwareAdapter);
            }

            for (const auto &pAdapter : activeAdapters)
            {
                DXGI_ADAPTER_DESC1 desc = {};
                if (FAILED(pAdapter->GetDesc1(&desc)))
                {
                    continue;
                }

                bool alreadyAdded = false;
                for (const auto &existing : candidateAdapters)
                {
                    if (existing.AdapterLuid.HighPart == desc.AdapterLuid.HighPart &&
                        existing.AdapterLuid.LowPart == desc.AdapterLuid.LowPart)
                    {
                        alreadyAdded = true;
                        break;
                    }
                }
                if (alreadyAdded)
                {
                    continue;
                }

                Microsoft::WRL::ComPtr<ID3D12Device> pD3D12Device;
                Microsoft::WRL::ComPtr<ID3D12CommandQueue> pDirectQueue;

                // Reuse a healthy already-owned device/queue for this adapter if available.
                {
                    CGuard<CCriticalSection> oGuard(m_csManagement);
                    for (const auto &owned : m_ownedD3D12Adapters)
                    {
                        if (owned.AdapterLuid.HighPart == desc.AdapterLuid.HighPart &&
                            owned.AdapterLuid.LowPart == desc.AdapterLuid.LowPart &&
                            owned.Device &&
                            owned.DirectQueue &&
                            owned.Device->GetDeviceRemovedReason() == S_OK)
                        {
                            pD3D12Device = owned.Device;
                            pDirectQueue = owned.DirectQueue;
                            break;
                        }
                    }
                }

                if (!pD3D12Device)
                {
                    if (FAILED(m_pfnD3D12CreateDevice(
                            pAdapter.Get(),
                            D3D_FEATURE_LEVEL_11_0,
                            IID_PPV_ARGS(&pD3D12Device))))
                    {
                        continue;
                    }

                    D3D12_COMMAND_QUEUE_DESC queueDesc = {};
                    queueDesc.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
                    queueDesc.Priority = D3D12_COMMAND_QUEUE_PRIORITY_NORMAL;
                    queueDesc.Flags = D3D12_COMMAND_QUEUE_FLAG_NONE;
                    queueDesc.NodeMask = 0;

                    if (FAILED(pD3D12Device->CreateCommandQueue(
                            &queueDesc,
                            IID_PPV_ARGS(&pDirectQueue))))
                    {
                        continue;
                    }
                }

                OwnedD3D12Adapter entry;
                entry.AdapterLuid = desc.AdapterLuid;
                entry.Device = pD3D12Device;
                entry.DirectQueue = pDirectQueue;
                candidateAdapters.push_back(entry);

                D3D9ON12_ARGS args = {};
                args.Enable9On12 = TRUE;
                args.pD3D12Device = pD3D12Device.Get();
                args.ppD3D12Queues[0] = pDirectQueue.Get();
                args.NumQueues = 1;
                args.NodeMask = 0;
                overrideList.push_back(args);
            }
        }
    }

    // Always append a wildcard entry so any unmatched adapter still uses 9on12.
    D3D9ON12_ARGS wildcardArgs = {};
    wildcardArgs.Enable9On12 = TRUE;
    overrideList.push_back(wildcardArgs);

    HRESULT hr = m_pfnDirect3DCreate9On12Ex(
        D3D_SDK_VERSION,
        overrideList.data(),
        static_cast<UINT>(overrideList.size()),
        ppID3DEx);

    if (FAILED(hr) && overrideList.size() > 1)
    {
        // Retry with the default wildcard 9on12 override before falling back to D3D9Ex.
        ReleaseInterface(*ppID3DEx);
        candidateAdapters.clear();

        hr = m_pfnDirect3DCreate9On12Ex(
            D3D_SDK_VERSION,
            &wildcardArgs,
            1,
            ppID3DEx);
    }

    if (SUCCEEDED(hr) && !candidateAdapters.empty())
    {
        CGuard<CCriticalSection> oGuard(m_csManagement);
        for (const auto &candidate : candidateAdapters)
        {
            bool updated = false;
            for (auto &owned : m_ownedD3D12Adapters)
            {
                if (owned.AdapterLuid.HighPart == candidate.AdapterLuid.HighPart &&
                    owned.AdapterLuid.LowPart == candidate.AdapterLuid.LowPart)
                {
                    owned = candidate;
                    updated = true;
                    break;
                }
            }
            if (!updated)
            {
                m_ownedD3D12Adapters.push_back(candidate);
            }
        }
    }

    return hr;
}

//+------------------------------------------------------------------------
//
//  Member:
//      CD3DModuleLoaderInternal::GetOwnedD3D12DirectQueue
//
//  Synopsis:
//      Finds the WPF-owned primary DIRECT command queue associated with the
//      given ID3D12Device.
//
//-------------------------------------------------------------------------
HRESULT
CD3DModuleLoaderInternal::GetOwnedD3D12DirectQueue(
    _In_ ID3D12Device *pD3D12Device,
    _COM_Outptr_ ID3D12CommandQueue **ppDirectQueue
    )
{
    *ppDirectQueue = NULL;
    if (!pD3D12Device)
    {
        return E_INVALIDARG;
    }

    Microsoft::WRL::ComPtr<IUnknown> pTargetUnknown;
    RETURN_IF_FAILED(pD3D12Device->QueryInterface(IID_PPV_ARGS(&pTargetUnknown)));

    CGuard<CCriticalSection> oGuard(m_csManagement);
    for (const auto &owned : m_ownedD3D12Adapters)
    {
        if (owned.Device && owned.DirectQueue)
        {
            Microsoft::WRL::ComPtr<IUnknown> pOwnedUnknown;
            if (SUCCEEDED(owned.Device->QueryInterface(IID_PPV_ARGS(&pOwnedUnknown))) &&
                pOwnedUnknown.Get() == pTargetUnknown.Get())
            {
                *ppDirectQueue = owned.DirectQueue.Get();
                (*ppDirectQueue)->AddRef();
                return S_OK;
            }
        }
    }

    return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
}

//+------------------------------------------------------------------------
//
//  Member:
//      CD3DModuleLoaderInternal::OpenSharedD3D12Handles
//
//  Synopsis:
//      Opens NT shared D3D12 resource and optional fence handles onto the
//      matching WPF-owned ID3D12Device.
//
//-------------------------------------------------------------------------
HRESULT
CD3DModuleLoaderInternal::OpenSharedD3D12Handles(
    _In_ HANDLE hSurfaceHandle,
    _In_opt_ HANDLE hFenceHandle,
    _COM_Outptr_ ID3D12Resource **ppResource,
    _COM_Outptr_result_maybenull_ ID3D12Fence **ppFence
    )
{
    *ppResource = NULL;
    *ppFence = NULL;

    if (!hSurfaceHandle || hSurfaceHandle == INVALID_HANDLE_VALUE)
    {
        return E_INVALIDARG;
    }

    std::vector<Microsoft::WRL::ComPtr<ID3D12Device>> devices;
    auto collectOwnedDevices = [&]()
    {
        devices.clear();
        CGuard<CCriticalSection> oGuard(m_csManagement);
        devices.reserve(m_ownedD3D12Adapters.size());
        for (const auto &owned : m_ownedD3D12Adapters)
        {
            if (owned.Device && owned.Device->GetDeviceRemovedReason() == S_OK)
            {
                devices.push_back(owned.Device);
            }
        }
    };

    collectOwnedDevices();

    if (devices.empty())
    {
        return WGXERR_NO_HARDWARE_DEVICE;
    }

    HRESULT hrLast = E_FAIL;
    for (const auto &pDevice : devices)
    {
        Microsoft::WRL::ComPtr<ID3D12Resource> pResource;
        hrLast = pDevice->OpenSharedHandle(hSurfaceHandle, IID_PPV_ARGS(&pResource));
        if (SUCCEEDED(hrLast))
        {
            Microsoft::WRL::ComPtr<ID3D12Fence> pFence;
            if (hFenceHandle && hFenceHandle != INVALID_HANDLE_VALUE)
            {
                RETURN_IF_FAILED(pDevice->OpenSharedHandle(hFenceHandle, IID_PPV_ARGS(&pFence)));
            }

            *ppResource = pResource.Detach();
            *ppFence = pFence.Detach();
            return S_OK;
        }
    }

    return hrLast;
}

//+------------------------------------------------------------------------
//
//  Member:
//      CD3DModuleLoaderInternal::CreateD3DObjects
//
//  Synopsis:
//      Creates top level D3D object.
//      Increments the Direct3D module load count.
//
//-------------------------------------------------------------------------
HRESULT 
CD3DModuleLoaderInternal::CreateD3DObjects(
    __deref_out_ecount(1) IDirect3D9 **ppID3D,
    __deref_out_ecount(1) IDirect3D9Ex **ppID3DEx
    )
{
    HRESULT hr = S_OK;
    IDirect3D9 *pID3D = NULL;
    IDirect3D9Ex *pID3DEx = NULL;

    FPUStateSandbox oGuard;
    
    // Direct3DCreate9 causes a snowball of loading of various dlls,
    // depending on particular machine configuration.
    // From time to time we are facing with wrong code in some
    // unrelated executable that breaks FPU settings.
    // For instance, it can happen while executing the constructor
    // for static instance of some class (called by DllMain).
    // These issues should be investigated separately, but we
    // don't want our code to suffer. The cost of guard is
    // negligible, so we concluded that it would be better
    // to keep it forever.

    {
        CGuard<CCriticalSection> oGuard(m_csManagement);

        m_cD3DRefs++;

        if (m_hrD3DModuleLoad == WGXERR_NOTINITIALIZED)
        {
            IFC(LoadD3DModule());
        }
        else
        {
            IFC(m_hrD3DModuleLoad);
        }
    }

    if (m_pfnDirect3DCreate9Ex || m_pfnDirect3DCreate9On12Ex)
    {
        if (m_pfnDirect3DCreate9On12Ex)
        {
            //
            // Create the D3D9 root objects using D3D9on12 with WPF-owned
            // ID3D12Device + primary DIRECT command queue per active adapter.
            //

            hr = CreateD3D9On12Ex(&pID3DEx);
            if (FAILED(hr))
            {
                TraceTag((tagMILWarning, "Direct3DCreate9On12Ex failed (0x%08x); falling back to Direct3DCreate9Ex.", hr));
                ReleaseInterface(pID3DEx);
                hr = S_OK;

                if (m_pfnDirect3DCreate9Ex)
                {
                    hr = m_pfnDirect3DCreate9Ex(D3D_SDK_VERSION, &pID3DEx);
                }
            }
        }
        else
        {
            //
            // Use the D3D9 implementation of Direct3DCreate9Ex
            //

            hr = m_pfnDirect3DCreate9Ex(D3D_SDK_VERSION, &pID3DEx);
        }

        //
        // D3DERR_NOTAVAILABLE means either the SDK version was mismatched or
        // the driver is XPDM even though we are on Vista, in the latter case
        // we want to go on to make the down-level call and we will return 
        // WGXERR_UNSUPPORTEDVERSION if it fails anyway.
        // 
        if (D3DERR_NOTAVAILABLE == hr) 
        {
            hr = S_OK;
        }

        //
        // Any other failures should be considered hard failures. Bail out now.
        // 
        IFC(hr);

        if (pID3DEx != NULL)
        {
            IGNORE_HR(pID3DEx->QueryInterface(IID_IDirect3D9, reinterpret_cast<void**>(&pID3D)));
        }
    }

    //
    // XPDM drivers on Vista can still return failure for the D3D9EX call, so,
    // try the downlevel call.
    //
    if (!pID3D) 
    {
        pID3D = TFAIL(NULL, m_pfnDirect3DCreate9(D3D_SDK_VERSION));
    }

    if (!pID3D)
    {
        //
        // If down-level create failed there are two possibilities:
        //  1) the version doesn't match or
        //  2) there isn't enough memory.
        // Since D3D doesn't provide any further information, we
        // guess that it is the former - definitely more common
        // during development.
        //
        TraceTag((tagMILWarning, "Direct3D 9 SDK version doesn't match."));

        IFC(WGXERR_UNSUPPORTEDVERSION);
    }

    *ppID3D = pID3D;
    pID3D = NULL;

    *ppID3DEx = pID3DEx;
    pID3DEx = NULL;

Cleanup:

    ReleaseInterfaceNoNULL(pID3DEx);
    ReleaseInterfaceNoNULL(pID3D);

    if (FAILED(hr))
    {
        CGuard<CCriticalSection> oGuard(m_csManagement);

        if (--m_cD3DRefs == 0)
        {
            CleanupD3DReferences();
        }
    }
    
    RRETURN(hr);
}
    
//+------------------------------------------------------------------------
//
//  Member:
//      CD3DModuleLoaderInternal::ReleaseD3DLoadRef
//
//  Synopsis:
//      Handle release of Direct3D load reference for this module.
//
//-------------------------------------------------------------------------
void
CD3DModuleLoaderInternal::ReleaseD3DLoadRef(
    )
{
    CGuard<CCriticalSection> oGuard(m_csManagement);

    Assert(m_cD3DRefs > 0);

    if (--m_cD3DRefs == 0)
    {
        CleanupD3DReferences();
    }

    return;
}



//+------------------------------------------------------------------------
//
//  Function:  CD3DModuleLoaderInternal::CleanupD3DReferences
//
//  Synopsis:  Release all D3D references
//
//-------------------------------------------------------------------------
void 
CD3DModuleLoaderInternal::CleanupD3DReferences()
{
    Assert(m_cD3DRefs == 0);

    // Release owned D3D12 devices and queues before unloading any D3D modules.
    m_ownedD3D12Adapters.clear();

    if (SUCCEEDED(m_hrD3DModuleLoad))
    {
        Assert(m_pfnDirect3DCreate9);
        m_pfnDirect3DCreate9 = NULL;
        m_pfnDirect3DCreate9Ex = NULL;
        m_pfnDirect3DCreate9On12Ex = NULL;
        m_pfnD3D12CreateDevice = NULL;
        m_pfnCreateDXGIFactory1 = NULL;

        Assert(m_hD3D);
        IGNORE_W32(0, FreeLibrary(m_hD3D));
        m_hD3D = NULL;

        if (m_hD3D12)
        {
            IGNORE_W32(0, FreeLibrary(m_hD3D12));
            m_hD3D12 = NULL;
        }

        if (m_hDXGI)
        {
            IGNORE_W32(0, FreeLibrary(m_hDXGI));
            m_hDXGI = NULL;
        }

        m_hrD3DModuleLoad = WGXERR_NOTINITIALIZED;

        CleanupSwRastReferences();
    }
    else
    {
        Assert(!m_hD3D);
        Assert(!m_pfnDirect3DCreate9);

        Assert(!m_hSwRast);
        Assert(!m_pfnSwRastD3D9GetSWInfo);
    }

    return;
}


//+----------------------------------------------------------------------------
//
//  Function:  GetSwRastModuleName
//
//  Synopsis:  Return name of RGB rast module to load for this environment
//

__outro PCTSTR
GetSwRastModuleName(
    )
{
    // Future Consideration:   Key RGBRast module name off secure reg key
    //  because OSVersion may be shimmed for app compat.
    C_ASSERT( WIN32_VISTA_MINORVERSION == 0 );
    return (WPFUtils::OSVersionHelper::IsWindowsVistaOrGreater()) ?
        TEXT("RGB9Rast.dll") :
        TEXT("RGB9Rast_2.dll");
}

//+----------------------------------------------------------------------------
//
//  Member:    CD3DModuleLoaderInternal::LoadSwRastModule
//
//  Synopsis:  Try to load RGB rasterizer DLL
//

HRESULT
CD3DModuleLoaderInternal::LoadSwRastModule(
    )
{
    HRESULT hr = S_OK;

    Assert(m_hrSwRastModuleLoad == WGXERR_NOTINITIALIZED);
    Assert(!m_hSwRast);
    Assert(!m_pfnSwRastD3D9GetSWInfo);

    //
    // Load the RGBRast module
    //

#ifndef SECONDARY_DOWNLEVEL_RGB9RAST_MODULE
    IFCW32_NOSLE(m_hSwRast = LoadLibrary(GetSwRastModuleName()));
#else
    MIL_TW32_NOSLE(m_hSwRast = LoadLibrary(GetSwRastModuleName()));

    if (FAILED(hr))
    {
        if (WPFUtils::OSVersionHelper::IsWindowsVistaOrGreater())
        {
            goto Cleanup;
        }

        //
        // Try to load secondary RGB9Rast module.  If it fails use error
        // from attempt to load primary module.
        //

        TW32(0, m_hSwRast = LoadLibrary(SECONDARY_DOWNLEVEL_RGB9RAST_MODULE));

        if (!m_hSwRast)
        {
            goto Cleanup;
        }

        hr = S_OK;
    }

    Assert(m_hSwRast);
#endif

    //
    // Get register function address
    //

    IFCW32_NOSLE(m_pfnSwRastD3D9GetSWInfo = GetProcAddress(m_hSwRast, "D3D9GetSWInfo"));

Cleanup:

    if (FAILED(hr))
    {
        if (m_hSwRast)
        {
            IGNORE_W32(0, FreeLibrary(m_hSwRast));
            m_hSwRast = NULL;
        }
#ifdef PRERELEASE
        //
        // RGBRast is maintained by DX and does not ship with WPF.msi. A lot of people
        // are hitting this while self hosting and it is difficult for them to debug.
        // In shipping versions of WinFX, this is not an issue as the RGBRast is included.
        //
        // The DLL can be obtained from the external drop share:
        // \\vblwcpbuilds\release\EXTERNAL\downLevel\vbl_wcp_avalon
        //
        if (hr == HRESULT_FROM_WIN32(ERROR_MOD_NOT_FOUND))
        {
            FreRIPW(L"Missing RGBRast.dll. Please obtain RGB9Rast.dll for Vista or RGB9Rast_2.dll for other OS versions, available at \\\\vblwcpbuilds\\release\\EXTERNAL\\downLevel\\vbl_wcp_avalon");
        }
#endif
    }

    //
    // Remember result because we don't expect it to ever change and continuous
    // load library attempts can be costly.
    //

    m_hrSwRastModuleLoad = hr;
    RRETURN(hr);
}

//+----------------------------------------------------------------------------
//
//  Member:    CD3DModuleLoaderInternal::CleanupSwRastReferences
//
//  Synopsis:  Release all RGB rasterizer references
//

void
CD3DModuleLoaderInternal::CleanupSwRastReferences(
    )
{
    Assert(m_cD3DRefs == 0);

    if (SUCCEEDED(m_hrSwRastModuleLoad))
    {
        Assert(m_pfnSwRastD3D9GetSWInfo);
        m_pfnSwRastD3D9GetSWInfo = NULL;

        Assert(m_hSwRast);
        IGNORE_W32(0, FreeLibrary(m_hSwRast));
        m_hSwRast = NULL;

        m_hrSwRastModuleLoad = WGXERR_NOTINITIALIZED;
    }
    else
    {
        Assert(!m_hSwRast);
        Assert(!m_pfnSwRastD3D9GetSWInfo);
    }

    return;
}

//+----------------------------------------------------------------------------
//
//  Member:
//      CD3DModuleLoaderInternal::RegisterSoftwareDevice
//
//  Synopsis:
//      Register a software rasterizer for given ID3D.
//
//  Note:
//      It is a caller responsibility not to call this method
//      many times against the same pID3D.
//

HRESULT
CD3DModuleLoaderInternal::RegisterSoftwareDevice(
    __inout_ecount(1) IDirect3D9 *pID3D
    )
{
    HRESULT hr = S_OK;

    CGuard<CCriticalSection> oGuard(m_csManagement);

    //
    // Make sure Sw rasterizer module is loaded
    //

    if (m_hrSwRastModuleLoad == WGXERR_NOTINITIALIZED)
    {
        IFC(LoadSwRastModule());
    }
    else
    {
        IFC(m_hrSwRastModuleLoad);
    }

    //
    // Register
    //

    IFC(pID3D->RegisterSoftwareDevice(m_pfnSwRastD3D9GetSWInfo));

Cleanup:

    RRETURN(hr);
}





