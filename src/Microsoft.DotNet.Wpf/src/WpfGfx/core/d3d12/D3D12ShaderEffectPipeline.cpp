// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12ShaderEffectPipeline.h"
#include "D3D12ShaderConvBridge.h"
#include "D3D12BitmapRenderTarget.h"

using Microsoft::WRL::ComPtr;

namespace
{

constexpr UINT kMaxFloatConstRegs = 224; // D3D9 ps_3_0 max c0..c223
constexpr UINT kMaxIntConstRegs = 16;    // D3D9 ps_3_0 max i0..i15
constexpr UINT kMaxBoolConstRegs = 16;   // D3D9 ps_3_0 max b0..b15 (packed 4 per uint4)
constexpr UINT kMaxSamplers = 16;
constexpr UINT kMaxCachedShaders = 256;

// FourCC helper for DXBC chunk headers
constexpr UINT32 MakeFourCC(char a, char b, char c, char d)
{
    return static_cast<UINT32>(static_cast<UINT8>(a)) |
           (static_cast<UINT32>(static_cast<UINT8>(b)) << 8) |
           (static_cast<UINT32>(static_cast<UINT8>(c)) << 16) |
           (static_cast<UINT32>(static_cast<UINT8>(d)) << 24);
}

// 64-bit FNV-1a hash for D3D9 shader bytecode lookup
UINT64 HashBytecode(const BYTE *pData, UINT cbSize)
{
    UINT64 h = 14695981039346656037ULL;
    for (UINT i = 0; i < cbSize; ++i)
    {
        h ^= static_cast<UINT64>(pData[i]);
        h *= 1099511628211ULL;
    }
    return h;
}

// ============================================================================
// DXBC container builder & Microsoft/DXBC modified-MD5 checksum signer
// ============================================================================

inline UINT32 RotL32(UINT32 x, UINT32 n)
{
    return (x << n) | (x >> (32u - n));
}

void Md5TransformBlock(UINT32 state[4], const UINT32 w[16])
{
    static constexpr UINT32 kShift[64] = {
        7, 12, 17, 22,  7, 12, 17, 22,  7, 12, 17, 22,  7, 12, 17, 22,
        5,  9, 14, 20,  5,  9, 14, 20,  5,  9, 14, 20,  5,  9, 14, 20,
        4, 11, 16, 23,  4, 11, 16, 23,  4, 11, 16, 23,  4, 11, 16, 23,
        6, 10, 15, 21,  6, 10, 15, 21,  6, 10, 15, 21,  6, 10, 15, 21
    };

    static constexpr UINT32 kSin[64] = {
        0xd76aa478u, 0xe8c7b756u, 0x242070dbu, 0xc1bdceeeu,
        0xf57c0fafu, 0x4787c62au, 0xa8304613u, 0xfd469501u,
        0x698098d8u, 0x8b44f7afu, 0xffff5bb1u, 0x895cd7beu,
        0x6b901122u, 0xfd987193u, 0xa679438eu, 0x49b40821u,
        0xf61e2562u, 0xc040b340u, 0x265e5a51u, 0xe9b6c7aau,
        0xd62f105du, 0x02441453u, 0xd8a1e681u, 0xe7d3fbc8u,
        0x21e1cde6u, 0xc33707d6u, 0xf4d50d87u, 0x455a14edu,
        0xa9e3e905u, 0xfcefa3f8u, 0x676f02d9u, 0x8d2a4c8au,
        0xfffa3942u, 0x8771f681u, 0x6d9d6122u, 0xfde5380cu,
        0xa4beea44u, 0x4bdecfa9u, 0xf6bb4b60u, 0xbebfbc70u,
        0x289b7ec6u, 0xeaa127fau, 0xd4ef3085u, 0x04881d05u,
        0xd9d4d039u, 0xe6db99e5u, 0x1fa27cf8u, 0xc4ac5665u,
        0xf4292244u, 0x432aff97u, 0xab9423a7u, 0xfc93a039u,
        0x655b59c3u, 0x8f0ccc92u, 0xffeff47du, 0x85845dd1u,
        0x6fa87e4fu, 0xfe2ce6e0u, 0xa3014314u, 0x4e0811a1u,
        0xf7537e82u, 0xbd3af235u, 0x2ad7d2bbu, 0xeb86d391u
    };

    UINT32 a = state[0];
    UINT32 b = state[1];
    UINT32 c = state[2];
    UINT32 d = state[3];

    for (UINT32 i = 0; i < 64; ++i)
    {
        UINT32 f = 0;
        UINT32 g = 0;
        if (i < 16)
        {
            f = (b & c) | ((~b) & d);
            g = i;
        }
        else if (i < 32)
        {
            f = (d & b) | ((~d) & c);
            g = (5u * i + 1u) & 15u;
        }
        else if (i < 48)
        {
            f = b ^ c ^ d;
            g = (3u * i + 5u) & 15u;
        }
        else
        {
            f = c ^ (b | (~d));
            g = (7u * i) & 15u;
        }

        UINT32 tmp = d;
        d = c;
        c = b;
        b = b + RotL32(a + f + kSin[i] + w[g], kShift[i]);
        a = tmp;
    }

    state[0] += a;
    state[1] += b;
    state[2] += c;
    state[3] += d;
}

// Computes the standard DXBC modified-MD5 hash over bytes [20..totalSize)
// and writes the 16-byte digest into bytes [4..20).
void SignDxbcContainer(std::vector<BYTE> &container)
{
    if (container.size() < 20)
    {
        return;
    }

    const BYTE *pData = container.data() + 20;
    const UINT32 dataSize = static_cast<UINT32>(container.size() - 20);
    const UINT32 bitLength = dataSize * 8u;

    UINT32 state[4] = {
        0x67452301u,
        0xefcdab89u,
        0x98badcfeu,
        0x10325476u
    };

    const UINT32 fullBlocksBytes = dataSize & ~63u;
    for (UINT32 offset = 0; offset < fullBlocksBytes; offset += 64u)
    {
        UINT32 w[16];
        memcpy(w, pData + offset, 64u);
        Md5TransformBlock(state, w);
    }

    const UINT32 rem = dataSize - fullBlocksBytes;
    const BYTE *pTail = pData + fullBlocksBytes;

    if (rem >= 56u)
    {
        BYTE padBlock[64] = {};
        memcpy(padBlock, pTail, rem);
        padBlock[rem] = 0x80;

        UINT32 w[16];
        memcpy(w, padBlock, 64u);
        Md5TransformBlock(state, w);

        UINT32 finalBlock[16] = {};
        finalBlock[0] = bitLength;
        finalBlock[15] = (bitLength >> 2) | 1u;
        Md5TransformBlock(state, finalBlock);
    }
    else
    {
        BYTE finalBytes[64] = {};
        memcpy(finalBytes, &bitLength, 4u);
        if (rem > 0u)
        {
            memcpy(finalBytes + 4u, pTail, rem);
        }
        finalBytes[4u + rem] = 0x80;

        UINT32 finalBlock[16];
        memcpy(finalBlock, finalBytes, 64u);
        finalBlock[15] = (bitLength >> 2) | 1u;
        Md5TransformBlock(state, finalBlock);
    }

    memcpy(container.data() + 4, state, 16u);
}

struct DxbcSigParamSpec
{
    const char *semanticName;
    UINT32 semanticIndex;
    UINT32 systemValueType; // D3D_NAME
    UINT32 componentType;   // D3D_REGISTER_COMPONENT_TYPE
    UINT32 registerIndex;
    UINT8 mask;
    UINT8 readWriteMask;
};

#pragma pack(push, 1)
struct DxbcSigParamBinary
{
    UINT32 nameOffset;
    UINT32 semanticIndex;
    UINT32 systemValueType;
    UINT32 componentType;
    UINT32 registerIndex;
    UINT8 mask;
    UINT8 readWriteMask;
    UINT16 reserved;
};
#pragma pack(pop)
static_assert(sizeof(DxbcSigParamBinary) == 24, "DXBC signature param size mismatch");

std::vector<BYTE> BuildSignatureChunk(const std::vector<DxbcSigParamSpec> &params)
{
    const UINT32 count = static_cast<UINT32>(params.size());
    const UINT32 tableOffset = 8u;
    const UINT32 stringTableStart = tableOffset + count * sizeof(DxbcSigParamBinary);

    std::vector<BYTE> chunk;
    chunk.resize(stringTableStart, 0);

    UINT32 header[2] = { count, 8u };
    memcpy(chunk.data(), header, sizeof(header));

    for (UINT32 i = 0; i < count; ++i)
    {
        const DxbcSigParamSpec &spec = params[i];
        DxbcSigParamBinary bin = {};
        bin.nameOffset = static_cast<UINT32>(chunk.size());
        bin.semanticIndex = spec.semanticIndex;
        bin.systemValueType = spec.systemValueType;
        bin.componentType = spec.componentType;
        bin.registerIndex = spec.registerIndex;
        bin.mask = spec.mask;
        bin.readWriteMask = spec.readWriteMask;
        bin.reserved = 0;

        memcpy(chunk.data() + tableOffset + i * sizeof(DxbcSigParamBinary), &bin, sizeof(bin));

        const size_t nameLen = strlen(spec.semanticName) + 1;
        chunk.insert(
            chunk.end(),
            reinterpret_cast<const BYTE *>(spec.semanticName),
            reinterpret_cast<const BYTE *>(spec.semanticName) + nameLen);
    }

    // Pad chunk payload to 4-byte boundary (matching D3DCompiler/DxbcBuilder)
    while ((chunk.size() & 3u) != 0u)
    {
        chunk.push_back(0xAB);
    }

    return chunk;
}

struct DxbcChunkSpec
{
    UINT32 fourCC;
    const BYTE *pData;
    UINT32 cbData;
};

std::vector<BYTE> BuildDxbcContainer(const std::vector<DxbcChunkSpec> &chunks)
{
    const UINT32 chunkCount = static_cast<UINT32>(chunks.size());
    const UINT32 headerBytes = 32u + chunkCount * 4u;

    UINT32 totalSize = headerBytes;
    std::vector<UINT32> offsets(chunkCount);
    for (UINT32 i = 0; i < chunkCount; ++i)
    {
        offsets[i] = totalSize;
        totalSize += 8u + chunks[i].cbData;
    }

    std::vector<BYTE> out(totalSize, 0);

    UINT32 magic = MakeFourCC('D', 'X', 'B', 'C');
    UINT32 version = 1u;
    memcpy(out.data() + 0, &magic, 4u);
    // bytes [4..20) filled by SignDxbcContainer
    memcpy(out.data() + 20, &version, 4u);
    memcpy(out.data() + 24, &totalSize, 4u);
    memcpy(out.data() + 28, &chunkCount, 4u);
    memcpy(out.data() + 32, offsets.data(), chunkCount * 4u);

    for (UINT32 i = 0; i < chunkCount; ++i)
    {
        BYTE *pDst = out.data() + offsets[i];
        memcpy(pDst + 0, &chunks[i].fourCC, 4u);
        memcpy(pDst + 4, &chunks[i].cbData, 4u);
        if (chunks[i].cbData > 0 && chunks[i].pData)
        {
            memcpy(pDst + 8, chunks[i].pData, chunks[i].cbData);
        }
    }

    SignDxbcContainer(out);
    return out;
}

bool IsD3D12ShaderTraceEnabled()
{
    static int s_enabled = -1;
    if (s_enabled < 0)
    {
        wchar_t val[16] = {};
        s_enabled = (GetEnvironmentVariableW(L"DOTNET_WPF_D3D12_TRACE", val, ARRAYSIZE(val)) > 0 && val[0] != L'0') ? 1 : 0;
    }
    return s_enabled != 0;
}

void DumpD3D11InfoQueueIfTracing(ID3D11Device *pDevice, const char *pContext, HRESULT hr)
{
    if (!IsD3D12ShaderTraceEnabled())
    {
        return;
    }

    char header[256] = {};
    _snprintf_s(header, _TRUNCATE, "[wpf-d3d12-shader] %s hr=0x%08X\n", pContext, static_cast<unsigned int>(hr));
    OutputDebugStringA(header);
    fputs(header, stderr);

    if (pDevice)
    {
        ComPtr<ID3D11InfoQueue> spInfoQueue;
        if (SUCCEEDED(pDevice->QueryInterface(IID_PPV_ARGS(&spInfoQueue))) && spInfoQueue)
        {
            const UINT64 count = spInfoQueue->GetNumStoredMessages();
            for (UINT64 i = 0; i < count; ++i)
            {
                SIZE_T cbMsg = 0;
                if (SUCCEEDED(spInfoQueue->GetMessage(i, nullptr, &cbMsg)) && cbMsg > 0)
                {
                    std::vector<BYTE> buf(cbMsg);
                    auto *pMsg = reinterpret_cast<D3D11_MESSAGE *>(buf.data());
                    if (SUCCEEDED(spInfoQueue->GetMessage(i, pMsg, &cbMsg)) && pMsg->pDescription)
                    {
                        fprintf(stderr, "  [D3D11] (%d) %s\n", static_cast<int>(pMsg->Severity), pMsg->pDescription);
                        OutputDebugStringA(pMsg->pDescription);
                        OutputDebugStringA("\n");
                    }
                }
            }
            spInfoQueue->ClearStoredMessages();
        }
    }
    fflush(stderr);
}

std::vector<DxbcSigParamSpec> BuildFullscreenQuadOutputSignature(bool isInputSig)
{
    // For OSGN, readWriteMask represents "never written" mask (0x0 = all written).
    // For ISGN, readWriteMask represents "read" mask (0xF = all potentially read).
    const UINT8 rwMask = isInputSig ? 0x0Fu : 0x00u;
    return {
        { "SV_Position", 0, 1u /* D3D_NAME_POSITION */,  3u /* FLOAT32 */, 0, 0x0F, rwMask },
        { "COLOR",       0, 0u /* D3D_NAME_UNDEFINED */, 3u /* FLOAT32 */, 1, 0x0F, rwMask },
        { "TEXCOORD",    0, 0u /* D3D_NAME_UNDEFINED */, 3u /* FLOAT32 */, 2, 0x0F, rwMask }
    };
}

// Helper: extract a D3D11Texture2D from an IMILRenderTargetBitmap produced by
// CD3D12RenderTargetBase::CreateRenderTargetBitmap (e.g. via DrawIntoIntermediate
// or a BitmapCacheBrush).
HRESULT GetGpuTextureFromRenderTargetBitmap(
    IMILRenderTargetBitmap *pRTB,
    UINT realizationCacheIndex,
    ID3D11Texture2D **ppTexture)
{
    if (!pRTB || !ppTexture)
    {
        return E_INVALIDARG;
    }

    *ppTexture = nullptr;

    IMILRenderTargetBitmap *pSubRTNoRef = pRTB;
    CMetaBitmapRenderTarget *pMetaRT = nullptr;
    if (SUCCEEDED(pRTB->QueryInterface(
            IID_CMetaBitmapRenderTarget,
            reinterpret_cast<void **>(&pMetaRT))) && pMetaRT)
    {
        IMILRenderTargetBitmap *pResolved = nullptr;
        if (SUCCEEDED(pMetaRT->GetCompatibleSubRenderTargetNoRef(
                realizationCacheIndex,
                DisplayId::None,
                &pResolved)) && pResolved)
        {
            pSubRTNoRef = pResolved;
        }
    }

    IWGXBitmapSource *pSource = nullptr;
    HRESULT hr = pSubRTNoRef->GetBitmapSource(&pSource);
    if (pMetaRT)
    {
        pMetaRT->Release();
    }
    if (FAILED(hr) || !pSource)
    {
        return FAILED(hr) ? hr : E_FAIL;
    }

    ComPtr<ID3D12BackedBitmap> spBacked;
    hr = pSource->QueryInterface(__uuidof(ID3D12BackedBitmap), reinterpret_cast<void **>(spBacked.GetAddressOf()));
    pSource->Release();
    if (FAILED(hr) || !spBacked)
    {
        return FAILED(hr) ? hr : E_NOINTERFACE;
    }

    return spBacked->GetD3D11Texture(ppTexture);
}

} // anonymous namespace

