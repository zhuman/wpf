// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    /// <summary>
    /// Managed wrapper over DirectWrite IDWriteFactory2/IDWriteFactory4 and IDWriteFontFallback
    /// for OS-level system font fallback and color glyph capability queries.
    /// </summary>
    internal static unsafe class SystemFontFallback
    {
        private static readonly Guid IID_IUnknown = new Guid(0x00000000, 0x0000, 0x0000, 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46);
        private static readonly Guid IID_IDWriteTextAnalysisSource = new Guid(0x688e1a58, 0x5094, 0x47c8, 0xad, 0xc8, 0xfb, 0xce, 0xa6, 0x0a, 0xe9, 0x2b);
        private static readonly Guid IID_IDWriteFactory2 = new Guid(0x0439fc60, 0xca44, 0x4994, 0x8d, 0xee, 0x3a, 0x9a, 0xf7, 0xb7, 0x32, 0xec);
        private static readonly Guid IID_IDWriteFactory4 = new Guid(0x4b0b5bd3, 0x0797, 0x4549, 0x8a, 0xc5, 0xfe, 0x91, 0x5c, 0xc5, 0x38, 0x56);

        // DWRITE_GLYPH_IMAGE_FORMATS_COLR | SVG | PNG | JPEG | TIFF | PREMULTIPLIED_B8G8R8A8
        private const uint ColorGlyphImageFormatsMask = 0x000000FCu;

        // Vtable slot indices verified against Windows SDK dwrite_2.h / dwrite_3.h
        private const int Slot_IDWriteFactory2_GetSystemFontFallback = 26;
        private const int Slot_IDWriteFactory2_TranslateColorGlyphRun = 28;
        private const int Slot_IDWriteFactory4_TranslateColorGlyphRun = 40;
        private const int Slot_IDWriteFontFallback_MapCharacters = 3;

        private static readonly object s_initLock = new object();
        private static bool s_initialized;
        private static void* s_factory2;
        private static void* s_factory4;
        private static void* s_systemFontFallback;
        private static void** s_textAnalysisSourceVtbl;

        private static readonly ConcurrentDictionary<(FontWeight, FontStyle, FontStretch), Font> s_emojiFontCache = new();
        private static readonly ConditionalWeakTable<Font, ConcurrentDictionary<int, bool>> s_colorGlyphCache = new();

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1_POINT_2F
        {
            public float x;
            public float y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DWRITE_GLYPH_RUN
        {
            public IDWriteFontFace* fontFace;
            public float fontEmSize;
            public uint glyphCount;
            public ushort* glyphIndices;
            public float* glyphAdvances;
            public DWRITE_GLYPH_OFFSET* glyphOffsets;
            public int isSideways;
            public uint bidiLevel;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TextAnalysisSourceNative
        {
            public void** lpVtbl;
            public char* text;
            public uint textLength;
            public char* locale;
            public int readingDirection;
        }

        private static void EnsureInitialized(IDWriteFactory* dwriteFactory)
        {
            if (s_initialized || dwriteFactory == null)
            {
                return;
            }

            lock (s_initLock)
            {
                if (s_initialized)
                {
                    return;
                }

                // Allocate static vtable for our synchronous stack-allocated IDWriteTextAnalysisSource.
                void** vtbl = (void**)NativeMemory.Alloc(8, (nuint)sizeof(void*));
                vtbl[0] = (delegate* unmanaged[Stdcall]<TextAnalysisSourceNative*, Guid*, void**, int>)&Source_QueryInterface;
                vtbl[1] = (delegate* unmanaged[Stdcall]<TextAnalysisSourceNative*, uint>)&Source_AddRef;
                vtbl[2] = (delegate* unmanaged[Stdcall]<TextAnalysisSourceNative*, uint>)&Source_Release;
                vtbl[3] = (delegate* unmanaged[Stdcall]<TextAnalysisSourceNative*, uint, char**, uint*, int>)&Source_GetTextAtPosition;
                vtbl[4] = (delegate* unmanaged[Stdcall]<TextAnalysisSourceNative*, uint, char**, uint*, int>)&Source_GetTextBeforePosition;
                vtbl[5] = (delegate* unmanaged[Stdcall]<TextAnalysisSourceNative*, int>)&Source_GetParagraphReadingDirection;
                vtbl[6] = (delegate* unmanaged[Stdcall]<TextAnalysisSourceNative*, uint, uint*, char**, int>)&Source_GetLocaleName;
                vtbl[7] = (delegate* unmanaged[Stdcall]<TextAnalysisSourceNative*, uint, uint*, void**, int>)&Source_GetNumberSubstitution;
                s_textAnalysisSourceVtbl = vtbl;

                IUnknown* unk = (IUnknown*)dwriteFactory;

                Guid iid4 = IID_IDWriteFactory4;
                void* pFactory4 = null;
                if (unk->QueryInterface(&iid4, &pFactory4) >= 0 && pFactory4 != null)
                {
                    s_factory4 = pFactory4;
                }

                Guid iid2 = IID_IDWriteFactory2;
                void* pFactory2 = null;
                if (unk->QueryInterface(&iid2, &pFactory2) >= 0 && pFactory2 != null)
                {
                    s_factory2 = pFactory2;

                    void* pFallback = null;
                    void** f2Vtbl = *(void***)pFactory2;
                    int hr = ((delegate* unmanaged[Stdcall]<void*, void**, int>)f2Vtbl[Slot_IDWriteFactory2_GetSystemFontFallback])(
                        pFactory2,
                        &pFallback);
                    if (hr >= 0 && pFallback != null)
                    {
                        s_systemFontFallback = pFallback;
                    }
                }

                s_initialized = true;
            }
        }

        /// <summary>
        /// Maps a prefix of <paramref name="text"/> using DirectWrite's OS system font fallback table.
        /// Returns null if DirectWrite could not map the leading characters.
        /// </summary>
        internal static Font MapCharacters(
            IDWriteFactory* dwriteFactory,
            char* text,
            uint textLength,
            string localeName,
            string baseFamilyName,
            FontWeight weight,
            FontStyle style,
            FontStretch stretch,
            out uint mappedLength,
            out float scale)
        {
            mappedLength = 0;
            scale = 1.0f;

            if (dwriteFactory == null || text == null || textLength == 0)
            {
                return null;
            }

            EnsureInitialized(dwriteFactory);
            void* pFallback = s_systemFontFallback;
            if (pFallback == null)
            {
                return null;
            }

            string effectiveLocale = string.IsNullOrEmpty(localeName) ? "en-US" : localeName;

            fixed (char* pLocale = effectiveLocale)
            fixed (char* pBaseFamily = baseFamilyName)
            {
                TextAnalysisSourceNative source = new TextAnalysisSourceNative
                {
                    lpVtbl = s_textAnalysisSourceVtbl,
                    text = text,
                    textLength = textLength,
                    locale = pLocale,
                    readingDirection = 0, // DWRITE_READING_DIRECTION_LEFT_TO_RIGHT
                };

                uint localMappedLength = 0;
                IDWriteFont* pMappedFont = null;
                float localScale = 1.0f;

                void** fallbackVtbl = *(void***)pFallback;
                int hr = ((delegate* unmanaged[Stdcall]<
                    void*,
                    void*,
                    uint,
                    uint,
                    void*,
                    char*,
                    DWRITE_FONT_WEIGHT,
                    DWRITE_FONT_STYLE,
                    DWRITE_FONT_STRETCH,
                    uint*,
                    IDWriteFont**,
                    float*,
                    int>)fallbackVtbl[Slot_IDWriteFontFallback_MapCharacters])(
                        pFallback,
                        &source,
                        0,
                        textLength,
                        null, // null = system font collection
                        pBaseFamily,
                        DWriteTypeConverter.Convert(weight),
                        DWriteTypeConverter.Convert(style),
                        DWriteTypeConverter.Convert(stretch),
                        &localMappedLength,
                        &pMappedFont,
                        &localScale);

                if (hr < 0 || pMappedFont == null || localMappedLength == 0)
                {
                    if (pMappedFont != null)
                    {
                        ((IUnknown*)pMappedFont)->Release();
                    }
                    return null;
                }

                mappedLength = Math.Min(localMappedLength, textLength);
                scale = localScale > 0.0f ? localScale : 1.0f;
                return new Font(pMappedFont);
            }
        }

        /// <summary>
        /// Dynamically discovers the OS system color emoji font by querying DirectWrite's
        /// system font fallback for U+1F600 (GRINNING FACE), avoiding hardcoded font names.
        /// </summary>
        internal static Font GetSystemColorEmojiFont(
            IDWriteFactory* dwriteFactory,
            FontWeight weight,
            FontStyle style,
            FontStretch stretch)
        {
            if (dwriteFactory == null)
            {
                return null;
            }

            var key = (weight, style, stretch);
            if (s_emojiFontCache.TryGetValue(key, out Font cached))
            {
                return cached;
            }

            // U+1F600 (GRINNING FACE) in UTF-16
            char* emojiProbe = stackalloc char[2];
            emojiProbe[0] = '\uD83D';
            emojiProbe[1] = '\uDE00';

            Font font = MapCharacters(
                dwriteFactory,
                emojiProbe,
                2,
                "en-US",
                null,
                weight,
                style,
                stretch,
                out _,
                out _);

            if (font != null)
            {
                return s_emojiFontCache.GetOrAdd(key, font);
            }

            return null;
        }

        /// <summary>
        /// Returns true if <paramref name="font"/> contains a color glyph (COLR, SVG, PNG/CBDT, or SBIX)
        /// for the given Unicode scalar value. Results are cached per Font instance.
        /// </summary>
        internal static bool HasColorGlyph(IDWriteFactory* dwriteFactory, Font font, int unicodeScalar)
        {
            if (dwriteFactory == null || font == null || unicodeScalar < 0)
            {
                return false;
            }

            ConcurrentDictionary<int, bool> perFontCache = s_colorGlyphCache.GetOrCreateValue(font);
            if (perFontCache.TryGetValue(unicodeScalar, out bool cachedResult))
            {
                return cachedResult;
            }

            bool hasColor = QueryHasColorGlyphCore(dwriteFactory, font, (uint)unicodeScalar);
            perFontCache[unicodeScalar] = hasColor;
            return hasColor;
        }

        private static bool QueryHasColorGlyphCore(IDWriteFactory* dwriteFactory, Font font, uint unicodeScalar)
        {
            EnsureInitialized(dwriteFactory);
            if (s_factory4 == null && s_factory2 == null)
            {
                return false;
            }

            FontFace fontFace = font.GetFontFace();
            try
            {
                ushort glyphIndex = 0;
                uint cp = unicodeScalar;
                fontFace.GetArrayOfGlyphIndices(&cp, 1, &glyphIndex);
                if (glyphIndex == 0)
                {
                    return false;
                }

                float advance = 0.0f;
                DWRITE_GLYPH_OFFSET offset = default;
                DWRITE_GLYPH_RUN run = new DWRITE_GLYPH_RUN
                {
                    fontFace = fontFace.DWriteFontFaceNoAddRef,
                    fontEmSize = 16.0f,
                    glyphCount = 1,
                    glyphIndices = &glyphIndex,
                    glyphAdvances = &advance,
                    glyphOffsets = &offset,
                    isSideways = 0,
                    bidiLevel = 0,
                };

                void* enumerator = null;
                int hr;
                if (s_factory4 != null)
                {
                    D2D1_POINT_2F origin = default;
                    void** f4Vtbl = *(void***)s_factory4;
                    hr = ((delegate* unmanaged[Stdcall]<
                        void*,
                        D2D1_POINT_2F,
                        DWRITE_GLYPH_RUN*,
                        void*,
                        uint,
                        DWRITE_MEASURING_MODE,
                        DWRITE_MATRIX*,
                        uint,
                        void**,
                        int>)f4Vtbl[Slot_IDWriteFactory4_TranslateColorGlyphRun])(
                            s_factory4,
                            origin,
                            &run,
                            null,
                            ColorGlyphImageFormatsMask,
                            DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL,
                            null,
                            0,
                            &enumerator);
                }
                else
                {
                    void** f2Vtbl = *(void***)s_factory2;
                    hr = ((delegate* unmanaged[Stdcall]<
                        void*,
                        float,
                        float,
                        DWRITE_GLYPH_RUN*,
                        void*,
                        DWRITE_MEASURING_MODE,
                        DWRITE_MATRIX*,
                        uint,
                        void**,
                        int>)f2Vtbl[Slot_IDWriteFactory2_TranslateColorGlyphRun])(
                            s_factory2,
                            0.0f,
                            0.0f,
                            &run,
                            null,
                            DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL,
                            null,
                            0,
                            &enumerator);
                }

                GC.KeepAlive(fontFace);

                if (enumerator != null)
                {
                    ((IUnknown*)enumerator)->Release();
                }

                return hr >= 0 && enumerator != null;
            }
            finally
            {
                fontFace.Release();
            }
        }

#pragma warning disable CS3016 // Arrays as attribute arguments is not CLS-compliant
        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Source_QueryInterface(TextAnalysisSourceNative* self, Guid* riid, void** ppvObject)
        {
            if (ppvObject == null || riid == null)
            {
                return HResults.E_POINTER;
            }

            // Strictly match only IUnknown and IDWriteTextAnalysisSource; DirectWrite probes
            // for IDWriteTextAnalysisSource1 and would invoke slot 8 if we returned S_OK.
            if (*riid == IID_IUnknown || *riid == IID_IDWriteTextAnalysisSource)
            {
                *ppvObject = self;
                return HResults.S_OK;
            }

            *ppvObject = null;
            return HResults.E_NOINTERFACE;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static uint Source_AddRef(TextAnalysisSourceNative* self) => 1;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static uint Source_Release(TextAnalysisSourceNative* self) => 1;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Source_GetTextAtPosition(
            TextAnalysisSourceNative* self,
            uint textPosition,
            char** textString,
            uint* textLength)
        {
            if (textPosition >= self->textLength)
            {
                *textString = null;
                *textLength = 0;
            }
            else
            {
                *textString = self->text + textPosition;
                *textLength = self->textLength - textPosition;
            }
            return HResults.S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Source_GetTextBeforePosition(
            TextAnalysisSourceNative* self,
            uint textPosition,
            char** textString,
            uint* textLength)
        {
            if (textPosition == 0 || textPosition > self->textLength)
            {
                *textString = null;
                *textLength = 0;
            }
            else
            {
                *textString = self->text;
                *textLength = textPosition;
            }
            return HResults.S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Source_GetParagraphReadingDirection(TextAnalysisSourceNative* self)
            => self->readingDirection;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Source_GetLocaleName(
            TextAnalysisSourceNative* self,
            uint textPosition,
            uint* textLength,
            char** localeName)
        {
            *textLength = textPosition < self->textLength ? self->textLength - textPosition : 0;
            *localeName = self->locale;
            return HResults.S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Source_GetNumberSubstitution(
            TextAnalysisSourceNative* self,
            uint textPosition,
            uint* textLength,
            void** numberSubstitution)
        {
            *textLength = textPosition < self->textLength ? self->textLength - textPosition : 0;
            *numberSubstitution = null;
            return HResults.S_OK;
        }
#pragma warning restore CS3016
    }
}
