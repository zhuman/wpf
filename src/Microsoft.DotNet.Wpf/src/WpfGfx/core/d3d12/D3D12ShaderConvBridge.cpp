// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

// Compiled WITHOUT WPF precomp.hpp so vendored ShaderConv/ShaderBinary symbols
// (e.g., CInstruction, IFC/IFCOOM/RRETURN) stay completely isolated from WpfGfx's
// fxjit/UtilLib headers.

#ifdef override
#undef override
#endif

#include "D3D12ShaderConvBridge.h"

#include <cstring>

#pragma warning(push, 3)
#include <d3d9.h>
#ifndef D3DHAL_SAMPLER_MAXSAMP
#define D3DHAL_SAMPLER_MAXSAMP 16
#endif
#define D3D12_TOKENIZED_PROGRAM_FORMAT_HEADER
#include <d3d12TokenizedProgramFormat.hpp>
#include <ShaderConvCommon.h>
#include <ShaderBinary.h>
#include <ShaderConv.h>
#pragma warning(pop)

namespace
{
constexpr UINT kMaxFloatConstRegs = 224;
constexpr UINT kMaxIntConstRegs = 16;
constexpr UINT kMaxBoolConstRegs = 16;

// Shared VS output / PS input declarations for WPF ShaderEffect fullscreen quad:
//   o0 / v0 : SV_Position (float4)
//   o1 / v1 : COLOR0      (float4)
//   o2 / v2 : TEXCOORD0   (float4 = (u, v, 0, 0))
ShaderConv::VSOutputDecls BuildFullscreenQuadOutputDecls()
{
    ShaderConv::VSOutputDecls decls;
    decls.AddDecl(D3DDECLUSAGE_POSITION, 0, 0, D3DSP_WRITEMASK_ALL);
    decls.AddDecl(D3DDECLUSAGE_COLOR,    0, 1, D3DSP_WRITEMASK_ALL);
    decls.AddDecl(D3DDECLUSAGE_TEXCOORD, 0, 2, D3DSP_WRITEMASK_ALL);
    return decls;
}
} // anonymous namespace

CD3D12ShaderConvBridge::CD3D12ShaderConvBridge()
    : m_pConverterApi(new ShaderConv::ShaderConverterAPI())
{
}

CD3D12ShaderConvBridge::~CD3D12ShaderConvBridge()
{
    delete static_cast<ShaderConv::ShaderConverterAPI *>(m_pConverterApi);
    m_pConverterApi = nullptr;
}

