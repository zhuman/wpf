// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.
/*==========================================================================;
*
*  Copyright (C) Microsoft Corporation.  All rights reserved.
*
*  Precompiled header file
*
****************************************************************************/
#pragma once

#ifdef override
#undef override
#endif

#undef WIN32_LEAN_AND_MEAN

#include <windows.h>
#include <wrl/client.h>
#include <strsafe.h>
#include <ShaderConvCommon.h>

// Provide CComPtr alias backed by WRL so ShaderConv builds without ATL.
template <typename T>
using CComPtr = Microsoft::WRL::ComPtr<T>;

#pragma warning(push, 3)
#include <d3d9.h>
#ifndef D3DHAL_SAMPLER_MAXSAMP
#define D3DHAL_SAMPLER_MAXSAMP 16
#endif
#ifndef D3DSI_GETINSTLENGTH
#define D3DSI_GETINSTLENGTH(token) (((token) & D3DSI_INSTLENGTH_MASK) >> D3DSI_INSTLENGTH_SHIFT)
#endif
#ifndef D3DSI_GETREGNUM
#define D3DSI_GETREGNUM(token) ((token) & D3DSP_REGNUM_MASK)
#endif
#ifndef D3DSI_GETREGTYPE
#define D3DSI_GETREGTYPE(token) \
    ((D3DSHADER_PARAM_REGISTER_TYPE)((((token) & D3DSP_REGTYPE_MASK) >> D3DSP_REGTYPE_SHIFT) | \
                                     (((token) & D3DSP_REGTYPE_MASK2) >> D3DSP_REGTYPE_SHIFT2)))
#endif
#ifndef D3DSI_GETREGTYPE_RESOLVING_CONSTANTS
inline D3DSHADER_PARAM_REGISTER_TYPE D3DSI_GETREGTYPE_RESOLVING_CONSTANTS(DWORD token)
{
    D3DSHADER_PARAM_REGISTER_TYPE rt = D3DSI_GETREGTYPE(token);
    if (rt == D3DSPR_CONST2 || rt == D3DSPR_CONST3 || rt == D3DSPR_CONST4)
    {
        return D3DSPR_CONST;
    }
    return rt;
}
#endif
#ifndef D3DSI_GETREGNUM_RESOLVING_CONSTANTS
inline DWORD D3DSI_GETREGNUM_RESOLVING_CONSTANTS(DWORD token)
{
    DWORD num = D3DSI_GETREGNUM(token);
    switch (D3DSI_GETREGTYPE(token))
    {
    case D3DSPR_CONST2: return num + 2048;
    case D3DSPR_CONST3: return num + 4096;
    case D3DSPR_CONST4: return num + 6144;
    default:            return num;
    }
}
#endif
#ifndef D3DSI_GETUSAGE
#define D3DSI_GETUSAGE(token) (((token) & D3DSP_DCL_USAGE_MASK) >> D3DSP_DCL_USAGE_SHIFT)
#endif
#ifndef D3DSI_GETUSAGEINDEX
#define D3DSI_GETUSAGEINDEX(token) (((token) & D3DSP_DCL_USAGEINDEX_MASK) >> D3DSP_DCL_USAGEINDEX_SHIFT)
#endif
#ifndef D3DSI_GETWRITEMASK
#define D3DSI_GETWRITEMASK(token) ((token) & D3DSP_WRITEMASK_ALL)
#endif
#ifndef D3DSI_GETADDRESSMODE
#define D3DSI_GETADDRESSMODE(token) ((DWORD)((token) & D3DSHADER_ADDRESSMODE_MASK))
#endif
#ifndef D3DSI_GETCOMPARISON
#define D3DSI_GETCOMPARISON(token) ((D3DSHADER_COMPARISON)(((token) & D3DSHADER_COMPARISON_MASK) >> D3DSHADER_COMPARISON_SHIFT))
#endif
#ifndef D3DSI_GETTEXTURETYPE
#define D3DSI_GETTEXTURETYPE(token) ((D3DSAMPLER_TEXTURE_TYPE)((token) & D3DSP_TEXTURETYPE_MASK))
#endif
#define D3D12_TOKENIZED_PROGRAM_FORMAT_HEADER
#include <d3d12TokenizedProgramFormat.hpp>
#ifndef __D3D10UMDDI_H__
typedef enum D3D10DDIRESOURCE_TYPE
{
    D3D10DDIRESOURCE_BUFFER = 1,
    D3D10DDIRESOURCE_TEXTURE1D = 2,
    D3D10DDIRESOURCE_TEXTURE2D = 3,
    D3D10DDIRESOURCE_TEXTURE3D = 4,
    D3D10DDIRESOURCE_TEXTURECUBE = 5,
    D3D11DDIRESOURCE_BUFFEREX = 6,
} D3D10DDIRESOURCE_TYPE;
#endif
#pragma warning(pop)

#include <math.h>

#include <ShaderBinary.h>

#include "ShaderBinaryEx.hpp"
#include "disasm.hpp"

#include <vector>

