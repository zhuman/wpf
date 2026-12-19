// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

class CD3D12ShaderEffectPipeline;
class CD3D12Mesh3DPipeline;

class CD3D12DeviceManager
{
public:
    static CD3D12DeviceManager &GetInstance();

    HRESULT EnsureInitialized(WpfRenderBackend backend);
    void Shutdown();

    bool IsInitialized() const;
    bool IsWarp() const { return m_fIsWarp; }
    ULONG GetDisplayUniqueness() const { return m_ulDisplayUniqueness; }
    LUID GetAdapterLuid() const;
    INT64 GetAdapterLuidInt64() const;

    HRESULT CheckDeviceHealth();
    HRESULT RecoverFromDeviceLost();
    HRESULT FlushAndWaitForGpu();
    HRESULT ThrottleInFlightGpuWork(UINT maxInFlight = 2);

    // Thread-safe accessors returning AddRef'd ComPtrs
    Microsoft::WRL::ComPtr<IDXGIFactory4> GetDxgiFactory() const;
    Microsoft::WRL::ComPtr<ID3D12Device> GetD3D12Device() const;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> GetCommandQueue() const;
    Microsoft::WRL::ComPtr<ID3D11Device> GetD3D11Device() const;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> GetD3D11Context() const;
    Microsoft::WRL::ComPtr<ID3D11On12Device> GetD3D11On12Device() const;
    Microsoft::WRL::ComPtr<ID2D1Factory1> GetD2DFactory() const;
    Microsoft::WRL::ComPtr<ID2D1Factory1> GetOrCreateD2DFactory();
    Microsoft::WRL::ComPtr<ID2D1Device> GetD2DDevice() const;
    Microsoft::WRL::ComPtr<IDWriteFactory> GetDWriteFactory() const;
    CD3D12ShaderEffectPipeline *GetShaderEffectPipeline();
    CD3D12Mesh3DPipeline *GetMesh3DPipeline();

    CRITICAL_SECTION &GetDeviceLock() { return m_cs; }

    HRESULT CreateD2DDeviceContext(
        Microsoft::WRL::ComPtr<ID2D1DeviceContext> &spContext
        );

    HRESULT AcquireD2DDeviceContext(
        Microsoft::WRL::ComPtr<ID2D1DeviceContext> &spContext,
        ULONG &outGeneration
        );
    void ReleaseD2DDeviceContext(
        ULONG generation,
        Microsoft::WRL::ComPtr<ID2D1DeviceContext> &&spContext
        );

    HRESULT AcquireRenderTargetTexture(
        UINT width,
        UINT height,
        Microsoft::WRL::ComPtr<ID3D11Texture2D> &spTexture,
        ULONG &outGeneration
        );
    void ReturnRenderTargetTexture(
        ULONG generation,
        UINT width,
        UINT height,
        Microsoft::WRL::ComPtr<ID3D11Texture2D> &&spTexture
        );

    // Device-wide caches for immutable D2D device resources shared across all ID2D1DeviceContexts
    // (including transient ID2D1CommandList effect intermediates). Cleared automatically on device loss.
    HRESULT GetOrCreateGradientStopCollection(
        ID2D1DeviceContext *pContext,
        ULONG ulGeneration,
        uint64_t hash,
        bool isLinearGamma,
        D2D1_EXTEND_MODE extendMode,
        const D2D1_GRADIENT_STOP *pStops,
        UINT uStopCount,
        Microsoft::WRL::ComPtr<ID2D1GradientStopCollection> &spOutStops
        );
    HRESULT GetOrCreateSolidColorBrush(
        ID2D1DeviceContext *pContext,
        ULONG ulGeneration,
        uint32_t rBits,
        uint32_t gBits,
        uint32_t bBits,
        uint32_t aBits,
        const D2D1_COLOR_F &color,
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> &spOutBrush
        );

    HRESULT WrapD3D12ResourceForD3D11(
        ID3D12Resource *pD3D12Resource,
        UINT bindFlags,
        D3D12_RESOURCE_STATES inState,
        D3D12_RESOURCE_STATES outState,
        Microsoft::WRL::ComPtr<ID3D11Texture2D> &spOutTexture
        );

    // Lazily initializes a native D3D11 video-decode device on the same DXGI adapter LUID as
    // m_spD3D12Device and binds it to an IMFDXGIDeviceManager plus bidirectional cross-device
    // ID3D11Fence <-> ID3D12Fence objects for zero-copy IMFMediaEngine Frame Server sharing.
    HRESULT EnsureMediaFoundationVideoDevice(
        Microsoft::WRL::ComPtr<ID3D11Device> &spOutVideoD3D11Device,
        Microsoft::WRL::ComPtr<ID3D11DeviceContext> &spOutVideoD3D11Context,
        Microsoft::WRL::ComPtr<IMFDXGIDeviceManager> &spOutDxgiManager,
        ULONG &outGeneration
        );
    HRESULT SignalVideoProducerFence(UINT64 &outFenceValue);
    HRESULT WaitVideoProducerFenceOnD3D12(UINT64 fenceValue);
    HRESULT SignalVideoConsumerFenceOnD3D12(UINT64 &outFenceValue);
    HRESULT WaitVideoConsumerFenceOnVideoD3D11(UINT64 fenceValue);

    // Executes a callback synchronously on the process-wide dedicated CoreMessaging WUC thread
    // (which runs a real message pump so WUC Compositor batches flush immediately to DWM).
    typedef HRESULT (*PFN_WucCallback)(ABI::Windows::UI::Composition::ICompositor *pCompositor, void *pContext);
    HRESULT RunOnWucThread(PFN_WucCallback pfnCallback, void *pContext);
    HRESULT ExecuteOnCurrentWucThread(PFN_WucCallback pfnCallback, void *pContext);

