// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Composition;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;
using MS.Internal;
using MS.Internal.KnownBoxes;
using MS.Win32.PresentationCore;

namespace System.Windows.Interop
{
    /// <summary>
    /// Pixel format of a shared GPU surface (maps 1:1 to DXGI_FORMAT).
    /// </summary>
    public enum GraphicsSurfaceFormat
    {
        B8G8R8A8_UNorm      = 87, // DXGI_FORMAT_B8G8R8A8_UNORM
        B8G8R8A8_UNorm_SRgb = 91, // DXGI_FORMAT_B8G8R8A8_UNORM_SRGB
        R8G8B8A8_UNorm      = 28, // DXGI_FORMAT_R8G8B8A8_UNORM
        R16G16B16A16_Float  = 10, // DXGI_FORMAT_R16G16B16A16_FLOAT (scRGB HDR / WCG)
        R10G10B10A2_UNorm   = 24, // DXGI_FORMAT_R10G10B10A2_UNORM (10-bit SDR / HDR10)
    }

    /// <summary>
    /// Alpha interpretation of a shared GPU surface.
    /// </summary>
    public enum GraphicsSurfaceAlphaMode
    {
        Premultiplied = 0, // Standard WPF premultiplied alpha
        Ignore        = 1, // Opaque surface (alpha treated as 1.0)
        Straight      = 2, // Non-premultiplied alpha (GPU premultiplied on present)
    }

    /// <summary>
    /// Buffering and presentation strategy for a GraphicsSurfaceImage flip chain.
    /// </summary>
    public enum GraphicsSurfacePresentMode
    {
        /// <summary>
        /// Multi-surface flip chain (2..N surfaces). WPF samples the presented surface directly
        /// (zero extra GPU copy) and retains it as the active front buffer until superseded by
        /// a newer Present AND WPF's GPU has finished sampling it (signaled on ReleaseFence).
        /// </summary>
        FlipChainZeroCopy = 0,

        /// <summary>
        /// Copy-on-present. WPF copies the specified dirty rectangles (or full surface if none
        /// specified) into an internal front buffer using GPU CopySubresourceRegion (or MSAA
        /// ResolveSubresource) and signals ReleaseFence once the copy completes.
        /// </summary>
        CopyDirtyRects = 1,
    }

    /// <summary>
    /// Immutable description of a shared texture registered into a GraphicsSurfaceImage flip chain.
    /// </summary>
    public readonly struct GraphicsSurfaceDescriptor
    {
        public int PixelWidth { get; init; }
        public int PixelHeight { get; init; }
        public GraphicsSurfaceFormat Format { get; init; }
        public GraphicsSurfaceAlphaMode AlphaMode { get; init; }

        /// <summary>
        /// MSAA sample count (1 = non-MSAA; 2/4/8 = MSAA, auto-resolved on the GPU).
        /// A value of 0 is treated as 1.
        /// </summary>
        public int SampleCount { get; init; }

        /// <summary>Horizontal DPI. A value of 0 is treated as 96.0.</summary>
        public double DpiX { get; init; }

        /// <summary>Vertical DPI. A value of 0 is treated as 96.0.</summary>
        public double DpiY { get; init; }
    }

    /// <summary>
    /// Opaque handle representing a registered surface slot in a GraphicsSurfaceImage flip chain.
    /// </summary>
    public sealed class GraphicsSurfaceSlot : IDisposable
    {
        private GraphicsSurfaceImage _owner;
        private bool _isDisposed;

        internal GraphicsSurfaceSlot(
            GraphicsSurfaceImage owner,
            uint slotId,
            int slotIndex,
            GraphicsSurfaceDescriptor descriptor,
            bool usesInternalCopy)
        {
            _owner = owner;
            SlotId = slotId;
            SlotIndex = slotIndex;
            Descriptor = descriptor;
            UsesInternalCopy = usesInternalCopy;
        }

        internal uint SlotId { get; }
        internal bool UsesInternalCopy { get; }

        public int SlotIndex { get; }
        public GraphicsSurfaceDescriptor Descriptor { get; }
        public bool IsDisposed => _isDisposed;

        /// <summary>
        /// The ReleaseFence value WPF will signal on the GPU once it is done reading from this slot.
        /// A value of 0 means the slot has never been presented; ulong.MaxValue means the slot is
        /// currently held active as WPF's zero-copy front buffer and has not yet been superseded.
        /// </summary>
        public ulong LastReleaseFenceValue { get; internal set; }

        internal void MarkDisposed()
        {
            _isDisposed = true;
            _owner = null;
        }

        public void Dispose()
        {
            GraphicsSurfaceImage owner = _owner;
            if (!_isDisposed && owner != null)
            {
                owner.UnregisterSurface(this);
            }
        }
    }

    /// <summary>
    /// Event arguments raised when WPF's active graphics adapter changes and the producer
    /// should recreate its shared surfaces on the new adapter LUID.
    /// </summary>
    public sealed class GraphicsAdapterChangedEventArgs : EventArgs
    {
        public GraphicsAdapterChangedEventArgs(
            long previousAdapterLuid,
            long newAdapterLuid,
            bool isSoftwareAdapter)
        {
            PreviousAdapterLuid = previousAdapterLuid;
            NewAdapterLuid = newAdapterLuid;
            IsSoftwareAdapter = isSoftwareAdapter;
        }

        public long PreviousAdapterLuid { get; }
        public long NewAdapterLuid { get; }
        public bool IsSoftwareAdapter { get; }
    }

    /// <summary>
    /// Modern GPU surface-sharing ImageSource supporting multi-surface flip chaining and
    /// bidirectional GPU fence synchronization for D3D12, D3D11, and Vulkan producers.
    /// </summary>
    public sealed class GraphicsSurfaceImage : ImageSource, IDisposable, IAppDomainShutdownListener
    {
        private sealed class SafeGraphicsNtHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            [DllImport(MS.Win32.ExternDll.Kernel32, ExactSpelling = true, SetLastError = true)]
            private static extern bool CloseHandle(IntPtr hObject);

            internal SafeGraphicsNtHandle(IntPtr ntHandle) : base(ownsHandle: true)
            {
                SetHandle(ntHandle);
            }

            protected override bool ReleaseHandle()
            {
                return CloseHandle(handle);
            }
        }

