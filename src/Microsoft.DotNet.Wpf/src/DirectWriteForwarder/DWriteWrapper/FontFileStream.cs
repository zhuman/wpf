// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Runtime.InteropServices;
using MS.Internal.Text.TextInterface.Interfaces;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    [ClassInterface(ClassInterfaceType.None)]
    [ComVisible(true)]
    internal sealed unsafe class FontFileStream : IDWriteFontFileStreamMirror, IDisposable
    {
        private readonly UnmanagedMemoryStream _fontSourceStream;
        private readonly byte* _fontSourcePointer;
        private readonly long _lastWriteTime;

        public FontFileStream()
        {
            Invariant.Assert(false);
        }

        public FontFileStream(IFontSource fontSource)
        {
            _fontSourceStream = fontSource.GetUnmanagedStream();
            _fontSourcePointer = _fontSourceStream.PositionPointer - _fontSourceStream.Position;
            try
            {
                _lastWriteTime = fontSource.GetLastWriteTimeUtc().ToFileTimeUtc();
            }
            catch (ArgumentOutOfRangeException)
            {
                _lastWriteTime = -1;
            }
        }

        public void Dispose()
        {
            _fontSourceStream?.Close();
        }

        public int ReadFileFragment(
            void** fragmentStart,
            ulong fileOffset,
            ulong fragmentSize,
            void** fragmentContext)
        {
            int hr = HResults.S_OK;
            try
            {
                if (fragmentContext == null ||
                    fragmentStart == null ||
                    fileOffset > long.MaxValue ||
                    fragmentSize > int.MaxValue ||
                    fileOffset > ulong.MaxValue - fragmentSize ||
                    fileOffset + fragmentSize > (ulong)_fontSourceStream.Length)
                {
                    return HResults.E_INVALIDARG;
                }

                *fragmentStart = _fontSourcePointer + fileOffset;
                *fragmentContext = null;
            }
            catch (Exception exception)
            {
                hr = Marshal.GetHRForException(exception);
            }

            return hr;
        }

        public void ReleaseFileFragment(void* fragmentContext)
        {
        }

        public int GetFileSize(ulong* fileSize)
        {
            if (fileSize == null)
            {
                return HResults.E_INVALIDARG;
            }

            int hr = HResults.S_OK;
            try
            {
                *fileSize = (ulong)_fontSourceStream.Length;
            }
            catch (Exception exception)
            {
                hr = Marshal.GetHRForException(exception);
            }

            return hr;
        }

        public int GetLastWriteTime(ulong* lastWriteTime)
        {
            if (_lastWriteTime < 0)
            {
                return HResults.E_FAIL;
            }
            if (lastWriteTime == null)
            {
                return HResults.E_INVALIDARG;
            }

            *lastWriteTime = (ulong)_lastWriteTime;
            return HResults.S_OK;
        }
    }
}
