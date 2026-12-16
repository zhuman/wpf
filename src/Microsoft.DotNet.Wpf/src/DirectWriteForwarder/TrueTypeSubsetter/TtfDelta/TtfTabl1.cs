// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers.Binary;
using static MS.Internal.TtfDelta.TtfAcc;
using static MS.Internal.TtfDelta.TtfConst;
using static MS.Internal.TtfDelta.TtfControlTables;
using static MS.Internal.TtfDelta.TtfError;
using static MS.Internal.TtfDelta.TtfSafeChecks;

namespace MS.Internal.TtfDelta
{
    internal static unsafe class TtfTabl1
    {
        private const ushort HEAD_INDEX = 0;
        private const ushort HHEA_INDEX = 1;
        private const ushort VHEA_INDEX = 2;
        private const ushort MAXP_INDEX = 3;
        private const ushort POST_INDEX = 4;
        private const ushort OS2_INDEX = 5;
        private const ushort NEWOS2_INDEX = 6;
        private const ushort VERSION2OS2_INDEX = 7;
        private const ushort HDMX_INDEX = 8;
        private const ushort LTSH_INDEX = 9;
        private const ushort TAG_INDEX_COUNT = 10;

        private readonly struct ControlTableEntry
        {
            public readonly byte[] Tag;
            public readonly ushort StructSize;
            public readonly byte[] Control;

            public ControlTableEntry(byte[] tag, ushort structSize, byte[] control)
            {
                Tag = tag;
                StructSize = structSize;
                Control = control;
            }
        }

        private static readonly ControlTableEntry[] s_controlTable =
        [
            new("head"u8.ToArray(), SIZEOF_HEAD, HEAD_CONTROL),
            new("hhea"u8.ToArray(), SIZEOF_HHEA, HHEA_CONTROL),
            new("vhea"u8.ToArray(), SIZEOF_VHEA, VHEA_CONTROL),
            new("maxp"u8.ToArray(), SIZEOF_MAXP, MAXP_CONTROL),
            new("post"u8.ToArray(), SIZEOF_POST, POST_CONTROL),
            new("OS/2"u8.ToArray(), SIZEOF_OS2, OS2_CONTROL),
            new("OS/2"u8.ToArray(), SIZEOF_NEWOS2, NEWOS2_CONTROL),
            new("OS/2"u8.ToArray(), SIZEOF_VERSION2OS2, VERSION2OS2_CONTROL),
            new("hdmx"u8.ToArray(), SIZEOF_HDMX, HDMX_CONTROL),
            new("LTSH"u8.ToArray(), SIZEOF_LTSH, LTSH_CONTROL),
        ];

        internal static void ConvertLongTagToString(uint ulTag, Span<byte> szTag)
        {
            BinaryPrimitives.WriteUInt32BigEndian(szTag, ulTag);
            if (szTag.Length > 4)
            {
                szTag[4] = 0;
            }
        }

        internal static void ConvertStringTagToLong(ReadOnlySpan<byte> szTag, uint* pulTag)
        {
            *pulTag = BinaryPrimitives.ReadUInt32BigEndian(szTag);
        }

        internal static uint TTDirectoryEntryOffset(TTFACC_FILEBUFFERINFO* pInputBufferInfo, ReadOnlySpan<byte> szTagName)
        {
            OFFSET_TABLE offsetTable;
            DIRECTORY directory;
            uint ulCurrOffset = pInputBufferInfo->ulOffsetTableOffset;
            ushort usBytesRead;
            bool bFound = false;
            uint ulRawTag = BinaryPrimitives.ReadUInt32LittleEndian(szTagName);

            if (ReadGeneric(pInputBufferInfo, (byte*)&offsetTable, SIZEOF_OFFSET_TABLE, OFFSET_TABLE_CONTROL, ulCurrOffset, &usBytesRead) != NO_ERROR)
                return DIRECTORY_ENTRY_OFFSET_ERR;
            ulCurrOffset += usBytesRead;

            for (ushort i = 0; i < offsetTable.numTables; ++i)
            {
                if (ReadGeneric(pInputBufferInfo, (byte*)&directory, SIZEOF_DIRECTORY, DIRECTORY_NO_XLATE_CONTROL, ulCurrOffset, &usBytesRead) != NO_ERROR)
                    return DIRECTORY_ENTRY_OFFSET_ERR;
                bFound = (ulRawTag == directory.tag);
                if (bFound)
                    break;
                ulCurrOffset += usBytesRead;
            }

            if (!bFound)
                return DIRECTORY_ERROR;
            return ulCurrOffset;
        }

