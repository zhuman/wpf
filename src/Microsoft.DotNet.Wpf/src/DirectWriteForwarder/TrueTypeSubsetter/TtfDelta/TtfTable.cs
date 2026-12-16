// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using static MS.Internal.TtfDelta.IntSafe;
using static MS.Internal.TtfDelta.TtfAcc;
using static MS.Internal.TtfDelta.TtfConst;
using static MS.Internal.TtfDelta.TtfControlTables;
using static MS.Internal.TtfDelta.TtfError;
using static MS.Internal.TtfDelta.TtfSafeChecks;
using static MS.Internal.TtfDelta.TtfTabl1;

namespace MS.Internal.TtfDelta
{
    internal static unsafe class TtfTable
    {
        private const ushort MAX_COMPOSITE_GLYPH_DEPTH = 64;

        private struct NAMERECORDSTRINGS
        {
            public ushort usNameRecordIndex;
            public ushort usNameRecordStringLength;
            public ushort usNameRecordStringIndex;
            public ushort usNameRecordStringCharIndex;
        }

        internal static void SortByTag(DIRECTORY* aDirectory, ushort usnDirs)
        {
            if (aDirectory == null || usnDirs == 0)
                return;

            new Span<DIRECTORY>(aDirectory, usnDirs).Sort(static (a, b) => a.tag.CompareTo(b.tag));
        }

        internal static void SortByOffset(DIRECTORY* aDirectory, ushort usnDirs)
        {
            if (aDirectory == null || usnDirs == 0)
                return;

            new Span<DIRECTORY>(aDirectory, usnDirs).Sort(static (a, b) => a.offset.CompareTo(b.offset));
        }

        internal static void MarkTableForDeletion(TTFACC_FILEBUFFERINFO* pOutputBufferInfo, ReadOnlySpan<byte> szDirTag)
        {
            DIRECTORY directory;
            uint ulOffset = GetTTDirectory(pOutputBufferInfo, szDirTag, &directory);
            if (ulOffset == DIRECTORY_ERROR)
                return;

            directory.tag = DELETETABLETAG;

            ushort usBytesMoved;
            short err = WriteGeneric(pOutputBufferInfo, (byte*)&directory, SIZEOF_DIRECTORY, DIRECTORY_CONTROL, ulOffset, &usBytesMoved);
            Debug.Assert(err == NO_ERROR);
        }

        internal static uint FindCmapSubtable(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            ushort usDesiredPlatform,
            ushort usDesiredEncodingID,
            ushort* pusFoundEncoding)
        {
            CMAP_HEADER cmapHeader;
            CMAP_TABLELOC cmapTableLoc;
            ushort usBytesRead;

            uint ulCmapOffset = TTTableOffset(pOutputBufferInfo, CMAP_TAG);
            if (ulCmapOffset == 0)
                return 0;

            if (ReadGeneric(pOutputBufferInfo, (byte*)&cmapHeader, SIZEOF_CMAP_HEADER, CMAP_HEADER_CONTROL, ulCmapOffset, &usBytesRead) != NO_ERROR)
                return 0;

            bool fFound = false;
            uint ulFoundOffset = 0;
            uint ulOffset = ulCmapOffset + usBytesRead;
            short nCmapTables = unchecked((short)cmapHeader.numTables);

            if (CMAP_SAFE_CHECKS_ENABLED())
            {
                uint ulCmapLength = TTTableLength(pOutputBufferInfo, CMAP_TAG);
                if (ULongMult32(unchecked((uint)nCmapTables), SIZEOF_CMAP_TABLELOC, out uint ulDirSize) != S_OK)
                    return 0;
                if (UIntAdd32(usBytesRead, ulDirSize, out uint ulTotalOffset) != S_OK)
                    return 0;
                if (ulTotalOffset > ulCmapLength)
                    return 0;
            }

            if (usDesiredPlatform == TTFSUB_MS_PLATFORMID && usDesiredEncodingID == TTFSUB_DONT_CARE)
            {
                for (short i = 0; i < nCmapTables; ++i, ulOffset += usBytesRead)
                {
                    if (ReadGeneric(pOutputBufferInfo, (byte*)&cmapTableLoc, SIZEOF_CMAP_TABLELOC, CMAP_TABLELOC_CONTROL, ulOffset, &usBytesRead) != NO_ERROR)
                        return 0;
                    if (cmapTableLoc.platformID == TTFSUB_MS_PLATFORMID)
                    {
                        if (cmapTableLoc.encodingID == TTFSUB_SURROGATE_CHAR_SET)
                        {
                            ulFoundOffset = cmapTableLoc.offset;
                            *pusFoundEncoding = cmapTableLoc.encodingID;
                            fFound = true;
                        }
                        else if (cmapTableLoc.encodingID == TTFSUB_UNICODE_CHAR_SET && (!fFound || *pusFoundEncoding != TTFSUB_SURROGATE_CHAR_SET))
                        {
                            ulFoundOffset = cmapTableLoc.offset;
                            *pusFoundEncoding = cmapTableLoc.encodingID;
                            fFound = true;
                        }
                        else if (cmapTableLoc.encodingID == TTFSUB_SYMBOL_CHAR_SET && !fFound)
                        {
                            ulFoundOffset = cmapTableLoc.offset;
                            *pusFoundEncoding = cmapTableLoc.encodingID;
                            fFound = true;
                        }
                    }
                }
            }
            else
            {
                for (short i = 0; i < nCmapTables && !fFound; ++i, ulOffset += usBytesRead)
                {
                    if (ReadGeneric(pOutputBufferInfo, (byte*)&cmapTableLoc, SIZEOF_CMAP_TABLELOC, CMAP_TABLELOC_CONTROL, ulOffset, &usBytesRead) != NO_ERROR)
                        return 0;
                    if (cmapTableLoc.platformID == usDesiredPlatform &&
                        (cmapTableLoc.encodingID == usDesiredEncodingID || usDesiredEncodingID == TTFSUB_DONT_CARE))
                    {
                        ulFoundOffset = cmapTableLoc.offset;
                        fFound = true;
                        *pusFoundEncoding = cmapTableLoc.encodingID;
                    }
                }
            }

            if (!fFound)
                return 0;

            return ulCmapOffset + ulFoundOffset;
        }

        private static ushort GuessNumCmapGlyphIds(ushort usnSegments, FORMAT4_SEGMENTS* format4Segments)
        {
            ushort usMaxGlyphIdIdx = 0;
            for (ushort i = 0; i < usnSegments; i++)
            {
                if (format4Segments[i].idRangeOffset == 0)
                    continue;

                for (ushort usCharCode = format4Segments[i].startCount;
                    usCharCode <= format4Segments[i].endCount && format4Segments[i].endCount != INVALID_CHAR_CODE;
                    usCharCode++)
                {
                    int sIdIdx = (int)i - (int)usnSegments;
                    sIdIdx += (int)(ushort)(format4Segments[i].idRangeOffset / 2) + (int)usCharCode - (int)format4Segments[i].startCount;
                    usMaxGlyphIdIdx = Math.Max(usMaxGlyphIdIdx, unchecked((ushort)(sIdIdx + 1)));
                }
            }

            return usMaxGlyphIdIdx;
        }

        internal static uint GetLoca(TTFACC_FILEBUFFERINFO* pInputBufferInfo, uint* pulLoca, uint ulAllocedCount)
        {
            HEAD head;
            if (GetHead(pInputBufferInfo, &head) == 0)
                return 0;

            ushort usIdxToLocFmt = unchecked((ushort)head.indexToLocFormat);
            uint ulGlyphCount = GetNumGlyphs(pInputBufferInfo);
            if (ulAllocedCount < ulGlyphCount + 1)
                return 0;

            uint ulOffset = TTTableOffset(pInputBufferInfo, LOCA_TAG);
            if (ulOffset == 0)
                return 0;

            if (usIdxToLocFmt == SHORT_OFFSETS)
            {
                for (uint i = 0; i <= ulGlyphCount; ++i)
                {
                    ushort usOffset;
                    if (ReadWord(pInputBufferInfo, &usOffset, ulOffset + (i * sizeof(ushort))) != NO_ERROR)
                        return 0;
                    pulLoca[i] = (uint)usOffset * 2u;
                }
            }
            else
            {
                if (TTF_SAFE_CHECKS_ENABLED())
                {
                    if (ulGlyphCount + 1 > 0xFFFF)
                        return 0;
                }

                uint ulBytesRead;
                if (ReadGenericRepeat(pInputBufferInfo, (byte*)pulLoca, LONG_CONTROL, ulOffset, &ulBytesRead, (ushort)(ulGlyphCount + 1), sizeof(uint)) != NO_ERROR)
                    return 0;
            }

            return ulOffset;
        }

