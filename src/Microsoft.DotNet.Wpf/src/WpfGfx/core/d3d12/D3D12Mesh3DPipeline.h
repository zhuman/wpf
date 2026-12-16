// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

class CD3D12RenderTargetBase;

class CD3D12Mesh3DPipeline
{
public:
    CD3D12Mesh3DPipeline();
    ~CD3D12Mesh3DPipeline();

    CD3D12Mesh3DPipeline(const CD3D12Mesh3DPipeline &) = delete;
    CD3D12Mesh3DPipeline &operator=(const CD3D12Mesh3DPipeline &) = delete;

    HRESULT EnsureInitialized(
        ID3D11Device *pD3D11Device,
        ID3D11DeviceContext *pD3D11Context
        );

    void Reset();

    HRESULT Clear3DTargets(
        ID3D11RenderTargetView *pColorRtv,
        ID3D11DepthStencilView *pDepthDsv,
        bool fClearDepth,
        FLOAT clearZ
        );

    HRESULT ResolveMsaaToResolved(
        ID3D11Texture2D *pResolvedTex,
        ID3D11Texture2D *pMsaaTex
        );

    HRESULT DrawMesh3D(
        CD3D12RenderTargetBase *pRenderTarget,
        CContextState *pContextState,
        BrushContext *pBrushContext,
        CMILMesh3D *pMesh3D,
        CMILShader *pShader,
        ID3D11RenderTargetView *pColorRtv,
        ID3D11DepthStencilView *pDepthDsv,
        UINT targetWidth,
        UINT targetHeight,
        const D3D11_RECT &boundsRect,
        bool fUseZBuffer,
        bool fMultisample
        );

private:
    struct MeshBufferEntry
    {
        UINT64 meshId;
        UINT64 geometryVersion;
        UINT vertexCount;
        UINT indexCount;
        UINT64 lastUsedTick;
        Microsoft::WRL::ComPtr<ID3D11Buffer> spVB;
        Microsoft::WRL::ComPtr<ID3D11Buffer> spIB;
    };

    struct BitmapSrvEntry
    {
        IWGXBitmapSource *pKey;
        UINT uniqueness;
        UINT width;
        UINT height;
        UINT64 lastUsedTick;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> spTex;
        Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> spSrv;
    };

    struct SamplerCacheEntry
    {
        D3D11_FILTER filter;
        D3D11_TEXTURE_ADDRESS_MODE addrU;
        D3D11_TEXTURE_ADDRESS_MODE addrV;
        Microsoft::WRL::ComPtr<ID3D11SamplerState> spSampler;
    };

    HRESULT GetOrCreateMeshBuffersLocked(
        CMILMesh3D *pMesh3D,
        Microsoft::WRL::ComPtr<ID3D11Buffer> &spVB,
        Microsoft::WRL::ComPtr<ID3D11Buffer> &spIB,
        UINT &uVertexCount,
        UINT &uIndexCount
        );

    HRESULT GetOrCreateBitmapSrvLocked(
        IWGXBitmapSource *pSource,
        ID3D11Texture2D *pPreResolvedGpuTex,
        Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> &spSrv,
        UINT &uTexWidth,
        UINT &uTexHeight
        );

    HRESULT GetOrCreateSamplerLocked(
        MilBitmapInterpolationMode::Enum interpMode,
        MilBitmapWrapMode::Enum wrapMode,
        Microsoft::WRL::ComPtr<ID3D11SamplerState> &spSampler
        );

    void ResetLocked();

private:
    CRITICAL_SECTION m_cs;
    bool m_fInitialized;
    UINT64 m_lruTick;

    Microsoft::WRL::ComPtr<ID3D11Device> m_spD3D11Device;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> m_spD3D11Context;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext1> m_spD3D11Context1;
    Microsoft::WRL::ComPtr<ID3D10Multithread> m_spMultithread;
    Microsoft::WRL::ComPtr<ID3DDeviceContextState> m_spDeviceContextState;

    Microsoft::WRL::ComPtr<ID3D11VertexShader> m_spVS;
    Microsoft::WRL::ComPtr<ID3D11PixelShader> m_spPS;
    Microsoft::WRL::ComPtr<ID3D11InputLayout> m_spInputLayout;

    Microsoft::WRL::ComPtr<ID3D11Buffer> m_spTransformCB;
    Microsoft::WRL::ComPtr<ID3D11Buffer> m_spLightCB;
    Microsoft::WRL::ComPtr<ID3D11Buffer> m_spMaterialPSCB;
    Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> m_spWhiteSrv;

    // [cullIndex: 0=None, 1=CW, 2=CCW][msaa: 0=1x, 1=4x]
    Microsoft::WRL::ComPtr<ID3D11RasterizerState> m_spRasterStates[3][2];
    // [cmpFunc: 0..7 -> NEVER..ALWAYS][writeMask: 0=ZERO, 1=ALL]
    Microsoft::WRL::ComPtr<ID3D11DepthStencilState> m_spDepthStates[8][2];
    Microsoft::WRL::ComPtr<ID3D11DepthStencilState> m_spDepthDisabled;

    Microsoft::WRL::ComPtr<ID3D11BlendState> m_spBlendSourceOver;
    Microsoft::WRL::ComPtr<ID3D11BlendState> m_spBlendSourceAdd;

    std::vector<MeshBufferEntry> m_meshCache;
    std::vector<BitmapSrvEntry> m_bitmapSrvCache;
    std::vector<SamplerCacheEntry> m_samplerCache;
    std::vector<BYTE> m_uploadScratch;
};
