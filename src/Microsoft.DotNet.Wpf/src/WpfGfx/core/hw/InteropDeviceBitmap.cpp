// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.


//+-----------------------------------------------------------------------------
//

//
//+-----------------------------------------------------------------------------

#include "precomp.hpp"

MtDefine(CInteropDeviceBitmap, MILRender, "CInteropDeviceBitmap");

//+-----------------------------------------------------------------------------
//
//  WPFGFX Exported Function:
//      InteropDeviceBitmap_Create
//
//  Synopsis:
//      Validates params and creates a bitmap
//
//  Thread Affinity:
//      UI thread
//
//------------------------------------------------------------------------------
HRESULT WINAPI
InteropDeviceBitmap_Create(
    __in IUnknown *pIUserD3DResource,
    __in_range(0, DBL_MAX) double dpiX,
    __in_range(0, DBL_MAX) double dpiY,
    UINT uVersion,
    __in CInteropDeviceBitmap::FrontBufferAvailableCallbackPtr pfnAvailable,
    BOOL isSoftwareFallbackEnabled,
    __deref_out CInteropDeviceBitmap **ppInteropDeviceBitmap,
    __out UINT *puWidth,
    __out UINT *puHeight
    )
{
    HRESULT hr = S_OK;

    CInteropDeviceBitmap *pInteropDeviceBitmap = NULL;

    CHECKPTR(pIUserD3DResource);
    CHECKPTR(pfnAvailable);
    CHECKPTR(ppInteropDeviceBitmap);
    CHECKPTR(puWidth);
    CHECKPTR(puHeight);

    if (dpiX < 0 || dpiY < 0)
    {
        IFC(E_INVALIDARG);
    }

    IFC(CInteropDeviceBitmap::Create(
        pIUserD3DResource,
        dpiX,
        dpiY,
        uVersion,
        pfnAvailable,
        !!isSoftwareFallbackEnabled,
        &pInteropDeviceBitmap
        ));

    IFC(pInteropDeviceBitmap->GetSize(puWidth, puHeight));

    *ppInteropDeviceBitmap = pInteropDeviceBitmap;  // steal ref
    pInteropDeviceBitmap = NULL;
        
Cleanup:
    ReleaseInterface(pInteropDeviceBitmap);

    RRETURN(hr);
}

//+-----------------------------------------------------------------------------
//
//  WPFGFX Exported Function:
//      InteropDeviceBitmap_CreateFromSharedHandles
//
//  Synopsis:
//      Opens NT shared D3D12 surface and optional fence handles on WPF's owned
//      D3D12 device and creates a CInteropDeviceBitmap.
//
//  Thread Affinity:
//      UI thread
//
//------------------------------------------------------------------------------
HRESULT WINAPI
InteropDeviceBitmap_CreateFromSharedHandles(
    __in HANDLE hSurfaceHandle,
    __in_opt HANDLE hFenceHandle,
    __in_range(0, DBL_MAX) double dpiX,
    __in_range(0, DBL_MAX) double dpiY,
    UINT uVersion,
    __in CInteropDeviceBitmap::FrontBufferAvailableCallbackPtr pfnAvailable,
    BOOL isSoftwareFallbackEnabled,
    __deref_out CInteropDeviceBitmap **ppInteropDeviceBitmap,
    __out UINT *puWidth,
    __out UINT *puHeight
    )
{
    HRESULT hr = S_OK;

    CInteropDeviceBitmap *pInteropDeviceBitmap = NULL;

    CHECKPTR(hSurfaceHandle);
    CHECKPTR(pfnAvailable);
    CHECKPTR(ppInteropDeviceBitmap);
    CHECKPTR(puWidth);
    CHECKPTR(puHeight);

    if (dpiX < 0 || dpiY < 0)
    {
        IFC(E_INVALIDARG);
    }

    IFC(CInteropDeviceBitmap::CreateFromSharedHandles(
        hSurfaceHandle,
        hFenceHandle,
        dpiX,
        dpiY,
        uVersion,
        pfnAvailable,
        !!isSoftwareFallbackEnabled,
        &pInteropDeviceBitmap
        ));

    IFC(pInteropDeviceBitmap->GetSize(puWidth, puHeight));

    *ppInteropDeviceBitmap = pInteropDeviceBitmap;  // steal ref
    pInteropDeviceBitmap = NULL;

Cleanup:
    ReleaseInterface(pInteropDeviceBitmap);

    RRETURN(hr);
}

//+-----------------------------------------------------------------------------
//
//  WPFGFX Exported Function:
//      InteropDeviceBitmap_Detach
//
//  Synopsis:
//      Calls Detach() on the bitmap
//
//  Thread Affinity:
//      UI thread
//
//------------------------------------------------------------------------------
void WINAPI
InteropDeviceBitmap_Detach(
    __in CInteropDeviceBitmap *pInteropDeviceBitmap
    )
{
    if (pInteropDeviceBitmap)
    {
        pInteropDeviceBitmap->Detach();
    }
}

