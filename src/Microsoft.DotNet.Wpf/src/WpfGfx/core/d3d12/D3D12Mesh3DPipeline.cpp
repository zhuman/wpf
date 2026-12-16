// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12Mesh3DPipeline.h"
#include "D3D12Mesh3DShaders.h"
#include "D3D12RenderTargetBase.h"

using Microsoft::WRL::ComPtr;

namespace
{

constexpr UINT kMaxDirLights = 16;
constexpr UINT kMaxPointLights = 16;
constexpr UINT kMaxSpotLights = 16;
constexpr size_t kMaxCachedMeshes = 256;
constexpr size_t kMaxCachedBitmaps = 128;

struct Mesh3DVertex
{
    float px, py, pz;
    float nx, ny, nz;
    float u, v;
};

struct alignas(16) Float4
{
    float x, y, z, w;
};

struct alignas(16) UInt4
{
    UINT x, y, z, w;
};

struct alignas(16) DirLightData
{
    Float4 Color;
    Float4 InvDir;
};

struct alignas(16) PointLightData
{
    Float4 Color;
    Float4 Pos;
    Float4 AttenAndRange;
};

struct alignas(16) SpotLightData
{
    Float4 Color;
    Float4 Pos;
    Float4 AttenAndRange;
    Float4 InvDir;
    Float4 CosHalfPhiAndCosDiff;
};

struct alignas(16) TransformCBData
{
    float WorldView[16];
    float WorldViewProj[16];
    float WorldViewNormal[16];
    Float4 UvTransformRow0;
    Float4 UvTransformRow1;
};

struct alignas(16) LightCBData
{
    Float4 BaseLightColor;
    UInt4 LightCounts;
    Float4 LightParams;
    DirLightData DirLights[kMaxDirLights];
    PointLightData PointLights[kMaxPointLights];
    SpotLightData SpotLights[kMaxSpotLights];
};

struct alignas(16) MaterialPSCBData
{
    Float4 SolidColor;
    Float4 BrushParams;
    Float4 SourceClipRect;
};

static_assert((sizeof(TransformCBData) % 16) == 0, "TransformCBData must be 16-byte aligned");
static_assert((sizeof(LightCBData) % 16) == 0, "LightCBData must be 16-byte aligned");
static_assert((sizeof(MaterialPSCBData) % 16) == 0, "MaterialPSCBData must be 16-byte aligned");

inline float Clamp01(float v)
{
    if (!(v > 0.0f)) return 0.0f;
    if (v >= 1.0f) return 1.0f;
    return v;
}

inline float ScRgbToSRgbChannel(float c)
{
    if (!(c > 0.0f)) return 0.0f;
    if (c >= 1.0f) return 1.0f;
    return (c <= 0.0031308f) ? (c * 12.92f) : (1.055f * powf(c, 1.0f / 2.4f) - 0.055f);
}

inline void CopyMatrixToRowMajor16(const CMILMatrix &m, float out[16])
{
    out[0]  = m._11; out[1]  = m._12; out[2]  = m._13; out[3]  = m._14;
    out[4]  = m._21; out[5]  = m._22; out[6]  = m._23; out[7]  = m._24;
    out[8]  = m._31; out[9]  = m._32; out[10] = m._33; out[11] = m._34;
    out[12] = m._41; out[13] = m._42; out[14] = m._43; out[15] = m._44;
}

inline bool Invert2DAffine(
    float m11, float m12, float m21, float m22, float dx, float dy,
    float &inv11, float &inv12, float &inv21, float &inv22, float &invDx, float &invDy)
{
    const double det = static_cast<double>(m11) * static_cast<double>(m22) -
                       static_cast<double>(m12) * static_cast<double>(m21);
    if (!std::isfinite(det) || fabs(det) < 1e-12)
    {
        return false;
    }
    const double invDet = 1.0 / det;
    inv11 = static_cast<float>( m22 * invDet);
    inv12 = static_cast<float>(-m12 * invDet);
    inv21 = static_cast<float>(-m21 * invDet);
    inv22 = static_cast<float>( m11 * invDet);
    invDx = static_cast<float>((static_cast<double>(m21) * dy - static_cast<double>(m22) * dx) * invDet);
    invDy = static_cast<float>((static_cast<double>(m12) * dx - static_cast<double>(m11) * dy) * invDet);
    return true;
}

inline UINT MapCullModeIndex(DWORD d3d9CullMode)
{
    switch (d3d9CullMode)
    {
    case D3DCULL_CW:  return 1u;
    case D3DCULL_CCW: return 2u;
    case D3DCULL_NONE:
    default:          return 0u;
    }
}

inline UINT MapDepthComparisonIndex(DWORD d3d9CmpFunc)
{
    if (d3d9CmpFunc >= D3DCMP_NEVER && d3d9CmpFunc <= D3DCMP_ALWAYS)
    {
        return static_cast<UINT>(d3d9CmpFunc - D3DCMP_NEVER);
    }
    return static_cast<UINT>(D3DCMP_LESSEQUAL - D3DCMP_NEVER);
}

void ToD3D11WrapModes(
    MilBitmapWrapMode::Enum wrap,
    D3D11_TEXTURE_ADDRESS_MODE &addrU,
    D3D11_TEXTURE_ADDRESS_MODE &addrV)
{
    switch (wrap)
    {
    case MilBitmapWrapMode::Tile:
        addrU = D3D11_TEXTURE_ADDRESS_WRAP;
        addrV = D3D11_TEXTURE_ADDRESS_WRAP;
        break;
    case MilBitmapWrapMode::FlipX:
        addrU = D3D11_TEXTURE_ADDRESS_MIRROR;
        addrV = D3D11_TEXTURE_ADDRESS_WRAP;
        break;
    case MilBitmapWrapMode::FlipY:
        addrU = D3D11_TEXTURE_ADDRESS_WRAP;
        addrV = D3D11_TEXTURE_ADDRESS_MIRROR;
        break;
    case MilBitmapWrapMode::FlipXY:
        addrU = D3D11_TEXTURE_ADDRESS_MIRROR;
        addrV = D3D11_TEXTURE_ADDRESS_MIRROR;
        break;
    case MilBitmapWrapMode::Border:
        addrU = D3D11_TEXTURE_ADDRESS_BORDER;
        addrV = D3D11_TEXTURE_ADDRESS_BORDER;
        break;
    case MilBitmapWrapMode::Extend:
    default:
        addrU = D3D11_TEXTURE_ADDRESS_CLAMP;
        addrV = D3D11_TEXTURE_ADDRESS_CLAMP;
        break;
    }
}

D3D11_FILTER ToD3D11Filter(MilBitmapInterpolationMode::Enum interpMode)
{
    switch (interpMode)
    {
    case MilBitmapInterpolationMode::NearestNeighbor:
        return D3D11_FILTER_MIN_MAG_MIP_POINT;
    case MilBitmapInterpolationMode::Anisotropic:
        return D3D11_FILTER_ANISOTROPIC;
    default:
        return D3D11_FILTER_MIN_MAG_MIP_LINEAR;
    }
}

class ScopedD3D11MultithreadLock
{
public:
    explicit ScopedD3D11MultithreadLock(ID3D10Multithread *pMt)
        : m_pMt(pMt)
    {
        if (m_pMt)
        {
            m_pMt->Enter();
        }
    }

    ~ScopedD3D11MultithreadLock()
    {
        if (m_pMt)
        {
            m_pMt->Leave();
        }
    }

    ScopedD3D11MultithreadLock(const ScopedD3D11MultithreadLock &) = delete;
    ScopedD3D11MultithreadLock &operator=(const ScopedD3D11MultithreadLock &) = delete;

private:
    ID3D10Multithread *m_pMt;
};

} // namespace

