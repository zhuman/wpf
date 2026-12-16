// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using static MS.Internal.TtfDelta.IntSafe;
using static MS.Internal.TtfDelta.TtfAcc;
using static MS.Internal.TtfDelta.TtfConst;
using static MS.Internal.TtfDelta.TtfControlTables;
using static MS.Internal.TtfDelta.TtfError;
using static MS.Internal.TtfDelta.TtfSafeChecks;
using static MS.Internal.TtfDelta.TtfTabl1;

namespace MS.Internal.TtfDelta
{
    internal static unsafe class AutoMap
    {
        internal static short MortAutoMap(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            byte* pabKeepGlyphs,
            ushort usnGlyphs,
            ushort fKeepFlag)
        {
            MORTBINSRCHHEADER mortBinSrchHeader;
            MORTLOOKUPSINGLE mortLookup;
            ushort usBytesRead;
            short errCode = NO_ERROR;

            uint ulOffset = TTTableOffset(pInputBufferInfo, MORT_TAG);
            uint ulLength = TTTableLength(pInputBufferInfo, MORT_TAG);
            uint ulLastOffset = unchecked(ulOffset + ulLength);
            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ulLastOffset < ulOffset)
                    return ERR_GENERIC;
            }

            if (ulOffset == DIRECTORY_ERROR || ulLength == 0)
                return NO_ERROR;

            ulOffset += GetGenericSize(MORTHEADER_CONTROL);

            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&mortBinSrchHeader, SIZEOF_MORTBINSRCHHEADER, MORTBINSRCHHEADER_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                return errCode;

            ulOffset += usBytesRead;

            for (ushort nEntries = mortBinSrchHeader.nEntries; nEntries > 0 && ulOffset < ulLastOffset; nEntries--)
            {
                if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&mortLookup, SIZEOF_MORTLOOKUPSINGLE, MORTLOOKUPSINGLE_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                    return errCode;
                ulOffset += usBytesRead;

                if (mortLookup.glyphid1 < usnGlyphs &&
                    pabKeepGlyphs[mortLookup.glyphid1] == fKeepFlag &&
                    mortLookup.glyphid2 < usnGlyphs &&
                    pabKeepGlyphs[mortLookup.glyphid2] == 0)
                {
                    pabKeepGlyphs[mortLookup.glyphid2] = (byte)(fKeepFlag + 1);
                }
            }