// ============================================================================
// CD3D12ShaderEffectPipeline
// ============================================================================

CD3D12ShaderEffectPipeline::CD3D12ShaderEffectPipeline()
    : m_fInitialized(false)
{
    InitializeCriticalSection(&m_cs);
}

CD3D12ShaderEffectPipeline::~CD3D12ShaderEffectPipeline()
{
    ReleaseDeviceResources();
    DeleteCriticalSection(&m_cs);
}

HRESULT CD3D12ShaderEffectPipeline::Initialize(
    ID3D11Device *pD3D11Device,
    ID3D11DeviceContext *pD3D11Context)
{
    if (!pD3D11Device || !pD3D11Context)
    {
        return E_INVALIDARG;
    }

    EnterCriticalSection(&m_cs);
    ReleaseDeviceResources();

    m_spD3D11Device = pD3D11Device;
    m_spD3D11Context = pD3D11Context;
    m_spD3D11Device.As(&m_spD3D11Device1);
    m_spD3D11Context.As(&m_spD3D11Context1);
    m_spD3D11Device.As(&m_spMultithread);

    HRESULT hr = EnsureInitializedLocked();
    if (FAILED(hr))
    {
        DumpD3D11InfoQueueIfTracing(m_spD3D11Device.Get(), "EnsureInitializedLocked", hr);
        ReleaseDeviceResources();
    }

    LeaveCriticalSection(&m_cs);
    return hr;
}

