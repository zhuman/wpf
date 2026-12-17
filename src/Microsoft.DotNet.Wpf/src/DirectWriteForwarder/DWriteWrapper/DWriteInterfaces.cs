// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface.Interfaces
{
    [ComImport]
    [Guid("6d4865fe-0ab8-4d91-8f62-5dd6be34a3e0")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal unsafe interface IDWriteFontFileStreamMirror
    {
        [PreserveSig]
        int ReadFileFragment(
            [Out] void** fragmentStart,
            [In, MarshalAs(UnmanagedType.U8)] ulong fileOffset,
            [In, MarshalAs(UnmanagedType.U8)] ulong fragmentSize,
            [Out] void** fragmentContext);

        [PreserveSig]
        void ReleaseFileFragment([In] void* fragmentContext);

        [PreserveSig]
        int GetFileSize([Out] ulong* fileSize);

        [PreserveSig]
        int GetLastWriteTime([Out] ulong* lastWriteTime);
    }

    [ComImport]
    [Guid("727cad4e-d6af-4c9e-8a08-d695b11caa49")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal unsafe interface IDWriteFontFileLoaderMirror
    {
        [PreserveSig]
        int CreateStreamFromKey(
            [In] void* fontFileReferenceKey,
            [In, MarshalAs(UnmanagedType.U4)] uint fontFileReferenceKeySize,
            [Out] IntPtr* fontFileStream);
    }

    [ComImport]
    [Guid("72755049-5ff7-435d-8348-4be97cfa6c7c")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal unsafe interface IDWriteFontFileEnumeratorMirror
    {
        [PreserveSig]
        int MoveNext([Out, MarshalAs(UnmanagedType.Bool)] out bool hasCurrentFile);

        [PreserveSig]
        int GetCurrentFontFile(IDWriteFontFile** fontFile);
    }
}
