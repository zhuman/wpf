// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Windows.Threading;
using MS.Internal.Text.TextInterface.Interfaces;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    internal static partial class InternalFactory
    {
        private const uint GENERIC_READ = 0x80000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint FILE_SHARE_DELETE = 0x00000004;
        private const uint OPEN_EXISTING = 3;
        private static readonly nint INVALID_HANDLE_VALUE = -1;

        [StructLayout(LayoutKind.Sequential)]
        private struct BY_HANDLE_FILE_INFORMATION
        {
            public uint dwFileAttributes;
            public FILETIME ftCreationTime;
            public FILETIME ftLastAccessTime;
            public FILETIME ftLastWriteTime;
            public uint dwVolumeSerialNumber;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint nNumberOfLinks;
            public uint nFileIndexHigh;
            public uint nFileIndexLow;
        }

        [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial nint CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            nint lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            nint hTemplateFile);

        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static unsafe partial bool GetFileInformationByHandle(
            nint hFile,
            BY_HANDLE_FILE_INFORMATION* lpFileInformation);

        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CloseHandle(nint hObject);

        [ThreadStatic]
        private static Dictionary<Uri, FILETIME> _timeStampCache;

        [ThreadStatic]
        private static DispatcherOperation _timeStampCacheCleanupOp;

        private static object CleanupInternal(object arg)
        {
            _timeStampCacheCleanupOp = null;
            _timeStampCache.Clear();
            return null;
        }

        internal static DWRITE_MATRIX GetIdentityTransform()
        {
            DWRITE_MATRIX transform;
            transform.m11 = 1;
            transform.m12 = 0;
            transform.m22 = 1;
            transform.m21 = 0;
            transform.dx = 0;
            transform.dy = 0;
            return transform;
        }

        internal static bool IsLocalUri(Uri uri)
        {
            return uri.IsFile && uri.IsLoopback && !uri.IsUnc;
        }

        internal static unsafe int CreateFontFile(
            IDWriteFactory* factory,
            FontFileLoader fontFileLoader,
            Uri filePathUri,
            IDWriteFontFile** dwriteFontFile)
        {
            int hr;
            if (IsLocalUri(filePathUri))
            {
                string localPath = filePathUri.LocalPath;
                fixed (char* pLocalPath = localPath)
                {
                    Dispatcher dispatcher = Dispatcher.FromThread(Thread.CurrentThread);
                    if (dispatcher != null)
                    {
                        _timeStampCache ??= new Dictionary<Uri, FILETIME>();

                        if (_timeStampCache.TryGetValue(filePathUri, out FILETIME timeStamp))
                        {
                            hr = factory->CreateFontFileReference(
                                pLocalPath,
                                &timeStamp,
                                dwriteFontFile);
                        }
                        else
                        {
                            nint fileHandle = CreateFileW(
                                localPath,
                                GENERIC_READ,
                                FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                0,
                                OPEN_EXISTING,
                                0,
                                0);

                            if (fileHandle != INVALID_HANDLE_VALUE)
                            {
                                BY_HANDLE_FILE_INFORMATION fileInfo;
                                bool gotInfo = GetFileInformationByHandle(fileHandle, &fileInfo);
                                CloseHandle(fileHandle);

                                if (gotInfo)
                                {
                                    timeStamp = fileInfo.ftLastWriteTime;
                                    _timeStampCache.Add(filePathUri, timeStamp);

                                    if (_timeStampCacheCleanupOp == null)
                                    {
                                        _timeStampCacheCleanupOp = dispatcher.BeginInvoke(new DispatcherOperationCallback(CleanupInternal), null);
                                    }

                                    hr = factory->CreateFontFileReference(
                                        pLocalPath,
                                        &timeStamp,
                                        dwriteFontFile);
                                }
                                else
                                {
                                    hr = factory->CreateFontFileReference(
                                        pLocalPath,
                                        null,
                                        dwriteFontFile);
                                }
                            }
                            else
                            {
                                hr = factory->CreateFontFileReference(
                                    pLocalPath,
                                    null,
                                    dwriteFontFile);
                            }
                        }
                    }
                    else
                    {
                        hr = factory->CreateFontFileReference(
                            pLocalPath,
                            null,
                            dwriteFontFile);
                    }
                }
            }
            else
            {
                string uriPath = filePathUri.AbsoluteUri;
                fixed (char* pUriPath = uriPath)
                {
                    IntPtr pIDWriteFontFileLoaderMirror = Marshal.GetComInterfaceForObject(
                        fontFileLoader,
                        typeof(IDWriteFontFileLoaderMirror));

                    try
                    {
                        hr = factory->CreateCustomFontFileReference(
                            pUriPath,
                            checked((uint)((uriPath.Length + 1) * sizeof(char))),
                            (IDWriteFontFileLoader*)pIDWriteFontFileLoaderMirror.ToPointer(),
                            dwriteFontFile);
                    }
                    finally
                    {
                        Marshal.Release(pIDWriteFontFileLoaderMirror);
                    }

                    GC.KeepAlive(fontFileLoader);
                }
            }

            return hr;
        }
    }
}
