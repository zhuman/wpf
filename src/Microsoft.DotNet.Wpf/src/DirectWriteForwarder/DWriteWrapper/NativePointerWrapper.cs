// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface.Generics
{
    internal abstract unsafe class NativePointerCriticalHandle<T> : CriticalHandle
        where T : unmanaged
    {
        public NativePointerCriticalHandle(void* pNativePointer)
            : base(IntPtr.Zero)
        {
            SetHandle(new IntPtr(pNativePointer));
        }

        public override bool IsInvalid => handle == IntPtr.Zero;

        public T* Value => (T*)handle.ToPointer();
    }

    internal unsafe class NativeIUnknownWrapper<T> : NativePointerCriticalHandle<T>
        where T : unmanaged
    {
        public NativeIUnknownWrapper(void* pNativePointer)
            : base(pNativePointer)
        {
        }

        protected override bool ReleaseHandle()
        {
            if (handle != IntPtr.Zero)
            {
                ((IUnknown*)handle.ToPointer())->Release();
                handle = IntPtr.Zero;
            }
            return true;
        }
    }

    internal unsafe class NativePointerWrapper<T> : NativePointerCriticalHandle<T>
        where T : unmanaged
    {
        public NativePointerWrapper(void* pNativePointer)
            : base(pNativePointer)
        {
        }

        protected override bool ReleaseHandle()
        {
            if (handle != IntPtr.Zero)
            {
                NativeMemory.Free(handle.ToPointer());
                handle = IntPtr.Zero;
            }
            return true;
        }
    }
}