void CD3D12ShaderEffectPipeline::ReleaseDeviceResources()
{
    EnterCriticalSection(&m_cs);
    m_fInitialized = false;
    m_shaderCache.clear();
    m_spConverter.reset();
    m_spTransparent1x1Srv.Reset();
    m_spTransparent1x1Tex.Reset();
    m_spOpaqueBlendState.Reset();
    m_spDepthStencilState.Reset();
    m_spRasterizerState.Reset();
    m_spPointClampSampler.Reset();
    m_spLinearClampSampler.Reset();
    m_spBoolCB.Reset();
    m_spIntCB.Reset();
    m_spFloatCB.Reset();
    m_spQuadVS.Reset();
    m_spEffectContextState.Reset();
    m_spMultithread.Reset();
    m_spD3D11Context1.Reset();
    m_spD3D11Context.Reset();
    m_spD3D11Device1.Reset();
    m_spD3D11Device.Reset();
    LeaveCriticalSection(&m_cs);
}

HRESULT CD3D12ShaderEffectPipeline::EnsureInitializedLocked()
{
    if (m_fInitialized)
    {
        return S_OK;
    }

    if (!m_spD3D11Device || !m_spD3D11Context || !m_spD3D11Device1 || !m_spD3D11Context1)
    {
        return E_FAIL;
    }

    // 1. Create isolated ID3DDeviceContextState so ShaderEffect D3D11 calls never disturb D2D1 state
    D3D_FEATURE_LEVEL fl = m_spD3D11Device->GetFeatureLevel();
    HRESULT hr = m_spD3D11Device1->CreateDeviceContextState(
        0,
        &fl,
        1,
        D3D11_SDK_VERSION,
        __uuidof(ID3D11Device1),
        nullptr,
        &m_spEffectContextState);
    if (FAILED(hr))
    {
        return hr;
    }

    // 2. Assemble & create fullscreen-quad SM5 vertex shader (SV_VertexID -> o0/o1/o2)
    hr = CreateFullscreenQuadVertexShaderLocked();
    if (FAILED(hr))
    {
        return hr;
    }

    // 3. Create dynamic constant buffers matching ShaderConverter slots (b0=float, b1=int, b2=bool)
    auto createDynamicCB = [&](UINT byteWidth, ComPtr<ID3D11Buffer> &spOut) -> HRESULT
    {
        D3D11_BUFFER_DESC desc = {};
        desc.ByteWidth = byteWidth;
        desc.Usage = D3D11_USAGE_DYNAMIC;
        desc.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
        return m_spD3D11Device->CreateBuffer(&desc, nullptr, &spOut);
    };

    hr = createDynamicCB(kMaxFloatConstRegs * 4u * sizeof(float), m_spFloatCB);
    if (FAILED(hr))
    {
        return hr;
    }
    hr = createDynamicCB(kMaxIntConstRegs * 4u * sizeof(int), m_spIntCB);
    if (FAILED(hr))
    {
        return hr;
    }
    hr = createDynamicCB(kMaxBoolConstRegs * sizeof(UINT32), m_spBoolCB);
    if (FAILED(hr))
    {
        return hr;
    }

    // 4. Create bilinear-clamp and point-clamp sampler states (matching WPF ShaderEffect clamp behavior)
    D3D11_SAMPLER_DESC sampDesc = {};
    sampDesc.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
    sampDesc.AddressU = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampDesc.AddressV = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampDesc.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampDesc.ComparisonFunc = D3D11_COMPARISON_NEVER;
    sampDesc.MinLOD = 0.0f;
    sampDesc.MaxLOD = D3D11_FLOAT32_MAX;
    hr = m_spD3D11Device->CreateSamplerState(&sampDesc, &m_spLinearClampSampler);
    if (FAILED(hr))
    {
        return hr;
    }

    sampDesc.Filter = D3D11_FILTER_MIN_MAG_MIP_POINT;
    hr = m_spD3D11Device->CreateSamplerState(&sampDesc, &m_spPointClampSampler);
    if (FAILED(hr))
    {
        return hr;
    }

    // 5. Create fixed pipeline states (no culling, no depth test, opaque write to intermediate output)
    D3D11_RASTERIZER_DESC rastDesc = {};
    rastDesc.FillMode = D3D11_FILL_SOLID;
    rastDesc.CullMode = D3D11_CULL_NONE;
    rastDesc.DepthClipEnable = TRUE;
    hr = m_spD3D11Device->CreateRasterizerState(&rastDesc, &m_spRasterizerState);
    if (FAILED(hr))
    {
        return hr;
    }

    D3D11_DEPTH_STENCIL_DESC dsDesc = {};
    dsDesc.DepthEnable = FALSE;
    dsDesc.StencilEnable = FALSE;
    hr = m_spD3D11Device->CreateDepthStencilState(&dsDesc, &m_spDepthStencilState);
    if (FAILED(hr))
    {
        return hr;
    }

    D3D11_BLEND_DESC blendDesc = {};
    blendDesc.RenderTarget[0].BlendEnable = FALSE;
    blendDesc.RenderTarget[0].RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
    hr = m_spD3D11Device->CreateBlendState(&blendDesc, &m_spOpaqueBlendState);
    if (FAILED(hr))
    {
        return hr;
    }

    // 6. Create 1x1 transparent-black fallback SRV for unbound samplers
    UINT32 zeroPixel = 0;
    D3D11_TEXTURE2D_DESC texDesc = {};
    texDesc.Width = 1;
    texDesc.Height = 1;
    texDesc.MipLevels = 1;
    texDesc.ArraySize = 1;
    texDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    texDesc.SampleDesc.Count = 1;
    texDesc.Usage = D3D11_USAGE_IMMUTABLE;
    texDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE;

    D3D11_SUBRESOURCE_DATA initData = {};
    initData.pSysMem = &zeroPixel;
    initData.SysMemPitch = 4;

    hr = m_spD3D11Device->CreateTexture2D(&texDesc, &initData, &m_spTransparent1x1Tex);
    if (FAILED(hr))
    {
        return hr;
    }

    hr = m_spD3D11Device->CreateShaderResourceView(m_spTransparent1x1Tex.Get(), nullptr, &m_spTransparent1x1Srv);
    if (FAILED(hr))
    {
        return hr;
    }

    m_spConverter = std::make_unique<CD3D12ShaderConvBridge>();
    m_fInitialized = true;
    return S_OK;
}

