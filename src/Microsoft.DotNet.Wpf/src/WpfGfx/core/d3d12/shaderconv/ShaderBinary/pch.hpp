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

//
// D3D10/11/12 tokenized program format headers (Windows SDK)
//
#pragma warning( push,3 )
#undef WIN32_LEAN_AND_MEAN
#include "d3d11.h"
#include "d3d10_1.h"
#define D3D12_TOKENIZED_PROGRAM_FORMAT_HEADER
#include <d3d12TokenizedProgramFormat.hpp>
#pragma warning( pop )

#include <ShaderConvCommon.h>

//
// Other external headers
//
#include <stdio.h>

//
// WARP headers
//
#include <ShaderBinary.h>
