// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using static MS.Internal.TtfDelta.TtfAcc;
using static MS.Internal.TtfDelta.TtfConst;
using static MS.Internal.TtfDelta.TtfControlTables;
using static MS.Internal.TtfDelta.TtfError;
using static MS.Internal.TtfDelta.TtfSafeChecks;
using static MS.Internal.TtfDelta.TtfTabl1;
using static MS.Internal.TtfDelta.TtfTable;

namespace MS.Internal.TtfDelta
{
    internal static unsafe class MtxCalc
    {
        private static short GetGlyphStats(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ushort usGlyphIdx,
            short* psnContours,
            ushort* pusnPoints,
            ushort* pusnInstructions,
            ushort indexToLocFormat,
            uint ulLocaOffset,
            uint ulGlyfOffset,
            out bool bStatus)
        {
            *psnContours = 0;
            *pusnPoints = 0;
            *pusnInstructions = 0;
            bStatus = false;

            GLYF_HEADER glyfHeader;
            uint ulOffset;
            ushort usLength;
            short errCode;
            if ((errCode = GetGlyphHeader(pInputBufferInfo, usGlyphIdx, indexToLocFormat, ulLocaOffset, ulGlyfOffset, &glyfHeader, &ulOffset, &usLength)) != NO_ERROR)
                return errCode;
            if (usLength == 0)
                return NO_ERROR;

            *psnContours = glyfHeader.numberOfContours;
            if (*psnContours > 0)
            {
                uint ulLastPointOffset = ulOffset + GetGenericSize(GLYF_HEADER_CONTROL) + (uint)((*psnContours - 1) * sizeof(ushort));
                if ((errCode = ReadWord(pInputBufferInfo, pusnPoints, ulLastPointOffset)) != NO_ERROR)
                    return errCode;
                (*pusnPoints)++;
                if ((errCode = ReadWord(pInputBufferInfo, pusnInstructions, ulLastPointOffset + sizeof(ushort))) != NO_ERROR)
                    return errCode;
            }

            bStatus = true;
            return NO_ERROR;
        }

        private static short GetCompositeGlyphStats(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ushort usGlyphIdx,
            short* psnContours,
            ushort* pusnPoints,
            ushort* pusnInstructions,
            ushort* pusnComponentElements,
            ushort* pusnComponentDepth,
            ushort indexToLocFormat,
            uint ulLocaOffset,
            uint ulGlyfOffset,
            ushort* pausComponents,
            ushort usnMaxComponents)
        {
            ushort usnGlyphs;
            short errCode;

            if (FONT_SECURITY_CHECKS_ENABLED())
            {
                errCode = GetComponentGlyphList(pInputBufferInfo, usGlyphIdx, &usnGlyphs, pausComponents, usnMaxComponents, pusnComponentDepth, 0, indexToLocFormat, ulLocaOffset, ulGlyfOffset);
                if (errCode != NO_ERROR)
                    return errCode;
            }
            else
            {
                GetComponentGlyphList(pInputBufferInfo, usGlyphIdx, &usnGlyphs, pausComponents, usnMaxComponents, pusnComponentDepth, 0, indexToLocFormat, ulLocaOffset, ulGlyfOffset);
            }

            *pusnComponentElements = Math.Max(*pusnComponentElements, usnGlyphs);

            ushort usTtlContours = 0;
            ushort usTtlPoints = 0;
            ushort usMaxInstructions = 0;

            for (ushort i = 0; i < usnGlyphs; i++)
            {
                short snContours;
                ushort usnPoints;
                ushort usnInstructions;
                if ((errCode = GetGlyphStats(pInputBufferInfo, pausComponents[i], &snContours, &usnPoints, &usnInstructions, indexToLocFormat, ulLocaOffset, ulGlyfOffset, out bool bStatus)) != NO_ERROR)
                    return errCode;
                if (bStatus && snContours > 0)
                {
                    usTtlContours = unchecked((ushort)(usTtlContours + snContours));
                    usTtlPoints = unchecked((ushort)(usTtlPoints + usnPoints));
                    usMaxInstructions = Math.Max(usMaxInstructions, usnInstructions);
                }
            }

            *psnContours = unchecked((short)usTtlContours);
            *pusnPoints = usTtlPoints;
            *pusnInstructions = usMaxInstructions;
            return NO_ERROR;
        }

