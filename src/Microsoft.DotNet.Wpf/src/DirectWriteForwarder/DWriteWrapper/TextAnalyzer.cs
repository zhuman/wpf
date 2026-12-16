// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Media;
using MS.Internal.Text.TextInterface.Generics;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    internal unsafe delegate int CreateTextAnalysisSource(
        char* text,
        uint length,
        char* culture,
        void* factory,
        bool isRightToLeft,
        char* numberCulture,
        bool ignoreUserOverride,
        uint numberSubstitutionMethod,
        void** ppTextAnalysisSource);

    internal unsafe delegate void* CreateTextAnalysisSink();

    internal unsafe delegate void* GetScriptAnalysisList(void* textAnalysisSink);

    internal unsafe delegate void* GetNumberSubstitutionList(void* textAnalysisSink);

    internal sealed unsafe class TextAnalyzer
    {
        internal const char CharHyphen = '\x002d';

        private readonly NativeIUnknownWrapper<IDWriteTextAnalyzer> _textAnalyzer;

        internal TextAnalyzer(IDWriteTextAnalyzer* textAnalyzer)
        {
            _textAnalyzer = new NativeIUnknownWrapper<IDWriteTextAnalyzer>(textAnalyzer);
        }

        private static void ReleaseItemizationNativeResources(
            ref IDWriteFactory* pFactory,
            ref IDWriteTextAnalyzer* pTextAnalyzer,
            ref IDWriteTextAnalysisSource* pTextAnalysisSource,
            ref IDWriteTextAnalysisSink* pTextAnalysisSink)
        {
            if (pFactory != null)
            {
                pFactory->Release();
                pFactory = null;
            }
            if (pTextAnalyzer != null)
            {
                pTextAnalyzer->Release();
                pTextAnalyzer = null;
            }
            if (pTextAnalysisSource != null)
            {
                pTextAnalysisSource->Release();
                pTextAnalysisSource = null;
            }
            if (pTextAnalysisSink != null)
            {
                pTextAnalysisSink->Release();
                pTextAnalysisSink = null;
            }
        }

        internal static IList<Span> Itemize(
            char* text,
            uint length,
            CultureInfo culture,
            IDWriteFactory* pDWriteFactory,
            bool isRightToLeftParagraph,
            CultureInfo numberCulture,
            bool ignoreUserOverride,
            uint numberSubstitutionMethod,
            IClassification classificationUtility,
            CreateTextAnalysisSink pfnCreateTextAnalysisSink,
            GetScriptAnalysisList pfnGetScriptAnalysisList,
            GetNumberSubstitutionList pfnGetNumberSubstitutionList,
            CreateTextAnalysisSource pfnCreateTextAnalysisSource)
        {
            if (length > 0)
            {
                IDWriteTextAnalyzer* pTextAnalyzer = null;
                IDWriteTextAnalysisSink* pTextAnalysisSink = null;
                IDWriteTextAnalysisSource* pTextAnalysisSource = null;

                pDWriteFactory->AddRef();
                try
                {
                    int hr = pDWriteFactory->CreateTextAnalyzer(&pTextAnalyzer);
                    Util.ConvertHresultToException(hr);

                    string numberCultureTag = numberCulture?.IetfLanguageTag;
                    string cultureTag = culture.IetfLanguageTag;

                    fixed (char* pNumberSubstitutionLocaleName = numberCultureTag)
                    fixed (char* pCultureName = cultureTag)
                    {
                        void* pSource = null;
                        hr = pfnCreateTextAnalysisSource(
                            text,
                            length,
                            pCultureName,
                            pDWriteFactory,
                            isRightToLeftParagraph,
                            pNumberSubstitutionLocaleName,
                            ignoreUserOverride,
                            numberSubstitutionMethod,
                            &pSource);
                        pTextAnalysisSource = (IDWriteTextAnalysisSource*)pSource;
                        Util.ConvertHresultToException(hr);
                    }

                    pTextAnalysisSink = (IDWriteTextAnalysisSink*)pfnCreateTextAnalysisSink();

                    hr = pTextAnalyzer->AnalyzeScript(
                        pTextAnalysisSource,
                        0,
                        length,
                        pTextAnalysisSink);
                    Util.ConvertHresultToException(hr);

                    hr = pTextAnalyzer->AnalyzeNumberSubstitution(
                        pTextAnalysisSource,
                        0,
                        length,
                        pTextAnalysisSink);
                    Util.ConvertHresultToException(hr);

                    DWriteScriptAnalysisNode* dwriteScriptAnalysisNode =
                        (DWriteScriptAnalysisNode*)pfnGetScriptAnalysisList(pTextAnalysisSink);
                    DWriteNumberSubstitutionNode* dwriteNumberSubstitutionNode =
                        (DWriteNumberSubstitutionNode*)pfnGetNumberSubstitutionList(pTextAnalysisSink);

                    TextItemizer textItemizer = new TextItemizer(dwriteScriptAnalysisNode, dwriteNumberSubstitutionNode);

                    return AnalyzeExtendedAndItemize(textItemizer, text, length, numberCulture, classificationUtility);
                }
                finally
                {
                    ReleaseItemizationNativeResources(
                        ref pDWriteFactory,
                        ref pTextAnalyzer,
                        ref pTextAnalysisSource,
                        ref pTextAnalysisSink);
                }
            }
            else
            {
                return null;
            }
        }

        private static IList<Span> AnalyzeExtendedAndItemize(
            TextItemizer textItemizer,
            char* text,
            uint length,
            CultureInfo numberCulture,
            IClassification classification)
        {
            byte* pCharAttribute = (byte*)NativeMemory.Alloc(length);
            try
            {
                AnalyzeExtendedCharactersAndDigits(text, length, textItemizer, pCharAttribute, numberCulture, classification);
                return textItemizer.Itemize(numberCulture, pCharAttribute, length);
            }
            finally
            {
                NativeMemory.Free(pCharAttribute);
            }
        }

        private static bool IsKeycapDigit(char* text, uint index, uint length)
        {
            char c = text[index];
            if (c < '0' || c > '9')
            {
                return false;
            }

            if (index + 1 < length && text[index + 1] == '\u20E3')
            {
                return true;
            }

            if (index + 2 < length && text[index + 1] == '\uFE0F' && text[index + 2] == '\u20E3')
            {
                return true;
            }

            return false;
        }

        internal static void AnalyzeExtendedCharactersAndDigits(
            char* text,
            uint length,
            TextItemizer textItemizer,
            byte* pCharAttribute,
            CultureInfo numberCulture,
            IClassification classificationUtility)
        {
            classificationUtility.GetCharAttribute(
                text[0],
                out bool isCombining,
                out bool needsCaretInfo,
                out bool isIndic,
                out bool isDigit,
                out bool isLatin,
                out bool isStrong);

            if (isDigit && IsKeycapDigit(text, 0, length))
            {
                isDigit = false;
            }

            bool isExtended = ItemizerHelper.IsExtendedCharacter(text[0]);

            uint isDigitRangeStart = 0;
            bool previousIsDigitValue = numberCulture != null && isDigit;

            pCharAttribute[0] = (byte)(
                (isCombining ? CharAttribute.Enum.IsCombining : CharAttribute.Enum.None) |
                (needsCaretInfo ? CharAttribute.Enum.NeedsCaretInfo : CharAttribute.Enum.None) |
                (isLatin ? CharAttribute.Enum.IsLatin : CharAttribute.Enum.None) |
                (isIndic ? CharAttribute.Enum.IsIndic : CharAttribute.Enum.None) |
                (isStrong ? CharAttribute.Enum.IsStrong : CharAttribute.Enum.None) |
                (isExtended ? CharAttribute.Enum.IsExtended : CharAttribute.Enum.None));

            uint i;
            for (i = 1; i < length; ++i)
            {
                classificationUtility.GetCharAttribute(
                    text[i],
                    out isCombining,
                    out needsCaretInfo,
                    out isIndic,
                    out isDigit,
                    out isLatin,
                    out isStrong);

                if (isDigit && IsKeycapDigit(text, i, length))
                {
                    isDigit = false;
                }

                isExtended = ItemizerHelper.IsExtendedCharacter(text[i]);

                pCharAttribute[i] = (byte)(
                    (isCombining ? CharAttribute.Enum.IsCombining : CharAttribute.Enum.None) |
                    (needsCaretInfo ? CharAttribute.Enum.NeedsCaretInfo : CharAttribute.Enum.None) |
                    (isLatin ? CharAttribute.Enum.IsLatin : CharAttribute.Enum.None) |
                    (isIndic ? CharAttribute.Enum.IsIndic : CharAttribute.Enum.None) |
                    (isStrong ? CharAttribute.Enum.IsStrong : CharAttribute.Enum.None) |
                    (isExtended ? CharAttribute.Enum.IsExtended : CharAttribute.Enum.None));

                bool currentIsDigitValue = numberCulture != null && isDigit;
                if (previousIsDigitValue != currentIsDigitValue)
                {
                    textItemizer.SetIsDigit(isDigitRangeStart, i - isDigitRangeStart, previousIsDigitValue);
                    isDigitRangeStart = i;
                    previousIsDigitValue = currentIsDigitValue;
                }
            }

            textItemizer.SetIsDigit(isDigitRangeStart, i - isDigitRangeStart, previousIsDigitValue);
        }

        private void GetBlankGlyphsForControlCharacters(
            char* pTextString,
            uint textLength,
            FontFace fontFace,
            ushort blankGlyphIndex,
            uint maxGlyphCount,
            ushort* clusterMap,
            ushort* glyphIndices,
            int* pfCanGlyphAlone,
            out uint actualGlyphCount)
        {
            actualGlyphCount = textLength;
            if (maxGlyphCount < textLength)
            {
                return;
            }

            if (textLength > ushort.MaxValue)
            {
                Util.ConvertHresultToException(HResults.E_INVALIDARG);
            }

            ushort textLengthShort = (ushort)textLength;
            uint softHyphen = CharHyphen;
            ushort hyphenGlyphIndex = 0;

            for (ushort i = 0; i < textLengthShort; ++i)
            {
                if (pTextString[i] == CharHyphen)
                {
                    if (hyphenGlyphIndex == 0)
                    {
                        int hr = fontFace.DWriteFontFaceNoAddRef->GetGlyphIndices(
                            &softHyphen,
                            1,
                            &hyphenGlyphIndex);
                        GC.KeepAlive(fontFace);
                        Util.ConvertHresultToException(hr);
                    }
                    glyphIndices[i] = hyphenGlyphIndex;
                }
                else
                {
                    glyphIndices[i] = blankGlyphIndex;
                }

                clusterMap[i] = i;
                if (pfCanGlyphAlone != null)
                {
                    pfCanGlyphAlone[i] = 1;
                }
            }
        }

        internal void GetGlyphs(
            char* textString,
            uint textLength,
            Font font,
            ushort blankGlyphIndex,
            bool isSideways,
            bool isRightToLeft,
            CultureInfo cultureInfo,
            DWriteFontFeature[][] features,
            uint[] featureRangeLengths,
            uint maxGlyphCount,
            TextFormattingMode textFormattingMode,
            ItemProps itemProps,
            ushort* clusterMap,
            ushort* textProps,
            ushort* glyphIndices,
            uint* glyphProps,
            int* pfCanGlyphAlone,
            out uint actualGlyphCount)
        {
            Invariant.Assert(itemProps.ScriptAnalysis != null);

            if (GetScriptShapes(itemProps) != DWRITE_SCRIPT_SHAPES.DWRITE_SCRIPT_SHAPES_DEFAULT)
            {
                FontFace fontFace = font.GetFontFace();
                try
                {
                    GetBlankGlyphsForControlCharacters(
                        textString,
                        textLength,
                        fontFace,
                        blankGlyphIndex,
                        maxGlyphCount,
                        clusterMap,
                        glyphIndices,
                        pfCanGlyphAlone,
                        out actualGlyphCount);
                }
                finally
                {
                    fontFace.Release();
                }
            }
            else
            {
                string localeName = cultureInfo.IetfLanguageTag;
                uint featureRanges = 0;
                GCHandle[] dwriteFontFeaturesGCHandles = null;
                DWRITE_TYPOGRAPHIC_FEATURES* dwriteTypographicFeaturesStorage = null;
                DWRITE_TYPOGRAPHIC_FEATURES** dwriteTypographicFeatures = null;

                if (features != null)
                {
                    featureRanges = (uint)featureRangeLengths.Length;
                    dwriteFontFeaturesGCHandles = new GCHandle[featureRanges];
                    dwriteTypographicFeaturesStorage = (DWRITE_TYPOGRAPHIC_FEATURES*)NativeMemory.Alloc(checked((nuint)featureRanges * (nuint)sizeof(DWRITE_TYPOGRAPHIC_FEATURES)));
                    dwriteTypographicFeatures = (DWRITE_TYPOGRAPHIC_FEATURES**)NativeMemory.Alloc(checked((nuint)featureRanges * (nuint)sizeof(DWRITE_TYPOGRAPHIC_FEATURES*)));
                }

                FontFace fontFace = font.GetFontFace();
                try
                {
                    if (features != null)
                    {
                        for (uint i = 0; i < featureRanges; ++i)
                        {
                            dwriteFontFeaturesGCHandles[i] = GCHandle.Alloc(features[i], GCHandleType.Pinned);
                            dwriteTypographicFeaturesStorage[i].features = (DWRITE_FONT_FEATURE*)dwriteFontFeaturesGCHandles[i].AddrOfPinnedObject().ToPointer();
                            dwriteTypographicFeaturesStorage[i].featureCount = (uint)features[i].Length;
                            dwriteTypographicFeatures[i] = &dwriteTypographicFeaturesStorage[i];
                        }
                    }

                    uint glyphCount = 0;
                    int hr;

                    fixed (char* pLocaleName = localeName)
                    fixed (uint* pFeatureRangeLengths = featureRangeLengths)
                    {
                        hr = _textAnalyzer.Value->GetGlyphs(
                            textString,
                            textLength,
                            fontFace.DWriteFontFaceNoAddRef,
                            isSideways ? 1 : 0,
                            isRightToLeft ? 1 : 0,
                            (DWRITE_SCRIPT_ANALYSIS*)itemProps.ScriptAnalysis,
                            pLocaleName,
                            (IDWriteNumberSubstitution*)itemProps.NumberSubstitutionNoAddRef,
                            dwriteTypographicFeatures,
                            pFeatureRangeLengths,
                            featureRanges,
                            maxGlyphCount,
                            clusterMap,
                            (DWRITE_SHAPING_TEXT_PROPERTIES*)textProps,
                            glyphIndices,
                            (DWRITE_SHAPING_GLYPH_PROPERTIES*)glyphProps,
                            &glyphCount);

                        if (hr == HResults.E_INVALIDARG)
                        {
                            hr = _textAnalyzer.Value->GetGlyphs(
                                textString,
                                textLength,
                                fontFace.DWriteFontFaceNoAddRef,
                                isSideways ? 1 : 0,
                                isRightToLeft ? 1 : 0,
                                (DWRITE_SCRIPT_ANALYSIS*)itemProps.ScriptAnalysis,
                                null,
                                (IDWriteNumberSubstitution*)itemProps.NumberSubstitutionNoAddRef,
                                dwriteTypographicFeatures,
                                pFeatureRangeLengths,
                                featureRanges,
                                maxGlyphCount,
                                clusterMap,
                                (DWRITE_SHAPING_TEXT_PROPERTIES*)textProps,
                                glyphIndices,
                                (DWRITE_SHAPING_GLYPH_PROPERTIES*)glyphProps,
                                &glyphCount);
                        }
                    }

                    GC.KeepAlive(fontFace);
                    GC.KeepAlive(itemProps);
                    GC.KeepAlive(_textAnalyzer);

                    if (hr == HResults.HRESULT_ERROR_INSUFFICIENT_BUFFER)
                    {
                        actualGlyphCount = 27 * maxGlyphCount / 8 + 76;
                    }
                    else
                    {
                        Util.ConvertHresultToException(hr);
                        if (pfCanGlyphAlone != null)
                        {
                            DWRITE_SHAPING_TEXT_PROPERTIES* pShapingTextProps = (DWRITE_SHAPING_TEXT_PROPERTIES*)textProps;
                            for (uint i = 0; i < textLength; ++i)
                            {
                                pfCanGlyphAlone[i] = pShapingTextProps[i].isShapedAlone > 0 ? 1 : 0;
                            }
                        }

                        actualGlyphCount = glyphCount;
                    }
                }
                finally
                {
                    if (dwriteFontFeaturesGCHandles != null)
                    {
                        for (uint i = 0; i < featureRanges; ++i)
                        {
                            if (dwriteFontFeaturesGCHandles[i].IsAllocated)
                            {
                                dwriteFontFeaturesGCHandles[i].Free();
                            }
                        }
                    }

                    fontFace.Release();
                    if (dwriteTypographicFeatures != null)
                    {
                        NativeMemory.Free(dwriteTypographicFeatures);
                    }
                    if (dwriteTypographicFeaturesStorage != null)
                    {
                        NativeMemory.Free(dwriteTypographicFeaturesStorage);
                    }
                }
            }
        }

        private void GetGlyphPlacementsForControlCharacters(
            char* pTextString,
            uint textLength,
            Font font,
            TextFormattingMode textFormattingMode,
            double fontEmSize,
            double scalingFactor,
            bool isSideways,
            float pixelsPerDip,
            uint glyphCount,
            ushort* pGlyphIndices,
            int* glyphAdvances,
            out GlyphOffset[] glyphOffsets)
        {
            if (glyphCount != textLength)
            {
                Util.ConvertHresultToException(HResults.E_INVALIDARG);
            }

            glyphOffsets = new GlyphOffset[textLength];
            FontFace fontFace = font.GetFontFace();

            try
            {
                int hyphenAdvanceWidth = -1;
                for (uint i = 0; i < textLength; ++i)
                {
                    if (pTextString[i] == CharHyphen)
                    {
                        if (hyphenAdvanceWidth == -1)
                        {
                            DWRITE_GLYPH_METRICS glyphMetrics;
                            int hr;

                            if (textFormattingMode == TextFormattingMode.Ideal)
                            {
                                hr = fontFace.DWriteFontFaceNoAddRef->GetDesignGlyphMetrics(
                                    pGlyphIndices + i,
                                    1,
                                    &glyphMetrics);
                            }
                            else
                            {
                                hr = fontFace.DWriteFontFaceNoAddRef->GetGdiCompatibleGlyphMetrics(
                                    (float)fontEmSize,
                                    pixelsPerDip,
                                    null,
                                    textFormattingMode != TextFormattingMode.Display ? 1 : 0,
                                    pGlyphIndices + i,
                                    1,
                                    &glyphMetrics,
                                    isSideways ? 1 : 0);
                            }

                            GC.KeepAlive(fontFace);
                            Util.ConvertHresultToException(hr);
                            double approximatedHyphenAW = Math.Round(glyphMetrics.advanceWidth * fontEmSize / font.Metrics.DesignUnitsPerEm * pixelsPerDip) / pixelsPerDip;
                            hyphenAdvanceWidth = (int)Math.Round(approximatedHyphenAW * scalingFactor);
                        }

                        glyphAdvances[i] = hyphenAdvanceWidth;
                    }
                    else
                    {
                        glyphAdvances[i] = 0;
                    }

                    glyphOffsets[i].du = 0;
                    glyphOffsets[i].dv = 0;
                }
            }
            finally
            {
                fontFace.Release();
            }
        }

        internal void GetGlyphPlacements(
            char* textString,
            ushort* clusterMap,
            ushort* textProps,
            uint textLength,
            ushort* glyphIndices,
            uint* glyphProps,
            uint glyphCount,
            Font font,
            double fontEmSize,
            double scalingFactor,
            bool isSideways,
            bool isRightToLeft,
            CultureInfo cultureInfo,
            DWriteFontFeature[][] features,
            uint[] featureRangeLengths,
            TextFormattingMode textFormattingMode,
            ItemProps itemProps,
            float pixelsPerDip,
            int* glyphAdvances,
            out GlyphOffset[] glyphOffsets)
        {
            Invariant.Assert(itemProps.ScriptAnalysis != null);

            if (GetScriptShapes(itemProps) != DWRITE_SCRIPT_SHAPES.DWRITE_SCRIPT_SHAPES_DEFAULT)
            {
                GetGlyphPlacementsForControlCharacters(
                    textString,
                    textLength,
                    font,
                    textFormattingMode,
                    fontEmSize,
                    scalingFactor,
                    isSideways,
                    pixelsPerDip,
                    glyphCount,
                    glyphIndices,
                    glyphAdvances,
                    out glyphOffsets);
            }
            else
            {
                float* dwriteGlyphAdvances = (float*)NativeMemory.Alloc(checked((nuint)glyphCount * sizeof(float)));
                DWRITE_GLYPH_OFFSET* dwriteGlyphOffsets = (DWRITE_GLYPH_OFFSET*)NativeMemory.Alloc(checked((nuint)glyphCount * (nuint)sizeof(DWRITE_GLYPH_OFFSET)));

                GCHandle[] dwriteFontFeaturesGCHandles = null;
                uint featureRanges = 0;
                DWRITE_TYPOGRAPHIC_FEATURES* dwriteTypographicFeaturesStorage = null;
                DWRITE_TYPOGRAPHIC_FEATURES** dwriteTypographicFeatures = null;

                if (features != null)
                {
                    featureRanges = (uint)featureRangeLengths.Length;
                    dwriteFontFeaturesGCHandles = new GCHandle[featureRanges];
                    dwriteTypographicFeaturesStorage = (DWRITE_TYPOGRAPHIC_FEATURES*)NativeMemory.Alloc(checked((nuint)featureRanges * (nuint)sizeof(DWRITE_TYPOGRAPHIC_FEATURES)));
                    dwriteTypographicFeatures = (DWRITE_TYPOGRAPHIC_FEATURES**)NativeMemory.Alloc(checked((nuint)featureRanges * (nuint)sizeof(DWRITE_TYPOGRAPHIC_FEATURES*)));
                }

                FontFace fontFace = font.GetFontFace();
                try
                {
                    string localeName = cultureInfo.IetfLanguageTag;
                    DWRITE_MATRIX transform = InternalFactory.GetIdentityTransform();

                    if (features != null)
                    {
                        for (uint i = 0; i < featureRanges; ++i)
                        {
                            dwriteFontFeaturesGCHandles[i] = GCHandle.Alloc(features[i], GCHandleType.Pinned);
                            dwriteTypographicFeaturesStorage[i].features = (DWRITE_FONT_FEATURE*)dwriteFontFeaturesGCHandles[i].AddrOfPinnedObject().ToPointer();
                            dwriteTypographicFeaturesStorage[i].featureCount = (uint)features[i].Length;
                            dwriteTypographicFeatures[i] = &dwriteTypographicFeaturesStorage[i];
                        }
                    }

                    float fontEmSizeFloat = (float)fontEmSize;
                    int hr;

                    fixed (char* pLocaleName = localeName)
                    fixed (uint* pFeatureRangeLengths = featureRangeLengths)
                    {
                        if (textFormattingMode == TextFormattingMode.Ideal)
                        {
                            hr = _textAnalyzer.Value->GetGlyphPlacements(
                                textString,
                                clusterMap,
                                (DWRITE_SHAPING_TEXT_PROPERTIES*)textProps,
                                textLength,
                                glyphIndices,
                                (DWRITE_SHAPING_GLYPH_PROPERTIES*)glyphProps,
                                glyphCount,
                                fontFace.DWriteFontFaceNoAddRef,
                                fontEmSizeFloat,
                                isSideways ? 1 : 0,
                                isRightToLeft ? 1 : 0,
                                (DWRITE_SCRIPT_ANALYSIS*)itemProps.ScriptAnalysis,
                                pLocaleName,
                                dwriteTypographicFeatures,
                                pFeatureRangeLengths,
                                featureRanges,
                                dwriteGlyphAdvances,
                                dwriteGlyphOffsets);

                            if (hr == HResults.E_INVALIDARG)
                            {
                                hr = _textAnalyzer.Value->GetGlyphPlacements(
                                    textString,
                                    clusterMap,
                                    (DWRITE_SHAPING_TEXT_PROPERTIES*)textProps,
                                    textLength,
                                    glyphIndices,
                                    (DWRITE_SHAPING_GLYPH_PROPERTIES*)glyphProps,
                                    glyphCount,
                                    fontFace.DWriteFontFaceNoAddRef,
                                    fontEmSizeFloat,
                                    isSideways ? 1 : 0,
                                    isRightToLeft ? 1 : 0,
                                    (DWRITE_SCRIPT_ANALYSIS*)itemProps.ScriptAnalysis,
                                    null,
                                    dwriteTypographicFeatures,
                                    pFeatureRangeLengths,
                                    featureRanges,
                                    dwriteGlyphAdvances,
                                    dwriteGlyphOffsets);
                            }
                        }
                        else
                        {
                            Debug.Assert(textFormattingMode == TextFormattingMode.Display);

                            hr = _textAnalyzer.Value->GetGdiCompatibleGlyphPlacements(
                                textString,
                                clusterMap,
                                (DWRITE_SHAPING_TEXT_PROPERTIES*)textProps,
                                textLength,
                                glyphIndices,
                                (DWRITE_SHAPING_GLYPH_PROPERTIES*)glyphProps,
                                glyphCount,
                                fontFace.DWriteFontFaceNoAddRef,
                                fontEmSizeFloat,
                                pixelsPerDip,
                                &transform,
                                0,
                                isSideways ? 1 : 0,
                                isRightToLeft ? 1 : 0,
                                (DWRITE_SCRIPT_ANALYSIS*)itemProps.ScriptAnalysis,
                                pLocaleName,
                                dwriteTypographicFeatures,
                                pFeatureRangeLengths,
                                featureRanges,
                                dwriteGlyphAdvances,
                                dwriteGlyphOffsets);

                            if (hr == HResults.E_INVALIDARG)
                            {
                                hr = _textAnalyzer.Value->GetGdiCompatibleGlyphPlacements(
                                    textString,
                                    clusterMap,
                                    (DWRITE_SHAPING_TEXT_PROPERTIES*)textProps,
                                    textLength,
                                    glyphIndices,
                                    (DWRITE_SHAPING_GLYPH_PROPERTIES*)glyphProps,
                                    glyphCount,
                                    fontFace.DWriteFontFaceNoAddRef,
                                    fontEmSizeFloat,
                                    pixelsPerDip,
                                    &transform,
                                    0,
                                    isSideways ? 1 : 0,
                                    isRightToLeft ? 1 : 0,
                                    (DWRITE_SCRIPT_ANALYSIS*)itemProps.ScriptAnalysis,
                                    null,
                                    dwriteTypographicFeatures,
                                    pFeatureRangeLengths,
                                    featureRanges,
                                    dwriteGlyphAdvances,
                                    dwriteGlyphOffsets);
                            }
                        }
                    }

                    GC.KeepAlive(fontFace);
                    GC.KeepAlive(itemProps);
                    GC.KeepAlive(_textAnalyzer);

                    glyphOffsets = new GlyphOffset[glyphCount];
                    if (textFormattingMode == TextFormattingMode.Ideal)
                    {
                        for (uint i = 0; i < glyphCount; ++i)
                        {
                            glyphAdvances[i] = (int)Math.Round(dwriteGlyphAdvances[i] * fontEmSize * scalingFactor / fontEmSizeFloat);
                            glyphOffsets[i].du = (int)(dwriteGlyphOffsets[i].advanceOffset * scalingFactor);
                            glyphOffsets[i].dv = (int)(dwriteGlyphOffsets[i].ascenderOffset * scalingFactor);
                        }
                    }
                    else
                    {
                        for (uint i = 0; i < glyphCount; ++i)
                        {
                            glyphAdvances[i] = (int)Math.Round(dwriteGlyphAdvances[i] * scalingFactor);
                            glyphOffsets[i].du = (int)(dwriteGlyphOffsets[i].advanceOffset * scalingFactor);
                            glyphOffsets[i].dv = (int)(dwriteGlyphOffsets[i].ascenderOffset * scalingFactor);
                        }
                    }

                    Util.ConvertHresultToException(hr);
                }
                finally
                {
                    if (dwriteFontFeaturesGCHandles != null)
                    {
                        for (uint i = 0; i < featureRanges; ++i)
                        {
                            if (dwriteFontFeaturesGCHandles[i].IsAllocated)
                            {
                                dwriteFontFeaturesGCHandles[i].Free();
                            }
                        }
                    }

                    fontFace.Release();

                    if (dwriteGlyphAdvances != null)
                    {
                        NativeMemory.Free(dwriteGlyphAdvances);
                    }
                    if (dwriteGlyphOffsets != null)
                    {
                        NativeMemory.Free(dwriteGlyphOffsets);
                    }
                    if (dwriteTypographicFeatures != null)
                    {
                        NativeMemory.Free(dwriteTypographicFeatures);
                    }
                    if (dwriteTypographicFeaturesStorage != null)
                    {
                        NativeMemory.Free(dwriteTypographicFeaturesStorage);
                    }
                }
            }
        }

        internal void GetGlyphsAndTheirPlacements(
            char* textString,
            uint textLength,
            Font font,
            ushort blankGlyphIndex,
            bool isSideways,
            bool isRightToLeft,
            CultureInfo cultureInfo,
            DWriteFontFeature[][] features,
            uint[] featureRangeLengths,
            double fontEmSize,
            double scalingFactor,
            float pixelsPerDip,
            TextFormattingMode textFormattingMode,
            ItemProps itemProps,
            out ushort[] clusterMap,
            out ushort[] glyphIndices,
            out int[] glyphAdvances,
            out GlyphOffset[] glyphOffsets)
        {
            uint maxGlyphCount = 3 * textLength;
            clusterMap = new ushort[textLength];

            DWRITE_SHAPING_TEXT_PROPERTIES* textProps = (DWRITE_SHAPING_TEXT_PROPERTIES*)NativeMemory.Alloc(checked((nuint)textLength * (nuint)sizeof(DWRITE_SHAPING_TEXT_PROPERTIES)));
            DWRITE_SHAPING_GLYPH_PROPERTIES* glyphProps = null;
            ushort* glyphIndicesNative = null;

            try
            {
                fixed (ushort* pClusterMap = clusterMap)
                {
                    uint actualGlyphCount = maxGlyphCount + 1;

                    while (actualGlyphCount > maxGlyphCount)
                    {
                        maxGlyphCount = actualGlyphCount;
                        if (glyphProps != null)
                        {
                            NativeMemory.Free(glyphProps);
                            glyphProps = null;
                        }
                        glyphProps = (DWRITE_SHAPING_GLYPH_PROPERTIES*)NativeMemory.Alloc(checked((nuint)maxGlyphCount * (nuint)sizeof(DWRITE_SHAPING_GLYPH_PROPERTIES)));

                        if (glyphIndicesNative != null)
                        {
                            NativeMemory.Free(glyphIndicesNative);
                            glyphIndicesNative = null;
                        }
                        glyphIndicesNative = (ushort*)NativeMemory.Alloc(checked((nuint)maxGlyphCount * sizeof(ushort)));

                        GetGlyphs(
                            textString,
                            textLength,
                            font,
                            blankGlyphIndex,
                            isSideways,
                            isRightToLeft,
                            cultureInfo,
                            features,
                            featureRangeLengths,
                            maxGlyphCount,
                            textFormattingMode,
                            itemProps,
                            pClusterMap,
                            (ushort*)textProps,
                            glyphIndicesNative,
                            (uint*)glyphProps,
                            null,
                            out actualGlyphCount);
                    }

                    glyphIndices = new ushort[actualGlyphCount];
                    new ReadOnlySpan<ushort>(glyphIndicesNative, checked((int)actualGlyphCount)).CopyTo(glyphIndices);

                    glyphAdvances = new int[actualGlyphCount];
                    fixed (int* pGlyphAdvances = glyphAdvances)
                    {
                        GetGlyphPlacements(
                            textString,
                            pClusterMap,
                            (ushort*)textProps,
                            textLength,
                            glyphIndicesNative,
                            (uint*)glyphProps,
                            actualGlyphCount,
                            font,
                            fontEmSize,
                            scalingFactor,
                            isSideways,
                            isRightToLeft,
                            cultureInfo,
                            features,
                            featureRangeLengths,
                            textFormattingMode,
                            itemProps,
                            pixelsPerDip,
                            pGlyphAdvances,
                            out glyphOffsets);
                    }
                }
            }
            finally
            {
                NativeMemory.Free(textProps);
                if (glyphProps != null)
                {
                    NativeMemory.Free(glyphProps);
                }
                if (glyphIndicesNative != null)
                {
                    NativeMemory.Free(glyphIndicesNative);
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static DWRITE_SCRIPT_SHAPES GetScriptShapes(ItemProps itemProps)
        {
            return ((DWRITE_SCRIPT_ANALYSIS*)itemProps.ScriptAnalysis)->shapes;
        }
    }
}
