// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;
using MS.Internal.Text.TextInterface.Generics;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    internal sealed unsafe class Font
    {
        private const int Flags_VersionInitialized = 0x0001;
        private const int Flags_IsSymbolFontInitialized = 0x0002;
        private const int Flags_IsSymbolFontValue = 0x0004;

        private struct FontFaceCacheEntry
        {
            public Font font;
            public FontFace fontFace;
        }

        private readonly NativeIUnknownWrapper<IDWriteFont> _font;
        private double _version;
        private FontMetrics _fontMetrics;
        private int _flags;

        private static int _mutex;
        private const int _fontFaceCacheSize = 4;
        private static FontFaceCacheEntry[] _fontFaceCache;
        private static int _fontFaceCacheMRU;

        internal Font(IDWriteFont* font)
        {
            _font = new NativeIUnknownWrapper<IDWriteFont>(font);
            _version = double.MinValue;
            _flags = 0;
        }

        private FontFace AddFontFaceToCache()
        {
            FontFace fontFace = CreateFontFace();
            FontFace bumpedFontFace = null;

            if (Interlocked.Increment(ref _mutex) == 1)
            {
                _fontFaceCache ??= new FontFaceCacheEntry[_fontFaceCacheSize];

                _fontFaceCacheMRU = (_fontFaceCacheMRU + 1) % _fontFaceCacheSize;

                for (int i = 0; i < _fontFaceCacheSize; i++)
                {
                    if (_fontFaceCache[i].font == null)
                    {
                        _fontFaceCacheMRU = i;
                        break;
                    }
                }

                bumpedFontFace = _fontFaceCache[_fontFaceCacheMRU].fontFace;

                _fontFaceCache[_fontFaceCacheMRU].font = this;
                _fontFaceCache[_fontFaceCacheMRU].fontFace = fontFace;
                fontFace.AddRef();
            }
            Interlocked.Decrement(ref _mutex);

            bumpedFontFace?.Release();

            return fontFace;
        }

        private FontFace LookupFontFaceSlow()
        {
            FontFace fontFace = null;

            for (int i = 0; i < _fontFaceCacheSize; i++)
            {
                if (_fontFaceCache[i].font == this)
                {
                    fontFace = _fontFaceCache[i].fontFace;
                    fontFace.AddRef();
                    _fontFaceCacheMRU = i;
                    break;
                }
            }

            return fontFace;
        }

        internal static void ResetFontFaceCache()
        {
            FontFaceCacheEntry[] fontFaceCache = null;

            if (Interlocked.Increment(ref _mutex) == 1)
            {
                fontFaceCache = _fontFaceCache;
                _fontFaceCache = null;
            }
            Interlocked.Decrement(ref _mutex);

            if (fontFaceCache != null)
            {
                for (int i = 0; i < _fontFaceCacheSize; i++)
                {
                    fontFaceCache[i].fontFace?.Release();
                }
            }
        }

        internal FontFace GetFontFace()
        {
            FontFace fontFace = null;

            if (Interlocked.Increment(ref _mutex) == 1)
            {
                if (_fontFaceCache != null)
                {
                    FontFaceCacheEntry entry = _fontFaceCache[_fontFaceCacheMRU];
                    if (entry.font == this)
                    {
                        entry.fontFace.AddRef();
                        fontFace = entry.fontFace;
                    }
                    else
                    {
                        fontFace = LookupFontFaceSlow();
                    }
                }
            }
            Interlocked.Decrement(ref _mutex);

            if (fontFace == null)
            {
                fontFace = AddFontFaceToCache();
            }

            return fontFace;
        }

        internal IntPtr DWriteFontAddRef
        {
            get
            {
                _font.Value->AddRef();
                IntPtr result = (IntPtr)_font.Value;
                GC.KeepAlive(_font);
                return result;
            }
        }

        internal FontFamily Family
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                IDWriteFontFamily* dwriteFontFamily = null;
                int hr = _font.Value->GetFontFamily(&dwriteFontFamily);
                GC.KeepAlive(_font);
                Util.ConvertHresultToException(hr);
                return new FontFamily(dwriteFontFamily);
            }
        }

        internal FontWeight Weight
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                DWRITE_FONT_WEIGHT dwriteFontWeight = _font.Value->GetWeight();
                GC.KeepAlive(_font);
                return DWriteTypeConverter.Convert(dwriteFontWeight);
            }
        }

        internal FontStretch Stretch
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                DWRITE_FONT_STRETCH dwriteFontStretch = _font.Value->GetStretch();
                GC.KeepAlive(_font);
                return DWriteTypeConverter.Convert(dwriteFontStretch);
            }
        }

        internal FontStyle Style
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                DWRITE_FONT_STYLE dwriteFontStyle = _font.Value->GetStyle();
                GC.KeepAlive(_font);
                return DWriteTypeConverter.Convert(dwriteFontStyle);
            }
        }

        internal bool IsSymbolFont
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                if ((_flags & Flags_IsSymbolFontInitialized) != Flags_IsSymbolFontInitialized)
                {
                    int isSymbolFont = _font.Value->IsSymbolFont();
                    GC.KeepAlive(_font);
                    _flags |= Flags_IsSymbolFontInitialized;
                    if (isSymbolFont != 0)
                    {
                        _flags |= Flags_IsSymbolFontValue;
                    }
                }
                return (_flags & Flags_IsSymbolFontValue) == Flags_IsSymbolFontValue;
            }
        }

        internal LocalizedStrings FaceNames
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                IDWriteLocalizedStrings* dwriteLocalizedStrings = null;
                int hr = _font.Value->GetFaceNames(&dwriteLocalizedStrings);
                GC.KeepAlive(_font);
                Util.ConvertHresultToException(hr);
                return new LocalizedStrings(dwriteLocalizedStrings);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal bool GetInformationalStrings(
            InformationalStringID informationalStringID,
            out LocalizedStrings informationalStrings)
        {
            IDWriteLocalizedStrings* dwriteInformationalStrings = null;
            int exists = 0;
            int hr = _font.Value->GetInformationalStrings(
                DWriteTypeConverter.Convert(informationalStringID),
                &dwriteInformationalStrings,
                &exists);
            GC.KeepAlive(_font);
            Util.ConvertHresultToException(hr);
            informationalStrings = new LocalizedStrings(dwriteInformationalStrings);
            return exists != 0;
        }

        internal FontSimulations SimulationFlags
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                DWRITE_FONT_SIMULATIONS dwriteFontSimulations = _font.Value->GetSimulations();
                GC.KeepAlive(_font);
                return DWriteTypeConverter.Convert(dwriteFontSimulations);
            }
        }

        internal FontMetrics Metrics
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                if (_fontMetrics == null)
                {
                    DWRITE_FONT_METRICS fontMetrics;
                    _font.Value->GetMetrics(&fontMetrics);
                    GC.KeepAlive(_font);
                    _fontMetrics = DWriteTypeConverter.Convert(fontMetrics);
                }
                return _fontMetrics;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal bool HasCharacter(uint unicodeValue)
        {
            int exists = 0;
            int hr = _font.Value->HasCharacter(unicodeValue, &exists);
            GC.KeepAlive(_font);
            Util.ConvertHresultToException(hr);
            return exists != 0;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private FontFace CreateFontFace()
        {
            IDWriteFontFace* dwriteFontFace = null;
            int hr = _font.Value->CreateFontFace(&dwriteFontFace);
            GC.KeepAlive(_font);
            Util.ConvertHresultToException(hr);
            return new FontFace(dwriteFontFace);
        }

        internal double Version
        {
            get
            {
                if ((_flags & Flags_VersionInitialized) != Flags_VersionInitialized)
                {
                    double version = 0.0;
                    if (GetInformationalStrings(InformationalStringID.VersionStrings, out LocalizedStrings versionNumbers))
                    {
                        string versionString = versionNumbers.GetString(0);

                        if (versionString.Length > 1)
                        {
                            versionString = versionString.Substring(versionString.LastIndexOf(' ') + 1);
                            if (!double.TryParse(versionString, NumberStyles.Float, CultureInfo.InvariantCulture, out version))
                            {
                                version = 0.0;
                            }
                        }
                    }
                    _flags |= Flags_VersionInitialized;
                    _version = version;
                }
                return _version;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal FontMetrics DisplayMetrics(float emSize, float pixelsPerDip)
        {
            DWRITE_FONT_METRICS fontMetrics;
            IDWriteFontFace* fontFace = null;
            int hr = _font.Value->CreateFontFace(&fontFace);
            GC.KeepAlive(_font);
            Util.ConvertHresultToException(hr);

            try
            {
                DWRITE_MATRIX transform = InternalFactory.GetIdentityTransform();
                hr = fontFace->GetGdiCompatibleMetrics(
                    emSize,
                    pixelsPerDip,
                    &transform,
                    &fontMetrics);
                Util.ConvertHresultToException(hr);
            }
            finally
            {
                if (fontFace != null)
                {
                    fontFace->Release();
                }
            }

            return DWriteTypeConverter.Convert(fontMetrics);
        }
    }
}