HRESULT CD3D12ShaderEffectPipeline::CreateFullscreenQuadVertexShaderLocked()
{
    std::vector<BYTE> shex;
    HRESULT hr = CD3D12ShaderConvBridge::BuildFullscreenQuadVertexShaderShex(shex);
    if (FAILED(hr) || shex.empty())
    {
        return FAILED(hr) ? hr : E_FAIL;
    }

    std::vector<DxbcSigParamSpec> isgnParams = {
        { "SV_VertexID", 0, static_cast<UINT32>(D3D_NAME_VERTEX_ID), static_cast<UINT32>(D3D_REGISTER_COMPONENT_UINT32), 0, 0x01, 0x01 }
    };
    std::vector<DxbcSigParamSpec> osgnParams = BuildFullscreenQuadOutputSignature(false);

    std::vector<BYTE> isgnChunk = BuildSignatureChunk(isgnParams);
    std::vector<BYTE> osgnChunk = BuildSignatureChunk(osgnParams);

    std::vector<BYTE> dxbc = BuildDxbcContainer({
        { MakeFourCC('I', 'S', 'G', 'N'), isgnChunk.data(), static_cast<UINT32>(isgnChunk.size()) },
        { MakeFourCC('O', 'S', 'G', 'N'), osgnChunk.data(), static_cast<UINT32>(osgnChunk.size()) },
        { MakeFourCC('S', 'H', 'E', 'X'), shex.data(),      static_cast<UINT32>(shex.size()) }
    });

    hr = m_spD3D11Device->CreateVertexShader(dxbc.data(), dxbc.size(), nullptr, &m_spQuadVS);
    if (FAILED(hr))
    {
        DumpD3D11InfoQueueIfTracing(m_spD3D11Device.Get(), "CreateVertexShader(QuadVS)", hr);
    }
    return hr;
}