        private sealed class DispatcherShutdownTracker
        {
            private readonly Dispatcher _dispatcher;
            private readonly object _gate = new object();
            private readonly List<WeakReference<GraphicsSurfaceImage>> _images = new List<WeakReference<GraphicsSurfaceImage>>();
            private bool _shutdownStarted;
            private int _addsSinceCompaction;

            internal DispatcherShutdownTracker(Dispatcher dispatcher)
            {
                _dispatcher = dispatcher;
                dispatcher.ShutdownStarted += OnShutdownStarted;
            }

            internal void Register(GraphicsSurfaceImage image)
            {
                if (_dispatcher.HasShutdownStarted)
                {
                    image.OpenHatchesForShutdown();
                    return;
                }

                bool alreadyShuttingDown = false;
                lock (_gate)
                {
                    if (_shutdownStarted)
                    {
                        alreadyShuttingDown = true;
                    }
                    else
                    {
                        if (++_addsSinceCompaction >= 16)
                        {
                            _addsSinceCompaction = 0;
                            for (int i = _images.Count - 1; i >= 0; i--)
                            {
                                if (!_images[i].TryGetTarget(out _))
                                {
                                    _images.RemoveAt(i);
                                }
                            }
                        }

                        _images.Add(new WeakReference<GraphicsSurfaceImage>(image));
                    }
                }

                if (alreadyShuttingDown)
                {
                    image.OpenHatchesForShutdown();
                }
            }

            private void OnShutdownStarted(object sender, EventArgs e)
            {
                if (sender is Dispatcher dispatcher)
                {
                    dispatcher.ShutdownStarted -= OnShutdownStarted;
                }

                List<GraphicsSurfaceImage> liveImages = null;
                lock (_gate)
                {
                    _shutdownStarted = true;
                    if (_images.Count > 0)
                    {
                        liveImages = new List<GraphicsSurfaceImage>(_images.Count);
                        for (int i = 0; i < _images.Count; i++)
                        {
                            if (_images[i].TryGetTarget(out GraphicsSurfaceImage img))
                            {
                                liveImages.Add(img);
                            }
                        }
                        _images.Clear();
                    }
                }

                if (liveImages != null)
                {
                    // Open native hatches on every image first so an exception in a user
                    // IsFrontBufferAvailableChanged handler cannot prevent remaining images
                    // from unblocking WPF's shared D3D12 command queue.
                    for (int i = 0; i < liveImages.Count; i++)
                    {
                        liveImages[i].OpenNativeHatchesForShutdown();
                    }

                    for (int i = 0; i < liveImages.Count; i++)
                    {
                        liveImages[i].NotifyFrontBufferUnavailableForShutdown();
                    }
                }
            }
        }

        private static readonly ConditionalWeakTable<Dispatcher, DispatcherShutdownTracker> s_dispatcherTrackers =
            new ConditionalWeakTable<Dispatcher, DispatcherShutdownTracker>();

        private struct PendingDuceAction
        {
            public bool IsUnregister;
            public uint SlotId;
            public uint PrevSlotId;
            public ulong ProducerFenceValue;
            public ulong ReleaseFenceValue;
            public ulong PresentSequence;
            public Int32Rect[] DirtyRects;
        }

        static GraphicsSurfaceImage()
        {
            IsFrontBufferAvailablePropertyKey =
                DependencyProperty.RegisterReadOnly(
                    nameof(IsFrontBufferAvailable),
                    typeof(bool),
                    typeof(GraphicsSurfaceImage),
                    new UIPropertyMetadata(
                        BooleanBoxes.TrueBox,
                        new PropertyChangedCallback(IsFrontBufferAvailablePropertyChanged)));

            IsFrontBufferAvailableProperty = IsFrontBufferAvailablePropertyKey.DependencyProperty;
        }

        public GraphicsSurfaceImage(
            GraphicsSurfacePresentMode presentMode = GraphicsSurfacePresentMode.FlipChainZeroCopy,
            bool enableSoftwareFallback = false)
        {
            if (presentMode != GraphicsSurfacePresentMode.FlipChainZeroCopy &&
                presentMode != GraphicsSurfacePresentMode.CopyDirtyRects)
            {
                throw new ArgumentOutOfRangeException(nameof(presentMode));
            }

            _presentMode = presentMode;
            _enableSoftwareFallback = enableSoftwareFallback;
            _dpiX = 96.0;
            _dpiY = 96.0;
            _version = 1;

            _availableCallback = OnNativeFrontBufferAvailable;
            _adapterChangedCallback = OnNativeAdapterChanged;

            HRESULT.Check(UnsafeNativeMethods.GraphicsSurfaceImageNative.Create(
                _dpiX,
                _dpiY,
                _version,
                _availableCallback,
                _adapterChangedCallback,
                _enableSoftwareFallback,
                out _pSharedSurfaceSet));

            RefreshAdapterInfo();

            _listener = new WeakReference<IAppDomainShutdownListener>(this);
            AppDomainShutdownMonitor.Add(_listener);

            Dispatcher dispatcher = Dispatcher;
            if (dispatcher != null)
            {
                s_dispatcherTrackers
                    .GetValue(dispatcher, static d => new DispatcherShutdownTracker(d))
                    .Register(this);
            }
        }

        ~GraphicsSurfaceImage()
        {
            SafeMILHandle handle = _pSharedSurfaceSet;
            if (handle != null && !handle.IsInvalid && !handle.IsClosed)
            {
                UnsafeNativeMethods.GraphicsSurfaceImageNative.OpenHatches(handle);
                UnsafeNativeMethods.GraphicsSurfaceImageNative.Detach(handle);
            }

            if (_listener != null)
            {
                AppDomainShutdownMonitor.Remove(_listener);
            }
        }

        public static readonly DependencyProperty IsFrontBufferAvailableProperty;

        public GraphicsSurfacePresentMode PresentMode
        {
            get
            {
                ReadPreamble();
                return _presentMode;
            }
        }

        public long AdapterLuid
        {
            get
            {
                ReadPreamble();
                RefreshAdapterInfo();
                return _adapterLuid;
            }
        }

        public bool IsSoftwareAdapter
        {
            get
            {
                ReadPreamble();
                RefreshAdapterInfo();
                return _isSoftwareAdapter;
            }
        }