HRESULT CD3D12ShaderConvBridge::BuildFullscreenQuadVertexShaderShex(std::vector<BYTE> &outShex)
{
    // Assemble a minimal SM 5.0 fullscreen-quad VS directly with CShaderAsm (no d3dcompiler dependency):
    //   Input : v0.x = SV_VertexID (uint)
    //   Output: o0 = SV_Position = (2*u - 1, 1 - 2*v, 0, 1)
    //           o1 = COLOR0      = (0, 0, 0, 0)
    //           o2 = TEXCOORD0   = (u, v, 0, 0)
    //   For TRIANGLE_STRIP with 4 vertices:
    //     id=0: (u=0,v=0) -> (-1, +1) top-left
    //     id=1: (u=1,v=0) -> (+1, +1) top-right
    //     id=2: (u=0,v=1) -> (-1, -1) bottom-left
    //     id=3: (u=1,v=1) -> (+1, -1) bottom-right
    CShaderAsm vsAsm;
    HRESULT hr = vsAsm.Init();
    if (FAILED(hr))
    {
        return hr;
    }
    vsAsm.StartShader(D3D10_SB_VERTEX_SHADER, 5, 0);

    vsAsm.EmitInputSystemGeneratedValueDecl(
        0,
        D3D10_SB_OPERAND_4_COMPONENT_MASK_X,
        D3D10_SB_NAME_VERTEX_ID);

    vsAsm.EmitOutputSystemInterpretedValueDecl(
        0,
        D3D10_SB_OPERAND_4_COMPONENT_MASK_ALL,
        D3D10_SB_NAME_POSITION);
    vsAsm.EmitOutputDecl(1, D3D10_SB_OPERAND_4_COMPONENT_MASK_ALL);
    vsAsm.EmitOutputDecl(2, D3D10_SB_OPERAND_4_COMPONENT_MASK_ALL);
    vsAsm.EmitTempsDecl(1);

    // r0.x = v0.x & 1u
    vsAsm.EmitInstruction(CInstruction(
        D3D10_SB_OPCODE_AND,
        COperandDst(D3D10_SB_OPERAND_TYPE_TEMP, 0, D3D10_SB_OPERAND_4_COMPONENT_MASK_X),
        COperand4(D3D10_SB_OPERAND_TYPE_INPUT, 0, D3D10_SB_4_COMPONENT_X),
        COperand(1u)));

    // r0.y = v0.x >> 1u
    vsAsm.EmitInstruction(CInstruction(
        D3D10_SB_OPCODE_USHR,
        COperandDst(D3D10_SB_OPERAND_TYPE_TEMP, 0, D3D10_SB_OPERAND_4_COMPONENT_MASK_Y),
        COperand4(D3D10_SB_OPERAND_TYPE_INPUT, 0, D3D10_SB_4_COMPONENT_X),
        COperand(1u)));

    // r0.xy = float2(r0.xy)  -> (u, v)
    vsAsm.EmitInstruction(CInstruction(
        D3D10_SB_OPCODE_UTOF,
        COperandDst(
            D3D10_SB_OPERAND_TYPE_TEMP,
            0,
            D3D10_SB_OPERAND_4_COMPONENT_MASK_X | D3D10_SB_OPERAND_4_COMPONENT_MASK_Y),
        COperand4(
            D3D10_SB_OPERAND_TYPE_TEMP,
            0,
            D3D10_SB_4_COMPONENT_X,
            D3D10_SB_4_COMPONENT_Y,
            D3D10_SB_4_COMPONENT_X,
            D3D10_SB_4_COMPONENT_Y)));

    // o0.xy = mad(r0.xy, (2.0, -2.0), (-1.0, 1.0))
    vsAsm.EmitInstruction(CInstruction(
        D3D10_SB_OPCODE_MAD,
        COperandDst(
            D3D10_SB_OPERAND_TYPE_OUTPUT,
            0,
            D3D10_SB_OPERAND_4_COMPONENT_MASK_X | D3D10_SB_OPERAND_4_COMPONENT_MASK_Y),
        COperand4(
            D3D10_SB_OPERAND_TYPE_TEMP,
            0,
            D3D10_SB_4_COMPONENT_X,
            D3D10_SB_4_COMPONENT_Y,
            D3D10_SB_4_COMPONENT_X,
            D3D10_SB_4_COMPONENT_Y),
        COperand(2.0f, -2.0f, 0.0f, 0.0f),
        COperand(-1.0f, 1.0f, 0.0f, 0.0f)));

    // o0.zw = (0.0, 1.0)
    vsAsm.EmitInstruction(CInstruction(
        D3D10_SB_OPCODE_MOV,
        COperandDst(
            D3D10_SB_OPERAND_TYPE_OUTPUT,
            0,
            D3D10_SB_OPERAND_4_COMPONENT_MASK_Z | D3D10_SB_OPERAND_4_COMPONENT_MASK_W),
        COperand(0.0f, 0.0f, 0.0f, 1.0f)));

    // o1.xyzw = (0, 0, 0, 0)
    vsAsm.EmitInstruction(CInstruction(
        D3D10_SB_OPCODE_MOV,
        COperandDst(D3D10_SB_OPERAND_TYPE_OUTPUT, 1, D3D10_SB_OPERAND_4_COMPONENT_MASK_ALL),
        COperand(0.0f, 0.0f, 0.0f, 0.0f)));

    // o2.xy = (u, v); o2.zw = (0, 0)
    vsAsm.EmitInstruction(CInstruction(
        D3D10_SB_OPCODE_MOV,
        COperandDst(
            D3D10_SB_OPERAND_TYPE_OUTPUT,
            2,
            D3D10_SB_OPERAND_4_COMPONENT_MASK_X | D3D10_SB_OPERAND_4_COMPONENT_MASK_Y),
        COperand4(
            D3D10_SB_OPERAND_TYPE_TEMP,
            0,
            D3D10_SB_4_COMPONENT_X,
            D3D10_SB_4_COMPONENT_Y,
            D3D10_SB_4_COMPONENT_X,
            D3D10_SB_4_COMPONENT_Y)));

    vsAsm.EmitInstruction(CInstruction(
        D3D10_SB_OPCODE_MOV,
        COperandDst(
            D3D10_SB_OPERAND_TYPE_OUTPUT,
            2,
            D3D10_SB_OPERAND_4_COMPONENT_MASK_Z | D3D10_SB_OPERAND_4_COMPONENT_MASK_W),
        COperand(0.0f, 0.0f, 0.0f, 0.0f)));

    vsAsm.EmitInstruction(CInstruction(D3D10_SB_OPCODE_RET));
    hr = vsAsm.EndShader();
    if (FAILED(hr))
    {
        return hr;
    }

    const size_t cb = static_cast<size_t>(vsAsm.ShaderSizeInDWORDs()) * sizeof(UINT32);
    const BYTE *pBytes = reinterpret_cast<const BYTE *>(vsAsm.GetShader());
    outShex.assign(pBytes, pBytes + cb);
    return S_OK;
}