        internal static uint GetTTDirectory(TTFACC_FILEBUFFERINFO* pInputBufferInfo, ReadOnlySpan<byte> szTagName, DIRECTORY* pDirectory)
        {
            uint ulOffset = TTDirectoryEntryOffset(pInputBufferInfo, szTagName);
            if (ulOffset == DIRECTORY_ERROR || ulOffset == DIRECTORY_ENTRY_OFFSET_ERR)
                return DIRECTORY_ERROR;

            ushort usBytesRead;
            if (ReadGeneric(pInputBufferInfo, (byte*)pDirectory, SIZEOF_DIRECTORY, DIRECTORY_CONTROL, ulOffset, &usBytesRead) != NO_ERROR)
                return DIRECTORY_ERROR;

            return ulOffset;
        }

        internal static uint TTTableLength(TTFACC_FILEBUFFERINFO* pInputBufferInfo, ReadOnlySpan<byte> szTagName)
        {
            DIRECTORY directory;
            if (GetTTDirectory(pInputBufferInfo, szTagName, &directory) != DIRECTORY_ERROR)
                return directory.length;
            return DIRECTORY_ERROR;
        }

        internal static uint TTTableOffset(TTFACC_FILEBUFFERINFO* pInputBufferInfo, ReadOnlySpan<byte> szTagName)
        {
            DIRECTORY directory;
            if (GetTTDirectory(pInputBufferInfo, szTagName, &directory) != DIRECTORY_ERROR)
                return directory.offset;
            return DIRECTORY_ERROR;
        }

        internal static uint TTTableChecksum(TTFACC_FILEBUFFERINFO* pInputBufferInfo, ReadOnlySpan<byte> szTagName, uint* pulChecksum)
        {
            *pulChecksum = 0;
            uint ulOffset = TTTableOffset(pInputBufferInfo, szTagName);
            if (ulOffset == DIRECTORY_ERROR)
                return DIRECTORY_ERROR;
            uint ulLength = TTTableLength(pInputBufferInfo, szTagName);
            if (ulLength == DIRECTORY_ERROR)
                return DIRECTORY_ERROR;

            uint ulCount = unchecked(ulLength + 3u) / 4u;
            for (uint ul = 0; ul < ulCount; ul++)
            {
                uint ulWord;
                if (TTF_SAFE_CHECKS_ENABLED())
                {
                    uint ulReadOffset = unchecked(ulOffset + ul * sizeof(uint));
                    if (ulReadOffset < ulOffset)
                        break;
                    if (ReadLong(pInputBufferInfo, &ulWord, ulReadOffset) != NO_ERROR)
                        break;
                }
                else
                {
                    if (ReadLong(pInputBufferInfo, &ulWord, unchecked(ulOffset + ul * sizeof(uint))) != NO_ERROR)
                        break;
                }

                *pulChecksum = unchecked(*pulChecksum + ulWord);
            }

            return ulOffset;
        }

        internal static short UpdateChecksum(TTFACC_FILEBUFFERINFO* pInputBufferInfo, ReadOnlySpan<byte> szDirTag)
        {
            DIRECTORY directory;
            uint ulOffset = GetTTDirectory(pInputBufferInfo, szDirTag, &directory);
            if (ulOffset == DIRECTORY_ERROR)
                return NO_ERROR;

            short errCode = CalcChecksum(pInputBufferInfo, directory.offset, directory.length, &directory.checkSum);
            if (errCode != NO_ERROR)
                return errCode;

            ushort usBytesMoved;
            errCode = WriteGeneric(pInputBufferInfo, (byte*)&directory, SIZEOF_DIRECTORY, DIRECTORY_CONTROL, ulOffset, &usBytesMoved);
            return errCode;
        }

