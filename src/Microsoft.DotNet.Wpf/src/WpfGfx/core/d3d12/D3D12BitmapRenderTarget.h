// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

#include "D3D12RenderTargetBase.h"

class CD3D12BitmapRenderTarget;

// IWGXBitmap wrapper backed by a CD3D12BitmapRenderTarget's GPU texture or recorded ID2D1CommandList.
// - Exposes ID3D12BackedBitmap for zero-copy GPU-to-GPU sampling or direct D2D command-list replay.
// - Lazily materializes an ID2D1CommandList to a pooled GPU texture only when a consumer requires
//   an ID3D11Texture2D / ID2D1Bitmap1 (e.g., custom PS 3.0 ShaderEffect, BitmapBrush tiling, or CPU readback).
// - Performs lazy GPU->CPU staging readback ONLY when CPU callers invoke Lock() or CopyPixels().
class CD3D12ReadbackBitmap :
    public CBaseWGXBitmap,
    public ID3D12BackedBitmap
{
public:
    static HRESULT Create(
        CD3D12BitmapRenderTarget *pOwnerNoRef,
        ID3D11Texture2D *pGpuTexture,
        ULONG ulDeviceGeneration,
        bool fHasAlpha,
        UINT width,
        UINT height,
        MilPixelFormat::Enum pixelFormat,
        FLOAT dpiX,
        FLOAT dpiY,
        CD3D12ReadbackBitmap **ppBitmap
        );

    static HRESULT CreateFromCommandList(
        CD3D12BitmapRenderTarget *pOwnerNoRef,
        ID2D1CommandList *pCommandList,
        ULONG ulDeviceGeneration,
        bool fHasAlpha,
        UINT width,
        UINT height,
        MilPixelFormat::Enum pixelFormat,
        FLOAT dpiX,
        FLOAT dpiY,
        CD3D12ReadbackBitmap **ppBitmap
        );

    DECLARE_COM_BASE;

    void DetachOwner();
    void MarkGpuDirty();
    void AdoptMaterializedTexture(ID3D11Texture2D *pGpuTexture, ULONG ulDeviceGeneration);

    // IWGXBitmapSource
    STDMETHOD(GetSize)(__out_ecount(1) UINT *puWidth, __out_ecount(1) UINT *puHeight) override;
    STDMETHOD(GetPixelFormat)(__out_ecount(1) MilPixelFormat::Enum *pPixelFormat) override;
    STDMETHOD(GetResolution)(__out_ecount(1) double *pDpiX, __out_ecount(1) double *pDpiY) override;
    STDMETHOD(CopyPalette)(__in_ecount(1) IWICPalette *pIPalette) override;
    STDMETHOD(CopyPixels)(
        __in_ecount_opt(1) const WICRect *prc,
        __in UINT cbStride,
        __in UINT cbBufferSize,
        __out_ecount(cbBufferSize) BYTE *pvPixels
        ) override;

    // IWGXBitmap
    STDMETHOD(Lock)(
        __in_ecount_opt(1) const WICRect *prcLock,
        __in DWORD dwFlags,
        __deref_out_ecount(1) IWGXBitmapLock **ppILock
        ) override;
    STDMETHOD(SetPalette)(__in_ecount(1) IWICPalette *pIPalette) override;
    STDMETHOD(SetResolution)(__in double dpiX, __in double dpiY) override;

    // ID3D12BackedBitmap
    STDMETHOD(GetD2DBitmapForContext)(
        ID2D1DeviceContext *pContext,
        ID2D1Bitmap1 **ppBitmap
        ) override;

    STDMETHOD(GetD2DImageForContext)(
        ID2D1DeviceContext *pContext,
        ID2D1Image **ppImage,
        bool *pfIsCommandList
        ) override;

    STDMETHOD(GetD3D11Texture)(
        ID3D11Texture2D **ppTexture
        ) override;

    STDMETHOD(FlushSourceRenderTarget)() override;

protected:
    CD3D12ReadbackBitmap();
    virtual ~CD3D12ReadbackBitmap();

    STDMETHOD(HrFindInterface)(__in_ecount(1) REFIID riid, __deref_out void **ppv) override;

private:
    HRESULT EnsureRasterizedToGpuTexture();
    HRESULT EnsureCpuSynced();
    HRESULT CopyGpuTextureToSystemBitmap(CSystemMemoryBitmap *pDestBitmap);

private:
    CD3D12BitmapRenderTarget *m_pOwnerNoRef;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spGpuTexture;
    Microsoft::WRL::ComPtr<ID2D1CommandList> m_spCommandList;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spStagingTex;
    ULONG m_ulDeviceGeneration;
    bool m_fHasAlpha;
    UINT m_width;
    UINT m_height;
    MilPixelFormat::Enum m_pixelFormat;
    double m_dpiX;
    double m_dpiY;
    bool m_fGpuDirty;
    CSystemMemoryBitmap *m_pCpuShadow;
};

class CD3D12BitmapRenderTarget :
    public CD3D12RenderTargetBase,
    public IMILRenderTargetBitmap
{
public:
    static HRESULT Create(
        UINT width,
        UINT height,
        MilPixelFormat::Enum format,
        FLOAT dpiX,
        FLOAT dpiY,
        MilRTInitialization::Flags dwFlags,
        __deref_out_ecount(1) IMILRenderTargetBitmap **ppIRenderTargetBitmap,
        bool fUseCommandList = false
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

    // IMILRenderTargetBitmap
    STDMETHOD(GetBitmapSource)(__deref_out_ecount(1) IWGXBitmapSource **ppIBitmapSource) override;
    STDMETHOD(GetCacheableBitmapSource)(__deref_out_ecount(1) IWGXBitmapSource **ppIBitmapSource) override;
    STDMETHOD(GetBitmap)(__deref_out_ecount(1) IWGXBitmap **ppIBitmap) override;
    STDMETHOD(GetNumQueuedPresents)(__out_ecount(1) UINT *puNumQueuedPresents) override
    {
        return CD3D12RenderTargetBase::GetNumQueuedPresents(puNumQueuedPresents);
    }

    // Helpers for CD3D12ReadbackBitmap
    HRESULT FlushRenderTarget() { return FlushD2D(); }

protected:
    CD3D12BitmapRenderTarget();
    virtual ~CD3D12BitmapRenderTarget();

    HRESULT Initialize(
        UINT width,
        UINT height,
        MilPixelFormat::Enum format,
        FLOAT dpiX,
        FLOAT dpiY,
        MilRTInitialization::Flags dwFlags,
        bool fUseCommandList
        );

    void OnContentModified() override;
    void OnCommandListMaterialized(ID3D11Texture2D *pGpuTexture, ULONG ulDeviceGeneration) override;
    STDMETHOD(HrFindInterface)(__in_ecount(1) REFIID riid, __deref_out void **ppv) override;

private:
    CD3D12ReadbackBitmap *m_pReadbackBitmap;
};