HRESULT CD3D12ShaderEffectPipeline::TranslateD3D9PixelShaderToDxbcLocked(
    const BYTE *pBytecode,
    UINT cbBytecode,
    CachedPixelShader &outEntry,
    std::vector<BYTE> &outDxbc)
{
    if (!pBytecode || cbBytecode < 4 || !m_spConverter)
    {
        return E_INVALIDARG;
    }

    D3D12TranslatedPixelShader translated;
    HRESULT hr = m_spConverter->TranslatePixelShader(pBytecode, cbBytecode, translated);
    if (FAILED(hr) || translated.shexBytecode.empty())
    {
        DumpD3D11InfoQueueIfTracing(m_spD3D11Device.Get(), "TranslatePixelShader", FAILED(hr) ? hr : E_FAIL);
        return FAILED(hr) ? hr : E_FAIL;
    }

    // Build PS ISGN matching our VS OSGN with exact readWriteMask from ShaderConverter's declared PS inputs,
    // plus any extra system semantics appended by ShaderConverter (e.g. VFACE, or VPOS on a new register).
    std::vector<DxbcSigParamSpec> isgnParams = BuildFullscreenQuadOutputSignature(true);
    for (DxbcSigParamSpec &param : isgnParams)
    {
        if (param.registerIndex < 16u)
        {
            param.readWriteMask = translated.psInputDeclaredMask[param.registerIndex];
        }
    }

    for (const D3D12AddedSystemSemantic &sysDecl : translated.addedSystemSemantics)
    {
        if (sysDecl.kind == D3D12AddedSystemSemantic::VFace)
        {
            isgnParams.push_back({
                "SV_IsFrontFace",
                0,
                static_cast<UINT32>(D3D_NAME_IS_FRONT_FACE),
                static_cast<UINT32>(D3D_REGISTER_COMPONENT_UINT32),
                sysDecl.regIndex,
                0x01,
                0x01
            });
        }
        else if (sysDecl.kind == D3D12AddedSystemSemantic::VPos)
        {
            bool updatedExisting = false;
            for (DxbcSigParamSpec &param : isgnParams)
            {
                if (param.registerIndex == sysDecl.regIndex)
                {
                    param.readWriteMask = 0x0F;
                    updatedExisting = true;
                    break;
                }
            }
            if (!updatedExisting)
            {
                isgnParams.push_back({
                    "SV_Position",
                    0,
                    static_cast<UINT32>(D3D_NAME_POSITION),
                    static_cast<UINT32>(D3D_REGISTER_COMPONENT_FLOAT32),
                    sysDecl.regIndex,
                    0x0F,
                    0x0F
                });
            }
        }
    }

    // Build PS OSGN from outputRegistersMask: bits 0..3 are oC0..oC3 (SV_Target0..3),
    // bit 4 (0x10 = DEPTH_OUTPUT_MASK) is oDepth (SV_Depth). Always emit at least SV_Target0.
    const UINT8 colorMask = (translated.outputRegistersMask & 0x0Fu) ? (translated.outputRegistersMask & 0x0Fu) : 0x01u;
    std::vector<DxbcSigParamSpec> osgnParams;
    for (UINT32 reg = 0; reg < 4; ++reg)
    {
        if ((colorMask & (1u << reg)) != 0u)
        {
            osgnParams.push_back({
                "SV_Target",
                reg,
                static_cast<UINT32>(D3D_NAME_TARGET),
                static_cast<UINT32>(D3D_REGISTER_COMPONENT_FLOAT32),
                reg,
                0x0F,
                0x00
            });
        }
    }
    if ((translated.outputRegistersMask & 0x10u) != 0u)
    {
        osgnParams.push_back({
            "SV_Depth",
            0,
            static_cast<UINT32>(D3D_NAME_DEPTH),
            static_cast<UINT32>(D3D_REGISTER_COMPONENT_FLOAT32),
            0xFFFFFFFFu,
            0x01,
            0x00
        });
    }

    std::vector<BYTE> isgnChunk = BuildSignatureChunk(isgnParams);
    std::vector<BYTE> osgnChunk = BuildSignatureChunk(osgnParams);

    outDxbc = BuildDxbcContainer({
        { MakeFourCC('I', 'S', 'G', 'N'), isgnChunk.data(), static_cast<UINT32>(isgnChunk.size()) },
        { MakeFourCC('O', 'S', 'G', 'N'), osgnChunk.data(), static_cast<UINT32>(osgnChunk.size()) },
        { MakeFourCC('S', 'H', 'E', 'X'), translated.shexBytecode.data(), static_cast<UINT32>(translated.shexBytecode.size()) }
    });

    outEntry.maxFloatConstsUsed = translated.maxFloatConstsUsed;
    outEntry.maxIntConstsUsed = translated.maxIntConstsUsed;
    outEntry.maxBoolConstsUsed = translated.maxBoolConstsUsed;
    outEntry.inlineFloatRegIndices = std::move(translated.inlineFloatRegIndices);
    outEntry.inlineFloatRegValues = std::move(translated.inlineFloatRegValues);
    outEntry.inlineIntRegIndices = std::move(translated.inlineIntRegIndices);
    outEntry.inlineIntRegValues = std::move(translated.inlineIntRegValues);
    outEntry.inlineBoolRegIndices = std::move(translated.inlineBoolRegIndices);
    outEntry.inlineBoolRegValues = std::move(translated.inlineBoolRegValues);
    return S_OK;
}

