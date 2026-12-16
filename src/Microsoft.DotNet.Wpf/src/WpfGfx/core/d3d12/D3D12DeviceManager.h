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

    HRESULT WrapD3D12ResourceForD3D11(
        ID3D12Resource *pD3D12Resource,
        UINT bindFlags,
        D3D12_RESOURCE_STATES inState,
        D3D12_RESOURCE_STATES outState,
        Microsoft::WRL::ComPtr<ID3D11Texture2D> &spOutTexture
        );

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
    HRESULT EnsureWucDispatcherLocked();
    HRESULT EnsureWucCompositorOnWucThread();

private:
    mutable CRITICAL_SECTION m_cs;
    mutable CRITICAL_SECTION m_wucCs;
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
    std::vector<Microsoft::WRL::ComPtr<ID2D1DeviceContext>> m_d2dContextPool;
    std::vector<PooledRTTexture> m_rtTexturePool;

    // Shared dedicated WUC DispatcherQueue thread + Compositor
    Microsoft::WRL::ComPtr<ABI::Windows::System::IDispatcherQueueController> m_spWucDispatcherController;
    Microsoft::WRL::ComPtr<ABI::Windows::System::IDispatcherQueue> m_spWucDispatcherQueue;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositor> m_spWucCompositor;
    DWORD m_wucThreadId;
};
