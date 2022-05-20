#pragma once

class CD3D12CopyManager;

/// <summary>
/// Provides wrapper for user-provided shared D3D surfaces that are intended to be consumed by the D3D12 copy manager.
/// </summary>
struct ID3DUserProvidedSharedSurface
{
    virtual ~ID3DUserProvidedSharedSurface() {}

    virtual HRESULT GetSize(_Out_ SIZE& size) const = 0;
    virtual LUID GetAdapterLuid() const = 0;

    virtual bool IsOnD3D12() const = 0;
    virtual bool IsLegacyD3D9SharingSupported() const { return false; }
    virtual bool IsSoftwareFallbackSupported() const { return false; }

    virtual IUnknown* GetUserSurfaceNoRef() = 0;
    virtual HRESULT CheckForInteropBitmapConstraints() const = 0;

    virtual HRESULT CopyDirtyRegions(
        _In_ CD3D12CopyManager* pCopyManager,
        __in UINT cDirtyRects,
        __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
        __in_ecount(1) IDirect3DSurface9* pIDestSurface) = 0;
};

/// <summary>
/// Manages a D3D12 copy command queue (retrieved from 9on12) and takes requests from various shared surface types.
/// </summary>
class CD3D12CopyManager : public std::enable_shared_from_this<CD3D12CopyManager>
{
public:
    static HRESULT Create(IDirect3DDevice9On12* pD3DDevice9on12);

    static std::shared_ptr<ID3DUserProvidedSharedSurface> TryWrapUserSurface(IUnknown* pUserSurface);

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
        __in_ecount(1) ID3D12Resource* pISrcSurface);

private:
    HRESULT Init(IDirect3DDevice9On12* pD3DDevice9on12);

    HRESULT CopySurfaceRegionsCrossDeviceInternal(
        UINT cDirtyRects,
        __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
        _In_ ID3D12Resource* pIDstSurface,
        __in_ecount(1) ID3D12Resource* pISrcSurface,
        _Out_ UINT64& nextFenceValue);

    Microsoft::WRL::ComPtr<ID3D12Device> m_pD3D12Device;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> m_pD3D12CopyQueue;
    Microsoft::WRL::ComPtr<ID3D12CommandAllocator> m_pD3D12CommandAllocator;
    Microsoft::WRL::ComPtr<ID3D12Fence1> m_pD3D12CopyFence;

    volatile UINT64 m_copyFenceValue = 0;

private:

    // Sub-classes of ID3DUserProvidedSharedSurface

    class UserProvidedD3D9Surface : public ID3DUserProvidedSharedSurface
    {
    public:
        UserProvidedD3D9Surface(IDirect3DSurface9* pSrcResource);

        virtual HRESULT GetSize(_Out_ SIZE& size) const override;
        virtual LUID GetAdapterLuid() const override;
        virtual bool IsOnD3D12() const override;
        virtual bool IsLegacyD3D9SharingSupported() const override;
        virtual bool IsSoftwareFallbackSupported() const override;
        virtual IUnknown* GetUserSurfaceNoRef() override;
        HRESULT CheckForInteropBitmapConstraints() const override;

        virtual HRESULT CopyDirtyRegions(
            _In_ CD3D12CopyManager* pCopyManager,
            __in UINT cDirtyRects,
            __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
            __in_ecount(1) IDirect3DSurface9* pIDestSurface) override;

    private:
        Microsoft::WRL::ComPtr<IDirect3DSurface9> m_SrcResource;
    };

    class UserProvidedD3D11Surface : public ID3DUserProvidedSharedSurface
    {
    public:
        UserProvidedD3D11Surface(ID3D11Texture2D* pSrcResource);

        virtual HRESULT GetSize(_Out_ SIZE& size) const override;
        virtual LUID GetAdapterLuid() const override;
        virtual bool IsOnD3D12() const override;
        virtual IUnknown* GetUserSurfaceNoRef() override;

        virtual HRESULT CopyDirtyRegions(
            _In_ CD3D12CopyManager* pCopyManager,
            __in UINT cDirtyRects,
            __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
            __in_ecount(1) IDirect3DSurface9* pIDestSurface) override;

    private:
        Microsoft::WRL::ComPtr<ID3D11Texture2D> m_SrcResource;
    };

    /// <summary>
    /// A raw D3D12 resource provided by the user (with no synchronization currently)
    /// </summary>
    class UserProvidedD3D12Surface : public ID3DUserProvidedSharedSurface
    {
    public:
        UserProvidedD3D12Surface(ID3D12Resource* pSrcResource);

        virtual HRESULT GetSize(_Out_ SIZE& size) const override;
        virtual LUID GetAdapterLuid() const override;
        virtual bool IsOnD3D12() const override;
        virtual IUnknown* GetUserSurfaceNoRef() override;

        virtual HRESULT CopyDirtyRegions(
            _In_ CD3D12CopyManager* pCopyManager,
            __in UINT cDirtyRects,
            __in_ecount(cDirtyRects) const CMilRectU* prgDirtyRects,
            __in_ecount(1) IDirect3DSurface9* pIDestSurface) override;

    private:
        Microsoft::WRL::ComPtr<ID3D12Resource> m_SrcResource;
    };
};