HRESULT CD3D12ShaderEffectPipeline::GetOrTranslatePixelShaderLocked(
    const BYTE *pBytecode,
    UINT cbBytecode,
    CachedPixelShader **ppCached)
{
    *ppCached = nullptr;

    UINT64 key = HashBytecode(pBytecode, cbBytecode);
    auto it = m_shaderCache.find(key);
    if (it != m_shaderCache.end() &&
        it->second->legacyBytecode.size() == cbBytecode &&
        memcmp(it->second->legacyBytecode.data(), pBytecode, cbBytecode) == 0)
    {
        if (!it->second->valid)
        {
            return E_FAIL;
        }
        *ppCached = it->second.get();
        return S_OK;
    }

    if (m_shaderCache.size() >= kMaxCachedShaders)
    {
        m_shaderCache.clear();
    }

    auto entry = std::make_unique<CachedPixelShader>();
    entry->legacyBytecode.assign(pBytecode, pBytecode + cbBytecode);

    std::vector<BYTE> dxbc;
    HRESULT hr = TranslateD3D9PixelShaderToDxbcLocked(pBytecode, cbBytecode, *entry, dxbc);
    if (SUCCEEDED(hr))
    {
        hr = m_spD3D11Device->CreatePixelShader(
            dxbc.data(),
            dxbc.size(),
            nullptr,
            &entry->spPixelShader);
        if (FAILED(hr))
        {
            DumpD3D11InfoQueueIfTracing(m_spD3D11Device.Get(), "CreatePixelShader", hr);
        }
    }

    entry->valid = SUCCEEDED(hr) && (entry->spPixelShader != nullptr);
    CachedPixelShader *pRaw = entry.get();
    m_shaderCache[key] = std::move(entry);

    if (!pRaw->valid)
    {
        return FAILED(hr) ? hr : E_FAIL;
    }

    *ppCached = pRaw;
    return S_OK;
}