        public bool IsFrontBufferAvailable
        {
            get
            {
                return (bool)GetValue(IsFrontBufferAvailableProperty);
            }
        }

        public event EventHandler<GraphicsAdapterChangedEventArgs> AdapterChanged
        {
            add
            {
                WritePreamble();
                if (value != null)
                {
                    _adapterChangedHandlers += value;
                }
            }
            remove
            {
                WritePreamble();
                if (value != null)
                {
                    _adapterChangedHandlers -= value;
                }
            }
        }

        public event DependencyPropertyChangedEventHandler IsFrontBufferAvailableChanged
        {
            add
            {
                WritePreamble();
                if (value != null)
                {
                    _isFrontBufferAvailableChangedHandlers += value;
                }
            }
            remove
            {
                WritePreamble();
                if (value != null)
                {
                    _isFrontBufferAvailableChangedHandlers -= value;
                }
            }
        }

        public int PixelWidth
        {
            get
            {
                ReadPreamble();
                return _pixelWidth;
            }
        }

        public int PixelHeight
        {
            get
            {
                ReadPreamble();
                return _pixelHeight;
            }
        }

        public override double Width
        {
            get
            {
                ReadPreamble();
                return PixelsToDIPs(_dpiX, _pixelWidth);
            }
        }

        public override double Height
        {
            get
            {
                ReadPreamble();
                return PixelsToDIPs(_dpiY, _pixelHeight);
            }
        }

        public override ImageMetadata Metadata
        {
            get
            {
                ReadPreamble();
                return null;
            }
        }

        public void SetProducerFenceHandle(SafeHandle fenceNtHandle)
        {
            WritePreamble();
            ThrowIfDisposed();

            if (fenceNtHandle == null)
            {
                throw new ArgumentNullException(nameof(fenceNtHandle));
            }
            if (fenceNtHandle.IsInvalid || fenceNtHandle.IsClosed)
            {
                throw new ArgumentException("Fence handle is invalid or closed.", nameof(fenceNtHandle));
            }

            bool addedRef = false;
            try
            {
                fenceNtHandle.DangerousAddRef(ref addedRef);
                HRESULT.Check(UnsafeNativeMethods.GraphicsSurfaceImageNative.SetProducerFenceHandle(
                    _pSharedSurfaceSet,
                    fenceNtHandle.DangerousGetHandle(),
                    _presentSequence));
            }
            finally
            {
                if (addedRef)
                {
                    fenceNtHandle.DangerousRelease();
                }
            }
        }

        public SafeHandle DuplicateReleaseFenceHandle()
        {
            ReadPreamble();
            ThrowIfDisposed();

            HRESULT.Check(UnsafeNativeMethods.GraphicsSurfaceImageNative.DuplicateReleaseFenceHandle(
                _pSharedSurfaceSet,
                out IntPtr ntHandle));

            return new SafeGraphicsNtHandle(ntHandle);
        }

        public GraphicsSurfaceSlot RegisterSurfaceHandle(
            SafeHandle textureNtHandle,
            in GraphicsSurfaceDescriptor descriptor)
        {
            WritePreamble();
            ThrowIfDisposed();

            if (textureNtHandle == null)
            {
                throw new ArgumentNullException(nameof(textureNtHandle));
            }
            if (textureNtHandle.IsInvalid || textureNtHandle.IsClosed)
            {
                throw new ArgumentException("Texture handle is invalid or closed.", nameof(textureNtHandle));
            }

            GraphicsSurfaceDescriptor normalized = ValidateAndNormalizeDescriptor(in descriptor);
            uint slotId = ++_nextSlotId;

            UnsafeNativeMethods.GraphicsSurfaceImageNative.NativeSurfaceDescriptor nativeDesc = new()
            {
                Width = (uint)normalized.PixelWidth,
                Height = (uint)normalized.PixelHeight,
                DxgiFormat = (uint)normalized.Format,
                AlphaMode = (uint)normalized.AlphaMode,
                SampleCount = (uint)normalized.SampleCount,
                PresentMode = (uint)_presentMode,
                DpiX = normalized.DpiX,
                DpiY = normalized.DpiY,
            };

            bool addedRef = false;
            try
            {
                textureNtHandle.DangerousAddRef(ref addedRef);
                HRESULT.Check(UnsafeNativeMethods.GraphicsSurfaceImageNative.RegisterSurfaceHandle(
                    _pSharedSurfaceSet,
                    slotId,
                    textureNtHandle.DangerousGetHandle(),
                    ref nativeDesc));
            }
            finally
            {
                if (addedRef)
                {
                    textureNtHandle.DangerousRelease();
                }
            }

            return TrackRegisteredSlot(slotId, normalized);
        }

        public GraphicsSurfaceSlot RegisterDirect3D12Resource(
            IntPtr d3d12Resource,
            in GraphicsSurfaceDescriptor descriptor)
        {
            WritePreamble();
            ThrowIfDisposed();

            if (d3d12Resource == IntPtr.Zero)
            {
                throw new ArgumentException("D3D12 resource pointer cannot be IntPtr.Zero.", nameof(d3d12Resource));
            }

            GraphicsSurfaceDescriptor normalized = ValidateAndNormalizeDescriptor(in descriptor);
            uint slotId = ++_nextSlotId;

            UnsafeNativeMethods.GraphicsSurfaceImageNative.NativeSurfaceDescriptor nativeDesc = new()
            {
                Width = (uint)normalized.PixelWidth,
                Height = (uint)normalized.PixelHeight,
                DxgiFormat = (uint)normalized.Format,
                AlphaMode = (uint)normalized.AlphaMode,
                SampleCount = (uint)normalized.SampleCount,
                PresentMode = (uint)_presentMode,
                DpiX = normalized.DpiX,
                DpiY = normalized.DpiY,
            };

            HRESULT.Check(UnsafeNativeMethods.GraphicsSurfaceImageNative.RegisterDirect3D12Resource(
                _pSharedSurfaceSet,
                slotId,
                d3d12Resource,
                ref nativeDesc));

            return TrackRegisteredSlot(slotId, normalized);
        }

