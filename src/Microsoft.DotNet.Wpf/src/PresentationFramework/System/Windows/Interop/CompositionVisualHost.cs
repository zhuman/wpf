// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows.Media;

namespace System.Windows.Interop
{
    /// <summary>
    /// Hosts a custom <c>Windows.UI.Composition.Visual</c> subtree or a compositor-native animated
    /// <c>SpriteVisual</c> directly inside a WPF window's <c>Windows.UI.Composition</c> visual tree
    /// with full WPF backdrop/overlay sandwich interleaving (zero Win32 airspace restrictions).
    /// </summary>
    public class CompositionVisualHost : FrameworkElement, IDisposable
    {
        public static readonly DependencyProperty VisualPointerProperty =
            DependencyProperty.Register(
                nameof(VisualPointer),
                typeof(IntPtr),
                typeof(CompositionVisualHost),
                new FrameworkPropertyMetadata(
                    IntPtr.Zero,
                    FrameworkPropertyMetadataOptions.AffectsRender,
                    OnVisualPointerChanged));

        public static readonly DependencyProperty FallbackColorProperty =
            DependencyProperty.Register(
                nameof(FallbackColor),
                typeof(Color),
                typeof(CompositionVisualHost),
                new FrameworkPropertyMetadata(
                    Color.FromArgb(0xFF, 0x2B, 0x6C, 0xB0),
                    FrameworkPropertyMetadataOptions.AffectsRender,
                    OnFallbackColorChanged));

        public static readonly DependencyProperty IsPromotedHitTestVisibleProperty =
            DependencyProperty.Register(
                nameof(IsPromotedHitTestVisible),
                typeof(bool),
                typeof(CompositionVisualHost),
                new FrameworkPropertyMetadata(
                    true,
                    FrameworkPropertyMetadataOptions.AffectsRender,
                    OnHitTestVisibleChanged));

        private CompositionLayerBitmapSource _layerBitmap;
        private bool _disposed;

        public CompositionVisualHost()
        {
            EnsureLayerBitmap();
        }

        /// <summary>
        /// Gets or sets a native <c>ABI::Windows::UI::Composition::IVisual*</c> created on
        /// <see cref="CompositionInterop.GetCompositorPointer"/>.
        /// </summary>
        public IntPtr VisualPointer
        {
            get => (IntPtr)GetValue(VisualPointerProperty);
            set => SetValue(VisualPointerProperty, value);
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
        /// Gets or sets whether this promoted visual's bounds are marked hit-testable in the
        /// throttled <c>SetWindowRgn</c> region on GPU-flipped <c>AllowsTransparency="True"</c> windows.
        /// </summary>
        public bool IsPromotedHitTestVisible
        {
            get => (bool)GetValue(IsPromotedHitTestVisibleProperty);
            set => SetValue(IsPromotedHitTestVisibleProperty, value);
        }

        /// <summary>
        /// Attaches a custom <c>Windows.UI.Composition</c> <c>IVisual*</c> created on WPF's shared
        /// compositor (<see cref="CompositionInterop.GetCompositorPointer"/>).
        /// </summary>
        public void SetVisual(IntPtr wucVisualPointer)
        {
            VisualPointer = wucVisualPointer;
        }

        /// <summary>
        /// Configures this host to display a compositor-native WUC <c>SpriteVisual</c> filled with
        /// <paramref name="color"/>, optional rounded-rectangle <c>CompositionGeometricClip</c>,
        /// and optional compositor-thread <c>ScalarKeyFrameAnimation</c> pulse.
        /// </summary>
        public void SetSolidColorVisual(Color color, double cornerRadius = 0.0, bool animatePulse = false)
        {
            VerifyAccess();
            if (_disposed)
            {
                return;
            }

            EnsureLayerBitmap();
            FallbackColor = color;
            uint argb = ColorToArgb(color);
            _layerBitmap?.SetSolidColorVisual(argb, (float)Math.Max(0.0, cornerRadius), animatePulse);
            InvalidateVisual();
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

            IntPtr vis = VisualPointer;
            if (vis != IntPtr.Zero)
            {
                _layerBitmap.SetCustomVisual(vis);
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

        private static void OnVisualPointerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CompositionVisualHost host && !host._disposed)
            {
                host.EnsureLayerBitmap();
                host._layerBitmap?.SetCustomVisual((IntPtr)e.NewValue);
            }
        }

        private static void OnFallbackColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CompositionVisualHost host && !host._disposed && host._layerBitmap != null)
            {
                host._layerBitmap.SetFallbackPixels(ColorToArgb((Color)e.NewValue));
            }
        }

        private static void OnHitTestVisibleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CompositionVisualHost host && !host._disposed && host._layerBitmap != null)
            {
                host._layerBitmap.SetHitTestVisible((bool)e.NewValue);
            }
        }
    }
}