HRESULT CD3D12ShaderEffectPipeline::ExecuteShaderEffect(
    CMilShaderEffectDuce *pShaderEffect,
    CContextState *pContextState,
    IRenderTargetInternal *pDestRT,
    CMILMatrix *pScaleTransform,
    UINT uIntermediateWidth,
    UINT uIntermediateHeight,
    ID3D11Texture2D *pImplicitInputTex,
    ID3D11RenderTargetView *pOutputRtv)
{
    if (!pShaderEffect || !pContextState || !pDestRT || !pOutputRtv ||
        uIntermediateWidth == 0 || uIntermediateHeight == 0)
    {
        return E_INVALIDARG;
    }

    CMilPixelShaderDuce *pPixelShader = pShaderEffect->m_data.m_pPixelShader;
    if (!pPixelShader)
    {
        return E_FAIL;
    }

    const BYTE *pBytecode = nullptr;
    UINT cbBytecode = 0;
    HRESULT hr = pPixelShader->GetD3D9Bytecode(&pBytecode, &cbBytecode);
    if (FAILED(hr) || !pBytecode || cbBytecode == 0)
    {
        return FAILED(hr) ? hr : E_FAIL;
    }

    // Phase 1: Realize all brush sampler inputs BEFORE entering the isolated D3D11 pass,
    // because DrawIntoIntermediate uses D2D on intermediate CD3D12BitmapRenderTargets.
    ComPtr<ID3D11Texture2D> samplerTextures[kMaxSamplers];
    bool samplerPointFilter[kMaxSamplers] = {};
    std::vector<IMILRenderTargetBitmap *> ownedIntermediates;

    auto releaseOwnedIntermediates = [&]()
    {
        for (IMILRenderTargetBitmap *pRTB : ownedIntermediates)
        {
            if (pRTB)
            {
                pRTB->Release();
            }
        }
        ownedIntermediates.clear();
    };

    const float fWidth = static_cast<float>(uIntermediateWidth);
    const float fHeight = static_cast<float>(uIntermediateHeight);

    for (UINT32 i = 0; i < pShaderEffect->m_samplerDataCount; ++i)
    {
        CMilShaderEffectDuce::SamplerData *pSamplerData = &pShaderEffect->m_pSamplerData[i];
        UINT32 reg = pSamplerData->GetSamplerRegister();
        if (reg >= kMaxSamplers)
        {
            continue;
        }

        samplerPointFilter[reg] = (pSamplerData->GetSamplingMode() == EFFECT_SAMPLING_MODE_NEAREST_NEIGHBOR);

        CMilBrushDuce *pBrushNoRef = pSamplerData->GetBrushNoRef();
        if (!pBrushNoRef)
        {
            continue;
        }

        if (pBrushNoRef->IsOfType(TYPE_IMPLICITINPUTBRUSH))
        {
            samplerTextures[reg] = pImplicitInputTex;
        }
        else if (pBrushNoRef->IsOfType(TYPE_VISUALBRUSH) || pBrushNoRef->IsOfType(TYPE_IMAGEBRUSH))
        {
            IMILRenderTargetBitmap *pBrushRTB = nullptr;
            hr = pShaderEffect->DrawIntoIntermediate(
                pContextState,
                pBrushNoRef,
                pDestRT,
                fWidth,
                fHeight,
                pScaleTransform,
                &pBrushRTB);
            if (FAILED(hr))
            {
                releaseOwnedIntermediates();
                return hr;
            }
            if (pBrushRTB)
            {
                ownedIntermediates.push_back(pBrushRTB);
                hr = GetGpuTextureFromRenderTargetBitmap(
                    pBrushRTB,
                    pDestRT->GetRealizationCacheIndex(),
                    &samplerTextures[reg]);
                if (FAILED(hr))
                {
                    releaseOwnedIntermediates();
                    return hr;
                }
            }
        }
        else if (pBrushNoRef->IsOfType(TYPE_BITMAPCACHEBRUSH))
        {
            CMilBitmapCacheBrushDuce *pCacheBrush = DYNCAST(CMilBitmapCacheBrushDuce, pBrushNoRef);
            if (pCacheBrush)
            {
                IMILRenderTargetBitmap *pCacheRTB = nullptr;
                hr = pCacheBrush->GetRenderTargetBitmap(
                    pShaderEffect->GetCompositionDeviceNoRef(),
                    pDestRT,
                    &pCacheRTB
                    DBG_ANALYSIS_COMMA_PARAM(CoordinateSpaceId::Device));
                if (SUCCEEDED(hr) && pCacheRTB)
                {
                    ownedIntermediates.push_back(pCacheRTB);
                    GetGpuTextureFromRenderTargetBitmap(
                        pCacheRTB,
                        pDestRT->GetRealizationCacheIndex(),
                        &samplerTextures[reg]);
                }
            }
        }
    }

    // Phase 2: Translate/lookup pixel shader, populate constant buffers, and draw fullscreen quad
    // under both m_cs and ID3D10Multithread so concurrent D2D contexts never observe swapped state.
    EnterCriticalSection(&m_cs);

    hr = EnsureInitializedLocked();
    if (FAILED(hr))
    {
        LeaveCriticalSection(&m_cs);
        releaseOwnedIntermediates();
        return hr;
    }

    CachedPixelShader *pCachedPS = nullptr;
    hr = GetOrTranslatePixelShaderLocked(pBytecode, cbBytecode, &pCachedPS);
    if (FAILED(hr) || !pCachedPS)
    {
        // Notify bad shader and retry once with WPF's pass-through shader (matching D3D9 path)
        pPixelShader->NotifyBadShader();
        const BYTE *pFallback = nullptr;
        UINT cbFallback = 0;
        if (SUCCEEDED(pPixelShader->GetD3D9Bytecode(&pFallback, &cbFallback)) && pFallback && cbFallback > 0)
        {
            hr = GetOrTranslatePixelShaderLocked(pFallback, cbFallback, &pCachedPS);
        }
        if (FAILED(hr) || !pCachedPS)
        {
            LeaveCriticalSection(&m_cs);
            releaseOwnedIntermediates();
            return FAILED(hr) ? hr : E_FAIL;
        }
    }

    // Build SRVs for all 16 sampler slots (fallback to 1x1 transparent black for unbound slots)
    ComPtr<ID3D11ShaderResourceView> srvs[kMaxSamplers];
    ID3D11ShaderResourceView *rawSrvs[kMaxSamplers];
    ID3D11SamplerState *rawSamplers[kMaxSamplers];
    for (UINT reg = 0; reg < kMaxSamplers; ++reg)
    {
        if (samplerTextures[reg])
        {
            hr = m_spD3D11Device->CreateShaderResourceView(samplerTextures[reg].Get(), nullptr, &srvs[reg]);
            if (FAILED(hr))
            {
                LeaveCriticalSection(&m_cs);
                releaseOwnedIntermediates();
                return hr;
            }
            rawSrvs[reg] = srvs[reg].Get();
        }
        else
        {
            rawSrvs[reg] = m_spTransparent1x1Srv.Get();
        }
        rawSamplers[reg] = samplerPointFilter[reg] ? m_spPointClampSampler.Get() : m_spLinearClampSampler.Get();
    }

    // Populate CPU-side constant arrays: inline constants first, then effect DP values, then DdxUvDdyUv
    float floatRegs[kMaxFloatConstRegs * 4] = {};
    for (size_t i = 0; i < pCachedPS->inlineFloatRegIndices.size(); ++i)
    {
        UINT idx = pCachedPS->inlineFloatRegIndices[i];
        memcpy(&floatRegs[idx * 4], &pCachedPS->inlineFloatRegValues[i * 4], 4 * sizeof(float));
    }

    const UINT32 floatCount = pShaderEffect->m_data.m_cbShaderConstantFloatRegistersSize / sizeof(short);
    const short *pFloatIndices = pShaderEffect->m_data.m_pShaderConstantFloatRegistersData;
    const float *pFloatValues = pShaderEffect->m_data.m_pDependencyPropertyFloatValuesData;
    for (UINT32 i = 0; i < floatCount; ++i)
    {
        short reg = pFloatIndices[i];
        if (reg >= 0 && static_cast<UINT>(reg) < kMaxFloatConstRegs)
        {
            memcpy(&floatRegs[reg * 4], &pFloatValues[i * 4], 4 * sizeof(float));
        }
    }

    // Compute DdxUvDdyUv register if requested by the ShaderEffect (exact match to ShaderEffect.cpp)
    if (pShaderEffect->m_data.m_DdxUvDdyUvRegisterIndex >= 0 &&
        static_cast<UINT>(pShaderEffect->m_data.m_DdxUvDdyUvRegisterIndex) < kMaxFloatConstRegs)
    {
        MilPoint2F downRightXY[2] = { { 1.0f, 0.0f }, { 0.0f, 1.0f } };
        CMILMatrix matTextureToLocal;
        CMILMatrix matBitmapToBaseSamplingSpace;
        CMilRectF sourceTextureRect(0.0f, 0.0f, 1.0f, 1.0f, LTRB_Parameters);
        CMilRectF rectangleShapeRect(0.0f, 0.0f, fWidth, fHeight, XYWH_Parameters);

        matTextureToLocal.InferAffineMatrix(rectangleShapeRect, sourceTextureRect);
        matBitmapToBaseSamplingSpace.SetToMultiplyResult(matTextureToLocal, pContextState->WorldToDevice);

        CMILMatrix deviceHPCToWorldHPC = matBitmapToBaseSamplingSpace;
        if (deviceHPCToWorldHPC.Invert())
        {
            deviceHPCToWorldHPC.TransformAsVectors(downRightXY, downRightXY, 2);
            const UINT reg = static_cast<UINT>(pShaderEffect->m_data.m_DdxUvDdyUvRegisterIndex);
            floatRegs[reg * 4 + 0] = downRightXY[0].X;
            floatRegs[reg * 4 + 1] = downRightXY[0].Y;
            floatRegs[reg * 4 + 2] = downRightXY[1].X;
            floatRegs[reg * 4 + 3] = downRightXY[1].Y;
        }
    }

    int intRegs[kMaxIntConstRegs * 4] = {};
    for (size_t i = 0; i < pCachedPS->inlineIntRegIndices.size(); ++i)
    {
        UINT idx = pCachedPS->inlineIntRegIndices[i];
        memcpy(&intRegs[idx * 4], &pCachedPS->inlineIntRegValues[i * 4], 4 * sizeof(int));
    }

    const UINT32 intCount = pShaderEffect->m_data.m_cbShaderConstantIntRegistersSize / sizeof(short);
    const short *pIntIndices = pShaderEffect->m_data.m_pShaderConstantIntRegistersData;
    const int *pIntValues = pShaderEffect->m_data.m_pDependencyPropertyIntValuesData;
    for (UINT32 i = 0; i < intCount; ++i)
    {
        short reg = pIntIndices[i];
        if (reg >= 0 && static_cast<UINT>(reg) < kMaxIntConstRegs)
        {
            memcpy(&intRegs[reg * 4], &pIntValues[i * 4], 4 * sizeof(int));
        }
    }

    UINT32 boolRegs[kMaxBoolConstRegs] = {};
    for (size_t i = 0; i < pCachedPS->inlineBoolRegIndices.size(); ++i)
    {
        UINT idx = pCachedPS->inlineBoolRegIndices[i];
        boolRegs[idx] = pCachedPS->inlineBoolRegValues[i];
    }

    const UINT32 boolCount = pShaderEffect->m_data.m_cbShaderConstantBoolRegistersSize / sizeof(short);
    const short *pBoolIndices = pShaderEffect->m_data.m_pShaderConstantBoolRegistersData;
    const BOOL *pBoolValues = pShaderEffect->m_data.m_pDependencyPropertyBoolValuesData;
    for (UINT32 i = 0; i < boolCount; ++i)
    {
        short reg = pBoolIndices[i];
        if (reg >= 0 && static_cast<UINT>(reg) < kMaxBoolConstRegs)
        {
            boolRegs[reg] = pBoolValues[i] ? 0xFFFFFFFFu : 0u;
        }
    }

    // Acquire D3D11 multithread lock around the context-state swap & fullscreen draw
    if (m_spMultithread)
    {
        m_spMultithread->Enter();
    }

    ComPtr<ID3DDeviceContextState> spPreviousState;
    m_spD3D11Context1->SwapDeviceContextState(m_spEffectContextState.Get(), &spPreviousState);

    auto uploadCB = [&](ID3D11Buffer *pBuf, const void *pSrc, size_t cb) -> HRESULT
    {
        D3D11_MAPPED_SUBRESOURCE mapped = {};
        HRESULT mapHr = m_spD3D11Context->Map(pBuf, 0, D3D11_MAP_WRITE_DISCARD, 0, &mapped);
        if (SUCCEEDED(mapHr))
        {
            memcpy(mapped.pData, pSrc, cb);
            m_spD3D11Context->Unmap(pBuf, 0);
        }
        return mapHr;
    };

    hr = uploadCB(m_spFloatCB.Get(), floatRegs, sizeof(floatRegs));
    if (SUCCEEDED(hr))
    {
        hr = uploadCB(m_spIntCB.Get(), intRegs, sizeof(intRegs));
    }
    if (SUCCEEDED(hr))
    {
        hr = uploadCB(m_spBoolCB.Get(), boolRegs, sizeof(boolRegs));
    }

    if (SUCCEEDED(hr))
    {
        ID3D11RenderTargetView *rtvs[1] = { pOutputRtv };
        m_spD3D11Context->OMSetRenderTargets(1, rtvs, nullptr);

        D3D11_VIEWPORT vp = {};
        vp.TopLeftX = 0.0f;
        vp.TopLeftY = 0.0f;
        vp.Width = fWidth;
        vp.Height = fHeight;
        vp.MinDepth = 0.0f;
        vp.MaxDepth = 1.0f;
        m_spD3D11Context->RSSetViewports(1, &vp);
        m_spD3D11Context->RSSetState(m_spRasterizerState.Get());
        m_spD3D11Context->OMSetDepthStencilState(m_spDepthStencilState.Get(), 0);

        const float blendFactor[4] = { 0.0f, 0.0f, 0.0f, 0.0f };
        m_spD3D11Context->OMSetBlendState(m_spOpaqueBlendState.Get(), blendFactor, 0xFFFFFFFFu);

        m_spD3D11Context->IASetInputLayout(nullptr);
        m_spD3D11Context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
        m_spD3D11Context->VSSetShader(m_spQuadVS.Get(), nullptr, 0);
        m_spD3D11Context->PSSetShader(pCachedPS->spPixelShader.Get(), nullptr, 0);

        ID3D11Buffer *cbs[3] = { m_spFloatCB.Get(), m_spIntCB.Get(), m_spBoolCB.Get() };
        m_spD3D11Context->PSSetConstantBuffers(0, 3, cbs);
        m_spD3D11Context->PSSetShaderResources(0, kMaxSamplers, rawSrvs);
        m_spD3D11Context->PSSetSamplers(0, kMaxSamplers, rawSamplers);

        m_spD3D11Context->Draw(4, 0);

        // Unbind SRVs and RTV so D2D can immediately read pOutputRtv's texture as a shader resource
        ID3D11ShaderResourceView *nullSrvs[kMaxSamplers] = {};
        ID3D11RenderTargetView *nullRtvs[1] = { nullptr };
        m_spD3D11Context->PSSetShaderResources(0, kMaxSamplers, nullSrvs);
        m_spD3D11Context->OMSetRenderTargets(1, nullRtvs, nullptr);
    }

    m_spD3D11Context1->SwapDeviceContextState(spPreviousState.Get(), nullptr);

    if (m_spMultithread)
    {
        m_spMultithread->Leave();
    }

    LeaveCriticalSection(&m_cs);
    releaseOwnedIntermediates();
    return hr;
}