        internal static short ComputeMaxPStats(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ushort* pusMaxContours,
            ushort* pusMaxPoints,
            ushort* pusMaxCompositeContours,
            ushort* pusMaxCompositePoints,
            ushort* pusMaxInstructions,
            ushort* pusMaxComponentElements,
            ushort* pusMaxComponentDepth,
            ushort* pausComponents,
            ushort usnMaxComponents)
        {
            *pusMaxContours = 0;
            *pusMaxPoints = 0;
            *pusMaxInstructions = 0;
            *pusMaxCompositeContours = 0;
            *pusMaxCompositePoints = 0;
            *pusMaxComponentElements = 0;
            *pusMaxComponentDepth = 0;

            ushort usGlyphCount = GetNumGlyphs(pInputBufferInfo);
            if (usGlyphCount == 0)
                return ERR_NO_GLYPHS;

            uint ulLocaOffset = TTTableOffset(pInputBufferInfo, LOCA_TAG);
            if (ulLocaOffset == 0)
                return ERR_MISSING_LOCA;

            uint ulGlyfOffset = TTTableOffset(pInputBufferInfo, GLYF_TAG);
            if (ulGlyfOffset == 0)
                return ERR_MISSING_GLYF;

            HEAD head;
            if (GetHead(pInputBufferInfo, &head) == 0)
                return ERR_MISSING_HEAD;

            ushort indexToLocFormat = unchecked((ushort)head.indexToLocFormat);

            for (ushort usGlyphIdx = 0; usGlyphIdx < usGlyphCount; usGlyphIdx++)
            {
                short snContours;
                ushort usnPoints;
                ushort usnInstructions;
                short errCode;
                if ((errCode = GetGlyphStats(pInputBufferInfo, usGlyphIdx, &snContours, &usnPoints, &usnInstructions, indexToLocFormat, ulLocaOffset, ulGlyfOffset, out bool bStatus)) != NO_ERROR)
                    return errCode;
                if (!bStatus)
                    continue;

                if (snContours >= 0)
                {
                    *pusMaxContours = Math.Max(*pusMaxContours, (ushort)snContours);
                    *pusMaxPoints = Math.Max(*pusMaxPoints, usnPoints);
                    *pusMaxInstructions = Math.Max(*pusMaxInstructions, usnInstructions);
                }
                else if (snContours == -1)
                {
                    ushort usnCompElements = 0;
                    ushort usnCompDepth = 0;
                    usnInstructions = 0;
                    if (FONT_SECURITY_CHECKS_ENABLED())
                    {
                        short compositeErr = GetCompositeGlyphStats(
                            pInputBufferInfo,
                            usGlyphIdx,
                            &snContours,
                            &usnPoints,
                            &usnInstructions,
                            &usnCompElements,
                            &usnCompDepth,
                            indexToLocFormat,
                            ulLocaOffset,
                            ulGlyfOffset,
                            pausComponents,
                            usnMaxComponents);
                        if (compositeErr != NO_ERROR)
                            return compositeErr;
                    }
                    else
                    {
                        GetCompositeGlyphStats(
                            pInputBufferInfo,
                            usGlyphIdx,
                            &snContours,
                            &usnPoints,
                            &usnInstructions,
                            &usnCompElements,
                            &usnCompDepth,
                            indexToLocFormat,
                            ulLocaOffset,
                            ulGlyfOffset,
                            pausComponents,
                            usnMaxComponents);
                    }

                    *pusMaxCompositeContours = Math.Max(*pusMaxCompositeContours, unchecked((ushort)snContours));
                    *pusMaxCompositePoints = Math.Max(*pusMaxCompositePoints, usnPoints);
                    *pusMaxInstructions = Math.Max(*pusMaxInstructions, usnInstructions);
                    *pusMaxComponentElements = Math.Max(*pusMaxComponentElements, usnCompElements);
                    *pusMaxComponentDepth = Math.Max(*pusMaxComponentDepth, usnCompDepth);
                }
                else
                {
                    return ERR_INVALID_GLYF;
                }
            }

            ushort prepLength = unchecked((ushort)TTTableLength(pInputBufferInfo, PREP_TAG));
            ushort fpgmLength = unchecked((ushort)TTTableLength(pInputBufferInfo, FPGM_TAG));
            *pusMaxInstructions = Math.Max(Math.Max(prepLength, fpgmLength), *pusMaxInstructions);

            return NO_ERROR;
        }
    }
}