//+-----------------------------------------------------------------------------
//
//  WPFGFX Exported Function:
//      InteropDeviceBitmap_AddDirtyRect
//
//  Synopsis:
//      Validates dimensions and calls AddUserDirtyRect() on the bitmap
//
//  Thread Affinity:
//      UI thread
//
//------------------------------------------------------------------------------
HRESULT WINAPI
InteropDeviceBitmap_AddDirtyRect(
    int iX, 
    int iY, 
    int iW, 
    int iH,
    __in CInteropDeviceBitmap *pInteropDeviceBitmap
    )
{
    HRESULT hr = S_OK;

    CHECKPTR(pInteropDeviceBitmap);

    if (iX < 0 || iY < 0 || iW < 0 || iH < 0)
    {
        IFC(E_INVALIDARG);
    }
    else if (iW > 0 || iH > 0)
    {
        // CMilRectU will add these ints together, but addition is safe because 
        // INT_MAX + INT_MAX = UINT_MAX - 1
        CMilRectU rc(
            static_cast<UINT>(iX),
            static_cast<UINT>(iY),
            static_cast<UINT>(iW),
            static_cast<UINT>(iH),
            XYWH_Parameters
            );
        IFC(pInteropDeviceBitmap->AddUserDirtyRect(rc));
    }
    // else silently succeed for an empty rect
    
Cleanup:
    RRETURN(hr);
}

//+-----------------------------------------------------------------------------
//
//  WPFGFX Exported Function:
//      InteropDeviceBitmap_GetAsSoftwareBitmap
//
//  Synopsis:
//      Forwards to GetAsSoftwareBitmap on the given bitmap
//
//  Thread Affinity:
//      UI thread
//
//------------------------------------------------------------------------------

