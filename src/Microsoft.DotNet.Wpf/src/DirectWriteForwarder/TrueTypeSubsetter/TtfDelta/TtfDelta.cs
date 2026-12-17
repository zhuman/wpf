// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using static MS.Internal.TtfDelta.IntSafe;
using static MS.Internal.TtfDelta.MakeGlst;
using static MS.Internal.TtfDelta.ModCmapClass;
using static MS.Internal.TtfDelta.ModGlyf;
using static MS.Internal.TtfDelta.ModSbitClass;
using static MS.Internal.TtfDelta.ModTable;
using static MS.Internal.TtfDelta.TtfAcc;
using static MS.Internal.TtfDelta.TtfConst;
using static MS.Internal.TtfDelta.TtfControlTables;
using static MS.Internal.TtfDelta.TtfError;
using static MS.Internal.TtfDelta.TtfSafeChecks;
using static MS.Internal.TtfDelta.TtfTabl1;
using static MS.Internal.TtfDelta.TtfTable;

namespace MS.Internal.TtfDelta
{
    internal static unsafe class TtfDelta
    {
        internal static short TTCOffsetTableOffset(
            byte* puchSrcBuffer,
            uint ulSrcBufferSize,
            ushort usTTCIndex,
            uint* pulOffsetTableOffset)
        {
            TTFACC_FILEBUFFERINFO inputBufferInfo;
            TTC_HEADER ttcHeader;
            ushort usBytesRead;
            short errCode;

            inputBufferInfo.puchBuffer = puchSrcBuffer;
            inputBufferInfo.ulBufferSize = ulSrcBufferSize;
            inputBufferInfo.ulOffsetTableOffset = *pulOffsetTableOffset = 0;
            inputBufferInfo.lpfnReAllocate = null;

            if ((errCode = ReadGeneric(&inputBufferInfo, (byte*)&ttcHeader, SIZEOF_TTC_HEADER, TTC_HEADER_CONTROL, 0, &usBytesRead)) != NO_ERROR)
                return errCode;
            uint ulOffset = usBytesRead;

            if (ttcHeader.TTCTag != TTC_LONG_TAG)
                return ERR_NOT_TTC;

            if (usTTCIndex >= ttcHeader.DirectoryCount)
                return ERR_INVALID_TTC_INDEX;

            ulOffset += (uint)(GetGenericSize(LONG_CONTROL) * usTTCIndex);
            if ((errCode = ReadLong(&inputBufferInfo, pulOffsetTableOffset, ulOffset)) != NO_ERROR)
                return errCode;

            return errCode;
        }

        private static short ExitCleanup(short errCode)
        {
            Mem.End();
            return errCode;
        }