CD3D12Mesh3DPipeline::CD3D12Mesh3DPipeline()
    : m_fInitialized(false)
    , m_lruTick(0)
{
    InitializeCriticalSection(&m_cs);
}

CD3D12Mesh3DPipeline::~CD3D12Mesh3DPipeline()
{
    Reset();
    DeleteCriticalSection(&m_cs);
}

void CD3D12Mesh3DPipeline::Reset()
{
    EnterCriticalSection(&m_cs);
    ResetLocked();
    LeaveCriticalSection(&m_cs);
}

void CD3D12Mesh3DPipeline::ResetLocked()
{
    m_meshCache.clear();
    m_bitmapSrvCache.clear();
    m_samplerCache.clear();
    m_uploadScratch.clear();

    m_spBlendSourceOver.Reset();
    m_spBlendSourceAdd.Reset();
    m_spDepthDisabled.Reset();
    for (UINT c = 0; c < 8; ++c)
    {
        m_spDepthStates[c][0].Reset();
        m_spDepthStates[c][1].Reset();
    }
    for (UINT r = 0; r < 3; ++r)
    {
        m_spRasterStates[r][0].Reset();
        m_spRasterStates[r][1].Reset();
    }

    m_spWhiteSrv.Reset();
    m_spMaterialPSCB.Reset();
    m_spLightCB.Reset();
    m_spTransformCB.Reset();
    m_spInputLayout.Reset();
    m_spPS.Reset();
    m_spVS.Reset();

    m_spDeviceContextState.Reset();
    m_spMultithread.Reset();
    m_spD3D11Context1.Reset();
    m_spD3D11Context.Reset();
    m_spD3D11Device.Reset();
    m_fInitialized = false;
}

HRESULT CD3D12Mesh3DPipeline::EnsureInitialized(
    ID3D11Device *pD3D11Device,
    ID3D11DeviceContext *pD3D11Context)
{
    if (!pD3D11Device || !pD3D11Context)
    {
        return E_INVALIDARG;
    }

    EnterCriticalSection(&m_cs);

    if (m_fInitialized && m_spD3D11Device.Get() == pD3D11Device)
    {
        LeaveCriticalSection(&m_cs);
        return S_OK;
    }

    ResetLocked();

    HRESULT hr = S_OK;
    m_spD3D11Device = pD3D11Device;
    m_spD3D11Context = pD3D11Context;

    hr = pD3D11Context->QueryInterface(IID_PPV_ARGS(&m_spD3D11Context1));
    if (FAILED(hr))
    {
        ResetLocked();
        LeaveCriticalSection(&m_cs);
        return hr;
    }

    pD3D11Device->QueryInterface(IID_PPV_ARGS(&m_spMultithread));
    if (m_spMultithread)
    {
        m_spMultithread->SetMultithreadProtected(TRUE);
    }

    ComPtr<ID3D11Device1> spDev1;
    hr = pD3D11Device->QueryInterface(IID_PPV_ARGS(&spDev1));
    if (SUCCEEDED(hr) && spDev1)
    {
        const D3D_FEATURE_LEVEL fl = pD3D11Device->GetFeatureLevel();
        hr = spDev1->CreateDeviceContextState(
            0,
            &fl,
            1,
            D3D11_SDK_VERSION,
            __uuidof(ID3D11Device),
            nullptr,
            &m_spDeviceContextState);
    }

    if (SUCCEEDED(hr))
    {
        hr = pD3D11Device->CreateVertexShader(
            g_Mesh3DVS, sizeof(g_Mesh3DVS), nullptr, &m_spVS);
    }

    if (SUCCEEDED(hr))
    {
        hr = pD3D11Device->CreatePixelShader(
            g_Mesh3DPS, sizeof(g_Mesh3DPS), nullptr, &m_spPS);
    }

    if (SUCCEEDED(hr))
    {
        static const D3D11_INPUT_ELEMENT_DESC kInputElems[] =
        {
            { "POSITION", 0, DXGI_FORMAT_R32G32B32_FLOAT, 0,  0, D3D11_INPUT_PER_VERTEX_DATA, 0 },
            { "NORMAL",   0, DXGI_FORMAT_R32G32B32_FLOAT, 0, 12, D3D11_INPUT_PER_VERTEX_DATA, 0 },
            { "TEXCOORD", 0, DXGI_FORMAT_R32G32_FLOAT,    0, 24, D3D11_INPUT_PER_VERTEX_DATA, 0 },
        };
        hr = pD3D11Device->CreateInputLayout(
            kInputElems,
            ARRAYSIZE(kInputElems),
            g_Mesh3DVS,
            sizeof(g_Mesh3DVS),
            &m_spInputLayout);
    }

    // Dynamic constant buffers
    auto createDynCB = [&](UINT byteWidth, ComPtr<ID3D11Buffer> &spBuf) -> HRESULT
    {
        D3D11_BUFFER_DESC bd = {};
        bd.ByteWidth = byteWidth;
        bd.Usage = D3D11_USAGE_DYNAMIC;
        bd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        bd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
        return pD3D11Device->CreateBuffer(&bd, nullptr, &spBuf);
    };

    if (SUCCEEDED(hr)) hr = createDynCB(sizeof(TransformCBData), m_spTransformCB);
    if (SUCCEEDED(hr)) hr = createDynCB(sizeof(LightCBData), m_spLightCB);
    if (SUCCEEDED(hr)) hr = createDynCB(sizeof(MaterialPSCBData), m_spMaterialPSCB);

    // 1x1 opaque white fallback texture/SRV
    if (SUCCEEDED(hr))
    {
        const UINT32 whitePixel = 0xFFFFFFFFu;
        D3D11_TEXTURE2D_DESC td = {};
        td.Width = 1;
        td.Height = 1;
        td.MipLevels = 1;
        td.ArraySize = 1;
        td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        td.SampleDesc.Count = 1;
        td.Usage = D3D11_USAGE_IMMUTABLE;
        td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        D3D11_SUBRESOURCE_DATA init = { &whitePixel, 4, 0 };
        ComPtr<ID3D11Texture2D> spWhiteTex;
        hr = pD3D11Device->CreateTexture2D(&td, &init, &spWhiteTex);
        if (SUCCEEDED(hr))
        {
            hr = pD3D11Device->CreateShaderResourceView(spWhiteTex.Get(), nullptr, &m_spWhiteSrv);
        }
    }

    // Rasterizer states: FrontCounterClockwise=TRUE so BACK culls CW (D3DCULL_CW) and FRONT culls CCW (D3DCULL_CCW).
    if (SUCCEEDED(hr))
    {
        static const D3D11_CULL_MODE kCullModes[3] =
        {
            D3D11_CULL_NONE,
            D3D11_CULL_BACK,
            D3D11_CULL_FRONT
        };
        for (UINT r = 0; r < 3 && SUCCEEDED(hr); ++r)
        {
            for (UINT ms = 0; ms < 2 && SUCCEEDED(hr); ++ms)
            {
                D3D11_RASTERIZER_DESC rd = {};
                rd.FillMode = D3D11_FILL_SOLID;
                rd.CullMode = kCullModes[r];
                rd.FrontCounterClockwise = TRUE;
                rd.DepthClipEnable = TRUE;
                rd.ScissorEnable = TRUE;
                rd.MultisampleEnable = (ms != 0) ? TRUE : FALSE;
                rd.AntialiasedLineEnable = FALSE;
                hr = pD3D11Device->CreateRasterizerState(&rd, &m_spRasterStates[r][ms]);
            }
        }
    }

    // Depth-stencil states
    if (SUCCEEDED(hr))
    {
        D3D11_DEPTH_STENCIL_DESC dsdOff = {};
        dsdOff.DepthEnable = FALSE;
        dsdOff.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ZERO;
        dsdOff.DepthFunc = D3D11_COMPARISON_ALWAYS;
        hr = pD3D11Device->CreateDepthStencilState(&dsdOff, &m_spDepthDisabled);

        for (UINT c = 0; c < 8 && SUCCEEDED(hr); ++c)
        {
            for (UINT w = 0; w < 2 && SUCCEEDED(hr); ++w)
            {
                D3D11_DEPTH_STENCIL_DESC dsd = {};
                dsd.DepthEnable = TRUE;
                dsd.DepthWriteMask = (w != 0) ? D3D11_DEPTH_WRITE_MASK_ALL : D3D11_DEPTH_WRITE_MASK_ZERO;
                dsd.DepthFunc = static_cast<D3D11_COMPARISON_FUNC>(D3D11_COMPARISON_NEVER + c);
                hr = pD3D11Device->CreateDepthStencilState(&dsd, &m_spDepthStates[c][w]);
            }
        }
    }

    // Blend states
    if (SUCCEEDED(hr))
    {
        // Premultiplied SourceOver (Diffuse pass)
        D3D11_BLEND_DESC bdOver = {};
        bdOver.RenderTarget[0].BlendEnable = TRUE;
        bdOver.RenderTarget[0].SrcBlend = D3D11_BLEND_ONE;
        bdOver.RenderTarget[0].DestBlend = D3D11_BLEND_INV_SRC_ALPHA;
        bdOver.RenderTarget[0].BlendOp = D3D11_BLEND_OP_ADD;
        bdOver.RenderTarget[0].SrcBlendAlpha = D3D11_BLEND_ONE;
        bdOver.RenderTarget[0].DestBlendAlpha = D3D11_BLEND_INV_SRC_ALPHA;
        bdOver.RenderTarget[0].BlendOpAlpha = D3D11_BLEND_OP_ADD;
        bdOver.RenderTarget[0].RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
        hr = pD3D11Device->CreateBlendState(&bdOver, &m_spBlendSourceOver);
    }

    if (SUCCEEDED(hr))
    {
        // Additive RGB preserving destination alpha (Specular & Emissive passes)
        D3D11_BLEND_DESC bdAdd = {};
        bdAdd.RenderTarget[0].BlendEnable = TRUE;
        bdAdd.RenderTarget[0].SrcBlend = D3D11_BLEND_ONE;
        bdAdd.RenderTarget[0].DestBlend = D3D11_BLEND_ONE;
        bdAdd.RenderTarget[0].BlendOp = D3D11_BLEND_OP_ADD;
        bdAdd.RenderTarget[0].SrcBlendAlpha = D3D11_BLEND_ZERO;
        bdAdd.RenderTarget[0].DestBlendAlpha = D3D11_BLEND_ONE;
        bdAdd.RenderTarget[0].BlendOpAlpha = D3D11_BLEND_OP_ADD;
        bdAdd.RenderTarget[0].RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
        hr = pD3D11Device->CreateBlendState(&bdAdd, &m_spBlendSourceAdd);
    }

    if (SUCCEEDED(hr))
    {
        m_fInitialized = true;
    }
    else
    {
        ResetLocked();
    }

    LeaveCriticalSection(&m_cs);
    return hr;
}

