// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

#include "precomp.hpp"

class CMilShaderEffectDuce;
class CMilPixelShaderDuce;
class CD3D12ShaderConvBridge;

// Native GPU execution pipeline for WPF ShaderEffect (ps_2_0 / ps_3_0).
// Translates legacy D3D9 pixel shader bytecode to SM5 DXBC via the vendored
// MIT microsoft/D3D9On12 ShaderConverter, caches compiled ID3D11PixelShader
// instances by bytecode hash, and executes fullscreen passes on the shared
// D3D11On12 device isolated via ID3DDeviceContextState so Direct2D state
// (including active BeginLayer stacks) is never disturbed.
class CD3D12ShaderEffectPipeline
{
public:
    CD3D12ShaderEffectPipeline();
    ~CD3D12ShaderEffectPipeline();

    HRESULT Initialize(
        ID3D11Device *pD3D11Device,
        ID3D11DeviceContext *pD3D11Context);

    void ReleaseDeviceResources();

    // Runs pShaderEffect into pOutputRtv (uWidth x uHeight, BGRA8 premultiplied).
    // Caller must have flushed D2D on pDestRT and pImplicitInputRTB before invoking
    // (this method also flushes any intermediate brush RTs it renders).
    HRESULT ExecuteShaderEffect(
        CMilShaderEffectDuce *pShaderEffect,
        CContextState *pContextState,
        IRenderTargetInternal *pDestRT,
        CMILMatrix *pScaleTransform,
        UINT uIntermediateWidth,
        UINT uIntermediateHeight,
        ID3D11Texture2D *pImplicitInputTex,
        ID3D11RenderTargetView *pOutputRtv);

private:
    struct CachedPixelShader
    {
        Microsoft::WRL::ComPtr<ID3D11PixelShader> spPixelShader;
        std::vector<BYTE> legacyBytecode;
        // Inline constants reported by ShaderConverter (used when relative indexing is active)
        std::vector<float> inlineFloatRegValues; // 4 floats per entry
        std::vector<UINT> inlineFloatRegIndices;
        std::vector<int> inlineIntRegValues; // 4 ints per entry
        std::vector<UINT> inlineIntRegIndices;
        std::vector<UINT> inlineBoolRegValues;
        std::vector<UINT> inlineBoolRegIndices;
        UINT maxFloatConstsUsed = 0;
        UINT maxIntConstsUsed = 0;
        UINT maxBoolConstsUsed = 0;
        bool valid = false;
    };

    HRESULT EnsureInitializedLocked();
    HRESULT CreateFullscreenQuadVertexShaderLocked();
    HRESULT GetOrTranslatePixelShaderLocked(
        const BYTE *pBytecode,
        UINT cbBytecode,
        CachedPixelShader **ppCached);
    HRESULT TranslateD3D9PixelShaderToDxbcLocked(
        const BYTE *pBytecode,
        UINT cbBytecode,
        CachedPixelShader &outEntry,
        std::vector<BYTE> &outDxbc);

    CRITICAL_SECTION m_cs;
    bool m_fInitialized;

    Microsoft::WRL::ComPtr<ID3D11Device> m_spD3D11Device;
    Microsoft::WRL::ComPtr<ID3D11Device1> m_spD3D11Device1;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> m_spD3D11Context;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext1> m_spD3D11Context1;
    Microsoft::WRL::ComPtr<ID3D10Multithread> m_spMultithread;
    Microsoft::WRL::ComPtr<ID3DDeviceContextState> m_spEffectContextState;

    Microsoft::WRL::ComPtr<ID3D11VertexShader> m_spQuadVS;
    Microsoft::WRL::ComPtr<ID3D11Buffer> m_spFloatCB;
    Microsoft::WRL::ComPtr<ID3D11Buffer> m_spIntCB;
    Microsoft::WRL::ComPtr<ID3D11Buffer> m_spBoolCB;
    Microsoft::WRL::ComPtr<ID3D11SamplerState> m_spLinearClampSampler;
    Microsoft::WRL::ComPtr<ID3D11SamplerState> m_spPointClampSampler;
    Microsoft::WRL::ComPtr<ID3D11RasterizerState> m_spRasterizerState;
    Microsoft::WRL::ComPtr<ID3D11DepthStencilState> m_spDepthStencilState;
    Microsoft::WRL::ComPtr<ID3D11BlendState> m_spOpaqueBlendState;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spTransparent1x1Tex;
    Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> m_spTransparent1x1Srv;

    std::unique_ptr<CD3D12ShaderConvBridge> m_spConverter;
    std::unordered_map<UINT64, std::unique_ptr<CachedPixelShader>> m_shaderCache;
};