        public void UnregisterSurface(GraphicsSurfaceSlot slot)
        {
            WritePreamble();

            if (slot == null)
            {
                throw new ArgumentNullException(nameof(slot));
            }

            if (slot.IsDisposed)
            {
                return;
            }

            if (!_slotsById.Remove(slot.SlotId))
            {
                throw new ArgumentException("The specified slot does not belong to this GraphicsSurfaceImage.", nameof(slot));
            }

            _slots.Remove(slot);

            ulong releaseFenceValue = slot.LastReleaseFenceValue;
            if (ReferenceEquals(_activeZeroCopySlot, slot))
            {
                releaseFenceValue = ++_nextReleaseFenceValue;
                slot.LastReleaseFenceValue = releaseFenceValue;
                _activeZeroCopySlot = null;
            }
            else if (releaseFenceValue == ulong.MaxValue)
            {
                releaseFenceValue = ++_nextReleaseFenceValue;
                slot.LastReleaseFenceValue = releaseFenceValue;
            }

            slot.MarkDisposed();

            if (!_isDisposed && _pSharedSurfaceSet != null && !_pSharedSurfaceSet.IsInvalid)
            {
                if (_duceResource.GetChannelCount() == 0)
                {
                    // Not attached to any composition channel: flush queued presents first so FIFO
                    // ordering is preserved, then unregister directly so ReleaseFence signals immediately.
                    if (_pendingActions.Count > 0)
                    {
                        FlushDetachedPendingActionsImmediate();
                    }

                    UnsafeNativeMethods.GraphicsSurfaceImageNative.UnregisterSurfaceDirect(
                        _pSharedSurfaceSet,
                        slot.SlotId,
                        releaseFenceValue);
                }
                else
                {
                    _pendingActions.Add(new PendingDuceAction
                    {
                        IsUnregister = true,
                        SlotId = slot.SlotId,
                        ReleaseFenceValue = releaseFenceValue,
                    });
                    ScheduleCompositionUpdate(layoutChanged: false);
                }
            }
        }

        public ulong Present(
            GraphicsSurfaceSlot slot,
            ulong producerFenceValue,
            ReadOnlySpan<Int32Rect> dirtyRects = default)
        {
            WritePreamble();
            ThrowIfDisposed();

            if (slot == null)
            {
                throw new ArgumentNullException(nameof(slot));
            }
            if (slot.IsDisposed || !_slotsById.ContainsKey(slot.SlotId))
            {
                throw new ArgumentException("The specified slot is disposed or does not belong to this GraphicsSurfaceImage.", nameof(slot));
            }

            if (_hatchesOpen || (Dispatcher != null && Dispatcher.HasShutdownStarted))
            {
                return 0;
            }

            GraphicsSurfaceDescriptor desc = slot.Descriptor;

            Int32Rect[] rectsCopy = null;
            if (!dirtyRects.IsEmpty)
            {
                int validCount = 0;
                for (int i = 0; i < dirtyRects.Length; i++)
                {
                    dirtyRects[i].ValidateForDirtyRect(nameof(dirtyRects), desc.PixelWidth, desc.PixelHeight);
                    if (dirtyRects[i].HasArea)
                    {
                        validCount++;
                    }
                }

                if (validCount > 0)
                {
                    rectsCopy = new Int32Rect[validCount];
                    int dst = 0;
                    for (int i = 0; i < dirtyRects.Length; i++)
                    {
                        if (dirtyRects[i].HasArea)
                        {
                            rectsCopy[dst++] = dirtyRects[i];
                        }
                    }
                }
            }

            uint prevSlotId = 0;
            ulong releaseFenceToSignal;

            if (slot.UsesInternalCopy)
            {
                // CopyDirtyRects / MSAA / Straight-alpha: WPF copies/resolves immediately during
                // ProcessPresent and signals ReleaseFence right after the copy completes.
                releaseFenceToSignal = ++_nextReleaseFenceValue;

                if (_activeZeroCopySlot != null)
                {
                    prevSlotId = _activeZeroCopySlot.SlotId;
                    _activeZeroCopySlot.LastReleaseFenceValue = releaseFenceToSignal;
                    _activeZeroCopySlot = null;
                }

                slot.LastReleaseFenceValue = releaseFenceToSignal;
            }
            else
            {
                // FlipChainZeroCopy: slot becomes WPF's pinned active front buffer until superseded.
                // Assign a finite monotonic ReleaseFence value to the previously active slot.
                if (_activeZeroCopySlot != null)
                {
                    prevSlotId = _activeZeroCopySlot.SlotId;
                    releaseFenceToSignal = ++_nextReleaseFenceValue;
                    _activeZeroCopySlot.LastReleaseFenceValue = releaseFenceToSignal;
                }
                else
                {
                    releaseFenceToSignal = 0;
                }

                slot.LastReleaseFenceValue = ulong.MaxValue;
                _activeZeroCopySlot = slot;
            }

            ulong presentSeq = ++_presentSequence;

            // Coalesce unsent Present actions if caller pumps Present() while detached from any channel.
            if (_duceResource.GetChannelCount() == 0 && _pendingActions.Count >= 16)
            {
                CoalesceDetachedPendingPresents();
            }

            _pendingActions.Add(new PendingDuceAction
            {
                IsUnregister = false,
                SlotId = slot.SlotId,
                PrevSlotId = prevSlotId,
                ProducerFenceValue = producerFenceValue,
                ReleaseFenceValue = releaseFenceToSignal,
                PresentSequence = presentSeq,
                DirtyRects = rectsCopy,
            });

            bool layoutChanged =
                _pixelWidth != desc.PixelWidth ||
                _pixelHeight != desc.PixelHeight ||
                !DoubleUtil.AreClose(_dpiX, desc.DpiX) ||
                !DoubleUtil.AreClose(_dpiY, desc.DpiY) ||
                !_hasPresentedOnce;

            _pixelWidth = desc.PixelWidth;
            _pixelHeight = desc.PixelHeight;
            _dpiX = desc.DpiX;
            _dpiY = desc.DpiY;
            _hasPresentedOnce = true;

            ScheduleCompositionUpdate(layoutChanged);

            return releaseFenceToSignal;
        }