        internal static ushort GetGlyphIdx(
            ushort usCharCode,
            FORMAT4_SEGMENTS* format4Segments,
            ushort usnSegments,
            ushort* glyphId,
            ushort usnGlyphs)
        {
            FORMAT4_SEGMENTS* pFormat4Segment = null;
            int lo = 0;
            int hi = usnSegments - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                FORMAT4_SEGMENTS* cand = format4Segments + mid;
                if (usCharCode <= cand->endCount && usCharCode >= cand->startCount)
                {
                    pFormat4Segment = cand;
                    break;
                }
                else if (usCharCode < cand->startCount)
                {
                    hi = mid - 1;
                }
                else
                {
                    lo = mid + 1;
                }
            }

            if (pFormat4Segment == null)
                return INVALID_GLYPH_INDEX;

            ushort usGlyphIdx;
            if (pFormat4Segment->idRangeOffset == 0)
            {
                usGlyphIdx = unchecked((ushort)(usCharCode + pFormat4Segment->idDelta));
            }
            else
            {
                int sIDIdx = (int)(pFormat4Segment - (format4Segments + usnSegments));
                sIDIdx += (int)(pFormat4Segment->idRangeOffset / 2) + usCharCode - pFormat4Segment->startCount;
                if (TTF_SAFE_CHECKS_ENABLED())
                {
                    if (sIDIdx < 0 || sIDIdx >= usnGlyphs)
                        return INVALID_GLYPH_INDEX;
                }
                else
                {
                    if (sIDIdx >= usnGlyphs)
                        return INVALID_GLYPH_INDEX;
                }

                usGlyphIdx = glyphId[sIDIdx];
                if (usGlyphIdx != 0)
                {
                    usGlyphIdx = unchecked((ushort)(usGlyphIdx + pFormat4Segment->idDelta));
                }
            }

            return usGlyphIdx;
        }

        internal static uint GetGlyphIdx12(uint ulCharCode, FORMAT12_GROUPS* pFormat12Groups, uint ulnGroups)
        {
            uint ulGlyphIdx = INVALID_GLYPH_INDEX_LONG;
            for (uint i = 0; i < ulnGroups; i++)
            {
                if (pFormat12Groups[i].startCharCode <= ulCharCode &&
                    pFormat12Groups[i].endCharCode >= ulCharCode)
                {
                    ulGlyphIdx = pFormat12Groups[i].startGlyphCode + (ulCharCode - pFormat12Groups[i].startCharCode);
                }
            }

            return ulGlyphIdx;
        }

        internal static void FreeCmapFormat4Ids(ushort* glyphId) => Mem.Free(glyphId);

        internal static void FreeCmapFormat4Segs(FORMAT4_SEGMENTS* format4Segments) => Mem.Free(format4Segments);

        internal static void FreeCmapFormat4(FORMAT4_SEGMENTS* format4Segments, ushort* glyphId)
        {
            FreeCmapFormat4Segs(format4Segments);
            FreeCmapFormat4Ids(glyphId);
        }

        internal static short ReadAllocCmapFormat4Ids(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ushort usSegCount,
            FORMAT4_SEGMENTS* format4Segments,
            ushort** ppGlyphId,
            ushort* pusnIds,
            uint ulOffset,
            uint* pulBytesRead)
        {
            *ppGlyphId = null;
            for (ushort i = 0; i < usSegCount; i++)
            {
                if (format4Segments[i].endCount < format4Segments[i].startCount)
                    return ERR_INVALID_CMAP;
            }

            *pusnIds = GuessNumCmapGlyphIds(usSegCount, format4Segments);
            if (*pusnIds == 0)
                return NO_ERROR;

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(*pusnIds, sizeof(ushort), out uint ulAllocSize) != S_OK)
                    return ERR_MEM;
                *ppGlyphId = (ushort*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                *ppGlyphId = (ushort*)Mem.Alloc((nuint)(*pusnIds * sizeof(ushort)));
            }

            if (*ppGlyphId == null)
                return ERR_MEM;