        private static short CopyOffsetDirectoryTables(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            ushort usFormat,
            uint* pulNewOutOffset)
        {
            DIRECTORY* aDirectory;
            DIRECTORY directory;
            OFFSET_TABLE offsetTable;
            DTTF_HEADER dttfHeader;
            ushort usBytesRead;
            ushort usBytesWritten;
            uint ulBytesWritten;
            short errCode;

            uint ulDttfOffset = TTTableOffset(pInputBufferInfo, DTTF_TAG);
            if (ulDttfOffset != DIRECTORY_ERROR)
            {
                if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&dttfHeader, SIZEOF_DTTF_HEADER, DTTF_HEADER_CONTROL, ulDttfOffset, &usBytesRead)) != NO_ERROR)
                    return errCode;
                if (dttfHeader.format != TTFDELTA_MERGE)
                    return ERR_INVALID_DELTA_FORMAT;
            }

            uint ulOffset = pInputBufferInfo->ulOffsetTableOffset;
            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&offsetTable, SIZEOF_OFFSET_TABLE, OFFSET_TABLE_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                return errCode;
            ushort usnTables = offsetTable.numTables;
            ulOffset += usBytesRead;

            uint extra = ulDttfOffset == 0 ? 1u : 0u;
            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32((uint)usnTables + extra, (uint)sizeof(DIRECTORY), out uint ulAllocSize) != S_OK)
                    return ERR_MEM;
                aDirectory = (DIRECTORY*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                aDirectory = (DIRECTORY*)Mem.Alloc((nuint)((usnTables + extra) * (uint)sizeof(DIRECTORY)));
            }
            if (aDirectory == null)
                return ERR_MEM;

            ushort usnNewTables = 0;
            for (ushort usTableIdx = 0; usTableIdx < usnTables; usTableIdx++)
            {
                errCode = ReadGeneric(pInputBufferInfo, (byte*)&directory, SIZEOF_DIRECTORY, DIRECTORY_CONTROL, ulOffset, &usBytesRead);
                ulOffset += usBytesRead;

                if (errCode != NO_ERROR)
                {
                    Mem.Free(aDirectory);
                    return errCode;
                }

                if (usFormat == TTFDELTA_DELTA)
                {
                    switch (directory.tag)
                    {
                        case HEAD_LONG_TAG:
                        case MAXP_LONG_TAG:
                        case HHEA_LONG_TAG:
                        case VHEA_LONG_TAG:
                        case CMAP_LONG_TAG:
                        case GLYF_LONG_TAG:
                        case EBLC_LONG_TAG:
                        case EBDT_LONG_TAG:
                        case BLOC_LONG_TAG:
                        case BDAT_LONG_TAG:
                        case LTSH_LONG_TAG:
                        case HMTX_LONG_TAG:
                        case VMTX_LONG_TAG:
                        case HDMX_LONG_TAG:
                        case LOCA_LONG_TAG:
                        case DTTF_LONG_TAG:
                            break;
                        default:
                            continue;
                    }
                }
                else
                {
                    // Strip OpenType color glyph tables during subsetting: TtfDelta only retains
                    // glyf outlines for explicitly requested glyphs, so copying COLR/CPAL/SVG/
                    // CBDT/CBLC/sbix verbatim would bloat subsets and leave dangling sub-glyph
                    // references to zeroed-out glyf entries.
                    switch (directory.tag)
                    {
                        case COLR_LONG_TAG:
                        case CPAL_LONG_TAG:
                        case SVG_LONG_TAG:
                        case CBDT_LONG_TAG:
                        case CBLC_LONG_TAG:
                        case SBIX_LONG_TAG:
                            continue;
                    }
                }

                aDirectory[usnNewTables].length = 0;
                aDirectory[usnNewTables].offset = DIRECTORY_ERROR;
                aDirectory[usnNewTables].tag = directory.tag;
                ++usnNewTables;
            }

            if ((ulDttfOffset == 0 && usFormat == TTFDELTA_SUBSET1) || usFormat == TTFDELTA_DELTA)
            {
                aDirectory[usnNewTables].length = 0;
                aDirectory[usnNewTables].offset = DIRECTORY_ERROR;
                aDirectory[usnNewTables].tag = DTTF_LONG_TAG;
                ++usnNewTables;
                SortByTag(aDirectory, usnNewTables);
            }

            offsetTable.numTables = usnNewTables;
            ulOffset = pOutputBufferInfo->ulOffsetTableOffset;
            errCode = WriteGeneric(pOutputBufferInfo, (byte*)&offsetTable, SIZEOF_OFFSET_TABLE, OFFSET_TABLE_CONTROL, ulOffset, &usBytesWritten);
            ulOffset += usBytesWritten;
            if (errCode == NO_ERROR)
            {
                errCode = WriteGenericRepeat(pOutputBufferInfo, (byte*)aDirectory, DIRECTORY_CONTROL, ulOffset, &ulBytesWritten, usnNewTables, SIZEOF_DIRECTORY);
                if (errCode == NO_ERROR)
                    *pulNewOutOffset = ulOffset + ulBytesWritten;
            }

            Mem.Free(aDirectory);
            return errCode;
        }

        private static short CopyForgottenTables(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            uint* pulNewOutOffset)
        {
            DIRECTORY* aDirectory;
            OFFSET_TABLE offsetTable;
            ushort usBytesRead;
            uint ulBytesRead;
            short errCode;
            Span<byte> szTag = stackalloc byte[5];

            uint ulOffset = pOutputBufferInfo->ulOffsetTableOffset;
            if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&offsetTable, SIZEOF_OFFSET_TABLE, OFFSET_TABLE_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                return ERR_MEM;
            ulOffset += usBytesRead;

            ushort usnTables = offsetTable.numTables;
            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(usnTables, (uint)sizeof(DIRECTORY), out uint ulAllocSize) != S_OK)
                    return ERR_MEM;
                aDirectory = (DIRECTORY*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                aDirectory = (DIRECTORY*)Mem.Alloc((nuint)(usnTables * sizeof(DIRECTORY)));
            }
            if (aDirectory == null)
                return ERR_MEM;

            errCode = ReadGenericRepeat(pOutputBufferInfo, (byte*)aDirectory, DIRECTORY_CONTROL, ulOffset, &ulBytesRead, usnTables, SIZEOF_DIRECTORY);
            if (errCode != NO_ERROR)
            {
                Mem.Free(aDirectory);
                return errCode;
            }

            SortByOffset(aDirectory, usnTables);

            for (ushort usTableIdx = 0; usTableIdx < usnTables; usTableIdx++)
            {
                if (aDirectory[usTableIdx].length == 0 &&
                    aDirectory[usTableIdx].offset == DIRECTORY_ERROR)
                {
                    if (aDirectory[usTableIdx].tag != DELETETABLETAG)
                    {
                        ConvertLongTagToString(aDirectory[usTableIdx].tag, szTag);
                        if ((errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, szTag.Slice(0, 4), pulNewOutOffset)) != NO_ERROR)
                            break;
                    }
                }
                else
                {
                    break;
                }
            }

            Mem.Free(aDirectory);
            return errCode;
        }

        private static void FillGlyphIndexArray(
            byte* puchKeepGlyphList,
            ushort usGlyphListCount,
            ushort* pusGlyphIndexArray,
            ushort usDttfGlyphIndexCount)
        {
            ushort usGlyphIndex = 0;
            for (ushort i = 0; i < usGlyphListCount && usGlyphIndex < usDttfGlyphIndexCount; ++i)
            {
                if (puchKeepGlyphList[i] != 0)
                {
                    pusGlyphIndexArray[usGlyphIndex] = i;
                    ++usGlyphIndex;
                }
            }
        }

        private static short CompactMaxpLocaTable(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            byte* puchKeepGlyphList,
            ushort usGlyphListCount,
            ushort usDttfGlyphIndexCount)
        {
            ushort usBytesWritten;
            short errCode = NO_ERROR;
            uint* aulLoca;
            uint ulLocaLength;
            MAXP maxP;
            HEAD head;

            if (usDttfGlyphIndexCount == 0)
                return errCode;

            if (GetHead(pOutputBufferInfo, &head) == 0)
                return ERR_MISSING_HEAD;

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                uint ulLocaCount = (uint)usGlyphListCount + 1u;
                if (ULongMult32(ulLocaCount, sizeof(uint), out uint ulAllocSize) != S_OK)
                    return ERR_MEM;
                aulLoca = (uint*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                aulLoca = (uint*)Mem.Alloc((nuint)((usGlyphListCount + 1) * sizeof(uint)));
            }
            if (aulLoca == null)
                return ERR_MEM;

            uint ulLocaOffset = GetLoca(pOutputBufferInfo, aulLoca, (uint)usGlyphListCount + 1u);
            if (ulLocaOffset == 0)
            {
                Mem.Free(aulLoca);
                return ERR_MISSING_LOCA;
            }

            if (head.indexToLocFormat == SHORT_OFFSETS)
            {
                for (ushort i = 0, j = 0; i <= usGlyphListCount && j <= usDttfGlyphIndexCount; i++)
                {
                    if (j == usDttfGlyphIndexCount || (i < usGlyphListCount && puchKeepGlyphList[i] != 0))
                    {
                        ushort usOffset = (ushort)(aulLoca[i] / 2u);
                        if ((errCode = WriteWord(pOutputBufferInfo, usOffset, ulLocaOffset + (uint)j * sizeof(ushort))) != NO_ERROR)
                            break;
                        ++j;
                    }
                    if (CMAP_SAFE_CHECKS_ENABLED())
                    {
                        if (i == usGlyphListCount)
                            break;
                    }
                }
                ulLocaLength = ((uint)usDttfGlyphIndexCount + 1u) * sizeof(ushort);
            }
            else
            {
                for (ushort i = 0, j = 0; i <= usGlyphListCount && j <= usDttfGlyphIndexCount; i++)
                {
                    if (j == usDttfGlyphIndexCount || (i < usGlyphListCount && puchKeepGlyphList[i] != 0))
                    {
                        if ((errCode = WriteLong(pOutputBufferInfo, aulLoca[i], ulLocaOffset + (uint)j * sizeof(uint))) != NO_ERROR)
                            break;
                        ++j;
                    }
                    if (CMAP_SAFE_CHECKS_ENABLED())
                    {
                        if (i == usGlyphListCount)
                            break;
                    }
                }
                ulLocaLength = ((uint)usDttfGlyphIndexCount + 1u) * sizeof(uint);
            }

            Mem.Free(aulLoca);
            if ((errCode = UpdateDirEntry(pOutputBufferInfo, LOCA_TAG, ulLocaLength)) != NO_ERROR)
                return errCode;

            uint ulMaxpOffset = GetMaxp(pOutputBufferInfo, &maxP);
            if (ulMaxpOffset == 0)
                return ERR_MISSING_MAXP;

            maxP.numGlyphs = usDttfGlyphIndexCount;
            if (errCode == NO_ERROR)
                errCode = WriteGeneric(pOutputBufferInfo, (byte*)&maxP, SIZEOF_MAXP, MAXP_CONTROL, ulMaxpOffset, &usBytesWritten);
            return errCode;
        }

        private static short UpdatePrivateTable(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            uint* pulNewOutOffset,
            ushort* pusGlyphIndexArray,
            ushort usDttfGlyphIndexCount,
            ushort usNumGlyphs,
            ushort usFormat,
            uint ulCheckSum)
        {
            DTTF_HEADER dttfHeader;
            DIRECTORY dttfDirectory;
            short errCode;
            ushort usBytesWritten;

            if (usFormat != TTFDELTA_SUBSET1 && usFormat != TTFDELTA_DELTA)
                return NO_ERROR;

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (usDttfGlyphIndexCount == 0)
                    return ERR_GENERIC;
            }

            uint ulOffset = GetTTDirectory(pOutputBufferInfo, DTTF_TAG, &dttfDirectory);

            if ((errCode = ZeroLongWordAlign(pOutputBufferInfo, *pulNewOutOffset, &dttfDirectory.offset)) != NO_ERROR)
                return errCode;

            dttfDirectory.length = GetGenericSize(DTTF_HEADER_CONTROL) + (uint)usDttfGlyphIndexCount * sizeof(ushort);

            if (ulOffset == DIRECTORY_ERROR)
                return ERR_GENERIC;
            if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&dttfDirectory, SIZEOF_DIRECTORY, DIRECTORY_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                return errCode;

            dttfHeader.version = CURRENT_DTTF_VERSION;
            dttfHeader.checkSum = ulCheckSum;
            dttfHeader.originalNumGlyphs = usNumGlyphs;
            dttfHeader.maxGlyphIndexUsed = pusGlyphIndexArray[usDttfGlyphIndexCount - 1];
            dttfHeader.format = usFormat;
            dttfHeader.fflags = 0;
            dttfHeader.glyphCount = usDttfGlyphIndexCount;
            ulOffset = dttfDirectory.offset;

            if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&dttfHeader, SIZEOF_DTTF_HEADER, DTTF_HEADER_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                return errCode;

            ulOffset += usBytesWritten;
            for (ushort i = 0; i < usDttfGlyphIndexCount; ++i)
            {
                if ((errCode = WriteWord(pOutputBufferInfo, pusGlyphIndexArray[i], ulOffset)) != NO_ERROR)
                    return errCode;
                ulOffset += sizeof(ushort);
            }

            if ((errCode = ZeroLongWordAlign(pOutputBufferInfo, ulOffset, &ulOffset)) != NO_ERROR)
                return errCode;
            *pulNewOutOffset = ulOffset;

            return NO_ERROR;
        }

        private static short CalcOutputBufferSize(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ushort usGlyphListCount,
            ushort usGlyphKeepCount,
            ushort usFormat,
            uint ulSrcBufferSize,
            uint* pulOutputBufferLength)
        {
            uint ulGlyphDependentDataLength = 0;
            uint ulKeepTablesLength = 0;

            int flDiscardPercent = ((usGlyphListCount - usGlyphKeepCount) * 100) / usGlyphListCount;
            flDiscardPercent -= 10;
            if (flDiscardPercent < 0)
                flDiscardPercent = 0;
            int flKeepPercent = 100 - flDiscardPercent;

            uint ulEBDTTableLength = TTTableLength(pInputBufferInfo, EBDT_TAG);
            uint ulBdatTableLength = TTTableLength(pInputBufferInfo, BDAT_TAG);
            if (ulEBDTTableLength != DIRECTORY_ERROR && ulEBDTTableLength == ulBdatTableLength)
            {
                uint ulEBDTTableOffset = TTTableOffset(pInputBufferInfo, EBDT_TAG);
                if (ulEBDTTableOffset != TTTableOffset(pInputBufferInfo, BDAT_TAG))
                    ulBdatTableLength = 0;
            }

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (UIntAdd32(ulEBDTTableLength, ulBdatTableLength, out uint ulAllGlyphsLength) != S_OK)
                    return ERR_GENERIC;
                if (UIntAdd32(ulAllGlyphsLength, TTTableLength(pInputBufferInfo, GLYF_TAG), out ulAllGlyphsLength) != S_OK)
                    return ERR_GENERIC;

                if (usFormat == TTFDELTA_DELTA || usFormat == TTFDELTA_SUBSET1)
                {
                    ulGlyphDependentDataLength = TTTableLength(pInputBufferInfo, LTSH_TAG);
                    if (UIntAdd32(ulGlyphDependentDataLength, TTTableLength(pInputBufferInfo, HMTX_TAG), out ulGlyphDependentDataLength) != S_OK)
                        return ERR_GENERIC;
                    if (UIntAdd32(ulGlyphDependentDataLength, TTTableLength(pInputBufferInfo, VMTX_TAG), out ulGlyphDependentDataLength) != S_OK)
                        return ERR_GENERIC;
                    if (UIntAdd32(ulGlyphDependentDataLength, TTTableLength(pInputBufferInfo, HDMX_TAG), out ulGlyphDependentDataLength) != S_OK)
                        return ERR_GENERIC;
                    if (UIntAdd32(ulGlyphDependentDataLength, TTTableLength(pInputBufferInfo, LOCA_TAG), out ulGlyphDependentDataLength) != S_OK)
                        return ERR_GENERIC;
                }
                if (UIntAdd32(ulGlyphDependentDataLength, ulAllGlyphsLength, out ulGlyphDependentDataLength) != S_OK)
                    return ERR_GENERIC;

                if (usFormat == TTFDELTA_DELTA)
                {
                    ulKeepTablesLength = TTTableLength(pInputBufferInfo, HEAD_TAG);
                    if (UIntAdd32(ulKeepTablesLength, TTTableLength(pInputBufferInfo, MAXP_TAG), out ulKeepTablesLength) != S_OK)
                        return ERR_GENERIC;
                    if (UIntAdd32(ulKeepTablesLength, TTTableLength(pInputBufferInfo, HHEA_TAG), out ulKeepTablesLength) != S_OK)
                        return ERR_GENERIC;
                    if (UIntAdd32(ulKeepTablesLength, TTTableLength(pInputBufferInfo, VHEA_TAG), out ulKeepTablesLength) != S_OK)
                        return ERR_GENERIC;
                    if (UIntAdd32(ulKeepTablesLength, TTTableLength(pInputBufferInfo, CMAP_TAG), out ulKeepTablesLength) != S_OK)
                        return ERR_GENERIC;
                    if (ulEBDTTableLength > 0)
                    {
                        if (UIntAdd32(ulKeepTablesLength, TTTableLength(pInputBufferInfo, EBLC_TAG), out ulKeepTablesLength) != S_OK)
                            return ERR_GENERIC;
                    }
                    if (ulBdatTableLength > 0)
                    {
                        if (UIntAdd32(ulKeepTablesLength, TTTableLength(pInputBufferInfo, BLOC_TAG), out ulKeepTablesLength) != S_OK)
                            return ERR_GENERIC;
                    }

                    if (UIntAdd32(ulKeepTablesLength, unchecked((uint)flKeepPercent * ulGlyphDependentDataLength / 100u), out *pulOutputBufferLength) != S_OK)
                        return ERR_GENERIC;
                }
                else
                {
                    *pulOutputBufferLength = unchecked(ulSrcBufferSize - ((uint)flDiscardPercent * ulGlyphDependentDataLength / 100u));
                }
            }
            else
            {
                uint ulAllGlyphsLength = unchecked(ulEBDTTableLength + ulBdatTableLength + TTTableLength(pInputBufferInfo, GLYF_TAG));

                if (usFormat == TTFDELTA_DELTA || usFormat == TTFDELTA_SUBSET1)
                {
                    ulGlyphDependentDataLength = TTTableLength(pInputBufferInfo, LTSH_TAG);
                    ulGlyphDependentDataLength += TTTableLength(pInputBufferInfo, HMTX_TAG);
                    ulGlyphDependentDataLength += TTTableLength(pInputBufferInfo, VMTX_TAG);
                    ulGlyphDependentDataLength += TTTableLength(pInputBufferInfo, HDMX_TAG);
                    ulGlyphDependentDataLength += TTTableLength(pInputBufferInfo, LOCA_TAG);
                }
                ulGlyphDependentDataLength += ulAllGlyphsLength;

                if (usFormat == TTFDELTA_DELTA)
                {
                    ulKeepTablesLength = TTTableLength(pInputBufferInfo, HEAD_TAG);
                    ulKeepTablesLength += TTTableLength(pInputBufferInfo, MAXP_TAG);
                    ulKeepTablesLength += TTTableLength(pInputBufferInfo, HHEA_TAG);
                    ulKeepTablesLength += TTTableLength(pInputBufferInfo, VHEA_TAG);
                    ulKeepTablesLength += TTTableLength(pInputBufferInfo, CMAP_TAG);
                    if (ulEBDTTableLength > 0)
                        ulKeepTablesLength += TTTableLength(pInputBufferInfo, EBLC_TAG);
                    if (ulBdatTableLength > 0)
                        ulKeepTablesLength += TTTableLength(pInputBufferInfo, BLOC_TAG);

                    *pulOutputBufferLength = unchecked(ulKeepTablesLength + ((uint)flKeepPercent * ulGlyphDependentDataLength / 100u));
                }
                else
                {
                    *pulOutputBufferLength = unchecked(ulSrcBufferSize - ((uint)flDiscardPercent * ulGlyphDependentDataLength / 100u));
                }
            }

            return NO_ERROR;
        }

        internal static short CreateDeltaTTF(
            byte* puchSrcBuffer,
            uint ulSrcBufferSize,
            byte** ppuchDestBuffer,
            uint* pulDestBufferSize,
            uint* pulBytesWritten,
            ushort usFormat,
            ushort usLanguage,
            ushort usPlatform,
            ushort usEncoding,
            ushort usListType,
            ushort* pusKeepCharCodeList,
            ushort usListCount,
            delegate*<void*, nuint, void*> lpfnReAllocate,
            delegate*<void*, void> lpfnFree,
            uint ulOffsetTableOffset,
            void* lpvReserved)
        {
            short errCode;
            ushort usGlyphListCount = 0;
            TTFACC_FILEBUFFERINFO inputBufferInfo;
            byte* puchKeepGlyphList = null;
            ushort usMaxGlyphIndexUsed;
            ushort usGlyphKeepCount = 0;
            ushort i, j;

            uint* pulTempKeepCharCodeList = stackalloc uint[4];
            pulTempKeepCharCodeList[0] = 'd';
            pulTempKeepCharCodeList[1] = 'r';
            pulTempKeepCharCodeList[2] = 'M';
            pulTempKeepCharCodeList[3] = '\"';

            uint* pulKeepCharCodeList = null;
            ushort usCharCount = 0;

            if (pusKeepCharCodeList != null)
            {
                if (usListType == TTFDELTA_GLYPHLIST)
                {
                    inputBufferInfo.puchBuffer = puchSrcBuffer;
                    inputBufferInfo.ulBufferSize = ulSrcBufferSize;
                    inputBufferInfo.ulOffsetTableOffset = ulOffsetTableOffset;
                    inputBufferInfo.lpfnReAllocate = null;

                    usGlyphListCount = GetNumGlyphs(&inputBufferInfo);
                    if (usGlyphListCount == 0)
                        return ExitCleanup(ERR_NO_GLYPHS);

                    puchKeepGlyphList = (byte*)Mem.Alloc(usGlyphListCount);
                    if (puchKeepGlyphList == null)
                        return ExitCleanup(ERR_MEM);

                    if ((errCode = MakeKeepGlyphList(
                        &inputBufferInfo,
                        TTFDELTA_CHARLIST,
                        3,
                        1,
                        pulTempKeepCharCodeList,
                        4,
                        puchKeepGlyphList,
                        usGlyphListCount,
                        &usMaxGlyphIndexUsed,
                        &usGlyphKeepCount,
                        false)) != NO_ERROR)
                    {
                        Mem.Free(puchKeepGlyphList);
                        return ExitCleanup(errCode);
                    }

                    if (TTF_SAFE_CHECKS_ENABLED())
                    {
                        uint ulCharCount = (uint)usListCount + (uint)usGlyphKeepCount;
                        if (ulCharCount > ushort.MaxValue)
                        {
                            Mem.Free(puchKeepGlyphList);
                            return ExitCleanup(ERR_PARAMETER11);
                        }
                        usCharCount = (ushort)ulCharCount;

                        if (ULongMult32(usCharCount, sizeof(uint), out uint ulCharAllocSize) != S_OK)
                        {
                            Mem.Free(puchKeepGlyphList);
                            return ExitCleanup(ERR_MEM);
                        }
                        pulKeepCharCodeList = (uint*)Mem.Alloc(ulCharAllocSize);
                    }
                    else
                    {
                        usCharCount = unchecked((ushort)(usListCount + usGlyphKeepCount));
                        pulKeepCharCodeList = (uint*)Mem.Alloc((nuint)(usCharCount * sizeof(uint)));
                    }
                    if (pulKeepCharCodeList == null)
                    {
                        Mem.Free(puchKeepGlyphList);
                        return ERR_MEM;
                    }

                    for (i = 0; i < usListCount; i++)
                        pulKeepCharCodeList[i] = pusKeepCharCodeList[i];

                    for (i = 0, j = usListCount; i <= usMaxGlyphIndexUsed && j < usCharCount; i++)
                    {
                        if (puchKeepGlyphList[i] != 0)
                            pulKeepCharCodeList[j++] = i;
                    }

                    Mem.Free(puchKeepGlyphList);
                }
                else
                {
                    if (TTF_SAFE_CHECKS_ENABLED())
                    {
                        if (usListCount > (ushort)(ushort.MaxValue - 4))
                            return ERR_PARAMETER11;
                        pulKeepCharCodeList = (uint*)Mem.Alloc(((nuint)usListCount + 4u) * sizeof(uint));
                    }
                    else
                    {
                        pulKeepCharCodeList = (uint*)Mem.Alloc((nuint)((usListCount + 4) * sizeof(uint)));
                    }
                    if (pulKeepCharCodeList == null)
                        return ERR_MEM;

                    if (UTF16toUCS4(pusKeepCharCodeList, usListCount, pulKeepCharCodeList, usListCount, &usCharCount) != NO_ERROR)
                    {
                        Mem.Free(pulKeepCharCodeList);
                        return ERR_MEM;
                    }

                    for (i = 0; i < 4; i++)
                        pulKeepCharCodeList[usCharCount + i] = pulTempKeepCharCodeList[i];
                    usCharCount = (ushort)(usCharCount + 4);
                }
            }

            errCode = CreateDeltaTTFEx(
                puchSrcBuffer,
                ulSrcBufferSize,
                ppuchDestBuffer,
                pulDestBufferSize,
                pulBytesWritten,
                usFormat,
                usLanguage,
                usPlatform,
                usEncoding,
                usListType,
                pulKeepCharCodeList,
                usCharCount,
                lpfnReAllocate,
                lpfnFree,
                ulOffsetTableOffset,
                lpvReserved);

            if (pulKeepCharCodeList != null)
                Mem.Free(pulKeepCharCodeList);

            return errCode;
        }

        internal static short CreateDeltaTTFEx(
            byte* puchSrcBuffer,
            uint ulSrcBufferSize,
            byte** ppuchDestBuffer,
            uint* pulDestBufferSize,
            uint* pulBytesWritten,
            ushort usFormat,
            ushort usLanguage,
            ushort usPlatform,
            ushort usEncoding,
            ushort usListType,
            uint* pulKeepCharCodeList,
            ushort usListCount,
            delegate*<void*, nuint, void*> lpfnReAllocate,
            delegate*<void*, void> lpfnFree,
            uint ulOffsetTableOffset,
            void* lpvReserved)
        {
            ushort usGlyphListCount = 0;
            ushort usDttfGlyphIndexCount = 0;
            ushort usGlyphKeepCount = 0;
            byte* puchKeepGlyphList = null;
            ushort* pusGlyphIndexArray = null;
            short errCode = NO_ERROR;
            ushort usMaxGlyphIndexUsed;
            ushort os2MinChr = ushort.MaxValue;
            ushort os2MaxChr = 0;
            uint checkSumAdjustment = 0;
            bool modHdmx = true;
            uint ulNewOutOffset = 0;
            TTFACC_FILEBUFFERINFO outputBufferInfo;
            TTFACC_FILEBUFFERINFO inputBufferInfo;

            if (puchSrcBuffer == null)
                return ERR_PARAMETER0;
            if (ulSrcBufferSize == 0)
                return ERR_PARAMETER1;
            if (ppuchDestBuffer == null)
                return ERR_PARAMETER2;
            if (pulDestBufferSize == null)
                return ERR_PARAMETER3;
            if (pulBytesWritten == null)
                return ERR_PARAMETER4;
            if (usFormat > TTFDELTA_DELTA)
                return ERR_PARAMETER5;

            if (Mem.Init() != 0)
                return ERR_MEM;

            inputBufferInfo.puchBuffer = puchSrcBuffer;
            inputBufferInfo.ulBufferSize = ulSrcBufferSize;
            inputBufferInfo.ulOffsetTableOffset = ulOffsetTableOffset;
            inputBufferInfo.lpfnReAllocate = null;

            *pulBytesWritten = 0;

            usGlyphListCount = GetNumGlyphs(&inputBufferInfo);
            if (usGlyphListCount == 0)
                return ExitCleanup(ERR_NO_GLYPHS);

            puchKeepGlyphList = (byte*)Mem.Alloc(usGlyphListCount);
            if (puchKeepGlyphList == null)
                return ExitCleanup(ERR_MEM);

            if ((errCode = MakeKeepGlyphList(
                &inputBufferInfo,
                usListType,
                usPlatform,
                usEncoding,
                pulKeepCharCodeList,
                usListCount,
                puchKeepGlyphList,
                usGlyphListCount,
                &usMaxGlyphIndexUsed,
                &usGlyphKeepCount,
                true)) != NO_ERROR)
            {
                Mem.Free(puchKeepGlyphList);
                return ExitCleanup(errCode);
            }

            if (*ppuchDestBuffer == null || *pulDestBufferSize == 0)
            {
                if (TTF_SAFE_CHECKS_ENABLED())
                {
                    if ((errCode = CalcOutputBufferSize(&inputBufferInfo, usGlyphListCount, usGlyphKeepCount, usFormat, ulSrcBufferSize, pulDestBufferSize)) != NO_ERROR)
                    {
                        Mem.Free(puchKeepGlyphList);
                        return ExitCleanup(errCode);
                    }
                }
                else
                {
                    CalcOutputBufferSize(&inputBufferInfo, usGlyphListCount, usGlyphKeepCount, usFormat, ulSrcBufferSize, pulDestBufferSize);
                }

                *ppuchDestBuffer = (byte*)lpfnReAllocate(null, *pulDestBufferSize);
                if (*ppuchDestBuffer == null)
                {
                    errCode = ERR_MEM;
                    Mem.Free(puchKeepGlyphList);
                    return ExitCleanup(errCode);
                }
            }

            outputBufferInfo.puchBuffer = *ppuchDestBuffer;
            outputBufferInfo.ulBufferSize = *pulDestBufferSize;
            outputBufferInfo.ulOffsetTableOffset = 0;
            outputBufferInfo.lpfnReAllocate = lpfnReAllocate;

            *ppuchDestBuffer = null;

            if (usFormat == TTFDELTA_SUBSET1 || usFormat == TTFDELTA_DELTA)
                usDttfGlyphIndexCount = usGlyphKeepCount;

            while (true)
            {
                if ((errCode = CopyOffsetDirectoryTables(&inputBufferInfo, &outputBufferInfo, usFormat, &ulNewOutOffset)) != NO_ERROR)
                    break;
                if ((errCode = CopyTableOver(&outputBufferInfo, &inputBufferInfo, HEAD_TAG, &ulNewOutOffset)) != NO_ERROR)
                    break;
                if ((errCode = CopyTableOver(&outputBufferInfo, &inputBufferInfo, HHEA_TAG, &ulNewOutOffset)) != NO_ERROR)
                    break;
                if ((errCode = CopyTableOver(&outputBufferInfo, &inputBufferInfo, MAXP_TAG, &ulNewOutOffset)) != NO_ERROR)
                    break;
                if (usFormat != TTFDELTA_DELTA)
                {
                    CopyTableOver(&outputBufferInfo, &inputBufferInfo, OS2_TAG, &ulNewOutOffset);
                }
                if ((errCode = ModXmtxXhea(&inputBufferInfo, &outputBufferInfo, puchKeepGlyphList, usGlyphListCount, usDttfGlyphIndexCount, usMaxGlyphIndexUsed, true, &ulNewOutOffset)) != NO_ERROR)
                {
                    if (errCode == ERR_WOULD_GROW)
                        modHdmx = false;
                    else
                        break;
                }
                if ((errCode = ModLTSH(&inputBufferInfo, &outputBufferInfo, puchKeepGlyphList, usGlyphListCount, usDttfGlyphIndexCount, &ulNewOutOffset)) != NO_ERROR)
                    break;
                if ((errCode = ModVDMX(&inputBufferInfo, &outputBufferInfo, usFormat, &ulNewOutOffset)) != NO_ERROR)
                    break;
                if (modHdmx)
                {
                    if ((errCode = ModHdmx(&inputBufferInfo, &outputBufferInfo, puchKeepGlyphList, usGlyphListCount, usDttfGlyphIndexCount, &ulNewOutOffset)) != NO_ERROR)
                        break;
                }
                else
                {
                    CopyTableOver(&outputBufferInfo, &inputBufferInfo, HDMX_TAG, &ulNewOutOffset);
                }
                if ((errCode = ModCmap(&inputBufferInfo, &outputBufferInfo, puchKeepGlyphList, usGlyphListCount, &os2MinChr, &os2MaxChr, &ulNewOutOffset)) != NO_ERROR)
                    break;
                if (usFormat != TTFDELTA_DELTA)
                {
                    CopyTableOver(&outputBufferInfo, &inputBufferInfo, FPGM_TAG, &ulNewOutOffset);
                    CopyTableOver(&outputBufferInfo, &inputBufferInfo, PREP_TAG, &ulNewOutOffset);
                    CopyTableOver(&outputBufferInfo, &inputBufferInfo, CVT_TAG, &ulNewOutOffset);
                }
                if ((errCode = ModGlyfLocaAndHead(&inputBufferInfo, &outputBufferInfo, puchKeepGlyphList, usGlyphListCount, &checkSumAdjustment, &ulNewOutOffset)) != NO_ERROR)
                    break;
                if ((errCode = ModMaxP(&inputBufferInfo, &outputBufferInfo, &ulNewOutOffset)) != NO_ERROR)
                    break;
                if ((errCode = ModOS2(&inputBufferInfo, &outputBufferInfo, os2MinChr, os2MaxChr, usFormat, &ulNewOutOffset)) != NO_ERROR)
                    break;
                if ((errCode = ModKern(&inputBufferInfo, &outputBufferInfo, puchKeepGlyphList, usGlyphListCount, usFormat, &ulNewOutOffset)) != NO_ERROR)
                    break;
                if ((errCode = ModName(&inputBufferInfo, &outputBufferInfo, usLanguage, usFormat, &ulNewOutOffset)) != NO_ERROR)
                    break;
                if ((errCode = ModPost(&inputBufferInfo, &outputBufferInfo, usFormat, &ulNewOutOffset)) != NO_ERROR)
                    break;
                CopyTableOver(&outputBufferInfo, &inputBufferInfo, GASP_TAG, &ulNewOutOffset);
                CopyTableOver(&outputBufferInfo, &inputBufferInfo, PCLT_TAG, &ulNewOutOffset);
                CopyTableOver(&outputBufferInfo, &inputBufferInfo, VHEA_TAG, &ulNewOutOffset);
                if ((errCode = ModXmtxXhea(&inputBufferInfo, &outputBufferInfo, puchKeepGlyphList, usGlyphListCount, usDttfGlyphIndexCount, usMaxGlyphIndexUsed, false, &ulNewOutOffset)) != NO_ERROR)
                {
                    if (errCode != ERR_WOULD_GROW)
                        break;
                }
                if ((errCode = ModSbit(&inputBufferInfo, &outputBufferInfo, puchKeepGlyphList, usGlyphListCount, &ulNewOutOffset)) != NO_ERROR)
                    break;
                break;
            }

            if (errCode == NO_ERROR)
            {
                if (usDttfGlyphIndexCount != 0)
                {
                    errCode = CompactMaxpLocaTable(&outputBufferInfo, puchKeepGlyphList, usGlyphListCount, usDttfGlyphIndexCount);
                    if (errCode == NO_ERROR)
                    {
                        if (TTF_SAFE_CHECKS_ENABLED())
                        {
                            if (ULongMult32(usDttfGlyphIndexCount, sizeof(ushort), out uint ulGlyphArrayAllocSize) != S_OK)
                                errCode = ERR_MEM;
                            else
                                pusGlyphIndexArray = (ushort*)Mem.Alloc(ulGlyphArrayAllocSize);
                        }
                        else
                        {
                            pusGlyphIndexArray = (ushort*)Mem.Alloc((nuint)(usDttfGlyphIndexCount * sizeof(ushort)));
                        }

                        if (pusGlyphIndexArray == null)
                        {
                            errCode = ERR_MEM;
                        }
                        else
                        {
                            FillGlyphIndexArray(puchKeepGlyphList, usGlyphListCount, pusGlyphIndexArray, usDttfGlyphIndexCount);
                            errCode = UpdatePrivateTable(&outputBufferInfo, &ulNewOutOffset, pusGlyphIndexArray, usDttfGlyphIndexCount, usGlyphListCount, usFormat, checkSumAdjustment);
                            Mem.Free(pusGlyphIndexArray);
                        }
                    }
                }

                if (errCode == NO_ERROR)
                    errCode = CopyForgottenTables(&inputBufferInfo, &outputBufferInfo, &ulNewOutOffset);
                if (errCode == NO_ERROR)
                    errCode = CompressTables(&outputBufferInfo, &ulNewOutOffset);
                if (errCode == NO_ERROR)
                    SetFileChecksum(&outputBufferInfo, ulNewOutOffset);
            }

            Mem.Free(puchKeepGlyphList);

            if (errCode == NO_ERROR && ulNewOutOffset > ulSrcBufferSize)
                errCode = ERR_WOULD_GROW;

            if (errCode == NO_ERROR)
            {
                *ppuchDestBuffer = outputBufferInfo.puchBuffer;
                *pulDestBufferSize = outputBufferInfo.ulBufferSize;
                *pulBytesWritten = ulNewOutOffset;
            }
            else
            {
                if (*ppuchDestBuffer == null && lpfnFree != null)
                    lpfnFree(outputBufferInfo.puchBuffer);
            }

            return ExitCleanup(errCode);
        }
    }
}
