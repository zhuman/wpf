// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "d3d12\D3D12Backend.h"

MtDefine(GraphicsSurfaceImageResource, MILRender, "GraphicsSurfaceImage Resource");
MtDefine(CMilGraphicsSurfaceImageDuce, GraphicsSurfaceImageResource, "CMilGraphicsSurfaceImageDuce");

CMilGraphicsSurfaceImageDuce::CMilGraphicsSurfaceImageDuce(__in_ecount(1) CComposition *pComposition)
    : m_pSharedSurfaceSet(NULL)
{
    UNREFERENCED_PARAMETER(pComposition);
}

CMilGraphicsSurfaceImageDuce::~CMilGraphicsSurfaceImageDuce()
{
    UnRegisterNotifiers();
    GraphicsSurfaceSet_Release(m_pSharedSurfaceSet);
    m_pSharedSurfaceSet = NULL;
}

__override
bool
CMilGraphicsSurfaceImageDuce::HasContent() const
{
    return GraphicsSurfaceSet_HasContent(m_pSharedSurfaceSet);
}

__override
HRESULT
CMilGraphicsSurfaceImageDuce::GetResolution(
    __out_ecount(1) double *dDpiX,
    __out_ecount(1) double *dDpiY
    ) const
{
    HRESULT hr = S_OK;

    IWGXBitmapSource *pBitmapSource = GraphicsSurfaceSet_ToBitmapSource(m_pSharedSurfaceSet);
    if (pBitmapSource)
    {
        IFC(pBitmapSource->GetResolution(dDpiX, dDpiY));
    }
    else
    {
        *dDpiX = *dDpiY = 96.0;
    }

Cleanup:
    RRETURN(hr);
}

__override
HRESULT
CMilGraphicsSurfaceImageDuce::GetBitmapSource(
    __deref_out_ecount_opt(1) IWGXBitmapSource **ppIWGXBitmapSource
    )
{
    IWGXBitmapSource *pSource = HasContent() ? GraphicsSurfaceSet_ToBitmapSource(m_pSharedSurfaceSet) : NULL;
    SetInterface(*ppIWGXBitmapSource, pSource);
    return S_OK;
}

__override
HRESULT
CMilGraphicsSurfaceImageDuce::GetBounds(
    __in_ecount_opt(1) CContentBounder *pBounder,
    __out_ecount(1) CMilRectF *prcBounds
    )
{
    UNREFERENCED_PARAMETER(pBounder);

    HRESULT hr = S_OK;

    if (HasContent())
    {
        IFC(::GetBitmapSourceBounds(GraphicsSurfaceSet_ToBitmapSource(m_pSharedSurfaceSet), prcBounds));
    }
    else
    {
        *prcBounds = CMilRectF::sc_rcEmpty;
    }

Cleanup:
    RRETURN(hr);
}

__override
HRESULT
CMilGraphicsSurfaceImageDuce::Draw(
    __in_ecount(1) CDrawingContext *pDC,
    MilBitmapWrapMode::Enum wrapMode
    )
{
    RRETURN(pDC->DrawBitmap(this, wrapMode));
}

HRESULT
CMilGraphicsSurfaceImageDuce::ProcessUpdate(
    __in_ecount(1) CMilSlaveHandleTable *pHandleTable,
    __in_ecount(1) const MILCMD_GRAPHICSSURFACEIMAGE *pCmd
    )
{
    HRESULT hr = S_OK;

    UnRegisterNotifiers();
    GraphicsSurfaceSet_Release(m_pSharedSurfaceSet);
    m_pSharedSurfaceSet = NULL;

    // The surface set was AddRef'd before being placed on the DUCE channel; steal that ref.
    m_pSharedSurfaceSet = reinterpret_cast<CD3D12SharedSurfaceSet *>(pCmd->pSharedSurfaceSet);

    IFC(RegisterNotifiers(pHandleTable));

Cleanup:
    if (FAILED(hr))
    {
        UnRegisterNotifiers();
        GraphicsSurfaceSet_Release(m_pSharedSurfaceSet);
        m_pSharedSurfaceSet = NULL;
    }

    NotifyOnChanged(this);
    RRETURN(hr);
}

HRESULT
CMilGraphicsSurfaceImageDuce::ProcessPresent(
    __in_ecount(1) CMilSlaveHandleTable *pHandleTable,
    __in_ecount(1) const MILCMD_GRAPHICSSURFACEIMAGE_PRESENT *pCmd,
    __in_bcount_opt(cbPayload) LPCVOID pPayload,
    UINT cbPayload
    )
{
    UNREFERENCED_PARAMETER(pHandleTable);

    HRESULT hr = S_OK;

    const MilRectL *pDirtyRects = NULL;
    UINT32 dirtyRectCount = pCmd->DirtyRectCount;
    if (dirtyRectCount > 0)
    {
        if (cbPayload < dirtyRectCount * sizeof(MilRectL))
        {
            IFC(WGXERR_UCE_MALFORMEDPACKET);
        }
        pDirtyRects = reinterpret_cast<const MilRectL *>(pPayload);
    }

    if (m_pSharedSurfaceSet)
    {
        IFC(GraphicsSurfaceSet_ProcessPresent(
            m_pSharedSurfaceSet,
            pCmd->SlotId,
            pCmd->PrevSlotId,
            pCmd->ProducerFenceValue,
            pCmd->ReleaseFenceValue,
            pCmd->PresentSequence,
            pDirtyRects,
            dirtyRectCount));

        NotifyOnChanged(this);
    }

Cleanup:
    RRETURN(hr);
}

HRESULT
CMilGraphicsSurfaceImageDuce::ProcessUnregister(
    __in_ecount(1) CMilSlaveHandleTable *pHandleTable,
    __in_ecount(1) const MILCMD_GRAPHICSSURFACEIMAGE_UNREGISTER *pCmd
    )
{
    UNREFERENCED_PARAMETER(pHandleTable);

    HRESULT hr = S_OK;

    if (m_pSharedSurfaceSet)
    {
        IFC(GraphicsSurfaceSet_ProcessUnregister(
            m_pSharedSurfaceSet,
            pCmd->SlotId,
            pCmd->ReleaseFenceValue));

        NotifyOnChanged(this);
    }

Cleanup:
    RRETURN(hr);
}

HRESULT
CMilGraphicsSurfaceImageDuce::RegisterNotifiers(__in_ecount(1) CMilSlaveHandleTable *pHandleTable)
{
    UNREFERENCED_PARAMETER(pHandleTable);
    return S_OK;
}

void
CMilGraphicsSurfaceImageDuce::UnRegisterNotifiers()
{
}