        public GraphicsSurfaceSlot TryAcquireAvailableSlot()
        {
            ReadPreamble();
            if (_isDisposed || _slots.Count == 0)
            {
                return null;
            }

            ulong completed = GetCompletedReleaseFenceValue();
            int count = _slots.Count;

            for (int i = 0; i < count; i++)
            {
                int idx = (_acquireCursor + i) % count;
                GraphicsSurfaceSlot candidate = _slots[idx];
                if (!candidate.IsDisposed && candidate.LastReleaseFenceValue <= completed)
                {
                    _acquireCursor = (idx + 1) % count;
                    return candidate;
                }
            }

            return null;
        }

        public ulong GetCompletedReleaseFenceValue()
        {
            ReadPreamble();
            if (_isDisposed || _pSharedSurfaceSet == null || _pSharedSurfaceSet.IsInvalid)
            {
                return 0;
            }

            return UnsafeNativeMethods.GraphicsSurfaceImageNative.GetCompletedReleaseFenceValue(_pSharedSurfaceSet);
        }

        public BitmapSource CopyBackBuffer()
        {
            ReadPreamble();
            if (_isDisposed || _pSharedSurfaceSet == null || _pSharedSurfaceSet.IsInvalid)
            {
                return null;
            }

            // If detached from any DUCE channel, apply pending Present/Unregister commands directly
            // so offscreen Present() -> CopyBackBuffer() works without requiring a live Window.
            if (_duceResource.GetChannelCount() == 0 && _pendingActions.Count > 0)
            {
                FlushDetachedPendingActionsImmediate();
            }

            if (HRESULT.Succeeded(UnsafeNativeMethods.GraphicsSurfaceImageNative.GetAsSoftwareBitmap(
                _pSharedSurfaceSet,
                out BitmapSourceSafeMILHandle wicSource)) &&
                wicSource != null &&
                !wicSource.IsInvalid)
            {
                return new CachedBitmap(wicSource);
            }

            return null;
        }

        private unsafe void FlushDetachedPendingActionsImmediate()
        {
            for (int i = 0; i < _pendingActions.Count; i++)
            {
                PendingDuceAction action = _pendingActions[i];
                if (action.IsUnregister)
                {
                    UnsafeNativeMethods.GraphicsSurfaceImageNative.UnregisterSurfaceDirect(
                        _pSharedSurfaceSet,
                        action.SlotId,
                        action.ReleaseFenceValue);
                }
                else
                {
                    int rectCount = action.DirtyRects != null ? action.DirtyRects.Length : 0;
                    if (rectCount == 0)
                    {
                        UnsafeNativeMethods.GraphicsSurfaceImageNative.PresentImmediate(
                            _pSharedSurfaceSet,
                            action.SlotId,
                            action.PrevSlotId,
                            action.ProducerFenceValue,
                            action.ReleaseFenceValue,
                            action.PresentSequence,
                            null,
                            0);
                    }
                    else
                    {
                        MS.Win32.NativeMethods.RECT[] nativeRects = new MS.Win32.NativeMethods.RECT[rectCount];
                        for (int r = 0; r < rectCount; r++)
                        {
                            Int32Rect rc = action.DirtyRects[r];
                            nativeRects[r] = new MS.Win32.NativeMethods.RECT(
                                rc.X,
                                rc.Y,
                                rc.X + rc.Width,
                                rc.Y + rc.Height);
                        }

                        fixed (MS.Win32.NativeMethods.RECT* pRects = nativeRects)
                        {
                            UnsafeNativeMethods.GraphicsSurfaceImageNative.PresentImmediate(
                                _pSharedSurfaceSet,
                                action.SlotId,
                                action.PrevSlotId,
                                action.ProducerFenceValue,
                                action.ReleaseFenceValue,
                                action.PresentSequence,
                                pRects,
                                (uint)rectCount);
                        }
                    }
                }
            }

            _pendingActions.Clear();
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            VerifyAccess();
            _isDisposed = true;

            for (int i = 0; i < _slots.Count; i++)
            {
                _slots[i].MarkDisposed();
            }
            _slots.Clear();
            _slotsById.Clear();
            _pendingActions.Clear();
            _activeZeroCopySlot = null;

            bool dispatcherShuttingDown = Dispatcher == null || Dispatcher.HasShutdownStarted || _hatchesOpen;

            try
            {
                // If this image is bound to the async composition channel, unbind the native
                // CMilGraphicsSurfaceImageDuce pointer and wait for the composition thread to
                // finish any in-flight frame before Detach() calls ReleaseWrappedResources()
                // and drops D3D11/D3D12 COM references.
                if (_duceResource.GetChannelCount() > 0 && !dispatcherShuttingDown)
                {
                    _boundAsyncChannel = false;
                    MediaContext mediaContext = MediaContext.From(Dispatcher);
                    DUCE.Channel channel = mediaContext.Channel;
                    if (channel != null && _duceResource.IsOnChannel(channel))
                    {
                        unsafe
                        {
                            DUCE.MILCMD_GRAPHICSSURFACEIMAGE unbindCmd;
                            unbindCmd.Type = MILCMD.MilCmdGraphicsSurfaceImage;
                            unbindCmd.Handle = _duceResource.GetHandle(channel);
                            unbindCmd.pSharedSurfaceSet = 0;

                            channel.SendCommand(
                                (byte*)&unbindCmd,
                                sizeof(DUCE.MILCMD_GRAPHICSSURFACEIMAGE),
                                sendInSeparateBatch: false);
                        }

                        mediaContext.SyncFlushChannel();
                    }
                }
            }
            finally
            {
                SafeMILHandle handle = _pSharedSurfaceSet;
                _pSharedSurfaceSet = null;
                if (handle != null && !handle.IsInvalid && !handle.IsClosed)
                {
                    if (dispatcherShuttingDown)
                    {
                        UnsafeNativeMethods.GraphicsSurfaceImageNative.OpenHatches(handle);
                    }
                    UnsafeNativeMethods.GraphicsSurfaceImageNative.Detach(handle);
                    handle.Dispose();
                }

                if (_listener != null)
                {
                    AppDomainShutdownMonitor.Remove(_listener);
                    _listener = null;
                }

                GC.SuppressFinalize(this);
            }
        }

