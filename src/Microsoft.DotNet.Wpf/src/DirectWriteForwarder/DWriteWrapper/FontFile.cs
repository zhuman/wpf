// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using MS.Internal.Text.TextInterface.Generics;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    internal sealed unsafe class FontFile : IDisposable
    {
        private readonly NativeIUnknownWrapper<IDWriteFontFile> _fontFile;
        private NativeIUnknownWrapper<IDWriteLocalFontFileLoader> _fontFileLoader;

        internal FontFile(IDWriteFontFile* fontFile)
        {
            _fontFile = new NativeIUnknownWrapper<IDWriteFontFile>(fontFile);
        }

        private void ReleaseInterface()
        {
            _fontFileLoader?.Dispose();
            _fontFileLoader = null;
            _fontFile?.Dispose();
        }

        public void Dispose()
        {
            ReleaseInterface();
            GC.SuppressFinalize(this);
        }

        ~FontFile()
        {
            ReleaseInterface();
        }

        internal IDWriteFontFile* DWriteFontFileNoAddRef => _fontFile.Value;

        internal bool Analyze(
            out DWRITE_FONT_FILE_TYPE dwriteFontFileType,
            out DWRITE_FONT_FACE_TYPE dwriteFontFaceType,
            out uint numberOfFaces,
            int* hr)
        {
            int isSupportedFontType = 0;
            DWRITE_FONT_FILE_TYPE fontFileType;
            DWRITE_FONT_FACE_TYPE fontFaceType;
            uint numFaces;

            *hr = _fontFile.Value->Analyze(
                &isSupportedFontType,
                &fontFileType,
                &fontFaceType,
                &numFaces);

            GC.KeepAlive(_fontFile);

            dwriteFontFileType = fontFileType;
            dwriteFontFaceType = fontFaceType;
            numberOfFaces = numFaces;

            return isSupportedFontType != 0;
        }

        internal string GetUriPath()
        {
            void* fontFileReferenceKey = null;
            uint sizeOfKey = 0;

            int hr = _fontFile.Value->GetReferenceKey(&fontFileReferenceKey, &sizeOfKey);
            GC.KeepAlive(_fontFile);
            Util.ConvertHresultToException(hr);

            if (_fontFileLoader == null)
            {
                IDWriteFontFileLoader* fontFileLoader = null;
                hr = _fontFile.Value->GetLoader(&fontFileLoader);
                GC.KeepAlive(_fontFile);
                Util.ConvertHresultToException(hr);

                try
                {
                    Guid localLoaderIid = IDWriteLocalFontFileLoader.IID;
                    IDWriteLocalFontFileLoader* localFontFileLoader = null;
                    hr = fontFileLoader->QueryInterface(&localLoaderIid, (void**)&localFontFileLoader);

                    if (hr == HResults.E_NOINTERFACE)
                    {
                        return new string((char*)fontFileReferenceKey);
                    }
                    else if (hr < 0)
                    {
                        Util.ConvertHresultToException(hr);
                    }
                    else
                    {
                        _fontFileLoader = new NativeIUnknownWrapper<IDWriteLocalFontFileLoader>(localFontFileLoader);
                    }
                }
                finally
                {
                    if (fontFileLoader != null)
                    {
                        fontFileLoader->Release();
                    }
                }
            }

            uint sizeOfFilePath = 0;
            hr = _fontFileLoader.Value->GetFilePathLengthFromKey(
                fontFileReferenceKey,
                sizeOfKey,
                &sizeOfFilePath);
            GC.KeepAlive(_fontFileLoader);
            Util.ConvertHresultToException(hr);

            if (sizeOfFilePath >= uint.MaxValue)
            {
                Util.ConvertHresultToException(HResults.E_FAIL);
            }

            char* filePath = (char*)NativeMemory.Alloc(checked((nuint)(sizeOfFilePath + 1) * sizeof(char)));
            try
            {
                hr = _fontFileLoader.Value->GetFilePathFromKey(
                    fontFileReferenceKey,
                    sizeOfKey,
                    filePath,
                    sizeOfFilePath + 1);
                GC.KeepAlive(_fontFileLoader);
                Util.ConvertHresultToException(hr);

                return new string(filePath);
            }
            finally
            {
                NativeMemory.Free(filePath);
            }
        }
    }
}
