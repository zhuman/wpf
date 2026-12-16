// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using static MS.Internal.TtfDelta.IntSafe;
using static MS.Internal.TtfDelta.TtfConst;
using static MS.Internal.TtfDelta.TtfError;
using static MS.Internal.TtfDelta.TtfSafeChecks;

namespace MS.Internal.TtfDelta
{
    internal static unsafe class TtfAcc
    {
        internal static short CheckInOffset(TTFACC_FILEBUFFERINFO* a, uint b, uint c)
        {
            if (a->puchBuffer == null)
            {
                return ERR_READOUTOFBOUNDS;
            }

            if ((b > a->ulBufferSize) || (unchecked(b + c) > a->ulBufferSize) || (unchecked(b + c) < b))
            {
                return ERR_READOUTOFBOUNDS;
            }

            return NO_ERROR;
        }

        internal static short CheckOutOffset(TTFACC_FILEBUFFERINFO* a, uint b, uint c)
        {
            if (a->puchBuffer == null)
            {
                return ERR_WRITEOUTOFBOUNDS;
            }

            uint sum = unchecked(b + c);
            if (sum < b)
            {
                return ERR_WRITEOUTOFBOUNDS;
            }

            if (sum > a->ulBufferSize)
            {
                if (a->lpfnReAllocate == null)
                {
                    return ERR_WRITEOUTOFBOUNDS;
                }

                uint grown = unchecked((a->ulBufferSize * 11u) / 10u);
                if (grown > sum)
                {
                    a->ulBufferSize = grown;
                }
                else
                {
                    a->ulBufferSize = sum;
                }

                a->puchBuffer = (byte*)a->lpfnReAllocate(a->puchBuffer, a->ulBufferSize);
                if (a->puchBuffer == null)
                {
                    a->ulBufferSize = 0;
                    return ERR_MEM;
                }
            }

            return NO_ERROR;
        }

        internal static short ReadByte(TTFACC_FILEBUFFERINFO* pInputBufferInfo, byte* puchBuffer, uint ulOffset)
        {
            short errCode = CheckInOffset(pInputBufferInfo, ulOffset, sizeof(byte));
            if (errCode != NO_ERROR)
            {
                return errCode;
            }

            *puchBuffer = *(pInputBufferInfo->puchBuffer + ulOffset);
            return NO_ERROR;
        }

        internal static short ReadWord(TTFACC_FILEBUFFERINFO* pInputBufferInfo, ushort* pusBuffer, uint ulOffset)
        {
            short errCode = CheckInOffset(pInputBufferInfo, ulOffset, sizeof(ushort));
            if (errCode != NO_ERROR)
            {
                return errCode;
            }

            ushort val = BinaryPrimitives.ReadUInt16BigEndian(new ReadOnlySpan<byte>(pInputBufferInfo->puchBuffer + ulOffset, 2));
            Unsafe.WriteUnaligned(pusBuffer, val);
            return NO_ERROR;
        }

        internal static short ReadLong(TTFACC_FILEBUFFERINFO* pInputBufferInfo, uint* pulBuffer, uint ulOffset)
        {
            short errCode = CheckInOffset(pInputBufferInfo, ulOffset, sizeof(uint));
            if (errCode != NO_ERROR)
            {
                return errCode;
            }

            uint val = BinaryPrimitives.ReadUInt32BigEndian(new ReadOnlySpan<byte>(pInputBufferInfo->puchBuffer + ulOffset, 4));
            Unsafe.WriteUnaligned(pulBuffer, val);
            return NO_ERROR;
        }

        internal static short ReadBytes(TTFACC_FILEBUFFERINFO* pInputBufferInfo, byte* puchBuffer, uint ulOffset, uint count)
        {
            short errCode = CheckInOffset(pInputBufferInfo, ulOffset, count);
            if (errCode != NO_ERROR)
            {
                return errCode;
            }

            if (count > 0)
            {
                Buffer.MemoryCopy(pInputBufferInfo->puchBuffer + ulOffset, puchBuffer, count, count);
            }

            return NO_ERROR;
        }

        internal static short WriteByte(TTFACC_FILEBUFFERINFO* pOutputBufferInfo, byte uchValue, uint ulOffset)
        {
            short errCode = CheckOutOffset(pOutputBufferInfo, ulOffset, sizeof(byte));
            if (errCode != NO_ERROR)
            {
                return errCode;
            }

            *(pOutputBufferInfo->puchBuffer + ulOffset) = uchValue;
            return NO_ERROR;
        }

