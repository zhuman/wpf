// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

enum class WpfRenderBackend
{
    D3D9 = 0,
    D3D12 = 1,
    D3D12Warp = 2,
};

WpfRenderBackend GetWpfRenderBackend();
bool IsD3D12BackendEnabled();
bool IsD3D12MediaEngineEnabled();

class MediaInstance;
struct IMILMedia;

HRESULT D3D12CreateMediaEnginePlayer(
    __in MediaInstance *pMediaInstance,
    __in bool canOpenAnyMedia,
    __deref_out IMILMedia **ppMedia
    );

void D3D12ShutdownMediaEngine();

HRESULT D3D12UpdateDisplayState(
    __out_ecount(1) bool *pDisplayStateChanged,
    __out_ecount(1) int *pDisplayCount
    );

void D3D12QueryGraphicsAccelerationCaps(
    bool fReturnCommonMinimum,
    __out_ecount(1) ULONG *pulDisplayUniqueness,
    __out_ecount(1) MilGraphicsAccelerationCaps *pCaps
    );

HRESULT D3D12CreateDesktopRenderTarget(
    __in_opt HWND hwnd,
    MilWindowLayerType::Enum eWindowLayerType,
    MilRTInitialization::Flags dwFlags,
    __deref_out_ecount(1) IMILRenderTargetHWND **ppIRenderTarget
    );

HRESULT D3D12CreateBitmapRenderTarget(
    UINT width,
    UINT height,
    MilPixelFormat::Enum format,
    FLOAT dpiX,
    FLOAT dpiY,
    MilRTInitialization::Flags dwFlags,
    __deref_out_ecount(1) IMILRenderTargetBitmap **ppIRenderTargetBitmap
    );

HRESULT D3D12CreateBitmapRenderTargetForExistingBitmap(
    __inout_ecount(1) IWGXBitmap *pIBitmap,
    __deref_out_ecount(1) IMILRenderTargetBitmap **ppIRenderTargetBitmap
    );

// Milestone 2: Shared ID2D1Geometry hit-testing bridge (returns S_OK when handled,
// S_FALSE to fall back to legacy core/geometry).
HRESULT D3D12HitTestPathGeometry(
    __in_ecount_opt(1) const MilMatrix3x2D *pMatrix,
    __in_ecount_opt(1) const MilPenData *pPenData,
    __in_bcount_opt(pPenData ? pPenData->DashArraySize : 0) const double *pDashArray,
    MilFillMode::Enum fillRule,
    __in_bcount(nSize) const MilPathGeometry *pPathData,
    UINT32 nSize,
    double rThreshold,
    bool fRelative,
    __in_ecount(1) const MilPoint2D *pHitPoint,
    __out_ecount(1) BOOL *pfIsHit
    );

HRESULT D3D12HitTestPathGeometryRelation(
    __in_ecount_opt(1) const MilMatrix3x2D *pMatrix1,
    MilFillMode::Enum fillRule1,
    __in_bcount(nSize1) const MilPathGeometry *pPathData1,
    UINT32 nSize1,
    __in_ecount_opt(1) const MilMatrix3x2D *pMatrix2,
    MilFillMode::Enum fillRule2,
    __in_bcount(nSize2) const MilPathGeometry *pPathData2,
    UINT32 nSize2,
    double rTolerance,
    bool fRelative,
    __out_ecount(1) MilPathsRelation::Enum *pRelation
    );

// Milestone 5: GraphicsSurfaceImage (D3DImage v2) internal composition-thread bridges
class CD3D12SharedSurfaceSet;

IWGXBitmapSource *GraphicsSurfaceSet_ToBitmapSource(
    __in_opt CD3D12SharedSurfaceSet *pSurfaceSet
    );

void GraphicsSurfaceSet_Release(
    __in_opt CD3D12SharedSurfaceSet *pSurfaceSet
    );

HRESULT GraphicsSurfaceSet_ProcessPresent(
    __in_opt CD3D12SharedSurfaceSet *pSurfaceSet,
    UINT32 slotId,
    UINT32 prevSlotId,
    UINT64 producerFenceValue,
    UINT64 releaseFenceValue,
    UINT64 presentSequence,
    __in_ecount_opt(dirtyRectCount) const MilRectL *pDirtyRects,
    UINT32 dirtyRectCount
    );

HRESULT GraphicsSurfaceSet_ProcessUnregister(
    __in_opt CD3D12SharedSurfaceSet *pSurfaceSet,
    UINT32 slotId,
    UINT64 releaseFenceValue
    );

bool GraphicsSurfaceSet_HasContent(
    __in_opt CD3D12SharedSurfaceSet *pSurfaceSet
    );

void D3D12ShutdownBackend();
