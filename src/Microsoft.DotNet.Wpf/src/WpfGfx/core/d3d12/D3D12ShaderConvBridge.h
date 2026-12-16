// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

#include <windows.h>
#include <vector>

struct D3D12AddedSystemSemantic
{
    enum Kind
    {
        VFace = 1,
        VPos = 2,
    };

    Kind kind;
    UINT regIndex;
};

struct D3D12TranslatedPixelShader
{
    std::vector<BYTE> shexBytecode;
    UINT8 outputRegistersMask = 0x01;
    UINT8 psInputDeclaredMask[16] = {};
    std::vector<D3D12AddedSystemSemantic> addedSystemSemantics;

    std::vector<UINT> inlineFloatRegIndices;
    std::vector<float> inlineFloatRegValues; // 4 floats per entry
    std::vector<UINT> inlineIntRegIndices;
    std::vector<int> inlineIntRegValues; // 4 ints per entry
    std::vector<UINT> inlineBoolRegIndices;
    std::vector<UINT32> inlineBoolRegValues;

    UINT maxFloatConstsUsed = 0;
    UINT maxIntConstsUsed = 0;
    UINT maxBoolConstsUsed = 0;
};

class CD3D12ShaderConvBridge
{
public:
    CD3D12ShaderConvBridge();
    ~CD3D12ShaderConvBridge();

    // Builds raw SM 5.0 SHEX bytecode for the fullscreen-quad SV_VertexID vertex shader
    // (o0=SV_Position, o1=COLOR0, o2=TEXCOORD0).
    static HRESULT BuildFullscreenQuadVertexShaderShex(std::vector<BYTE> &outShex);

    // Translates legacy D3D9 ps_2_0 / ps_3_0 bytecode to raw SM 5.0 SHEX bytecode.
    HRESULT TranslatePixelShader(
        const BYTE *pLegacyBytecode,
        UINT cbLegacyBytecode,
        D3D12TranslatedPixelShader &outTranslated);

private:
    void *m_pConverterApi; // Owned ShaderConv::ShaderConverterAPI*
};
