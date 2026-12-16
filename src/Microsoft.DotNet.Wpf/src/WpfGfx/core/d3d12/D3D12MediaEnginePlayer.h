// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

#include "D3D12RenderTargetBase.h"

// Internal COM interface implemented by CD3D12MediaEnginePlayer's IAVSurfaceRenderer so
// CD3D12HwndRenderTarget and CD3D12WucHost can bind Media Foundation's zero-copy
// Direct Composition swapchain surface directly to a promoted WUC SpriteVisual without
// going through Frame Server TransferVideoFrame or allocating an extra WPF video swapchain.
struct __declspec(uuid("B3F8E942-4C1D-4A8F-9B63-1E7C5D2A80F4")) ID3D12MediaEngineSurfaceRenderer : public IUnknown
{
    STDMETHOD(GetNaturalVideoDimensions)(
        __out UINT *pWidth,
        __out UINT *pHeight
        ) = 0;

    // Ensures Media Foundation's windowless Direct Composition swapchain is active and sized
    // for (destWidth, destHeight). Returns S_OK when a valid surface is ready to bind, or
    // S_FALSE when Direct Composition is disabled/not yet ready (caller falls back to BeginRender).
    STDMETHOD(AcquireDirectCompositionSurface)(
        UINT destWidth,
        UINT destHeight,
        __out UINT64 *pPlayerId,
        __out UINT64 *pSurfaceVersion,
        __out UINT *pNaturalWidth,
        __out UINT *pNaturalHeight
        ) = 0;

    // Duplicates a fresh kernel HANDLE to Media Foundation's Direct Composition surface for
    // ICompositorInterop::CreateCompositionSurfaceForHandle. Caller must CloseHandle(*phSurface).
    STDMETHOD(DuplicateDirectCompositionSurfaceHandle)(
        __out HANDLE *phSurface
        ) = 0;
};

// Zero-copy GPU bitmap returned by CD3D12MediaEnginePlayer::BeginRender for Frame Server
// consumers (VisualBrush, DrawingBrush, RenderTargetBitmap, Effects, 3D, rotated/masked video).
// Implements IWGXBitmapSource (with lazy D3D11 staging CopyPixels fallback) and
// ID3D12BackedBitmap (returning the zero-copy ID2D1Bitmap1 wrapping the NT-shared D3D11->D3D12 texture).
class CD3D12MediaFrameBitmap :
    public CMILCOMBase,
    public IWGXBitmapSource,
    public ID3D12BackedBitmap
{
public:
    static HRESULT Create(
        UINT width,
        UINT height,
        ID3D11Texture2D *pWrapped11On12Tex,
        ID3D11Device *pVideoD3D11Device,
        ID3D11DeviceContext *pVideoD3D11Context,
        ID3D11Texture2D *pVideoD3D11Tex,
        CD3D12MediaFrameBitmap **ppBitmap
        );

    DECLARE_COM_BASE;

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

    void ResetCachedD2DBitmap();

protected:
    CD3D12MediaFrameBitmap(
        UINT width,
        UINT height,
        ID3D11Texture2D *pWrapped11On12Tex,
        ID3D11Device *pVideoD3D11Device,
        ID3D11DeviceContext *pVideoD3D11Context,
        ID3D11Texture2D *pVideoD3D11Tex
        );
    virtual ~CD3D12MediaFrameBitmap();

    STDMETHOD(HrFindInterface)(__in_ecount(1) REFIID riid, __deref_out void **ppv) override;

private:
    CRITICAL_SECTION m_cs;
    UINT m_width;
    UINT m_height;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spWrapped11On12Tex;
    Microsoft::WRL::ComPtr<ID2D1Bitmap1> m_spD2DBitmap;

    // Native D3D11 video texture + lazy CPU staging texture for SW/WIC CopyPixels fallback
    Microsoft::WRL::ComPtr<ID3D11Device> m_spVideoD3D11Device;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> m_spVideoD3D11Context;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spVideoD3D11Tex;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spStagingTex;
};