    template <typename TFn>
    HRESULT InvokeOnWucThread(TFn &&fn)
    {
        return RunOnWucThread(
            [](ABI::Windows::UI::Composition::ICompositor *pCompositor, void *pCtx) -> HRESULT
            {
                return (*static_cast<TFn *>(pCtx))(pCompositor);
            },
            &fn);
    }

private:
    CD3D12DeviceManager();
    ~CD3D12DeviceManager();

    CD3D12DeviceManager(const CD3D12DeviceManager &) = delete;
    CD3D12DeviceManager &operator=(const CD3D12DeviceManager &) = delete;

    HRESULT InitializeLocked(WpfRenderBackend backend);
    void ReleaseDeviceObjectsLocked();
    HRESULT WaitForFenceLocked(UINT64 targetFenceValue, DWORD initialTimeoutMs, DWORD recoveryTimeoutMs);
    HRESULT EnsureWucDispatcherLocked();
    HRESULT EnsureWucCompositorOnWucThread();

private:
    mutable CRITICAL_SECTION m_cs;
    mutable CRITICAL_SECTION m_wucCs;
    mutable CRITICAL_SECTION m_videoCs;
    bool m_fInitialized;
    bool m_fIsWarp;
    WpfRenderBackend m_backend;
    ULONG m_ulDisplayUniqueness;
    LUID m_adapterLuid;

    Microsoft::WRL::ComPtr<IDXGIFactory4> m_spDxgiFactory;
    Microsoft::WRL::ComPtr<ID3D12Device> m_spD3D12Device;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> m_spCommandQueue;
    Microsoft::WRL::ComPtr<ID3D12Fence> m_spFence;
    UINT64 m_fenceValue;
    HANDLE m_hFenceEvent;

    Microsoft::WRL::ComPtr<ID3D11Device> m_spD3D11Device;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> m_spD3D11Context;
    Microsoft::WRL::ComPtr<ID3D11On12Device> m_spD3D11On12Device;

    Microsoft::WRL::ComPtr<ID2D1Factory1> m_spD2DFactory;
    Microsoft::WRL::ComPtr<ID2D1Device> m_spD2DDevice;
    Microsoft::WRL::ComPtr<IDWriteFactory> m_spDWriteFactory;
    std::unique_ptr<CD3D12ShaderEffectPipeline> m_spShaderEffectPipeline;
    std::unique_ptr<CD3D12Mesh3DPipeline> m_spMesh3DPipeline;

    struct PooledRTTexture
    {
        UINT width;
        UINT height;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> spTexture;
    };
    struct CachedGradientStopEntry
    {
        uint64_t hash;
        bool isLinearGamma;
        D2D1_EXTEND_MODE extendMode;
        std::vector<D2D1_GRADIENT_STOP> stops;
        Microsoft::WRL::ComPtr<ID2D1GradientStopCollection> spStops;
    };
    struct DeviceSolidBrushKey
    {
        uint32_t r, g, b, a;
        bool operator==(const DeviceSolidBrushKey &o) const
        {
            return r == o.r && g == o.g && b == o.b && a == o.a;
        }
    };
    struct DeviceSolidBrushKeyHash
    {
        size_t operator()(const DeviceSolidBrushKey &k) const
        {
            uint64_t h = (static_cast<uint64_t>(k.r) << 32) ^ k.g;
            uint64_t h2 = (static_cast<uint64_t>(k.b) << 32) ^ k.a;
            h ^= h2 + 0x9e3779b97f4a7c15ULL + (h << 6) + (h >> 2);
            return static_cast<size_t>(h);
        }
    };

    std::vector<Microsoft::WRL::ComPtr<ID2D1DeviceContext>> m_d2dContextPool;
    std::vector<PooledRTTexture> m_rtTexturePool;
    std::unordered_multimap<uint64_t, CachedGradientStopEntry> m_gradientStopCache;
    std::unordered_map<DeviceSolidBrushKey, Microsoft::WRL::ComPtr<ID2D1SolidColorBrush>, DeviceSolidBrushKeyHash> m_solidBrushCache;

    // Shared dedicated WUC DispatcherQueue thread + Compositor
    Microsoft::WRL::ComPtr<ABI::Windows::System::IDispatcherQueueController> m_spWucDispatcherController;
    Microsoft::WRL::ComPtr<ABI::Windows::System::IDispatcherQueue> m_spWucDispatcherQueue;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositor> m_spWucCompositor;
    DWORD m_wucThreadId;

    // Lazily created native D3D11 video-decode device & cross-device fences for Media Foundation
    bool m_fMfStarted;
    UINT m_videoDxgiResetToken;
    Microsoft::WRL::ComPtr<ID3D11Device> m_spVideoD3D11Device;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> m_spVideoD3D11Context;
    Microsoft::WRL::ComPtr<IMFDXGIDeviceManager> m_spVideoDxgiManager;
    Microsoft::WRL::ComPtr<ID3D11Device5> m_spVideoD3D11Device5;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext4> m_spVideoD3D11Context4;
    Microsoft::WRL::ComPtr<ID3D11Fence> m_spVideoProdD11Fence;
    Microsoft::WRL::ComPtr<ID3D12Fence> m_spVideoProdD12Fence;
    UINT64 m_videoProdFenceValue;
    Microsoft::WRL::ComPtr<ID3D11Fence> m_spVideoConsD11Fence;
    Microsoft::WRL::ComPtr<ID3D12Fence> m_spVideoConsD12Fence;
    UINT64 m_videoConsFenceValue;
};
