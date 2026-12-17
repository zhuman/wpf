// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using MS.Internal.Text.TextInterface.Interfaces;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    [ClassInterface(ClassInterfaceType.None)]
    [ComVisible(true)]
    internal sealed unsafe class FontFileLoader : IDWriteFontFileLoaderMirror
    {
        private readonly IFontSourceFactory _fontSourceFactory;

        public FontFileLoader()
        {
            Invariant.Assert(false);
        }

        public FontFileLoader(IFontSourceFactory fontSourceFactory)
        {
            _fontSourceFactory = fontSourceFactory;
        }

        public int CreateStreamFromKey(
            void* fontFileReferenceKey,
            uint fontFileReferenceKeySize,
            IntPtr* fontFileStream)
        {
            uint numberOfCharacters = fontFileReferenceKeySize / sizeof(char);
            if (fontFileStream == null ||
                (fontFileReferenceKeySize % sizeof(char) != 0) ||
                numberOfCharacters <= 1 ||
                ((char*)fontFileReferenceKey)[numberOfCharacters - 1] != '\0')
            {
                return HResults.E_INVALIDARG;
            }

            *fontFileStream = IntPtr.Zero;
            string uriString = new string((char*)fontFileReferenceKey);
            int hr = HResults.S_OK;

            try
            {
                IFontSource fontSource = _fontSourceFactory.Create(uriString);
                FontFileStream customFontFileStream = new FontFileStream(fontSource);

                IntPtr pIDWriteFontFileStreamMirror = Marshal.GetComInterfaceForObject(
                    customFontFileStream,
                    typeof(IDWriteFontFileStreamMirror));

                *fontFileStream = pIDWriteFontFileStreamMirror;
            }
            catch (Exception exception)
            {
                hr = Marshal.GetHRForException(exception);
            }

            return hr;
        }
    }
}