        internal static short WriteWord(TTFACC_FILEBUFFERINFO* pOutputBufferInfo, ushort usValue, uint ulOffset)
        {
            short errCode = CheckOutOffset(pOutputBufferInfo, ulOffset, sizeof(ushort));
            if (errCode != NO_ERROR)
            {
                return errCode;
            }

            BinaryPrimitives.WriteUInt16BigEndian(new Span<byte>(pOutputBufferInfo->puchBuffer + ulOffset, 2), usValue);
            return NO_ERROR;
        }

        internal static short WriteLong(TTFACC_FILEBUFFERINFO* pOutputBufferInfo, uint ulValue, uint ulOffset)
        {
            short errCode = CheckOutOffset(pOutputBufferInfo, ulOffset, sizeof(uint));
            if (errCode != NO_ERROR)
            {
                return errCode;
            }

            BinaryPrimitives.WriteUInt32BigEndian(new Span<byte>(pOutputBufferInfo->puchBuffer + ulOffset, 4), ulValue);
            return NO_ERROR;
        }

        internal static short WriteBytes(TTFACC_FILEBUFFERINFO* pOutputBufferInfo, byte* puchBuffer, uint ulOffset, uint count)
        {
            short errCode = CheckOutOffset(pOutputBufferInfo, ulOffset, count);
            if (errCode != NO_ERROR)
            {
                return errCode;
            }

            if (count > 0)
            {
                Buffer.MemoryCopy(puchBuffer, pOutputBufferInfo->puchBuffer + ulOffset, count, count);
            }

            return NO_ERROR;
        }

        internal static short ReadGeneric(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            byte* puchBuffer,
            ushort usBufferSize,
            byte[] puchControl,
            uint ulOffset,
            ushort* pusBytesRead)
        {
            uint ulCurrOffset = ulOffset;
            ushort usBufferOffset = 0;
            short errCode;

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (pInputBufferInfo == null || puchControl == null || pusBytesRead == null)
                    return ERR_READCONTROL;
                if (usBufferSize != 0 && puchBuffer == null)
                    return ERR_READCONTROL;
            }

            ushort usControlCount = puchControl[0];
            for (ushort i = 1; i <= usControlCount; ++i)
            {
                byte ctrl = puchControl[i];
                switch (ctrl & TTFACC_DATA)
                {
                    case TTFACC_BYTE:
                        if ((uint)usBufferOffset + sizeof(byte) > usBufferSize)
                            return ERR_READCONTROL;
                        if ((ctrl & TTFACC_PAD) != 0)
                        {
                            *(puchBuffer + usBufferOffset) = 0;
                        }
                        else
                        {
                            if ((errCode = ReadByte(pInputBufferInfo, puchBuffer + usBufferOffset, ulCurrOffset)) != NO_ERROR)
                                return errCode;

                            if (TTF_SAFE_CHECKS_ENABLED())
                            {
                                if (unchecked(ulCurrOffset + sizeof(byte)) < ulCurrOffset)
                                    return ERR_READOUTOFBOUNDS;
                                ulCurrOffset += sizeof(byte);
                            }
                            else
                            {
                                ulCurrOffset = unchecked(ulCurrOffset + sizeof(byte));
                            }
                        }
                        usBufferOffset += sizeof(byte);
                        break;

                    case TTFACC_WORD:
                        if ((uint)usBufferOffset + sizeof(ushort) > usBufferSize)
                            return ERR_READCONTROL;
                        if ((ctrl & TTFACC_PAD) != 0)
                        {
                            Unsafe.WriteUnaligned<ushort>(puchBuffer + usBufferOffset, 0);
                        }
                        else
                        {
                            if ((ctrl & TTFACC_NO_XLATE) != 0)
                            {
                                if ((errCode = ReadBytes(pInputBufferInfo, puchBuffer + usBufferOffset, ulCurrOffset, 2)) != NO_ERROR)
                                    return errCode;
                            }
                            else
                            {
                                if ((errCode = ReadWord(pInputBufferInfo, (ushort*)(puchBuffer + usBufferOffset), ulCurrOffset)) != NO_ERROR)
                                    return errCode;
                            }

                            if (TTF_SAFE_CHECKS_ENABLED())
                            {
                                if (unchecked(ulCurrOffset + sizeof(ushort)) < ulCurrOffset)
                                    return ERR_READOUTOFBOUNDS;
                                ulCurrOffset += sizeof(ushort);
                            }
                            else
                            {
                                ulCurrOffset = unchecked(ulCurrOffset + sizeof(ushort));
                            }
                        }
                        usBufferOffset += sizeof(ushort);
                        break;

                    case TTFACC_LONG:
                        if ((uint)usBufferOffset + sizeof(uint) > usBufferSize)
                            return ERR_READCONTROL;
                        if ((ctrl & TTFACC_PAD) != 0)
                        {
                            Unsafe.WriteUnaligned<uint>(puchBuffer + usBufferOffset, 0);
                        }
                        else
                        {
                            if ((ctrl & TTFACC_NO_XLATE) != 0)
                            {
                                if ((errCode = ReadBytes(pInputBufferInfo, puchBuffer + usBufferOffset, ulCurrOffset, 4)) != NO_ERROR)
                                    return errCode;
                            }
                            else
                            {
                                if ((errCode = ReadLong(pInputBufferInfo, (uint*)(puchBuffer + usBufferOffset), ulCurrOffset)) != NO_ERROR)
                                    return errCode;
                            }

                            if (TTF_SAFE_CHECKS_ENABLED())
                            {
                                if (unchecked(ulCurrOffset + sizeof(uint)) < ulCurrOffset)
                                    return ERR_READOUTOFBOUNDS;
                                ulCurrOffset += sizeof(uint);
                            }
                            else
                            {
                                ulCurrOffset = unchecked(ulCurrOffset + sizeof(uint));
                            }
                        }
                        usBufferOffset += sizeof(uint);
                        break;

                    default:
                        return ERR_READCONTROL;
                }
            }

