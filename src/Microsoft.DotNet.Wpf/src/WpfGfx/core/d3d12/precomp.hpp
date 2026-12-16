// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

// Include WpfGfx headers first while Graphics.props's `override=__override` macro is active.
#include <wpfsdl.h>
#include "std.h"
#include "d2d1.h"
#include <strsafe.h>
#include "wgx_core_dllname.h"
#include "common\common.h"
#include "scanop\scanop.h"
#include "glyph\glyph.h"
#include "geometry\geometry.h"
#include "api\api_include.h"
#include "api\api_codecfactory.h"
#include "targets\targets.h"
#include "sw\sw.h"
#include "hw\hw.h"
#include "resources\resources.h"
#include "av\internal.h"
#include "meta\meta.h"
#include "D3D12Backend.h"

// Undefine Graphics.props's legacy SAL `override=__override` macro before including
// modern Windows SDK, WRL, DirectX 12, Direct2D 1.3, DirectWrite 3, and WinRT headers.
#ifdef override
#undef override
#endif

#include <d3d12.h>
#include <d3d11.h>
#include <d3d11_1.h>
#include <d3d11_4.h>
#include <oleauto.h>
#include <d3d11on12.h>
#include <dxgi1_6.h>
#include <d2d1_3.h>
#include <d2d1_3helper.h>
#include <d2d1effects_2.h>
#include <dwrite_3.h>
#include <dcomp.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfmediaengine.h>
#include <mferror.h>
#include <wrl/client.h>
#include <roapi.h>
#include <winstring.h>
#include <dispatcherqueue.h>
#include <windows.ui.composition.h>
#include <windows.ui.composition.desktop.h>
#include <windows.ui.composition.interop.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstring>
#include <memory>
#include <unordered_map>
#include <vector>