HRESULT CD3D12Mesh3DPipeline::Clear3DTargets(
    ID3D11RenderTargetView *pColorRtv,
    ID3D11DepthStencilView *pDepthDsv,
    bool fClearDepth,
    FLOAT clearZ)
{
    if (!pColorRtv)
    {
        return E_INVALIDARG;
    }

    EnterCriticalSection(&m_cs);
    if (!m_fInitialized || !m_spD3D11Context1)
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    {
        ScopedD3D11MultithreadLock mtLock(m_spMultithread.Get());

        ComPtr<ID3DDeviceContextState> spPrevState;
        m_spD3D11Context1->SwapDeviceContextState(m_spDeviceContextState.Get(), &spPrevState);

        static const float kTransparentBlack[4] = { 0.0f, 0.0f, 0.0f, 0.0f };
        m_spD3D11Context1->ClearRenderTargetView(pColorRtv, kTransparentBlack);
        if (fClearDepth && pDepthDsv)
        {
            m_spD3D11Context1->ClearDepthStencilView(
                pDepthDsv,
                D3D11_CLEAR_DEPTH,
                clearZ,
                0);
        }

        m_spD3D11Context1->SwapDeviceContextState(spPrevState.Get(), nullptr);
    }

    LeaveCriticalSection(&m_cs);
    return S_OK;
}

HRESULT CD3D12Mesh3DPipeline::ResolveMsaaToResolved(
    ID3D11Texture2D *pResolvedTex,
    ID3D11Texture2D *pMsaaTex)
{
    if (!pResolvedTex || !pMsaaTex)
    {
        return E_INVALIDARG;
    }

    EnterCriticalSection(&m_cs);
    if (!m_fInitialized || !m_spD3D11Context1)
    {
        LeaveCriticalSection(&m_cs);
        return E_FAIL;
    }

    {
        ScopedD3D11MultithreadLock mtLock(m_spMultithread.Get());

        ComPtr<ID3DDeviceContextState> spPrevState;
        m_spD3D11Context1->SwapDeviceContextState(m_spDeviceContextState.Get(), &spPrevState);

        m_spD3D11Context1->ResolveSubresource(
            pResolvedTex, 0,
            pMsaaTex, 0,
            DXGI_FORMAT_B8G8R8A8_UNORM);

        m_spD3D11Context1->SwapDeviceContextState(spPrevState.Get(), nullptr);
    }

    LeaveCriticalSection(&m_cs);
    return S_OK;
}