            if (usBufferOffset < usBufferSize)
                return ERR_READCONTROL;

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                uint ulBytesRead = unchecked(ulCurrOffset - ulOffset);
                *pusBytesRead = (ushort)ulBytesRead;
                if (*pusBytesRead != ulBytesRead)
                    return ERR_READCONTROL;
            }
            else
            {
                *pusBytesRead = (ushort)unchecked(ulCurrOffset - ulOffset);
            }

            return NO_ERROR;
        }

        internal static short ReadGenericRepeat(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            byte* puchBuffer,
            byte[] puchControl,
            uint ulOffset,
            uint* pulBytesRead,
            ushort usItemCount,
            ushort usItemSize)
        {
            for (ushort i = 0; i < usItemCount; ++i)
            {
                ushort usBytesRead;
                short errCode = ReadGeneric(pInputBufferInfo, puchBuffer, usItemSize, puchControl, ulOffset, &usBytesRead);
                if (errCode != NO_ERROR)
                    return errCode;
                ulOffset = unchecked(ulOffset + usBytesRead);
                puchBuffer += usItemSize;
            }

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(usItemSize, usItemCount, out uint ulTotalBytesRead) != S_OK)
                    return ERR_READOUTOFBOUNDS;
                *pulBytesRead = ulTotalBytesRead;
            }
            else
            {
                *pulBytesRead = (uint)(usItemSize * usItemCount);
            }

            return NO_ERROR;
        }

        internal static short WriteGeneric(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            byte* puchBuffer,
            ushort usBufferSize,
            byte[] puchControl,
            uint ulOffset,
            ushort* pusBytesWritten)
        {
            uint ulCurrOffset = ulOffset;
            ushort usBufferOffset = 0;
            short errCode;

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (pOutputBufferInfo == null || puchControl == null || pusBytesWritten == null)
                    return ERR_WRITECONTROL;
                if (usBufferSize != 0 && puchBuffer == null)
                    return ERR_WRITECONTROL;
            }

            ushort usControlCount = puchControl[0];
            for (ushort i = 1; i <= usControlCount; ++i)
            {
                byte ctrl = puchControl[i];
                switch (ctrl & TTFACC_DATA)
                {
                    case TTFACC_BYTE:
                        if ((ctrl & TTFACC_PAD) == 0)
                        {
                            if ((uint)usBufferOffset + sizeof(byte) > usBufferSize)
                                return ERR_WRITECONTROL;
                            if ((errCode = WriteByte(pOutputBufferInfo, *(puchBuffer + usBufferOffset), ulCurrOffset)) != NO_ERROR)
                                return errCode;

                            if (TTF_SAFE_CHECKS_ENABLED())
                            {
                                if (unchecked(ulCurrOffset + sizeof(byte)) < ulCurrOffset)
                                    return ERR_WRITEOUTOFBOUNDS;
                                ulCurrOffset += sizeof(byte);
                            }
                            else
                            {
                                ulCurrOffset = unchecked(ulCurrOffset + sizeof(byte));
                            }
                        }
                        usBufferOffset += sizeof(byte);
                        break;

                    case TTFACC_WORD:
                        if ((ctrl & TTFACC_PAD) == 0)
                        {
                            if ((uint)usBufferOffset + sizeof(ushort) > usBufferSize)
                                return ERR_WRITECONTROL;
                            if ((ctrl & TTFACC_NO_XLATE) != 0)
                            {
                                if ((errCode = WriteBytes(pOutputBufferInfo, puchBuffer + usBufferOffset, ulCurrOffset, 2)) != NO_ERROR)
                                    return errCode;
                            }
                            else
                            {
                                ushort val = Unsafe.ReadUnaligned<ushort>(puchBuffer + usBufferOffset);
                                if ((errCode = WriteWord(pOutputBufferInfo, val, ulCurrOffset)) != NO_ERROR)
                                    return errCode;
                            }

                            if (TTF_SAFE_CHECKS_ENABLED())
                            {
                                if (unchecked(ulCurrOffset + sizeof(ushort)) < ulCurrOffset)
                                    return ERR_WRITEOUTOFBOUNDS;
                                ulCurrOffset += sizeof(ushort);
                            }
                            else
                            {
                                ulCurrOffset = unchecked(ulCurrOffset + sizeof(ushort));
                            }
                        }
                        usBufferOffset += sizeof(ushort);
                        break;

                    case TTFACC_LONG:
                        if ((ctrl & TTFACC_PAD) == 0)
                        {
                            if ((uint)usBufferOffset + sizeof(uint) > usBufferSize)
                                return ERR_WRITECONTROL;
                            if ((ctrl & TTFACC_NO_XLATE) != 0)
                            {
                                if ((errCode = WriteBytes(pOutputBufferInfo, puchBuffer + usBufferOffset, ulCurrOffset, 4)) != NO_ERROR)
                                    return errCode;
                            }
                            else
                            {
                                uint val = Unsafe.ReadUnaligned<uint>(puchBuffer + usBufferOffset);
                                if ((errCode = WriteLong(pOutputBufferInfo, val, ulCurrOffset)) != NO_ERROR)
                                    return errCode;
                            }

                            if (TTF_SAFE_CHECKS_ENABLED())
                            {
                                if (unchecked(ulCurrOffset + sizeof(uint)) < ulCurrOffset)
                                    return ERR_WRITEOUTOFBOUNDS;
                                ulCurrOffset += sizeof(uint);
                            }
                            else
                            {
                                ulCurrOffset = unchecked(ulCurrOffset + sizeof(uint));
                            }
                        }
                        usBufferOffset += sizeof(uint);
                        break;

                    default:
                        return ERR_WRITECONTROL;
                }
            }

            if (usBufferOffset < usBufferSize)
                return ERR_WRITECONTROL;

            uint ulBytesWritten = unchecked(ulCurrOffset - ulOffset);
            *pusBytesWritten = (ushort)ulBytesWritten;
            if (ulBytesWritten != *pusBytesWritten)
                return ERR_FORMAT;

            return NO_ERROR;
        }

        internal static short WriteGenericRepeat(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            byte* puchBuffer,
            byte[] puchControl,
            uint ulOffset,
            uint* pulBytesWritten,
            ushort usItemCount,
            ushort usItemSize)
        {
            for (ushort i = 0; i < usItemCount; ++i)
            {
                ushort usBytesWritten;
                short errCode = WriteGeneric(pOutputBufferInfo, puchBuffer, usItemSize, puchControl, ulOffset, &usBytesWritten);
                if (errCode != NO_ERROR)
                    return errCode;
                ulOffset = unchecked(ulOffset + usBytesWritten);
                puchBuffer += usItemSize;
            }

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ULongMult32(usItemSize, usItemCount, out uint ulTotalBytesWritten) != S_OK)
                    return ERR_WRITEOUTOFBOUNDS;
                *pulBytesWritten = ulTotalBytesWritten;
            }
            else
            {
                *pulBytesWritten = (uint)(usItemSize * usItemCount);
            }

            return NO_ERROR;
        }

        internal static ushort GetGenericSize(byte[] puchControl)
        {
            ushort usCurrOffset = 0;
            ushort usControlCount = puchControl[0];
            for (ushort i = 1; i <= usControlCount; ++i)
            {
                byte ctrl = puchControl[i];
                switch (ctrl & TTFACC_DATA)
                {
                    case TTFACC_BYTE:
                        if ((ctrl & TTFACC_PAD) == 0)
                            usCurrOffset += sizeof(byte);
                        break;
                    case TTFACC_WORD:
                        if ((ctrl & TTFACC_PAD) == 0)
                            usCurrOffset += sizeof(ushort);
                        break;
                    case TTFACC_LONG:
                        if ((ctrl & TTFACC_PAD) == 0)
                            usCurrOffset += sizeof(uint);
                        break;
                    default:
                        return 0;
                }
            }

            return usCurrOffset;
        }

        internal static short CalcChecksum(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            uint ulOffset,
            uint ulLength,
            uint* pulChecksum)
        {
            *pulChecksum = 0;

            short errCode = CheckInOffset(pInputBufferInfo, ulOffset, ulLength);
            if (errCode != NO_ERROR)
            {
                return errCode;
            }

            uint ulEndOffset = ulOffset + (ulLength & ~3u);
            for (; ulOffset < ulEndOffset; ulOffset += sizeof(uint))
            {
                uint word = BinaryPrimitives.ReadUInt32BigEndian(new ReadOnlySpan<byte>(pInputBufferInfo->puchBuffer + ulOffset, 4));
                *pulChecksum = unchecked(*pulChecksum + word);
            }

            uint rem = ulLength % 4;
            if (rem != 0)
            {
                uint ulWord = 0;
                uint i;
                for (i = 0; i < rem; i++)
                {
                    ulWord = (ulWord << 8) + *(pInputBufferInfo->puchBuffer + ulOffset + i);
                }

                ulWord <<= (int)((4 - i) * 8);
                *pulChecksum = unchecked(*pulChecksum + ulWord);
            }

            return NO_ERROR;
        }

        internal static ushort CalcFileChecksum(TTFACC_FILEBUFFERINFO* pInputBufferInfo, uint ulLength, uint* pulChecksum)
        {
            return (ushort)CalcChecksum(pInputBufferInfo, 0, ulLength, pulChecksum);
        }

        internal static ushort UTF16toUCS4(ushort* pUTF16, ushort usCountUTF16, uint* pUCS4, ushort usCountUCS4, ushort* pusChars)
        {
            *pusChars = 0;
            uint offset = unchecked(0x10000u - (0xD800u << 10) - 0xDC00u);
            ushort i = 0;
            while (i < usCountUTF16)
            {
                ushort high = pUTF16[i++];
                uint charCode;
                if (i < usCountUTF16 && 0xD800 <= high && high <= 0xDBFF)
                {
                    ushort low = pUTF16[i++];
                    if (0xDC00 <= low && low <= 0xDFFF)
                    {
                        charCode = unchecked(((uint)high << 10) + low + offset);
                    }
                    else
                    {
                        i--;
                        continue;
                    }
                }
                else
                {
                    charCode = high;
                }

                if (*pusChars < usCountUCS4)
                {
                    pUCS4[*pusChars] = charCode;
                }
                (*pusChars)++;
            }

            if (*pusChars > usCountUCS4)
                return (ushort)ERR_MEM;
            return (ushort)NO_ERROR;
        }

        internal static void InitFileBufferInfo(TTFACC_FILEBUFFERINFO* pBufferInfo, byte* puchBuffer, uint ulBufferSize, delegate*<void*, nuint, void*> lpfnReAlloc)
        {
            pBufferInfo->puchBuffer = puchBuffer;
            pBufferInfo->ulBufferSize = ulBufferSize;
            pBufferInfo->ulOffsetTableOffset = 0;
            pBufferInfo->lpfnReAllocate = lpfnReAlloc;
        }

        internal static void InitConstFileBufferInfo(TTFACC_FILEBUFFERINFO* pBufferInfo, byte* puchBuffer, uint ulBufferSize)
        {
            InitFileBufferInfo(pBufferInfo, puchBuffer, ulBufferSize, null);
        }
    }
}
