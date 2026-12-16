// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using static MS.Internal.TtfDelta.IntSafe;
using static MS.Internal.TtfDelta.MtxCalc;
using static MS.Internal.TtfDelta.TtfAcc;
using static MS.Internal.TtfDelta.TtfConst;
using static MS.Internal.TtfDelta.TtfControlTables;
using static MS.Internal.TtfDelta.TtfError;
using static MS.Internal.TtfDelta.TtfSafeChecks;
using static MS.Internal.TtfDelta.TtfTabl1;
using static MS.Internal.TtfDelta.TtfTable;

namespace MS.Internal.TtfDelta
{
    internal static unsafe class ModTable
    {
        private const uint POST_FORMAT_3 = 0x0030000;
        private const ushort EGA_X_RATIO = 4;
        private const ushort EGA_Y_RATIO = 3;

        [StructLayout(LayoutKind.Sequential)]
        private struct GroupOffsetRecord
        {
            public ushort usOldGroupOffset;
            public ushort usNewGroupOffset;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GROUPOFFSETRECORDKEEPER
        {
            public GroupOffsetRecord* pGroupOffsetArray;
            public ushort usGroupOffsetArrayLen;
            public ushort usNextArrayIndex;
        }

        internal static short ModXmtxXhea(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            byte* puchKeepGlyphList,
            ushort usGlyphListCount,
            ushort usDttfGlyphIndexCount,
            ushort usMaxGlyphIndexUsed,
            bool isHmtx,
            uint* pulNewOutOffset)
        {
            XHEA xHea;
            uint ulXmtxOffset;
            uint ulXheaOffset;
            uint ulCrntOffset;
            LONGXMETRIC zeroLongMetric;
            LONGXMETRIC currLongMetric = default;
            LONGXMETRIC* longMetricsArray;
            ushort longMetricSize;
            short errCode;
            ushort usBytesRead;
            ushort usBytesWritten;
            ushort nNewLongMetrics;
            uint ulBytesWritten;

            ReadOnlySpan<byte> xmtxTag = isHmtx ? HMTX_TAG : VMTX_TAG;
            ReadOnlySpan<byte> xheaTag = isHmtx ? HHEA_TAG : VHEA_TAG;

            if (isHmtx)
            {
                if ((ulXheaOffset = GetHHea(pOutputBufferInfo, (HHEA*)&xHea)) == 0)
                {
                    if ((errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, xheaTag, pulNewOutOffset)) != NO_ERROR)
                        return ERR_INVALID_HHEA;
                    if ((ulXheaOffset = GetHHea(pOutputBufferInfo, (HHEA*)&xHea)) == 0)
                        return ERR_MISSING_HHEA;
                }
            }
            else
            {
                ulXheaOffset = TTTableOffset(pInputBufferInfo, xheaTag);
                ulXmtxOffset = TTTableOffset(pInputBufferInfo, xmtxTag);
                if (ulXheaOffset != DIRECTORY_ERROR && ulXmtxOffset == DIRECTORY_ERROR)
                {
                    MarkTableForDeletion(pOutputBufferInfo, xheaTag);
                    return NO_ERROR;
                }

                if ((ulXheaOffset = GetVHea(pOutputBufferInfo, (VHEA*)&xHea)) == 0)
                {
                    if ((errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, xheaTag, pulNewOutOffset)) != NO_ERROR)
                    {
                        if (errCode == ERR_FORMAT)
                            return NO_ERROR;
                        return errCode;
                    }
                    if ((ulXheaOffset = GetVHea(pOutputBufferInfo, (VHEA*)&xHea)) == 0)
                        return ERR_MISSING_VHEA;
                }
            }

            if ((errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, xmtxTag, pulNewOutOffset)) != NO_ERROR)
                return errCode;

            ulXmtxOffset = TTTableOffset(pOutputBufferInfo, xmtxTag);

            if (xHea.numLongMetrics == 0 || xHea.numLongMetrics > usGlyphListCount)
                return ERR_INVALID_HHEA_OR_VHEA;

            if (ulXmtxOffset == DIRECTORY_ERROR)
                return ERR_MISSING_HMTX_OR_VMTX;

            ulCrntOffset = ulXmtxOffset;
            zeroLongMetric.xsb = 0;
            zeroLongMetric.advanceX = 0;
            longMetricSize = GetGenericSize(LONGXMETRIC_CONTROL);