HRESULT CD3D12Mesh3DPipeline::GetOrCreateMeshBuffersLocked(
    CMILMesh3D *pMesh3D,
    ComPtr<ID3D11Buffer> &spVB,
    ComPtr<ID3D11Buffer> &spIB,
    UINT &uVertexCount,
    UINT &uIndexCount)
{
    const UINT64 meshId = pMesh3D->GetMeshId();
    const UINT64 geomVer = pMesh3D->GetGeometryVersion();
    const UINT64 nowTick = ++m_lruTick;

    for (auto &entry : m_meshCache)
    {
        if (entry.meshId == meshId)
        {
            if (entry.geometryVersion == geomVer)
            {
                entry.lastUsedTick = nowTick;
                spVB = entry.spVB;
                spIB = entry.spIB;
                uVertexCount = entry.vertexCount;
                uIndexCount = entry.indexCount;
                return S_OK;
            }
            // Same mesh mutated: update in place below
            break;
        }
    }

    const dxlayer::vector3 *pPositions = nullptr;
    const dxlayer::vector3 *pNormals = nullptr;
    const dxlayer::vector2 *pUVs = nullptr;
    const UINT *pIndices = nullptr;
    size_t cbPositions = 0, cbNormals = 0, cbUVs = 0, cbIndices = 0;

    pMesh3D->GetPositions(pPositions, cbPositions);
    pMesh3D->GetNormals(pNormals, cbNormals);
    pMesh3D->GetTextureCoordinates(pUVs, cbUVs);
    pMesh3D->GetIndices(pIndices, cbIndices);

    const UINT cVertices = pMesh3D->GetNumVertices();
    const UINT cIndices = pMesh3D->GetNumIndices();

    if (cVertices == 0 || !pPositions)
    {
        uVertexCount = 0;
        uIndexCount = 0;
        return S_FALSE;
    }

    // Pack interleaved vertices
    const size_t vbBytes = static_cast<size_t>(cVertices) * sizeof(Mesh3DVertex);
    if (m_uploadScratch.size() < vbBytes)
    {
        m_uploadScratch.resize(vbBytes);
    }
    auto *pDstVerts = reinterpret_cast<Mesh3DVertex *>(m_uploadScratch.data());
    const bool hasNormals = (pNormals != nullptr && cbNormals >= static_cast<size_t>(cVertices) * sizeof(dxlayer::vector3));
    const bool hasUVs = (pUVs != nullptr && cbUVs >= static_cast<size_t>(cVertices) * sizeof(dxlayer::vector2));

    for (UINT i = 0; i < cVertices; ++i)
    {
        pDstVerts[i].px = pPositions[i].x;
        pDstVerts[i].py = pPositions[i].y;
        pDstVerts[i].pz = pPositions[i].z;
        if (hasNormals)
        {
            pDstVerts[i].nx = pNormals[i].x;
            pDstVerts[i].ny = pNormals[i].y;
            pDstVerts[i].nz = pNormals[i].z;
        }
        else
        {
            pDstVerts[i].nx = 0.0f;
            pDstVerts[i].ny = 0.0f;
            pDstVerts[i].nz = 1.0f;
        }
        if (hasUVs)
        {
            pDstVerts[i].u = pUVs[i].x;
            pDstVerts[i].v = pUVs[i].y;
        }
        else
        {
            pDstVerts[i].u = 0.0f;
            pDstVerts[i].v = 0.0f;
        }
    }

    D3D11_BUFFER_DESC vbd = {};
    vbd.ByteWidth = static_cast<UINT>(vbBytes);
    vbd.Usage = D3D11_USAGE_IMMUTABLE;
    vbd.BindFlags = D3D11_BIND_VERTEX_BUFFER;
    D3D11_SUBRESOURCE_DATA vbInit = { pDstVerts, 0, 0 };

    ComPtr<ID3D11Buffer> spNewVB;
    HRESULT hr = m_spD3D11Device->CreateBuffer(&vbd, &vbInit, &spNewVB);
    if (FAILED(hr))
    {
        return hr;
    }

    ComPtr<ID3D11Buffer> spNewIB;
    UINT validIndexCount = 0;
    if (cIndices >= 3 && pIndices && cbIndices >= static_cast<size_t>(cIndices) * sizeof(UINT))
    {
        validIndexCount = (cIndices / 3u) * 3u;
        D3D11_BUFFER_DESC ibd = {};
        ibd.ByteWidth = validIndexCount * sizeof(UINT);
        ibd.Usage = D3D11_USAGE_IMMUTABLE;
        ibd.BindFlags = D3D11_BIND_INDEX_BUFFER;
        D3D11_SUBRESOURCE_DATA ibInit = { pIndices, 0, 0 };
        hr = m_spD3D11Device->CreateBuffer(&ibd, &ibInit, &spNewIB);
        if (FAILED(hr))
        {
            return hr;
        }
    }

    // Update existing entry or insert/evict LRU
    MeshBufferEntry *pTargetSlot = nullptr;
    for (auto &entry : m_meshCache)
    {
        if (entry.meshId == meshId)
        {
            pTargetSlot = &entry;
            break;
        }
    }

    if (!pTargetSlot)
    {
        if (m_meshCache.size() < kMaxCachedMeshes)
        {
            m_meshCache.emplace_back();
            pTargetSlot = &m_meshCache.back();
        }
        else
        {
            size_t oldestIdx = 0;
            for (size_t i = 1; i < m_meshCache.size(); ++i)
            {
                if (m_meshCache[i].lastUsedTick < m_meshCache[oldestIdx].lastUsedTick)
                {
                    oldestIdx = i;
                }
            }
            pTargetSlot = &m_meshCache[oldestIdx];
        }
    }

    pTargetSlot->meshId = meshId;
    pTargetSlot->geometryVersion = geomVer;
    pTargetSlot->vertexCount = cVertices;
    pTargetSlot->indexCount = validIndexCount;
    pTargetSlot->lastUsedTick = nowTick;
    pTargetSlot->spVB = spNewVB;
    pTargetSlot->spIB = spNewIB;

    spVB = spNewVB;
    spIB = spNewIB;
    uVertexCount = cVertices;
    uIndexCount = validIndexCount;
    return S_OK;
}

