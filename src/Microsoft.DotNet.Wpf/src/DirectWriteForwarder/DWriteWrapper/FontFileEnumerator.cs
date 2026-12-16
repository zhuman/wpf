// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MS.Internal.Text.TextInterface.Generics;
using MS.Internal.Text.TextInterface.Interfaces;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    [ClassInterface(ClassInterfaceType.None)]
    [ComVisible(true)]
    internal sealed unsafe class FontFileEnumerator : IDWriteFontFileEnumeratorMirror
    {
        private readonly IEnumerator<IFontSource> _fontStoreEnumerator;
        private readonly FontFileLoader _fontFileLoader;
        private readonly NativeIUnknownWrapper<IDWriteFactory> _factory;

        public FontFileEnumerator()
        {
            Invariant.Assert(false);
        }

        public FontFileEnumerator(
            IEnumerable<IFontSource> fontSourceCollection,
            FontFileLoader fontFileLoader,
            IDWriteFactory* factory)
        {
            _fontStoreEnumerator = fontSourceCollection.GetEnumerator();
            _fontFileLoader = fontFileLoader;
            factory->AddRef();
            _factory = new NativeIUnknownWrapper<IDWriteFactory>(factory);
        }

        public int MoveNext([Out, MarshalAs(UnmanagedType.Bool)] out bool hasCurrentFile)
        {
            int hr = HResults.S_OK;
            try
            {
                hasCurrentFile = _fontStoreEnumerator.MoveNext();
            }
            catch (Exception exception)
            {
                hasCurrentFile = false;
                hr = Marshal.GetHRForException(exception);
            }

            return hr;
        }

        public int GetCurrentFontFile(IDWriteFontFile** fontFile)
        {
            if (fontFile == null)
            {
                return HResults.E_INVALIDARG;
            }

            int hr = InternalFactory.CreateFontFile(
                _factory.Value,
                _fontFileLoader,
                _fontStoreEnumerator.Current.Uri,
                fontFile);

            GC.KeepAlive(_factory);
            return hr;
        }
    }
}