        internal IntPtr GetNativeDevicePointer()
        {
            ReadPreamble();
            ThrowIfDisposed();

            HRESULT.Check(UnsafeNativeMethods.GraphicsSurfaceImageNative.GetNativeDevice(
                _pSharedSurfaceSet,
                out IntPtr devicePtr));
            return devicePtr;
        }

        protected override Freezable CreateInstanceCore()
        {
            return new GraphicsSurfaceImage(_presentMode, _enableSoftwareFallback);
        }

        protected override bool FreezeCore(bool isChecking)
        {
            return false;
        }

        protected override void CloneCore(Freezable sourceFreezable)
        {
            base.CloneCore(sourceFreezable);
            CloneCommon(sourceFreezable);
        }

        protected override void CloneCurrentValueCore(Freezable sourceFreezable)
        {
            base.CloneCurrentValueCore(sourceFreezable);
            CloneCommon(sourceFreezable);
        }

        protected override void GetAsFrozenCore(Freezable sourceFreezable)
        {
            base.GetAsFrozenCore(sourceFreezable);
            CloneCommon(sourceFreezable);
        }

        protected override void GetCurrentValueAsFrozenCore(Freezable sourceFreezable)
        {
            base.GetCurrentValueAsFrozenCore(sourceFreezable);
            CloneCommon(sourceFreezable);
        }

        private void CloneCommon(Freezable sourceFreezable)
        {
            GraphicsSurfaceImage source = (GraphicsSurfaceImage)sourceFreezable;
            _dpiX = source._dpiX;
            _dpiY = source._dpiY;
            _pixelWidth = source._pixelWidth;
            _pixelHeight = source._pixelHeight;
        }

        private GraphicsSurfaceSlot TrackRegisteredSlot(uint slotId, GraphicsSurfaceDescriptor normalized)
        {
            bool usesInternalCopy =
                _presentMode == GraphicsSurfacePresentMode.CopyDirtyRects ||
                normalized.SampleCount > 1 ||
                normalized.AlphaMode == GraphicsSurfaceAlphaMode.Straight;

            int slotIndex = _nextSlotIndex++;
            var slot = new GraphicsSurfaceSlot(this, slotId, slotIndex, normalized, usesInternalCopy);
            _slots.Add(slot);
            _slotsById[slotId] = slot;

            // Initialize natural layout size from the first registered surface if none has been presented yet.
            if (!_hasPresentedOnce && _pixelWidth == 0 && _pixelHeight == 0)
            {
                _pixelWidth = normalized.PixelWidth;
                _pixelHeight = normalized.PixelHeight;
                _dpiX = normalized.DpiX;
                _dpiY = normalized.DpiY;
                WritePostscript();
            }

            return slot;
        }

