// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.


//+-----------------------------------------------------------------------------
//

struct ID3DUserProvidedSharedSurface;

//
//      DeviceBitmap used by D3DImage 
//
//------------------------------------------------------------------------------

MtExtern(CInteropDeviceBitmap);

class CInteropDeviceBitmap : 
    public CDeviceBitmap,
    public IAdapterStatusListener
{
public:

    // fIsFrontBufferAvailable is a BOOL because the pointer will come from managed code
    // and bool has ambiguous size
    typedef void (*FrontBufferAvailableCallbackPtr)(
        BOOL fIsFrontBufferAvailable,
        UINT uVersion
        );
    
    override ~CInteropDeviceBitmap();
    
    static HRESULT Create(
        __in IUnknown *pIUserSurface,
        __in_range(0, DBL_MAX) double dpiX,
        __in_range(0, DBL_MAX) double dpiY,
        UINT uVersion,
        __in FrontBufferAvailableCallbackPtr pfnAvailable,
        bool isSoftwareFallbackEnabled,
        __deref_out CInteropDeviceBitmap **ppInteropDeviceBitmap
        );

    static HRESULT CreateFromSharedHandles(
        __in HANDLE hSurfaceHandle,
        __in_opt HANDLE hFenceHandle,
        __in_range(0, DBL_MAX) double dpiX,
        __in_range(0, DBL_MAX) double dpiY,
        UINT uVersion,
        __in FrontBufferAvailableCallbackPtr pfnAvailable,
        bool isSoftwareFallbackEnabled,
        __deref_out CInteropDeviceBitmap **ppInteropDeviceBitmap
        );

    HRESULT AddUserDirtyRect(__in const CMilRectU &rc);

    HRESULT Present(UINT64 fenceValue = 0);

    void Detach();

    override void NotifyAdapterStatus(UINT uAdapter, bool fIsValid);

    override bool TryCreateDependentDeviceColorSource(
        __in const LUID &luidNewDevice,
        __in CHwBitmapCache *pNewCache
        );

    bool IsHwRenderingDisabled() const { CGuard<CCriticalSection> oGuard(m_cs); return m_fIsHwRenderingDisabled; }
    bool IsSoftwareFallbackEnabled() const { CGuard<CCriticalSection> oGuard(m_cs); return m_fIsSoftwareFallbackEnabled; }

    HRESULT GetAsSoftwareBitmap(__deref_out IWICBitmapSource **ppIBitmapSource);
    HRESULT GetSoftwareBitmapSource(__deref_out IWGXBitmapSource **ppBitmapSource);

    DECLARE_METERHEAP_ALLOC(ProcessHeap, Mt(CInteropDeviceBitmap));

protected:
    enum FrontBufferUpdateMethod
    {
        // The front and back buffers exist on the same D3D12 device and the copy can be synchronized with fences
        SharedSurfaceOn12,
        // Front buffer's handle will be opened on the back buffer's device and StretchRect'd
        SharedSurfaceOn9Only,
        // Back buffer will be copied to front buffer through software
        Software,
        // The surface has no supported update method
        NoneSupported
    };
    
    CInteropDeviceBitmap(
        UINT uVersion,
        __in FrontBufferAvailableCallbackPtr pfnAvailable,
        bool isSoftwareFallbackEnabled,
        __in_range(0, SURFACE_RECT_MAX) UINT uWidth,
        __in_range(0, SURFACE_RECT_MAX) UINT uHeight,
        MilPixelFormat::Enum fmtPixel,
        FrontBufferUpdateMethod oUpdateMethod,
        LUID adapterLuid,
        __in std::shared_ptr<ID3DUserProvidedSharedSurface> userSurface
        );

private:
    static HRESULT CreateInternal(
        __in std::shared_ptr<ID3DUserProvidedSharedSurface> userSurface,
        __in_range(0, DBL_MAX) double dpiX,
        __in_range(0, DBL_MAX) double dpiY,
        UINT uVersion,
        __in FrontBufferAvailableCallbackPtr pfnAvailable,
        bool isSoftwareFallbackEnabled,
        __deref_out CInteropDeviceBitmap **ppInteropDeviceBitmap
        );

    static FrontBufferUpdateMethod GetUpdateMethod(
        const ID3DUserProvidedSharedSurface* userSurface
        );

    static HRESULT GetDisplayFromUserSurface(
        __in ID3DUserProvidedSharedSurface* pUserSurface,
        LUID adapterLuid,
        __deref_out const CDisplay **ppDisplay
        );

    HRESULT UpdateFrontBuffer(UINT64 fenceValue);

    HRESULT CreateFrontBuffer();
    HRESULT GetDisplayFromUserDevice(__deref_out const CDisplay **ppDisplay);

    void NotifyAdapterStatusInternal(UINT uAdapter, bool fIsValid);
    void HandleAdapterStatusChange(bool fIsValid);

    HRESULT CopyToSoftwareBitmap(__deref_inout IWGXBitmap **ppBitmap);

    //
    // Critical section that is entered by all public APIs. Just about every bit of private data
    // below can be accessed from either thread.
    //
    mutable CCriticalSection m_cs;

    // Will be NULL after Detach() or NotifyAdapterStatus(m_uAdapter, false)
    std::shared_ptr<ID3DUserProvidedSharedSurface> m_userSurface;

    FrontBufferAvailableCallbackPtr m_pfnAvailable;
    UINT m_uVersion;
    
    //
    // Unfortunately we need to keep a second set of dirty rects. This
    // set of dirty rects is used to copy from the user's surface to
    // our main color source each Present(). The IWGXBitmap dirty rects
    // are always accumulated but only used for copying our main color 
    // source to a different color source on another adapter. 
    //
    enum { c_maxBitmapDirtyListSize = 5 };
    CMilRectU m_rgUserDirtyRects[c_maxBitmapDirtyListSize];
    UINT m_cUserDirtyRects;  

    LUID m_adapterLuid;

    FrontBufferUpdateMethod m_oUpdateMethod;
    
    // A disabled CInteropDeviceBitmap has no front buffer. It will never
    // be enabled again unless software fallback is enabled.
    bool m_fIsHwRenderingDisabled;

    bool m_fIsSoftwareFallbackEnabled;

    // Software copy of the user's surface. NULL unless software fallback is enabled
    // and the front buffer is unavailable.
    IWGXBitmap *m_pISoftwareBitmap;
};


