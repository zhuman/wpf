// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows.Media;

namespace System.Windows.Interop
{
    /// <summary>
    /// Hosts an external DXGI composition swap chain (<c>IDXGISwapChain1</c>) or DirectComposition
    /// shared surface handle directly inside WPF's <c>Windows.UI.Composition</c> visual tree without
    /// Win32 HWND airspace limitations.
    /// </summary>
    /// <remarks>
    /// Any WPF XAML elements rendered after a <see cref="SwapChainSurfaceHost"/> automatically composite
    /// above the swap chain via WPF's lazy Stage 2 sandwich overlay, preserving full hit-testing,
    /// transforms, opacity, clipping, and <c>AllowsTransparency="True"</c> click-through regions.
    /// </remarks>
    public class SwapChainSurfaceHost : FrameworkElement, IDisposable
    {
        public static readonly DependencyProperty SwapChainPointerProperty =
            DependencyProperty.Register(
                nameof(SwapChainPointer),
                typeof(IntPtr),
                typeof(SwapChainSurfaceHost),
                new FrameworkPropertyMetadata(
                    IntPtr.Zero,
                    FrameworkPropertyMetadataOptions.AffectsRender,
                    OnSwapChainPointerChanged));

        public static readonly DependencyProperty SurfaceHandleProperty =
            DependencyProperty.Register(
                nameof(SurfaceHandle),
                typeof(IntPtr),
                typeof(SwapChainSurfaceHost),
                new FrameworkPropertyMetadata(
                    IntPtr.Zero,
                    FrameworkPropertyMetadataOptions.AffectsRender,
                    OnSurfaceHandleChanged));

        public static readonly DependencyProperty FallbackColorProperty =
            DependencyProperty.Register(
                nameof(FallbackColor),
                typeof(Color),
                typeof(SwapChainSurfaceHost),
                new FrameworkPropertyMetadata(
                    Color.FromArgb(0xFF, 0x1E, 0x3A, 0x5F),
                    FrameworkPropertyMetadataOptions.AffectsRender,
                    OnFallbackColorChanged));

        public static readonly DependencyProperty IsPromotedHitTestVisibleProperty =
            DependencyProperty.Register(
                nameof(IsPromotedHitTestVisible),
                typeof(bool),
                typeof(SwapChainSurfaceHost),
                new FrameworkPropertyMetadata(
                    true,
                    FrameworkPropertyMetadataOptions.AffectsRender,
                    OnHitTestVisibleChanged));

        private CompositionLayerBitmapSource _layerBitmap;
        private bool _disposed;

        public SwapChainSurfaceHost()
        {
            EnsureLayerBitmap();
        }

        /// <summary>
        /// Gets or sets the native <c>IDXGISwapChain1*</c> (created with <c>CreateSwapChainForComposition</c>)
        /// bound to this host element.
        /// </summary>
        public IntPtr SwapChainPointer
        {
            get => (IntPtr)GetValue(SwapChainPointerProperty);
            set => SetValue(SwapChainPointerProperty, value);
        }

        /// <summary>
        /// Gets or sets the native DirectComposition shared surface handle bound to this host element.
        /// </summary>
        public IntPtr SurfaceHandle
        {
            get => (IntPtr)GetValue(SurfaceHandleProperty);
            set => SetValue(SurfaceHandleProperty, value);
        }

        /// <summary>
        /// Gets or sets the fallback color rendered when captured into <c>RenderTargetBitmap</c>,
        /// <c>VisualBrush</c>, or when running without the D3D12/WUC backend.
        /// </summary>
        public Color FallbackColor
        {
            get => (Color)GetValue(FallbackColorProperty);
            set => SetValue(FallbackColorProperty, value);
        }

        /// <summary>
        /// Gets or sets whether this promoted layer's bounds are marked hit-testable in the
        /// throttled <c>SetWindowRgn</c> region on GPU-flipped <c>AllowsTransparency="True"</c> windows.
        /// </summary>
        public bool IsPromotedHitTestVisible
        {
            get => (bool)GetValue(IsPromotedHitTestVisibleProperty);
            set => SetValue(IsPromotedHitTestVisibleProperty, value);
        }

        /// <summary>
        /// Binds an <c>IDXGISwapChain1*</c> created via <c>IDXGIFactory2::CreateSwapChainForComposition</c>.
        /// </summary>
        public void SetSwapChain(IntPtr dxgiSwapChainPointer)
        {
            SwapChainPointer = dxgiSwapChainPointer;
        }

        /// <summary>
        /// Binds a DirectComposition shared surface <c>HANDLE</c>.
        /// </summary>
        public void SetSurfaceHandle(IntPtr sharedSurfaceHandle)
        {
            SurfaceHandle = sharedSurfaceHandle;
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (disposing)
            {
                _layerBitmap?.Dispose();
                _layerBitmap = null;
            }
        }

        protected internal override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            SyncLayerPixelSize(sizeInfo.NewSize);
            InvalidateVisual();
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            SyncLayerPixelSize(RenderSize);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            if (_disposed || RenderSize.Width <= 0.0 || RenderSize.Height <= 0.0)
            {
                return;
            }

            EnsureLayerBitmap();
            SyncLayerPixelSize(RenderSize);

            if (_layerBitmap != null)
            {
                drawingContext.DrawImage(_layerBitmap, new Rect(0.0, 0.0, RenderSize.Width, RenderSize.Height));
            }
        }

        private void EnsureLayerBitmap()
        {
            if (_disposed || _layerBitmap != null)
            {
                return;
            }

            _layerBitmap = new CompositionLayerBitmapSource(1, 1, ColorToArgb(FallbackColor));
            _layerBitmap.SetHitTestVisible(IsPromotedHitTestVisible);

            IntPtr sc = SwapChainPointer;
            IntPtr hSurf = SurfaceHandle;
            if (sc != IntPtr.Zero)
            {
                _layerBitmap.SetSwapChain(sc);
            }
            else if (hSurf != IntPtr.Zero)
            {
                _layerBitmap.SetSurfaceHandle(hSurf);
            }
        }

        private void SyncLayerPixelSize(Size dipSize)
        {
            if (_layerBitmap == null || dipSize.Width <= 0.0 || dipSize.Height <= 0.0)
            {
                return;
            }

            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            int pxW = Math.Max(1, (int)Math.Round(dipSize.Width * dpi.DpiScaleX));
            int pxH = Math.Max(1, (int)Math.Round(dipSize.Height * dpi.DpiScaleY));
            _layerBitmap.SetSize(pxW, pxH);
        }

        private static uint ColorToArgb(Color c) =>
            ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

        private static void OnSwapChainPointerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SwapChainSurfaceHost host && !host._disposed)
            {
                host.EnsureLayerBitmap();
                host._layerBitmap?.SetSwapChain((IntPtr)e.NewValue);
            }
        }

        private static void OnSurfaceHandleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SwapChainSurfaceHost host && !host._disposed)
            {
                host.EnsureLayerBitmap();
                host._layerBitmap?.SetSurfaceHandle((IntPtr)e.NewValue);
            }
        }

        private static void OnFallbackColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SwapChainSurfaceHost host && !host._disposed && host._layerBitmap != null)
            {
                host._layerBitmap.SetFallbackPixels(ColorToArgb((Color)e.NewValue));
            }
        }

        private static void OnHitTestVisibleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SwapChainSurfaceHost host && !host._disposed && host._layerBitmap != null)
            {
                host._layerBitmap.SetHitTestVisible((bool)e.NewValue);
            }
        }
    }
}
