// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using static MS.Internal.TtfDelta.AutoMap;
using static MS.Internal.TtfDelta.IntSafe;
using static MS.Internal.TtfDelta.TtfAcc;
using static MS.Internal.TtfDelta.TtfConst;
using static MS.Internal.TtfDelta.TtfError;
using static MS.Internal.TtfDelta.TtfSafeChecks;
using static MS.Internal.TtfDelta.TtfTabl1;
using static MS.Internal.TtfDelta.TtfTable;

namespace MS.Internal.TtfDelta
{
    internal static unsafe class MakeGlst
    {
        private const ushort WIN_ANSI_MIDDLEDOT = 0xB7;
        private const ushort WIN_ANSI_BULLET = 0x2219;

        private static short UnicodeToSymbols(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            uint* pulKeepCharCodeList,
            ushort usCharListCount,
            uint** ppulKeepSymbolCodeList)
        {
            *ppulKeepSymbolCodeList = null;

            uint ulOs2Offset = TTTableOffset(pInputBufferInfo, OS2_TAG);
            if (ulOs2Offset != DIRECTORY_ERROR)
            {
                ushort usFirstChar;
                if (ReadWord(pInputBufferInfo, &usFirstChar, ulOs2Offset + SFNT_OS2_USFIRSTCHAR) == NO_ERROR)
                {
                    if (usFirstChar >= 0xF000)
                    {
                        if (TTF_SAFE_CHECKS_ENABLED())
                        {
                            if (ULongMult32(usCharListCount, sizeof(uint), out uint ulAllocSize) != S_OK)
                                return ERR_MEM;
                            *ppulKeepSymbolCodeList = (uint*)Mem.Alloc(ulAllocSize);
                        }
                        else
                        {
                            *ppulKeepSymbolCodeList = (uint*)Mem.Alloc((nuint)(usCharListCount * sizeof(uint)));
                        }

                        if (*ppulKeepSymbolCodeList != null)
                        {
                            ushort usHighByte = (ushort)(usFirstChar & 0xFF00);
                            for (ushort i = 0; i < usCharListCount; i++)
                            {
                                if (pulKeepCharCodeList[i] <= 0xFF)
                                    (*ppulKeepSymbolCodeList)[i] = usHighByte + pulKeepCharCodeList[i];
                                else
                                    (*ppulKeepSymbolCodeList)[i] = pulKeepCharCodeList[i];
                            }
                        }
                        else
                        {
                            return ERR_MEM;
                        }
                    }
                }
                else
                {
                    return ERR_READOUTOFBOUNDS;
                }
            }
            else
            {
                return ERR_MISSING_OS2;
            }

            return NO_ERROR;
        }

