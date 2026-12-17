// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    internal enum ColorGlyphRunTranslationStatus
    {
        NotColor = 0,
        VectorLayers = 1,
        RequiresRasterization = 2,
    }

    internal readonly struct ColorGlyphLayerData
    {
        internal ColorGlyphLayerData(
            ushort[] glyphIndices,
            float[] advanceWidths,
            float[] advanceOffsets,
            float[] ascenderOffsets,
            float baselineOriginX,
            float baselineOriginY,
            bool useForegroundBrush,
            byte colorA,
            byte colorR,
            byte colorG,
            byte colorB,
            char[] characters,
            ushort[] clusterMap,
            uint textPosition,
            uint stringLength)
        {
            GlyphIndices = glyphIndices;
            AdvanceWidths = advanceWidths;
            AdvanceOffsets = advanceOffsets;
            AscenderOffsets = ascenderOffsets;
            BaselineOriginX = baselineOriginX;
            BaselineOriginY = baselineOriginY;
            UseForegroundBrush = useForegroundBrush;
            ColorA = colorA;
            ColorR = colorR;
            ColorG = colorG;
            ColorB = colorB;
            Characters = characters;
            ClusterMap = clusterMap;
            TextPosition = textPosition;
            StringLength = stringLength;
        }

        internal ushort[] GlyphIndices { get; }
        internal float[] AdvanceWidths { get; }
        internal float[] AdvanceOffsets { get; }
        internal float[] AscenderOffsets { get; }
        internal float BaselineOriginX { get; }
        internal float BaselineOriginY { get; }
        internal bool UseForegroundBrush { get; }
        internal byte ColorA { get; }
        internal byte ColorR { get; }
        internal byte ColorG { get; }
        internal byte ColorB { get; }
        internal char[] Characters { get; }
        internal ushort[] ClusterMap { get; }
        internal uint TextPosition { get; }
        internal uint StringLength { get; }
    }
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
        private static readonly Guid IID_IDWriteFactory8 = new Guid(0xee0a7fb5, 0xdef4, 0x4c23, 0xa4, 0x54, 0xc9, 0xc7, 0xdc, 0x87, 0x83, 0x98);

        // DWRITE_GLYPH_IMAGE_FORMATS flags (dcommon.h)
        private const uint DWRITE_GLYPH_IMAGE_FORMATS_TRUETYPE = 0x00000001u;
        private const uint DWRITE_GLYPH_IMAGE_FORMATS_CFF = 0x00000002u;
        private const uint DWRITE_GLYPH_IMAGE_FORMATS_COLR = 0x00000004u;
        private const uint DWRITE_GLYPH_IMAGE_FORMATS_SVG = 0x00000008u;
        private const uint DWRITE_GLYPH_IMAGE_FORMATS_PNG = 0x00000010u;
        private const uint DWRITE_GLYPH_IMAGE_FORMATS_JPEG = 0x00000020u;
        private const uint DWRITE_GLYPH_IMAGE_FORMATS_TIFF = 0x00000040u;
        private const uint DWRITE_GLYPH_IMAGE_FORMATS_PREMULTIPLIED_B8G8R8A8 = 0x00000080u;
        private const uint DWRITE_GLYPH_IMAGE_FORMATS_COLR_PAINT_TREE = 0x00000100u;

        // DWRITE_GLYPH_IMAGE_FORMATS_COLR | SVG | PNG | JPEG | TIFF | PREMULTIPLIED_B8G8R8A8 (IDWriteFactory4 valid mask)
        private const uint ColorGlyphImageFormatsMask = 0x000000FCu;
        // Adds COLR_PAINT_TREE for IDWriteFactory8::TranslateColorGlyphRun (rejected by IDWriteFactory4 with E_INVALIDARG)
        private const uint ColorGlyphImageFormatsMaskV8 = ColorGlyphImageFormatsMask | DWRITE_GLYPH_IMAGE_FORMATS_COLR_PAINT_TREE;
        private const uint OutlineGlyphImageFormatsMask =
            DWRITE_GLYPH_IMAGE_FORMATS_TRUETYPE |
            DWRITE_GLYPH_IMAGE_FORMATS_CFF |
            DWRITE_GLYPH_IMAGE_FORMATS_COLR;
        private const uint NonPaintTreeGlyphImageFormatsMask =
            OutlineGlyphImageFormatsMask |
            DWRITE_GLYPH_IMAGE_FORMATS_SVG |
            DWRITE_GLYPH_IMAGE_FORMATS_PNG |
            DWRITE_GLYPH_IMAGE_FORMATS_JPEG |
            DWRITE_GLYPH_IMAGE_FORMATS_TIFF |
            DWRITE_GLYPH_IMAGE_FORMATS_PREMULTIPLIED_B8G8R8A8;
        private const uint PaintTreeGlyphImageFormatsMask =
            DWRITE_GLYPH_IMAGE_FORMATS_TRUETYPE |
            DWRITE_GLYPH_IMAGE_FORMATS_CFF |
            DWRITE_GLYPH_IMAGE_FORMATS_COLR_PAINT_TREE;

        private const int DWRITE_PAINT_FEATURE_LEVEL_COLR_V1 = 2;
        private const int DWRITE_E_NOCOLOR = unchecked((int)0x8898500C);
        private const ushort DWRITE_NO_PALETTE_INDEX = 0xFFFF;

        // Vtable slot indices verified against Windows SDK dwrite_2.h / dwrite_3.h
        private const int Slot_IDWriteFactory2_GetSystemFontFallback = 26;
        private const int Slot_IDWriteFactory2_TranslateColorGlyphRun = 28;
        private const int Slot_IDWriteFactory4_TranslateColorGlyphRun = 40;
        private const int Slot_IDWriteFactory8_TranslateColorGlyphRun = 57;
        private const int Slot_IDWriteFontFallback_MapCharacters = 3;
        private const int Slot_IDWriteColorGlyphRunEnumerator_MoveNext = 3;
        private const int Slot_IDWriteColorGlyphRunEnumerator_GetCurrentRun = 4;
        private const int Slot_IDWriteColorGlyphRunEnumerator1_GetCurrentRun1 = 5;

        private static readonly object s_initLock = new object();
        private static bool s_initialized;
        private static void* s_factory2;
        private static void* s_factory4;
        private static void* s_factory8;
        private static void* s_systemFontFallback;
        private static void** s_textAnalysisSourceVtbl;

        private static readonly ConcurrentDictionary<(FontWeight, FontStyle, FontStretch), Font> s_emojiFontCache = new();
        private static readonly ConditionalWeakTable<Font, ConcurrentDictionary<int, bool>> s_colorGlyphCache = new();
        private static readonly ConditionalWeakTable<Font, StrongBox<byte>> s_fontColorTableFlags = new();

        private const byte ColorTableFlag_None = 0x00;
        private const byte ColorTableFlag_Colr = 0x01;
        private const byte ColorTableFlag_Svg = 0x02;
        private const byte ColorTableFlag_Cbdt = 0x04;
        private const byte ColorTableFlag_Sbix = 0x08;

        // DirectWrite OpenType table tags are little-endian (DWRITE_MAKE_OPENTYPE_TAG).
        private const uint DWriteTag_COLR = 0x524C4F43u; // 'COLR'
        private const uint DWriteTag_SVG = 0x20475653u;  // 'SVG '
        private const uint DWriteTag_CBDT = 0x54444243u; // 'CBDT'
        private const uint DWriteTag_sbix = 0x78696273u; // 'sbix'

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1_POINT_2F
        {
            public float x;
            public float y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DWRITE_COLOR_F
        {
            public float r;
            public float g;
            public float b;
            public float a;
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
        private struct DWRITE_GLYPH_RUN_DESCRIPTION
        {
            public char* localeName;
            public char* text;
            public uint stringLength;
            public ushort* clusterMap;
            public uint textPosition;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DWRITE_COLOR_GLYPH_RUN
        {
            public DWRITE_GLYPH_RUN glyphRun;
            public DWRITE_GLYPH_RUN_DESCRIPTION* glyphRunDescription;
            public float baselineOriginX;
            public float baselineOriginY;
            public DWRITE_COLOR_F runColor;
            public ushort paletteIndex;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DWRITE_COLOR_GLYPH_RUN1
        {
            public DWRITE_COLOR_GLYPH_RUN baseRun;
            public uint glyphImageFormat;
            public DWRITE_MEASURING_MODE measuringMode;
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

                Guid iid8 = IID_IDWriteFactory8;
                void* pFactory8 = null;
                if (unk->QueryInterface(&iid8, &pFactory8) >= 0 && pFactory8 != null)
                {
                    s_factory8 = pFactory8;
                }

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
                if (s_factory8 != null)
                {
                    D2D1_POINT_2F origin = default;
                    void** f8Vtbl = *(void***)s_factory8;
                    hr = ((delegate* unmanaged[Stdcall]<
                        void*,
                        D2D1_POINT_2F,
                        DWRITE_GLYPH_RUN*,
                        void*,
                        uint,
                        int,
                        DWRITE_MEASURING_MODE,
                        DWRITE_MATRIX*,
                        uint,
                        void**,
                        int>)f8Vtbl[Slot_IDWriteFactory8_TranslateColorGlyphRun])(
                            s_factory8,
                            origin,
                            &run,
                            null,
                            ColorGlyphImageFormatsMaskV8,
                            DWRITE_PAINT_FEATURE_LEVEL_COLR_V1,
                            DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL,
                            null,
                            0,
                            &enumerator);
                }
                else if (s_factory4 != null)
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

        private static bool FontFaceHasTable(IDWriteFontFace* fontFace, uint littleEndianTag)
        {
            void* tableData = null;
            uint tableSize = 0;
            void* tableContext = null;
            int exists = 0;

            int hr = fontFace->TryGetFontTable(littleEndianTag, &tableData, &tableSize, &tableContext, &exists);
            if (hr >= 0 && exists != 0)
            {
                fontFace->ReleaseFontTable(tableContext);
                return true;
            }

            return false;
        }

        private static byte GetFontColorTableFlags(Font font, IDWriteFontFace* fontFace)
        {
            if (s_fontColorTableFlags.TryGetValue(font, out StrongBox<byte> cached))
            {
                return cached.Value;
            }

            byte flags = ColorTableFlag_None;
            if (FontFaceHasTable(fontFace, DWriteTag_COLR)) flags |= ColorTableFlag_Colr;
            if (FontFaceHasTable(fontFace, DWriteTag_SVG))  flags |= ColorTableFlag_Svg;
            if (FontFaceHasTable(fontFace, DWriteTag_CBDT)) flags |= ColorTableFlag_Cbdt;
            if (FontFaceHasTable(fontFace, DWriteTag_sbix)) flags |= ColorTableFlag_Sbix;

            s_fontColorTableFlags.AddOrUpdate(font, new StrongBox<byte>(flags));
            return flags;
        }

        private static byte FloatToByte(float value)
        {
            if (value <= 0.0f) return 0;
            if (value >= 1.0f) return 255;
            return (byte)(value * 255.0f + 0.5f);
        }

        /// <summary>
        /// Translates a glyph run via DirectWrite's IDWriteFactory4/IDWriteFactory2::TranslateColorGlyphRun.
        /// For COLR v0 vector color fonts, returns ordered monochrome outline layers with explicit sRGB colors.
        /// For non-vector color formats (CBDT/PNG, sbix, SVG, or COLR v1-only without v0 fallback), returns
        /// <see cref="ColorGlyphRunTranslationStatus.RequiresRasterization"/> so callers can rasterize cleanly.
        /// </summary>
        internal static ColorGlyphRunTranslationStatus TranslateColorGlyphRun(
            IDWriteFactory* dwriteFactory,
            Font font,
            float fontEmSize,
            bool isSideways,
            uint bidiLevel,
            ushort[] glyphIndices,
            float[] advanceWidths,
            float[] advanceOffsets,
            float[] ascenderOffsets,
            char[] characters,
            ushort[] clusterMap,
            out ColorGlyphLayerData[] layers)
        {
            layers = null;

            if (dwriteFactory == null || font == null || fontEmSize <= 0.0f
                || glyphIndices == null || glyphIndices.Length == 0
                || advanceWidths == null || advanceWidths.Length != glyphIndices.Length)
            {
                return ColorGlyphRunTranslationStatus.NotColor;
            }

            EnsureInitialized(dwriteFactory);
            if (s_factory4 == null && s_factory2 == null)
            {
                return ColorGlyphRunTranslationStatus.NotColor;
            }

            FontFace fontFace = font.GetFontFace();
            if (fontFace == null)
            {
                return ColorGlyphRunTranslationStatus.NotColor;
            }

            try
            {
                IDWriteFontFace* rawFontFace = fontFace.DWriteFontFaceNoAddRef;
                if (rawFontFace == null)
                {
                    return ColorGlyphRunTranslationStatus.NotColor;
                }

                // Fast path: fonts with no OpenType color tables never produce color glyph layers.
                byte colorTableFlags = GetFontColorTableFlags(font, rawFontFace);
                if (colorTableFlags == ColorTableFlag_None)
                {
                    GC.KeepAlive(fontFace);
                    return ColorGlyphRunTranslationStatus.NotColor;
                }

                int glyphCount = glyphIndices.Length;
                DWRITE_GLYPH_OFFSET[] nativeOffsets = null;
                if (advanceOffsets != null && ascenderOffsets != null
                    && advanceOffsets.Length == glyphCount && ascenderOffsets.Length == glyphCount)
                {
                    nativeOffsets = new DWRITE_GLYPH_OFFSET[glyphCount];
                    for (int i = 0; i < glyphCount; i++)
                    {
                        nativeOffsets[i] = new DWRITE_GLYPH_OFFSET
                        {
                            advanceOffset = advanceOffsets[i],
                            ascenderOffset = ascenderOffsets[i],
                        };
                    }
                }

                bool hasChars = characters != null && characters.Length > 0;
                bool hasClusterMap = hasChars && clusterMap != null && clusterMap.Length == characters.Length;

                fixed (ushort* pGlyphIndices = glyphIndices)
                fixed (float* pAdvanceWidths = advanceWidths)
                fixed (DWRITE_GLYPH_OFFSET* pNativeOffsets = nativeOffsets)
                fixed (char* pCharacters = hasChars ? characters : null)
                fixed (ushort* pClusterMap = hasClusterMap ? clusterMap : null)
                {
                    DWRITE_GLYPH_RUN run = new DWRITE_GLYPH_RUN
                    {
                        fontFace = rawFontFace,
                        fontEmSize = fontEmSize,
                        glyphCount = (uint)glyphCount,
                        glyphIndices = pGlyphIndices,
                        glyphAdvances = pAdvanceWidths,
                        glyphOffsets = pNativeOffsets,
                        isSideways = isSideways ? 1 : 0,
                        bidiLevel = bidiLevel,
                    };

                    DWRITE_GLYPH_RUN_DESCRIPTION runDesc = default;
                    DWRITE_GLYPH_RUN_DESCRIPTION* pRunDesc = null;
                    if (hasChars)
                    {
                        runDesc = new DWRITE_GLYPH_RUN_DESCRIPTION
                        {
                            localeName = null,
                            text = pCharacters,
                            stringLength = (uint)characters.Length,
                            clusterMap = pClusterMap,
                            textPosition = 0,
                        };
                        pRunDesc = &runDesc;
                    }

                    void* enumerator = null;
                    bool usedFactory4 = false;
                    int hr;

                    if (s_factory4 != null)
                    {
                        usedFactory4 = true;
                        void** f4Vtbl = *(void***)s_factory4;
                        D2D1_POINT_2F origin = default;
                        // Request outline/COLR v0 + bitmap/SVG formats, excluding COLR_PAINT_TREE so
                        // dual v0/v1 fonts like Windows 11 seguiemj.ttf decompose into vector COLR v0 layers.
                        hr = ((delegate* unmanaged[Stdcall]<
                            void*,
                            D2D1_POINT_2F,
                            DWRITE_GLYPH_RUN*,
                            DWRITE_GLYPH_RUN_DESCRIPTION*,
                            uint,
                            DWRITE_MEASURING_MODE,
                            DWRITE_MATRIX*,
                            uint,
                            void**,
                            int>)f4Vtbl[Slot_IDWriteFactory4_TranslateColorGlyphRun])(
                                s_factory4,
                                origin,
                                &run,
                                pRunDesc,
                                NonPaintTreeGlyphImageFormatsMask,
                                DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL,
                                null,
                                0,
                                &enumerator);

                        if (hr == DWRITE_E_NOCOLOR && (colorTableFlags & ColorTableFlag_Colr) != 0 && s_factory8 != null)
                        {
                            // Probe for COLR v1-only glyphs that have no v0 fallback via IDWriteFactory8.
                            void* v1Enumerator = null;
                            void** f8Vtbl = *(void***)s_factory8;
                            int hrV1 = ((delegate* unmanaged[Stdcall]<
                                void*,
                                D2D1_POINT_2F,
                                DWRITE_GLYPH_RUN*,
                                DWRITE_GLYPH_RUN_DESCRIPTION*,
                                uint,
                                int,
                                DWRITE_MEASURING_MODE,
                                DWRITE_MATRIX*,
                                uint,
                                void**,
                                int>)f8Vtbl[Slot_IDWriteFactory8_TranslateColorGlyphRun])(
                                    s_factory8,
                                    origin,
                                    &run,
                                    pRunDesc,
                                    PaintTreeGlyphImageFormatsMask,
                                    DWRITE_PAINT_FEATURE_LEVEL_COLR_V1,
                                    DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL,
                                    null,
                                    0,
                                    &v1Enumerator);

                            if (v1Enumerator != null)
                            {
                                ((IUnknown*)v1Enumerator)->Release();
                            }

                            GC.KeepAlive(fontFace);
                            return (hrV1 >= 0 && v1Enumerator != null)
                                ? ColorGlyphRunTranslationStatus.RequiresRasterization
                                : ColorGlyphRunTranslationStatus.NotColor;
                        }
                    }
                    else
                    {
                        void** f2Vtbl = *(void***)s_factory2;
                        hr = ((delegate* unmanaged[Stdcall]<
                            void*,
                            float,
                            float,
                            DWRITE_GLYPH_RUN*,
                            DWRITE_GLYPH_RUN_DESCRIPTION*,
                            DWRITE_MEASURING_MODE,
                            DWRITE_MATRIX*,
                            uint,
                            void**,
                            int>)f2Vtbl[Slot_IDWriteFactory2_TranslateColorGlyphRun])(
                                s_factory2,
                                0.0f,
                                0.0f,
                                &run,
                                pRunDesc,
                                DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL,
                                null,
                                0,
                                &enumerator);
                    }

                    if (hr < 0 || enumerator == null)
                    {
                        if (enumerator != null)
                        {
                            ((IUnknown*)enumerator)->Release();
                        }

                        GC.KeepAlive(fontFace);
                        return ColorGlyphRunTranslationStatus.NotColor;
                    }

                    try
                    {
                        void** enumVtbl = *(void***)enumerator;
                        var moveNext = (delegate* unmanaged[Stdcall]<void*, int*, int>)enumVtbl[Slot_IDWriteColorGlyphRunEnumerator_MoveNext];

                        var resultList = new List<ColorGlyphLayerData>();
                        int hasRun = 0;

                        while (moveNext(enumerator, &hasRun) >= 0 && hasRun != 0)
                        {
                            DWRITE_COLOR_GLYPH_RUN* colorRun;
                            if (usedFactory4)
                            {
                                DWRITE_COLOR_GLYPH_RUN1* colorRun1 = null;
                                var getCurrentRun1 = (delegate* unmanaged[Stdcall]<void*, DWRITE_COLOR_GLYPH_RUN1**, int>)enumVtbl[Slot_IDWriteColorGlyphRunEnumerator1_GetCurrentRun1];
                                if (getCurrentRun1(enumerator, &colorRun1) < 0 || colorRun1 == null)
                                {
                                    return ColorGlyphRunTranslationStatus.RequiresRasterization;
                                }

                                if ((colorRun1->glyphImageFormat & ~OutlineGlyphImageFormatsMask) != 0)
                                {
                                    return ColorGlyphRunTranslationStatus.RequiresRasterization;
                                }

                                colorRun = &colorRun1->baseRun;
                            }
                            else
                            {
                                colorRun = null;
                                var getCurrentRun = (delegate* unmanaged[Stdcall]<void*, DWRITE_COLOR_GLYPH_RUN**, int>)enumVtbl[Slot_IDWriteColorGlyphRunEnumerator_GetCurrentRun];
                                if (getCurrentRun(enumerator, &colorRun) < 0 || colorRun == null)
                                {
                                    return ColorGlyphRunTranslationStatus.RequiresRasterization;
                                }
                            }

                            if (colorRun->glyphRun.fontFace != null && colorRun->glyphRun.fontFace != rawFontFace)
                            {
                                return ColorGlyphRunTranslationStatus.RequiresRasterization;
                            }

                            uint layerGlyphCount = colorRun->glyphRun.glyphCount;
                            if (layerGlyphCount == 0 || colorRun->glyphRun.glyphIndices == null)
                            {
                                continue;
                            }

                            bool useForeground = colorRun->paletteIndex == DWRITE_NO_PALETTE_INDEX;
                            byte a = 255, r = 0, g = 0, b = 0;
                            if (!useForeground)
                            {
                                a = FloatToByte(colorRun->runColor.a);
                                if (a == 0)
                                {
                                    continue;
                                }
                                r = FloatToByte(colorRun->runColor.r);
                                g = FloatToByte(colorRun->runColor.g);
                                b = FloatToByte(colorRun->runColor.b);
                            }

                            int count = checked((int)layerGlyphCount);
                            ushort[] layerIndices = new ushort[count];
                            new ReadOnlySpan<ushort>(colorRun->glyphRun.glyphIndices, count).CopyTo(layerIndices);

                            float[] layerAdvances = new float[count];
                            if (colorRun->glyphRun.glyphAdvances != null)
                            {
                                new ReadOnlySpan<float>(colorRun->glyphRun.glyphAdvances, count).CopyTo(layerAdvances);
                            }

                            float[] layerAdvOffsets = null;
                            float[] layerAscOffsets = null;
                            if (colorRun->glyphRun.glyphOffsets != null)
                            {
                                layerAdvOffsets = new float[count];
                                layerAscOffsets = new float[count];
                                DWRITE_GLYPH_OFFSET* srcOffsets = colorRun->glyphRun.glyphOffsets;
                                for (int i = 0; i < count; i++)
                                {
                                    layerAdvOffsets[i] = srcOffsets[i].advanceOffset;
                                    layerAscOffsets[i] = srcOffsets[i].ascenderOffset;
                                }
                            }

                            char[] layerChars = null;
                            ushort[] layerClusterMap = null;
                            uint layerTextPos = 0;
                            uint layerStringLen = 0;

                            DWRITE_GLYPH_RUN_DESCRIPTION* layerDesc = colorRun->glyphRunDescription;
                            if (hasChars && layerDesc != null && layerDesc->text != null
                                && layerDesc->stringLength > 0 && layerDesc->stringLength <= (uint)characters.Length)
                            {
                                int strLen = (int)layerDesc->stringLength;
                                layerTextPos = layerDesc->textPosition;
                                layerStringLen = layerDesc->stringLength;
                                layerChars = new char[strLen];
                                new ReadOnlySpan<char>(layerDesc->text, strLen).CopyTo(layerChars);

                                if (layerDesc->clusterMap != null)
                                {
                                    layerClusterMap = new ushort[strLen];
                                    new ReadOnlySpan<ushort>(layerDesc->clusterMap, strLen).CopyTo(layerClusterMap);
                                }
                            }

                            resultList.Add(new ColorGlyphLayerData(
                                layerIndices,
                                layerAdvances,
                                layerAdvOffsets,
                                layerAscOffsets,
                                colorRun->baselineOriginX,
                                colorRun->baselineOriginY,
                                useForeground,
                                a, r, g, b,
                                layerChars,
                                layerClusterMap,
                                layerTextPos,
                                layerStringLen));
                        }

                        layers = resultList.ToArray();
                        return ColorGlyphRunTranslationStatus.VectorLayers;
                    }
                    finally
                    {
                        ((IUnknown*)enumerator)->Release();
                        GC.KeepAlive(fontFace);
                    }
                }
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
