// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

#include "D3D12RenderTargetBase.h"
#include "D3D12WucHost.h"

class CD3D12HwndRenderTarget :
    public CD3D12RenderTargetBase,
    public IMILRenderTargetHWND
{
public:
    static HRESULT Create(
        __in_opt HWND hwnd,
        MilWindowLayerType::Enum eWindowLayerType,
        MilRTInitialization::Flags dwFlags,
        __deref_out_ecount(1) IMILRenderTargetHWND **ppIRenderTarget
        );

    DECLARE_COM_BASE;

    // IMILRenderTarget (disambiguate diamond through CD3D12RenderTargetBase)
    STDMETHOD_(VOID, GetBounds)(__out_ecount(1) MilRectF * const pBounds) override
    {
        CD3D12RenderTargetBase::GetBounds(pBounds);
    }

    STDMETHOD(Clear)(
        __in_ecount_opt(1) const MilColorF *pColor,
        __in_ecount_opt(1) const CAliasedClip *pAliasedClip
        ) override
    {
        return CD3D12RenderTargetBase::Clear(pColor, pAliasedClip);
    }

    STDMETHOD(Begin3D)(
        __in_ecount(1) MilRectF const &rcBounds,
        MilAntiAliasMode::Enum AntiAliasMode,
        bool fUseZBuffer,
        FLOAT rZ
        ) override
    {
        return CD3D12RenderTargetBase::Begin3D(rcBounds, AntiAliasMode, fUseZBuffer, rZ);
    }

    STDMETHOD(End3D)() override
    {
        return CD3D12RenderTargetBase::End3D();
    }

    // IMILRenderTargetHWND
    STDMETHOD(SetPosition)(__in_ecount(1) MilRectF const *prc) override;

    STDMETHOD(GetInvalidRegions)(
        __deref_out_ecount(*pNumRegions) MilRectF const **prgRegions,
        __out_ecount(1) UINT *pNumRegions,
        __out_ecount(1) bool *fWholeTargetInvalid
        ) override;

    STDMETHOD(UpdatePresentProperties)(
        MilTransparency::Flags transparencyFlags,
        FLOAT constantAlpha,
        __in_ecount(1) MilColorF const &colorKey
        ) override;

    STDMETHOD(Present)() override;

    STDMETHOD(ScrollBlt)(
        __in_ecount(1) const RECT *prcSource,
        __in_ecount(1) const RECT *prcDest
        ) override;

    STDMETHOD(Invalidate)(__in_ecount_opt(1) MilRectF const *prc) override;

    STDMETHOD_(VOID, GetIntersectionWithDisplay)(
        __in UINT iDisplay,
        __out_ecount(1) MilRectL &rcIntersection
        ) override;

    STDMETHOD(WaitForVBlank)() override;

    STDMETHOD_(VOID, AdvanceFrame)(UINT uFrameNumber) override;

    STDMETHOD(GetNumQueuedPresents)(__out_ecount(1) UINT *puNumQueuedPresents) override
    {
        return CD3D12RenderTargetBase::GetNumQueuedPresents(puNumQueuedPresents);
    }

    STDMETHOD(CanAccelerateScroll)(__out_ecount(1) bool *fCanAccelerateScroll) override;

    CD3D12WucHost &GetWucHost() { return m_wucHost; }

protected:
    CD3D12HwndRenderTarget();
    virtual ~CD3D12HwndRenderTarget();

    HRESULT Initialize(
        __in_opt HWND hwnd,
        MilWindowLayerType::Enum eWindowLayerType,
        MilRTInitialization::Flags dwFlags
        );

    STDMETHOD(HrFindInterface)(__in_ecount(1) REFIID riid, __deref_out void **ppv) override;

private:
    HWND m_hwnd;
    MilWindowLayerType::Enum m_eWindowLayerType;
    MilRTInitialization::Flags m_dwFlags;
    MilTransparency::Flags m_transparencyFlags;
    FLOAT m_constantAlpha;
    MilColorF m_colorKey;

    RECT m_rcPosition;
    bool m_fWholeTargetInvalid;
    std::vector<MilRectF> m_invalidRegions;

    CD3D12WucHost m_wucHost;
};