        internal static short UpdateDirEntry(TTFACC_FILEBUFFERINFO* pInputBufferInfo, ReadOnlySpan<byte> szDirTag, uint ulNewLength)
        {
            DIRECTORY directory;
            uint ulOffset = GetTTDirectory(pInputBufferInfo, szDirTag, &directory);
            if (ulOffset == DIRECTORY_ERROR)
                return NO_ERROR;

            directory.length = ulNewLength;
            short errCode = (short)ZeroLongWordGap(pInputBufferInfo, directory.offset, directory.length, null);
            if (errCode != NO_ERROR)
                return errCode;

            errCode = CalcChecksum(pInputBufferInfo, directory.offset, directory.length, &directory.checkSum);
            if (errCode != NO_ERROR)
                return errCode;

            ushort usBytesMoved;
            errCode = WriteGeneric(pInputBufferInfo, (byte*)&directory, SIZEOF_DIRECTORY, DIRECTORY_CONTROL, ulOffset, &usBytesMoved);
            return errCode;
        }

        internal static short UpdateDirEntryAll(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ReadOnlySpan<byte> szDirTag,
            uint ulNewLength,
            uint ulNewOffset)
        {
            DIRECTORY directory;
            uint ulOffset = GetTTDirectory(pInputBufferInfo, szDirTag, &directory);

            directory.length = ulNewLength;
            short errCode = (short)ZeroLongWordAlign(pInputBufferInfo, ulNewOffset, &directory.offset);
            if (errCode != NO_ERROR)
                return errCode;

            errCode = CalcChecksum(pInputBufferInfo, directory.offset, directory.length, &directory.checkSum);
            if (errCode != NO_ERROR)
                return errCode;

            ushort usBytesMoved;
            errCode = WriteGeneric(pInputBufferInfo, (byte*)&directory, SIZEOF_DIRECTORY, DIRECTORY_CONTROL, ulOffset, &usBytesMoved);
            return errCode;
        }

        private static uint GetGeneric(TTFACC_FILEBUFFERINFO* pInputBufferInfo, byte* puchBuffer, ushort usTagIndex)
        {
            if (usTagIndex >= TAG_INDEX_COUNT)
                return 0;
            ref readonly ControlTableEntry entry = ref s_controlTable[usTagIndex];
            uint ulOffset = TTTableOffset(pInputBufferInfo, entry.Tag);
            if (ulOffset == DIRECTORY_ERROR)
                return 0;
            ushort usBytesRead;
            if (ReadGeneric(pInputBufferInfo, puchBuffer, entry.StructSize, entry.Control, ulOffset, &usBytesRead) != NO_ERROR)
                return 0;
            return ulOffset;
        }

        internal static uint GetHHea(TTFACC_FILEBUFFERINFO* pInputBufferInfo, HHEA* pHorizHead)
            => GetGeneric(pInputBufferInfo, (byte*)pHorizHead, HHEA_INDEX);

        internal static uint GetVHea(TTFACC_FILEBUFFERINFO* pInputBufferInfo, VHEA* pVertHead)
            => GetGeneric(pInputBufferInfo, (byte*)pVertHead, VHEA_INDEX);

        internal static uint GetHead(TTFACC_FILEBUFFERINFO* pInputBufferInfo, HEAD* pHead)
            => GetGeneric(pInputBufferInfo, (byte*)pHead, HEAD_INDEX);

        internal static uint GetOS2(TTFACC_FILEBUFFERINFO* pInputBufferInfo, OS2* pOs2)
            => GetGeneric(pInputBufferInfo, (byte*)pOs2, OS2_INDEX);

        internal static uint GetNEWOS2(TTFACC_FILEBUFFERINFO* pInputBufferInfo, NEWOS2* pNewOs2)
            => GetGeneric(pInputBufferInfo, (byte*)pNewOs2, NEWOS2_INDEX);

        internal static uint GetVERSION2OS2(TTFACC_FILEBUFFERINFO* pInputBufferInfo, VERSION2OS2* pVersion2Os2)
            => GetGeneric(pInputBufferInfo, (byte*)pVersion2Os2, VERSION2OS2_INDEX);

        internal static uint GetSmartOS2(TTFACC_FILEBUFFERINFO* pInputBufferInfo, NEWOS2* pOs2, out bool pbNewOS2)
        {
            uint ulOffset = 0;
            pbNewOS2 = false;
            uint ulLength = TTTableLength(pInputBufferInfo, OS2_TAG);
            if (ulLength > 0)
            {
                if (ulLength == GetGenericSize(OS2_CONTROL))
                {
                    pbNewOS2 = false;
                    ulOffset = GetOS2(pInputBufferInfo, (OS2*)pOs2);
                }
                else if (ulLength >= GetGenericSize(NEWOS2_CONTROL))
                {
                    pbNewOS2 = true;
                    ulOffset = GetNEWOS2(pInputBufferInfo, pOs2);
                }
            }

            return ulOffset;
        }

