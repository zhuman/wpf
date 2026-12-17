// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using MS.Internal;
using MS.Win32.PresentationCore;

namespace System.Windows.Interop
{
    /// <summary>
    /// Diagnostic counters for the throttled <c>SetWindowRgn</c> hit-test region tracker
    /// used on GPU-flipped <c>AllowsTransparency="True"</c> (<c>WS_EX_NOREDIRECTIONBITMAP</c>) windows.
    /// </summary>
    public readonly struct LayeredRegionStatistics
    {
        internal LayeredRegionStatistics(in UnsafeNativeMethods.MilWuc.NativeLayeredRegionStats native)
        {
            RegionUpdateCount = native.RegionUpdateCount;
            SetWindowRgnCount = native.SetWindowRgnCount;
            SkippedUnchangedCount = native.SkippedUnchangedCount;
            ThrottledFrameCount = native.ThrottledFrameCount;
            LastRectCount = native.LastRectCount;
            MinIntervalMs = native.MinIntervalMs;
            HasCustomRegion = native.HasCustomRegion != 0;
            IsGpuLayeredActive = native.IsGpuLayeredActive != 0;
            LastUpdateDurationMicroseconds = native.LastUpdateDurationUs;
            LastUpdateTickMs = native.LastUpdateTickMs;
        }

        public uint RegionUpdateCount { get; }
        public uint SetWindowRgnCount { get; }
        public uint SkippedUnchangedCount { get; }
        public uint ThrottledFrameCount { get; }
        public uint LastRectCount { get; }
        public uint MinIntervalMs { get; }
        public bool HasCustomRegion { get; }
        public bool IsGpuLayeredActive { get; }
        public uint LastUpdateDurationMicroseconds { get; }
        public ulong LastUpdateTickMs { get; }
    }

    /// <summary>
    /// Diagnostic snapshot of the <c>Windows.UI.Composition</c> Stage 1/2 visual tree for a WPF window.
    /// </summary>
    public readonly struct CompositionWindowDiagnostics
    {
        internal CompositionWindowDiagnostics(in UnsafeNativeMethods.MilWuc.NativeWindowDiagnostics native)
        {
            IsUsingWuc = native.IsUsingWuc != 0;
            IsGpuLayeredActive = native.IsGpuLayeredActive != 0;
            IsLegacyLayeredFallback = native.IsLegacyLayeredFallback != 0;
            PromotedLayerCount = native.PromotedLayerCount;
            PromotedVideoCount = native.PromotedVideoCount;
            IsOverlayAllocated = native.IsOverlayAllocated != 0;
            IsOverlayVisible = native.IsOverlayVisible != 0;
            SandwichSplitCount = native.SandwichSplitCount;
            HasNoRedirectionBitmap = native.HasNoRedirectionBitmap != 0;
            HasOpaqueBackgroundVisual = native.HasOpaqueBackgroundVisual != 0;
        }

        public bool IsUsingWuc { get; }
        public bool IsGpuLayeredActive { get; }
        public bool IsLegacyLayeredFallback { get; }
        public uint PromotedLayerCount { get; }
        public uint PromotedVideoCount { get; }
        public bool IsOverlayAllocated { get; }
        public bool IsOverlayVisible { get; }
        public uint SandwichSplitCount { get; }
        public bool HasNoRedirectionBitmap { get; }
        public bool HasOpaqueBackgroundVisual { get; }
    }

    /// <summary>
    /// Provides interop helpers and diagnostics for WPF's native <c>Windows.UI.Composition</c>
    /// presentation host and GPU-flipped layered window support.
    /// </summary>
    public static class CompositionInterop
    {
        /// <summary>
        /// Gets a value indicating whether top-level non-layered windows are created with
        /// <c>WS_EX_NOREDIRECTIONBITMAP</c> (skipping the unused GDI redirection bitmap and using
        /// an opaque WUC background visual) for this process.
        /// </summary>
        public static bool IsNoRedirectionWindowEnabled =>
            UnsafeNativeMethods.MilWuc.IsNoRedirectionWindowEnabled();

        /// <summary>
        /// Gets a value indicating whether GPU-flipped <c>AllowsTransparency="True"</c> presentation
        /// (<c>WS_EX_NOREDIRECTIONBITMAP</c> + throttled <c>SetWindowRgn</c>) is enabled for this process.
        /// </summary>
        public static bool IsGpuLayeredPresentationEnabled =>
            UnsafeNativeMethods.MilWuc.IsGpuLayeredPresentEnabled();

        /// <summary>
        /// Returns an AddRef'd pointer to WPF's shared <c>ABI::Windows::UI::Composition::ICompositor</c>
        /// (or <see cref="IntPtr.Zero"/> when the D3D12/WUC backend is not active).
        /// Callers are responsible for releasing the returned COM pointer via <see cref="Marshal.Release(IntPtr)"/>.
        /// </summary>
        public static IntPtr GetCompositorPointer()
        {
            int hr = UnsafeNativeMethods.MilWuc.GetCompositor(out IntPtr pCompositor);
            return HRESULT.Succeeded(hr) ? pCompositor : IntPtr.Zero;
        }

        /// <summary>
        /// Queries layered-window <c>SetWindowRgn</c> tracker diagnostics for a WPF window handle.
        /// </summary>
        public static bool TryGetLayeredRegionStatistics(IntPtr hwnd, out LayeredRegionStatistics statistics)
        {
            statistics = default;
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            var native = new UnsafeNativeMethods.MilWuc.NativeLayeredRegionStats
            {
                StructSize = (uint)Marshal.SizeOf<UnsafeNativeMethods.MilWuc.NativeLayeredRegionStats>()
            };

            int hr = UnsafeNativeMethods.MilWuc.GetLayeredRegionStats(hwnd, ref native);
            if (HRESULT.Failed(hr))
            {
                return false;
            }

            statistics = new LayeredRegionStatistics(in native);
            return true;
        }

        /// <summary>
        /// Queries <c>Windows.UI.Composition</c> Stage 1/2 diagnostics (promoted layer count,
        /// promoted video count, lazy sandwich overlay state) for a WPF window handle.
        /// </summary>
        public static bool TryGetWindowDiagnostics(IntPtr hwnd, out CompositionWindowDiagnostics diagnostics)
        {
            diagnostics = default;
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            var native = new UnsafeNativeMethods.MilWuc.NativeWindowDiagnostics
            {
                StructSize = (uint)Marshal.SizeOf<UnsafeNativeMethods.MilWuc.NativeWindowDiagnostics>()
            };

            int hr = UnsafeNativeMethods.MilWuc.GetWindowDiagnostics(hwnd, ref native);
            if (HRESULT.Failed(hr))
            {
                return false;
            }

            diagnostics = new CompositionWindowDiagnostics(in native);
            return true;
        }

        /// <summary>
        /// Synchronously flushes any pending throttled layered hit-test region on the HWND's owning UI thread.
        /// </summary>
        public static bool ApplyPendingLayeredRegion(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            return HRESULT.Succeeded(UnsafeNativeMethods.MilWuc.ApplyPendingLayeredRegion(hwnd));
        }
    }
}
