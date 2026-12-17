// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows.Media;
using System.Windows.Media.Imaging;
using MS.Internal;
using MS.Win32.PresentationCore;

namespace System.Windows.Interop
{
    /// <summary>
    /// Internal <see cref="BitmapSource"/> transport for Stage 2 <c>Windows.UI.Composition</c>
    /// promoted layers (<c>SwapChainSurfaceHost</c> and <c>CompositionVisualHost</c>).
    /// Carries a native <c>CWICWrapperBitmap</c> registered in <c>CD3D12WucLayerRegistry</c> through
    /// WPF's existing <c>TYPE_BITMAPSOURCE</c> DUCE pipeline:
    /// <list type="bullet">
    ///   <item>On <c>CD3D12HwndRenderTarget</c>: intercepted in <c>DrawBitmap</c> and promoted into WUC
    ///         with automatic backdrop/overlay sandwich splitting.</item>
    ///   <item>On <c>RenderTargetBitmap</c>, <c>VisualBrush</c>, or D3D9 fallback: renders the
    ///         underlying WIC fallback pixels seamlessly.</item>
    /// </list>
    /// </summary>
    internal sealed class CompositionLayerBitmapSource : BitmapSource, IDisposable
    {
        private ulong _layerId;
        private BitmapSourceSafeMILHandle _duceWrapper;
        private bool _disposed;

        internal CompositionLayerBitmapSource(int width, int height, uint fallbackArgb = 0xFF243447)
            : base(true)
        {
            uint safeW = (uint)Math.Max(1, width);
            uint safeH = (uint)Math.Max(1, height);

            HRESULT.Check(UnsafeNativeMethods.MilWuc.CreatePromotedLayer(
                safeW,
                safeH,
                fallbackArgb,
                out _layerId,
                out BitmapSourceSafeMILHandle wicBitmap,
                out _duceWrapper));

            WicSourceHandle = wicBitmap;
            IsSourceCached = true;
            _syncObject = wicBitmap;
            UpdateCachedSettings();
        }

        private CompositionLayerBitmapSource()
            : base(true)
        {
        }

        ~CompositionLayerBitmapSource()
        {
            DisposeCore();
        }

        internal ulong LayerId => _layerId;

        internal override BitmapSourceSafeMILHandle DUCECompatiblePtr => _duceWrapper ?? WicSourceHandle;

        internal void SetSize(int width, int height)
        {
            VerifyAccess();
            if (_disposed || _layerId == 0)
            {
                return;
            }

            uint safeW = (uint)Math.Max(1, width);
            uint safeH = (uint)Math.Max(1, height);
            if (safeW == (uint)_pixelWidth && safeH == (uint)_pixelHeight)
            {
                return;
            }

            HRESULT.Check(UnsafeNativeMethods.MilWuc.SetPromotedLayerSize(_layerId, safeW, safeH));
            NotifyLayerChanged(updateCachedSettings: true);
        }

        internal void SetHitTestVisible(bool isHitTestVisible)
        {
            VerifyAccess();
            if (_disposed || _layerId == 0)
            {
                return;
            }

            HRESULT.Check(UnsafeNativeMethods.MilWuc.SetPromotedLayerHitTestVisible(_layerId, isHitTestVisible));
            NotifyLayerChanged(updateCachedSettings: false);
        }

        internal void SetSwapChain(IntPtr pDxgiSwapChain)
        {
            VerifyAccess();
            if (_disposed || _layerId == 0)
            {
                return;
            }

            HRESULT.Check(UnsafeNativeMethods.MilWuc.SetPromotedLayerSwapChain(_layerId, pDxgiSwapChain));
            NotifyLayerChanged(updateCachedSettings: false);
        }

        internal void SetSurfaceHandle(IntPtr hSurfaceHandle)
        {
            VerifyAccess();
            if (_disposed || _layerId == 0)
            {
                return;
            }

            HRESULT.Check(UnsafeNativeMethods.MilWuc.SetPromotedLayerSurfaceHandle(_layerId, hSurfaceHandle));
            NotifyLayerChanged(updateCachedSettings: false);
        }

        internal void SetCustomVisual(IntPtr pWucVisual)
        {
            VerifyAccess();
            if (_disposed || _layerId == 0)
            {
                return;
            }

            HRESULT.Check(UnsafeNativeMethods.MilWuc.SetPromotedLayerCustomVisual(_layerId, pWucVisual));
            NotifyLayerChanged(updateCachedSettings: false);
        }

        internal void SetSolidColorVisual(uint argb, float cornerRadius, bool animatePulse)
        {
            VerifyAccess();
            if (_disposed || _layerId == 0)
            {
                return;
            }

            HRESULT.Check(UnsafeNativeMethods.MilWuc.SetPromotedLayerSolidColorVisual(
                _layerId,
                argb,
                cornerRadius,
                animatePulse));
            NotifyLayerChanged(updateCachedSettings: false);
        }

        internal void SetFallbackPixels(uint fallbackArgb)
        {
            VerifyAccess();
            if (_disposed || _layerId == 0)
            {
                return;
            }

            HRESULT.Check(UnsafeNativeMethods.MilWuc.SetPromotedLayerFallbackPixels(_layerId, fallbackArgb));
            NotifyLayerChanged(updateCachedSettings: false);
        }

        private void NotifyLayerChanged(bool updateCachedSettings)
        {
            WritePreamble();
            _needsUpdate = true;
            if (updateCachedSettings)
            {
                UpdateCachedSettings();
            }
            WritePostscript();
        }

        public void Dispose()
        {
            DisposeCore();
            GC.SuppressFinalize(this);
        }

        private void DisposeCore()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ulong id = _layerId;
            _layerId = 0;
            if (id != 0)
            {
                UnsafeNativeMethods.MilWuc.DestroyPromotedLayer(id);
            }
        }

        protected override Freezable CreateInstanceCore() => new CompositionLayerBitmapSource();

        protected override bool FreezeCore(bool isChecking) => false;

        protected override void CloneCore(Freezable sourceFreezable)
        {
            base.CloneCore(sourceFreezable);
            CopyFrom(sourceFreezable);
        }

        protected override void CloneCurrentValueCore(Freezable sourceFreezable)
        {
            base.CloneCurrentValueCore(sourceFreezable);
            CopyFrom(sourceFreezable);
        }

        protected override void GetAsFrozenCore(Freezable sourceFreezable)
        {
            base.GetAsFrozenCore(sourceFreezable);
            CopyFrom(sourceFreezable);
        }

        protected override void GetCurrentValueAsFrozenCore(Freezable sourceFreezable)
        {
            base.GetCurrentValueAsFrozenCore(sourceFreezable);
            CopyFrom(sourceFreezable);
        }

        private void CopyFrom(Freezable sourceFreezable)
        {
            if (sourceFreezable is CompositionLayerBitmapSource src)
            {
                WicSourceHandle = src.WicSourceHandle;
                _duceWrapper = src._duceWrapper;
                _syncObject = src._syncObject;
                IsSourceCached = true;
                UpdateCachedSettings();
            }
        }
    }
}