        internal static uint GetSmarterOS2(TTFACC_FILEBUFFERINFO* pInputBufferInfo, VERSION2OS2* pOs2)
        {
            uint ulOffset = 0;
            uint ulLength = TTTableLength(pInputBufferInfo, OS2_TAG);
            if (ulLength > 0)
            {
                if (ulLength == GetGenericSize(OS2_CONTROL))
                    ulOffset = GetOS2(pInputBufferInfo, (OS2*)pOs2);
                else if (ulLength == GetGenericSize(NEWOS2_CONTROL))
                    ulOffset = GetNEWOS2(pInputBufferInfo, (NEWOS2*)pOs2);
                else if (ulLength >= GetGenericSize(VERSION2OS2_CONTROL))
                    ulOffset = GetVERSION2OS2(pInputBufferInfo, pOs2);
            }

            return ulOffset;
        }

        internal static uint GetMaxp(TTFACC_FILEBUFFERINFO* pInputBufferInfo, MAXP* pMaxp)
            => GetGeneric(pInputBufferInfo, (byte*)pMaxp, MAXP_INDEX);

        internal static uint GetPost(TTFACC_FILEBUFFERINFO* pInputBufferInfo, POST* pPost)
            => GetGeneric(pInputBufferInfo, (byte*)pPost, POST_INDEX);

        internal static uint GetHdmx(TTFACC_FILEBUFFERINFO* pInputBufferInfo, HDMX* pHdmx)
            => GetGeneric(pInputBufferInfo, (byte*)pHdmx, HDMX_INDEX);

        internal static uint GetLTSH(TTFACC_FILEBUFFERINFO* pInputBufferInfo, LTSH* pLtsh)
            => GetGeneric(pInputBufferInfo, (byte*)pLtsh, LTSH_INDEX);

        internal static ushort GetUnitsPerEm(TTFACC_FILEBUFFERINFO* pInputBufferInfo)
        {
            HEAD head = default;
            if (GetHead(pInputBufferInfo, &head) == 0)
                return 0;
            return head.unitsPerEm;
        }

        internal static ushort GetNumGlyphs(TTFACC_FILEBUFFERINFO* pInputBufferInfo)
        {
            MAXP maxp = default;
            if (GetMaxp(pInputBufferInfo, &maxp) == 0)
                return 0;
            return maxp.numGlyphs;
        }

        internal static void SetFileChecksum(TTFACC_FILEBUFFERINFO* pOutputBufferInfo, uint ulLength)
        {
            uint ulHeadOffset = TTTableOffset(pOutputBufferInfo, HEAD_TAG);
            if (ulHeadOffset == 0)
                return;

            HEAD head;
            ushort usBytesMoved;
            if (ReadGeneric(pOutputBufferInfo, (byte*)&head, SIZEOF_HEAD, HEAD_CONTROL, ulHeadOffset, &usBytesMoved) != NO_ERROR)
                return;

            head.checkSumAdjustment = 0;
            if (WriteGeneric(pOutputBufferInfo, (byte*)&head, SIZEOF_HEAD, HEAD_CONTROL, ulHeadOffset, &usBytesMoved) != NO_ERROR)
                return;

            uint ulCheckSum;
            if (CalcFileChecksum(pOutputBufferInfo, ulLength, &ulCheckSum) != NO_ERROR)
                return;

            head.checkSumAdjustment = unchecked(0xb1b0afbau - ulCheckSum);
            WriteGeneric(pOutputBufferInfo, (byte*)&head, SIZEOF_HEAD, HEAD_CONTROL, ulHeadOffset, &usBytesMoved);
        }

        internal static short CopyBlock(TTFACC_FILEBUFFERINFO* pInputBufferInfo, uint ulTarget, uint ulSource, uint ulSize)
        {
            if (ulTarget == ulSource || ulSize == 0)
                return NO_ERROR;

            short errCode = CheckInOffset(pInputBufferInfo, ulSource, ulSize);
            if (errCode != NO_ERROR)
                return errCode;

            errCode = CheckOutOffset(pInputBufferInfo, ulTarget, ulSize);
            if (errCode != NO_ERROR)
                return errCode;

            Buffer.MemoryCopy(pInputBufferInfo->puchBuffer + ulSource, pInputBufferInfo->puchBuffer + ulTarget, ulSize, ulSize);
            return NO_ERROR;
        }

