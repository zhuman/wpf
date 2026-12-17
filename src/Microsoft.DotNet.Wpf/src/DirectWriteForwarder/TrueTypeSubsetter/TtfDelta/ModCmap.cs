// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using static MS.Internal.TtfDelta.IntSafe;
using static MS.Internal.TtfDelta.TtfAcc;
using static MS.Internal.TtfDelta.TtfConst;
using static MS.Internal.TtfDelta.TtfControlTables;
using static MS.Internal.TtfDelta.TtfError;
using static MS.Internal.TtfDelta.TtfSafeChecks;
using static MS.Internal.TtfDelta.TtfTabl1;
using static MS.Internal.TtfDelta.TtfTable;

namespace MS.Internal.TtfDelta
{
    internal static unsafe class ModCmapClass
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct CmapOffsetRecord
        {
            public uint ulOldCmapOffset;
            public uint ulNewCmapOffset;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CMAPOFFSETRECORDKEEPER
        {
            public CmapOffsetRecord* pCmapOffsetArray;
            public ushort usCmapOffsetArrayLen;
            public ushort usNextArrayIndex;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IndexOffset
        {
            public ushort usIndex;
            public uint ulNewOffset;
        }

        private static short InitCmapOffsetArray(CMAPOFFSETRECORDKEEPER* pKeeper, ushort usRecordCount)
        {
            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(usRecordCount, (uint)sizeof(CmapOffsetRecord), out uint ulAllocSize) != S_OK)
                    return ERR_MEM;
                pKeeper->pCmapOffsetArray = (CmapOffsetRecord*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                pKeeper->pCmapOffsetArray = (CmapOffsetRecord*)Mem.Alloc((nuint)(usRecordCount * sizeof(CmapOffsetRecord)));
            }

            if (pKeeper->pCmapOffsetArray == null)
                return ERR_MEM;

            pKeeper->usCmapOffsetArrayLen = usRecordCount;
            pKeeper->usNextArrayIndex = 0;
            return NO_ERROR;
        }

        private static void FreeCmapOffsetArray(CMAPOFFSETRECORDKEEPER* pKeeper)
        {
            Mem.Free(pKeeper->pCmapOffsetArray);
            pKeeper->pCmapOffsetArray = null;
            pKeeper->usCmapOffsetArrayLen = 0;
            pKeeper->usNextArrayIndex = 0;
        }

        private static short RecordCmapOffset(
            CMAPOFFSETRECORDKEEPER* pKeeper,
            uint ulOldCmapOffset,
            uint ulNewCmapOffset)
        {
            if (pKeeper->usNextArrayIndex >= pKeeper->usCmapOffsetArrayLen)
                return ERR_INVALID_CMAP;

            pKeeper->pCmapOffsetArray[pKeeper->usNextArrayIndex].ulOldCmapOffset = ulOldCmapOffset;
            pKeeper->pCmapOffsetArray[pKeeper->usNextArrayIndex].ulNewCmapOffset = ulNewCmapOffset;
            ++pKeeper->usNextArrayIndex;
            return NO_ERROR;
        }

        private static uint LookupCmapOffset(CMAPOFFSETRECORDKEEPER* pKeeper, uint ulOldCmapOffset)
        {
            for (ushort i = 0; i < pKeeper->usNextArrayIndex; ++i)
            {
                if (ulOldCmapOffset == pKeeper->pCmapOffsetArray[i].ulOldCmapOffset)
                    return pKeeper->pCmapOffsetArray[i].ulNewCmapOffset;
            }

            return 0;
        }

        private static void SortCmapSubByOffset(CMAP_TABLELOC* pCmapTableLoc, ushort usSubTableCount, IndexOffset* pIndexArray)
        {
            for (ushort i = 0; i < usSubTableCount; ++i)
            {
                ushort j;
                for (j = 0; j < i; ++j)
                {
                    if (pCmapTableLoc[i].offset < pCmapTableLoc[pIndexArray[j].usIndex].offset)
                    {
                        for (ushort k = i; k > j; --k)
                        {
                            pIndexArray[k].usIndex = pIndexArray[k - 1].usIndex;
                        }
                        break;
                    }
                }
                pIndexArray[j].usIndex = i;
            }
        }

        private static short CompressCmapSubTables(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            CMAP_TABLELOC* pCmapTableLoc,
            ushort usSubTableCount,
            uint ulCmapOffset,
            uint ulSubTableOffset,
            uint ulCmapOldLength,
            uint* pulCmapNewLength)
        {
            IndexOffset* pIndexArray;
            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(usSubTableCount, (uint)sizeof(IndexOffset), out uint ulAllocSize) != S_OK)
                    return ERR_MEM;
                pIndexArray = (IndexOffset*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                pIndexArray = (IndexOffset*)Mem.Alloc((nuint)(usSubTableCount * sizeof(IndexOffset)));
            }

            if (pIndexArray == null)
                return ERR_MEM;

            SortCmapSubByOffset(pCmapTableLoc, usSubTableCount, pIndexArray);

            CMAP_SUBHEADER_GEN cmapSubHeader;
            short errCode = NO_ERROR;
            uint ulCurrentOffset = ulSubTableOffset;
            uint ulLastOffset = 0;
            uint ulCmapTableLength = 0;
            ushort usBytesRead;

            for (ushort i = 0; i < usSubTableCount; ++i)
            {
                ushort usIndex = pIndexArray[i].usIndex;
                if (i > 0 && pCmapTableLoc[usIndex].offset == ulLastOffset)
                {
                    pIndexArray[i].ulNewOffset = pIndexArray[i - 1].ulNewOffset;
                    continue;
                }

                if ((errCode = ReadCmapLength(pOutputBufferInfo, &cmapSubHeader, ulCmapOffset + pCmapTableLoc[usIndex].offset, &usBytesRead)) != NO_ERROR)
                    break;

                uint ulPadOffset = ulCurrentOffset;
                ulCurrentOffset = (ulPadOffset + 1u) & ~1u;
                ushort usPadBytes = (ushort)(ulCurrentOffset - ulPadOffset);

                if (ulCmapTableLength + usPadBytes + cmapSubHeader.length > ulCmapOldLength)
                {
                    errCode = ERR_WOULD_GROW;
                    break;
                }

                pIndexArray[i].ulNewOffset = ulCurrentOffset - ulCmapOffset;
                ulLastOffset = pCmapTableLoc[usIndex].offset;

                if ((errCode = CopyBlock(pOutputBufferInfo, ulCurrentOffset, ulCmapOffset + pCmapTableLoc[usIndex].offset, cmapSubHeader.length)) != NO_ERROR)
                    break;

                for (ushort j = 0; j < usPadBytes; ++j)
                    WriteByte(pOutputBufferInfo, 0, ulPadOffset + j);

                ulCurrentOffset += cmapSubHeader.length;
                ulCmapTableLength = ulCurrentOffset - ulCmapOffset;
            }

            if (errCode == NO_ERROR)
            {
                for (ushort i = 0; i < usSubTableCount; ++i)
                    pCmapTableLoc[pIndexArray[i].usIndex].offset = pIndexArray[i].ulNewOffset;

                uint ulCmapSubTableDirOffset = ulCmapOffset + GetGenericSize(CMAP_HEADER_CONTROL);
                for (ushort i = 0; i < usSubTableCount; ++i)
                {
                    if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&pCmapTableLoc[i], SIZEOF_CMAP_TABLELOC, CMAP_TABLELOC_CONTROL, ulCmapSubTableDirOffset, &usBytesRead)) != NO_ERROR)
                        break;
                    ulCmapSubTableDirOffset += usBytesRead;
                }
            }

            Mem.Free(pIndexArray);

            if (errCode == NO_ERROR)
                errCode = UpdateDirEntry(pOutputBufferInfo, CMAP_TAG, ulCmapTableLength);

            *pulCmapNewLength = ulCmapTableLength;
            return errCode;
        }

        private static ushort GetCmapSubtableCount(TTFACC_FILEBUFFERINFO* pInputBufferInfo, uint ulCmapOffset)
        {
            CMAP_HEADER cmapHdr;
            ushort usBytesRead;
            if (ReadGeneric(pInputBufferInfo, (byte*)&cmapHdr, SIZEOF_CMAP_HEADER, CMAP_HEADER_CONTROL, ulCmapOffset, &usBytesRead) != NO_ERROR)
                return 0;

            return cmapHdr.numTables;
        }

        private static short ModMacStandardCmap(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            uint ulOffset,
            byte* puchKeepGlyphList,
            ushort usGlyphCount)
        {
            byte glyphIndex;
            short errCode;

            for (ushort i = 0; i < CMAP_FORMAT0_ARRAYCOUNT; i++)
            {
                if ((errCode = ReadByte(pOutputBufferInfo, &glyphIndex, ulOffset)) != NO_ERROR)
                    return errCode;

                if (glyphIndex >= usGlyphCount || puchKeepGlyphList[glyphIndex] == 0)
                {
                    if ((errCode = WriteByte(pOutputBufferInfo, 0, ulOffset)) != NO_ERROR)
                        return errCode;
                }

                ulOffset += sizeof(byte);
            }

            return NO_ERROR;
        }

        private static short ModMacTrimmedCmap(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            uint ulOffset,
            byte* puchKeepGlyphList,
            ushort usGlyphCount)
        {
            CMAP_FORMAT6 cmapFormat6;
            ushort usBytesRead;
            ushort usBytesWritten;
            short errCode;

            if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&cmapFormat6, SIZEOF_CMAP_FORMAT6, CMAP_FORMAT6_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                return errCode;

            ushort usOriginalFirstCode = cmapFormat6.firstCode;
            ushort usOriginalEntryCount = cmapFormat6.entryCount;
            uint ulInGlyphOffset = ulOffset + usBytesRead;
            uint ulOutGlyphOffset = ulInGlyphOffset;
            ushort usNewFirstCode = 0xFFFF;
            ushort usNewLastCode = 0;
            ushort glyphIndex;

            for (ushort i = 0; i < cmapFormat6.entryCount; i++)
            {
                if ((errCode = ReadWord(pOutputBufferInfo, &glyphIndex, ulInGlyphOffset)) != NO_ERROR)
                    return errCode;

                if (glyphIndex < usGlyphCount && puchKeepGlyphList[glyphIndex] != 0)
                {
                    if (usNewFirstCode == 0xFFFF)
                        usNewFirstCode = unchecked((ushort)(cmapFormat6.firstCode + i));
                    usNewLastCode = unchecked((ushort)(cmapFormat6.firstCode + i));
                }

                ulInGlyphOffset += sizeof(ushort);
            }

            if (usNewFirstCode == 0xFFFF)
            {
                cmapFormat6.firstCode = 0;
                cmapFormat6.entryCount = 0;
            }
            else
            {
                cmapFormat6.firstCode = usNewFirstCode;
                cmapFormat6.entryCount = unchecked((ushort)(usNewLastCode - usNewFirstCode + 1));

                if (FONT_SECURITY_CHECKS_ENABLED())
                {
                    if (usNewFirstCode < usOriginalFirstCode || usNewLastCode < usOriginalFirstCode)
                        return ERR_INVALID_CMAP;

                    uint ulArrayIndex = (uint)(usNewFirstCode - usOriginalFirstCode);
                    uint ulEndIndex = (uint)(usNewLastCode - usOriginalFirstCode);
                    if (ulEndIndex >= usOriginalEntryCount || ulArrayIndex > ulEndIndex)
                    {
                        return ERR_INVALID_CMAP;
                    }

                    ulInGlyphOffset = ulOutGlyphOffset + ulArrayIndex * sizeof(ushort);
                }
                else
                {
                    ulInGlyphOffset = ulOutGlyphOffset + (uint)usNewFirstCode * sizeof(ushort);
                }

                for (ushort i = usNewFirstCode; i <= usNewLastCode; i++)
                {
                    if ((errCode = ReadWord(pOutputBufferInfo, &glyphIndex, ulInGlyphOffset)) != NO_ERROR)
                        return errCode;

                    if (glyphIndex >= usGlyphCount || puchKeepGlyphList[glyphIndex] == 0)
                    {
                        if ((errCode = WriteWord(pOutputBufferInfo, 0, ulOutGlyphOffset)) != NO_ERROR)
                            return errCode;
                    }
                    else
                    {
                        if ((errCode = WriteWord(pOutputBufferInfo, glyphIndex, ulOutGlyphOffset)) != NO_ERROR)
                            return errCode;
                    }

                    ulInGlyphOffset += sizeof(ushort);
                    ulOutGlyphOffset += sizeof(ushort);

                    if (CMAP_SAFE_CHECKS_ENABLED())
                    {
                        if (i == usNewLastCode)
                            break;
                    }
                }
            }

            cmapFormat6.length = (ushort)(ulOutGlyphOffset - ulOffset);
            if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&cmapFormat6, SIZEOF_CMAP_FORMAT6, CMAP_FORMAT6_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                return errCode;

            return NO_ERROR;
        }

        internal static short ModCmap(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            byte* puchKeepGlyphList,
            ushort usGlyphCount,
            ushort* pOS2MinChr,
            ushort* pOS2MaxChr,
            uint* pulNewOutOffset)
        {
            FORMAT4_SEGMENTS* newFormat4Segments = null;
            FORMAT12_GROUPS* newFormat12Groups = null;
            ushort usnSegment;
            ushort* newFormat4GlyphIdArray = null;
            ushort snFormat4GlyphIdArray;
            CMAP_FORMAT4 cmapFormat4;
            CMAP_FORMAT12 cmapFormat12;
            CMAP_TABLELOC* pCmapTableLoc = null;
            CMAP_SUBHEADER_GEN cmapSubHeader;
            CHAR_GLYPH_MAP_LIST* pCharGlyphMapList = null;
            ushort usnCharGlyphMapListCount = 0;
            CHAR_GLYPH_MAP_LIST_EX* pCharGlyphMapListEx = null;
            uint ulnCharGlyphMapListCount = 0;
            CMAPOFFSETRECORDKEEPER cmapSubtableKeeper;
            uint ulCmapNewLength;
            uint ulBytesWritten;
            short errCode = NO_ERROR;
            ushort usBytesRead;

            if ((errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, CMAP_TAG, pulNewOutOffset)) != NO_ERROR)
                return errCode;

            uint ulCmapOffset = TTTableOffset(pOutputBufferInfo, CMAP_TAG);
            uint ulCmapLength = TTTableLength(pOutputBufferInfo, CMAP_TAG);
            *pOS2MinChr = 0;
            *pOS2MaxChr = 0;
            if (ulCmapOffset == 0 || ulCmapLength == 0)
                return ERR_INVALID_CMAP;

            ushort usSubTableCount = GetCmapSubtableCount(pOutputBufferInfo, ulCmapOffset);
            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(SIZEOF_CMAP_TABLELOC, usSubTableCount, out uint ulAllocSize) != S_OK)
                    return ERR_MEM;
                pCmapTableLoc = (CMAP_TABLELOC*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                pCmapTableLoc = (CMAP_TABLELOC*)Mem.Alloc((nuint)(SIZEOF_CMAP_TABLELOC * usSubTableCount));
            }

            if (pCmapTableLoc == null)
                return ERR_MEM;

            uint ulCmapSubTableDirOffset = ulCmapOffset + GetGenericSize(CMAP_HEADER_CONTROL);

            if (InitCmapOffsetArray(&cmapSubtableKeeper, usSubTableCount) != NO_ERROR)
            {
                Mem.Free(pCmapTableLoc);
                return ERR_MEM;
            }

            for (ushort i = 0; i < usSubTableCount; ++i)
            {
                if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&pCmapTableLoc[i], SIZEOF_CMAP_TABLELOC, CMAP_TABLELOC_CONTROL, ulCmapSubTableDirOffset, &usBytesRead)) != NO_ERROR)
                    break;
                ulCmapSubTableDirOffset += usBytesRead;

                uint ulCmapSubtableNewOffset = LookupCmapOffset(&cmapSubtableKeeper, pCmapTableLoc[i].offset);
                if (ulCmapSubtableNewOffset != 0)
                {
                    pCmapTableLoc[i].offset = ulCmapSubtableNewOffset;
                    continue;
                }

                if ((errCode = ReadCmapLength(pOutputBufferInfo, &cmapSubHeader, ulCmapOffset + pCmapTableLoc[i].offset, &usBytesRead)) != NO_ERROR)
                    break;

                if (cmapSubHeader.format == FORMAT0_CMAP_FORMAT)
                {
                    if ((errCode = ModMacStandardCmap(pOutputBufferInfo, ulCmapOffset + pCmapTableLoc[i].offset + usBytesRead, puchKeepGlyphList, usGlyphCount)) != NO_ERROR)
                        break;
                }
                else if (cmapSubHeader.format == FORMAT6_CMAP_FORMAT)
                {
                    if ((errCode = ModMacTrimmedCmap(pOutputBufferInfo, ulCmapOffset + pCmapTableLoc[i].offset, puchKeepGlyphList, usGlyphCount)) != NO_ERROR)
                        break;
                }
                else if (cmapSubHeader.format == FORMAT4_CMAP_FORMAT)
                {
                    errCode = ReadAllocFormat4CharGlyphMapList(
                        pOutputBufferInfo,
                        pCmapTableLoc[i].platformID,
                        pCmapTableLoc[i].encodingID,
                        puchKeepGlyphList,
                        usGlyphCount,
                        &pCharGlyphMapList,
                        &usnCharGlyphMapListCount);

                    if (errCode != NO_ERROR)
                        break;

                    if (TTF_SAFE_CHECKS_ENABLED())
                    {
                        uint ulSegCount32 = (uint)usnCharGlyphMapListCount + 1u;
                        if (ULongMult32(ulSegCount32, SIZEOF_FORMAT4_SEGMENTS, out uint ulSegAllocSize) != S_OK ||
                            ULongMult32(usnCharGlyphMapListCount, sizeof(ushort), out uint ulGlyphAllocSize) != S_OK)
                        {
                            errCode = ERR_MEM;
                            break;
                        }
                        newFormat4Segments = (FORMAT4_SEGMENTS*)Mem.Alloc(ulSegAllocSize);
                        newFormat4GlyphIdArray = (ushort*)Mem.Alloc(ulGlyphAllocSize);
                    }
                    else
                    {
                        newFormat4Segments = (FORMAT4_SEGMENTS*)Mem.Alloc((nuint)((usnCharGlyphMapListCount + 1) * SIZEOF_FORMAT4_SEGMENTS));
                        newFormat4GlyphIdArray = (ushort*)Mem.Alloc((nuint)(usnCharGlyphMapListCount * sizeof(ushort)));
                    }

                    if (newFormat4Segments == null || newFormat4GlyphIdArray == null)
                    {
                        errCode = ERR_MEM;
                        break;
                    }

                    ComputeFormat4CmapData(
                        &cmapFormat4,
                        newFormat4Segments,
                        &usnSegment,
                        newFormat4GlyphIdArray,
                        &snFormat4GlyphIdArray,
                        pCharGlyphMapList,
                        usnCharGlyphMapListCount);

                    if (cmapFormat4.length <= cmapSubHeader.length)
                    {
                        if (pCmapTableLoc[i].platformID == MS_PLATFORMID && (!TTF_SAFE_CHECKS_ENABLED() || usnCharGlyphMapListCount > 0))
                        {
                            *pOS2MinChr = pCharGlyphMapList[0].usCharCode;
                            *pOS2MaxChr = pCharGlyphMapList[usnCharGlyphMapListCount - 1].usCharCode;
                        }
                        errCode = WriteOutFormat4CmapData(
                            pOutputBufferInfo,
                            &cmapFormat4,
                            newFormat4Segments,
                            newFormat4GlyphIdArray,
                            usnSegment,
                            snFormat4GlyphIdArray,
                            ulCmapOffset + pCmapTableLoc[i].offset,
                            &ulBytesWritten);
                    }

                    Mem.Free(newFormat4Segments);
                    Mem.Free(newFormat4GlyphIdArray);
                    FreeFormat4CharCodes(pCharGlyphMapList);

                    newFormat4Segments = null;
                    newFormat4GlyphIdArray = null;
                    pCharGlyphMapList = null;
                }
                else if (cmapSubHeader.format == FORMAT12_CMAP_FORMAT)
                {
                    uint ulnGroups = 0;

                    errCode = ReadAllocFormat12CharGlyphMapList(
                        pOutputBufferInfo,
                        ulCmapOffset + pCmapTableLoc[i].offset,
                        puchKeepGlyphList,
                        usGlyphCount,
                        &pCharGlyphMapListEx,
                        &ulnCharGlyphMapListCount);
                    if (errCode != NO_ERROR)
                        break;

                    if (TTF_SAFE_CHECKS_ENABLED())
                    {
                        if (ULongMult32(ulnCharGlyphMapListCount, SIZEOF_FORMAT12_GROUPS, out uint ulAllocSize) != S_OK)
                        {
                            errCode = ERR_MEM;
                            break;
                        }
                        newFormat12Groups = (FORMAT12_GROUPS*)Mem.Alloc(ulAllocSize);
                    }
                    else
                    {
                        newFormat12Groups = (FORMAT12_GROUPS*)Mem.Alloc((nuint)(ulnCharGlyphMapListCount * SIZEOF_FORMAT12_GROUPS));
                    }

                    if (newFormat12Groups == null)
                    {
                        errCode = ERR_MEM;
                        break;
                    }

                    ComputeFormat12CmapData(
                        &cmapFormat12,
                        newFormat12Groups,
                        &ulnGroups,
                        pCharGlyphMapListEx,
                        ulnCharGlyphMapListCount);

                    if (cmapFormat12.length <= cmapSubHeader.length)
                    {
                        if (pCmapTableLoc[i].platformID == MS_PLATFORMID && (!TTF_SAFE_CHECKS_ENABLED() || ulnCharGlyphMapListCount > 0))
                        {
                            *pOS2MinChr = (ushort)pCharGlyphMapListEx[0].ulCharCode;
                            *pOS2MaxChr = (ushort)pCharGlyphMapListEx[ulnCharGlyphMapListCount - 1].ulCharCode;
                        }
                        errCode = WriteOutFormat12CmapData(
                            pOutputBufferInfo,
                            &cmapFormat12,
                            newFormat12Groups,
                            ulnGroups,
                            ulCmapOffset + pCmapTableLoc[i].offset,
                            &ulBytesWritten);
                    }

                    Mem.Free(newFormat12Groups);
                    FreeFormat12CharCodes(pCharGlyphMapListEx);

                    newFormat12Groups = null;
                    pCharGlyphMapListEx = null;
                }

                RecordCmapOffset(&cmapSubtableKeeper, pCmapTableLoc[i].offset, pCmapTableLoc[i].offset);
            }

            if (errCode == NO_ERROR)
            {
                errCode = CompressCmapSubTables(
                    pOutputBufferInfo,
                    pCmapTableLoc,
                    usSubTableCount,
                    ulCmapOffset,
                    ulCmapSubTableDirOffset,
                    ulCmapLength,
                    &ulCmapNewLength);
                *pulNewOutOffset = ulCmapOffset + ulCmapNewLength;
            }
            else
            {
                Mem.Free(newFormat4Segments);
                Mem.Free(newFormat4GlyphIdArray);
                FreeFormat4CharCodes(pCharGlyphMapList);
                Mem.Free(newFormat12Groups);
                FreeFormat12CharCodes(pCharGlyphMapListEx);

                if (errCode == ERR_WOULD_GROW)
                {
                    *pulNewOutOffset = ulCmapOffset;
                    errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, CMAP_TAG, pulNewOutOffset);
                }
            }

            Mem.Free(pCmapTableLoc);
            FreeCmapOffsetArray(&cmapSubtableKeeper);

            return errCode;
        }
    }
}