            if (usDttfGlyphIndexCount == 0)
            {
                if (xHea.numLongMetrics != usGlyphListCount &&
                    (usMaxGlyphIndexUsed + 1 + 1 > xHea.numLongMetrics))
                {
                    return ERR_WOULD_GROW;
                }

                nNewLongMetrics = (ushort)Math.Min((int)usGlyphListCount, usMaxGlyphIndexUsed + 1 + 1);
                for (ushort i = 0; i < nNewLongMetrics; ++i)
                {
                    if (puchKeepGlyphList[i] == 0)
                    {
                        if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&zeroLongMetric, SIZEOF_LONGXMETRIC, LONGXMETRIC_CONTROL, ulCrntOffset, &usBytesWritten)) != NO_ERROR)
                            return errCode;
                    }
                    ulCrntOffset += longMetricSize;
                }

                for (ushort i = nNewLongMetrics; i < usGlyphListCount; ++i)
                {
                    if ((errCode = WriteWord(pOutputBufferInfo, 0, ulCrntOffset)) != NO_ERROR)
                        return errCode;
                    ulCrntOffset += sizeof(ushort);
                }

                ulBytesWritten = ulCrntOffset - ulXmtxOffset;
            }
            else
            {
                ulCrntOffset = ulXmtxOffset;
                if (TTF_SAFE_CHECKS_ENABLED())
                {
                    if (ULongMult32((uint)sizeof(LONGXMETRIC), usDttfGlyphIndexCount, out uint ulAllocSize) != S_OK)
                        return ERR_MEM;
                    longMetricsArray = (LONGXMETRIC*)Mem.Alloc(ulAllocSize);
                }
                else
                {
                    longMetricsArray = (LONGXMETRIC*)Mem.Alloc((nuint)(sizeof(LONGXMETRIC) * usDttfGlyphIndexCount));
                }

                if (longMetricsArray == null)
                    return ERR_MEM;

                nNewLongMetrics = 0;
                ushort i, j;
                for (i = 0, j = 0; i < xHea.numLongMetrics && j < usDttfGlyphIndexCount && errCode == NO_ERROR; ++i)
                {
                    if (puchKeepGlyphList[i] != 0)
                    {
                        if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&currLongMetric, SIZEOF_LONGXMETRIC, LONGXMETRIC_CONTROL, ulCrntOffset, &usBytesRead)) != NO_ERROR)
                            break;
                        longMetricsArray[j] = currLongMetric;
                        ++j;
                        ++nNewLongMetrics;
                    }
                    else if (i == xHea.numLongMetrics - 1)
                    {
                        if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&currLongMetric, SIZEOF_LONGXMETRIC, LONGXMETRIC_CONTROL, ulCrntOffset, &usBytesRead)) != NO_ERROR)
                            break;
                        ++nNewLongMetrics;
                    }
                    ulCrntOffset += longMetricSize;
                }

                if (errCode != NO_ERROR)
                {
                    Mem.Free(longMetricsArray);
                    return errCode;
                }

                for (; i < usGlyphListCount && j < usDttfGlyphIndexCount; ++i)
                {
                    if (puchKeepGlyphList[i] != 0)
                    {
                        if ((errCode = ReadWord(pOutputBufferInfo, (ushort*)&currLongMetric.xsb, ulCrntOffset)) != NO_ERROR)
                            break;
                        longMetricsArray[j] = currLongMetric;
                        ++j;
                    }
                    ulCrntOffset += sizeof(ushort);
                }

                if (errCode != NO_ERROR)
                {
                    Mem.Free(longMetricsArray);
                    return errCode;
                }

                if (j != usDttfGlyphIndexCount)
                {
                    Mem.Free(longMetricsArray);
                    return ERR_GENERIC;
                }

                errCode = WriteGenericRepeat(
                    pOutputBufferInfo,
                    (byte*)longMetricsArray,
                    LONGXMETRIC_CONTROL,
                    ulXmtxOffset,
                    &ulBytesWritten,
                    nNewLongMetrics,
                    SIZEOF_LONGXMETRIC);

                if (errCode == NO_ERROR)
                {
                    ulCrntOffset = ulXmtxOffset + ulBytesWritten;
                    for (i = nNewLongMetrics; i < usDttfGlyphIndexCount; ++i)
                    {
                        if ((errCode = WriteWord(pOutputBufferInfo, unchecked((ushort)longMetricsArray[i].xsb), ulCrntOffset)) != NO_ERROR)
                            break;
                        ulCrntOffset += sizeof(ushort);
                    }
                }

                Mem.Free(longMetricsArray);
                if (errCode != NO_ERROR)
                    return errCode;

                ulBytesWritten = ulCrntOffset - ulXmtxOffset;
            }

            errCode = UpdateDirEntry(pOutputBufferInfo, xmtxTag, ulBytesWritten);

            if (errCode == NO_ERROR && nNewLongMetrics != xHea.numLongMetrics)
            {
                xHea.numLongMetrics = nNewLongMetrics;
                if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&xHea, SIZEOF_XHEA, XHEA_CONTROL, ulXheaOffset, &usBytesWritten)) != NO_ERROR)
                    return errCode;
            }

            *pulNewOutOffset = ulCrntOffset;
            return errCode;
        }

        internal static short ModMaxP(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            uint* pulNewOutOffset)
        {
            MAXP maxP;
            uint ulOffset;
            ushort usnMaxComponents;
            ushort* pausComponents;
            short errCode;
            ushort usBytesWritten;

            if ((ulOffset = GetMaxp(pOutputBufferInfo, &maxP)) == 0)
            {
                if ((errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, MAXP_TAG, pulNewOutOffset)) != NO_ERROR)
                    return ERR_MISSING_MAXP;

                if ((ulOffset = GetMaxp(pOutputBufferInfo, &maxP)) == 0)
                    return ERR_GENERIC;
            }

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32((uint)Math.Max(3, (int)maxP.maxComponentElements), (uint)Math.Max(3, (int)maxP.maxComponentDepth), out uint ulMaxComp) != S_OK ||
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
                usnMaxComponents = unchecked((ushort)(Math.Max(3, (int)maxP.maxComponentElements) * Math.Max(3, (int)maxP.maxComponentDepth)));
                pausComponents = (ushort*)Mem.Alloc((nuint)(usnMaxComponents * sizeof(ushort)));
            }

            if (pausComponents == null)
                return ERR_MEM;

            errCode = ComputeMaxPStats(
                pOutputBufferInfo,
                &maxP.maxContours,
                &maxP.maxPoints,
                &maxP.maxCompositeContours,
                &maxP.maxCompositePoints,
                &maxP.maxSizeOfInstructions,
                &maxP.maxComponentElements,
                &maxP.maxComponentDepth,
                pausComponents,
                usnMaxComponents);

            Mem.Free(pausComponents);

            if (errCode == NO_ERROR)
                errCode = WriteGeneric(pOutputBufferInfo, (byte*)&maxP, SIZEOF_MAXP, MAXP_CONTROL, ulOffset, &usBytesWritten);

            return errCode;
        }

        internal static short ModOS2(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            ushort usMinChr,
            ushort usMaxChr,
            ushort usFormat,
            uint* pulNewOutOffset)
        {
            NEWOS2 os2;
            uint ulOffset;
            bool bNewOS2;
            ushort usBytesWritten;
            short errCode = NO_ERROR;

            if (usFormat == TTFDELTA_DELTA)
            {
                MarkTableForDeletion(pOutputBufferInfo, OS2_TAG);
                return errCode;
            }

            if ((ulOffset = GetSmartOS2(pOutputBufferInfo, &os2, out bNewOS2)) == 0)
            {
                if ((errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, OS2_TAG, pulNewOutOffset)) != NO_ERROR)
                {
                    if (errCode == ERR_FORMAT)
                        return NO_ERROR;
                    return errCode;
                }
                if ((ulOffset = GetSmartOS2(pOutputBufferInfo, &os2, out bNewOS2)) == 0)
                    return ERR_GENERIC;
            }

            if (usMinChr != 0 || usMaxChr != 0)
            {
                if (os2.usFirstCharIndex < 0xF000)
                    os2.usFirstCharIndex = usMinChr;
                os2.usLastCharIndex = usMaxChr;

                if (bNewOS2)
                {
                    if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&os2, SIZEOF_NEWOS2, NEWOS2_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                        return errCode;
                }
                else
                {
                    if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&os2, SIZEOF_OS2, OS2_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                        return errCode;
                }
            }

            return errCode;
        }

        internal static short ModPost(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            ushort usFormat,
            uint* pulNewOutOffset)
        {
            POST post;
            short errCode = NO_ERROR;
            ushort usBytesWritten;
            uint ulOffset;

            if (usFormat == TTFDELTA_DELTA)
            {
                MarkTableForDeletion(pOutputBufferInfo, POST_TAG);
                return errCode;
            }

            if ((errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, POST_TAG, pulNewOutOffset)) != NO_ERROR)
            {
                if (errCode == ERR_FORMAT)
                    return NO_ERROR;
                return errCode;
            }

            if ((ulOffset = GetPost(pOutputBufferInfo, &post)) == 0)
                return ERR_GENERIC;

            if (post.formatType != POST_FORMAT_3)
            {
                post.formatType = POST_FORMAT_3;
                if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&post, SIZEOF_POST, POST_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                    return errCode;

                errCode = UpdateDirEntry(pOutputBufferInfo, POST_TAG, usBytesWritten);
                *pulNewOutOffset = ulOffset + usBytesWritten;
            }

            return errCode;
        }

        internal static short ModName(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            ushort usLanguage,
            ushort usFormat,
            uint* pulNewOutOffset)
        {
            NAMERECORD* pNameRecordArray;
            ushort nameRecordCount;
            short errCode = NO_ERROR;
            bool bKeptMSPlatformRecord = false;
            bool bDeleteStrings = false;
            uint ulBytesWritten = 0;
            TTFACC_FILEBUFFERINFO nameTableBufferInfo;

            if (usFormat == TTFDELTA_DELTA)
            {
                MarkTableForDeletion(pOutputBufferInfo, NAME_TAG);
                return errCode;
            }

            if ((errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, NAME_TAG, pulNewOutOffset)) != NO_ERROR)
                return errCode;

            uint ulNameOffset = TTTableOffset(pOutputBufferInfo, NAME_TAG);
            uint ulNameLength = TTTableLength(pOutputBufferInfo, NAME_TAG);

            if ((errCode = ReadAllocNameRecords(pOutputBufferInfo, &pNameRecordArray, &nameRecordCount, &Mem.Alloc, &Mem.Free)) != NO_ERROR)
                return errCode;

            if (usLanguage != TTFSUB_LANG_KEEP_ALL)
            {
                for (ushort i = 0; i < nameRecordCount; ++i)
                {
                    if (pNameRecordArray[i].platformID == TTFSUB_MS_PLATFORMID)
                    {
                        if (pNameRecordArray[i].languageID == usLanguage)
                        {
                            bKeptMSPlatformRecord = true;
                        }
                        else
                        {
                            pNameRecordArray[i].bDeleteString = 1;
                            bDeleteStrings = true;
                        }
                    }
                }
                if (bDeleteStrings && !bKeptMSPlatformRecord)
                    bDeleteStrings = false;
            }

            InitFileBufferInfo(&nameTableBufferInfo, pOutputBufferInfo->puchBuffer + ulNameOffset, ulNameLength, null);

            errCode = WriteNameRecords(&nameTableBufferInfo, pNameRecordArray, nameRecordCount, bDeleteStrings, true, &ulBytesWritten);
            FreeNameRecords(pNameRecordArray, nameRecordCount, &Mem.Free);

            if (errCode == NO_ERROR)
            {
                *pulNewOutOffset = ulNameOffset + ulBytesWritten;
                UpdateDirEntry(pOutputBufferInfo, NAME_TAG, ulBytesWritten);
            }
            else
            {
                *pulNewOutOffset = ulNameOffset;
                errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, NAME_TAG, pulNewOutOffset);
            }

            return errCode;
        }

        private static short AdjustKernFormat0(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            byte* puchKeepGlyphList,
            ushort usGlyphListCount,
            KERN_SUB_HEADER kernSubHeader,
            uint ulOffset,
            ushort usSubHeaderSize,
            ushort* pusNewLength)
        {
            KERN_FORMAT_0 kernFormat0;
            KERN_PAIR kernPair;
            ushort usBytesRead;
            ushort usBytesWritten;
            short errCode;

            uint ulSourceOffset = ulOffset + usSubHeaderSize;
            if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&kernFormat0, SIZEOF_KERN_FORMAT_0, KERN_FORMAT_0_CONTROL, ulSourceOffset, &usBytesRead)) != NO_ERROR)
                return errCode;

            ushort usKernFormat0Size = usBytesRead;

            if (CMAP_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(kernFormat0.nPairs, GetGenericSize(KERN_PAIR_CONTROL), out uint ulPairsSize) != S_OK)
                    return ERR_GENERIC;
                if ((uint)usKernFormat0Size + ulPairsSize > kernSubHeader.length)
                    return ERR_GENERIC;
            }

            ulSourceOffset += usKernFormat0Size;
            uint ulTargetOffset = ulSourceOffset;

            ushort usUsedPairs = 0;
            for (ushort i = 0; i < kernFormat0.nPairs; i++)
            {
                if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&kernPair, SIZEOF_KERN_PAIR, KERN_PAIR_CONTROL, ulSourceOffset, &usBytesRead)) != NO_ERROR)
                    return errCode;

                if ((kernPair.left < usGlyphListCount && puchKeepGlyphList[kernPair.left] != 0) &&
                    (kernPair.right < usGlyphListCount && puchKeepGlyphList[kernPair.right] != 0))
                {
                    if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&kernPair, SIZEOF_KERN_PAIR, KERN_PAIR_CONTROL, ulTargetOffset, &usBytesWritten)) != NO_ERROR)
                        return errCode;
                    ulTargetOffset += usBytesWritten;
                    usUsedPairs++;
                }

                ulSourceOffset += usBytesRead;
            }

            if (usUsedPairs > 0)
            {
                *pusNewLength = (ushort)(ulTargetOffset - ulOffset);
                kernSubHeader.length = *pusNewLength;
                if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&kernSubHeader, SIZEOF_KERN_SUB_HEADER, KERN_SUB_HEADER_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                    return errCode;

                ushort usSearchRange = (ushort)((0x0001 << TtfUtil.Log2(usUsedPairs)) * GetGenericSize(KERN_PAIR_CONTROL));
                ushort usRangeShift = unchecked((ushort)((usUsedPairs * GetGenericSize(KERN_PAIR_CONTROL)) - usSearchRange));
                kernFormat0.nPairs = usUsedPairs;
                kernFormat0.searchRange = usSearchRange;
                kernFormat0.entrySelector = TtfUtil.Log2(usUsedPairs);
                kernFormat0.rangeShift = usRangeShift;

                if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&kernFormat0, SIZEOF_KERN_FORMAT_0, KERN_FORMAT_0_CONTROL, ulOffset + usBytesWritten, &usBytesWritten)) != NO_ERROR)
                    return errCode;
            }
            else
            {
                *pusNewLength = 0;
            }

            return NO_ERROR;
        }

        internal static short ModKern(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            byte* puchKeepGlyphList,
            ushort usGlyphListCount,
            ushort usFormat,
            uint* pulNewOutOffset)
        {
            KERN_HEADER kernHeader;
            KERN_SUB_HEADER kernSubHeader;
            ushort usSubtableLength;
            ushort usBytesRead;
            short errCode = NO_ERROR;

            if (usFormat == TTFDELTA_DELTA)
            {
                MarkTableForDeletion(pOutputBufferInfo, KERN_TAG);
                return NO_ERROR;
            }

            if ((errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, KERN_TAG, pulNewOutOffset)) != NO_ERROR)
            {
                if (errCode == ERR_FORMAT)
                    return NO_ERROR;
                return errCode;
            }

            if (usFormat == TTFDELTA_SUBSET1)
                return NO_ERROR;

            uint ulOffset = TTTableOffset(pOutputBufferInfo, KERN_TAG);
            if (ulOffset == 0)
                return ERR_GENERIC;

            if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&kernHeader, SIZEOF_KERN_HEADER, KERN_HEADER_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                return errCode;

            if (CMAP_SAFE_CHECKS_ENABLED())
            {
                uint ulKernLength = TTTableLength(pOutputBufferInfo, KERN_TAG);
                if ((uint)kernHeader.nTables * SIZEOF_KERN_SUB_HEADER > ulKernLength)
                    return ERR_GENERIC;
            }

            uint ulSourceOffset = ulOffset + usBytesRead;
            uint ulTargetOffset = ulSourceOffset;

            for (ushort i = 0; i < kernHeader.nTables; i++)
            {
                if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&kernSubHeader, SIZEOF_KERN_SUB_HEADER, KERN_SUB_HEADER_CONTROL, ulSourceOffset, &usBytesRead)) != NO_ERROR)
                    return errCode;

                if ((errCode = CopyBlock(pOutputBufferInfo, ulTargetOffset, ulSourceOffset, kernSubHeader.length)) != NO_ERROR)
                    return errCode;
                ulSourceOffset += kernSubHeader.length;

                if (kernSubHeader.format == 0)
                {
                    if ((errCode = AdjustKernFormat0(pOutputBufferInfo, puchKeepGlyphList, usGlyphListCount, kernSubHeader, ulTargetOffset, usBytesRead, &usSubtableLength)) != NO_ERROR)
                        return errCode;
                    ulTargetOffset += usSubtableLength;
                }
                else
                {
                    ulTargetOffset += kernSubHeader.length;
                }
            }

            if (ulTargetOffset == ulOffset + GetGenericSize(KERN_HEADER_CONTROL))
                MarkTableForDeletion(pOutputBufferInfo, KERN_TAG);
            else
                errCode = UpdateDirEntry(pOutputBufferInfo, KERN_TAG, ulTargetOffset - ulOffset);

            *pulNewOutOffset = ulTargetOffset;
            return errCode;
        }

        internal static short ModHdmx(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            byte* puchKeepGlyphList,
            ushort usGlyphListCount,
            ushort usDttfGlyphIndexCount,
            uint* pulNewOutOffset)
        {
            HDMX hdmx;
            HDMX_DEVICE_REC devRecord;
            byte width;
            short errCode;
            ushort usBytesRead;
            ushort usBytesWritten;

            if ((errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, HDMX_TAG, pulNewOutOffset)) != NO_ERROR)
            {
                if (errCode == ERR_FORMAT)
                    return NO_ERROR;
                return errCode;
            }

            uint ulHdmxOffset = GetHdmx(pOutputBufferInfo, &hdmx);
            if (ulHdmxOffset == 0)
                return ERR_GENERIC;

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                uint ulHdmxTableLength = TTTableLength(pOutputBufferInfo, HDMX_TAG);
                if (ULongMult32(unchecked((uint)hdmx.numDeviceRecords), unchecked((uint)hdmx.sizeDeviceRecord), out uint ulRequiredLength) != S_OK)
                    return ERR_GENERIC;
                if (UIntAdd32(ulRequiredLength, SIZEOF_HDMX, out ulRequiredLength) != S_OK)
                    return ERR_GENERIC;
                if (ulRequiredLength > ulHdmxTableLength)
                    return ERR_GENERIC;
            }

            uint ulOffset = ulHdmxOffset + GetGenericSize(HDMX_CONTROL);

            if (usDttfGlyphIndexCount != 0)
            {
                uint ulInOffset = ulOffset;
                uint ulOutOffset = ulOffset;
                uint ulOutSizeDeviceRecord = RoundToLongWord((uint)(GetGenericSize(HDMX_DEVICE_REC_CONTROL) + (sizeof(byte) * usDttfGlyphIndexCount)));

                for (ushort j = 0; j < hdmx.numDeviceRecords; j++)
                {
                    uint ulInDevOffset = ulInOffset;
                    uint ulOutDevOffset = ulOutOffset;
                    if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&devRecord, SIZEOF_HDMX_DEVICE_REC, HDMX_DEVICE_REC_CONTROL, ulInDevOffset, &usBytesRead)) != NO_ERROR)
                        return errCode;
                    ulInOffset += usBytesRead;
                    ulOutOffset += usBytesRead;
                    byte maxWidth = 0;

                    for (ushort i = 0, k = 0; i < usGlyphListCount && k < usDttfGlyphIndexCount; i++)
                    {
                        if (puchKeepGlyphList[i] != 0)
                        {
                            if ((errCode = ReadByte(pOutputBufferInfo, &width, ulInOffset)) != NO_ERROR)
                                return errCode;
                            if (width > maxWidth)
                                maxWidth = width;
                            if ((errCode = WriteByte(pOutputBufferInfo, width, ulOutOffset)) != NO_ERROR)
                                return errCode;
                            ulOutOffset += sizeof(byte);
                            ++k;
                        }
                        ulInOffset += sizeof(byte);
                    }

                    if ((errCode = ZeroLongWordAlign(pOutputBufferInfo, ulOutOffset, &ulOutOffset)) != NO_ERROR)
                        return errCode;

                    devRecord.maxWidth = maxWidth;
                    if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&devRecord, SIZEOF_HDMX_DEVICE_REC, HDMX_DEVICE_REC_CONTROL, ulOutDevOffset, &usBytesWritten)) != NO_ERROR)
                        return errCode;

                    if (TTF_SAFE_CHECKS_ENABLED())
                    {
                        ulInOffset = unchecked(ulInDevOffset + (uint)hdmx.sizeDeviceRecord);
                        if (ulInOffset < ulInDevOffset)
                            return ERR_GENERIC;
                    }
                    else
                    {
                        ulInOffset = unchecked(ulInDevOffset + (uint)hdmx.sizeDeviceRecord);
                    }

                    ulOutOffset = ulOutDevOffset + ulOutSizeDeviceRecord;
                }

                hdmx.sizeDeviceRecord = unchecked((int)ulOutSizeDeviceRecord);
                if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&hdmx, SIZEOF_HDMX, HDMX_CONTROL, ulHdmxOffset, &usBytesWritten)) != NO_ERROR)
                    return errCode;
                if ((errCode = UpdateDirEntry(pOutputBufferInfo, HDMX_TAG, ulOutOffset - ulHdmxOffset)) != NO_ERROR)
                    return errCode;
                *pulNewOutOffset = ulOutOffset;
            }
            else
            {
                for (ushort j = 0; j < hdmx.numDeviceRecords; j++)
                {
                    uint ulDevOffset = ulOffset;
                    if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&devRecord, SIZEOF_HDMX_DEVICE_REC, HDMX_DEVICE_REC_CONTROL, ulDevOffset, &usBytesRead)) != NO_ERROR)
                        return errCode;
                    ulOffset += usBytesRead;
                    byte maxWidth = 0;

                    for (ushort i = 0; i < usGlyphListCount; i++)
                    {
                        if (puchKeepGlyphList[i] != 0)
                        {
                            if ((errCode = ReadByte(pOutputBufferInfo, &width, ulOffset)) != NO_ERROR)
                                return errCode;
                            if (width > maxWidth)
                                maxWidth = width;
                        }
                        else
                        {
                            if ((errCode = WriteByte(pOutputBufferInfo, 0, ulOffset)) != NO_ERROR)
                                return errCode;
                        }
                        ulOffset += sizeof(byte);
                    }

                    if (devRecord.maxWidth != maxWidth)
                    {
                        devRecord.maxWidth = maxWidth;
                        if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&devRecord, SIZEOF_HDMX_DEVICE_REC, HDMX_DEVICE_REC_CONTROL, ulDevOffset, &usBytesWritten)) != NO_ERROR)
                            return errCode;
                    }

                    if (TTF_SAFE_CHECKS_ENABLED())
                    {
                        ulOffset = unchecked(ulDevOffset + (uint)hdmx.sizeDeviceRecord);
                        if (ulOffset < ulDevOffset)
                            return ERR_GENERIC;
                    }
                    else
                    {
                        ulOffset = unchecked(ulDevOffset + (uint)hdmx.sizeDeviceRecord);
                    }
                }

                *pulNewOutOffset = ulOffset;
            }

            return NO_ERROR;
        }

        internal static short ModLTSH(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            byte* puchKeepGlyphList,
            ushort usGlyphListCount,
            ushort usDttfGlyphIndexCount,
            uint* pulNewOutOffset)
        {
            LTSH ltsh;
            short errCode;
            byte uchValue;
            ushort usBytesWritten;

            if ((errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, LTSH_TAG, pulNewOutOffset)) != NO_ERROR)
            {
                if (errCode == ERR_FORMAT)
                    return NO_ERROR;
                return errCode;
            }

            uint ulLtshOffset = GetLTSH(pOutputBufferInfo, &ltsh);
            if (ulLtshOffset == 0)
                return ERR_GENERIC;

            if (CMAP_SAFE_CHECKS_ENABLED())
            {
                uint ulLtshLength = TTTableLength(pOutputBufferInfo, LTSH_TAG);
                ushort ltshHeaderSize = GetGenericSize(LTSH_CONTROL);
                if (UIntAdd32(ltsh.numGlyphs, ltshHeaderSize, out uint ulRequiredOffset) != S_OK ||
                    ulRequiredOffset > ulLtshLength)
                {
                    ltsh.numGlyphs = (ushort)(ulLtshLength > ltshHeaderSize ? ulLtshLength - ltshHeaderSize : 0);
                }
            }

            uint ulOutOffset;
            if (usDttfGlyphIndexCount != 0)
            {
                ulOutOffset = ulLtshOffset + GetGenericSize(LTSH_CONTROL);
                uint ulInOffset = ulOutOffset;
                ushort glyphCount = Math.Min(ltsh.numGlyphs, usGlyphListCount);

                for (ushort i = 0, j = 0; i < glyphCount && j < usDttfGlyphIndexCount; i++)
                {
                    if (puchKeepGlyphList[i] != 0)
                    {
                        if ((errCode = ReadByte(pOutputBufferInfo, &uchValue, ulInOffset)) != NO_ERROR)
                            return errCode;
                        if ((errCode = WriteByte(pOutputBufferInfo, uchValue, ulOutOffset)) != NO_ERROR)
                            return errCode;
                        ulOutOffset += sizeof(byte);
                        ++j;
                    }
                    ulInOffset += sizeof(byte);
                }

                ltsh.numGlyphs = usDttfGlyphIndexCount;
                if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&ltsh, SIZEOF_LTSH, LTSH_CONTROL, ulLtshOffset, &usBytesWritten)) != NO_ERROR)
                    return errCode;
                if ((errCode = UpdateDirEntry(pOutputBufferInfo, LTSH_TAG, ulOutOffset - ulLtshOffset)) != NO_ERROR)
                    return errCode;
            }
            else
            {
                ulOutOffset = ulLtshOffset + GetGenericSize(LTSH_CONTROL);
                ushort glyphCount = Math.Min(ltsh.numGlyphs, usGlyphListCount);

                for (ushort i = 0; i < glyphCount; i++)
                {
                    if (puchKeepGlyphList[i] == 0)
                    {
                        if ((errCode = WriteByte(pOutputBufferInfo, 0, ulOutOffset)) != NO_ERROR)
                            return errCode;
                    }
                    ulOutOffset += sizeof(byte);
                }
            }

            *pulNewOutOffset = ulOutOffset;
            return NO_ERROR;
        }

        private static ushort GCD(ushort u, ushort v)
        {
            while (v != 0)
            {
                ushort r = (ushort)(u % v);
                u = v;
                v = r;
            }
            return u;
        }

        private static void ReduceRatio(ref ushort x, ref ushort y)
        {
            ushort gcd = GCD(x, y);
            if (gcd > 0)
            {
                x = (ushort)(x / gcd);
                y = (ushort)(y / gcd);
            }
        }

        private static short InitGroupOffsetArray(GROUPOFFSETRECORDKEEPER* pKeeper, ushort usRecordCount)
        {
            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(usRecordCount, (uint)sizeof(GroupOffsetRecord), out uint ulAllocSize) != S_OK)
                    return ERR_MEM;
                pKeeper->pGroupOffsetArray = (GroupOffsetRecord*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                pKeeper->pGroupOffsetArray = (GroupOffsetRecord*)Mem.Alloc((nuint)(usRecordCount * sizeof(GroupOffsetRecord)));
            }

            if (pKeeper->pGroupOffsetArray == null)
                return ERR_MEM;

            pKeeper->usGroupOffsetArrayLen = usRecordCount;
            pKeeper->usNextArrayIndex = 0;
            return NO_ERROR;
        }

        private static void FreeGroupOffsetArray(GROUPOFFSETRECORDKEEPER* pKeeper)
        {
            Mem.Free(pKeeper->pGroupOffsetArray);
            pKeeper->pGroupOffsetArray = null;
            pKeeper->usGroupOffsetArrayLen = 0;
            pKeeper->usNextArrayIndex = 0;
        }

        private static short RecordGroupOffset(
            GROUPOFFSETRECORDKEEPER* pKeeper,
            ushort usOldGroupOffset,
            ushort usNewGroupOffset)
        {
            if (pKeeper->usNextArrayIndex >= pKeeper->usGroupOffsetArrayLen)
                return ERR_FORMAT;

            pKeeper->pGroupOffsetArray[pKeeper->usNextArrayIndex].usOldGroupOffset = usOldGroupOffset;
            pKeeper->pGroupOffsetArray[pKeeper->usNextArrayIndex].usNewGroupOffset = usNewGroupOffset;
            ++pKeeper->usNextArrayIndex;
            return NO_ERROR;
        }

        private static ushort LookupGroupOffset(GROUPOFFSETRECORDKEEPER* pKeeper, ushort usOldGroupOffset)
        {
            for (ushort i = 0; i < pKeeper->usNextArrayIndex; ++i)
            {
                if (usOldGroupOffset == pKeeper->pGroupOffsetArray[i].usOldGroupOffset)
                    return pKeeper->pGroupOffsetArray[i].usNewGroupOffset;
            }
            return 0;
        }

        internal static short ModVDMX(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            ushort usFormat,
            uint* pulNewOutOffset)
        {
            VDMX vdmx;
            uint ulDestOffset;
            uint ulCurrGroupDestOffset = 0;
            ushort usBytesRead;
            ushort usBytesWritten;
            uint ulBytesRead;
            short errCode = NO_ERROR;
            VDMXRatio* srcRatioArray = null;
            sbyte* keepSrcRatioArray = null;
            VDMXGroup groupHeader;
            byte* pGroupBuffer = null;
            ushort usGroupCount = 0;
            ushort usKeepRatioCount = 0;
            GROUPOFFSETRECORDKEEPER keeper = default;

            if (usFormat == TTFDELTA_DELTA)
            {
                MarkTableForDeletion(pOutputBufferInfo, VDMX_TAG);
                return errCode;
            }

            uint ulSrcOffset = TTTableOffset(pInputBufferInfo, VDMX_TAG);
            if (ulSrcOffset == 0)
                return NO_ERROR;

            uint ulSrcLength = TTTableLength(pInputBufferInfo, VDMX_TAG);
            if (ulSrcLength == 0)
            {
                MarkTableForDeletion(pOutputBufferInfo, VDMX_TAG);
                return NO_ERROR;
            }

            if ((errCode = ZeroLongWordAlign(pOutputBufferInfo, *pulNewOutOffset, &ulDestOffset)) != NO_ERROR)
                return errCode;

            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&vdmx, SIZEOF_VDMX, VDMX_CONTROL, ulSrcOffset, &usBytesRead)) != NO_ERROR)
                return errCode;

            if (vdmx.numRatios == 0)
            {
                MarkTableForDeletion(pOutputBufferInfo, VDMX_TAG);
                return NO_ERROR;
            }

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(vdmx.numRatios, (uint)(GetGenericSize(VDMXRATIO_CONTROL) + sizeof(ushort)), out uint ulRecordsLength) != S_OK)
                    return ERR_INVALID_VDMX;
                if (UIntAdd32(ulRecordsLength, usBytesRead, out uint ulRequiredLength) != S_OK)
                    return ERR_INVALID_VDMX;
                if (ulRequiredLength > ulSrcLength)
                    return ERR_INVALID_VDMX;
            }

            uint ulSrcOffsetRatios = ulSrcOffset + usBytesRead;
            uint ulSrcOffsetOffsets = ulSrcOffsetRatios + (uint)(GetGenericSize(VDMXRATIO_CONTROL) * vdmx.numRatios);
            uint ulSrcOffsetGroups = ulSrcOffsetOffsets + (uint)(sizeof(ushort) * vdmx.numRatios);

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(vdmx.numRatios, (uint)sizeof(VDMXRatio), out uint ulAllocSize) != S_OK)
                    return ERR_MEM;
                srcRatioArray = (VDMXRatio*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                srcRatioArray = (VDMXRatio*)Mem.Alloc((nuint)(vdmx.numRatios * sizeof(VDMXRatio)));
            }

            if (srcRatioArray == null)
            {
                errCode = ERR_MEM;
            }
            else
            {
                keepSrcRatioArray = (sbyte*)Mem.Alloc((nuint)(vdmx.numRatios * sizeof(sbyte)));
                if (keepSrcRatioArray == null)
                {
                    errCode = ERR_MEM;
                }
                else
                {
                    errCode = ReadGenericRepeat(
                        pInputBufferInfo,
                        (byte*)srcRatioArray,
                        VDMXRATIO_CONTROL,
                        ulSrcOffsetRatios,
                        &ulBytesRead,
                        vdmx.numRatios,
                        SIZEOF_VDMXRATIO);
                }
            }

            while (errCode == NO_ERROR)
            {
                bool found1to1 = false;
                for (ushort i = 0; i < vdmx.numRatios; ++i)
                {
                    keepSrcRatioArray[i] = 1;
                    ushort xRatio = srcRatioArray[i].xRatio;
                    ushort yRatio = srcRatioArray[i].yStartRatio;
                    ReduceRatio(ref xRatio, ref yRatio);
                    if (xRatio == yRatio)
                    {
                        if (srcRatioArray[i].xRatio == 0)
                        {
                            if (!found1to1)
                                ++usKeepRatioCount;
                            break;
                        }
                        if (found1to1)
                        {
                            keepSrcRatioArray[i] = 0;
                        }
                        else
                        {
                            found1to1 = true;
                            ++usKeepRatioCount;
                        }
                    }
                    else if (xRatio == EGA_X_RATIO && yRatio == EGA_Y_RATIO)
                    {
                        keepSrcRatioArray[i] = 0;
                    }
                    else
                    {
                        ++usKeepRatioCount;
                    }
                }

                if (usKeepRatioCount == 0 || usKeepRatioCount == vdmx.numRatios)
                {
                    Mem.Free(srcRatioArray);
                    Mem.Free(keepSrcRatioArray);
                    return CopyTableOver(pOutputBufferInfo, pInputBufferInfo, VDMX_TAG, pulNewOutOffset);
                }

                uint ulDestOffsetRatios = ulDestOffset + usBytesRead;
                uint ulDestOffsetOffsets = ulDestOffsetRatios + (uint)(GetGenericSize(VDMXRATIO_CONTROL) * usKeepRatioCount);
                uint ulDestOffsetGroups = ulDestOffsetOffsets + (uint)(sizeof(ushort) * usKeepRatioCount);
                ushort usRatioSize = GetGenericSize(VDMXRATIO_CONTROL);
                ulCurrGroupDestOffset = ulDestOffsetGroups - ulDestOffset;

                if ((errCode = InitGroupOffsetArray(&keeper, usKeepRatioCount)) != NO_ERROR)
                    break;

                uint ulGroupBufferLength = ulSrcLength - (ulSrcOffsetGroups - ulSrcOffset);
                pGroupBuffer = (byte*)Mem.Alloc(ulGroupBufferLength);
                if (pGroupBuffer == null)
                {
                    errCode = ERR_MEM;
                    break;
                }

                for (ushort usSrcRatioIndex = 0, usDestRatioIndex = 0;
                    usSrcRatioIndex < vdmx.numRatios && usDestRatioIndex < usKeepRatioCount;
                    ++usSrcRatioIndex)
                {
                    if (keepSrcRatioArray[usSrcRatioIndex] == 1)
                    {
                        if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&srcRatioArray[usSrcRatioIndex], SIZEOF_VDMXRATIO, VDMXRATIO_CONTROL, ulDestOffsetRatios + (uint)(usDestRatioIndex * usRatioSize), &usBytesWritten)) != NO_ERROR)
                            break;

                        ushort usCurrGroupSrcOffset;
                        if ((errCode = ReadWord(pInputBufferInfo, &usCurrGroupSrcOffset, ulSrcOffsetOffsets + (uint)(usSrcRatioIndex * sizeof(ushort)))) != NO_ERROR)
                            break;

                        ushort usGroupDestOffset = LookupGroupOffset(&keeper, usCurrGroupSrcOffset);
                        if (usGroupDestOffset == 0)
                        {
                            if (ulCurrGroupDestOffset > ushort.MaxValue)
                            {
                                errCode = ERR_INVALID_VDMX;
                                break;
                            }

                            ushort usCurrGroupDestOffset = (ushort)ulCurrGroupDestOffset;
                            if ((errCode = RecordGroupOffset(&keeper, usCurrGroupSrcOffset, usCurrGroupDestOffset)) != NO_ERROR)
                                break;

                            usGroupDestOffset = usCurrGroupDestOffset;
                            if ((errCode = ReadGeneric(pInputBufferInfo, (byte*)&groupHeader, SIZEOF_VDMXGROUP, VDMXGROUP_CONTROL, ulSrcOffset + usCurrGroupSrcOffset, &usBytesRead)) != NO_ERROR)
                                break;

                            uint ulGroupLength;
                            if (TTF_SAFE_CHECKS_ENABLED())
                            {
                                ulGroupLength = unchecked(usBytesRead + ((uint)groupHeader.recs * GetGenericSize(VDMXVTABLE_CONTROL)));
                                if (ulGroupLength < usBytesRead)
                                {
                                    errCode = ERR_INVALID_VDMX;
                                    break;
                                }
                            }
                            else
                            {
                                ulGroupLength = unchecked((uint)(usBytesRead + (groupHeader.recs * GetGenericSize(VDMXVTABLE_CONTROL))));
                            }

                            if (ulGroupLength > ulGroupBufferLength)
                            {
                                errCode = ERR_INVALID_VDMX;
                                break;
                            }

                            if ((errCode = ReadBytes(pInputBufferInfo, pGroupBuffer, ulSrcOffset + usCurrGroupSrcOffset, ulGroupLength)) != NO_ERROR)
                                break;

                            if ((errCode = WriteBytes(pOutputBufferInfo, pGroupBuffer, ulDestOffset + usCurrGroupDestOffset, ulGroupLength)) != NO_ERROR)
                                break;

                            ++usGroupCount;
                            ulCurrGroupDestOffset = usCurrGroupDestOffset + ulGroupLength;
                        }

                        if ((errCode = WriteWord(pOutputBufferInfo, usGroupDestOffset, ulDestOffsetOffsets + (uint)(usDestRatioIndex * sizeof(ushort)))) != NO_ERROR)
                            break;

                        ++usDestRatioIndex;
                    }
                }

                break;
            }

            if (errCode == NO_ERROR)
            {
                vdmx.numRatios = usKeepRatioCount;
                vdmx.numRecs = usGroupCount;
                errCode = WriteGeneric(pOutputBufferInfo, (byte*)&vdmx, SIZEOF_VDMX, VDMX_CONTROL, ulDestOffset, &usBytesWritten);
            }

            if (errCode == NO_ERROR)
            {
                uint ulDestLength = ulCurrGroupDestOffset;
                errCode = UpdateDirEntryAll(pOutputBufferInfo, VDMX_TAG, ulDestLength, ulDestOffset);
                *pulNewOutOffset = ulDestOffset + ulDestLength;
            }

            FreeGroupOffsetArray(&keeper);
            Mem.Free(pGroupBuffer);
            Mem.Free(keepSrcRatioArray);
            Mem.Free(srcRatioArray);
            return errCode;
        }
    }
}