HRESULT CD3D12Mesh3DPipeline::GetOrCreateBitmapSrvLocked(
    IWGXBitmapSource *pSource,
    ID3D11Texture2D *pPreResolvedGpuTex,
    ComPtr<ID3D11ShaderResourceView> &spSrv,
    UINT &uTexWidth,
    UINT &uTexHeight)
{
    if (pPreResolvedGpuTex)
    {
        D3D11_TEXTURE2D_DESC td = {};
        pPreResolvedGpuTex->GetDesc(&td);
        uTexWidth = td.Width;
        uTexHeight = td.Height;
        return m_spD3D11Device->CreateShaderResourceView(pPreResolvedGpuTex, nullptr, &spSrv);
    }

    if (!pSource)
    {
        return E_INVALIDARG;
    }

    UINT w = 0, h = 0;
    HRESULT hr = pSource->GetSize(&w, &h);
    if (FAILED(hr) || w == 0 || h == 0)
    {
        return FAILED(hr) ? hr : S_FALSE;
    }

    UINT uniqueness = 0;
    bool hasUniqueness = false;
    {
        ComPtr<IMILResourceCache> spResCache;
        if (SUCCEEDED(pSource->QueryInterface(IID_IMILResourceCache, reinterpret_cast<void **>(spResCache.GetAddressOf()))) && spResCache)
        {
            spResCache->GetUniquenessToken(&uniqueness);
            hasUniqueness = true;
        }
    }

    const UINT64 nowTick = ++m_lruTick;
    if (hasUniqueness)
    {
        for (auto &entry : m_bitmapSrvCache)
        {
            if (entry.pKey == pSource &&
                entry.uniqueness == uniqueness &&
                entry.width == w &&
                entry.height == h)
            {
                entry.lastUsedTick = nowTick;
                spSrv = entry.spSrv;
                uTexWidth = w;
                uTexHeight = h;
                return S_OK;
            }
        }
    }

    // Read pixels into scratch buffer as premultiplied BGRA8 (DXGI_FORMAT_B8G8R8A8_UNORM)
    MilPixelFormat::Enum fmt = MilPixelFormat::Undefined;
    hr = pSource->GetPixelFormat(&fmt);
    if (FAILED(hr))
    {
        return hr;
    }

    const UINT stride = w * 4u;
    const size_t totalBytes = static_cast<size_t>(stride) * h;
    if (m_uploadScratch.size() < totalBytes)
    {
        m_uploadScratch.resize(totalBytes);
    }

    WICRect rcFull = { 0, 0, static_cast<INT>(w), static_cast<INT>(h) };
    if (fmt == MilPixelFormat::PBGRA32bpp)
    {
        hr = pSource->CopyPixels(&rcFull, stride, static_cast<UINT>(totalBytes), m_uploadScratch.data());
    }
    else if (fmt == MilPixelFormat::BGR32bpp)
    {
        hr = pSource->CopyPixels(&rcFull, stride, static_cast<UINT>(totalBytes), m_uploadScratch.data());
        if (SUCCEEDED(hr))
        {
            BYTE *p = m_uploadScratch.data();
            for (size_t i = 0; i < totalBytes; i += 4)
            {
                p[i + 3] = 255;
            }
        }
    }
    else if (fmt == MilPixelFormat::BGRA32bpp)
    {
        hr = pSource->CopyPixels(&rcFull, stride, static_cast<UINT>(totalBytes), m_uploadScratch.data());
        if (SUCCEEDED(hr))
        {
            BYTE *p = m_uploadScratch.data();
            for (size_t i = 0; i < totalBytes; i += 4)
            {
                const UINT a = p[i + 3];
                if (a < 255)
                {
                    p[i + 0] = static_cast<BYTE>((p[i + 0] * a + 127) / 255);
                    p[i + 1] = static_cast<BYTE>((p[i + 1] * a + 127) / 255);
                    p[i + 2] = static_cast<BYTE>((p[i + 2] * a + 127) / 255);
                }
            }
        }
    }
    else
    {
        IWICBitmapSource *pWicSrc = nullptr;
        IWICImagingFactory *pWicFactory = nullptr;
        IWICFormatConverter *pConverter = nullptr;
        hr = WrapInClosestBitmapInterface(pSource, &pWicSrc);
        if (SUCCEEDED(hr))
        {
            hr = CoCreateInstance(
                CLSID_WICImagingFactory,
                nullptr,
                CLSCTX_INPROC_SERVER,
                IID_IWICImagingFactory,
                reinterpret_cast<void **>(&pWicFactory));
        }
        if (SUCCEEDED(hr))
        {
            hr = pWicFactory->CreateFormatConverter(&pConverter);
        }
        if (SUCCEEDED(hr))
        {
            hr = pConverter->Initialize(
                pWicSrc,
                GUID_WICPixelFormat32bppPBGRA,
                WICBitmapDitherTypeNone,
                nullptr,
                0.0,
                WICBitmapPaletteTypeCustom);
        }
        if (SUCCEEDED(hr))
        {
            hr = pConverter->CopyPixels(&rcFull, stride, static_cast<UINT>(totalBytes), m_uploadScratch.data());
        }
        ReleaseInterfaceNoNULL(pConverter);
        ReleaseInterfaceNoNULL(pWicFactory);
        ReleaseInterfaceNoNULL(pWicSrc);
    }

    if (FAILED(hr))
    {
        return hr;
    }

    D3D11_TEXTURE2D_DESC td = {};
    td.Width = w;
    td.Height = h;
    td.MipLevels = 1;
    td.ArraySize = 1;
    td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    td.SampleDesc.Count = 1;
    td.Usage = D3D11_USAGE_IMMUTABLE;
    td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    D3D11_SUBRESOURCE_DATA init = { m_uploadScratch.data(), stride, 0 };

    ComPtr<ID3D11Texture2D> spNewTex;
    hr = m_spD3D11Device->CreateTexture2D(&td, &init, &spNewTex);
    if (FAILED(hr))
    {
        return hr;
    }

    ComPtr<ID3D11ShaderResourceView> spNewSrv;
    hr = m_spD3D11Device->CreateShaderResourceView(spNewTex.Get(), nullptr, &spNewSrv);
    if (FAILED(hr))
    {
        return hr;
    }

    if (hasUniqueness)
    {
        BitmapSrvEntry *pSlot = nullptr;
        for (auto &entry : m_bitmapSrvCache)
        {
            if (entry.pKey == pSource)
            {
                pSlot = &entry;
                break;
            }
        }
        if (!pSlot)
        {
            if (m_bitmapSrvCache.size() < kMaxCachedBitmaps)
            {
                m_bitmapSrvCache.emplace_back();
                pSlot = &m_bitmapSrvCache.back();
            }
            else
            {
                size_t oldestIdx = 0;
                for (size_t i = 1; i < m_bitmapSrvCache.size(); ++i)
                {
                    if (m_bitmapSrvCache[i].lastUsedTick < m_bitmapSrvCache[oldestIdx].lastUsedTick)
                    {
                        oldestIdx = i;
                    }
                }
                pSlot = &m_bitmapSrvCache[oldestIdx];
            }
        }
        pSlot->pKey = pSource;
        pSlot->uniqueness = uniqueness;
        pSlot->width = w;
        pSlot->height = h;
        pSlot->lastUsedTick = nowTick;
        pSlot->spTex = spNewTex;
        pSlot->spSrv = spNewSrv;
    }

    spSrv = spNewSrv;
    uTexWidth = w;
    uTexHeight = h;
    return S_OK;
}

HRESULT CD3D12Mesh3DPipeline::GetOrCreateSamplerLocked(
    MilBitmapInterpolationMode::Enum interpMode,
    MilBitmapWrapMode::Enum wrapMode,
    ComPtr<ID3D11SamplerState> &spSampler)
{
    const D3D11_FILTER filter = ToD3D11Filter(interpMode);
    D3D11_TEXTURE_ADDRESS_MODE addrU = D3D11_TEXTURE_ADDRESS_CLAMP;
    D3D11_TEXTURE_ADDRESS_MODE addrV = D3D11_TEXTURE_ADDRESS_CLAMP;
    ToD3D11WrapModes(wrapMode, addrU, addrV);

    for (const auto &entry : m_samplerCache)
    {
        if (entry.filter == filter && entry.addrU == addrU && entry.addrV == addrV)
        {
            spSampler = entry.spSampler;
            return S_OK;
        }
    }

    D3D11_SAMPLER_DESC sd = {};
    sd.Filter = filter;
    sd.AddressU = addrU;
    sd.AddressV = addrV;
    sd.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    sd.MaxAnisotropy = (filter == D3D11_FILTER_ANISOTROPIC) ? 8u : 1u;
    sd.ComparisonFunc = D3D11_COMPARISON_NEVER;
    sd.BorderColor[0] = 0.0f;
    sd.BorderColor[1] = 0.0f;
    sd.BorderColor[2] = 0.0f;
    sd.BorderColor[3] = 0.0f;
    sd.MinLOD = 0.0f;
    sd.MaxLOD = D3D11_FLOAT32_MAX;

    ComPtr<ID3D11SamplerState> spNew;
    HRESULT hr = m_spD3D11Device->CreateSamplerState(&sd, &spNew);
    if (FAILED(hr))
    {
        return hr;
    }

    SamplerCacheEntry entry = {};
    entry.filter = filter;
    entry.addrU = addrU;
    entry.addrV = addrV;
    entry.spSampler = spNew;
    m_samplerCache.push_back(std::move(entry));

    spSampler = spNew;
    return S_OK;
}

