// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

// Windows.UI.Composition Stage 1 host for a WPF HWND render target.
// Owns a Flip-Model DXGI composition swap chain backed by WPF's D3D12 command queue,
// hosted inside a WUC DesktopWindowTarget -> ContainerVisual -> SpriteVisual tree
// (with automatic fallback to IDCompositionDevice if WinRT WUC cannot activate).
class CD3D12WucHost
{
public:
    CD3D12WucHost();
    ~CD3D12WucHost();

    HRESULT Initialize(HWND hwnd, UINT width, UINT height, bool fSupportsAlpha);
    HRESULT Resize(UINT width, UINT height);
    HRESULT PresentFromTexture(ID3D11Texture2D *pSourceTexture, bool fWaitForVBlank);
    void Shutdown();

    bool IsUsingWuc() const { return m_fUsingWuc; }
    bool IsInitialized() const { return m_spSwapChain != nullptr || m_fUseLayeredPresenter; }
    UINT GetWidth() const { return m_width; }
    UINT GetHeight() const { return m_height; }

    // Stage 2 extension hook: root ContainerVisual for selective WUC layer promotion
    ABI::Windows::UI::Composition::IContainerVisual *GetRootVisualNoRef() const
    {
        return m_spWucRootVisual.Get();
    }

    ABI::Windows::UI::Composition::ICompositor *GetCompositorNoRef() const
    {
        return m_spWucCompositor.Get();
    }

private:
    HRESULT CreateSwapChain(UINT width, UINT height);
    HRESULT WrapSwapChainBuffers();
    void ReleaseSwapChainBuffers();
    HRESULT BindToWuc();
    HRESULT BindToDCompFallback();
    HRESULT UpdateVisualSize(UINT width, UINT height);
    HRESULT PresentLayeredWindow(ID3D11Texture2D *pSourceTexture);
    void ReleaseLayeredResources();

private:
    static const UINT kBufferCount = 2;

    HWND m_hwnd;
    UINT m_width;
    UINT m_height;
    bool m_fSupportsAlpha;
    bool m_fUsingWuc;
    bool m_fUseLayeredPresenter;

    Microsoft::WRL::ComPtr<IDXGISwapChain3> m_spSwapChain;
    Microsoft::WRL::ComPtr<ID3D12Resource> m_spBackBuffers[kBufferCount];
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spWrappedBackBuffers[kBufferCount];

    // Windows.UI.Composition Stage 1 objects (owned & mutated on CD3D12DeviceManager's WUC thread)
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositor> m_spWucCompositor;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::Desktop::IDesktopWindowTarget> m_spWucTarget;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::IContainerVisual> m_spWucRootVisual;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ISpriteVisual> m_spWucMainSprite;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositionSurface> m_spWucSurface;
    Microsoft::WRL::ComPtr<ABI::Windows::UI::Composition::ICompositionSurfaceBrush> m_spWucSurfaceBrush;

    // Fallback DirectComposition objects (if WinRT WUC activation is unavailable)
    Microsoft::WRL::ComPtr<IDCompositionDevice> m_spDCompDevice;
    Microsoft::WRL::ComPtr<IDCompositionTarget> m_spDCompTarget;
    Microsoft::WRL::ComPtr<IDCompositionVisual> m_spDCompVisual;

    // Legacy WS_EX_LAYERED presenter resources (AllowsTransparency without WS_EX_NOREDIRECTIONBITMAP)
    Microsoft::WRL::ComPtr<ID3D11Texture2D> m_spLayeredStagingTex;
    HDC m_hdcLayered;
    HBITMAP m_hbmLayered;
    HGDIOBJ m_hbmLayeredOld;
    BYTE *m_pLayeredBits;
    UINT m_layeredWidth;
    UINT m_layeredHeight;
};
