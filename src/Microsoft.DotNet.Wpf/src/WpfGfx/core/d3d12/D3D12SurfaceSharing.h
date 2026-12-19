// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

#include "D3D12RenderTargetBase.h"

// Native backing for System.Windows.Interop.GraphicsSurfaceImage (D3DImage v2).
// Manages a multi-surface flip chain of shared D3D12/D3D11 textures with bidirectional
// GPU-to-GPU ID3D12Fence synchronization and zero-copy D2D/3D/ShaderEffect sampling
// via ID3D12BackedBitmap.
class CD3D12SharedSurfaceSet :
    public CBaseWGXBitmap,
    public ID3D12BackedBitmap
{
public:
    typedef void (WINAPI *PFN_FrontBufferAvailableCallback)(
        BOOL fIsFrontBufferAvailable,
        UINT uVersion
        );

    typedef void (WINAPI *PFN_AdapterChangedCallback)(
        INT64 oldAdapterLuid,
        INT64 newAdapterLuid,
        BOOL fIsSoftwareAdapter
        );

    enum class AlphaMode : UINT32
    {
        Premultiplied = 0,
        Ignore = 1,
        Straight = 2,
    };

    enum class PresentMode : UINT32
    {
        FlipChainZeroCopy = 0,
        CopyDirtyRects = 1,
    };

    struct SurfaceDescriptor
    {
        UINT32 Width;
        UINT32 Height;
        UINT32 DxgiFormat;
        UINT32 AlphaMode;
        UINT32 SampleCount;
        UINT32 PresentMode;
        double DpiX;
        double DpiY;
    };

    static HRESULT Create(
        double dpiX,
        double dpiY,
        UINT uVersion,
        PFN_FrontBufferAvailableCallback pfnAvailable,
        PFN_AdapterChangedCallback pfnAdapterChanged,
        bool fEnableSoftwareFallback,
        CD3D12SharedSurfaceSet **ppSurfaceSet
        );

    DECLARE_COM_BASE;

    // Lifecycle & adapter queries (UI thread safe)
    void Detach();
    void OpenHatches();
    void UnblockPendingProducerWaits();
    static void OpenAllHatches();
    static void UnblockAllPendingProducerWaits();
    HRESULT GetAdapterInfo(INT64 *pAdapterLuid, BOOL *pfIsSoftwareAdapter, BOOL *pfIsAvailable);
    HRESULT GetNativeDevice(ID3D12Device **ppDevice);

    // Fence management (UI thread safe)
    HRESULT SetProducerFenceHandle(HANDLE hFenceNtHandle, UINT64 lastPresentSequenceOnPreviousFence = 0);
    HRESULT DuplicateReleaseFenceHandle(HANDLE *phOutNtHandle);
    UINT64 GetCompletedReleaseFenceValue();

    // Slot registration (UI thread safe)
    HRESULT RegisterSurfaceHandle(
        UINT32 slotId,
        HANDLE hSurfaceNtHandle,
        const SurfaceDescriptor &desc
        );

    HRESULT RegisterDirect3D12Resource(
        UINT32 slotId,
        IUnknown *pD3D12Resource,
        const SurfaceDescriptor &desc
        );

    // Composition-thread (and sync-channel) presentation & unregistration
    HRESULT ProcessPresent(
        UINT32 slotId,
        UINT32 prevSlotId,
        UINT64 producerFenceValue,
        UINT64 releaseFenceValue,
        UINT64 presentSequence,
        const MilRectL *pDirtyRects,
        UINT32 dirtyRectCount
        );

    HRESULT ProcessUnregister(
        UINT32 slotId,
        UINT64 releaseFenceValue
        );

    bool HasContent() const;
    HRESULT GetAsSoftwareBitmap(IWICBitmapSource **ppIBitmapSource);

    // IWGXBitmapSource
    STDMETHOD(GetSize)(__out_ecount(1) UINT *puWidth, __out_ecount(1) UINT *puHeight) override;
    STDMETHOD(GetPixelFormat)(__out_ecount(1) MilPixelFormat::Enum *pPixelFormat) override;
    STDMETHOD(GetResolution)(__out_ecount(1) double *pDpiX, __out_ecount(1) double *pDpiY) override;
    STDMETHOD(CopyPalette)(__in_ecount(1) IWICPalette *pIPalette) override;
    STDMETHOD(CopyPixels)(
        __in_ecount_opt(1) const WICRect *prc,
        __in UINT cbStride,
        __in UINT cbBufferSize,
        __out_ecount(cbBufferSize) BYTE *pvPixels
        ) override;

    // IWGXBitmap
    STDMETHOD(Lock)(
        __in_ecount_opt(1) const WICRect *prcLock,
        __in DWORD dwFlags,
        __deref_out_ecount(1) IWGXBitmapLock **ppILock
        ) override;
    STDMETHOD(SetPalette)(__in_ecount(1) IWICPalette *pIPalette) override;
    STDMETHOD(SetResolution)(__in double dpiX, __in double dpiY) override;

    // ID3D12BackedBitmap
    STDMETHOD(GetD2DBitmapForContext)(
        ID2D1DeviceContext *pContext,
        ID2D1Bitmap1 **ppBitmap
        ) override;

    STDMETHOD(GetD2DImageForContext)(
        ID2D1DeviceContext *pContext,
        ID2D1Image **ppImage,
        bool *pfIsCommandList
        ) override;

    STDMETHOD(GetD3D11Texture)(
        ID3D11Texture2D **ppTexture
        ) override;

    STDMETHOD(FlushSourceRenderTarget)() override;

protected:
    CD3D12SharedSurfaceSet();
    virtual ~CD3D12SharedSurfaceSet();

    HRESULT Initialize(
        double dpiX,
        double dpiY,
        UINT uVersion,
        PFN_FrontBufferAvailableCallback pfnAvailable,
        PFN_AdapterChangedCallback pfnAdapterChanged,
        bool fEnableSoftwareFallback
        );

    STDMETHOD(HrFindInterface)(__in_ecount(1) REFIID riid, __deref_out void **ppv) override;

private:
    struct SurfaceSlot
    {
        UINT32 slotId = 0;
        SurfaceDescriptor desc = {};
        bool fUsesInternalCopy = false;
        Microsoft::WRL::ComPtr<ID3D12Resource> spD3D12Resource;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> spWrappedTex;
        Microsoft::WRL::ComPtr<ID2D1Bitmap1> spD2DBitmap;
    };

    struct RetiredSlot
    {
        UINT64 retireFenceValue = 0;
        Microsoft::WRL::ComPtr<ID3D12Resource> spD3D12Resource;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> spWrappedTex;
        Microsoft::WRL::ComPtr<ID2D1Bitmap1> spD2DBitmap;
    };

    struct RetiredProducerFence
    {
        Microsoft::WRL::ComPtr<ID3D12Fence> spFence;
        UINT64 lastPresentSequence = 0;
        UINT64 maxQueuedWaitValue = 0;
    };

    struct FenceSignalTarget
    {
        Microsoft::WRL::ComPtr<ID3D12Fence> spFence;
        UINT64 targetValue = 0;
        bool isReleaseFence = false;
    };

    static bool IsSupportedDxgiFormat(UINT32 dxgiFormat);
    static bool IsSupportedSampleCount(UINT32 sampleCount);
    static D2D1_ALPHA_MODE ToD2DAlphaMode(UINT32 alphaMode);
    static DXGI_FORMAT ResolveInternalFormat(UINT32 dxgiFormat);
    static void RegisterInstance(CD3D12SharedSurfaceSet *pInstance);
    static void UnregisterInstance(CD3D12SharedSurfaceSet *pInstance);
    static void SignalFenceTargets(const std::vector<FenceSignalTarget> &targets);

    bool AreHatchesOpen() const;
    void CollectPendingProducerSignalsHatchLocked(std::vector<FenceSignalTarget> &outTargets);
    void CollectOpenHatchSignalsHatchLocked(std::vector<FenceSignalTarget> &outTargets);
    void ReapRetiredProducerFencesHatchLocked(
        UINT64 lastProcessedPresentSeq,
        std::vector<Microsoft::WRL::ComPtr<ID3D12Fence>> &outExpiredFences);
    bool PrepareProducerWait(
        UINT64 presentSequence,
        UINT64 producerFenceValue,
        Microsoft::WRL::ComPtr<ID3D12Fence> &spOutFence
        );

    HRESULT EnsureDeviceStateLocked();
    HRESULT RegisterD3D12ResourceLocked(
        UINT32 slotId,
        ID3D12Resource *pD3D12Res,
        const SurfaceDescriptor &desc
        );
    HRESULT EnsureInternalFrontTextureLocked(const SurfaceDescriptor &desc, ID3D11Device *pD3D11Device);
    HRESULT SignalReleaseFenceLocked(ID3D12CommandQueue *pQueue, UINT64 releaseFenceValue);
    void ReapRetiredSlotsLocked();
    HRESULT CopyActiveTextureToSystemBitmapLocked(CSystemMemoryBitmap **ppInOutBitmap);

private:
    static SRWLOCK s_registryLock;
    static std::vector<CD3D12SharedSurfaceSet *> s_instances;

    // Lock hierarchy (strictly increasing, never invert):
    //   1. m_cs
    //   2. CD3D12DeviceManager::GetDeviceLock()
    //   3. s_registryLock
    //   4. m_hatchLock (leaf lock; never perform D3D/COM Signal calls while holding)
    mutable CRITICAL_SECTION m_cs;
    mutable SRWLOCK m_hatchLock;

    double m_dpiX;
    double m_dpiY;
    UINT m_uVersion;
    PFN_FrontBufferAvailableCallback m_pfnAvailable;
    PFN_AdapterChangedCallback m_pfnAdapterChanged;
    bool m_fEnableSoftwareFallback;
    bool m_fDetached;
    bool m_fHatchesOpen;
    bool m_fFrontBufferAvailable;

    ULONG m_ulDeviceGeneration;
    INT64 m_adapterLuid;
    bool m_fIsSoftwareAdapter;

    Microsoft::WRL::ComPtr<ID3D12Fence> m_spReleaseFence;
    Microsoft::WRL::ComPtr<ID3D12Fence> m_spProducerFence;
    std::vector<RetiredProducerFence> m_retiredProducerFences;
    UINT64 m_uMaxProducerWaitValue;
    UINT64 m_uLastSignaledReleaseFence;
    UINT64 m_uLastProcessedPresentSeq;

    std::unordered_map<UINT32, SurfaceSlot> m_slots;
    std::vector<RetiredSlot> m_retiredSlots;

    // Active presented surface state
    bool m_fHasActiveSlot;
    UINT32 m_activeSlotId;
    bool m_fActiveSlotAcquired;
    bool m_fActiveUsesInternalFront;
    SurfaceDescriptor m_activeDesc;

    // Internal 1x non-MSAA resolved/copied front buffer for CopyDirtyRects, MSAA, or Straight alpha
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spInternalFrontTex;
    Microsoft::WRL::ComPtr<ID2D1Bitmap1> m_spInternalFrontD2DBitmap;
    SurfaceDescriptor m_internalFrontDesc;

    // Lazy CPU staging texture & shadow bitmap for CopyPixels / Lock / GetAsSoftwareBitmap
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spStagingTex;
    DXGI_FORMAT m_stagingFormat;
    UINT m_stagingWidth;
    UINT m_stagingHeight;
    CSystemMemoryBitmap *m_pCpuShadow;
    bool m_fCpuShadowDirty;
};