            short errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)*ppGlyphId, WORD_CONTROL, ulOffset, pulBytesRead, *pusnIds, sizeof(ushort));
            if (errCode != NO_ERROR)
            {
                Mem.Free(*ppGlyphId);
                *ppGlyphId = null;
                return errCode;
            }

            return NO_ERROR;
        }

        internal static short ReadAllocCmapFormat4Segs(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ushort usSegCount,
            FORMAT4_SEGMENTS** format4Segments,
            uint ulOffset,
            uint* pulBytesRead)
        {
            uint ulCurrentOffset = ulOffset;
            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(usSegCount, SIZEOF_FORMAT4_SEGMENTS, out uint ulAllocSize) != S_OK)
                    return ERR_MEM;
                *format4Segments = (FORMAT4_SEGMENTS*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                *format4Segments = (FORMAT4_SEGMENTS*)Mem.Alloc((nuint)(usSegCount * SIZEOF_FORMAT4_SEGMENTS));
            }

            if (*format4Segments == null)
                return ERR_MEM;

            const ushort usWordSize = sizeof(ushort);
            if (unchecked(ulCurrentOffset + (uint)((4 * usSegCount + 1) * usWordSize)) < ulCurrentOffset)
            {
                Mem.Free(*format4Segments);
                *format4Segments = null;
                return ERR_READOUTOFBOUNDS;
            }

            short errCode;
            for (ushort i = 0; i < usSegCount; i++)
            {
                if ((errCode = ReadWord(pInputBufferInfo, &(*format4Segments)[i].endCount, ulCurrentOffset + (uint)(i * usWordSize))) != NO_ERROR)
                {
                    Mem.Free(*format4Segments);
                    *format4Segments = null;
                    return errCode;
                }
            }

            ulCurrentOffset += (uint)(usSegCount * usWordSize);

            ushort usReservedPad;
            if ((errCode = ReadWord(pInputBufferInfo, &usReservedPad, ulCurrentOffset)) != NO_ERROR)
            {
                Mem.Free(*format4Segments);
                *format4Segments = null;
                return errCode;
            }

            ulCurrentOffset += usWordSize;

            for (ushort i = 0; i < usSegCount; i++)
            {
                if ((errCode = ReadWord(pInputBufferInfo, &(*format4Segments)[i].startCount, ulCurrentOffset + (uint)(i * usWordSize))) != NO_ERROR)
                {
                    Mem.Free(*format4Segments);
                    *format4Segments = null;
                    return errCode;
                }
            }

            ulCurrentOffset += (uint)(usWordSize * usSegCount);

            for (ushort i = 0; i < usSegCount; i++)
            {
                if ((errCode = ReadWord(pInputBufferInfo, (ushort*)&(*format4Segments)[i].idDelta, ulCurrentOffset + (uint)(i * usWordSize))) != NO_ERROR)
                {
                    Mem.Free(*format4Segments);
                    *format4Segments = null;
                    return errCode;
                }
            }

            ulCurrentOffset += (uint)(usWordSize * usSegCount);

            for (ushort i = 0; i < usSegCount; i++)
            {
                if ((errCode = ReadWord(pInputBufferInfo, &(*format4Segments)[i].idRangeOffset, ulCurrentOffset + (uint)(i * usWordSize))) != NO_ERROR)
                {
                    Mem.Free(*format4Segments);
                    *format4Segments = null;
                    return errCode;
                }
            }

            ulCurrentOffset += (uint)(usWordSize * usSegCount);
            *pulBytesRead = ulCurrentOffset - ulOffset;
            return NO_ERROR;
        }

        internal static short ReadCmapLength(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            CMAP_SUBHEADER_GEN* pCmapSubHeader,
            uint ulStartOffset,
            ushort* pusBytesRead)
        {
            uint ulOffset = ulStartOffset;
            short errCode;
            if ((errCode = ReadWord(pInputBufferInfo, &pCmapSubHeader->format, ulOffset)) != NO_ERROR)
                return errCode;
            ulOffset += sizeof(ushort);

            switch (pCmapSubHeader->format)
            {
                case 0:
                case 1:
                case 2:
                case 3:
                case 4:
                case 5:
                case 6:
                case 7:
                {
                    ushort usLen;
                    if ((errCode = ReadWord(pInputBufferInfo, &usLen, ulOffset)) != NO_ERROR)
                        return errCode;
                    pCmapSubHeader->length = usLen;
                    ulOffset += sizeof(ushort);
                    ulOffset += sizeof(ushort); // skip version
                    break;
                }

                case 14:
                {
                    if ((errCode = ReadLong(pInputBufferInfo, &pCmapSubHeader->length, ulOffset)) != NO_ERROR)
                        return errCode;
                    ulOffset += sizeof(uint);
                    break;
                }

                default:
                {
                    ulOffset += sizeof(ushort);
                    if ((errCode = ReadLong(pInputBufferInfo, &pCmapSubHeader->length, ulOffset)) != NO_ERROR)
                        return errCode;
                    ulOffset += sizeof(uint);
                    break;
                }
            }

            if (pusBytesRead != null)
                *pusBytesRead = (ushort)(ulOffset - ulStartOffset);

            return errCode;
        }

        internal static short ReadAllocCmapFormat4(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ushort usPlatform,
            ushort usEncoding,
            ushort* pusFoundEncoding,
            CMAP_FORMAT4* pCmapFormat4,
            FORMAT4_SEGMENTS** ppFormat4Segments,
            ushort** ppGlyphId,
            ushort* pusnIds)
        {
            *ppFormat4Segments = null;
            *ppGlyphId = null;
            *pusnIds = 0;

            uint ulOffset = FindCmapSubtable(pInputBufferInfo, usPlatform, usEncoding, pusFoundEncoding);
            if (ulOffset == 0)
                return ERR_FORMAT;

            CMAP_SUBHEADER_GEN cmapSubHeader;
            ushort usBytesRead;
            short errCode;
            if ((errCode = ReadCmapLength(pInputBufferInfo, &cmapSubHeader, ulOffset, &usBytesRead)) != NO_ERROR)
                return errCode;

            if (cmapSubHeader.format != FORMAT4_CMAP_FORMAT)
                return ERR_FORMAT;

            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)pCmapFormat4, SIZEOF_CMAP_FORMAT4, CMAP_FORMAT4_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                return errCode;

            ushort usSegCount = (ushort)(pCmapFormat4->segCountX2 / 2);
            ulOffset += usBytesRead;

            uint ulBytesRead;
            if ((errCode = ReadAllocCmapFormat4Segs(pInputBufferInfo, usSegCount, ppFormat4Segments, ulOffset, &ulBytesRead)) != NO_ERROR)
                return errCode;
            if (ulBytesRead == 0)
                return NO_ERROR;

            ulOffset += ulBytesRead;
            if ((errCode = ReadAllocCmapFormat4Ids(pInputBufferInfo, usSegCount, *ppFormat4Segments, ppGlyphId, pusnIds, ulOffset, &ulBytesRead)) != NO_ERROR)
            {
                FreeCmapFormat4(*ppFormat4Segments, *ppGlyphId);
                *ppFormat4Segments = null;
                *ppGlyphId = null;
                *pusnIds = 0;
                return errCode;
            }

            return NO_ERROR;
        }

        internal static void FreeCmapFormat6(ushort* glyphIndexArray) => Mem.Free(glyphIndexArray);

        internal static short ReadAllocCmapFormat6(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ushort usPlatform,
            ushort usEncoding,
            ushort* pusFoundEncoding,
            CMAP_FORMAT6* pCmap,
            ushort** glyphIndexArray)
        {
            uint ulOffset = FindCmapSubtable(pInputBufferInfo, usPlatform, usEncoding, pusFoundEncoding);
            if (ulOffset == 0)
                return ERR_FORMAT;

            ushort usBytesRead;
            short errCode;
            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)pCmap, SIZEOF_CMAP_FORMAT6, CMAP_FORMAT6_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                return errCode;

            if (pCmap->format != FORMAT6_CMAP_FORMAT)
                return ERR_FORMAT;

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(pCmap->entryCount, sizeof(ushort), out uint ulAllocSize) != S_OK)
                    return ERR_MEM;
                *glyphIndexArray = (ushort*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                *glyphIndexArray = (ushort*)Mem.Alloc((nuint)(pCmap->entryCount * sizeof(ushort)));
            }

            if (*glyphIndexArray == null)
                return ERR_MEM;

            uint ulBytesRead;
            if ((errCode = ReadGenericRepeat(pInputBufferInfo, (byte*)*glyphIndexArray, WORD_CONTROL, ulOffset + usBytesRead, &ulBytesRead, pCmap->entryCount, sizeof(ushort))) != NO_ERROR)
            {
                Mem.Free(*glyphIndexArray);
                *glyphIndexArray = null;
                return errCode;
            }

            return NO_ERROR;
        }

        internal static short ReadCmapFormat0(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ushort usPlatform,
            ushort usEncoding,
            ushort* pusFoundEncoding,
            CMAP_FORMAT0* pCmap)
        {
            uint ulOffset = FindCmapSubtable(pInputBufferInfo, usPlatform, usEncoding, pusFoundEncoding);
            if (ulOffset == 0)
                return ERR_FORMAT;

            ushort usBytesRead;
            short errCode;
            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)pCmap, SIZEOF_CMAP_FORMAT0, CMAP_FORMAT0_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                return errCode;

            if (pCmap->format != FORMAT0_CMAP_FORMAT)
                return ERR_FORMAT;

            uint ulBytesRead;
            if ((errCode = ReadGenericRepeat(pInputBufferInfo, pCmap->glyphIndexArray, BYTE_CONTROL, ulOffset + usBytesRead, &ulBytesRead, CMAP_FORMAT0_ARRAYCOUNT, sizeof(byte))) != NO_ERROR)
                return errCode;

            return NO_ERROR;
        }

        internal static short ReadAllocCmapFormat12(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            uint ulSubOffset,
            CMAP_FORMAT12* pCmapFormat12,
            FORMAT12_GROUPS** ppFormat12Groups)
        {
            uint ulOffset = ulSubOffset;
            *ppFormat12Groups = null;

            ushort usBytesRead;
            short errCode;
            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)pCmapFormat12, SIZEOF_CMAP_FORMAT12, CMAP_FORMAT12_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                return errCode;

            ulOffset += usBytesRead;
            uint ulGroups = pCmapFormat12->nGroups;

            if (ulGroups > (0xFFFFFFFFu / SIZEOF_FORMAT12_GROUPS))
                return ERR_MEM;

            *ppFormat12Groups = (FORMAT12_GROUPS*)Mem.Alloc(ulGroups * SIZEOF_FORMAT12_GROUPS);
            if (*ppFormat12Groups == null)
                return ERR_MEM;

            for (uint i = 0; i < ulGroups; i++)
            {
                if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&(*ppFormat12Groups)[i], SIZEOF_FORMAT12_GROUPS, FORMAT12_GROUPS_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                {
                    Mem.Free(*ppFormat12Groups);
                    *ppFormat12Groups = null;
                    return errCode;
                }
                ulOffset += usBytesRead;
            }

            return NO_ERROR;
        }

        internal static void FreeCmapFormat12Groups(FORMAT12_GROUPS* pFormat12Groups) => Mem.Free(pFormat12Groups);

        internal static short GetGlyphHeader(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ushort glyfIdx,
            ushort usIdxToLocFmt,
            uint ulLocaOffset,
            uint ulGlyfOffset,
            GLYF_HEADER* pGlyfHeader,
            uint* pulOffset,
            ushort* pusLength)
        {
            uint ulOffset;
            uint ulNextOffset;
            short errCode;

            if (usIdxToLocFmt == SHORT_OFFSETS)
            {
                ulLocaOffset += (uint)(glyfIdx * sizeof(ushort));
                ushort usOffset;
                ushort usNextOffset;
                if ((errCode = ReadWord(pInputBufferInfo, &usOffset, ulLocaOffset)) != NO_ERROR)
                    return errCode;
                if ((errCode = ReadWord(pInputBufferInfo, &usNextOffset, ulLocaOffset + sizeof(ushort))) != NO_ERROR)
                    return errCode;
                ulOffset = (uint)usOffset * 2u;
                ulNextOffset = (uint)usNextOffset * 2u;
            }
            else
            {
                ulLocaOffset += (uint)(glyfIdx * sizeof(uint));
                if ((errCode = ReadLong(pInputBufferInfo, &ulOffset, ulLocaOffset)) != NO_ERROR)
                    return errCode;
                if ((errCode = ReadLong(pInputBufferInfo, &ulNextOffset, ulLocaOffset + sizeof(uint))) != NO_ERROR)
                    return errCode;
            }

            *pusLength = unchecked((ushort)(ulNextOffset - ulOffset));
            if (*pusLength == 0)
            {
                *pGlyfHeader = default;
                *pulOffset = ulGlyfOffset;
                return NO_ERROR;
            }

            *pulOffset = ulGlyfOffset + ulOffset;
            ushort usBytesRead;
            return ReadGeneric(pInputBufferInfo, (byte*)pGlyfHeader, SIZEOF_GLYF_HEADER, GLYF_HEADER_CONTROL, ulGlyfOffset + ulOffset, &usBytesRead);
        }

        internal static short GetComponentGlyphList(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ushort usCompositeGlyphIdx,
            ushort* pusnGlyphs,
            ushort* ausGlyphIdxs,
            ushort cMaxGlyphs,
            ushort* pusnComponentDepth,
            ushort usLevelValue,
            ushort usIdxToLocFmt,
            uint ulLocaOffset,
            uint ulGlyfOffset)
        {
            *pusnGlyphs = 0;

            if (FONT_SECURITY_CHECKS_ENABLED())
            {
                if (usLevelValue > MAX_COMPOSITE_GLYPH_DEPTH)
                    return ERR_INVALID_GLYF;
            }

            GLYF_HEADER glyfHeader;
            uint ulOffset;
            ushort usLength;
            short errCode;
            if ((errCode = GetGlyphHeader(pInputBufferInfo, usCompositeGlyphIdx, usIdxToLocFmt, ulLocaOffset, ulGlyfOffset, &glyfHeader, &ulOffset, &usLength)) != NO_ERROR)
                return errCode;

            if (*pusnComponentDepth < usLevelValue)
                *pusnComponentDepth = usLevelValue;

            if (glyfHeader.numberOfContours >= 0)
                return NO_ERROR;

            uint ulCrntOffset = ulOffset + GetGenericSize(GLYF_HEADER_CONTROL);
            ushort usFlags;

            do
            {
                if (*pusnGlyphs >= cMaxGlyphs)
                    return ERR_INVALID_MAXP;

                if ((errCode = ReadWord(pInputBufferInfo, &usFlags, ulCrntOffset)) != NO_ERROR)
                    return errCode;

                ulCrntOffset += sizeof(ushort);
                ushort usComponentGlyphIdx;
                if ((errCode = ReadWord(pInputBufferInfo, &usComponentGlyphIdx, ulCrntOffset)) != NO_ERROR)
                    return errCode;

                ulCrntOffset += sizeof(ushort);

                ausGlyphIdxs[*pusnGlyphs] = usComponentGlyphIdx;
                (*pusnGlyphs)++;

                if ((usFlags & ARG_1_AND_2_ARE_WORDS) != 0)
                    ulCrntOffset += 2 * sizeof(ushort);
                else
                    ulCrntOffset += sizeof(ushort);

                if ((usFlags & WE_HAVE_A_SCALE) != 0)
                    ulCrntOffset += sizeof(ushort);
                else if ((usFlags & WE_HAVE_AN_X_AND_Y_SCALE) != 0)
                    ulCrntOffset += 2 * sizeof(ushort);
                else if ((usFlags & WE_HAVE_A_TWO_BY_TWO) != 0)
                    ulCrntOffset += 4 * sizeof(ushort);

                if (FONT_SECURITY_CHECKS_ENABLED())
                {
                    if (usComponentGlyphIdx == usCompositeGlyphIdx)
                        return ERR_INVALID_GLYF;
                }

                ushort usnGlyphs;
                if ((errCode = GetComponentGlyphList(
                    pInputBufferInfo,
                    usComponentGlyphIdx,
                    &usnGlyphs,
                    &ausGlyphIdxs[*pusnGlyphs],
                    (ushort)(cMaxGlyphs - *pusnGlyphs),
                    pusnComponentDepth,
                    (ushort)(usLevelValue + 1),
                    usIdxToLocFmt,
                    ulLocaOffset,
                    ulGlyfOffset)) != NO_ERROR)
                {
                    return errCode;
                }

                if (usnGlyphs > 0)
                    *pusnGlyphs = (ushort)(*pusnGlyphs + usnGlyphs);
            }
            while ((usFlags & MORE_COMPONENTS) != 0);

            return NO_ERROR;
        }

        private static void SortCodeList(CHAR_GLYPH_MAP_LIST* pCharGlyphMapList, ushort* pusnCharMapListLength)
        {
            if (pCharGlyphMapList == null || *pusnCharMapListLength == 0)
                return;

            new Span<CHAR_GLYPH_MAP_LIST>(pCharGlyphMapList, *pusnCharMapListLength)
                .Sort(static (a, b) => a.usCharCode.CompareTo(b.usCharCode));

            ushort i = 0;
            for (ushort j = 1; j < *pusnCharMapListLength; ++j)
            {
                if (pCharGlyphMapList[i].usCharCode != pCharGlyphMapList[j].usCharCode)
                {
                    if (j > i + 1)
                        pCharGlyphMapList[i + 1] = pCharGlyphMapList[j];
                    ++i;
                }
            }

            *pusnCharMapListLength = (ushort)(i + 1);
        }

        private static void SortCodeListEx(CHAR_GLYPH_MAP_LIST_EX* pCharGlyphMapList, uint* pulnCharMapListLength)
        {
            if (pCharGlyphMapList == null || *pulnCharMapListLength == 0)
                return;

            new Span<CHAR_GLYPH_MAP_LIST_EX>(pCharGlyphMapList, checked((int)*pulnCharMapListLength))
                .Sort(static (a, b) => a.ulCharCode.CompareTo(b.ulCharCode));

            uint i = 0;
            for (uint j = 1; j < *pulnCharMapListLength; ++j)
            {
                if (pCharGlyphMapList[i].ulCharCode != pCharGlyphMapList[j].ulCharCode)
                {
                    if (j > i + 1)
                        pCharGlyphMapList[i + 1] = pCharGlyphMapList[j];
                    ++i;
                }
            }

            *pulnCharMapListLength = i + 1;
        }

        internal static void FreeFormat4CharCodes(CHAR_GLYPH_MAP_LIST* pusCharCodeList) => Mem.Free(pusCharCodeList);

        internal static short ReadAllocFormat4CharGlyphMapList(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ushort usPlatform,
            ushort usEncoding,
            byte* puchKeepGlyphList,
            ushort usGlyphCount,
            CHAR_GLYPH_MAP_LIST** ppCharGlyphMapList,
            ushort* pusnCharGlyphMapListCount)
        {
            *ppCharGlyphMapList = null;
            *pusnCharGlyphMapListCount = 0;

            ushort usFoundEncoding;
            CMAP_FORMAT4 cmapFormat4;
            FORMAT4_SEGMENTS* pFormat4Segments;
            ushort* pFormat4GlyphIdArray;
            ushort usnFormat4Glyphs;

            short errCode = ReadAllocCmapFormat4(
                pInputBufferInfo,
                usPlatform,
                usEncoding,
                &usFoundEncoding,
                &cmapFormat4,
                &pFormat4Segments,
                &pFormat4GlyphIdArray,
                &usnFormat4Glyphs);
            if (errCode != NO_ERROR)
                return errCode;

            ushort usSegCount = (ushort)(cmapFormat4.segCountX2 / 2);
            ushort usCharCodeCount;

            if (CMAP_SAFE_CHECKS_ENABLED())
            {
                uint ulCharCodeCountAccum = 0;
                for (ushort i = 0; i < usSegCount; i++)
                {
                    if (pFormat4Segments[i].endCount == INVALID_CHAR_CODE)
                        continue;
                    if (pFormat4Segments[i].endCount < pFormat4Segments[i].startCount)
                        continue;
                    ulCharCodeCountAccum += (uint)(pFormat4Segments[i].endCount - pFormat4Segments[i].startCount + 1);
                }

                if (ulCharCodeCountAccum > 0xFFFF)
                {
                    FreeCmapFormat4(pFormat4Segments, pFormat4GlyphIdArray);
                    return ERR_GENERIC;
                }

                usCharCodeCount = (ushort)ulCharCodeCountAccum;
            }
            else
            {
                usCharCodeCount = 0;
                for (ushort i = 0; i < usSegCount; i++)
                {
                    if (pFormat4Segments[i].endCount == INVALID_CHAR_CODE)
                        continue;
                    if (pFormat4Segments[i].endCount < pFormat4Segments[i].startCount)
                        continue;
                    usCharCodeCount = unchecked((ushort)(usCharCodeCount + (pFormat4Segments[i].endCount - pFormat4Segments[i].startCount + 1)));
                }
            }

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(usCharCodeCount, (uint)sizeof(CHAR_GLYPH_MAP_LIST), out uint ulAllocSize) != S_OK)
                {
                    FreeCmapFormat4(pFormat4Segments, pFormat4GlyphIdArray);
                    return ERR_MEM;
                }
                *ppCharGlyphMapList = (CHAR_GLYPH_MAP_LIST*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                *ppCharGlyphMapList = (CHAR_GLYPH_MAP_LIST*)Mem.Alloc((nuint)(usCharCodeCount * sizeof(CHAR_GLYPH_MAP_LIST)));
            }

            if (*ppCharGlyphMapList == null)
            {
                FreeCmapFormat4(pFormat4Segments, pFormat4GlyphIdArray);
                return ERR_MEM;
            }

            *pusnCharGlyphMapListCount = usCharCodeCount;

            ushort usCharCodeIndex = 0;
            for (ushort i = 0; i < usSegCount; i++)
            {
                if (pFormat4Segments[i].endCount == INVALID_CHAR_CODE)
                    continue;
                if (pFormat4Segments[i].endCount < pFormat4Segments[i].startCount)
                    continue;

                for (ushort usCharCodeValue = pFormat4Segments[i].startCount; usCharCodeValue <= pFormat4Segments[i].endCount; ++usCharCodeValue)
                {
                    if (CMAP_SAFE_CHECKS_ENABLED())
                    {
                        if (usCharCodeIndex >= usCharCodeCount)
                            break;
                    }

                    ushort usGlyphIndex;
                    if (pFormat4Segments[i].idRangeOffset == 0)
                    {
                        usGlyphIndex = unchecked((ushort)(usCharCodeValue + pFormat4Segments[i].idDelta));
                    }
                    else
                    {
                        int sIDIdx = (int)i - (int)usSegCount;
                        sIDIdx += (int)(ushort)(pFormat4Segments[i].idRangeOffset / 2) + usCharCodeValue - pFormat4Segments[i].startCount;
                        if (FONT_SECURITY_CHECKS_ENABLED() ? (sIDIdx >= 0 && sIDIdx < usnFormat4Glyphs) : (sIDIdx < usnFormat4Glyphs))
                        {
                            usGlyphIndex = pFormat4GlyphIdArray[sIDIdx];
                            if (usGlyphIndex != 0)
                                usGlyphIndex = unchecked((ushort)(usGlyphIndex + pFormat4Segments[i].idDelta));
                        }
                        else
                        {
                            usGlyphIndex = INVALID_GLYPH_INDEX;
                        }
                    }

                    if (usGlyphIndex != 0 && usGlyphIndex != INVALID_GLYPH_INDEX && usGlyphIndex < usGlyphCount)
                    {
                        if (puchKeepGlyphList[usGlyphIndex] != 0)
                        {
                            (*ppCharGlyphMapList)[usCharCodeIndex].usCharCode = usCharCodeValue;
                            (*ppCharGlyphMapList)[usCharCodeIndex++].usGlyphIndex = usGlyphIndex;
                        }
                    }

                    if (CMAP_SAFE_CHECKS_ENABLED())
                    {
                        if (usCharCodeValue == pFormat4Segments[i].endCount)
                            break;
                    }
                }
            }

            *pusnCharGlyphMapListCount = usCharCodeIndex;

            FreeCmapFormat4(pFormat4Segments, pFormat4GlyphIdArray);
            SortCodeList(*ppCharGlyphMapList, pusnCharGlyphMapListCount);

            return errCode;
        }

        internal static void FreeFormat12CharCodes(CHAR_GLYPH_MAP_LIST_EX* pulCharCodeList) => Mem.Free(pulCharCodeList);

        internal static short ReadAllocFormat12CharGlyphMapList(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            uint ulOffset,
            byte* puchKeepGlyphList,
            ushort usGlyphCount,
            CHAR_GLYPH_MAP_LIST_EX** ppCharGlyphMapList,
            uint* pulnCharGlyphMapListCount)
        {
            *ppCharGlyphMapList = null;
            *pulnCharGlyphMapListCount = 0;

            CMAP_FORMAT12 cmapFormat12;
            FORMAT12_GROUPS* pFormat12Groups;
            short errCode = ReadAllocCmapFormat12(pInputBufferInfo, ulOffset, &cmapFormat12, &pFormat12Groups);
            if (errCode != NO_ERROR)
                return errCode;

            uint ulnGroups = cmapFormat12.nGroups;
            ulong ullCharCodeCount64 = 0;

            for (uint i = 0; i < ulnGroups; i++)
            {
                if (pFormat12Groups[i].endCharCode < pFormat12Groups[i].startCharCode)
                    continue;
                if (CMAP_SAFE_CHECKS_ENABLED())
                {
                    if (pFormat12Groups[i].endCharCode - pFormat12Groups[i].startCharCode > 0x10FFFFu)
                    {
                        FreeCmapFormat12Groups(pFormat12Groups);
                        return ERR_GENERIC;
                    }
                }

                ullCharCodeCount64 += (ulong)(pFormat12Groups[i].endCharCode - pFormat12Groups[i].startCharCode) + 1ul;
            }

            if (CMAP_SAFE_CHECKS_ENABLED())
            {
                if (ullCharCodeCount64 == 0 && ulnGroups > 0)
                {
                    FreeCmapFormat12Groups(pFormat12Groups);
                    return ERR_GENERIC;
                }
                if (ullCharCodeCount64 > 0x110000ul)
                {
                    FreeCmapFormat12Groups(pFormat12Groups);
                    return ERR_GENERIC;
                }
            }

            uint ulCharCodeCount = unchecked((uint)ullCharCodeCount64);

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(ulCharCodeCount, (uint)sizeof(CHAR_GLYPH_MAP_LIST_EX), out uint ulAllocSize) != S_OK)
                {
                    FreeCmapFormat12Groups(pFormat12Groups);
                    return ERR_MEM;
                }
                *ppCharGlyphMapList = (CHAR_GLYPH_MAP_LIST_EX*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                *ppCharGlyphMapList = (CHAR_GLYPH_MAP_LIST_EX*)Mem.Alloc((nuint)(ulCharCodeCount * (uint)sizeof(CHAR_GLYPH_MAP_LIST_EX)));
            }

            if (*ppCharGlyphMapList == null)
            {
                FreeCmapFormat12Groups(pFormat12Groups);
                return ERR_MEM;
            }

            *pulnCharGlyphMapListCount = ulCharCodeCount;

            uint ulCharCodeIndex = 0;
            for (uint i = 0; i < ulnGroups; i++)
            {
                if (pFormat12Groups[i].endCharCode < pFormat12Groups[i].startCharCode)
                    continue;

                for (uint ulCharCodeValue = pFormat12Groups[i].startCharCode; ulCharCodeValue <= pFormat12Groups[i].endCharCode; ++ulCharCodeValue)
                {
                    uint ulGlyphIndex = pFormat12Groups[i].startGlyphCode + (ulCharCodeValue - pFormat12Groups[i].startCharCode);
                    ushort usGlyphIndex = unchecked((ushort)ulGlyphIndex);
                    if (usGlyphIndex != 0 && ulGlyphIndex < usGlyphCount && puchKeepGlyphList[usGlyphIndex] != 0)
                    {
                        (*ppCharGlyphMapList)[ulCharCodeIndex].ulCharCode = ulCharCodeValue;
                        (*ppCharGlyphMapList)[ulCharCodeIndex].ulGlyphIndex = ulGlyphIndex;
                        ulCharCodeIndex++;
                    }

                    if (CMAP_SAFE_CHECKS_ENABLED())
                    {
                        if (ulCharCodeValue == pFormat12Groups[i].endCharCode)
                            break;
                    }
                }
            }

            *pulnCharGlyphMapListCount = ulCharCodeIndex;

            FreeCmapFormat12Groups(pFormat12Groups);
            SortCodeListEx(*ppCharGlyphMapList, pulnCharGlyphMapListCount);

            return errCode;
        }

        private static uint Format4CmapLength(ushort usnSegments, ushort usnGlyphIdxs)
        {
            return (uint)(GetGenericSize(CMAP_FORMAT4_CONTROL)
                + usnSegments * GetGenericSize(FORMAT4_SEGMENTS_CONTROL)
                + usnGlyphIdxs * sizeof(short)
                + sizeof(ushort));
        }

        internal static void ComputeFormat4CmapData(
            CMAP_FORMAT4* pCmapFormat4,
            FORMAT4_SEGMENTS* newFormat4Segments,
            ushort* pusnSegment,
            ushort* newFormat4GlyphIdArray,
            ushort* psnFormat4GlyphIdArray,
            CHAR_GLYPH_MAP_LIST* pCharGlyphMapList,
            ushort usnCharGlyphMapListCount)
        {
            ushort i = 0;
            *pusnSegment = 0;
            *psnFormat4GlyphIdArray = 0;

            while (i < usnCharGlyphMapListCount)
            {
                ushort usStartIndex = i;
                while (i < usnCharGlyphMapListCount - 1 && pCharGlyphMapList[i].usCharCode + 1 == pCharGlyphMapList[i + 1].usCharCode)
                    i++;
                ushort usEndIndex = i;
                i++;

                bool bUseIdDelta = true;
                for (ushort j = usStartIndex; j < usEndIndex && bUseIdDelta; j++)
                {
                    if (pCharGlyphMapList[j].usGlyphIndex + 1 != pCharGlyphMapList[j + 1].usGlyphIndex)
                        bUseIdDelta = false;
                }

                newFormat4Segments[*pusnSegment].startCount = pCharGlyphMapList[usStartIndex].usCharCode;
                newFormat4Segments[*pusnSegment].endCount = pCharGlyphMapList[usEndIndex].usCharCode;
                if (bUseIdDelta)
                {
                    newFormat4Segments[*pusnSegment].idDelta = unchecked((short)(pCharGlyphMapList[usStartIndex].usGlyphIndex - pCharGlyphMapList[usStartIndex].usCharCode));
                    newFormat4Segments[*pusnSegment].idRangeOffset = 0;
                }
                else
                {
                    newFormat4Segments[*pusnSegment].idDelta = 0;
                    newFormat4Segments[*pusnSegment].idRangeOffset = 1;
                }
                (*pusnSegment)++;
            }

            ushort usFormat4GlyphIdArrayIndex = 0;
            for (i = 0; i < *pusnSegment; i++)
            {
                if (newFormat4Segments[i].idRangeOffset == 0)
                {
                    usFormat4GlyphIdArrayIndex = unchecked((ushort)(usFormat4GlyphIdArrayIndex + (newFormat4Segments[i].endCount - newFormat4Segments[i].startCount + 1)));
                    newFormat4Segments[i].idRangeOffset = 0;
                }
                else
                {
                    newFormat4Segments[i].idRangeOffset = unchecked((ushort)((*pusnSegment + 1 - i + *psnFormat4GlyphIdArray) * 2));

                    for (ushort j = newFormat4Segments[i].startCount; j <= newFormat4Segments[i].endCount; j++)
                    {
                        if (CMAP_SAFE_CHECKS_ENABLED())
                        {
                            if (usFormat4GlyphIdArrayIndex >= usnCharGlyphMapListCount)
                                break;
                        }

                        newFormat4GlyphIdArray[(*psnFormat4GlyphIdArray)++] = pCharGlyphMapList[usFormat4GlyphIdArrayIndex++].usGlyphIndex;
                        if (CMAP_SAFE_CHECKS_ENABLED())
                        {
                            if (j == newFormat4Segments[i].endCount)
                                break;
                        }
                    }
                }
            }

            newFormat4Segments[*pusnSegment].idRangeOffset = 0;
            newFormat4Segments[*pusnSegment].idDelta = 1;
            newFormat4Segments[*pusnSegment].endCount = INVALID_CHAR_CODE;
            newFormat4Segments[*pusnSegment].startCount = INVALID_CHAR_CODE;
            (*pusnSegment)++;

            pCmapFormat4->format = FORMAT4_CMAP_FORMAT;
            pCmapFormat4->revision = 0;
            pCmapFormat4->length = unchecked((ushort)Format4CmapLength(*pusnSegment, *psnFormat4GlyphIdArray));
            pCmapFormat4->segCountX2 = unchecked((ushort)(*pusnSegment * 2));
            pCmapFormat4->searchRange = unchecked((ushort)(0x0001 << (TtfUtil.Log2(*pusnSegment) + 1)));
            pCmapFormat4->entrySelector = TtfUtil.Log2((ushort)(pCmapFormat4->searchRange / 2));
            pCmapFormat4->rangeShift = unchecked((ushort)(2 * *pusnSegment - pCmapFormat4->searchRange));
        }

        internal static short WriteOutFormat4CmapData(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            CMAP_FORMAT4* pCmapFormat4,
            FORMAT4_SEGMENTS* newFormat4Segments,
            ushort* newFormat4GlyphIdArray,
            ushort usnSegment,
            ushort snFormat4GlyphIdArray,
            uint ulNewOffset,
            uint* pulBytesWritten)
        {
            uint ulOffset = ulNewOffset;
            ushort usBytesWritten;
            short errCode;

            if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)pCmapFormat4, SIZEOF_CMAP_FORMAT4, CMAP_FORMAT4_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                return errCode;
            ulOffset += usBytesWritten;

            for (ushort i = 0; i < usnSegment; i++)
            {
                if ((errCode = WriteWord(pOutputBufferInfo, newFormat4Segments[i].endCount, ulOffset + (uint)(i * sizeof(ushort)))) != NO_ERROR)
                    return errCode;
            }
            ulOffset += (uint)(usnSegment * sizeof(ushort));

            if ((errCode = WriteWord(pOutputBufferInfo, 0, ulOffset)) != NO_ERROR)
                return errCode;
            ulOffset += sizeof(ushort);

            for (ushort i = 0; i < usnSegment; i++)
            {
                if ((errCode = WriteWord(pOutputBufferInfo, newFormat4Segments[i].startCount, ulOffset + (uint)(i * sizeof(ushort)))) != NO_ERROR)
                    return errCode;
            }
            ulOffset += (uint)(usnSegment * sizeof(ushort));

            for (ushort i = 0; i < usnSegment; i++)
            {
                if ((errCode = WriteWord(pOutputBufferInfo, unchecked((ushort)newFormat4Segments[i].idDelta), ulOffset + (uint)(i * sizeof(ushort)))) != NO_ERROR)
                    return errCode;
            }
            ulOffset += (uint)(usnSegment * sizeof(ushort));

            for (ushort i = 0; i < usnSegment; i++)
            {
                if ((errCode = WriteWord(pOutputBufferInfo, newFormat4Segments[i].idRangeOffset, ulOffset + (uint)(i * sizeof(ushort)))) != NO_ERROR)
                    return errCode;
            }
            ulOffset += (uint)(usnSegment * sizeof(ushort));

            for (ushort i = 0; i < snFormat4GlyphIdArray; i++)
            {
                if ((errCode = WriteWord(pOutputBufferInfo, newFormat4GlyphIdArray[i], ulOffset + (uint)(i * sizeof(ushort)))) != NO_ERROR)
                    return errCode;
            }
            ulOffset += (uint)(snFormat4GlyphIdArray * sizeof(ushort));

            *pulBytesWritten = ulOffset - ulNewOffset;
            return NO_ERROR;
        }

        internal static void ComputeFormat12CmapData(
            CMAP_FORMAT12* pCmapFormat12,
            FORMAT12_GROUPS* newFormat12Groups,
            uint* pulnGroups,
            CHAR_GLYPH_MAP_LIST_EX* pCharGlyphMapList,
            uint ulnCharGlyphMapListCount)
        {
            uint i = 0;
            *pulnGroups = 0;

            while (i < ulnCharGlyphMapListCount)
            {
                uint ulStartIndex = i;
                while (i < ulnCharGlyphMapListCount - 1 &&
                    pCharGlyphMapList[i].ulCharCode + 1 == pCharGlyphMapList[i + 1].ulCharCode &&
                    pCharGlyphMapList[i].ulGlyphIndex + 1 == pCharGlyphMapList[i + 1].ulGlyphIndex)
                {
                    i++;
                }

                uint ulEndIndex = i;
                i++;

                newFormat12Groups[*pulnGroups].startCharCode = pCharGlyphMapList[ulStartIndex].ulCharCode;
                newFormat12Groups[*pulnGroups].endCharCode = pCharGlyphMapList[ulEndIndex].ulCharCode;
                newFormat12Groups[*pulnGroups].startGlyphCode = pCharGlyphMapList[ulStartIndex].ulGlyphIndex;
                (*pulnGroups)++;
            }

            pCmapFormat12->format = FORMAT12_CMAP_FORMAT;
            pCmapFormat12->revision = 0;
            pCmapFormat12->length = GetGenericSize(CMAP_FORMAT12_CONTROL) + (*pulnGroups) * GetGenericSize(FORMAT12_GROUPS_CONTROL);
            pCmapFormat12->nGroups = *pulnGroups;
        }

        internal static short WriteOutFormat12CmapData(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            CMAP_FORMAT12* pCmapFormat12,
            FORMAT12_GROUPS* newFormat12Groups,
            uint ulnGroups,
            uint ulNewOffset,
            uint* pulBytesWritten)
        {
            uint ulOffset = ulNewOffset;
            ushort usBytesWritten;
            short errCode;

            if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)pCmapFormat12, SIZEOF_CMAP_FORMAT12, CMAP_FORMAT12_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                return errCode;
            ulOffset += usBytesWritten;

            for (uint i = 0; i < ulnGroups; i++)
            {
                if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&newFormat12Groups[i], SIZEOF_FORMAT12_GROUPS, FORMAT12_GROUPS_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                    return errCode;
                ulOffset += usBytesWritten;
            }

            *pulBytesWritten = ulOffset - ulNewOffset;
            return NO_ERROR;
        }

        internal static short ReadAllocNameRecords(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            NAMERECORD** ppNameRecordArray,
            ushort* pNameRecordCount,
            delegate*<nuint, void*> lpfnAllocate,
            delegate*<void*, void> lpfnFree)
        {
            *ppNameRecordArray = null;
            *pNameRecordCount = 0;

            uint ulNameOffset = TTTableOffset(pInputBufferInfo, NAME_TAG);
            if (ulNameOffset == DIRECTORY_ERROR)
                return ERR_MISSING_NAME;

            uint ulNameLength = TTTableLength(pInputBufferInfo, NAME_TAG);
            if (ulNameLength == DIRECTORY_ERROR)
                return ERR_INVALID_NAME;

            NAME_HEADER nameHeader;
            ushort usBytesRead;
            short errCode;
            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&nameHeader, SIZEOF_NAME_HEADER, NAME_HEADER_CONTROL, ulNameOffset, &usBytesRead)) != NO_ERROR)
                return errCode;

            uint ulOffset = ulNameOffset + usBytesRead;

            *ppNameRecordArray = (NAMERECORD*)lpfnAllocate((nuint)(nameHeader.numNameRecords * sizeof(NAMERECORD)));
            if (*ppNameRecordArray == null)
                return ERR_MEM;
            *pNameRecordCount = nameHeader.numNameRecords;

            for (ushort i = 0; i < *pNameRecordCount; ++i)
            {
                if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&(*ppNameRecordArray)[i], SIZEOF_NAME_RECORD, NAME_RECORD_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                    break;
                ulOffset += usBytesRead;
                if ((*ppNameRecordArray)[i].stringLength == INVALID_NAME_STRING_LENGTH)
                    continue;
                (*ppNameRecordArray)[i].pNameString = (byte*)lpfnAllocate((*ppNameRecordArray)[i].stringLength);
                if ((*ppNameRecordArray)[i].pNameString == null)
                {
                    errCode = ERR_MEM;
                    break;
                }
                if ((errCode = ReadBytes(pInputBufferInfo, (*ppNameRecordArray)[i].pNameString, ulNameOffset + nameHeader.offsetToStringStorage + (*ppNameRecordArray)[i].stringOffset, (*ppNameRecordArray)[i].stringLength)) != NO_ERROR)
                    break;
                (*ppNameRecordArray)[i].pNewNameString = null;
                (*ppNameRecordArray)[i].bStringWritten = 0;
                (*ppNameRecordArray)[i].bDeleteString = 0;
            }

            if (errCode != NO_ERROR)
            {
                FreeNameRecords(*ppNameRecordArray, *pNameRecordCount, lpfnFree);
                *ppNameRecordArray = null;
                *pNameRecordCount = 0;
            }

            return errCode;
        }

        internal static uint CalcMaxNameTableLength(NAMERECORD* pNameRecordArray, ushort nameRecordCount)
        {
            if (pNameRecordArray == null || nameRecordCount == 0)
                return 0;

            uint ulNameTableLength = 0;
            ushort validNameRecordCount = 0;
            for (ushort i = 0; i < nameRecordCount; ++i)
            {
                if (pNameRecordArray[i].stringLength != INVALID_NAME_STRING_LENGTH)
                    ++validNameRecordCount;
                ulNameTableLength += pNameRecordArray[i].stringLength;
            }

            ulNameTableLength += (uint)(GetGenericSize(NAME_HEADER_CONTROL) + GetGenericSize(NAME_RECORD_CONTROL) * validNameRecordCount);
            return ulNameTableLength;
        }

        private static int CompareNameRecord(NAMERECORD a, NAMERECORD b)
        {
            int cmp = a.platformID.CompareTo(b.platformID);
            if (cmp != 0) return cmp;
            cmp = a.encodingID.CompareTo(b.encodingID);
            if (cmp != 0) return cmp;
            cmp = a.languageID.CompareTo(b.languageID);
            if (cmp != 0) return cmp;
            return a.nameID.CompareTo(b.nameID);
        }

        internal static short WriteNameRecords(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            NAMERECORD* pNameRecordArray,
            ushort nameRecordCount,
            bool bDeleteStrings,
            bool bOptimize,
            uint* pulBytesWritten)
        {
            *pulBytesWritten = 0;
            if (pNameRecordArray == null || nameRecordCount == 0)
                return ERR_GENERIC;

            new Span<NAMERECORD>(pNameRecordArray, nameRecordCount).Sort(CompareNameRecord);

            uint ulNameOffset = 0;
            NAME_HEADER nameHeader = default;
            nameHeader.formatSelector = 0;
            uint ulOffset = ulNameOffset + GetGenericSize(NAME_HEADER_CONTROL);

            NAMERECORDSTRINGS* pNameRecordStrings;
            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(nameRecordCount, (uint)sizeof(NAMERECORDSTRINGS), out uint ulAllocSize) != S_OK)
                    return ERR_GENERIC;
                pNameRecordStrings = (NAMERECORDSTRINGS*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                pNameRecordStrings = (NAMERECORDSTRINGS*)Mem.Alloc((nuint)(nameRecordCount * sizeof(NAMERECORDSTRINGS)));
            }

            if (pNameRecordStrings == null)
                return ERR_MEM;

            ushort validNameRecordCount = 0;
            for (ushort i = 0; i < nameRecordCount; ++i)
            {
                if (bDeleteStrings && pNameRecordArray[i].bDeleteString != 0)
                    continue;
                pNameRecordStrings[validNameRecordCount].usNameRecordIndex = i;
                pNameRecordStrings[validNameRecordCount].usNameRecordStringLength = pNameRecordArray[i].stringLength;
                pNameRecordStrings[validNameRecordCount].usNameRecordStringIndex = i;
                pNameRecordStrings[validNameRecordCount].usNameRecordStringCharIndex = 0;
                pNameRecordArray[i].stringOffset = 0;
                ++validNameRecordCount;
            }

            ushort usStringsOffset = 0;
            nameHeader.offsetToStringStorage = (ushort)(GetGenericSize(NAME_HEADER_CONTROL) + (GetGenericSize(NAME_RECORD_CONTROL) * validNameRecordCount));

            if (bOptimize && validNameRecordCount > 0)
            {
                new Span<NAMERECORDSTRINGS>(pNameRecordStrings, validNameRecordCount)
                    .Sort(static (a, b) => b.usNameRecordStringLength.CompareTo(a.usNameRecordStringLength));

                for (ushort i = 1; i < validNameRecordCount; ++i)
                {
                    byte* pStr1 = pNameRecordArray[pNameRecordStrings[i].usNameRecordIndex].pNewNameString;
                    if (pStr1 == null)
                        pStr1 = pNameRecordArray[pNameRecordStrings[i].usNameRecordIndex].pNameString;

                    byte* pStr2 = pNameRecordArray[pNameRecordStrings[i - 1].usNameRecordIndex].pNewNameString;
                    if (pStr2 == null)
                        pStr2 = pNameRecordArray[pNameRecordStrings[i - 1].usNameRecordIndex].pNameString;

                    int len1 = pNameRecordStrings[i].usNameRecordStringLength;
                    if (len1 == pNameRecordStrings[i - 1].usNameRecordStringLength &&
                        new ReadOnlySpan<byte>(pStr1, len1).SequenceEqual(new ReadOnlySpan<byte>(pStr2, len1)))
                    {
                        pNameRecordStrings[i].usNameRecordStringIndex = pNameRecordStrings[i - 1].usNameRecordStringIndex;
                        pNameRecordStrings[i].usNameRecordStringCharIndex = pNameRecordStrings[i - 1].usNameRecordStringCharIndex;
                    }
                    else
                    {
                        for (ushort j = 0; j < i - 1; ++j)
                        {
                            pStr2 = pNameRecordArray[pNameRecordStrings[j].usNameRecordStringIndex].pNewNameString;
                            if (pStr2 == null)
                                pStr2 = pNameRecordArray[pNameRecordStrings[j].usNameRecordStringIndex].pNameString;

                            ushort maxCharIndex = (ushort)(pNameRecordStrings[j].usNameRecordStringLength - len1);
                            ushort k;
                            for (k = 0; k <= maxCharIndex; ++k)
                            {
                                if (new ReadOnlySpan<byte>(pStr1, len1).SequenceEqual(new ReadOnlySpan<byte>(pStr2 + k, len1)))
                                {
                                    pNameRecordStrings[i].usNameRecordStringIndex = pNameRecordStrings[j].usNameRecordStringIndex;
                                    pNameRecordStrings[i].usNameRecordStringCharIndex = k;
                                    break;
                                }
                            }
                            if (k <= maxCharIndex)
                                break;
                        }
                    }
                }

                new Span<NAMERECORDSTRINGS>(pNameRecordStrings, validNameRecordCount)
                    .Sort(static (a, b) => a.usNameRecordIndex.CompareTo(b.usNameRecordIndex));
            }

            short errCode = NO_ERROR;
            ushort usBytesWritten;
            for (ushort i = 0; i < validNameRecordCount; ++i)
            {
                ushort index = pNameRecordStrings[i].usNameRecordIndex;
                ushort baseIndex = pNameRecordStrings[i].usNameRecordStringIndex;

                if (pNameRecordArray[index].bStringWritten == 0)
                {
                    if (index != baseIndex)
                    {
                        if (pNameRecordArray[baseIndex].bStringWritten == 0)
                        {
                            pNameRecordArray[baseIndex].stringOffset = usStringsOffset;
                            pNameRecordArray[baseIndex].bStringWritten = 1;
                            byte* pStr1 = pNameRecordArray[baseIndex].pNewNameString;
                            if (pStr1 == null)
                                pStr1 = pNameRecordArray[baseIndex].pNameString;
                            if ((errCode = WriteBytes(pOutputBufferInfo, pStr1, ulNameOffset + nameHeader.offsetToStringStorage + usStringsOffset, pNameRecordArray[baseIndex].stringLength)) != NO_ERROR)
                                break;
                            usStringsOffset = (ushort)(usStringsOffset + pNameRecordArray[baseIndex].stringLength);
                        }
                        pNameRecordArray[index].stringOffset = (ushort)(pNameRecordArray[baseIndex].stringOffset + pNameRecordStrings[i].usNameRecordStringCharIndex);
                    }
                    else
                    {
                        pNameRecordArray[index].stringOffset = (ushort)(usStringsOffset + pNameRecordStrings[i].usNameRecordStringCharIndex);
                        byte* pStr1 = pNameRecordArray[index].pNewNameString;
                        if (pStr1 == null)
                            pStr1 = pNameRecordArray[index].pNameString;
                        if ((errCode = WriteBytes(pOutputBufferInfo, pStr1, ulNameOffset + nameHeader.offsetToStringStorage + usStringsOffset, pNameRecordArray[index].stringLength)) != NO_ERROR)
                            break;
                        usStringsOffset = (ushort)(usStringsOffset + pNameRecordArray[index].stringLength);
                    }
                    pNameRecordArray[index].bStringWritten = 1;
                }

                if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&pNameRecordArray[index], SIZEOF_NAME_RECORD, NAME_RECORD_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                    break;
                ulOffset += usBytesWritten;
            }

            if (errCode == NO_ERROR)
            {
                nameHeader.numNameRecords = validNameRecordCount;
                *pulBytesWritten = (uint)(nameHeader.offsetToStringStorage + usStringsOffset);
                errCode = WriteGeneric(pOutputBufferInfo, (byte*)&nameHeader, SIZEOF_NAME_HEADER, NAME_HEADER_CONTROL, ulNameOffset, &usBytesWritten);
            }

            Mem.Free(pNameRecordStrings);
            return errCode;
        }

        internal static void FreeNameRecords(NAMERECORD* pNameRecordArray, ushort nameRecordCount, delegate*<void*, void> lpfnFree)
        {
            if (pNameRecordArray == null)
                return;

            for (ushort i = 0; i < nameRecordCount; ++i)
            {
                if (pNameRecordArray[i].pNameString != null)
                    lpfnFree(pNameRecordArray[i].pNameString);
                if (pNameRecordArray[i].pNewNameString != null)
                    lpfnFree(pNameRecordArray[i].pNewNameString);
            }
            lpfnFree(pNameRecordArray);
        }

        internal static short CompressTables(TTFACC_FILEBUFFERINFO* pOutputBufferInfo, uint* pulBytesWritten)
        {
            OFFSET_TABLE offsetTable;
            uint ulOffset = pOutputBufferInfo->ulOffsetTableOffset;
            ushort usBytesRead;
            short errCode;
            if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&offsetTable, SIZEOF_OFFSET_TABLE, OFFSET_TABLE_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                return ERR_MEM;

            ushort usnTables = offsetTable.numTables;
            ulOffset += usBytesRead;

            DIRECTORY* aDirectory;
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

            ushort usnNewTables = 0;
            DIRECTORY candDirectory;
            for (ushort i = 0; i < usnTables; ++i)
            {
                if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&candDirectory, SIZEOF_DIRECTORY, DIRECTORY_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                    break;
                ulOffset += usBytesRead;
                if (candDirectory.tag != DELETETABLETAG &&
                    candDirectory.length != 0 &&
                    candDirectory.offset != 0)
                {
                    aDirectory[usnNewTables] = candDirectory;
                    usnNewTables++;
                }
            }

            if (errCode != NO_ERROR)
            {
                Mem.Free(aDirectory);
                return errCode;
            }

            SortByOffset(aDirectory, usnNewTables);

            ulOffset = pOutputBufferInfo->ulOffsetTableOffset + GetGenericSize(OFFSET_TABLE_CONTROL) + (uint)(usnNewTables * GetGenericSize(DIRECTORY_CONTROL));
            if ((errCode = ZeroLongWordAlign(pOutputBufferInfo, ulOffset, &ulOffset)) != NO_ERROR)
            {
                Mem.Free(aDirectory);
                return errCode;
            }

            bool doTwo = false;
            for (ushort usTableIdx = 0; usTableIdx < usnNewTables; usTableIdx++)
            {
                if (!doTwo)
                {
                    if ((errCode = CopyBlock(pOutputBufferInfo, ulOffset, aDirectory[usTableIdx].offset, aDirectory[usTableIdx].length)) != NO_ERROR)
                        break;

                    if (usTableIdx + 1 < usnNewTables)
                    {
                        if (aDirectory[usTableIdx].offset == aDirectory[usTableIdx + 1].offset &&
                            aDirectory[usTableIdx].length != 0)
                        {
                            doTwo = true;
                            aDirectory[usTableIdx + 1].offset = ulOffset;
                            aDirectory[usTableIdx + 1].length = aDirectory[usTableIdx].length;
                        }
                    }

                    aDirectory[usTableIdx].offset = ulOffset;
                    if ((errCode = ZeroLongWordGap(pOutputBufferInfo, aDirectory[usTableIdx].offset, aDirectory[usTableIdx].length, &ulOffset)) != NO_ERROR)
                        break;
                }
                else
                {
                    doTwo = false;
                }

                if ((errCode = CalcChecksum(pOutputBufferInfo, aDirectory[usTableIdx].offset, aDirectory[usTableIdx].length, &aDirectory[usTableIdx].checkSum)) != NO_ERROR)
                    break;
            }

            while (errCode == NO_ERROR)
            {
                uint ulSaveBytesWritten = ulOffset;
                SortByTag(aDirectory, usnNewTables);
                offsetTable.numTables = usnNewTables;
                offsetTable.searchRange = (ushort)((0x0001 << TtfUtil.Log2(usnNewTables)) << 4);
                offsetTable.entrySelector = TtfUtil.Log2((ushort)(0x0001 << TtfUtil.Log2(usnNewTables)));
                offsetTable.rangeShift = unchecked((ushort)((usnNewTables << 4) - ((0x0001 << TtfUtil.Log2(usnNewTables)) * 16)));

                ulOffset = pOutputBufferInfo->ulOffsetTableOffset;
                ushort usBytesWritten;
                if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&offsetTable, SIZEOF_OFFSET_TABLE, OFFSET_TABLE_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                    break;
                ulOffset += usBytesWritten;

                for (ushort i = 0; i < usnNewTables; i++)
                {
                    if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&aDirectory[i], SIZEOF_DIRECTORY, DIRECTORY_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                        break;
                    ulOffset += usBytesWritten;
                }
                if (errCode != NO_ERROR)
                    break;

                *pulBytesWritten = ulSaveBytesWritten;
                break;
            }

            Mem.Free(aDirectory);
            return errCode;
        }
    }
}
