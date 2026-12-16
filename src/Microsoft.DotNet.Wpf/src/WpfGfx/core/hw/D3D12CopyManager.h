#pragma once

class CD3D12CopyManager;

/// <summary>
/// Provides wrapper for user-provided shared D3D surfaces that are intended to be consumed by the D3D12 copy manager.
/// </summary>
struct ID3DUserProvidedSharedSurface
{
    virtual ~ID3DUserProvidedSharedSurface() {}

    virtual HRESULT GetSize(_Out_ SIZE& size) const = 0;
    virtual HRESULT GetAdapterLuid(_Out_ LUID* pAdapterLuid) const = 0;
    virtual MilPixelFormat::Enum GetPixelFormat() const = 0;
    virtual bool IsMultisampled() const = 0;

    virtual bool IsOnD3D12() const = 0;
    virtual bool IsLegacyD3D9SharingSupported() const { return false; }
    virtual bool IsSoftwareFallbackSupported() const { return false; }

    virtual IUnknown* GetUserSurfaceNoRef() = 0;
    virtual HRESULT CheckForInteropBitmapConstraints() const = 0;

    virtual HRESULT CopyDirtyRegions(
        _In_ CD3D12CopyManager* pCopyManager,
        __in UINT cDirtyRects,
        __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
        __in_ecount(1) IDirect3DSurface9* pIDestSurface,
        UINT64 fenceValue = 0) = 0;
};

/// <summary>
/// Manages D3D12 copy and DIRECT-queue MSAA resolve operations with fence-tracked
/// command allocator rings and reusable command lists.
/// </summary>
class CD3D12CopyManager : public std::enable_shared_from_this<CD3D12CopyManager>
{
public:
    ~CD3D12CopyManager();

    static HRESULT Create(
        _In_ IDirect3DDevice9On12* pD3DDevice9on12,
        _In_opt_ ID3D12CommandQueue* pDirectQueue,
        _Out_ std::shared_ptr<CD3D12CopyManager>& pCopyManager);

    static std::shared_ptr<ID3DUserProvidedSharedSurface> TryWrapUserSurface(_In_ IUnknown* pUserSurface);

    static std::shared_ptr<ID3DUserProvidedSharedSurface> WrapD3D12SurfaceWithFence(
        _In_ ID3D12Resource* pResource,
        _In_opt_ ID3D12Fence* pFence);

    HRESULT CopySurfaceRegionsCrossDevice(
        UINT cDirtyRects,
        __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
        _In_ IDirect3DSurface9* pIDstSurface,
        __in_ecount(1) IDirect3DSurface9* pISrcSurface);

    HRESULT CopySurfaceRegionsCrossDevice(
        UINT cDirtyRects,
        __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
        _In_ IDirect3DSurface9* pIDstSurface,
        __in_ecount(1) ID3D11Texture2D* pISrcSurface);

    HRESULT CopySurfaceRegionsCrossDevice(
        UINT cDirtyRects,
        __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
        _In_ IDirect3DSurface9* pIDstSurface,
        __in_ecount(1) ID3D12Resource* pISrcSurface,
        _In_opt_ ID3D12Fence* pISrcFence = nullptr,
        UINT64 waitFenceValue = 0);

private:
    static constexpr UINT c_commandAllocatorRingSize = 4;
    static constexpr DWORD c_rawD3D12WaitTimeoutMs = 5000;

    struct CommandAllocatorSlot
    {
        Microsoft::WRL::ComPtr<ID3D12CommandAllocator> Allocator;
        UINT64 FenceValue = 0;
    };

    struct CommandQueueRing
    {
        D3D12_COMMAND_LIST_TYPE Type = D3D12_COMMAND_LIST_TYPE_COPY;
        Microsoft::WRL::ComPtr<ID3D12CommandQueue> Queue;
        Microsoft::WRL::ComPtr<ID3D12Fence> Fence;
        Microsoft::WRL::ComPtr<ID3D12GraphicsCommandList> CommandList;
        Microsoft::WRL::ComPtr<ID3D12GraphicsCommandList1> CommandList1;
        CommandAllocatorSlot Slots[c_commandAllocatorRingSize];
        UINT NextSlotIndex = 0;
        UINT64 LastSignaledFenceValue = 0;
        HANDLE FenceEvent = nullptr;
        bool Initialized = false;

        ~CommandQueueRing();

        HRESULT Init(
            _In_ ID3D12Device* pDevice,
            D3D12_COMMAND_LIST_TYPE type,
            _In_opt_ ID3D12CommandQueue* pExistingQueue);

        HRESULT BeginRecording(
            _Outptr_ ID3D12GraphicsCommandList** ppCommandList,
            _Out_ UINT& slotIndex);

        HRESULT SubmitAndSignal(
            UINT slotIndex,
            _Out_ UINT64& signaledFenceValue);

