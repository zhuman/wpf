// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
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
    internal static unsafe class ModGlyf
    {
        internal static short ModGlyfLocaAndHead(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            byte* puchKeepGlyphList,
            ushort usGlyphCount,
            uint* pCheckSumAdjustment,
            uint* pulNewOutOffset)
        {
            uint* aulLoca;
            if (TTF_SAFE_CHECKS_ENABLED())
            {
                uint ulLocaCount = (uint)usGlyphCount + 1;
                if (ULongMult32(ulLocaCount, sizeof(uint), out uint ulAllocSize) != S_OK)
                    return ERR_MEM;
                aulLoca = (uint*)Mem.Alloc(ulAllocSize);
            }
            else
            {
                aulLoca = (uint*)Mem.Alloc((nuint)((uint)(usGlyphCount + 1) * sizeof(uint)));
            }

            if (aulLoca == null)
                return ERR_MEM;

            if (GetLoca(pInputBufferInfo, aulLoca, (uint)usGlyphCount + 1) == 0)
            {
                Mem.Free(aulLoca);
                return ERR_INVALID_LOCA;
            }

            short errCode = NO_ERROR;
            HEAD head;
            uint ulHeadOffset = GetHead(pOutputBufferInfo, &head);
            if (ulHeadOffset == 0)
            {
                if ((errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, HEAD_TAG, pulNewOutOffset)) != NO_ERROR)
                {
                    Mem.Free(aulLoca);
                    return errCode;
                }
                ulHeadOffset = GetHead(pOutputBufferInfo, &head);
            }

            uint ulOutLoca = 0;
            uint ulGlyfOffset = TTTableOffset(pInputBufferInfo, GLYF_TAG);
            if (ulGlyfOffset == DIRECTORY_ERROR)
            {
                Mem.Free(aulLoca);
                return ERR_MISSING_GLYF;
            }

            DIRECTORY glyfDirectory;
            uint ulOutGlyfDirectoryOffset = GetTTDirectory(pOutputBufferInfo, GLYF_TAG, &glyfDirectory);
            if (ulOutGlyfDirectoryOffset == DIRECTORY_ERROR)
            {
                Mem.Free(aulLoca);
                return ERR_MISSING_GLYF;
            }

            if (glyfDirectory.offset == DIRECTORY_ERROR)
            {
                if ((errCode = ZeroLongWordAlign(pOutputBufferInfo, *pulNewOutOffset, pulNewOutOffset)) != NO_ERROR)
                {
                    Mem.Free(aulLoca);
                    return errCode;
                }
                glyfDirectory.offset = *pulNewOutOffset;
            }

            uint ulOutGlyfOffset = glyfDirectory.offset;

            for (ushort i = 0; i < usGlyphCount; i++)
            {
                uint ulGlyphLength = 0;
                if (puchKeepGlyphList[i] != 0)
                {
                    if (aulLoca[i] < aulLoca[i + 1])
                        ulGlyphLength = aulLoca[i + 1] - aulLoca[i];

                    if (ulGlyphLength != 0)
                    {
                        if (TTF_SAFE_CHECKS_ENABLED())
                        {
                            if (UIntAdd32(ulOutGlyfOffset, ulOutLoca, out uint ulOutOff) != S_OK ||
                                UIntAdd32(ulGlyfOffset, aulLoca[i], out uint ulInOff) != S_OK)
                            {
                                errCode = ERR_GENERIC;
                                break;
                            }
                            if ((errCode = CopyBlockOver(pOutputBufferInfo, pInputBufferInfo, ulOutOff, ulInOff, ulGlyphLength)) != NO_ERROR)
                                break;
                        }
                        else
                        {
                            if ((errCode = CopyBlockOver(pOutputBufferInfo, pInputBufferInfo, ulOutGlyfOffset + ulOutLoca, ulGlyfOffset + aulLoca[i], ulGlyphLength)) != NO_ERROR)
                                break;
                        }
                    }
                }

                Debug.Assert((ulOutLoca & 1) != 1);
                aulLoca[i] = ulOutLoca;
                ulOutLoca = unchecked(ulOutLoca + ulGlyphLength);
                if (TTF_SAFE_CHECKS_ENABLED())
                {
                    if (ulOutLoca < ulGlyphLength)
                    {
                        errCode = ERR_GENERIC;
                        break;
                    }
                }

                if ((ulOutLoca & 1) != 0)
                {
                    if (TTF_SAFE_CHECKS_ENABLED())
                    {
                        if (UIntAdd32(ulOutGlyfOffset, ulOutLoca, out uint ulPadOff) != S_OK)
                        {
                            errCode = ERR_GENERIC;
                            break;
                        }
                        if ((errCode = WriteByte(pOutputBufferInfo, 0, ulPadOff)) != NO_ERROR)
                            break;
                    }
                    else
                    {
                        if ((errCode = WriteByte(pOutputBufferInfo, 0, ulOutGlyfOffset + ulOutLoca)) != NO_ERROR)
                            break;
                    }
                    ++ulOutLoca;
                }
            }

            ushort usBytesWritten;
            if (errCode == NO_ERROR)
            {
                *pulNewOutOffset += ulOutLoca;
                aulLoca[usGlyphCount] = ulOutLoca;
                glyfDirectory.length = ulOutLoca;
                errCode = WriteGeneric(pOutputBufferInfo, (byte*)&glyfDirectory, SIZEOF_DIRECTORY, DIRECTORY_CONTROL, ulOutGlyfDirectoryOffset, &usBytesWritten);
            }

            if (errCode != NO_ERROR)
            {
                Mem.Free(aulLoca);
                return errCode;
            }

            DIRECTORY locaDirectory;
            uint ulOutLocaDirectoryOffset = GetTTDirectory(pOutputBufferInfo, LOCA_TAG, &locaDirectory);
            if (ulOutLocaDirectoryOffset == DIRECTORY_ERROR)
            {
                Mem.Free(aulLoca);
                return ERR_MISSING_LOCA;
            }

            if ((errCode = ZeroLongWordAlign(pOutputBufferInfo, *pulNewOutOffset, pulNewOutOffset)) != NO_ERROR)
            {
                Mem.Free(aulLoca);
                return errCode;
            }

            uint ulOutLocaOffset = locaDirectory.offset = *pulNewOutOffset;
            ushort usIdxToLocFmt;

            if (ulOutLoca <= 0x1FFFCu)
            {
                usIdxToLocFmt = (ushort)SHORT_OFFSETS;
                for (ushort i = 0; i <= usGlyphCount; i++)
                {
                    Debug.Assert((aulLoca[i] & 1) != 1);
                    ushort usOffset = (ushort)(aulLoca[i] / 2u);
                    if ((errCode = WriteWord(pOutputBufferInfo, usOffset, ulOutLocaOffset + (uint)(i * sizeof(ushort)))) != NO_ERROR)
                        break;
                    if (CMAP_SAFE_CHECKS_ENABLED())
                    {
                        if (i == usGlyphCount)
                            break;
                    }
                }
                ulOutLoca = (uint)(usGlyphCount + 1) * sizeof(ushort);
            }
            else
            {
                usIdxToLocFmt = (ushort)LONG_OFFSETS;
                uint ulBytesWritten;
                errCode = WriteGenericRepeat(pOutputBufferInfo, (byte*)aulLoca, LONG_CONTROL, ulOutLocaOffset, &ulBytesWritten, unchecked((ushort)(usGlyphCount + 1)), sizeof(uint));
                ulOutLoca = ulBytesWritten;
            }

            if (errCode == NO_ERROR)
            {
                locaDirectory.length = ulOutLoca;
                *pulNewOutOffset += ulOutLoca;
                if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&locaDirectory, SIZEOF_DIRECTORY, DIRECTORY_CONTROL, ulOutLocaDirectoryOffset, &usBytesWritten)) == NO_ERROR)
                {
                    *pCheckSumAdjustment = head.checkSumAdjustment;
                    head.checkSumAdjustment = 0;
                    head.indexToLocFormat = unchecked((short)usIdxToLocFmt);
                    errCode = WriteGeneric(pOutputBufferInfo, (byte*)&head, SIZEOF_HEAD, HEAD_CONTROL, ulHeadOffset, &usBytesWritten);
                }
            }

            Mem.Free(aulLoca);
            return errCode;
        }
    }
}
