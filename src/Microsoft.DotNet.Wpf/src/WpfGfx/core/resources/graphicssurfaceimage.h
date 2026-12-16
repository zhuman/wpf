// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

//+-----------------------------------------------------------------------
//
//  Unmanaged DUCE representation of GraphicsSurfaceImage (D3DImage v2)
//
//------------------------------------------------------------------------

MtExtern(CMilGraphicsSurfaceImageDuce);

class CMilGraphicsSurfaceImageDuce : public CMilImageSource
{
    friend class CResourceFactory;

public:

    __override virtual bool HasContent() const;

    __override virtual HRESULT Draw(
        __in_ecount(1) CDrawingContext *pDC,
        MilBitmapWrapMode::Enum wrapMode
        );

    __override virtual HRESULT GetBounds(
        __in_ecount_opt(1) CContentBounder *pBounder,
        __out_ecount(1) CMilRectF *prcBounds
        );

    __override virtual HRESULT GetResolution(
        __out_ecount(1) double *dDpiX,
        __out_ecount(1) double *dDpiY
        ) const;

    __override HRESULT GetBitmapSource(
        __deref_out_ecount_opt(1) IWGXBitmapSource **ppIWGXBitmapSource
        );

    __override virtual bool IsOfType(MIL_RESOURCE_TYPE type) const
    {
        return type == TYPE_GRAPHICSSURFACEIMAGE || CMilImageSource::IsOfType(type);
    }

    HRESULT ProcessUpdate(
        __in_ecount(1) CMilSlaveHandleTable *pHandleTable,
        __in_ecount(1) const MILCMD_GRAPHICSSURFACEIMAGE *pCmd
        );

    HRESULT ProcessPresent(
        __in_ecount(1) CMilSlaveHandleTable *pHandleTable,
        __in_ecount(1) const MILCMD_GRAPHICSSURFACEIMAGE_PRESENT *pCmd,
        __in_bcount_opt(cbPayload) LPCVOID pPayload,
        UINT cbPayload
        );

    HRESULT ProcessUnregister(
        __in_ecount(1) CMilSlaveHandleTable *pHandleTable,
        __in_ecount(1) const MILCMD_GRAPHICSSURFACEIMAGE_UNREGISTER *pCmd
        );

    HRESULT RegisterNotifiers(__in_ecount(1) CMilSlaveHandleTable *pHandleTable);
    override void UnRegisterNotifiers();

protected:

    DECLARE_METERHEAP_ALLOC(ProcessHeap, Mt(CMilGraphicsSurfaceImageDuce));

    CMilGraphicsSurfaceImageDuce(__in_ecount(1) CComposition *pComposition);
    virtual ~CMilGraphicsSurfaceImageDuce();

private:

    class CD3D12SharedSurfaceSet *m_pSharedSurfaceSet;
};