HRESULT CD3D12ShaderConvBridge::TranslatePixelShader(
    const BYTE *pLegacyBytecode,
    UINT cbLegacyBytecode,
    D3D12TranslatedPixelShader &outTranslated)
{
    if (!pLegacyBytecode || cbLegacyBytecode < 4 || !m_pConverterApi)
    {
        return E_INVALIDARG;
    }

    auto *pConverter = static_cast<ShaderConv::ShaderConverterAPI *>(m_pConverterApi);
    ShaderConv::RasterStates rasterStates; // Defaults all 16 PS samplers to TEXTURETYPE_2D
    rasterStates.TCIMapping = ShaderConv::TCIMASK_PASSTHRU;
    ShaderConv::VSOutputDecls psInputDecls = BuildFullscreenQuadOutputDecls();

    ShaderConv::ConvertShaderArgs args(9u /* D3D9 runtime version */, 0u, rasterStates);
    args.type = ShaderConv::ConvertShaderArgs::SHADER_TYPE::SHADER_TYPE_PIXEL;
    args.pPsInputDecl = &psInputDecls;
    args.pVsInputDecl = nullptr;
    args.pVsOutputDecl = nullptr;
    args.legacyByteCode.m_pByteCode = const_cast<BYTE *>(pLegacyBytecode);
    args.legacyByteCode.m_byteCodeSize = cbLegacyBytecode;

    HRESULT hr = pConverter->ConvertShader(args);
    if (FAILED(hr) || !args.convertedByteCode.m_pByteCode || args.convertedByteCode.m_byteCodeSize == 0)
    {
        if (args.convertedByteCode.m_pByteCode)
        {
            ShaderConv::ShaderConverterAPI::CleanUpConvertedShader(args.convertedByteCode);
        }
        return FAILED(hr) ? hr : E_FAIL;
    }

    const BYTE *pConverted = static_cast<const BYTE *>(args.convertedByteCode.m_pByteCode);
    outTranslated.shexBytecode.assign(pConverted, pConverted + args.convertedByteCode.m_byteCodeSize);
    outTranslated.outputRegistersMask = args.outputRegistersMask ? args.outputRegistersMask : 0x01u;
    outTranslated.maxFloatConstsUsed = args.maxFloatConstsUsed;
    outTranslated.maxIntConstsUsed = args.maxIntConstsUsed;
    outTranslated.maxBoolConstsUsed = args.maxBoolConstsUsed;

    for (UINT i = 0, n = args.psUsedInputDecls.GetSize(); i < n; ++i)
    {
        const ShaderConv::VSOutputDecl &decl = args.psUsedInputDecls[i];
        if (decl.RegIndex < 16u)
        {
            outTranslated.psInputDeclaredMask[decl.RegIndex] |= static_cast<UINT8>(decl.WriteMask & 0x0Fu);
        }
    }

    for (const ShaderConv::VSOutputDecl &sysDecl : args.AddedSystemSemantics)
    {
        if (sysDecl.Usage == D3DDECLUSAGE_VFACE)
        {
            outTranslated.addedSystemSemantics.push_back({ D3D12AddedSystemSemantic::VFace, sysDecl.RegIndex });
        }
        else if (sysDecl.Usage == D3DDECLUSAGE_VPOS)
        {
            outTranslated.addedSystemSemantics.push_back({ D3D12AddedSystemSemantic::VPos, sysDecl.RegIndex });
        }
    }

    for (const ShaderConv::ShaderConst &c : args.m_inlineConsts[ShaderConv::CB_FLOAT])
    {
        // ShaderConv stores CB_FLOAT inline constant RegIndex in scalar floats (dwRegNum * 4).
        const UINT vecReg = c.RegIndex / 4u;
        if (vecReg < kMaxFloatConstRegs)
        {
            outTranslated.inlineFloatRegIndices.push_back(vecReg);
            outTranslated.inlineFloatRegValues.insert(
                outTranslated.inlineFloatRegValues.end(),
                c.fValue,
                c.fValue + 4);
        }
    }
    for (const ShaderConv::ShaderConst &c : args.m_inlineConsts[ShaderConv::CB_INT])
    {
        // ShaderConv stores CB_INT inline constant RegIndex in scalar ints (dwRegNum * 4).
        const UINT vecReg = c.RegIndex / 4u;
        if (vecReg < kMaxIntConstRegs)
        {
            outTranslated.inlineIntRegIndices.push_back(vecReg);
            outTranslated.inlineIntRegValues.insert(
                outTranslated.inlineIntRegValues.end(),
                c.iValue,
                c.iValue + 4);
        }
    }
    for (const ShaderConv::ShaderConst &c : args.m_inlineConsts[ShaderConv::CB_BOOL])
    {
        if (c.RegIndex < kMaxBoolConstRegs)
        {
            outTranslated.inlineBoolRegIndices.push_back(c.RegIndex);
            outTranslated.inlineBoolRegValues.push_back(c.bValue ? 0xFFFFFFFFu : 0u);
        }
    }

    ShaderConv::ShaderConverterAPI::CleanUpConvertedShader(args.convertedByteCode);
    return S_OK;
}