            return NO_ERROR;
        }

        private static short UpdateKeepWithCoverage(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            byte* pabKeepGlyphs,
            ushort usnGlyphs,
            ushort fKeepFlag,
            uint ulBaseOffset,
            uint ulCoverageOffset,
            ushort* pArray,
            ushort usArrayCount,
            ushort usLookupType,
            ushort usSubstFormat)
        {
            uint ulOffset;
            ushort usCoverageFormat;
            GSUBCOVERAGEFORMAT1 coverage1;
            GSUBCOVERAGEFORMAT2 coverage2;
            ushort usCount;
            ushort usGlyphCount;
            ushort usGlyphID;
            ushort* pGlyphIDArray = null;
            GSUBRANGERECORD* pRangeRecordArray = null;
            ushort i, j, k, l;
            ushort usBytesRead;
            uint ulBytesRead;
            uint ulAllocSize;
            short errCode = NO_ERROR;

            if (ulCoverageOffset == 0 || pArray == null)
                return NO_ERROR;

            ulOffset = ulBaseOffset + ulCoverageOffset;
            if ((errCode = ReadWord(pInputBufferInfo, &usCoverageFormat, ulOffset)) != NO_ERROR)
                return errCode;

            switch (usCoverageFormat)
            {
                case 1:
                    if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&coverage1, SIZEOF_GSUBCOVERAGEFORMAT1, GSUBCOVERAGEFORMAT1_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                        return errCode;
                    ulOffset += usBytesRead;
                    usCount = coverage1.GlyphCount;
                    if (TTF_SAFE_CHECKS_ENABLED())
                    {
                        if (ULongMult32(usCount, sizeof(ushort), out ulAllocSize) != S_OK)
                            return ERR_MEM;
                        pGlyphIDArray = (ushort*)Mem.Alloc(ulAllocSize);
                    }
                    else
                    {
                        pGlyphIDArray = (ushort*)Mem.Alloc((nuint)(usCount * sizeof(ushort)));
                    }
                    if (pGlyphIDArray == null)
                        return ERR_MEM;
                    if ((errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)pGlyphIDArray, WORD_CONTROL, ulOffset, &ulBytesRead, usCount, sizeof(ushort))) != NO_ERROR)
                    {
                        Mem.Free(pGlyphIDArray);
                        return errCode;
                    }
                    break;

                case 2:
                    if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&coverage2, SIZEOF_GSUBCOVERAGEFORMAT2, GSUBCOVERAGEFORMAT2_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                        return errCode;
                    ulOffset += usBytesRead;
                    usCount = coverage2.CoverageRangeCount;
                    if (TTF_SAFE_CHECKS_ENABLED())
                    {
                        if (ULongMult32(usCount, SIZEOF_GSUBRANGERECORD, out ulAllocSize) != S_OK)
                            return ERR_MEM;
                        pRangeRecordArray = (GSUBRANGERECORD*)Mem.Alloc(ulAllocSize);
                    }
                    else
                    {
                        pRangeRecordArray = (GSUBRANGERECORD*)Mem.Alloc((nuint)(usCount * SIZEOF_GSUBRANGERECORD));
                    }
                    if (pRangeRecordArray == null)
                        return ERR_MEM;
                    if ((errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)pRangeRecordArray, GSUBRANGERECORD_CONTROL, ulOffset, &ulBytesRead, usCount, SIZEOF_GSUBRANGERECORD)) != NO_ERROR)
                    {
                        Mem.Free(pRangeRecordArray);
                        return errCode;
                    }
                    break;

                default:
                    return ERR_INVALID_TTO;
            }

            for (i = 0, j = 0, usGlyphCount = 0; i < usCount && errCode == NO_ERROR; ++usGlyphCount)
            {
                if (usCoverageFormat == 1)
                {
                    usGlyphID = pGlyphIDArray[i];
                    ++i;
                }
                else
                {
                    usGlyphID = unchecked((ushort)(pRangeRecordArray[i].RangeStart + j));
                    if (usGlyphID < pRangeRecordArray[i].RangeEnd)
                    {
                        ++j;
                    }
                    else
                    {
                        ++i;
                        j = 0;
                    }
                }

                if (usGlyphID >= usnGlyphs || pabKeepGlyphs[usGlyphID] != fKeepFlag)
                    continue;

                switch (usLookupType)
                {
                    case GSUBSingleLookupType:
                        if (usSubstFormat == 1)
                        {
                            if (TTF_SAFE_CHECKS_ENABLED())
                            {
                                int sTargetGlyphID = (int)usGlyphID + (short)(*pArray);
                                if (sTargetGlyphID >= 0 && sTargetGlyphID < usnGlyphs && pabKeepGlyphs[sTargetGlyphID] == 0)
                                    pabKeepGlyphs[sTargetGlyphID] = (byte)(fKeepFlag + 1);
                            }
                            else
                            {
                                int target = usGlyphID + (short)(*pArray);
                                if (target < usnGlyphs && pabKeepGlyphs[target] == 0)
                                    pabKeepGlyphs[target] = (byte)(fKeepFlag + 1);
                            }
                        }
                        else
                        {
                            if (TTF_SAFE_CHECKS_ENABLED())
                            {
                                if (usGlyphCount >= usArrayCount)
                                {
                                    errCode = ERR_INVALID_GSUB;
                                    break;
                                }
                            }
                            if (pArray[usGlyphCount] < usnGlyphs && pabKeepGlyphs[pArray[usGlyphCount]] == 0)
                                pabKeepGlyphs[pArray[usGlyphCount]] = (byte)(fKeepFlag + 1);
                        }
                        break;

                    case GSUBMultipleLookupType:
                    {
                        ushort usSequenceGlyphCount;
                        ushort* pausGlyphID = null;

                        if (TTF_SAFE_CHECKS_ENABLED())
                        {
                            if (usGlyphCount >= usArrayCount)
                            {
                                errCode = ERR_INVALID_GSUB;
                                break;
                            }
                        }
                        if (pArray[usGlyphCount] == 0)
                            break;
                        ulOffset = ulBaseOffset + pArray[usGlyphCount];
                        if ((errCode = ReadWord(pInputBufferInfo, &usSequenceGlyphCount, ulOffset)) != NO_ERROR)
                            break;
                        ulOffset += sizeof(ushort);
                        if (TTF_SAFE_CHECKS_ENABLED())
                        {
                            if (ULongMult32(usSequenceGlyphCount, sizeof(ushort), out ulAllocSize) != S_OK)
                            {
                                errCode = ERR_MEM;
                                break;
                            }
                            pausGlyphID = (ushort*)Mem.Alloc(ulAllocSize);
                        }
                        else
                        {
                            pausGlyphID = (ushort*)Mem.Alloc((nuint)(usSequenceGlyphCount * sizeof(ushort)));
                        }
                        if (pausGlyphID == null)
                        {
                            errCode = ERR_MEM;
                            break;
                        }
                        errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)pausGlyphID, WORD_CONTROL, ulOffset, &ulBytesRead, usSequenceGlyphCount, sizeof(ushort));
                        if (errCode == NO_ERROR)
                        {
                            for (k = 0; k < usSequenceGlyphCount; ++k)
                            {
                                if (pausGlyphID[k] < usnGlyphs && pabKeepGlyphs[pausGlyphID[k]] == 0)
                                    pabKeepGlyphs[pausGlyphID[k]] = (byte)(fKeepFlag + 1);
                            }
                        }
                        Mem.Free(pausGlyphID);
                        break;
                    }

                    case GSUBAlternateLookupType:
                    {
                        ushort usAlternateGlyphCount;
                        ushort* pausGlyphID = null;

                        if (TTF_SAFE_CHECKS_ENABLED())
                        {
                            if (usGlyphCount >= usArrayCount)
                            {
                                errCode = ERR_INVALID_GSUB;
                                break;
                            }
                        }
                        if (pArray[usGlyphCount] == 0)
                            break;
                        ulOffset = ulBaseOffset + pArray[usGlyphCount];
                        if ((errCode = ReadWord(pInputBufferInfo, &usAlternateGlyphCount, ulOffset)) != NO_ERROR)
                            break;
                        ulOffset += sizeof(ushort);
                        if (TTF_SAFE_CHECKS_ENABLED())
                        {
                            if (ULongMult32(usAlternateGlyphCount, sizeof(ushort), out ulAllocSize) != S_OK)
                            {
                                errCode = ERR_MEM;
                                break;
                            }
                            pausGlyphID = (ushort*)Mem.Alloc(ulAllocSize);
                        }
                        else
                        {
                            pausGlyphID = (ushort*)Mem.Alloc((nuint)(usAlternateGlyphCount * sizeof(ushort)));
                        }
                        if (pausGlyphID == null)
                        {
                            errCode = ERR_MEM;
                            break;
                        }
                        if ((errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)pausGlyphID, WORD_CONTROL, ulOffset, &ulBytesRead, usAlternateGlyphCount, sizeof(ushort))) == NO_ERROR)
                        {
                            for (k = 0; k < usAlternateGlyphCount; ++k)
                            {
                                if (pausGlyphID[k] < usnGlyphs && pabKeepGlyphs[pausGlyphID[k]] == 0)
                                    pabKeepGlyphs[pausGlyphID[k]] = (byte)(fKeepFlag + 1);
                            }
                        }
                        Mem.Free(pausGlyphID);
                        break;
                    }

                    case GSUBLigatureLookupType:
                    {
                        ushort usLigatureCompCount;
                        ushort usLigatureCount;
                        ushort* pausCompGlyphID = null;
                        ushort usLigatureGlyphID;
                        ushort* pausLigatureOffsetArray = null;
                        GSUBLIGATURE gsubLigature;

                        if (TTF_SAFE_CHECKS_ENABLED())
                        {
                            if (usGlyphCount >= usArrayCount)
                            {
                                errCode = ERR_INVALID_GSUB;
                                break;
                            }
                        }
                        if (pArray[usGlyphCount] == 0)
                            break;
                        ulOffset = ulBaseOffset + pArray[usGlyphCount];
                        if ((errCode = ReadWord(pInputBufferInfo, &usLigatureCount, ulOffset)) != NO_ERROR)
                            break;
                        ulOffset += sizeof(ushort);
                        if (TTF_SAFE_CHECKS_ENABLED())
                        {
                            if (ULongMult32(usLigatureCount, sizeof(ushort), out ulAllocSize) != S_OK)
                            {
                                errCode = ERR_MEM;
                                break;
                            }
                            pausLigatureOffsetArray = (ushort*)Mem.Alloc(ulAllocSize);
                        }
                        else
                        {
                            pausLigatureOffsetArray = (ushort*)Mem.Alloc((nuint)(usLigatureCount * sizeof(ushort)));
                        }
                        if (pausLigatureOffsetArray == null)
                        {
                            errCode = ERR_MEM;
                            break;
                        }
                        if ((errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)pausLigatureOffsetArray, WORD_CONTROL, ulOffset, &ulBytesRead, usLigatureCount, sizeof(ushort))) == NO_ERROR)
                        {
                            for (l = 0; l < usLigatureCount; ++l)
                            {
                                if (pausLigatureOffsetArray[l] == 0)
                                    continue;
                                if (TTF_SAFE_CHECKS_ENABLED())
                                {
                                    ulOffset = ulBaseOffset + (uint)pArray[usGlyphCount] + (uint)pausLigatureOffsetArray[l];
                                }
                                else
                                {
                                    ulOffset = ulBaseOffset + pArray[usGlyphCount] + pausLigatureOffsetArray[l];
                                }
                                if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&gsubLigature, SIZEOF_GSUBLIGATURE, GSUBLIGATURE_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                                {
                                    Mem.Free(pausLigatureOffsetArray);
                                    Mem.Free(pGlyphIDArray);
                                    Mem.Free(pRangeRecordArray);
                                    return errCode;
                                }
                                ulOffset += usBytesRead;
                                usLigatureCompCount = gsubLigature.LigatureCompCount;
                                usLigatureGlyphID = gsubLigature.GlyphID;
                                if (usLigatureGlyphID >= usnGlyphs || pabKeepGlyphs[usLigatureGlyphID] != 0)
                                    continue;
                                if (TTF_SAFE_CHECKS_ENABLED())
                                {
                                    if (usLigatureCompCount < 2)
                                    {
                                        if (usLigatureCompCount == 1 && pabKeepGlyphs[usLigatureGlyphID] == 0)
                                            pabKeepGlyphs[usLigatureGlyphID] = (byte)(fKeepFlag + 1);
                                        continue;
                                    }
                                }
                                if (TTF_SAFE_CHECKS_ENABLED())
                                {
                                    if (ULongMult32((uint)(usLigatureCompCount - 1), sizeof(ushort), out ulAllocSize) != S_OK)
                                    {
                                        Mem.Free(pausLigatureOffsetArray);
                                        Mem.Free(pGlyphIDArray);
                                        Mem.Free(pRangeRecordArray);
                                        return ERR_MEM;
                                    }
                                    pausCompGlyphID = (ushort*)Mem.Alloc(ulAllocSize);
                                }
                                else
                                {
                                    pausCompGlyphID = (ushort*)Mem.Alloc((nuint)((usLigatureCompCount - 1) * sizeof(ushort)));
                                }
                                if (pausCompGlyphID == null)
                                {
                                    Mem.Free(pausLigatureOffsetArray);
                                    Mem.Free(pGlyphIDArray);
                                    Mem.Free(pRangeRecordArray);
                                    return ERR_MEM;
                                }
                                if ((errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)pausCompGlyphID, WORD_CONTROL, ulOffset, &ulBytesRead, (ushort)(usLigatureCompCount - 1), sizeof(ushort))) != NO_ERROR)
                                {
                                    Mem.Free(pausCompGlyphID);
                                    Mem.Free(pausLigatureOffsetArray);
                                    Mem.Free(pGlyphIDArray);
                                    Mem.Free(pRangeRecordArray);
                                    return errCode;
                                }
                                for (k = 0; k < usLigatureCompCount - 1; ++k)
                                {
                                    if (pausCompGlyphID[k] >= usnGlyphs || pabKeepGlyphs[pausCompGlyphID[k]] == 0)
                                        break;
                                }
                                if (k == usLigatureCompCount - 1 && pabKeepGlyphs[usLigatureGlyphID] == 0)
                                    pabKeepGlyphs[usLigatureGlyphID] = (byte)(fKeepFlag + 1);
                                Mem.Free(pausCompGlyphID);
                            }
                        }
                        Mem.Free(pausLigatureOffsetArray);
                        break;
                    }
                }
            }

            Mem.Free(pGlyphIDArray);
            Mem.Free(pRangeRecordArray);
            return errCode;
        }

        private static short ProcessBaseCoord(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            uint ulOffset,
            byte* pabKeepGlyphs,
            ushort usnGlyphs,
            ushort fKeepFlag)
        {
            BASECOORDFORMAT2 baseCoordFormat2;
            ushort baseCoordFormat;
            short errCode;
            ushort usBytesRead;

            if ((errCode = ReadWord(pInputBufferInfo, &baseCoordFormat, ulOffset)) != NO_ERROR)
                return errCode;
            if (baseCoordFormat != 2)
                return NO_ERROR;
            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&baseCoordFormat2, SIZEOF_BASECOORDFORMAT2, BASECOORDFORMAT2_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                return errCode;
            if (baseCoordFormat2.GlyphID < usnGlyphs && pabKeepGlyphs[baseCoordFormat2.GlyphID] == 0)
                pabKeepGlyphs[baseCoordFormat2.GlyphID] = (byte)(fKeepFlag + 1);
            return NO_ERROR;
        }

        private static short ProcessMinMax(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            uint ulOffset,
            byte* pabKeepGlyphs,
            ushort usnGlyphs,
            ushort fKeepFlag)
        {
            BASEMINMAX baseMinMax;
            BASEFEATMINMAXRECORD baseFeatMinMaxRecord;
            ushort usBytesRead;
            short errCode;

            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&baseMinMax, SIZEOF_BASEMINMAX, BASEMINMAX_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                return errCode;
            if (baseMinMax.MinCoordOffset != 0)
            {
                if ((errCode = ProcessBaseCoord(pInputBufferInfo, ulOffset + baseMinMax.MinCoordOffset, pabKeepGlyphs, usnGlyphs, fKeepFlag)) != NO_ERROR)
                    return errCode;
            }
            if (baseMinMax.MaxCoordOffset != 0)
            {
                if ((errCode = ProcessBaseCoord(pInputBufferInfo, ulOffset + baseMinMax.MaxCoordOffset, pabKeepGlyphs, usnGlyphs, fKeepFlag)) != NO_ERROR)
                    return errCode;
            }

            uint ulCurrentOffset = ulOffset + usBytesRead;
            for (ushort i = 0; i < baseMinMax.FeatMinMaxCount; ++i)
            {
                if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&baseFeatMinMaxRecord, SIZEOF_BASEFEATMINMAXRECORD, BASEFEATMINMAXRECORD_CONTROL, ulCurrentOffset, &usBytesRead)) != NO_ERROR)
                    return errCode;
                ulCurrentOffset += usBytesRead;
                if (baseFeatMinMaxRecord.MinCoordOffset != 0)
                {
                    if ((errCode = ProcessBaseCoord(pInputBufferInfo, ulOffset + baseFeatMinMaxRecord.MinCoordOffset, pabKeepGlyphs, usnGlyphs, fKeepFlag)) != NO_ERROR)
                        return errCode;
                }
                if (baseFeatMinMaxRecord.MaxCoordOffset != 0)
                {
                    if ((errCode = ProcessBaseCoord(pInputBufferInfo, ulOffset + baseFeatMinMaxRecord.MaxCoordOffset, pabKeepGlyphs, usnGlyphs, fKeepFlag)) != NO_ERROR)
                        return errCode;
                }
            }

            return NO_ERROR;
        }

        internal static short TTOAutoMap(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            byte* pabKeepGlyphs,
            ushort usnGlyphs,
            ushort fKeepFlag)
        {
            GSUBHEADER gsubHeader;
            GSUBLOOKUPLIST gsubLookupList;
            GSUBLOOKUPLIST* pGSUBLookupList = null;
            JSTFHEADER jstfHeader;
            JSTFSCRIPTRECORD* scriptRecordArray;
            JSTFSCRIPT jstfScript;
            JSTFEXTENDERGLYPH jstfExtenderGlyph;
            ushort* glyphIDArray;
            BASEHEADER baseHeader;
            BASEAXIS baseAxis;
            BASESCRIPTLIST baseScriptList;
            BASESCRIPTRECORD baseScriptRecord;
            BASESCRIPT baseScript;
            BASEVALUES baseValues;
            BASELANGSYSRECORD baseLangSysRecord;
            ushort baseCoordOffset;
            ushort axisOffset;
            uint ulHeaderOffset;
            uint ulCurrentOffset;
            uint ulLangSysOffset;
            ushort usMaxLookupCount;
            uint ulOffset;
            uint ulAllocSize;
            ushort i, j, k;
            ushort usBytesRead;
            uint ulBytesRead;
            short errCode = NO_ERROR;

            // Process GSUB Table
            while (true)
            {
                ulHeaderOffset = TTTableOffset(pInputBufferInfo, GSUB_TAG);
                if (ulHeaderOffset == 0)
                    break;

                if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&gsubHeader, SIZEOF_GSUBHEADER, GSUBHEADER_CONTROL, ulHeaderOffset, &usBytesRead)) != NO_ERROR)
                    return errCode;

                if (gsubHeader.LookupListOffset == 0)
                    break;
                if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&gsubLookupList, SIZEOF_GSUBLOOKUPLIST, GSUBLOOKUPLIST_CONTROL, ulHeaderOffset + gsubHeader.LookupListOffset, &usBytesRead)) != NO_ERROR)
                    return errCode;
                usMaxLookupCount = gsubLookupList.LookupCount;

                if (usMaxLookupCount == 0)
                    break;

                while (true)
                {
                    GSUBLOOKUP gsubLookup;
                    ushort* substTableOffsetArray = null;

                    ulOffset = ulHeaderOffset + gsubHeader.LookupListOffset;
                    if (TTF_SAFE_CHECKS_ENABLED())
                    {
                        if (ULongMult32(usMaxLookupCount, sizeof(ushort), out ulAllocSize) != S_OK ||
                            UIntAdd32(ulAllocSize, SIZEOF_GSUBLOOKUPLIST, out ulAllocSize) != S_OK)
                        {
                            errCode = ERR_MEM;
                            break;
                        }
                        pGSUBLookupList = (GSUBLOOKUPLIST*)Mem.Alloc(ulAllocSize);
                    }
                    else
                    {
                        pGSUBLookupList = (GSUBLOOKUPLIST*)Mem.Alloc((nuint)(SIZEOF_GSUBLOOKUPLIST + usMaxLookupCount * sizeof(ushort)));
                    }
                    if (pGSUBLookupList == null)
                    {
                        errCode = ERR_MEM;
                        break;
                    }

                    if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)pGSUBLookupList, SIZEOF_GSUBLOOKUPLIST, GSUBLOOKUPLIST_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                        break;
                    if ((errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)pGSUBLookupList + SIZEOF_GSUBLOOKUPLIST, WORD_CONTROL, ulOffset + usBytesRead, &ulBytesRead, usMaxLookupCount, sizeof(ushort))) != NO_ERROR)
                        break;

                    for (i = 0; i < usMaxLookupCount; ++i)
                    {
                        if (pGSUBLookupList->LookupTableOffsetArray[i] == 0)
                            continue;
                        ulOffset = ulHeaderOffset + gsubHeader.LookupListOffset + pGSUBLookupList->LookupTableOffsetArray[i];
                        if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&gsubLookup, SIZEOF_GSUBLOOKUP, GSUBLOOKUP_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                            break;
                        if (gsubLookup.LookupType == GSUBContextLookupType)
                            continue;

                        ushort usSubTableCount = gsubLookup.SubTableCount;
                        if (TTF_SAFE_CHECKS_ENABLED())
                        {
                            if (ULongMult32(sizeof(ushort), usSubTableCount, out ulAllocSize) != S_OK)
                            {
                                errCode = ERR_MEM;
                                break;
                            }
                            substTableOffsetArray = (ushort*)Mem.Alloc(ulAllocSize);
                        }
                        else
                        {
                            substTableOffsetArray = (ushort*)Mem.Alloc((nuint)(sizeof(ushort) * usSubTableCount));
                        }
                        if (substTableOffsetArray == null)
                        {
                            errCode = ERR_MEM;
                            break;
                        }
                        if ((errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)substTableOffsetArray, WORD_CONTROL, ulOffset + usBytesRead, &ulBytesRead, usSubTableCount, sizeof(ushort))) != NO_ERROR)
                        {
                            Mem.Free(substTableOffsetArray);
                            break;
                        }

                        for (j = 0; j < usSubTableCount; ++j)
                        {
                            ushort format;
                            if (substTableOffsetArray[j] == 0)
                                continue;
                            ulOffset = ulHeaderOffset +
                                gsubHeader.LookupListOffset +
                                pGSUBLookupList->LookupTableOffsetArray[i] +
                                substTableOffsetArray[j];
                            if ((errCode = ReadWord(pInputBufferInfo, &format, ulOffset)) != NO_ERROR)
                                break;

                            switch (gsubLookup.LookupType)
                            {
                                case GSUBSingleLookupType:
                                    switch (format)
                                    {
                                        case 1:
                                        {
                                            GSUBSINGLESUBSTFORMAT1 gsubSubstTable;
                                            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&gsubSubstTable, SIZEOF_GSUBSINGLESUBSTFORMAT1, GSUBSINGLESUBSTFORMAT1_CONTROL, ulOffset, &usBytesRead)) == NO_ERROR)
                                                errCode = UpdateKeepWithCoverage(pInputBufferInfo, pabKeepGlyphs, usnGlyphs, fKeepFlag, ulOffset, gsubSubstTable.CoverageOffset, (ushort*)&gsubSubstTable.DeltaGlyphID, 1, gsubLookup.LookupType, format);
                                            break;
                                        }
                                        case 2:
                                        {
                                            GSUBSINGLESUBSTFORMAT2 gsubSubstTable;
                                            ushort* pGlyphIDArray = null;
                                            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&gsubSubstTable, SIZEOF_GSUBSINGLESUBSTFORMAT2, GSUBSINGLESUBSTFORMAT2_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                                                break;
                                            ushort usGlyphCount = gsubSubstTable.GlyphCount;
                                            if (TTF_SAFE_CHECKS_ENABLED())
                                            {
                                                if (ULongMult32(sizeof(ushort), usGlyphCount, out ulAllocSize) != S_OK)
                                                {
                                                    errCode = ERR_MEM;
                                                    break;
                                                }
                                                pGlyphIDArray = (ushort*)Mem.Alloc(ulAllocSize);
                                            }
                                            else
                                            {
                                                pGlyphIDArray = (ushort*)Mem.Alloc((nuint)(sizeof(ushort) * usGlyphCount));
                                            }
                                            if (pGlyphIDArray == null)
                                            {
                                                errCode = ERR_MEM;
                                                break;
                                            }
                                            if ((errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)pGlyphIDArray, WORD_CONTROL, ulOffset + usBytesRead, &ulBytesRead, usGlyphCount, sizeof(ushort))) == NO_ERROR)
                                                errCode = UpdateKeepWithCoverage(pInputBufferInfo, pabKeepGlyphs, usnGlyphs, fKeepFlag, ulOffset, gsubSubstTable.CoverageOffset, pGlyphIDArray, usGlyphCount, gsubLookup.LookupType, format);
                                            Mem.Free(pGlyphIDArray);
                                            break;
                                        }
                                        default:
                                            errCode = ERR_INVALID_GSUB;
                                            break;
                                    }
                                    break;

                                case GSUBMultipleLookupType:
                                {
                                    GSUBMULTIPLESUBSTFORMAT1 gsubSubstTable;
                                    ushort* pOffsetArray = null;
                                    if (format != 1)
                                        break;
                                    if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&gsubSubstTable, SIZEOF_GSUBMULTIPLESUBSTFORMAT1, GSUBMULTIPLESUBSTFORMAT1_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                                        break;
                                    ushort usCount = gsubSubstTable.SequenceCount;
                                    if (TTF_SAFE_CHECKS_ENABLED())
                                    {
                                        if (ULongMult32(sizeof(ushort), usCount, out ulAllocSize) != S_OK)
                                        {
                                            errCode = ERR_MEM;
                                            break;
                                        }
                                        pOffsetArray = (ushort*)Mem.Alloc(ulAllocSize);
                                    }
                                    else
                                    {
                                        pOffsetArray = (ushort*)Mem.Alloc((nuint)(sizeof(ushort) * usCount));
                                    }
                                    if (pOffsetArray == null)
                                    {
                                        errCode = ERR_MEM;
                                        break;
                                    }
                                    if ((errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)pOffsetArray, WORD_CONTROL, ulOffset + usBytesRead, &ulBytesRead, usCount, sizeof(ushort))) == NO_ERROR)
                                        errCode = UpdateKeepWithCoverage(pInputBufferInfo, pabKeepGlyphs, usnGlyphs, fKeepFlag, ulOffset, gsubSubstTable.CoverageOffset, pOffsetArray, usCount, gsubLookup.LookupType, format);
                                    Mem.Free(pOffsetArray);
                                    break;
                                }

                                case GSUBAlternateLookupType:
                                {
                                    GSUBALTERNATESUBSTFORMAT1 gsubSubstTable;
                                    ushort* pOffsetArray = null;
                                    if (format != 1)
                                        break;
                                    if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&gsubSubstTable, SIZEOF_GSUBALTERNATESUBSTFORMAT1, GSUBALTERNATESUBSTFORMAT1_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                                        break;
                                    ushort usCount = gsubSubstTable.AlternateSetCount;
                                    if (TTF_SAFE_CHECKS_ENABLED())
                                    {
                                        if (ULongMult32(sizeof(ushort), usCount, out ulAllocSize) != S_OK)
                                        {
                                            errCode = ERR_MEM;
                                            break;
                                        }
                                        pOffsetArray = (ushort*)Mem.Alloc(ulAllocSize);
                                    }
                                    else
                                    {
                                        pOffsetArray = (ushort*)Mem.Alloc((nuint)(sizeof(ushort) * usCount));
                                    }
                                    if (pOffsetArray == null)
                                    {
                                        errCode = ERR_MEM;
                                        break;
                                    }
                                    if ((errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)pOffsetArray, WORD_CONTROL, ulOffset + usBytesRead, &ulBytesRead, usCount, sizeof(ushort))) == NO_ERROR)
                                        errCode = UpdateKeepWithCoverage(pInputBufferInfo, pabKeepGlyphs, usnGlyphs, fKeepFlag, ulOffset, gsubSubstTable.CoverageOffset, pOffsetArray, usCount, gsubLookup.LookupType, format);
                                    Mem.Free(pOffsetArray);
                                    break;
                                }

                                case GSUBLigatureLookupType:
                                {
                                    GSUBLIGATURESUBSTFORMAT1 gsubSubstTable;
                                    ushort* pOffsetArray = null;
                                    if (format != 1)
                                        break;
                                    if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&gsubSubstTable, SIZEOF_GSUBLIGATURESUBSTFORMAT1, GSUBLIGATURESUBSTFORMAT1_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                                        break;
                                    ushort usCount = gsubSubstTable.LigatureSetCount;
                                    if (TTF_SAFE_CHECKS_ENABLED())
                                    {
                                        if (ULongMult32(sizeof(ushort), usCount, out ulAllocSize) != S_OK)
                                        {
                                            errCode = ERR_MEM;
                                            break;
                                        }
                                        pOffsetArray = (ushort*)Mem.Alloc(ulAllocSize);
                                    }
                                    else
                                    {
                                        pOffsetArray = (ushort*)Mem.Alloc((nuint)(sizeof(ushort) * usCount));
                                    }
                                    if (pOffsetArray == null)
                                    {
                                        errCode = ERR_MEM;
                                        break;
                                    }
                                    if ((errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)pOffsetArray, WORD_CONTROL, ulOffset + usBytesRead, &ulBytesRead, usCount, sizeof(ushort))) == NO_ERROR)
                                        errCode = UpdateKeepWithCoverage(pInputBufferInfo, pabKeepGlyphs, usnGlyphs, fKeepFlag, ulOffset, gsubSubstTable.CoverageOffset, pOffsetArray, usCount, gsubLookup.LookupType, format);
                                    Mem.Free(pOffsetArray);
                                    break;
                                }

                                default:
                                    break;
                            }

                            if (errCode != NO_ERROR)
                                break;
                        }

                        Mem.Free(substTableOffsetArray);
                        if (errCode != NO_ERROR)
                            break;
                    }
                    break;
                }

                Mem.Free(pGSUBLookupList);
                break;
            }

            if (errCode != NO_ERROR)
                return errCode;

            // Process JSTF Table
            while (true)
            {
                ulHeaderOffset = TTTableOffset(pInputBufferInfo, JSTF_TAG);
                if (ulHeaderOffset == 0)
                    break;

                if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&jstfHeader, SIZEOF_JSTFHEADER, JSTFHEADER_CONTROL, ulHeaderOffset, &usBytesRead)) != NO_ERROR)
                    break;
                if (TTF_SAFE_CHECKS_ENABLED())
                {
                    if (ULongMult32(SIZEOF_JSTFSCRIPTRECORD, jstfHeader.ScriptCount, out ulAllocSize) != S_OK)
                    {
                        errCode = ERR_MEM;
                        break;
                    }
                    scriptRecordArray = (JSTFSCRIPTRECORD*)Mem.Alloc(ulAllocSize);
                }
                else
                {
                    scriptRecordArray = (JSTFSCRIPTRECORD*)Mem.Alloc((nuint)(SIZEOF_JSTFSCRIPTRECORD * jstfHeader.ScriptCount));
                }
                if (scriptRecordArray == null)
                {
                    errCode = ERR_MEM;
                    break;
                }

                ulOffset = ulHeaderOffset;
                if ((errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)scriptRecordArray, JSTFSCRIPTRECORD_CONTROL, ulOffset + usBytesRead, &ulBytesRead, jstfHeader.ScriptCount, SIZEOF_JSTFSCRIPTRECORD)) != NO_ERROR)
                {
                    Mem.Free(scriptRecordArray);
                    break;
                }

                for (i = 0; i < jstfHeader.ScriptCount; ++i)
                {
                    if (scriptRecordArray[i].JstfScriptOffset == 0)
                        continue;
                    ulOffset = ulHeaderOffset + scriptRecordArray[i].JstfScriptOffset;
                    if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&jstfScript, SIZEOF_JSTFSCRIPT, JSTFSCRIPT_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                        break;
                    if (jstfScript.ExtenderGlyphOffset == 0)
                        continue;
                    ulOffset = ulHeaderOffset + scriptRecordArray[i].JstfScriptOffset + jstfScript.ExtenderGlyphOffset;

                    if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&jstfExtenderGlyph, SIZEOF_JSTFEXTENDERGLYPH, JSTFEXTENDERGLYPH_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                        break;

                    if (TTF_SAFE_CHECKS_ENABLED())
                    {
                        if (ULongMult32(sizeof(ushort), jstfExtenderGlyph.ExtenderGlyphCount, out ulAllocSize) != S_OK)
                        {
                            errCode = ERR_MEM;
                            break;
                        }
                        glyphIDArray = (ushort*)Mem.Alloc(ulAllocSize);
                    }
                    else
                    {
                        glyphIDArray = (ushort*)Mem.Alloc((nuint)(sizeof(ushort) * jstfExtenderGlyph.ExtenderGlyphCount));
                    }
                    if (glyphIDArray == null)
                    {
                        errCode = ERR_MEM;
                        break;
                    }
                    if ((errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)glyphIDArray, WORD_CONTROL, ulOffset + usBytesRead, &ulBytesRead, jstfExtenderGlyph.ExtenderGlyphCount, sizeof(ushort))) == NO_ERROR)
                    {
                        for (j = 0; j < jstfExtenderGlyph.ExtenderGlyphCount; ++j)
                        {
                            if (glyphIDArray[j] < usnGlyphs && pabKeepGlyphs[glyphIDArray[j]] == 0)
                                pabKeepGlyphs[glyphIDArray[j]] = (byte)(fKeepFlag + 1);
                        }
                    }
                    Mem.Free(glyphIDArray);
                    if (errCode != NO_ERROR)
                        break;
                }
                Mem.Free(scriptRecordArray);
                break;
            }

            if (errCode != NO_ERROR)
                return errCode;

            // Process BASE Table
            while (true)
            {
                ulHeaderOffset = TTTableOffset(pInputBufferInfo, BASE_TAG);
                if (ulHeaderOffset == 0)
                    break;

                if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&baseHeader, SIZEOF_BASEHEADER, BASEHEADER_CONTROL, ulHeaderOffset, &usBytesRead)) != NO_ERROR)
                    break;

                axisOffset = baseHeader.HorizAxisOffset;
                for (i = 0; i < 2; ++i, axisOffset = baseHeader.VertAxisOffset)
                {
                    if (axisOffset == 0)
                        continue;
                    ulOffset = ulHeaderOffset + axisOffset;
                    if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&baseAxis, SIZEOF_BASEAXIS, BASEAXIS_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                        break;
                    if (baseAxis.BaseScriptListOffset == 0)
                        continue;
                    ulOffset = ulHeaderOffset + axisOffset + baseAxis.BaseScriptListOffset;
                    if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&baseScriptList, SIZEOF_BASESCRIPTLIST, BASESCRIPTLIST_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                        break;
                    ulCurrentOffset = ulOffset + usBytesRead;

                    for (j = 0; j < baseScriptList.BaseScriptCount; ++j)
                    {
                        uint ulLocalOffset;

                        if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&baseScriptRecord, SIZEOF_BASESCRIPTRECORD, BASESCRIPTRECORD_CONTROL, ulCurrentOffset, &usBytesRead)) != NO_ERROR)
                            break;
                        ulCurrentOffset += usBytesRead;
                        if (baseScriptRecord.BaseScriptOffset == 0)
                            continue;

                        if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&baseScript, SIZEOF_BASESCRIPT, BASESCRIPT_CONTROL, ulOffset + baseScriptRecord.BaseScriptOffset, &usBytesRead)) != NO_ERROR)
                            break;

                        ulLangSysOffset = ulOffset + baseScriptRecord.BaseScriptOffset + usBytesRead;

                        if (baseScript.BaseValuesOffset != 0)
                        {
                            ulLocalOffset = ulOffset + baseScriptRecord.BaseScriptOffset + baseScript.BaseValuesOffset;
                            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&baseValues, SIZEOF_BASEVALUES, BASEVALUES_CONTROL, ulLocalOffset, &usBytesRead)) != NO_ERROR)
                                break;
                            ulLocalOffset += usBytesRead;
                            for (k = 0; k < baseValues.BaseCoordCount; ++k)
                            {
                                if ((errCode = ReadWord(pInputBufferInfo, &baseCoordOffset, ulLocalOffset)) != NO_ERROR)
                                    break;
                                ulLocalOffset += sizeof(ushort);
                                if ((errCode = ProcessBaseCoord(pInputBufferInfo, ulOffset + baseScriptRecord.BaseScriptOffset + baseScript.BaseValuesOffset + baseCoordOffset, pabKeepGlyphs, usnGlyphs, fKeepFlag)) != NO_ERROR)
                                    break;
                            }
                            if (errCode != NO_ERROR)
                                break;
                        }

                        if (baseScript.MinMaxOffset != 0)
                        {
                            ulLocalOffset = ulOffset + baseScriptRecord.BaseScriptOffset + baseScript.MinMaxOffset;
                            if ((errCode = ProcessMinMax(pInputBufferInfo, ulLocalOffset, pabKeepGlyphs, usnGlyphs, fKeepFlag)) != NO_ERROR)
                                break;
                        }

                        for (k = 0; k < baseScript.BaseLangSysCount; ++k)
                        {
                            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&baseLangSysRecord, SIZEOF_BASELANGSYSRECORD, BASELANGSYSRECORD_CONTROL, ulLangSysOffset, &usBytesRead)) != NO_ERROR)
                                break;
                            ulLangSysOffset += usBytesRead;
                            if (baseLangSysRecord.MinMaxOffset != 0)
                            {
                                if ((errCode = ProcessMinMax(pInputBufferInfo, ulOffset + baseScriptRecord.BaseScriptOffset + baseLangSysRecord.MinMaxOffset, pabKeepGlyphs, usnGlyphs, fKeepFlag)) != NO_ERROR)
                                    break;
                            }
                        }
                        if (errCode != NO_ERROR)
                            break;
                    }
                    if (errCode != NO_ERROR)
                        break;
                }
                break;
            }

            return errCode;
        }
    }
}