HRESULT WINAPI
InteropDeviceBitmap_GetAsSoftwareBitmap(
    __in CInteropDeviceBitmap *pInteropDeviceBitmap,
    __deref_out IWICBitmapSource **ppIWICBitmapSource
    )
{
    HRESULT hr = S_OK;

    CHECKPTR(ppIWICBitmapSource);
    CHECKPTR(pInteropDeviceBitmap);

    IFC(pInteropDeviceBitmap->GetAsSoftwareBitmap(ppIWICBitmapSource));
    
Cleanup:
    RRETURN(hr);
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::GetUpdateMethod
//
//  Synopsis:
//      Helper method that determines the optimal update method for the front
//      buffer.
//
//      Requirements for surface sharing
//        1) Created on IDirect3DDevice9Ex
//        2) D3DDEVCAPS2_CAN_STRETCHRECT_FROM_TEXTURES as that's how we'll copy 
//           across the two devices
//        3) D3DCAPS2_CANSHARERESOURCE. This should always be true for 9Ex but
//           we'll double check to be sure.
//
//------------------------------------------------------------------------------

/* static */ CInteropDeviceBitmap::FrontBufferUpdateMethod 
CInteropDeviceBitmap::GetUpdateMethod(
    const ID3DUserProvidedSharedSurface* userSurface)
{   
    if (userSurface->IsOnD3D12())
    {
        return SharedSurfaceOn12;
    }
    else if (userSurface->IsLegacyD3D9SharingSupported())
    {
        return SharedSurfaceOn9Only;
    }
    else if (userSurface->IsSoftwareFallbackSupported())
    {
        return Software;
    }

    return NoneSupported;
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::Create
//
//  Synopsis:
//      Validates user surface and creates a CInteropDeviceBitmap
//
//  Thread Affinity:
//      UI thread
//
//------------------------------------------------------------------------------
HRESULT 
CInteropDeviceBitmap::Create(
    __in IUnknown *pIUserSurface,
    __in_range(0, DBL_MAX) double dpiX,
    __in_range(0, DBL_MAX) double dpiY,
    UINT uVersion,
    __in FrontBufferAvailableCallbackPtr pfnAvailable,
    bool isSoftwareFallbackEnabled,
    __deref_out CInteropDeviceBitmap **ppInteropDeviceBitmap
    )
{
    // Wrap the surface in an object that understands its D3D interface
    auto userSurface = CD3D12CopyManager::TryWrapUserSurface(pIUserSurface);
    if (!userSurface)
    {
        RRETURN(E_NOINTERFACE);
    }

    RRETURN(CreateInternal(
        std::move(userSurface),
        dpiX,
        dpiY,
        uVersion,
        pfnAvailable,
        isSoftwareFallbackEnabled,
        ppInteropDeviceBitmap
        ));
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::CreateFromSharedHandles
//
//  Synopsis:
//      Opens NT shared D3D12 resource and optional fence handles and creates a
//      CInteropDeviceBitmap.
//
//  Thread Affinity:
//      UI thread
//
//------------------------------------------------------------------------------
HRESULT
CInteropDeviceBitmap::CreateFromSharedHandles(
    __in HANDLE hSurfaceHandle,
    __in_opt HANDLE hFenceHandle,
    __in_range(0, DBL_MAX) double dpiX,
    __in_range(0, DBL_MAX) double dpiY,
    UINT uVersion,
    __in FrontBufferAvailableCallbackPtr pfnAvailable,
    bool isSoftwareFallbackEnabled,
    __deref_out CInteropDeviceBitmap **ppInteropDeviceBitmap
    )
{
    HRESULT hr = S_OK;
    const CDisplaySet *pDisplaySet = NULL;
    Microsoft::WRL::ComPtr<ID3D12Resource> pResource;
    Microsoft::WRL::ComPtr<ID3D12Fence> pFence;

    // Ensure the current display set has initialized D3D9on12 and populated WPF's
    // owned D3D12 devices before opening the shared NT handles.
    g_DisplayManager.GetCurrentDisplaySet(&pDisplaySet);

    IFC(CD3DModuleLoader::OpenSharedD3D12Handles(
        hSurfaceHandle,
        hFenceHandle,
        &pResource,
        &pFence));

    {
        auto userSurface = CD3D12CopyManager::WrapD3D12SurfaceWithFence(
            pResource.Get(),
            pFence.Get());
        if (!userSurface)
        {
            IFC(E_OUTOFMEMORY);
        }

        IFC(CreateInternal(
            std::move(userSurface),
            dpiX,
            dpiY,
            uVersion,
            pfnAvailable,
            isSoftwareFallbackEnabled,
            ppInteropDeviceBitmap
            ));
    }

Cleanup:
    ReleaseInterface(pDisplaySet);

    RRETURN(hr);
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::CreateInternal
//
//  Synopsis:
//      Validates wrapped user surface and creates a CInteropDeviceBitmap
//
//  Thread Affinity:
//      UI thread
//
//------------------------------------------------------------------------------
HRESULT
CInteropDeviceBitmap::CreateInternal(
    __in std::shared_ptr<ID3DUserProvidedSharedSurface> userSurface,
    __in_range(0, DBL_MAX) double dpiX,
    __in_range(0, DBL_MAX) double dpiY,
    UINT uVersion,
    __in FrontBufferAvailableCallbackPtr pfnAvailable,
    bool isSoftwareFallbackEnabled,
    __deref_out CInteropDeviceBitmap **ppInteropDeviceBitmap
    )
{
    HRESULT hr = S_OK;

    CD3DDeviceManager *pDeviceManager = CD3DDeviceManager::Get();
    CInteropDeviceBitmap *pInteropDeviceBitmap = NULL;
    const CDisplay *pFallbackDisplay = NULL;
    SIZE surfaceSize = {};
    LUID adapterLuid = {};
    MilPixelFormat::Enum pixelFormat = MilPixelFormat::Undefined;
    FrontBufferUpdateMethod method = NoneSupported;
    HRESULT hrLuid = S_OK;

    IFC(userSurface->CheckForInteropBitmapConstraints());

    IFC(userSurface->GetSize(surfaceSize));

    pixelFormat = userSurface->GetPixelFormat();
    if (pixelFormat == MilPixelFormat::Undefined)
    {
        IFC(WGXERR_UNSUPPORTEDPIXELFORMAT);
    }

    method = CInteropDeviceBitmap::GetUpdateMethod(userSurface.get());
    if (method == NoneSupported)
    {
        IFC(WGXERR_D3DI_INVALIDSURFACEDEVICE);
    }

    //
    // MSAA is supported in shared surface modes: SharedSurfaceOn9Only resolves via StretchRect,
    // and SharedSurfaceOn12 resolves via DIRECT-queue ResolveSubresource / ResolveSubresourceRegion.
    // Software readback (GetRenderTargetData) does not support MSAA surfaces.
    //
    if (userSurface->IsMultisampled() &&
        method != SharedSurfaceOn9Only &&
        method != SharedSurfaceOn12)
    {
        IFC(WGXERR_D3DI_INVALIDANTIALIASINGSETTINGS);
    }

    //
    // Adapter numbers in D3D9 aren't always equivalent across device objects.
    // Match adapters using their LUID; for non-Ex D3D9 surfaces (Software mode),
    // resolve the display via monitor lookup to get the display's adapter LUID.
    //
    hrLuid = userSurface->GetAdapterLuid(&adapterLuid);
    if (FAILED(hrLuid))
    {
        if (method != Software)
        {
            IFC(hrLuid);
        }

        if (SUCCEEDED(GetDisplayFromUserSurface(userSurface.get(), adapterLuid, &pFallbackDisplay)) &&
            pFallbackDisplay)
        {
            adapterLuid = pFallbackDisplay->GetLUID();
        }
    }

    pInteropDeviceBitmap = new CInteropDeviceBitmap(
        uVersion,
        pfnAvailable,
        isSoftwareFallbackEnabled,
        static_cast<UINT>(surfaceSize.cx),
        static_cast<UINT>(surfaceSize.cy),
        pixelFormat,
        method,
        adapterLuid,
        std::move(userSurface)
        );
    IFCOOM(pInteropDeviceBitmap);
    pInteropDeviceBitmap->AddRef();

    IFC(pInteropDeviceBitmap->SetResolution(dpiX, dpiY));
    IFC(pInteropDeviceBitmap->m_cs.Init());
    IFC(pDeviceManager->AddAdapterStatusListener(pInteropDeviceBitmap));

    *ppInteropDeviceBitmap = pInteropDeviceBitmap;  // steal ref
    pInteropDeviceBitmap = NULL;

Cleanup:
    ReleaseInterface(pFallbackDisplay);
    ReleaseInterface(pInteropDeviceBitmap);

    CD3DDeviceManager::Release();

    RRETURN(hr);
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::CInteropDeviceBitmap
//
//  Synopsis:
//      Ctor
//
//  Thread Affinity:
//      UI thread
//
//------------------------------------------------------------------------------
CInteropDeviceBitmap::CInteropDeviceBitmap(
    UINT uVersion,
    __in FrontBufferAvailableCallbackPtr pfnAvailable,
    bool isSoftwareFallbackEnabled,
    __in_range(0, SURFACE_RECT_MAX) UINT uWidth,
    __in_range(0, SURFACE_RECT_MAX) UINT uHeight,
    MilPixelFormat::Enum fmtPixel,
    FrontBufferUpdateMethod oUpdateMethod,
    LUID adapterLuid,
    __in std::shared_ptr<ID3DUserProvidedSharedSurface> userSurface
    )
    : 
    CDeviceBitmap(uWidth, uHeight, fmtPixel),
    m_userSurface(userSurface), m_cUserDirtyRects(0), m_uVersion(uVersion),
    m_pfnAvailable(pfnAvailable), m_fIsSoftwareFallbackEnabled(isSoftwareFallbackEnabled), 
    m_oUpdateMethod(oUpdateMethod), m_fIsHwRenderingDisabled(false),
    m_adapterLuid(adapterLuid), m_pISoftwareBitmap(NULL)
{
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::~CInteropDeviceBitmap
//
//  Synopsis:
//      Dtor
//
//  Thread Affinity:
//      UI or Render thread
//
//------------------------------------------------------------------------------
CInteropDeviceBitmap::~CInteropDeviceBitmap()
{
    CD3DDeviceManager *pDeviceManager = CD3DDeviceManager::Get();
    pDeviceManager->RemoveAdapterStatusListener(this);
    CD3DDeviceManager::Release();

    ReleaseInterface(m_pISoftwareBitmap);
    m_userSurface.reset(); 
    m_cs.DeInit();
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::Detach
//
//  Synopsis:
//      Disassociates this bitmap from its managed D3DImage
//
//  Thread Affinity:
//      UI thread
//
//------------------------------------------------------------------------------
void
CInteropDeviceBitmap::Detach()
{
    CGuard<CCriticalSection> oGuard(m_cs);

    //
    // Release now so the user can immediately reclaim his surface. Unlike 
    // NotifyAdapterStatus, we don't delete our realizations because we still
    // need to display the front buffer
    //
    m_userSurface.reset();

    //
    // We won't remove ourselves from listening to the device manager until 
    // destruction, but nulling out the callback will prevent managed code
    // from being notified
    //
    m_pfnAvailable = NULL;
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::NotifyAdapterStatus
//
//  Synopsis:
//      Takes lock because it's public and forwards to internal implementation
//
//  Thread Affinity:
//      Render thread
//
//------------------------------------------------------------------------------
void 
CInteropDeviceBitmap::NotifyAdapterStatus(UINT uAdapter, bool fIsValid)
{
    CGuard<CCriticalSection> oGuard(m_cs);

    NotifyAdapterStatusInternal(uAdapter, fIsValid);
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::NotifyAdapterStatusInternal
//
//  Synopsis:
//      Calls back to the associated D3DImage on the UI thread to update it on
//      the status of the adapter
//
//  Thread Affinity:
//      Render thread
//
//------------------------------------------------------------------------------
void 
CInteropDeviceBitmap::NotifyAdapterStatusInternal(UINT uAdapter, bool fIsValid)
{
    auto deviceManager = CD3DDeviceManager::Get();
    INT adapterId = -1;

    if (SUCCEEDED(deviceManager->GetAdapterIdFromLuid(m_adapterLuid, &adapterId)) &&
        adapterId >= 0 &&
        uAdapter == static_cast<UINT>(adapterId))
    {
        HandleAdapterStatusChange(fIsValid);
    }

    CD3DDeviceManager::Release();
}

void
CInteropDeviceBitmap::HandleAdapterStatusChange(bool fIsValid)
{
    if (!fIsValid)
    {
        // We must release the user's surface so he can recover his device. If software fallback is enabled, we'll
        // release the surface when the user explicitly calls SetBackBuffer on D3DImage again with a null value.
        // It's the user's responsibility to check for device loss.
        if (m_fIsSoftwareFallbackEnabled)
        {
            // Fall back to software and keep the user's surface around.
            IGNORE_HR(CopyToSoftwareBitmap(&m_pISoftwareBitmap));
        }
        else
        {
            m_userSurface.reset();
        }

        //
        //  Release ALL hw realizations
        //
        //  We may have hw realizations on other devices dependent upon our primary color
        //  source (front buffer) via shared handle or BitBlt. Since we lost the front buffer,
        //  release every color source.
        //
        ReleaseResources();

        // Never gets set to false again because next SetBackBuffer will create new bitmap,
        // unless software fallback is enabled.
        m_fIsHwRenderingDisabled = true;
    }
    else if (m_fIsSoftwareFallbackEnabled)
    {
        m_fIsHwRenderingDisabled = false;
    }

    if (m_pfnAvailable)
    {
        (*m_pfnAvailable)(fIsValid, m_uVersion);
    }
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::AddUserDirtyRect
//
//  Synopsis:
//      Adds "rc" to the list of rects to be copied from the user's buffer to 
//      our buffer during present.
//
//      IMPORTANT: More than 5 rects and we'll union them together for performance reasons.
//                 This means the area between dirty rects MUST be valid.
//
//      NOTE: This is called AddUserDirtyRect to prevent shadowing of 
//            IWGXBitmap::AddDirtyRect
//
//  Thread Affinity:
//      UI thread
//
//------------------------------------------------------------------------------
HRESULT
CInteropDeviceBitmap::AddUserDirtyRect(__in const CMilRectU &rc)
{
    CGuard<CCriticalSection> oGuard(m_cs);

    HRESULT hr = S_OK;
    const CMilRectU rcBounds(0, 0, m_nWidth, m_nHeight, XYWH_Parameters);
    
    if (!rcBounds.DoesContain(rc))
    {
        IFC(E_INVALIDARG);
    }

    for (UINT i = 0; i < m_cUserDirtyRects; ++i)
    {
        if (m_rgUserDirtyRects[i].DoesContain(rc))
        {
            // Dirty rect already in list, we're done
            goto Cleanup;
        }
    }    
    
    if (m_cUserDirtyRects >= c_maxBitmapDirtyListSize)
    {
        // Collapse dirty list to a single large rect (including new rect)
        while (m_cUserDirtyRects > 1)
        {
            m_rgUserDirtyRects[0].Union(m_rgUserDirtyRects[--m_cUserDirtyRects]);
        }
        m_rgUserDirtyRects[0].Union(rc);

        Assert(m_cUserDirtyRects == 1);
    }
    else
    { 
        m_rgUserDirtyRects[m_cUserDirtyRects++] = rc;
    }

Cleanup:
    RRETURN(hr);
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::Present
//
//  Synopsis:
//      Copies the user dirty rects from the user's back buffer to our front
//      buffer. Also lazily creates our front buffer
//
//      IMPORTANT: This should only be called by the D3DImage resource because 
//                 the resource synchronizes with the UI thread
//
//  Thread Affinity:
//      Render thread
//
//------------------------------------------------------------------------------
HRESULT
CInteropDeviceBitmap::Present(UINT64 fenceValue)
{
    CGuard<CCriticalSection> oGuard(m_cs);

    HRESULT hr = S_OK;

    Assert(m_cUserDirtyRects > 0);

    CleanupInvalidSource();

    //
    // The user may have ignored our rendering disabled notification and continued 
    // to render so let's silently fail until we get a valid surface again.
    //
    if (!m_fIsHwRenderingDisabled && m_userSurface)
    {
        if (!m_poDeviceBitmapInfo)
        {
            IFC(CreateFrontBuffer());
        }
        
        IFC(UpdateFrontBuffer(fenceValue));

        if (!m_fIsHwRenderingDisabled)
        {
            // Hardware copy succeeded. Make sure we release the last software bitmap if one exists.
            // (The value of m_fIsHwRenderingDisabled may change during the CreateFrontBuffer call.)
            ReleaseInterface(m_pISoftwareBitmap);
        }
    }

Cleanup:
    //
    //    Present failures
    //
    // Present could fail for a lot of reasons, but we don't want to bring down the app if 
    // device lost happens during this process. Since we don't trust D3D to return the right
    // HRESULT at device lost, we'll ignore all D3D failures. This may hide bugs, but we can enable 
    // breaking with a regkey if we have a repro.
    //
    // OOVM is not something that'll happen from device lost, but we don't have a good way to
    // message that back to the user on the UI thread. If we return OOVM now it'll crash the app.
    // So we'll ignore it and hopefully OOVM will happen again during render and then composition
    // can fallback to SW.
    //
    if (IsD3DFailure(hr))
    {
        MilUnexpectedError(hr, TEXT("CInteropDeviceBitmap::Present D3D failure"));

        hr = S_OK;
    }

    if (m_userSurface && m_fIsHwRenderingDisabled && m_fIsSoftwareFallbackEnabled)
    {
        // If software fallback is enabled and the front buffer is unavailable, we try to fall back to
        // software no matter what.
        IGNORE_HR(CopyToSoftwareBitmap(&m_pISoftwareBitmap));
    }

    RRETURN(hr);
}


//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::CreateFrontBuffer
//
//  Synopsis:
//      Helper method to create our front buffer on the same adapter as the 
//      user's surface
//
//  Returns:      
//      S_OK if the front buffer is created or we haven't created our device
//      for the given adapter yet
//
//  Thread Affinity:
//      Render thread
//
//------------------------------------------------------------------------------
HRESULT
CInteropDeviceBitmap::CreateFrontBuffer()
{
    HRESULT hr = S_OK;

    const CDisplay *pDisplay = NULL;
    CD3DDeviceLevel1 *pD3DDevice = NULL;
    CD3DDeviceManager *pDeviceManager = CD3DDeviceManager::Get();
    CHwBitmapCache *pCache = NULL;
    HANDLE hSharedHandle = NULL;
    CHwDeviceBitmapColorSource *pDBCS = NULL;
    const CMilRectU rcBounds(0, 0, m_nWidth, m_nHeight, XYWH_Parameters);
    bool fSucceeded = false;
    INT adapterId = -1;
    
    Assert(!m_poDeviceBitmapInfo);

    //
    // We don't want GetD3DDeviceAndPresentParams() to create a device. A device won't exist 
    // if composition hasn't created render targets or if it's lost. In that case, notify the
    // D3DImage and silently fail. Later, when we end up creating our device, we'll get
    // the Notify, send true to the D3DImage, and the user will set a new back buffer
    //
    if (SUCCEEDED(pDeviceManager->GetAdapterIdFromLuid(m_adapterLuid, &adapterId)) &&
        adapterId >= 0 &&
        pDeviceManager->DoesWindowedHwDeviceExist(static_cast<UINT>(adapterId)))
    {
        IFC(GetDisplayFromUserDevice(&pDisplay));

        IFC(pDeviceManager->GetD3DDeviceAndPresentParams(
            GetDesktopWindow(),   // hwnd doesn't matter for non-fullscreen
            MilRTInitialization::Default,
            pDisplay,
            D3DDEVTYPE_HAL,
            &pD3DDevice,
            NULL,
            NULL
            ));

        {
            ENTER_DEVICE_FOR_SCOPE(*pD3DDevice);

            IFC(CHwBitmapCache::GetCache(
                pD3DDevice,
                this,
                /* pICacheAlternate = */ NULL,
                /* fSetResourceRequired = */ true,
                &pCache
                ));

            switch (m_oUpdateMethod)
            {
                case SharedSurfaceOn12:
                case SharedSurfaceOn9Only:
                    IFC(pCache->CreateSharedColorSource(
                        m_PixelFormat,
                        rcBounds,
                        pDBCS,
                        &hSharedHandle
                        ));
                    break;

                // For software copy, we could go with either color source, but we'll go with
                // a standard DBCS because it's more efficient (not lockable)
                case Software:
                    IFC(pCache->CreateSharedColorSource(
                        m_PixelFormat,
                        rcBounds,
                        pDBCS,
                        NULL            // pSharedHandle
                        ));
                    break;

                default:
                    RIP("unhandled enum value");
                    break;
            }

            IFC(SetDeviceBitmapColorSource(
                hSharedHandle,
                pDBCS
                ));
        }

        fSucceeded = true;
    }

Cleanup:
    ReleaseInterface(pD3DDevice);
    ReleaseInterfaceNoNULL(pDisplay);  
    ReleaseInterfaceNoNULL(pCache);
    ReleaseInterfaceNoNULL(pDBCS);
    CD3DDeviceManager::Release();

    HandleAdapterStatusChange(fSucceeded);
    
    RRETURN(hr);
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::GetDisplayFromUserSurface
//
//  Synopsis:
//      Helper function that extracts the matching display for a wrapped user
//      D3D9, D3D11, or D3D12 surface.
//
//------------------------------------------------------------------------------
/* static */ HRESULT
CInteropDeviceBitmap::GetDisplayFromUserSurface(
    __in ID3DUserProvidedSharedSurface *pUserSurface,
    LUID adapterLuid,
    __deref_out const CDisplay **ppDisplay
    )
{
    Assert(pUserSurface);

    HRESULT hr = S_OK;
    const CDisplaySet *pDisplaySet = NULL;
    Microsoft::WRL::ComPtr<IDirect3DSurface9> pSurface9;

    g_DisplayManager.GetCurrentDisplaySet(&pDisplaySet);
    if (!pDisplaySet)
    {
        IFC(WGXERR_NO_HARDWARE_DEVICE);
    }

    // For D3D9 surfaces, prefer the adapter's HMONITOR directly (matching legacy behavior).
    if (SUCCEEDED(pUserSurface->GetUserSurfaceNoRef()->QueryInterface(IID_PPV_ARGS(&pSurface9))))
    {
        Microsoft::WRL::ComPtr<IDirect3DDevice9> pDevice9;
        Microsoft::WRL::ComPtr<IDirect3D9> pD3D9;
        D3DCAPS9 caps = {};
        if (SUCCEEDED(pSurface9->GetDevice(&pDevice9)) &&
            SUCCEEDED(pDevice9->GetDirect3D(&pD3D9)) &&
            SUCCEEDED(pDevice9->GetDeviceCaps(&caps)))
        {
            HMONITOR hMon = pD3D9->GetAdapterMonitor(caps.AdapterOrdinal);
            UINT uDisplayIndex = 0;
            if (hMon != NULL &&
                SUCCEEDED(pDisplaySet->GetDisplayIndexFromMonitor(hMon, uDisplayIndex)))
            {
                IFC(pDisplaySet->GetDisplay(uDisplayIndex, ppDisplay));
                goto Cleanup;
            }
        }
    }

    // Match by adapter LUID (covers D3D11, D3D12, and headless/unattached D3D9Ex adapters).
    if (adapterLuid.HighPart != 0 || adapterLuid.LowPart != 0)
    {
        UINT cDisplays = pDisplaySet->GetDisplayCount();
        for (UINT i = 0; i < cDisplays; ++i)
        {
            LUID displayLuid = pDisplaySet->Display(i)->GetLUID();
            if (displayLuid.HighPart == adapterLuid.HighPart &&
                displayLuid.LowPart == adapterLuid.LowPart)
            {
                IFC(pDisplaySet->GetDisplay(i, ppDisplay));
                goto Cleanup;
            }
        }
    }

    // Fall back to the primary monitor's display.
    {
        HMONITOR hMon = ::MonitorFromWindow(NULL, MONITOR_DEFAULTTOPRIMARY);
        UINT uDisplayIndex = 0;
        IFC(pDisplaySet->GetDisplayIndexFromMonitor(hMon, uDisplayIndex));
        IFC(pDisplaySet->GetDisplay(uDisplayIndex, ppDisplay));
    }

Cleanup:
    ReleaseInterface(pDisplaySet);

    RRETURN(hr);
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::GetDisplayFromUserDevice
//
//  Synopsis:
//      Helper function that extracts the matching display for the user's device
//
//  Thread Affinity:
//      Render thread
//
//------------------------------------------------------------------------------
HRESULT
CInteropDeviceBitmap::GetDisplayFromUserDevice(
    __deref_out const CDisplay **ppDisplay
    )
{
    Assert(m_userSurface);
    RRETURN(GetDisplayFromUserSurface(m_userSurface.get(), m_adapterLuid, ppDisplay));
}


//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::UpdateFrontBuffer
//
//  Synopsis:
//      Copies accumulated user dirty rects to the front buffer color source.
//
//  Thread Affinity:
//      Render thread
//
//------------------------------------------------------------------------------

HRESULT 
CInteropDeviceBitmap::UpdateFrontBuffer(UINT64 fenceValue)
{
    Assert(m_cUserDirtyRects > 0);
    
    HRESULT hr = S_OK;

    if (m_poDeviceBitmapInfo)
    {
        Assert(m_poDeviceBitmapInfo->m_pbcs);
        Assert(m_poDeviceBitmapInfo->m_pbcs->IsValid());
        
        IFC(m_poDeviceBitmapInfo->m_pbcs->UpdateSurface(
            m_cUserDirtyRects,
            m_rgUserDirtyRects,
            m_userSurface.get(),
            fenceValue
            ));

        // Update bitmap validity and dirty it for cross adapter purposes
        for (UINT i = 0; i < m_cUserDirtyRects; ++i)
        {
            AddUpdateRect(m_rgUserDirtyRects[i]);
        }

        // Dirty rect processing complete
        m_cUserDirtyRects = 0;
    }

Cleanup:    
    RRETURN(hr);
}


//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::TryCreateDependentDeviceColorSource
//
//  Synopsis:
//      Potentially creates a color source on the new device that will be 
//      dependent upon our front buffer.
//
//  Thread Affinity:
//      Render thread
//
//------------------------------------------------------------------------------
bool 
CInteropDeviceBitmap::TryCreateDependentDeviceColorSource(
    __in const LUID &luidNewDevice,
    __in CHwBitmapCache *pNewCache
    )
{
    CGuard<CCriticalSection> oGuard(m_cs);
    
    HRESULT hr = S_OK;
    CHwDeviceBitmapColorSource *pDBCS = NULL;
    const CMilRectU rcBounds(0, 0, m_nWidth, m_nHeight, XYWH_Parameters);
    bool fCreated = false;

    CleanupInvalidSource();

    if (m_poDeviceBitmapInfo && !m_fIsHwRenderingDisabled)
    {
        switch (m_oUpdateMethod)
        {
            case SharedSurfaceOn12:
            case SharedSurfaceOn9Only:
                if (luidNewDevice == m_adapterLuid && m_poDeviceBitmapInfo->m_hShared)
                {
                    IFC(pNewCache->CreateSharedColorSource(
                        m_PixelFormat,
                        rcBounds,
                        pDBCS,
                        &m_poDeviceBitmapInfo->m_hShared
                        ));

                    // Since we're sharing a handle with the up-to-date front buffer, 
                    // everything is valid and updates happen automatically
                    pDBCS->UpdateValidBounds(rcBounds);

                    fCreated = true;
                }
                break;

            case Software:
                //
                // Future Consideration:   WDDM could share surfaces here
                //
                // Just because software copy happens from back to front doesn't mean software
                // copy has to happen cross monitor. We could share the front buffer's handle onto
                // the other monitor, assuming same LUID.
                //
                // See below comment about why doing nothing here is okay.
                //
                break;

            case NoneSupported:
                break;

            default:
                RIP("unhandled case");
                break;
        }
    }

    //
    //  We will have not created a dependent color source if...
    //      1) WDDM and different video cards
    //      2) Software copying is our only option
    //      3) Something went wrong
    //
    //  Failure to create a dependent color source will result in a normal CHwBitmapColorSource
    //  being created and it will pull from the front buffer through software
    //

Cleanup:
    ReleaseInterfaceNoNULL(pDBCS);

    return fCreated;
}


//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::GetAsSoftwareBitmap
//
//  Synopsis:
//      Creates a software bitmap from the back buffer's contents. If we can't
//      read for any reason, return failure and the UI thread will deal with
//      it as it wishes.
//
//  Thread Affinity:
//      UI thread
//
//------------------------------------------------------------------------------

HRESULT
CInteropDeviceBitmap::GetAsSoftwareBitmap(
    __deref_out IWICBitmapSource **ppIBitmapSource
    )
{
    CGuard<CCriticalSection> oGuard(m_cs);
    
    HRESULT hr = S_OK;
    IWGXBitmap *pBitmap = NULL;

    IFC(CopyToSoftwareBitmap(&pBitmap));

    // If reading the back buffer failed, we could read from the front buffer but this
    // is called from the UI thread and there are serious concerns about thread safety

    IFC(WrapInClosestBitmapInterface(pBitmap, ppIBitmapSource));

Cleanup:
    ReleaseInterface(pBitmap);

    RRETURN(hr);
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::CopyToSoftwareBitmap
//
//  Synopsis:
//      Copies to a software bitmap from the back buffer's contents. Creates a 
//      new bitmap if *ppBitmap is NULL, otherwise copies to the existing bitmap.
//
//  Thread Affinity:
//      UI or render thread
//
//------------------------------------------------------------------------------

HRESULT
CInteropDeviceBitmap::CopyToSoftwareBitmap(__deref_inout IWGXBitmap **ppBitmap)
{
    CGuard<CCriticalSection> oGuard(m_cs);

    HRESULT hr = S_OK;
    CSystemMemoryBitmap *pSystemMemoryBitmap = NULL;
    IWGXBitmap *pBitmap = NULL; // Does not get released. Not an actual ref.
    IWGXBitmapLock *pLock = NULL;
    const CMilRectU rcFull(0, 0, m_nWidth, m_nHeight, XYWH_Parameters);
    Microsoft::WRL::ComPtr<IDirect3DSurface9> pIUserSurface9;

    if (!m_userSurface)
    {
        IFC(E_FAIL);
    }

    if (FAILED(m_userSurface->GetUserSurfaceNoRef()->QueryInterface(IID_PPV_ARGS(&pIUserSurface9))))
    {
        IFC(WGXERR_UNSUPPORTED_OPERATION);
    }

    pBitmap = *ppBitmap;
    if (pBitmap == NULL)
    {
        // Allocate a new bitmap.
        IFC(CSystemMemoryBitmap::Create(
            m_nWidth,
            m_nHeight,
            m_PixelFormat,
            /* fClear = */ FALSE,  // No clear needed as we're about to fill the entire bitmap
            /* fDynamic = */ FALSE,
            &pSystemMemoryBitmap
            ));

        pBitmap = pSystemMemoryBitmap;
    }

    IFC(pBitmap->Lock(NULL, MilBitmapLock::Write, &pLock));

    BYTE *pData;
    UINT cbBitmap;
    UINT cbStride;
    IFC(pLock->GetStride(&cbStride));
    IFC(pLock->GetDataPointer(&cbBitmap, &pData));

    Assert(cbBitmap == cbStride * m_nHeight);

    IFC(ReadRenderTargetIntoSysMemBuffer(
        pIUserSurface9.Get(),
        rcFull,
        m_PixelFormat,
        cbStride,
        DBG_ANALYSIS_PARAM_COMMA(cbBitmap)
        pData
        ));

    if (pSystemMemoryBitmap != NULL)
    {
        *ppBitmap = pSystemMemoryBitmap;
        pSystemMemoryBitmap = NULL;
    }

Cleanup:
    ReleaseInterface(pLock);
    ReleaseInterface(pSystemMemoryBitmap);

    RRETURN(hr);
}

//+-----------------------------------------------------------------------------
//
//  Method:
//      CInteropDeviceBitmap::GetSoftwareBitmapSource
//
//  Synopsis:
//      Gets the last software copy of the user's surface if it exists.
//
//  Thread Affinity:
//      Render thread
//
//------------------------------------------------------------------------------

HRESULT
CInteropDeviceBitmap::GetSoftwareBitmapSource(__deref_out IWGXBitmapSource **ppBitmapSource)
{
    CGuard<CCriticalSection> oGuard(m_cs);

    HRESULT hr = S_OK;

    *ppBitmapSource = NULL;

    if (m_pISoftwareBitmap != NULL)
    {
        IFC(m_pISoftwareBitmap->QueryInterface(IID_IWGXBitmapSource, reinterpret_cast<void **>(ppBitmapSource)));
    }

Cleanup:
    RRETURN(hr);
}