HRESULT CD3D12Mesh3DPipeline::DrawMesh3D(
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
    bool fMultisample)
{
    if (!pRenderTarget || !pContextState || !pMesh3D || !pShader || !pColorRtv)
    {
        return S_OK;
    }

    if (pMesh3D->GetNumVertices() < 3 || targetWidth == 0 || targetHeight == 0)
    {
        return S_OK;
    }

    // 1. Identify material pass type & realize brush OUTSIDE m_cs / D3D11 multithread lock
    //    so VisualBrush / Viewport2DVisual3D nested 2D/3D rendering can never deadlock.
    UINT passMode = 0; // 0=Diffuse, 1=Specular, 2=Emissive
    bool fDepthWrite = true;
    bool fAdditiveBlend = false;

    const ShaderTypes shaderType = pShader->GetType();
    if (shaderType == ShaderDiffuse)
    {
        passMode = 0;
        fDepthWrite = true;
        fAdditiveBlend = false;
    }
    else if (shaderType == ShaderSpecular)
    {
        passMode = 1;
        fDepthWrite = false;
        fAdditiveBlend = true;
    }
    else if (shaderType == ShaderEmissive)
    {
        passMode = 2;
        fDepthWrite = false;
        fAdditiveBlend = true;
    }
    else
    {
        return S_OK;
    }

    auto *pBrushShader = static_cast<CMILShaderBrush *>(pShader);
    CBrushRealizer *pBrushRealizer = nullptr;
    pBrushShader->GetSurfaceSource(&pBrushRealizer);
    if (!pBrushRealizer)
    {
        return S_OK;
    }

    HRESULT hr = pBrushRealizer->EnsureRealization(
        CMILResourceCache::SwRealizationCacheIndex,
        pRenderTarget->GetAssociatedDisplay(),
        pBrushContext,
        pContextState,
        pRenderTarget);
    if (FAILED(hr))
    {
        ReleaseInterfaceNoNULL(pBrushRealizer);
        return hr;
    }

    CMILBrush *pMilBrush = pBrushRealizer->GetRealizedBrushNoRef(false);
    if (!pMilBrush)
    {
        ReleaseInterfaceNoNULL(pBrushRealizer);
        return S_OK;
    }

    // Extract brush parameters & pre-resolve GPU textures (VisualBrush / Viewport2DVisual3D / Gradient)
    MaterialPSCBData matCB = {};
    matCB.SolidColor = { 1.0f, 1.0f, 1.0f, 1.0f };
    matCB.BrushParams = { 0.0f, 1.0f, 0.0f, 0.0f };
    matCB.SourceClipRect = { 0.0f, 0.0f, 1.0f, 1.0f };

    float uvRow0[4] = { 1.0f, 0.0f, 0.0f, 0.0f };
    float uvRow1[4] = { 0.0f, 1.0f, 0.0f, 0.0f };

    IWGXBitmapSource *pBitmapSrc = nullptr;
    ComPtr<ID3D11Texture2D> spResolvedGpuTex;
    MilBitmapWrapMode::Enum wrapMode = MilBitmapWrapMode::Extend;
    MilBitmapInterpolationMode::Enum interpMode = MilBitmapInterpolationMode::Anisotropic;
    if (pContextState->RenderState)
    {
        interpMode = pContextState->RenderState->InterpolationMode;
    }

    bool fUseBitmapUvMatrix = false;
    CMatrix<CoordinateSpace::RealizationSampling, CoordinateSpace::BaseSampling> matBitmapToBase;
    bool fHasSubRectSourceClip = false;
    CParallelogram sourceClipWorld;

    switch (pMilBrush->GetType())
    {
    case BrushSolid:
    {
        auto *pSolid = static_cast<CMILBrushSolid *>(pMilBrush);
        const MilColorF &c = pSolid->m_SolidColor;
        const float a = Clamp01(c.a);
        const float r = ScRgbToSRgbChannel(c.r) * a;
        const float g = ScRgbToSRgbChannel(c.g) * a;
        const float b = ScRgbToSRgbChannel(c.b) * a;
        matCB.SolidColor = { r, g, b, a };
        matCB.BrushParams.x = 0.0f;
        break;
    }

    case BrushBitmap:
    {
        auto *pBmpBrush = static_cast<CMILBrushBitmap *>(pMilBrush);
        pBitmapSrc = pBmpBrush->GetTextureNoAddRef();
        if (!pBitmapSrc)
        {
            ReleaseInterfaceNoNULL(pBrushRealizer);
            return S_OK;
        }

        // Zero-copy GPU path for VisualBrush / DrawingBrush / Viewport2DVisual3D
        ComPtr<ID3D12BackedBitmap> spBacked;
        if (SUCCEEDED(pBitmapSrc->QueryInterface(
                __uuidof(ID3D12BackedBitmap),
                reinterpret_cast<void **>(spBacked.GetAddressOf()))) && spBacked)
        {
            hr = spBacked->FlushSourceRenderTarget();
            if (SUCCEEDED(hr))
            {
                hr = spBacked->GetD3D11Texture(&spResolvedGpuTex);
            }
            if (FAILED(hr))
            {
                ReleaseInterfaceNoNULL(pBrushRealizer);
                return hr;
            }
        }

        pBmpBrush->GetBitmapToWorldSpaceTransform(matBitmapToBase);
        fUseBitmapUvMatrix = true;
        wrapMode = pBmpBrush->GetWrapMode();

        matCB.BrushParams.x = 1.0f;
        matCB.BrushParams.y = Clamp01(pBmpBrush->GetOpacity());

        if (pBmpBrush->HasSourceClip() && !pBmpBrush->SourceClipIsEntireSource())
        {
            const CParallelogram *pClip = pBmpBrush->GetSourceClipWorldSpace();
            if (pClip)
            {
                sourceClipWorld = *pClip;
                fHasSubRectSourceClip = true;
            }
        }
        break;
    }

    case BrushGradientLinear:
    case BrushGradientRadial:
    {
        // Rasterize gradient brush in [0,1]x[0,1] BaseSampling UV space onto a 256x256 GPU texture
        hr = pRenderTarget->RasterizeBrushToD3D11Texture(
            pMilBrush, pContextState, 256u, 256u, spResolvedGpuTex);
        if (FAILED(hr) || !spResolvedGpuTex)
        {
            ReleaseInterfaceNoNULL(pBrushRealizer);
            return FAILED(hr) ? hr : S_OK;
        }
        matCB.BrushParams.x = 1.0f;
        matCB.BrushParams.y = 1.0f;
        wrapMode = MilBitmapWrapMode::Extend;
        break;
    }

    default:
        ReleaseInterfaceNoNULL(pBrushRealizer);
        return S_OK;
    }

    // 2. Build 3D Transform constant buffer (exact D3D11 surface-to-clip, no D3D9 -0.5px offset)
    CMILMatrix matWorldView = pContextState->WorldTransform3D * pContextState->ViewTransform3D;

    CMILMatrix matSurfaceToClip(true);
    matSurfaceToClip._11 =  2.0f / static_cast<float>(targetWidth);
    matSurfaceToClip._41 = -1.0f;
    matSurfaceToClip._22 = -2.0f / static_cast<float>(targetHeight);
    matSurfaceToClip._42 =  1.0f;
    matSurfaceToClip._33 =  1.0f;
    matSurfaceToClip._44 =  1.0f;

    CMILMatrix matWorldViewProj =
        matWorldView *
        pContextState->ProjectionTransform3D *
        pContextState->ViewportProjectionModifier3D *
        matSurfaceToClip;

    CMILMatrix matNormal;
    MILMatrixAdjoint(&matNormal, &matWorldView);
    matNormal *= (matWorldView.GetDeterminant3D() < 0.0f) ? -1.0f : 1.0f;
    matNormal = matNormal.transpose();

    TransformCBData transformCB = {};
    CopyMatrixToRowMajor16(matWorldView, transformCB.WorldView);
    CopyMatrixToRowMajor16(matWorldViewProj, transformCB.WorldViewProj);
    CopyMatrixToRowMajor16(matNormal, transformCB.WorldViewNormal);

    // 3. Pack LightCBData from CMILLightData ViewSpace lights
    const CMILLightData &ld = pContextState->LightData;
    LightCBData lightCB = {};
    lightCB.LightCounts.x = passMode;
    lightCB.LightParams.x = ld.m_flSpecularPower;
    lightCB.LightParams.y = (ld.m_flNormalScale < 0.0f) ? -1.0f : 1.0f;

    if (passMode == 0) // Diffuse
    {
        lightCB.BaseLightColor = {
            ld.m_lightAmbient.m_colorDiffuse.r * ld.m_matAmbientColor.r,
            ld.m_lightAmbient.m_colorDiffuse.g * ld.m_matAmbientColor.g,
            ld.m_lightAmbient.m_colorDiffuse.b * ld.m_matAmbientColor.b,
            ld.m_matDiffuseColor.a
        };
    }
    else if (passMode == 1) // Specular
    {
        lightCB.BaseLightColor = { 0.0f, 0.0f, 0.0f, 0.0f };
    }
    else // Emissive
    {
        lightCB.BaseLightColor = {
            ld.m_matEmissiveColor.r,
            ld.m_matEmissiveColor.g,
            ld.m_matEmissiveColor.b,
            0.0f
        };
    }

    if (passMode == 0 || passMode == 1)
    {
        const MilColorF &matCol = (passMode == 0) ? ld.m_matDiffuseColor : ld.m_matSpecularColor;

        UINT numDir = 0;
        const UINT totalDir = ld.m_dynDirectionalLights.GetCount();
        for (UINT i = 0; i < totalDir && numDir < kMaxDirLights; ++i)
        {
            const CMILLightDirectional *pL = ld.m_dynDirectionalLights[i];
            if (!pL) continue;
            lightCB.DirLights[numDir].Color = {
                pL->m_colorDiffuse.r * matCol.r,
                pL->m_colorDiffuse.g * matCol.g,
                pL->m_colorDiffuse.b * matCol.b,
                0.0f
            };
            lightCB.DirLights[numDir].InvDir = {
                pL->m_vec3InvDirectionViewSpace.x,
                pL->m_vec3InvDirectionViewSpace.y,
                pL->m_vec3InvDirectionViewSpace.z,
                0.0f
            };
            ++numDir;
        }
        lightCB.LightCounts.y = numDir;

        UINT numPoint = 0;
        UINT numSpot = 0;
        const UINT totalPS = ld.m_dynPointAndSpotLights.GetCount();
        for (UINT i = 0; i < totalPS; ++i)
        {
            const CMILLightPoint *pL = ld.m_dynPointAndSpotLights[i];
            if (!pL) continue;
            if (!pL->IsSpot())
            {
                if (numPoint < kMaxPointLights)
                {
                    lightCB.PointLights[numPoint].Color = {
                        pL->m_colorDiffuse.r * matCol.r,
                        pL->m_colorDiffuse.g * matCol.g,
                        pL->m_colorDiffuse.b * matCol.b,
                        0.0f
                    };
                    lightCB.PointLights[numPoint].Pos = {
                        pL->m_vec3PositionViewSpace.x,
                        pL->m_vec3PositionViewSpace.y,
                        pL->m_vec3PositionViewSpace.z,
                        1.0f
                    };
                    lightCB.PointLights[numPoint].AttenAndRange = {
                        pL->m_flAttenuation0ViewSpace,
                        pL->m_flAttenuation1ViewSpace,
                        pL->m_flAttenuation2ViewSpace,
                        pL->m_flRangeViewSpace
                    };
                    ++numPoint;
                }
            }
            else
            {
                if (numSpot < kMaxSpotLights)
                {
                    lightCB.SpotLights[numSpot].Color = {
                        pL->m_colorDiffuse.r * matCol.r,
                        pL->m_colorDiffuse.g * matCol.g,
                        pL->m_colorDiffuse.b * matCol.b,
                        0.0f
                    };
                    lightCB.SpotLights[numSpot].Pos = {
                        pL->m_vec3PositionViewSpace.x,
                        pL->m_vec3PositionViewSpace.y,
                        pL->m_vec3PositionViewSpace.z,
                        1.0f
                    };
                    lightCB.SpotLights[numSpot].AttenAndRange = {
                        pL->m_flAttenuation0ViewSpace,
                        pL->m_flAttenuation1ViewSpace,
                        pL->m_flAttenuation2ViewSpace,
                        pL->m_flRangeViewSpace
                    };
                    lightCB.SpotLights[numSpot].InvDir = {
                        pL->m_vec3InvDirectionViewSpace.x,
                        pL->m_vec3InvDirectionViewSpace.y,
                        pL->m_vec3InvDirectionViewSpace.z,
                        0.0f
                    };
                    lightCB.SpotLights[numSpot].CosHalfPhiAndCosDiff = {
                        pL->m_flCosPhi,
                        pL->m_flCosTheta - pL->m_flCosPhi,
                        0.0f,
                        0.0f
                    };
                    ++numSpot;
                }
            }
        }
        lightCB.LightCounts.z = numPoint;
        lightCB.LightCounts.w = numSpot;
    }

    // 4. Compute effective scissor rect (3D bounds intersected with optional AliasedClip)
    D3D11_RECT scissor = boundsRect;
    if (!pContextState->AliasedClip.IsNullClip())
    {
        CMilRectF clipF;
        pContextState->AliasedClip.GetAsCMilRectF(&clipF);
        const LONG cl = static_cast<LONG>(floorf(clipF.left));
        const LONG ct = static_cast<LONG>(floorf(clipF.top));
        const LONG cr = static_cast<LONG>(ceilf(clipF.right));
        const LONG cb = static_cast<LONG>(ceilf(clipF.bottom));
        if (cl > scissor.left) scissor.left = cl;
        if (ct > scissor.top) scissor.top = ct;
        if (cr < scissor.right) scissor.right = cr;
        if (cb < scissor.bottom) scissor.bottom = cb;
    }

    if (scissor.left >= scissor.right || scissor.top >= scissor.bottom)
    {
        ReleaseInterfaceNoNULL(pBrushRealizer);
        return S_OK;
    }

    // 5. Acquire pipeline lock, resolve mesh VB/IB + texture SRV + sampler, and issue D3D11 draw
    EnterCriticalSection(&m_cs);
    if (!m_fInitialized || !m_spD3D11Context1)
    {
        LeaveCriticalSection(&m_cs);
        ReleaseInterfaceNoNULL(pBrushRealizer);
        return E_FAIL;
    }

    ComPtr<ID3D11Buffer> spVB;
    ComPtr<ID3D11Buffer> spIB;
    UINT uVertexCount = 0;
    UINT uIndexCount = 0;
    hr = GetOrCreateMeshBuffersLocked(pMesh3D, spVB, spIB, uVertexCount, uIndexCount);
    if (FAILED(hr) || hr == S_FALSE || !spVB)
    {
        LeaveCriticalSection(&m_cs);
        ReleaseInterfaceNoNULL(pBrushRealizer);
        return (hr == S_FALSE) ? S_OK : hr;
    }

    ComPtr<ID3D11ShaderResourceView> spBrushSrv = m_spWhiteSrv;
    ComPtr<ID3D11SamplerState> spSampler;

    if (matCB.BrushParams.x > 0.5f)
    {
        UINT texW = 1, texH = 1;
        hr = GetOrCreateBitmapSrvLocked(pBitmapSrc, spResolvedGpuTex.Get(), spBrushSrv, texW, texH);
        if (FAILED(hr) || !spBrushSrv || texW == 0 || texH == 0)
        {
            LeaveCriticalSection(&m_cs);
            ReleaseInterfaceNoNULL(pBrushRealizer);
            return (hr == S_FALSE) ? S_OK : hr;
        }

        if (fUseBitmapUvMatrix)
        {
            float inv11 = 1.0f, inv12 = 0.0f, inv21 = 0.0f, inv22 = 1.0f, invDx = 0.0f, invDy = 0.0f;
            if (Invert2DAffine(
                    matBitmapToBase.GetM11(), matBitmapToBase.GetM12(),
                    matBitmapToBase.GetM21(), matBitmapToBase.GetM22(),
                    matBitmapToBase.GetDx(),  matBitmapToBase.GetDy(),
                    inv11, inv12, inv21, inv22, invDx, invDy))
            {
                const float invW = 1.0f / static_cast<float>(texW);
                const float invH = 1.0f / static_cast<float>(texH);
                uvRow0[0] = inv11 * invW;
                uvRow0[1] = inv21 * invW;
                uvRow0[2] = invDx * invW;
                uvRow1[0] = inv12 * invH;
                uvRow1[1] = inv22 * invH;
                uvRow1[2] = invDy * invH;
            }

            if (fHasSubRectSourceClip)
            {
                CMilRectF worldClipBounds;
                sourceClipWorld.GetTightBounds(worldClipBounds);
                const float xs[2] = { worldClipBounds.left, worldClipBounds.right };
                const float ys[2] = { worldClipBounds.top, worldClipBounds.bottom };
                float minU = FLT_MAX, minV = FLT_MAX, maxU = -FLT_MAX, maxV = -FLT_MAX;
                for (int ix = 0; ix < 2; ++ix)
                {
                    for (int iy = 0; iy < 2; ++iy)
                    {
                        const float tu = xs[ix] * uvRow0[0] + ys[iy] * uvRow0[1] + uvRow0[2];
                        const float tv = xs[ix] * uvRow1[0] + ys[iy] * uvRow1[1] + uvRow1[2];
                        if (tu < minU) minU = tu;
                        if (tv < minV) minV = tv;
                        if (tu > maxU) maxU = tu;
                        if (tv > maxV) maxV = tv;
                    }
                }
                matCB.BrushParams.z = 1.0f;
                matCB.SourceClipRect = { minU, minV, maxU, maxV };
            }
        }
    }

    transformCB.UvTransformRow0 = { uvRow0[0], uvRow0[1], uvRow0[2], 0.0f };
    transformCB.UvTransformRow1 = { uvRow1[0], uvRow1[1], uvRow1[2], 0.0f };

    hr = GetOrCreateSamplerLocked(interpMode, wrapMode, spSampler);
    if (FAILED(hr))
    {
        LeaveCriticalSection(&m_cs);
        ReleaseInterfaceNoNULL(pBrushRealizer);
        return hr;
    }

    // Release brush realizer before entering D3D11 multithread lock
    ReleaseInterfaceNoNULL(pBrushRealizer);

    {
        ScopedD3D11MultithreadLock mtLock(m_spMultithread.Get());

        ComPtr<ID3DDeviceContextState> spPrevState;
        m_spD3D11Context1->SwapDeviceContextState(m_spDeviceContextState.Get(), &spPrevState);

        auto uploadCB = [&](ID3D11Buffer *pBuf, const void *pData, size_t cbSize) -> HRESULT
        {
            D3D11_MAPPED_SUBRESOURCE mapped = {};
            HRESULT mapHr = m_spD3D11Context1->Map(pBuf, 0, D3D11_MAP_WRITE_DISCARD, 0, &mapped);
            if (SUCCEEDED(mapHr))
            {
                memcpy(mapped.pData, pData, cbSize);
                m_spD3D11Context1->Unmap(pBuf, 0);
            }
            return mapHr;
        };

        hr = uploadCB(m_spTransformCB.Get(), &transformCB, sizeof(transformCB));
        if (SUCCEEDED(hr)) hr = uploadCB(m_spLightCB.Get(), &lightCB, sizeof(lightCB));
        if (SUCCEEDED(hr)) hr = uploadCB(m_spMaterialPSCB.Get(), &matCB, sizeof(matCB));

        if (SUCCEEDED(hr))
        {
            ID3D11RenderTargetView *rtvs[1] = { pColorRtv };
            m_spD3D11Context1->OMSetRenderTargets(1, rtvs, (fUseZBuffer ? pDepthDsv : nullptr));

            D3D11_VIEWPORT vp = {};
            vp.TopLeftX = 0.0f;
            vp.TopLeftY = 0.0f;
            vp.Width = static_cast<FLOAT>(targetWidth);
            vp.Height = static_cast<FLOAT>(targetHeight);
            vp.MinDepth = 0.0f;
            vp.MaxDepth = 1.0f;
            m_spD3D11Context1->RSSetViewports(1, &vp);
            m_spD3D11Context1->RSSetScissorRects(1, &scissor);

            const UINT cullIdx = MapCullModeIndex(pContextState->CullMode3D);
            const UINT msIdx = fMultisample ? 1u : 0u;
            m_spD3D11Context1->RSSetState(m_spRasterStates[cullIdx][msIdx].Get());

            if (fUseZBuffer && pDepthDsv)
            {
                const UINT cmpIdx = MapDepthComparisonIndex(pContextState->DepthBufferFunction3D);
                m_spD3D11Context1->OMSetDepthStencilState(
                    m_spDepthStates[cmpIdx][fDepthWrite ? 1u : 0u].Get(), 0);
            }
            else
            {
                m_spD3D11Context1->OMSetDepthStencilState(m_spDepthDisabled.Get(), 0);
            }

            static const float kBlendFactor[4] = { 0.0f, 0.0f, 0.0f, 0.0f };
            m_spD3D11Context1->OMSetBlendState(
                fAdditiveBlend ? m_spBlendSourceAdd.Get() : m_spBlendSourceOver.Get(),
                kBlendFactor,
                0xFFFFFFFFu);

            m_spD3D11Context1->IASetInputLayout(m_spInputLayout.Get());
            m_spD3D11Context1->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);

            const UINT stride = sizeof(Mesh3DVertex);
            const UINT offset = 0;
            ID3D11Buffer *vbs[1] = { spVB.Get() };
            m_spD3D11Context1->IASetVertexBuffers(0, 1, vbs, &stride, &offset);

            m_spD3D11Context1->VSSetShader(m_spVS.Get(), nullptr, 0);
            ID3D11Buffer *vsCBs[2] = { m_spTransformCB.Get(), m_spLightCB.Get() };
            m_spD3D11Context1->VSSetConstantBuffers(0, 2, vsCBs);

            m_spD3D11Context1->PSSetShader(m_spPS.Get(), nullptr, 0);
            ID3D11Buffer *psCBs[1] = { m_spMaterialPSCB.Get() };
            m_spD3D11Context1->PSSetConstantBuffers(2, 1, psCBs);
            ID3D11ShaderResourceView *psSrvs[1] = { spBrushSrv.Get() };
            m_spD3D11Context1->PSSetShaderResources(0, 1, psSrvs);
            ID3D11SamplerState *psSamplers[1] = { spSampler.Get() };
            m_spD3D11Context1->PSSetSamplers(0, 1, psSamplers);

            if (spIB && uIndexCount >= 3)
            {
                m_spD3D11Context1->IASetIndexBuffer(spIB.Get(), DXGI_FORMAT_R32_UINT, 0);
                m_spD3D11Context1->DrawIndexed(uIndexCount, 0, 0);
            }
            else if (uVertexCount >= 3)
            {
                m_spD3D11Context1->Draw((uVertexCount / 3u) * 3u, 0);
            }

            // Unbind SRV & RTV so D2D can safely bind or resolve textures afterwards
            ID3D11ShaderResourceView *nullSrvs[1] = { nullptr };
            m_spD3D11Context1->PSSetShaderResources(0, 1, nullSrvs);
            ID3D11RenderTargetView *nullRtvs[1] = { nullptr };
            m_spD3D11Context1->OMSetRenderTargets(1, nullRtvs, nullptr);
        }

        m_spD3D11Context1->SwapDeviceContextState(spPrevState.Get(), nullptr);
    }

    LeaveCriticalSection(&m_cs);
    return hr;
}