        private static GraphicsSurfaceDescriptor ValidateAndNormalizeDescriptor(in GraphicsSurfaceDescriptor descriptor)
        {
            if (descriptor.PixelWidth <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(descriptor), "PixelWidth must be greater than zero.");
            }
            if (descriptor.PixelHeight <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(descriptor), "PixelHeight must be greater than zero.");
            }

            switch (descriptor.Format)
            {
                case GraphicsSurfaceFormat.B8G8R8A8_UNorm:
                case GraphicsSurfaceFormat.B8G8R8A8_UNorm_SRgb:
                case GraphicsSurfaceFormat.R8G8B8A8_UNorm:
                case GraphicsSurfaceFormat.R16G16B16A16_Float:
                case GraphicsSurfaceFormat.R10G10B10A2_UNorm:
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(descriptor), "Unsupported GraphicsSurfaceFormat.");
            }

            switch (descriptor.AlphaMode)
            {
                case GraphicsSurfaceAlphaMode.Premultiplied:
                case GraphicsSurfaceAlphaMode.Ignore:
                case GraphicsSurfaceAlphaMode.Straight:
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(descriptor), "Unsupported GraphicsSurfaceAlphaMode.");
            }

            int sampleCount = descriptor.SampleCount == 0 ? 1 : descriptor.SampleCount;
            if (sampleCount != 1 && sampleCount != 2 && sampleCount != 4 && sampleCount != 8)
            {
                throw new ArgumentOutOfRangeException(nameof(descriptor), "SampleCount must be 1, 2, 4, or 8.");
            }

            double dpiX = descriptor.DpiX == 0.0 ? 96.0 : descriptor.DpiX;
            double dpiY = descriptor.DpiY == 0.0 ? 96.0 : descriptor.DpiY;
            if (dpiX < 0.0 || double.IsNaN(dpiX) || double.IsInfinity(dpiX))
            {
                throw new ArgumentOutOfRangeException(nameof(descriptor), "DpiX must be a finite positive number.");
            }
            if (dpiY < 0.0 || double.IsNaN(dpiY) || double.IsInfinity(dpiY))
            {
                throw new ArgumentOutOfRangeException(nameof(descriptor), "DpiY must be a finite positive number.");
            }

            return new GraphicsSurfaceDescriptor
            {
                PixelWidth = descriptor.PixelWidth,
                PixelHeight = descriptor.PixelHeight,
                Format = descriptor.Format,
                AlphaMode = descriptor.AlphaMode,
                SampleCount = sampleCount,
                DpiX = dpiX,
                DpiY = dpiY,
            };
        }

        private void CoalesceDetachedPendingPresents()
        {
            // Keep unregister actions intact and collapse earlier Present actions into the latest one
            // while preserving the highest ReleaseFenceValue so no superseded slot ever deadlocks.
            ulong maxRelease = 0;
            int lastPresentIndex = -1;
            for (int i = 0; i < _pendingActions.Count; i++)
            {
                if (!_pendingActions[i].IsUnregister)
                {
                    if (_pendingActions[i].ReleaseFenceValue > maxRelease)
                    {
                        maxRelease = _pendingActions[i].ReleaseFenceValue;
                    }
                    lastPresentIndex = i;
                }
            }

            if (lastPresentIndex < 0)
            {
                return;
            }

            var compacted = new List<PendingDuceAction>(4);
            for (int i = 0; i < _pendingActions.Count; i++)
            {
                if (_pendingActions[i].IsUnregister)
                {
                    compacted.Add(_pendingActions[i]);
                }
                else if (i == lastPresentIndex)
                {
                    PendingDuceAction latest = _pendingActions[i];
                    if (maxRelease > latest.ReleaseFenceValue)
                    {
                        latest.ReleaseFenceValue = maxRelease;
                    }
                    compacted.Add(latest);
                }
            }

            _pendingActions.Clear();
            _pendingActions.AddRange(compacted);
        }

        private void ScheduleCompositionUpdate(bool layoutChanged)
        {
            if (layoutChanged)
            {
                WritePostscript();
            }

            RegisterForAsyncUpdateResource();
            if (Dispatcher != null)
            {
                MediaContext mediaContext = MediaContext.From(Dispatcher);
                if (!_duceResource.GetHandle(mediaContext.Channel).IsNull)
                {
                    mediaContext.PostRender();
                }
            }
        }

        private void RefreshAdapterInfo()
        {
            if (!_isDisposed && _pSharedSurfaceSet != null && !_pSharedSurfaceSet.IsInvalid)
            {
                if (HRESULT.Succeeded(UnsafeNativeMethods.GraphicsSurfaceImageNative.GetAdapterInfo(
                    _pSharedSurfaceSet,
                    out long luid,
                    out bool isSoftware,
                    out _)))
                {
                    _adapterLuid = luid;
                    _isSoftwareAdapter = isSoftware;
                }
            }
        }

        private void ThrowIfDisposed()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(GraphicsSurfaceImage));
            }
        }

        // NOTE: Called from the composition thread! Marshal to UI Dispatcher.
        private void OnNativeFrontBufferAvailable(bool isAvailable, uint version)
        {
            Dispatcher dispatcher = Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted)
            {
                dispatcher.BeginInvoke(
                    DispatcherPriority.Normal,
                    new DispatcherOperationCallback(ApplyFrontBufferAvailable),
                    (isAvailable, version));
            }
        }

        private object ApplyFrontBufferAvailable(object state)
        {
            (bool isAvailable, uint version) = ((bool, uint))state;
            if (!_isDisposed && _version == version)
            {
                SetValue(IsFrontBufferAvailablePropertyKey, BooleanBoxes.Box(isAvailable));
            }
            return null;
        }

        // NOTE: Called from the composition thread! Marshal to UI Dispatcher.
        private void OnNativeAdapterChanged(long oldLuid, long newLuid, bool isSoftware)
        {
            Dispatcher dispatcher = Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted)
            {
                dispatcher.BeginInvoke(
                    DispatcherPriority.Normal,
                    new DispatcherOperationCallback(ApplyAdapterChanged),
                    (oldLuid, newLuid, isSoftware));
            }
        }

        private object ApplyAdapterChanged(object state)
        {
            if (!_isDisposed)
            {
                (long oldLuid, long newLuid, bool isSoftware) = ((long, long, bool))state;
                _adapterLuid = newLuid;
                _isSoftwareAdapter = isSoftware;
                _adapterChangedHandlers?.Invoke(
                    this,
                    new GraphicsAdapterChangedEventArgs(oldLuid, newLuid, isSoftware));
            }
            return null;
        }

        private static void IsFrontBufferAvailablePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            GraphicsSurfaceImage img = (GraphicsSurfaceImage)d;
            img._isFrontBufferAvailableChangedHandlers?.Invoke(img, e);
        }

        internal override void UpdateResource(DUCE.Channel channel, bool skipOnChannelCheck)
        {
            Debug.Assert(!skipOnChannelCheck || _duceResource.IsOnChannel(channel));

            base.UpdateResource(channel, skipOnChannelCheck);

            if (skipOnChannelCheck || _duceResource.IsOnChannel(channel))
            {
                DUCE.ResourceHandle handle = _duceResource.GetHandle(channel);
                bool isSynchronous = channel.IsSynchronous;

                // Bind native CD3D12SharedSurfaceSet pointer on first update for this channel (or always for sync).
                if (isSynchronous || !_boundAsyncChannel)
                {
                    unsafe
                    {
                        DUCE.MILCMD_GRAPHICSSURFACEIMAGE bindCmd;
                        bindCmd.Type = MILCMD.MilCmdGraphicsSurfaceImage;
                        bindCmd.Handle = handle;

                        if (!_isDisposed && _pSharedSurfaceSet != null && !_pSharedSurfaceSet.IsInvalid)
                        {
                            UnsafeNativeMethods.MILUnknown.AddRef(_pSharedSurfaceSet);
                            bindCmd.pSharedSurfaceSet = (ulong)_pSharedSurfaceSet.DangerousGetHandle().ToPointer();
                        }
                        else
                        {
                            bindCmd.pSharedSurfaceSet = 0;
                        }

                        channel.SendCommand(
                            (byte*)&bindCmd,
                            sizeof(DUCE.MILCMD_GRAPHICSSURFACEIMAGE),
                            sendInSeparateBatch: false);
                    }

                    if (!isSynchronous)
                    {
                        _boundAsyncChannel = true;
                    }
                }

                // Flush pending Present / Unregister commands in strict order.
                // Native ProcessPresent deduplicates via PresentSequence across async + sync channels.
                if (_pendingActions.Count > 0)
                {
                    unsafe
                    {
                        for (int i = 0; i < _pendingActions.Count; i++)
                        {
                            PendingDuceAction action = _pendingActions[i];
                            if (action.IsUnregister)
                            {
                                DUCE.MILCMD_GRAPHICSSURFACEIMAGE_UNREGISTER unregCmd;
                                unregCmd.Type = MILCMD.MilCmdGraphicsSurfaceImageUnregister;
                                unregCmd.Handle = handle;
                                unregCmd.SlotId = action.SlotId;
                                unregCmd.Reserved = 0;
                                unregCmd.ReleaseFenceValue = action.ReleaseFenceValue;

                                channel.SendCommand(
                                    (byte*)&unregCmd,
                                    sizeof(DUCE.MILCMD_GRAPHICSSURFACEIMAGE_UNREGISTER),
                                    sendInSeparateBatch: false);
                            }
                            else
                            {
                                int rectCount = action.DirtyRects != null ? action.DirtyRects.Length : 0;
                                int extraBytes = rectCount * sizeof(MS.Win32.NativeMethods.RECT);

                                DUCE.MILCMD_GRAPHICSSURFACEIMAGE_PRESENT presCmd;
                                presCmd.Type = MILCMD.MilCmdGraphicsSurfaceImagePresent;
                                presCmd.Handle = handle;
                                presCmd.SlotId = action.SlotId;
                                presCmd.PrevSlotId = action.PrevSlotId;
                                presCmd.ProducerFenceValue = action.ProducerFenceValue;
                                presCmd.ReleaseFenceValue = action.ReleaseFenceValue;
                                presCmd.PresentSequence = action.PresentSequence;
                                presCmd.DirtyRectCount = (uint)rectCount;
                                presCmd.Reserved = 0;

                                if (rectCount == 0)
                                {
                                    channel.SendCommand(
                                        (byte*)&presCmd,
                                        sizeof(DUCE.MILCMD_GRAPHICSSURFACEIMAGE_PRESENT),
                                        sendInSeparateBatch: false);
                                }
                                else
                                {
                                    channel.BeginCommand(
                                        (byte*)&presCmd,
                                        sizeof(DUCE.MILCMD_GRAPHICSSURFACEIMAGE_PRESENT),
                                        extraBytes);

                                    for (int r = 0; r < rectCount; r++)
                                    {
                                        Int32Rect rect = action.DirtyRects[r];
                                        MS.Win32.NativeMethods.RECT milRect = new MS.Win32.NativeMethods.RECT(
                                            rect.X,
                                            rect.Y,
                                            rect.X + rect.Width,
                                            rect.Y + rect.Height);

                                        channel.AppendCommandData((byte*)&milRect, sizeof(MS.Win32.NativeMethods.RECT));
                                    }

                                    channel.EndCommand();
                                }
                            }
                        }
                    }

                    // Clear queue once sent on the async channel, or on a sync channel when no async channel exists.
                    if (!isSynchronous || _duceResource.GetChannelCount() <= 1)
                    {
                        _pendingActions.Clear();
                    }
                }
            }
        }

        internal override DUCE.ResourceHandle AddRefOnChannelCore(DUCE.Channel channel)
        {
            if (_duceResource.CreateOrAddRefOnChannel(
                this,
                channel,
                DUCE.ResourceType.TYPE_GRAPHICSSURFACEIMAGE))
            {
                if (!channel.IsSynchronous)
                {
                    _boundAsyncChannel = false;
                }

                AddRefOnChannelAnimations(channel);
                UpdateResource(channel, skipOnChannelCheck: true);
            }

            return _duceResource.GetHandle(channel);
        }

        internal override void ReleaseOnChannelCore(DUCE.Channel channel)
        {
            Debug.Assert(_duceResource.IsOnChannel(channel));

            if (_duceResource.ReleaseOnChannel(channel))
            {
                if (!channel.IsSynchronous)
                {
                    _boundAsyncChannel = false;
                }

                ReleaseOnChannelAnimations(channel);
            }
        }

        internal override DUCE.ResourceHandle GetHandleCore(DUCE.Channel channel)
        {
            return _duceResource.GetHandle(channel);
        }

        internal override int GetChannelCountCore()
        {
            return _duceResource.GetChannelCount();
        }

        internal override DUCE.Channel GetChannelCore(int index)
        {
            return _duceResource.GetChannel(index);
        }

        internal void OpenNativeHatchesForShutdown()
        {
            _hatchesOpen = true;

            SafeMILHandle handle = _pSharedSurfaceSet;
            if (handle != null && !handle.IsInvalid && !handle.IsClosed)
            {
                UnsafeNativeMethods.GraphicsSurfaceImageNative.OpenHatches(handle);
            }
        }

        internal void NotifyFrontBufferUnavailableForShutdown()
        {
            if (!_isDisposed && CheckAccess())
            {
                SetValue(IsFrontBufferAvailablePropertyKey, BooleanBoxes.FalseBox);
            }
        }

        internal void OpenHatchesForShutdown()
        {
            OpenNativeHatchesForShutdown();
            NotifyFrontBufferUnavailableForShutdown();
        }

        void IAppDomainShutdownListener.NotifyShutdown()
        {
            _hatchesOpen = true;

            SafeMILHandle handle = _pSharedSurfaceSet;
            if (handle != null && !handle.IsInvalid && !handle.IsClosed)
            {
                UnsafeNativeMethods.GraphicsSurfaceImageNative.OpenHatches(handle);
                UnsafeNativeMethods.GraphicsSurfaceImageNative.Detach(handle);
            }

            GC.SuppressFinalize(this);
        }

        private static readonly DependencyPropertyKey IsFrontBufferAvailablePropertyKey;

        internal DUCE.MultiChannelResource _duceResource = new DUCE.MultiChannelResource();

        private readonly GraphicsSurfacePresentMode _presentMode;
        private readonly bool _enableSoftwareFallback;
        private readonly uint _version;

        private SafeMILHandle _pSharedSurfaceSet;
        private UnsafeNativeMethods.GraphicsSurfaceImageNative.FrontBufferAvailableCallback _availableCallback;
        private UnsafeNativeMethods.GraphicsSurfaceImageNative.AdapterChangedCallback _adapterChangedCallback;
        private WeakReference<IAppDomainShutdownListener> _listener;

        private EventHandler<GraphicsAdapterChangedEventArgs> _adapterChangedHandlers;
        private DependencyPropertyChangedEventHandler _isFrontBufferAvailableChangedHandlers;

        private readonly List<GraphicsSurfaceSlot> _slots = new List<GraphicsSurfaceSlot>(4);
        private readonly Dictionary<uint, GraphicsSurfaceSlot> _slotsById = new Dictionary<uint, GraphicsSurfaceSlot>(4);
        private readonly List<PendingDuceAction> _pendingActions = new List<PendingDuceAction>(4);

        private GraphicsSurfaceSlot _activeZeroCopySlot;
        private uint _nextSlotId;
        private int _nextSlotIndex;
        private int _acquireCursor;
        private ulong _nextReleaseFenceValue;
        private ulong _presentSequence;

        private long _adapterLuid;
        private bool _isSoftwareAdapter;
        private int _pixelWidth;
        private int _pixelHeight;
        private double _dpiX;
        private double _dpiY;
        private bool _hasPresentedOnce;
        private bool _boundAsyncChannel;
        private bool _isDisposed;
        private bool _hatchesOpen;
    }
}