// Native Media Foundation IMFMediaEngineEx implementation of IMILMedia + IMILSurfaceRendererProvider +
// IAVSurfaceRenderer + ID3D12MediaEngineSurfaceRenderer for the D3D12/WUC rendering backend.
class CD3D12MediaEnginePlayer :
    public CMILCOMBase,
    public IMILMedia,
    public IMILSurfaceRendererProvider,
    public IAVSurfaceRenderer,
    public ID3D12MediaEngineSurfaceRenderer
{
public:
    static HRESULT Create(
        __in MediaInstance *pMediaInstance,
        __in bool canOpenAnyMedia,
        __deref_out IMILMedia **ppMedia
        );

    DECLARE_COM_BASE;

    // IMILMedia
    STDMETHOD(Open)(__in LPCWSTR pwszURL) override;
    STDMETHOD(Stop)() override;
    STDMETHOD(Close)() override;
    STDMETHOD(GetPosition)(__out LONGLONG *pllTime) override;
    STDMETHOD(SetPosition)(__in LONGLONG llTime) override;
    STDMETHOD(SetRate)(__in double dblRate) override;
    STDMETHOD(SetVolume)(__in double dblVolume) override;
    STDMETHOD(SetBalance)(__in double dblBalance) override;
    STDMETHOD(SetIsScrubbingEnabled)(__in bool isScrubbingEnabled) override;
    STDMETHOD(IsBuffering)(__out_ecount(1) bool *pIsBuffering) override;
    STDMETHOD(CanPause)(__out_ecount(1) bool *pCanPause) override;
    STDMETHOD(GetDownloadProgress)(__out_ecount(1) double *pProgress) override;
    STDMETHOD(GetBufferingProgress)(__out_ecount(1) double *pProgress) override;
    STDMETHOD(HasVideo)(__out_ecount(1) bool *pfHasVideo) override;
    STDMETHOD(HasAudio)(__out_ecount(1) bool *pfHasAudio) override;
    STDMETHOD(GetNaturalHeight)(__out_ecount(1) UINT *puiHeight) override;
    STDMETHOD(GetNaturalWidth)(__out_ecount(1) UINT *puiWidth) override;
    STDMETHOD(GetMediaLength)(__out_ecount(1) LONGLONG *pllLength) override;
    STDMETHOD(NeedUIFrameUpdate)() override;
    STDMETHOD(Shutdown)() override;
    STDMETHOD(ProcessExitHandler)() override;

    // IMILSurfaceRendererProvider
    STDMETHOD(GetSurfaceRenderer)(__deref_out IAVSurfaceRenderer **ppSurfaceRenderer) override;
    STDMETHOD(RegisterResource)(__in CMilSlaveVideo *pSlaveVideo) override;
    STDMETHOD(UnregisterResource)(__in CMilSlaveVideo *pSlaveVideo) override;

    // IAVSurfaceRenderer
    STDMETHOD(BeginComposition)(
        __in CMilSlaveVideo *pCaller,
        __in BOOL displaySetChanged,
        __in BOOL syncChannel,
        __inout LONGLONG *pLastCompositionSampleTime,
        __out BOOL *pbNewFrame
        ) override;

    STDMETHOD(BeginRender)(
        __in_opt CD3DDeviceLevel1 *pDeviceLevel1,
        __deref_out IWGXBitmapSource **ppWICBitmapSource
        ) override;

    STDMETHOD(EndRender)() override;

    STDMETHOD(EndComposition)(__in CMilSlaveVideo *pCaller) override;

    STDMETHOD(GetContentRectF)(__out MilPointAndSizeF *prcContent) override;
    STDMETHOD(GetContentRect)(__out MilPointAndSizeL *prcContent) override;

    // ID3D12MediaEngineSurfaceRenderer
    STDMETHOD(GetNaturalVideoDimensions)(
        __out UINT *pWidth,
        __out UINT *pHeight
        ) override;

    STDMETHOD(AcquireDirectCompositionSurface)(
        UINT destWidth,
        UINT destHeight,
        __out UINT64 *pPlayerId,
        __out UINT64 *pSurfaceVersion,
        __out UINT *pNaturalWidth,
        __out UINT *pNaturalHeight
        ) override;

    STDMETHOD(DuplicateDirectCompositionSurfaceHandle)(
        __out HANDLE *phSurface
        ) override;

    // Called from CMediaEngineNotifyProxy on MF worker threads
    void OnMediaEngineEvent(DWORD event, DWORD_PTR param1, DWORD param2);

    // Called periodically by the shared CD3D12MediaFramePump while Frame Server mode is active.
    // Returns true if this player should remain registered for frame polling.
    bool PollFrameServerTick();

protected:
    CD3D12MediaEnginePlayer(
        __in MediaInstance *pMediaInstance,
        __in bool canOpenAnyMedia
        );
    virtual ~CD3D12MediaEnginePlayer();

    HRESULT Initialize();

    STDMETHOD(HrFindInterface)(__in_ecount(1) REFIID riid, __deref_out void **ppv) override;

private:
    class CMediaEngineNotifyProxy;

    static constexpr UINT kFrameRingSize = 3;

    struct FrameRingSlot
    {
        UINT width = 0;
        UINT height = 0;
        ULONG deviceGeneration = 0;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> spVideoD3D11Tex;
        Microsoft::WRL::ComPtr<ID3D12Resource> spD3D12Resource;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> spWrapped11On12Tex;
        bool fAcquired = false;
        UINT64 producerFenceValue = 0;
        UINT64 consumerReleaseFenceValue = 0;
        CD3D12MediaFrameBitmap *pBitmap = nullptr;
    };

    HRESULT CreateMediaEngineInstanceLocked(
        Microsoft::WRL::ComPtr<IMFMediaEngineEx> &spOldEngine,
        Microsoft::WRL::ComPtr<CMediaEngineNotifyProxy> &spOldNotify
        );
    void ShutdownEngineOutsideLock(
        Microsoft::WRL::ComPtr<IMFMediaEngineEx> &spEngine,
        Microsoft::WRL::ComPtr<CMediaEngineNotifyProxy> &spNotify
        );
    void RefreshMetadataFromEngine(IMFMediaEngineEx *pEngine);
    void ReleaseDcompHandleLocked();
    void ReleaseAllRingSlotsLocked();
    void ReleaseActiveSlotLocked();
    HRESULT EnsureRingSlotLocked(UINT slotIndex, UINT width, UINT height);

private:
    CRITICAL_SECTION m_cs;          // Protects player metadata, playback state, and engine pointer
    CRITICAL_SECTION m_transferCs;  // Serializes Frame Server ring slot access (BeginRender/EndComposition)

    MediaInstance *m_pMediaInstance;
    bool m_canOpenAnyMedia;
    bool m_fMfStarted;
    bool m_fShutdown;
    UINT64 m_playerId;

    Microsoft::WRL::ComPtr<IMFMediaEngineEx> m_spMediaEngine;
    Microsoft::WRL::ComPtr<CMediaEngineNotifyProxy> m_spNotifyProxy;
    ULONG m_engineDeviceGeneration;

    // Playback state (mirrors WPF MediaPlayer defaults: volume=0.5, balance=0.0, paused on Open)
    double m_volume;
    double m_balance;
    double m_desiredRate;
    bool m_isScrubbingEnabled;
    bool m_hasPendingPosition;
    LONGLONG m_pendingPosition100ns;

    // Cached stream metadata & event guards
    bool m_fMetadataLoaded;
    bool m_fOpenedEventSent;
    bool m_fPrerolledEventSent;
    bool m_fEndedEventSent;
    bool m_fIsBuffering;
    bool m_fHasVideo;
    bool m_fHasAudio;
    UINT m_naturalWidth;
    UINT m_naturalHeight;
    LONGLONG m_duration100ns;

    // Direct Composition swapchain state
    bool m_fDcompModeEnabled;
    HANDLE m_hDcompSwapChain;
    UINT64 m_dcompSurfaceVersion;
    UINT m_dcompDestWidth;
    UINT m_dcompDestHeight;

    // Frame Server 3-slot zero-copy GPU ring
    FrameRingSlot m_slots[kFrameRingSize];
    int m_activeSlotIndex;
    bool m_fHasTransferredFrame;
    bool m_fFrameDirty;
    LONGLONG m_lastKnownPts;
    LONGLONG m_lastTransferredPts;
    std::atomic<ULONGLONG> m_lastFrameServerTickMs;
    std::atomic<bool> m_fPumpRegistered;
};