        HRESULT WaitForFenceValue(UINT64 fenceValue, DWORD timeoutMs = INFINITE);
        void DrainAndReset();
    };

    HRESULT Init(
        _In_ IDirect3DDevice9On12* pD3DDevice9on12,
        _In_opt_ ID3D12CommandQueue* pDirectQueue);

    HRESULT EnsureDirectRingInitialized();

    HRESULT CopySurfaceRegionsCrossDeviceInternal(
        _Inout_ CommandQueueRing& ring,
        UINT cDirtyRects,
        __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
        _In_ ID3D12Resource* pIDstSurface,
        _In_ ID3D12Resource* pISrcSurface,
        _In_opt_ ID3D12Fence* pWaitFence,
        UINT64 waitFenceValue,
        _Out_ UINT64& nextFenceValue,
        _Outptr_ ID3D12Fence** ppSignaledFence);

    CCriticalSection m_cs;
    Microsoft::WRL::ComPtr<ID3D12Device> m_pD3D12Device;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> m_pOwnedDirectQueue;
    CommandQueueRing m_copyRing;
    CommandQueueRing m_directRing;

private:

    // Sub-classes of ID3DUserProvidedSharedSurface

    class UserProvidedD3D9Surface : public ID3DUserProvidedSharedSurface
    {
    public:
        UserProvidedD3D9Surface(_In_ IDirect3DSurface9* pSrcResource);

        virtual HRESULT GetSize(_Out_ SIZE& size) const override;
        virtual HRESULT GetAdapterLuid(_Out_ LUID* pAdapterLuid) const override;
        virtual MilPixelFormat::Enum GetPixelFormat() const override;
        virtual bool IsMultisampled() const override;
        virtual bool IsOnD3D12() const override;
        virtual bool IsLegacyD3D9SharingSupported() const override;
        virtual bool IsSoftwareFallbackSupported() const override;
        virtual IUnknown* GetUserSurfaceNoRef() override;
        virtual HRESULT CheckForInteropBitmapConstraints() const override;

        virtual HRESULT CopyDirtyRegions(
            _In_ CD3D12CopyManager* pCopyManager,
            __in UINT cDirtyRects,
            __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
            __in_ecount(1) IDirect3DSurface9* pIDestSurface,
            UINT64 fenceValue = 0) override;

    private:
        Microsoft::WRL::ComPtr<IDirect3DSurface9> m_SrcResource;
    };

    class UserProvidedD3D11Surface : public ID3DUserProvidedSharedSurface
    {
    public:
        UserProvidedD3D11Surface(_In_ ID3D11Texture2D* pSrcResource);

        virtual HRESULT GetSize(_Out_ SIZE& size) const override;
        virtual HRESULT GetAdapterLuid(_Out_ LUID* pAdapterLuid) const override;
        virtual MilPixelFormat::Enum GetPixelFormat() const override;
        virtual bool IsMultisampled() const override;
        virtual bool IsOnD3D12() const override;
        virtual IUnknown* GetUserSurfaceNoRef() override;
        virtual HRESULT CheckForInteropBitmapConstraints() const override;

        virtual HRESULT CopyDirtyRegions(
            _In_ CD3D12CopyManager* pCopyManager,
            __in UINT cDirtyRects,
            __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
            __in_ecount(1) IDirect3DSurface9* pIDestSurface,
            UINT64 fenceValue = 0) override;

    private:
        Microsoft::WRL::ComPtr<ID3D11Texture2D> m_SrcResource;
    };

    /// <summary>
    /// A raw or NT-shared D3D12 resource provided by the user with optional fence synchronization.
    /// </summary>
    class UserProvidedD3D12Surface : public ID3DUserProvidedSharedSurface
    {
    public:
        UserProvidedD3D12Surface(
            _In_ ID3D12Resource* pSrcResource,
            _In_opt_ ID3D12Fence* pSyncFence = nullptr);

        virtual HRESULT GetSize(_Out_ SIZE& size) const override;
        virtual HRESULT GetAdapterLuid(_Out_ LUID* pAdapterLuid) const override;
        virtual MilPixelFormat::Enum GetPixelFormat() const override;
        virtual bool IsMultisampled() const override;
        virtual bool IsOnD3D12() const override;
        virtual IUnknown* GetUserSurfaceNoRef() override;
        virtual HRESULT CheckForInteropBitmapConstraints() const override;

        virtual HRESULT CopyDirtyRegions(
            _In_ CD3D12CopyManager* pCopyManager,
            __in UINT cDirtyRects,
            __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
            __in_ecount(1) IDirect3DSurface9* pIDestSurface,
            UINT64 fenceValue = 0) override;

    private:
        Microsoft::WRL::ComPtr<ID3D12Resource> m_SrcResource;
        Microsoft::WRL::ComPtr<ID3D12Fence> m_SyncFence;
    };
};

