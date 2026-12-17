// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.CompilerServices;
using MS.Internal.Text.TextInterface.Generics;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    internal sealed unsafe class FontCollection
    {
        private readonly NativeIUnknownWrapper<IDWriteFontCollection> _fontCollection;

        internal FontCollection(IDWriteFontCollection* fontCollection)
        {
            _fontCollection = new NativeIUnknownWrapper<IDWriteFontCollection>(fontCollection);
        }

        internal FontFamily this[uint familyIndex]
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                IDWriteFontFamily* dwriteFontFamily = null;
                int hr = _fontCollection.Value->GetFontFamily(familyIndex, &dwriteFontFamily);
                GC.KeepAlive(_fontCollection);
                Util.ConvertHresultToException(hr);
                return new FontFamily(dwriteFontFamily);
            }
        }

        internal FontFamily this[string familyName]
        {
            get
            {
                if (FindFamilyName(familyName, out uint familyIndex))
                {
                    return this[familyIndex];
                }
                return null;
            }
        }

        internal uint FamilyCount
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                uint count = _fontCollection.Value->GetFontFamilyCount();
                GC.KeepAlive(_fontCollection);
                return count;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal bool FindFamilyName(string familyName, out uint index)
        {
            int exists = 0;
            uint familyIndex = 0;
            fixed (char* pFamilyName = familyName)
            {
                int hr = _fontCollection.Value->FindFamilyName(pFamilyName, &familyIndex, &exists);
                GC.KeepAlive(_fontCollection);
                Util.ConvertHresultToException(hr);
            }

            index = familyIndex;
            return exists != 0;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal Font GetFontFromFontFace(FontFace fontFace)
        {
            IDWriteFont* dwriteFont = null;
            int hr = _fontCollection.Value->GetFontFromFontFace(fontFace.DWriteFontFaceNoAddRef, &dwriteFont);
            GC.KeepAlive(fontFace);
            GC.KeepAlive(_fontCollection);

            if (hr == HResults.DWRITE_E_NOFONT)
            {
                return null;
            }

            Util.ConvertHresultToException(hr);
            return new Font(dwriteFont);
        }
    }
}