        internal static short CopyBlockOver(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            uint ulTarget,
            uint ulSource,
            uint ulSize)
        {
            if ((pOutputBufferInfo->puchBuffer + ulTarget == pInputBufferInfo->puchBuffer + ulSource) || ulSize == 0)
                return NO_ERROR;

            short errCode = CheckInOffset(pInputBufferInfo, ulSource, ulSize);
            if (errCode != NO_ERROR)
                return errCode;

            errCode = CheckOutOffset(pOutputBufferInfo, ulTarget, ulSize);
            if (errCode != NO_ERROR)
                return errCode;

            Buffer.MemoryCopy(pInputBufferInfo->puchBuffer + ulSource, pOutputBufferInfo->puchBuffer + ulTarget, ulSize, ulSize);
            return NO_ERROR;
        }

        internal static short CopyTableOver(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            ReadOnlySpan<byte> tag,
            uint* pulNewOutOffset)
        {
            DIRECTORY directory;
            uint ulOutDirectoryOffset = GetTTDirectory(pOutputBufferInfo, tag, &directory);
            if (ulOutDirectoryOffset == DIRECTORY_ERROR)
                return ERR_FORMAT;

            uint ulOffset = TTTableOffset(pInputBufferInfo, tag);
            uint ulLength = TTTableLength(pInputBufferInfo, tag);
            if (ulOffset == DIRECTORY_ERROR)
                return ERR_FORMAT;

            uint ulDestOffset;
            short errCode = (short)ZeroLongWordAlign(pOutputBufferInfo, *pulNewOutOffset, &ulDestOffset);
            if (errCode != NO_ERROR)
                return errCode;

            directory.offset = ulDestOffset;
            directory.length = ulLength;

            if (ulLength > 0)
            {
                if ((errCode = CheckInOffset(pInputBufferInfo, ulOffset, ulLength)) != NO_ERROR)
                    return errCode;
                if ((errCode = CheckOutOffset(pOutputBufferInfo, ulDestOffset, ulLength)) != NO_ERROR)
                    return errCode;
                errCode = ReadBytes(pInputBufferInfo, pOutputBufferInfo->puchBuffer + ulDestOffset, ulOffset, ulLength);
            }

            if (errCode == NO_ERROR)
            {
                ushort usBytesWritten;
                if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&directory, SIZEOF_DIRECTORY, DIRECTORY_CONTROL, ulOutDirectoryOffset, &usBytesWritten)) == NO_ERROR)
                {
                    *pulNewOutOffset = ulDestOffset + ulLength;
                }
            }

            return errCode;
        }

        internal static uint RoundToLongWord(uint ulLength)
        {
            return unchecked((ulLength + 3u) & ~3u);
        }

        internal static short ZeroLongWordGap(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            uint ulOffset,
            uint ulUnalignedLength,
            uint* pulNewOffset)
        {
            if (pulNewOffset != null)
            {
                *pulNewOffset = unchecked(ulOffset + RoundToLongWord(ulUnalignedLength));
            }

            uint usPaddingBytes = unchecked(RoundToLongWord(ulUnalignedLength) - ulUnalignedLength);
            for (ushort i = 0; i < usPaddingBytes; i++)
            {
                short errCode = WriteByte(pInputBufferInfo, 0, unchecked(ulOffset + ulUnalignedLength + i));
                if (errCode != NO_ERROR)
                    return errCode;
            }

            return NO_ERROR;
        }

        internal static short ZeroLongWordAlign(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            uint ulOffset,
            uint* pulNewOffset)
        {
            *pulNewOffset = RoundToLongWord(ulOffset);
            uint usPaddingBytes = unchecked(*pulNewOffset - ulOffset);
            for (ushort i = 0; i < usPaddingBytes; i++)
            {
                short errCode = WriteByte(pInputBufferInfo, 0, unchecked(ulOffset + i));
                if (errCode != NO_ERROR)
                    return errCode;
            }

            return NO_ERROR;
        }
    }
}