        private static short EnsureNonEmptyGlyfTable(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            byte* puchKeepGlyphList,
            ushort usGlyphCount)
        {
            uint* aulLoca;
            if (TTF_SAFE_CHECKS_ENABLED())
            {
                uint ulLocaCount = (uint)usGlyphCount + 1u;
                if (ULongMult32(ulLocaCount, sizeof(uint), out uint ulAllocSize) != S_OK)
                    return ERR_MEM;
                aulLoca = (uint*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                aulLoca = (uint*)Mem.Alloc((nuint)((usGlyphCount + 1) * sizeof(uint)));
            }
            if (aulLoca == null)
                return ERR_MEM;

            if (GetLoca(pInputBufferInfo, aulLoca, (uint)usGlyphCount + 1u) == 0)
            {
                Mem.Free(aulLoca);
                return ERR_INVALID_LOCA;
            }

            ushort iFirstNonBlankGlyph = 0xFFFF;
            ushort i;
            for (i = 0; i < usGlyphCount; i++)
            {
                if (aulLoca[i] < aulLoca[i + 1])
                {
                    if (puchKeepGlyphList[i] != 0)
                        break;

                    if (iFirstNonBlankGlyph == 0xFFFF)
                        iFirstNonBlankGlyph = i;
                }
            }

            if (i == usGlyphCount)
            {
                if (iFirstNonBlankGlyph != 0xFFFF)
                {
                    puchKeepGlyphList[iFirstNonBlankGlyph] = 1;
                }
                else
                {
                    Mem.Free(aulLoca);
                    return ERR_INVALID_GLYF;
                }
            }

            Mem.Free(aulLoca);
            return NO_ERROR;
        }

        internal static short MakeKeepGlyphList(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ushort usListType,
            ushort usPlatform,
            ushort usEncoding,
            uint* pulKeepCharCodeList,
            ushort usCharListCount,
            byte* puchKeepGlyphList,
            ushort usGlyphListCount,
            ushort* pusMaxGlyphIndexUsed,
            ushort* pusGlyphKeepCount,
            bool bAddRelatedGlyphs)
        {
            ushort i, j;
            ushort usGlyphIdx;
            uint ulGlyphIdx;
            FORMAT4_SEGMENTS* format4Segments = null;
            FORMAT12_GROUPS* format12Groups = null;
            ushort* glyphId = null;
            ushort usnGlyphs;
            CMAP_FORMAT6 cmapFormat6;
            CMAP_FORMAT4 cmapFormat4;
            CMAP_FORMAT0 cmapFormat0;
            CMAP_FORMAT12 cmapFormat12;
            MAXP maxp;
            HEAD head;
            ushort usnComponents;
            ushort usnMaxComponents;
            ushort* pausComponents = null;
            ushort usnComponentDepth = 0;
            ushort* glyphIndexArray;
            short errCode = NO_ERROR;
            ushort usFoundEncoding;
            bool keepBullet = false;
            bool foundBullet = false;
            ushort fKeepFlag;
            ushort usGlyphKeepCount;
            ushort usMaxGlyphIndexUsed;
            uint ulCmapOffset;
            ushort usBytesRead;
            CMAP_SUBHEADER_GEN cmapSubHeader;

            if (GetHead(pInputBufferInfo, &head) == 0)
                return ERR_MISSING_HEAD;
            ushort usIdxToLocFmt = unchecked((ushort)head.indexToLocFormat);

            if (GetMaxp(pInputBufferInfo, &maxp) == 0)
                return ERR_MISSING_MAXP;

            uint ulLocaOffset = TTTableOffset(pInputBufferInfo, LOCA_TAG);
            if (ulLocaOffset == DIRECTORY_ERROR)
                return ERR_MISSING_LOCA;

            uint ulGlyfOffset = TTTableOffset(pInputBufferInfo, GLYF_TAG);
            if (ulGlyfOffset == DIRECTORY_ERROR)
                return ERR_MISSING_GLYF;

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(maxp.maxComponentElements, maxp.maxComponentDepth, out uint ulMaxComp) != S_OK ||
                    ULongMult32(ulMaxComp, sizeof(ushort), out uint ulAllocSize) != S_OK)
                {
                    return ERR_MEM;
                }
                if (ulMaxComp > ushort.MaxValue)
                    return ERR_INVALID_MAXP;
                usnMaxComponents = (ushort)ulMaxComp;
                pausComponents = (ushort*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                usnMaxComponents = unchecked((ushort)(maxp.maxComponentElements * maxp.maxComponentDepth));
                pausComponents = (ushort*)Mem.Alloc((nuint)(usnMaxComponents * sizeof(ushort)));
            }
            if (pausComponents == null)
                return ERR_MEM;

            if (bAddRelatedGlyphs)
            {
                if (usGlyphListCount > 0)
                    puchKeepGlyphList[0] = 1;
                if (usGlyphListCount > 1)
                    puchKeepGlyphList[1] = 1;
                if (usGlyphListCount > 2)
                    puchKeepGlyphList[2] = 1;
            }

            if (usListType == TTFDELTA_GLYPHLIST)
            {
                for (i = 0; i < usCharListCount; i++)
                {
                    if (pulKeepCharCodeList[i] < usGlyphListCount)
                        puchKeepGlyphList[pulKeepCharCodeList[i]] = 1;
                }
            }
            else
            {
                uint* pulUserCharCodeList = null;
                errCode = UnicodeToSymbols(pInputBufferInfo, pulKeepCharCodeList, usCharListCount, &pulUserCharCodeList);

                if (errCode == NO_ERROR)
                {
                    uint* pulCharCodeList = pulUserCharCodeList != null ? pulUserCharCodeList : pulKeepCharCodeList;

                    ulCmapOffset = FindCmapSubtable(pInputBufferInfo, usPlatform, usEncoding, &usFoundEncoding);
                    if (ulCmapOffset > 0)
                    {
                        errCode = ReadCmapLength(pInputBufferInfo, &cmapSubHeader, ulCmapOffset, &usBytesRead);
                        if (errCode == NO_ERROR)
                        {
                            switch (cmapSubHeader.format)
                            {
                                case 0:
                                    if ((errCode = ReadCmapFormat0(pInputBufferInfo, usPlatform, usEncoding, &usFoundEncoding, &cmapFormat0)) != NO_ERROR)
                                        break;
                                    for (i = 0; i < usCharListCount; ++i)
                                    {
                                        if ((ushort)pulCharCodeList[i] < CMAP_FORMAT0_ARRAYCOUNT)
                                        {
                                            usGlyphIdx = cmapFormat0.glyphIndexArray[(ushort)pulCharCodeList[i]];
                                            if (usGlyphIdx < usGlyphListCount)
                                                puchKeepGlyphList[usGlyphIdx] = 1;
                                        }
                                    }
                                    break;

                                case 4:
                                    if ((errCode = ReadAllocCmapFormat4(pInputBufferInfo, usPlatform, usEncoding, &usFoundEncoding, &cmapFormat4, &format4Segments, &glyphId, &usnGlyphs)) != NO_ERROR)
                                        break;

                                    for (i = 0; i < usCharListCount; i++)
                                    {
                                        usGlyphIdx = GetGlyphIdx((ushort)pulCharCodeList[i], format4Segments, (ushort)(cmapFormat4.segCountX2 / 2), glyphId, usnGlyphs);
                                        if (usGlyphIdx != 0 && usGlyphIdx != INVALID_GLYPH_INDEX && usGlyphIdx < usGlyphListCount)
                                        {
                                            puchKeepGlyphList[usGlyphIdx] = 1;
                                            if ((ushort)pulCharCodeList[i] == WIN_ANSI_MIDDLEDOT)
                                                keepBullet = true;
                                            if ((ushort)pulCharCodeList[i] == WIN_ANSI_BULLET)
                                                foundBullet = true;
                                        }
                                    }

                                    if (usPlatform == TTFSUB_MS_PLATFORMID && usFoundEncoding == TTFSUB_UNICODE_CHAR_SET && keepBullet && !foundBullet)
                                    {
                                        usGlyphIdx = GetGlyphIdx(WIN_ANSI_BULLET, format4Segments, (ushort)(cmapFormat4.segCountX2 / 2), glyphId, usnGlyphs);
                                        if (usGlyphIdx != 0 && usGlyphIdx != INVALID_GLYPH_INDEX && usGlyphIdx < usGlyphListCount)
                                            puchKeepGlyphList[usGlyphIdx] = 1;
                                    }
                                    FreeCmapFormat4(format4Segments, glyphId);
                                    break;

                                case 6:
                                {
                                    if ((errCode = ReadAllocCmapFormat6(pInputBufferInfo, usPlatform, usEncoding, &usFoundEncoding, &cmapFormat6, &glyphIndexArray)) != NO_ERROR)
                                        break;
                                    ushort firstCode = cmapFormat6.firstCode;

                                    for (i = 0; i < usCharListCount; ++i)
                                    {
                                        if ((ushort)pulCharCodeList[i] >= firstCode &&
                                            (ushort)pulCharCodeList[i] < firstCode + cmapFormat6.entryCount)
                                        {
                                            usGlyphIdx = glyphIndexArray[(ushort)pulCharCodeList[i] - firstCode];
                                            if (usGlyphIdx < usGlyphListCount)
                                                puchKeepGlyphList[usGlyphIdx] = 1;
                                        }
                                    }
                                    FreeCmapFormat6(glyphIndexArray);
                                    break;
                                }

                                case 12:
                                    if ((errCode = ReadAllocCmapFormat12(pInputBufferInfo, ulCmapOffset, &cmapFormat12, &format12Groups)) != NO_ERROR)
                                        break;

                                    for (i = 0; i < usCharListCount; i++)
                                    {
                                        ulGlyphIdx = GetGlyphIdx12(pulCharCodeList[i], format12Groups, cmapFormat12.nGroups);
                                        usGlyphIdx = (ushort)ulGlyphIdx;
                                        if (ulGlyphIdx != 0 && ulGlyphIdx != INVALID_GLYPH_INDEX_LONG && ulGlyphIdx < usGlyphListCount)
                                        {
                                            puchKeepGlyphList[usGlyphIdx] = 1;
                                            if (pulCharCodeList[i] == WIN_ANSI_MIDDLEDOT)
                                                keepBullet = true;
                                            if (pulCharCodeList[i] == WIN_ANSI_BULLET)
                                                foundBullet = true;
                                        }
                                    }

                                    if (usPlatform == TTFSUB_MS_PLATFORMID && usFoundEncoding == TTFSUB_UNICODE_CHAR_SET && keepBullet && !foundBullet)
                                    {
                                        ulGlyphIdx = GetGlyphIdx12(WIN_ANSI_BULLET, format12Groups, cmapFormat12.nGroups);
                                        usGlyphIdx = (ushort)ulGlyphIdx;
                                        if (ulGlyphIdx != 0 && ulGlyphIdx != INVALID_GLYPH_INDEX_LONG && ulGlyphIdx < usGlyphListCount)
                                            puchKeepGlyphList[usGlyphIdx] = 1;
                                    }
                                    FreeCmapFormat12Groups(format12Groups);
                                    break;
                            }
                        }
                    }

                    if (pulUserCharCodeList != null)
                        Mem.Free(pulUserCharCodeList);
                }
            }

            errCode = EnsureNonEmptyGlyfTable(pInputBufferInfo, puchKeepGlyphList, usGlyphListCount);

            *pusGlyphKeepCount = 0;
            *pusMaxGlyphIndexUsed = 0;
            for (fKeepFlag = 1; errCode == NO_ERROR; ++fKeepFlag)
            {
                usGlyphKeepCount = 0;
                usMaxGlyphIndexUsed = 0;
                for (usGlyphIdx = 0; usGlyphIdx < usGlyphListCount; ++usGlyphIdx)
                {
                    if (puchKeepGlyphList[usGlyphIdx] == fKeepFlag)
                    {
                        usMaxGlyphIndexUsed = usGlyphIdx;
                        ++usGlyphKeepCount;

                        if (FONT_SECURITY_CHECKS_ENABLED())
                        {
                            short compErr = GetComponentGlyphList(pInputBufferInfo, usGlyphIdx, &usnComponents, pausComponents, usnMaxComponents, &usnComponentDepth, 0, usIdxToLocFmt, ulLocaOffset, ulGlyfOffset);
                            if (compErr != NO_ERROR)
                                usnComponents = 0;
                        }
                        else
                        {
                            GetComponentGlyphList(pInputBufferInfo, usGlyphIdx, &usnComponents, pausComponents, usnMaxComponents, &usnComponentDepth, 0, usIdxToLocFmt, ulLocaOffset, ulGlyfOffset);
                        }

                        for (j = 0; j < usnComponents; j++)
                        {
                            if (pausComponents[j] < usGlyphListCount && puchKeepGlyphList[pausComponents[j]] == 0)
                                puchKeepGlyphList[pausComponents[j]] = (byte)(fKeepFlag + 1);
                        }
                    }
                }

                *pusGlyphKeepCount = (ushort)(*pusGlyphKeepCount + usGlyphKeepCount);
                *pusMaxGlyphIndexUsed = Math.Max(usMaxGlyphIndexUsed, *pusMaxGlyphIndexUsed);
                if (usGlyphKeepCount == 0)
                    break;

                if (bAddRelatedGlyphs)
                {
                    if ((errCode = TTOAutoMap(pInputBufferInfo, puchKeepGlyphList, usGlyphListCount, fKeepFlag)) != NO_ERROR)
                        break;

                    if ((errCode = MortAutoMap(pInputBufferInfo, puchKeepGlyphList, usGlyphListCount, fKeepFlag)) != NO_ERROR)
                        break;
                }
            }

            Mem.Free(pausComponents);
            return errCode;
        }
    }
}