// Exported C entry points for PresentationCore (wpfgfx.def)
extern "C"
{
    HRESULT WINAPI GraphicsSurfaceImage_Create(
        double dpiX,
        double dpiY,
        UINT uVersion,
        CD3D12SharedSurfaceSet::PFN_FrontBufferAvailableCallback pfnAvailable,
        CD3D12SharedSurfaceSet::PFN_AdapterChangedCallback pfnAdapterChanged,
        BOOL fEnableSoftwareFallback,
        __deref_out CD3D12SharedSurfaceSet **ppSurfaceSet
        );

    void WINAPI GraphicsSurfaceImage_Detach(
        __in_opt CD3D12SharedSurfaceSet *pSurfaceSet
        );

    void WINAPI GraphicsSurfaceImage_OpenHatches(
        __in_opt CD3D12SharedSurfaceSet *pSurfaceSet
        );

    HRESULT WINAPI GraphicsSurfaceImage_GetAdapterInfo(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        __out INT64 *pAdapterLuid,
        __out BOOL *pfIsSoftwareAdapter,
        __out BOOL *pfIsAvailable
        );

    HRESULT WINAPI GraphicsSurfaceImage_SetProducerFenceHandle(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        HANDLE hFenceNtHandle,
        UINT64 lastPresentSequenceOnPreviousFence
        );

    HRESULT WINAPI GraphicsSurfaceImage_DuplicateReleaseFenceHandle(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        __out HANDLE *phOutNtHandle
        );

    HRESULT WINAPI GraphicsSurfaceImage_RegisterSurfaceHandle(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        UINT32 slotId,
        HANDLE hSurfaceNtHandle,
        __in const CD3D12SharedSurfaceSet::SurfaceDescriptor *pDescriptor
        );

    HRESULT WINAPI GraphicsSurfaceImage_RegisterDirect3D12Resource(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        UINT32 slotId,
        __in IUnknown *pD3D12Resource,
        __in const CD3D12SharedSurfaceSet::SurfaceDescriptor *pDescriptor
        );

    HRESULT WINAPI GraphicsSurfaceImage_UnregisterSurfaceDirect(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        UINT32 slotId,
        UINT64 releaseFenceValue
        );

    HRESULT WINAPI GraphicsSurfaceImage_PresentImmediate(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        UINT32 slotId,
        UINT32 prevSlotId,
        UINT64 producerFenceValue,
        UINT64 releaseFenceValue,
        UINT64 presentSequence,
        __in_ecount_opt(dirtyRectCount) const MilRectL *pDirtyRects,
        UINT32 dirtyRectCount
        );

    UINT64 WINAPI GraphicsSurfaceImage_GetCompletedReleaseFenceValue(
        __in_opt CD3D12SharedSurfaceSet *pSurfaceSet
        );

    HRESULT WINAPI GraphicsSurfaceImage_GetAsSoftwareBitmap(
        __in CD3D12SharedSurfaceSet *pSurfaceSet,
        __deref_out IWICBitmapSource **ppIBitmapSource
        );
}
