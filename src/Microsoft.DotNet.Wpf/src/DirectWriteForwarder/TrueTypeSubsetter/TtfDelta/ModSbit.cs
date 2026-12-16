// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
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
    internal static unsafe class ModSbitClass
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct ImageDataBlock
        {
            public uint ulNewImageDataOffset;
            public ushort usOldGlyphIndex;
            public ushort usImageFormat;
            public ushort usIndexFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GlyphOffsetRecord
        {
            public uint ulOldOffset;
            public ImageDataBlock ImageDataBlock;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GLYPHOFFSETRECORDKEEPER
        {
            public GlyphOffsetRecord* pGlyphOffsetArray;
            public uint ulOffsetArrayLen;
            public uint ulNextArrayIndex;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SubTablePointers
        {
            public uint ulNumSubTables;
            public INDEXSUBTABLEARRAY* pIndexSubTableArray;
            public uint nIndexSubTablesLen;
            public byte* puchIndexSubTables;
            public BITMAPSIZETABLE bmSizeTable;
        }

        private static short CheckEBDTBounds(uint ulOffset, uint ulLength, uint ulAllocatedSize)
        {
            if (UIntAdd32(ulOffset, ulLength, out uint ulEndOffset) != S_OK)
                return ERR_INVALID_EBLC;

            if (ulEndOffset > ulAllocatedSize)
                return ERR_INVALID_EBLC;

            return NO_ERROR;
        }

        private static short CopyEBDTBytesChecked(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            byte* puchEBDTDestPtr,
            uint ulEBDTSrcOffset,
            uint ulEBDTAllocatedSize,
            uint ulDestImageDataOffset,
            uint ulDestGlyphOffset,
            uint ulSrcImageDataOffset,
            uint ulSrcGlyphOffset,
            uint ulGlyphLength)
        {
            short errCode;

            if (UIntAdd32(ulDestImageDataOffset, ulDestGlyphOffset, out uint ulWriteOffset) != S_OK)
                return ERR_INVALID_EBLC;
            if ((errCode = CheckEBDTBounds(ulWriteOffset, ulGlyphLength, ulEBDTAllocatedSize)) != NO_ERROR)
                return errCode;

            if (UIntAdd32(ulSrcImageDataOffset, ulSrcGlyphOffset, out uint ulReadRelativeOffset) != S_OK)
                return ERR_INVALID_EBLC;
            if ((errCode = CheckEBDTBounds(ulReadRelativeOffset, ulGlyphLength, ulEBDTAllocatedSize)) != NO_ERROR)
                return errCode;
            if (UIntAdd32(ulEBDTSrcOffset, ulReadRelativeOffset, out uint ulReadOffset) != S_OK)
                return ERR_INVALID_EBLC;

            return ReadBytes(pInputBufferInfo, puchEBDTDestPtr + ulWriteOffset, ulReadOffset, ulGlyphLength);
        }

        private static short RecordGlyphOffset(
            GLYPHOFFSETRECORDKEEPER* pKeeper,
            uint ulOldOffset,
            ImageDataBlock* pImageDataBlock)
        {
            if (pKeeper->ulNextArrayIndex >= pKeeper->ulOffsetArrayLen)
            {
                if (TTF_SAFE_CHECKS_ENABLED())
                {
                    if (UIntAdd32(pKeeper->ulOffsetArrayLen, 100u, out uint ulNewLen) != S_OK ||
                        ULongMult32(ulNewLen, (uint)sizeof(GlyphOffsetRecord), out uint ulAllocSize) != S_OK)
                    {
                        return ERR_MEM;
                    }

                    GlyphOffsetRecord* pNewArray = (GlyphOffsetRecord*)Mem.ReAlloc(pKeeper->pGlyphOffsetArray, ulAllocSize);
                    if (pNewArray == null)
                        return ERR_MEM;
                    pKeeper->pGlyphOffsetArray = pNewArray;

                    NativeMemory.Clear(
                        pKeeper->pGlyphOffsetArray + pKeeper->ulOffsetArrayLen,
                        (nuint)(sizeof(GlyphOffsetRecord) * 100));
                    pKeeper->ulOffsetArrayLen = ulNewLen;
                }
                else
                {
                    pKeeper->pGlyphOffsetArray = (GlyphOffsetRecord*)Mem.ReAlloc(
                        pKeeper->pGlyphOffsetArray,
                        (nuint)((pKeeper->ulOffsetArrayLen + 100u) * (uint)sizeof(GlyphOffsetRecord)));
                    if (pKeeper->pGlyphOffsetArray == null)
                        return ERR_MEM;

                    NativeMemory.Clear(
                        pKeeper->pGlyphOffsetArray + pKeeper->ulOffsetArrayLen,
                        (nuint)(sizeof(GlyphOffsetRecord) * 100));
                    pKeeper->ulOffsetArrayLen += 100u;
                }
            }

            pKeeper->pGlyphOffsetArray[pKeeper->ulNextArrayIndex].ulOldOffset = ulOldOffset;
            pKeeper->pGlyphOffsetArray[pKeeper->ulNextArrayIndex].ImageDataBlock = *pImageDataBlock;
            ++pKeeper->ulNextArrayIndex;
            return NO_ERROR;
        }

        private static bool LookupGlyphOffset(
            GLYPHOFFSETRECORDKEEPER* pKeeper,
            uint ulOldOffset,
            ImageDataBlock* pImageDataBlock)
        {
            for (uint i = 0; i < pKeeper->ulNextArrayIndex; ++i)
            {
                if (ulOldOffset == pKeeper->pGlyphOffsetArray[i].ulOldOffset)
                {
                    *pImageDataBlock = pKeeper->pGlyphOffsetArray[i].ImageDataBlock;
                    return true;
                }
            }

            return false;
        }

        private static short FixSbitSubTables(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            uint ulOffset,
            ushort usOldFirstGlyphIndex,
            ushort usOldLastGlyphIndex,
            ushort* pusNewFirstGlyphIndex,
            ushort* pusNewLastGlyphIndex,
            byte** ppuchIndexSubTable,
            uint* pulIndexSubTableSize,
            uint* pulTableSize,
            uint ulCurrAdditionalOffset,
            uint ulInitialOffset,
            byte* puchKeepGlyphList,
            ushort usGlyphListCount,
            uint ulImageDataOffset,
            uint* pulEBDTBytesWritten,
            byte* puchEBDTDestPtr,
            uint ulEBDTSrcOffset,
            uint ulEBDTAllocatedSize,
            GLYPHOFFSETRECORDKEEPER* pKeeper)
        {
            INDEXSUBHEADER indexSubHeader;
            ImageDataBlock imageDataBlock;
            bool doCopy = true;
            short errCode;
            ushort usBytesRead;

            if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&indexSubHeader, SIZEOF_INDEXSUBHEADER, INDEXSUBHEADER_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                return errCode;

            ushort usIndexFormat = indexSubHeader.usIndexFormat;
            uint ulOldImageDataOffset = indexSubHeader.ulImageDataOffset;
            uint ulCurrentImageDataOffset = ulImageDataOffset;
            *pulEBDTBytesWritten = 0;
            *pulTableSize = 0;

            if (!LookupGlyphOffset(pKeeper, ulOldImageDataOffset, &imageDataBlock))
            {
                imageDataBlock.ulNewImageDataOffset = ulCurrentImageDataOffset;
                imageDataBlock.usIndexFormat = indexSubHeader.usIndexFormat;
                imageDataBlock.usImageFormat = indexSubHeader.usImageFormat;
                imageDataBlock.usOldGlyphIndex = usOldFirstGlyphIndex;
                if ((errCode = RecordGlyphOffset(pKeeper, ulOldImageDataOffset, &imageDataBlock)) != NO_ERROR)
                    return errCode;
            }
            else
            {
                if (imageDataBlock.usImageFormat != indexSubHeader.usImageFormat)
                    return NO_ERROR;
                doCopy = false;
                ulCurrentImageDataOffset = imageDataBlock.ulNewImageDataOffset;
            }

            uint ulLocalCurrentOffset = ulCurrAdditionalOffset - ulInitialOffset;
            Debug.Assert(usOldLastGlyphIndex >= usOldFirstGlyphIndex);
            ushort usOldGlyphCount = unchecked((ushort)(usOldLastGlyphIndex - usOldFirstGlyphIndex + 1));

            uint ulTableSize;
            uint ulNewGlyphOffset;

            switch (usIndexFormat)
            {
                case 1:
                {
                    INDEXSUBTABLE1 indexSubTable1;

                    if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&indexSubTable1, SIZEOF_INDEXSUBTABLE1, INDEXSUBTABLE1_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                        return errCode;
                    ulOffset += usBytesRead;
                    indexSubTable1.header.ulImageDataOffset = ulCurrentImageDataOffset;

                    if (UIntAdd32(ulLocalCurrentOffset, SIZEOF_INDEXSUBTABLE1, out uint ulIndexSubtableAfterEnd) != S_OK ||
                        ulIndexSubtableAfterEnd > *pulIndexSubTableSize)
                    {
                        return ERR_INVALID_EBLC;
                    }

                    Buffer.MemoryCopy(&indexSubTable1, *ppuchIndexSubTable + ulLocalCurrentOffset, SIZEOF_INDEXSUBTABLE1, SIZEOF_INDEXSUBTABLE1);
                    ulTableSize = SIZEOF_INDEXSUBTABLE1;

                    ulNewGlyphOffset = 0;
                    uint ulOldGlyphOffset;
                    if ((errCode = ReadLong(pOutputBufferInfo, &ulOldGlyphOffset, ulOffset)) != NO_ERROR)
                        return errCode;
                    ulOffset += sizeof(uint);

                    for (ushort i = 0; i < usOldGlyphCount; i++)
                    {
                        uint ulNextGlyphOffset;
                        if ((errCode = ReadLong(pOutputBufferInfo, &ulNextGlyphOffset, ulOffset)) != NO_ERROR)
                            return errCode;
                        ulOffset += sizeof(uint);

                        ushort usGlyphIndex = unchecked((ushort)(usOldFirstGlyphIndex + i));
                        if (usGlyphIndex > *pusNewLastGlyphIndex)
                            break;

                        if (usGlyphIndex >= *pusNewFirstGlyphIndex)
                        {
                            if (UIntAdd32(ulLocalCurrentOffset, ulTableSize, out ulIndexSubtableAfterEnd) != S_OK ||
                                UIntAdd32(ulIndexSubtableAfterEnd, 2u * sizeof(uint), out ulIndexSubtableAfterEnd) != S_OK ||
                                ulIndexSubtableAfterEnd > *pulIndexSubTableSize)
                            {
                                return ERR_INVALID_EBLC;
                            }

                            Buffer.MemoryCopy(&ulNewGlyphOffset, *ppuchIndexSubTable + ulLocalCurrentOffset + ulTableSize, sizeof(uint), sizeof(uint));
                            ulTableSize += sizeof(uint);

                            if (usGlyphIndex < usGlyphListCount && puchKeepGlyphList[usGlyphIndex] != 0)
                            {
                                if (ulNextGlyphOffset < ulOldGlyphOffset)
                                    return ERR_INVALID_EBLC;

                                uint ulGlyphLength = ulNextGlyphOffset - ulOldGlyphOffset;
                                if (doCopy)
                                {
                                    if (TTF_SAFE_CHECKS_ENABLED())
                                    {
                                        errCode = CopyEBDTBytesChecked(
                                            pInputBufferInfo,
                                            puchEBDTDestPtr,
                                            ulEBDTSrcOffset,
                                            ulEBDTAllocatedSize,
                                            indexSubTable1.header.ulImageDataOffset,
                                            ulNewGlyphOffset,
                                            ulOldImageDataOffset,
                                            ulOldGlyphOffset,
                                            ulGlyphLength);
                                        if (errCode != NO_ERROR)
                                            return errCode;
                                    }
                                    else
                                    {
                                        if ((errCode = ReadBytes(
                                            pInputBufferInfo,
                                            puchEBDTDestPtr + indexSubTable1.header.ulImageDataOffset + ulNewGlyphOffset,
                                            ulEBDTSrcOffset + ulOldImageDataOffset + ulOldGlyphOffset,
                                            ulGlyphLength)) != NO_ERROR)
                                        {
                                            return errCode;
                                        }
                                    }
                                }
                                ulNewGlyphOffset += ulGlyphLength;
                            }
                        }

                        ulOldGlyphOffset = ulNextGlyphOffset;
                    }

                    if (ulNewGlyphOffset == 0)
                        return NO_ERROR;

                    if (ulLocalCurrentOffset + ulTableSize + sizeof(uint) > *pulIndexSubTableSize)
                        return ERR_INVALID_EBLC;

                    Buffer.MemoryCopy(&ulNewGlyphOffset, *ppuchIndexSubTable + ulLocalCurrentOffset + ulTableSize, sizeof(uint), sizeof(uint));
                    ulTableSize += sizeof(uint);
                    break;
                }

                case 2:
                {
                    INDEXSUBTABLE2 indexSubTable2;
                    INDEXSUBTABLE5 indexSubTable5;
                    ushort* ausGlyphCodeArray = null;

                    if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&indexSubTable2, SIZEOF_INDEXSUBTABLE2, INDEXSUBTABLE2_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                        return errCode;
                    ulOffset += usBytesRead;
                    indexSubTable2.header.ulImageDataOffset = ulCurrentImageDataOffset;
                    ulNewGlyphOffset = 0;
                    uint ulOldGlyphOffset = 0;
                    uint ulGlyphLength = indexSubTable2.ulImageSize;

                    Buffer.MemoryCopy(&indexSubTable2, &indexSubTable5, SIZEOF_INDEXSUBTABLE2, SIZEOF_INDEXSUBTABLE2);
                    indexSubTable5.header.usIndexFormat = 5;
                    indexSubTable5.ulNumGlyphs = 0;

                    for (ushort i = *pusNewFirstGlyphIndex; i <= *pusNewLastGlyphIndex; ++i)
                    {
                        if (i < usGlyphListCount && puchKeepGlyphList[i] != 0)
                            ++indexSubTable5.ulNumGlyphs;
                        if (CMAP_SAFE_CHECKS_ENABLED())
                        {
                            if (i == *pusNewLastGlyphIndex)
                                break;
                        }
                    }

                    if (indexSubTable5.ulNumGlyphs == 0)
                        return NO_ERROR;

                    if (indexSubTable5.ulNumGlyphs != (uint)(*pusNewLastGlyphIndex - *pusNewFirstGlyphIndex + 1))
                    {
                        if (TTF_SAFE_CHECKS_ENABLED())
                        {
                            if (ULongMult32(sizeof(ushort), indexSubTable5.ulNumGlyphs, out uint ulGlyphAllocSize) != S_OK)
                                return ERR_MEM;
                            ausGlyphCodeArray = (ushort*)Mem.Alloc(ulGlyphAllocSize);
                            if (UIntAdd32(ulGlyphAllocSize, sizeof(uint), out uint ulExtraSize) != S_OK ||
                                UIntAdd32(*pulIndexSubTableSize, ulExtraSize, out *pulIndexSubTableSize) != S_OK)
                            {
                                Mem.Free(ausGlyphCodeArray);
                                return ERR_MEM;
                            }
                            byte* pNewSubTable = (byte*)Mem.ReAlloc(*ppuchIndexSubTable, *pulIndexSubTableSize);
                            if (ausGlyphCodeArray == null || pNewSubTable == null)
                            {
                                Mem.Free(ausGlyphCodeArray);
                                return ERR_MEM;
                            }
                            *ppuchIndexSubTable = pNewSubTable;
                        }
                        else
                        {
                            ausGlyphCodeArray = (ushort*)Mem.Alloc((nuint)(sizeof(ushort) * indexSubTable5.ulNumGlyphs));
                            *pulIndexSubTableSize += indexSubTable5.ulNumGlyphs * sizeof(ushort) + sizeof(uint);
                            *ppuchIndexSubTable = (byte*)Mem.ReAlloc(*ppuchIndexSubTable, *pulIndexSubTableSize);
                            if (ausGlyphCodeArray == null || *ppuchIndexSubTable == null)
                            {
                                Mem.Free(ausGlyphCodeArray);
                                return ERR_MEM;
                            }
                        }
                    }

                    indexSubTable5.ulNumGlyphs = 0;
                    for (ushort i = usOldFirstGlyphIndex; i <= usOldLastGlyphIndex; ++i)
                    {
                        if (i < usGlyphListCount && puchKeepGlyphList[i] != 0)
                        {
                            if (ausGlyphCodeArray != null)
                                ausGlyphCodeArray[indexSubTable5.ulNumGlyphs++] = i;
                            if (doCopy)
                            {
                                if (TTF_SAFE_CHECKS_ENABLED())
                                {
                                    errCode = CopyEBDTBytesChecked(
                                        pInputBufferInfo,
                                        puchEBDTDestPtr,
                                        ulEBDTSrcOffset,
                                        ulEBDTAllocatedSize,
                                        indexSubTable2.header.ulImageDataOffset,
                                        ulNewGlyphOffset,
                                        ulOldImageDataOffset,
                                        ulOldGlyphOffset,
                                        ulGlyphLength);
                                    if (errCode != NO_ERROR)
                                    {
                                        Mem.Free(ausGlyphCodeArray);
                                        return errCode;
                                    }
                                }
                                else
                                {
                                    if ((errCode = ReadBytes(
                                        pInputBufferInfo,
                                        puchEBDTDestPtr + indexSubTable2.header.ulImageDataOffset + ulNewGlyphOffset,
                                        ulEBDTSrcOffset + ulOldImageDataOffset + ulOldGlyphOffset,
                                        ulGlyphLength)) != NO_ERROR)
                                    {
                                        Mem.Free(ausGlyphCodeArray);
                                        return errCode;
                                    }
                                }
                            }
                            ulNewGlyphOffset += ulGlyphLength;
                        }
                        ulOldGlyphOffset += ulGlyphLength;

                        if (CMAP_SAFE_CHECKS_ENABLED())
                        {
                            if (i == usOldLastGlyphIndex)
                                break;
                        }
                    }

                    if (ulNewGlyphOffset == 0)
                    {
                        Mem.Free(ausGlyphCodeArray);
                        return NO_ERROR;
                    }

                    if (ausGlyphCodeArray != null)
                    {
                        if (TTF_SAFE_CHECKS_ENABLED())
                        {
                            if (ULongMult32(sizeof(ushort), indexSubTable5.ulNumGlyphs, out uint ulGlyphDataSize) != S_OK ||
                                UIntAdd32(SIZEOF_INDEXSUBTABLE5, ulGlyphDataSize, out ulTableSize) != S_OK)
                            {
                                Mem.Free(ausGlyphCodeArray);
                                return ERR_INVALID_EBLC;
                            }
                            if (ulLocalCurrentOffset + ulTableSize > *pulIndexSubTableSize)
                            {
                                Mem.Free(ausGlyphCodeArray);
                                return ERR_INVALID_EBLC;
                            }
                            Buffer.MemoryCopy(&indexSubTable5, *ppuchIndexSubTable + ulLocalCurrentOffset, SIZEOF_INDEXSUBTABLE5, SIZEOF_INDEXSUBTABLE5);
                            Buffer.MemoryCopy(ausGlyphCodeArray, *ppuchIndexSubTable + ulLocalCurrentOffset + SIZEOF_INDEXSUBTABLE5, ulGlyphDataSize, ulGlyphDataSize);
                        }
                        else
                        {
                            uint ulGlyphDataSize = sizeof(ushort) * indexSubTable5.ulNumGlyphs;
                            ulTableSize = SIZEOF_INDEXSUBTABLE5 + ulGlyphDataSize;
                            if (ulLocalCurrentOffset + ulTableSize > *pulIndexSubTableSize)
                            {
                                Mem.Free(ausGlyphCodeArray);
                                return ERR_INVALID_EBLC;
                            }
                            Buffer.MemoryCopy(&indexSubTable5, *ppuchIndexSubTable + ulLocalCurrentOffset, SIZEOF_INDEXSUBTABLE5, SIZEOF_INDEXSUBTABLE5);
                            Buffer.MemoryCopy(ausGlyphCodeArray, *ppuchIndexSubTable + ulLocalCurrentOffset + SIZEOF_INDEXSUBTABLE5, ulGlyphDataSize, ulGlyphDataSize);
                        }
                        Mem.Free(ausGlyphCodeArray);
                    }
                    else
                    {
                        ulTableSize = SIZEOF_INDEXSUBTABLE2;
                        if (ulLocalCurrentOffset + ulTableSize > *pulIndexSubTableSize)
                            return ERR_INVALID_EBLC;
                        Buffer.MemoryCopy(&indexSubTable2, *ppuchIndexSubTable + ulLocalCurrentOffset, ulTableSize, ulTableSize);
                    }
                    break;
                }

                case 3:
                {
                    INDEXSUBTABLE3 indexSubTable3;

                    if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&indexSubTable3, SIZEOF_INDEXSUBTABLE3, INDEXSUBTABLE3_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                        return errCode;
                    ulOffset += usBytesRead;
                    indexSubTable3.header.ulImageDataOffset = ulCurrentImageDataOffset;

                    if (ulLocalCurrentOffset + SIZEOF_INDEXSUBTABLE3 > *pulIndexSubTableSize)
                        return ERR_INVALID_EBLC;

                    Buffer.MemoryCopy(&indexSubTable3, *ppuchIndexSubTable + ulLocalCurrentOffset, SIZEOF_INDEXSUBTABLE3, SIZEOF_INDEXSUBTABLE3);
                    ulTableSize = SIZEOF_INDEXSUBTABLE3;

                    ushort usNewGlyphOffset = 0;
                    ushort usOldGlyphOffset;
                    if ((errCode = ReadWord(pOutputBufferInfo, &usOldGlyphOffset, ulOffset)) != NO_ERROR)
                        return errCode;
                    ulOffset += sizeof(ushort);

                    for (ushort i = 0; i < usOldGlyphCount; i++)
                    {
                        ushort usNextGlyphOffset;
                        if ((errCode = ReadWord(pOutputBufferInfo, &usNextGlyphOffset, ulOffset)) != NO_ERROR)
                            return errCode;
                        ulOffset += sizeof(ushort);

                        ushort usGlyphIndex = unchecked((ushort)(usOldFirstGlyphIndex + i));
                        if (usGlyphIndex > *pusNewLastGlyphIndex)
                            break;

                        if (usGlyphIndex >= *pusNewFirstGlyphIndex)
                        {
                            if (ulLocalCurrentOffset + ulTableSize + (2u * sizeof(ushort)) > *pulIndexSubTableSize)
                                return ERR_INVALID_EBLC;

                            Buffer.MemoryCopy(&usNewGlyphOffset, *ppuchIndexSubTable + ulLocalCurrentOffset + ulTableSize, sizeof(ushort), sizeof(ushort));
                            ulTableSize += sizeof(ushort);

                            if (usGlyphIndex < usGlyphListCount && puchKeepGlyphList[usGlyphIndex] != 0)
                            {
                                if (TTF_SAFE_CHECKS_ENABLED())
                                {
                                    if (usNextGlyphOffset < usOldGlyphOffset)
                                        return ERR_INVALID_EBLC;
                                }
                                else
                                {
                                    Debug.Assert(usNextGlyphOffset >= usOldGlyphOffset);
                                }

                                ushort usGlyphLength = unchecked((ushort)(usNextGlyphOffset - usOldGlyphOffset));
                                if (doCopy)
                                {
                                    if (TTF_SAFE_CHECKS_ENABLED())
                                    {
                                        errCode = CopyEBDTBytesChecked(
                                            pInputBufferInfo,
                                            puchEBDTDestPtr,
                                            ulEBDTSrcOffset,
                                            ulEBDTAllocatedSize,
                                            indexSubTable3.header.ulImageDataOffset,
                                            usNewGlyphOffset,
                                            ulOldImageDataOffset,
                                            usOldGlyphOffset,
                                            usGlyphLength);
                                        if (errCode != NO_ERROR)
                                            return errCode;
                                    }
                                    else
                                    {
                                        if ((errCode = ReadBytes(
                                            pInputBufferInfo,
                                            puchEBDTDestPtr + indexSubTable3.header.ulImageDataOffset + usNewGlyphOffset,
                                            ulEBDTSrcOffset + ulOldImageDataOffset + usOldGlyphOffset,
                                            usGlyphLength)) != NO_ERROR)
                                        {
                                            return errCode;
                                        }
                                    }
                                }

                                usNewGlyphOffset = unchecked((ushort)(usNewGlyphOffset + usGlyphLength));
                                if (TTF_SAFE_CHECKS_ENABLED())
                                {
                                    if (usNewGlyphOffset < usGlyphLength)
                                        return ERR_INVALID_EBLC;
                                }
                            }
                        }

                        usOldGlyphOffset = usNextGlyphOffset;
                    }

                    if (usNewGlyphOffset == 0)
                        return NO_ERROR;

                    Buffer.MemoryCopy(&usNewGlyphOffset, *ppuchIndexSubTable + ulLocalCurrentOffset + ulTableSize, sizeof(ushort), sizeof(ushort));
                    ulTableSize += sizeof(ushort);
                    ulNewGlyphOffset = usNewGlyphOffset;
                    break;
                }

                case 4:
                {
                    INDEXSUBTABLE4 indexSubTable4;
                    CODEOFFSETPAIR codeOffsetPair;
                    ushort usFormat4FirstGlyphIndex = 0;

                    if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&indexSubTable4, SIZEOF_INDEXSUBTABLE4, INDEXSUBTABLE4_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                        return errCode;
                    ulOffset += usBytesRead;
                    indexSubTable4.header.ulImageDataOffset = ulCurrentImageDataOffset;
                    ulTableSize = SIZEOF_INDEXSUBTABLE4;
                    ushort usNewGlyphOffset = 0;
                    Debug.Assert(indexSubTable4.ulNumGlyphs <= ushort.MaxValue);
                    usOldGlyphCount = (ushort)indexSubTable4.ulNumGlyphs;

                    if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&codeOffsetPair, SIZEOF_CODEOFFSETPAIR, CODEOFFSETPAIR_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                        return errCode;
                    ulOffset += usBytesRead;
                    ushort usGlyphIndex = codeOffsetPair.usGlyphCode;
                    ushort usOldGlyphOffset = codeOffsetPair.usOffset;
                    uint ulNumGlyphs = 0;

                    for (ushort i = 0; i < usOldGlyphCount && usGlyphIndex <= usOldLastGlyphIndex; ++i)
                    {
                        if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&codeOffsetPair, SIZEOF_CODEOFFSETPAIR, CODEOFFSETPAIR_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                            return errCode;
                        ulOffset += usBytesRead;
                        ushort usNextGlyphIndex = codeOffsetPair.usGlyphCode;
                        ushort usNextGlyphOffset = codeOffsetPair.usOffset;

                        if (usGlyphIndex < usGlyphListCount && puchKeepGlyphList[usGlyphIndex] != 0)
                        {
                            if (usFormat4FirstGlyphIndex == 0)
                                usFormat4FirstGlyphIndex = usGlyphIndex;

                            if (ulLocalCurrentOffset + ulTableSize + (2u * SIZEOF_CODEOFFSETPAIR) > *pulIndexSubTableSize)
                                return ERR_INVALID_EBLC;

                            Buffer.MemoryCopy(&usGlyphIndex, *ppuchIndexSubTable + ulLocalCurrentOffset + ulTableSize, sizeof(ushort), sizeof(ushort));
                            ulTableSize += sizeof(ushort);
                            Buffer.MemoryCopy(&usNewGlyphOffset, *ppuchIndexSubTable + ulLocalCurrentOffset + ulTableSize, sizeof(ushort), sizeof(ushort));
                            ulTableSize += sizeof(ushort);

                            if (TTF_SAFE_CHECKS_ENABLED())
                            {
                                if (usNextGlyphOffset < usOldGlyphOffset)
                                    return ERR_INVALID_EBLC;
                            }

                            ushort usGlyphLength = unchecked((ushort)(usNextGlyphOffset - usOldGlyphOffset));
                            if (doCopy)
                            {
                                if (TTF_SAFE_CHECKS_ENABLED())
                                {
                                    errCode = CopyEBDTBytesChecked(
                                        pInputBufferInfo,
                                        puchEBDTDestPtr,
                                        ulEBDTSrcOffset,
                                        ulEBDTAllocatedSize,
                                        indexSubTable4.header.ulImageDataOffset,
                                        usNewGlyphOffset,
                                        ulOldImageDataOffset,
                                        usOldGlyphOffset,
                                        usGlyphLength);
                                    if (errCode != NO_ERROR)
                                        return errCode;
                                }
                                else
                                {
                                    if ((errCode = ReadBytes(
                                        pInputBufferInfo,
                                        puchEBDTDestPtr + indexSubTable4.header.ulImageDataOffset + usNewGlyphOffset,
                                        ulEBDTSrcOffset + ulOldImageDataOffset + usOldGlyphOffset,
                                        usGlyphLength)) != NO_ERROR)
                                    {
                                        return errCode;
                                    }
                                }
                            }

                            usNewGlyphOffset = unchecked((ushort)(usNewGlyphOffset + usGlyphLength));
                            if (TTF_SAFE_CHECKS_ENABLED())
                            {
                                if (usNewGlyphOffset < usGlyphLength)
                                    return ERR_INVALID_EBLC;
                            }

                            ++ulNumGlyphs;
                            *pusNewLastGlyphIndex = usGlyphIndex;
                        }

                        usOldGlyphOffset = usNextGlyphOffset;
                        usGlyphIndex = usNextGlyphIndex;
                    }

                    if (ulNumGlyphs == 0)
                        return NO_ERROR;

                    codeOffsetPair.usGlyphCode = 0;
                    codeOffsetPair.usOffset = usNewGlyphOffset;
                    Buffer.MemoryCopy(&codeOffsetPair, *ppuchIndexSubTable + ulLocalCurrentOffset + ulTableSize, SIZEOF_CODEOFFSETPAIR, SIZEOF_CODEOFFSETPAIR);
                    ulTableSize += SIZEOF_CODEOFFSETPAIR;

                    indexSubTable4.ulNumGlyphs = ulNumGlyphs;
                    Buffer.MemoryCopy(&indexSubTable4, *ppuchIndexSubTable + ulLocalCurrentOffset, SIZEOF_INDEXSUBTABLE4, SIZEOF_INDEXSUBTABLE4);
                    *pusNewFirstGlyphIndex = usFormat4FirstGlyphIndex;
                    ulNewGlyphOffset = usNewGlyphOffset;
                    break;
                }

                case 5:
                {
                    INDEXSUBTABLE5 indexSubTable5;
                    ushort usFormat5FirstGlyphIndex = 0;

                    if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&indexSubTable5, SIZEOF_INDEXSUBTABLE5, INDEXSUBTABLE5_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                        return errCode;
                    ulOffset += usBytesRead;
                    indexSubTable5.header.ulImageDataOffset = ulCurrentImageDataOffset;
                    ulTableSize = SIZEOF_INDEXSUBTABLE5;
                    ulNewGlyphOffset = 0;
                    uint ulOldGlyphOffset = 0;
                    uint ulGlyphLength = indexSubTable5.ulImageSize;

                    Debug.Assert(indexSubTable5.ulNumGlyphs <= ushort.MaxValue);
                    usOldGlyphCount = (ushort)indexSubTable5.ulNumGlyphs;
                    ushort usGlyphIndex = 0;
                    uint ulNumGlyphs = 0;

                    for (ushort i = 0; i < usOldGlyphCount && usGlyphIndex < usOldLastGlyphIndex; ++i)
                    {
                        if ((errCode = ReadWord(pOutputBufferInfo, &usGlyphIndex, ulOffset)) != NO_ERROR)
                            return errCode;
                        ulOffset += sizeof(ushort);

                        if (usGlyphIndex < usGlyphListCount && puchKeepGlyphList[usGlyphIndex] != 0)
                        {
                            if (usFormat5FirstGlyphIndex == 0)
                                usFormat5FirstGlyphIndex = usGlyphIndex;

                            if (ulLocalCurrentOffset + ulTableSize + sizeof(ushort) > *pulIndexSubTableSize)
                                return ERR_INVALID_EBLC;

                            Buffer.MemoryCopy(&usGlyphIndex, *ppuchIndexSubTable + ulLocalCurrentOffset + ulTableSize, sizeof(ushort), sizeof(ushort));
                            ulTableSize += sizeof(ushort);

                            if (doCopy)
                            {
                                if (TTF_SAFE_CHECKS_ENABLED())
                                {
                                    errCode = CopyEBDTBytesChecked(
                                        pInputBufferInfo,
                                        puchEBDTDestPtr,
                                        ulEBDTSrcOffset,
                                        ulEBDTAllocatedSize,
                                        indexSubTable5.header.ulImageDataOffset,
                                        ulNewGlyphOffset,
                                        ulOldImageDataOffset,
                                        ulOldGlyphOffset,
                                        ulGlyphLength);
                                    if (errCode != NO_ERROR)
                                        return errCode;
                                }
                                else
                                {
                                    if ((errCode = ReadBytes(
                                        pInputBufferInfo,
                                        puchEBDTDestPtr + indexSubTable5.header.ulImageDataOffset + ulNewGlyphOffset,
                                        ulEBDTSrcOffset + ulOldImageDataOffset + ulOldGlyphOffset,
                                        ulGlyphLength)) != NO_ERROR)
                                    {
                                        return errCode;
                                    }
                                }
                            }

                            ++ulNumGlyphs;
                            ulNewGlyphOffset += ulGlyphLength;
                            *pusNewLastGlyphIndex = usGlyphIndex;
                        }

                        ulOldGlyphOffset += ulGlyphLength;
                    }

                    if (ulNumGlyphs == 0)
                        return NO_ERROR;

                    indexSubTable5.ulNumGlyphs = ulNumGlyphs;
                    Buffer.MemoryCopy(&indexSubTable5, *ppuchIndexSubTable + ulLocalCurrentOffset, SIZEOF_INDEXSUBTABLE5, SIZEOF_INDEXSUBTABLE5);
                    *pusNewFirstGlyphIndex = usFormat5FirstGlyphIndex;
                    break;
                }

                default:
                    return NO_ERROR;
            }

            ulTableSize = RoundToLongWord(ulTableSize);

            if (doCopy)
                *pulEBDTBytesWritten = ulNewGlyphOffset;
            *pulTableSize = ulTableSize;
            return NO_ERROR;
        }

        private static uint FixSbitSubTableFormat1(
            ushort usFirstIndex,
            ushort* pusLastIndex,
            byte* puchIndexSubTable,
            uint ulIndexSubTableBufferSize,
            ushort usImageFormat,
            uint ulCurrAdditionalOffset,
            uint ulInitialOffset,
            uint* pulSourceOffset,
            uint* pulNewImageDataOffset)
        {
            INDEXSUBTABLE3 indexSubTable3;
            ushort usNewGlyphOffset = 0;
            bool fCompletedRange = false;

            uint ulLocalCurrentOffset = ulCurrAdditionalOffset - ulInitialOffset;

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (ulLocalCurrentOffset + SIZEOF_INDEXSUBTABLE3 > ulIndexSubTableBufferSize)
                    return 0;
            }

            indexSubTable3.header.usImageFormat = usImageFormat;
            indexSubTable3.header.usIndexFormat = 3;
            indexSubTable3.header.ulImageDataOffset = *pulNewImageDataOffset;
            Buffer.MemoryCopy(&indexSubTable3, puchIndexSubTable + ulLocalCurrentOffset, SIZEOF_INDEXSUBTABLE3, SIZEOF_INDEXSUBTABLE3);
            uint ulTableSize = SIZEOF_INDEXSUBTABLE3;

            if (TTF_SAFE_CHECKS_ENABLED())
            {
                if (*pulSourceOffset + sizeof(uint) > ulIndexSubTableBufferSize)
                    return 0;
            }

            uint ulAdjustGlyphOffset = *(uint*)(puchIndexSubTable + *pulSourceOffset);
            uint ulNewGlyphOffset = *(uint*)(puchIndexSubTable + *pulSourceOffset) - ulAdjustGlyphOffset;
            *pulSourceOffset += sizeof(uint);

            if (CMAP_SAFE_CHECKS_ENABLED())
            {
                if (usFirstIndex > *pusLastIndex)
                    return 0;
            }

            ushort usIndex;
            for (usIndex = usFirstIndex; usIndex <= *pusLastIndex; ++usIndex)
            {
                if (TTF_SAFE_CHECKS_ENABLED())
                {
                    if (*pulSourceOffset + sizeof(uint) > ulIndexSubTableBufferSize)
                        return 0;
                }

                usNewGlyphOffset = (ushort)ulNewGlyphOffset;
                ulNewGlyphOffset = *(uint*)(puchIndexSubTable + *pulSourceOffset) - ulAdjustGlyphOffset;

                if (ulNewGlyphOffset > ushort.MaxValue)
                    break;

                *pulSourceOffset += sizeof(uint);

                if (TTF_SAFE_CHECKS_ENABLED())
                {
                    uint ulWriteEnd = ulLocalCurrentOffset + ulTableSize + sizeof(ushort);
                    if (ulWriteEnd > ulIndexSubTableBufferSize)
                        return 0;
                }

                Buffer.MemoryCopy(&usNewGlyphOffset, puchIndexSubTable + ulLocalCurrentOffset + ulTableSize, sizeof(ushort), sizeof(ushort));
                ulTableSize += sizeof(ushort);

                if (CMAP_SAFE_CHECKS_ENABLED())
                {
                    if (usIndex == *pusLastIndex)
                    {
                        fCompletedRange = true;
                        break;
                    }
                }
            }

            if ((CMAP_SAFE_CHECKS_ENABLED() && fCompletedRange) || usIndex > *pusLastIndex)
                usNewGlyphOffset = (ushort)ulNewGlyphOffset;
            else if (usIndex - usFirstIndex < 4)
                return 0;

            *pulNewImageDataOffset += usNewGlyphOffset;

            if ((CMAP_SAFE_CHECKS_ENABLED() && fCompletedRange) || usIndex > *pusLastIndex)
            {
                if (TTF_SAFE_CHECKS_ENABLED())
                {
                    uint ulWriteEnd = ulLocalCurrentOffset + ulTableSize + sizeof(ushort);
                    if (ulWriteEnd > ulIndexSubTableBufferSize)
                        return 0;
                }
                Buffer.MemoryCopy(&usNewGlyphOffset, puchIndexSubTable + ulLocalCurrentOffset + ulTableSize, sizeof(ushort), sizeof(ushort));
                ulTableSize += sizeof(ushort);
            }

            if ((ulTableSize & 0x03) != 0)
                ulTableSize += sizeof(ushort);

            if (!(CMAP_SAFE_CHECKS_ENABLED() && fCompletedRange))
                *pusLastIndex = unchecked((ushort)(usIndex - 1));

            return ulTableSize;
        }

        private static short FixSbitSubTableArray(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            uint ulOffset,
            SubTablePointers* pSubTablePointers,
            byte* puchKeepGlyphList,
            ushort usGlyphListCount,
            uint* pulNewImageDataOffset,
            byte* puchEBDTDestPtr,
            uint ulEBDTSrcOffset,
            uint ulEBDTAllocatedSize,
            GLYPHOFFSETRECORDKEEPER* pKeeper,
            uint ulEBLCEndOffset)
        {
            INDEXSUBTABLEARRAY indexSubTableArray;
            uint ulNewNumSubTables = 0;
            uint ulIndexSubTableArrayOffset = ulOffset;
            uint ulInitialOffset = pSubTablePointers->ulNumSubTables * GetGenericSize(INDEXSUBTABLEARRAY_CONTROL);
            uint ulSaveNumSubTables = pSubTablePointers->ulNumSubTables;
            uint ulSubTableArrayCount = ulSaveNumSubTables;
            uint ulCurrAdditionalOffset = ulInitialOffset;
            ushort usBytesRead;
            short errCode;
            uint ulEBDTBytesWritten;
            uint ulIndexSubTableSize;

            for (uint ulSubTableArrayIndex = 0; ulSubTableArrayIndex < ulSaveNumSubTables; ulSubTableArrayIndex++)
            {
                if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&indexSubTableArray, SIZEOF_INDEXSUBTABLEARRAY, INDEXSUBTABLEARRAY_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                    return errCode;
                ulOffset += usBytesRead;

                uint ulIndexTableOffset = indexSubTableArray.ulAdditionalOffsetToIndexSubtable;
                if (ulIndexTableOffset + ulIndexSubTableArrayOffset >= ulEBLCEndOffset)
                    return ERR_INVALID_EBLC;

                ushort usSaveFirstIndex = indexSubTableArray.usFirstGlyphIndex;
                ushort usFirstIndex = usSaveFirstIndex;
                ushort usSaveLastIndex = indexSubTableArray.usLastGlyphIndex;
                ushort usLastIndex = usSaveLastIndex;

                if (usFirstIndex >= usGlyphListCount)
                    continue;

                if (usLastIndex >= usGlyphListCount)
                    usLastIndex = (ushort)(usGlyphListCount - 1);

                while (puchKeepGlyphList[usFirstIndex] == 0 && usFirstIndex < usLastIndex)
                    ++usFirstIndex;

                while (puchKeepGlyphList[usLastIndex] == 0 && usLastIndex > usFirstIndex)
                    --usLastIndex;

                if (usFirstIndex == usLastIndex && puchKeepGlyphList[usLastIndex] == 0)
                    continue;

                uint ulSaveImageDataOffset = *pulNewImageDataOffset;
                errCode = FixSbitSubTables(
                    pInputBufferInfo,
                    pOutputBufferInfo,
                    ulIndexSubTableArrayOffset + ulIndexTableOffset,
                    usSaveFirstIndex,
                    usSaveLastIndex,
                    &usFirstIndex,
                    &usLastIndex,
                    &pSubTablePointers->puchIndexSubTables,
                    &pSubTablePointers->nIndexSubTablesLen,
                    &ulIndexSubTableSize,
                    ulCurrAdditionalOffset,
                    ulInitialOffset,
                    puchKeepGlyphList,
                    usGlyphListCount,
                    *pulNewImageDataOffset,
                    &ulEBDTBytesWritten,
                    puchEBDTDestPtr,
                    ulEBDTSrcOffset,
                    ulEBDTAllocatedSize,
                    pKeeper);

                if (errCode != NO_ERROR)
                    return errCode;

                if (ulIndexSubTableSize > 0)
                {
                    *pulNewImageDataOffset += ulEBDTBytesWritten;
                    INDEXSUBHEADER* pHeader = (INDEXSUBHEADER*)(pSubTablePointers->puchIndexSubTables + ulCurrAdditionalOffset - ulInitialOffset);
                    if (pHeader->usIndexFormat != 1)
                    {
                        indexSubTableArray.usFirstGlyphIndex = usFirstIndex;
                        indexSubTableArray.usLastGlyphIndex = usLastIndex;
                        indexSubTableArray.ulAdditionalOffsetToIndexSubtable = ulCurrAdditionalOffset;
                        pSubTablePointers->pIndexSubTableArray[ulNewNumSubTables] = indexSubTableArray;
                        ulCurrAdditionalOffset += ulIndexSubTableSize;
                        ++ulNewNumSubTables;
                    }
                    else
                    {
                        bool done = false;
                        uint ulSourceOffset = SIZEOF_INDEXSUBTABLE1 + ulCurrAdditionalOffset - ulInitialOffset;

                        usSaveFirstIndex = usFirstIndex;
                        usSaveLastIndex = usLastIndex;
                        while (!done)
                        {
                            ulIndexSubTableSize = FixSbitSubTableFormat1(
                                usFirstIndex,
                                &usLastIndex,
                                pSubTablePointers->puchIndexSubTables,
                                pSubTablePointers->nIndexSubTablesLen,
                                ((INDEXSUBHEADER*)(pSubTablePointers->puchIndexSubTables + ulCurrAdditionalOffset - ulInitialOffset))->usImageFormat,
                                ulCurrAdditionalOffset,
                                ulInitialOffset,
                                &ulSourceOffset,
                                &ulSaveImageDataOffset);

                            if (ulIndexSubTableSize == 0)
                                return ERR_GENERIC;

                            indexSubTableArray.usFirstGlyphIndex = usSaveFirstIndex;
                            indexSubTableArray.usLastGlyphIndex = usSaveLastIndex;
                            indexSubTableArray.ulAdditionalOffsetToIndexSubtable = ulCurrAdditionalOffset;
                            pSubTablePointers->pIndexSubTableArray[ulNewNumSubTables] = indexSubTableArray;
                            ulCurrAdditionalOffset += ulIndexSubTableSize;
                            ++ulNewNumSubTables;
                            ++ulSubTableArrayCount;

                            if (usLastIndex == usSaveLastIndex)
                            {
                                done = true;
                            }
                            else
                            {
                                if (ULongMult32(ulSubTableArrayCount, SIZEOF_INDEXSUBTABLEARRAY, out uint ulSubTableArrayLength) != S_OK)
                                    return ERR_MEM;

                                if (TTF_SAFE_CHECKS_ENABLED())
                                {
                                    INDEXSUBTABLEARRAY* pNewArray = (INDEXSUBTABLEARRAY*)Mem.ReAlloc(pSubTablePointers->pIndexSubTableArray, ulSubTableArrayLength);
                                    if (pNewArray == null)
                                        return ERR_MEM;
                                    pSubTablePointers->pIndexSubTableArray = pNewArray;
                                }
                                else
                                {
                                    pSubTablePointers->pIndexSubTableArray = (INDEXSUBTABLEARRAY*)Mem.ReAlloc(pSubTablePointers->pIndexSubTableArray, ulSubTableArrayLength);
                                    if (pSubTablePointers->pIndexSubTableArray == null)
                                        return ERR_MEM;
                                }

                                usFirstIndex = usLastIndex;
                                usLastIndex = usSaveLastIndex;
                            }
                        }

                        if (ulSaveImageDataOffset != *pulNewImageDataOffset)
                            return ERR_GENERIC;
                    }
                }
            }

            int lAdjust = unchecked((int)(ulNewNumSubTables - ulSaveNumSubTables)) * GetGenericSize(INDEXSUBTABLEARRAY_CONTROL);
            for (uint ulSubTableArrayIndex = 0; ulSubTableArrayIndex < ulNewNumSubTables; ulSubTableArrayIndex++)
            {
                pSubTablePointers->pIndexSubTableArray[ulSubTableArrayIndex].ulAdditionalOffsetToIndexSubtable =
                    unchecked((uint)((int)pSubTablePointers->pIndexSubTableArray[ulSubTableArrayIndex].ulAdditionalOffsetToIndexSubtable + lAdjust));
            }

            pSubTablePointers->bmSizeTable.ulIndexTablesSize = ulCurrAdditionalOffset;
            pSubTablePointers->ulNumSubTables = pSubTablePointers->bmSizeTable.ulNumberOfIndexSubTables = ulNewNumSubTables;
            return NO_ERROR;
        }

        private static short WriteIndexSubTables(
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            INDEXSUBTABLEARRAY* pIndexSubTableArray,
            byte* puchIndexSubTables,
            ushort usnIndexSubTables,
            uint ulOffset,
            uint ulIndexSubTableArrayLength,
            uint* pulBytesWritten)
        {
            short errCode;
            ushort usBytesWritten;
            uint ulBytesWritten;
            uint ulStartOffset = ulOffset;

            for (ushort i = 0; i < usnIndexSubTables; ++i)
            {
                Debug.Assert(pIndexSubTableArray[i].ulAdditionalOffsetToIndexSubtable >= ulIndexSubTableArrayLength);
                byte* puchCurrIndexSubTable = puchIndexSubTables + pIndexSubTableArray[i].ulAdditionalOffsetToIndexSubtable - ulIndexSubTableArrayLength;
                pIndexSubTableArray[i].ulAdditionalOffsetToIndexSubtable = ulOffset - ulStartOffset + ulIndexSubTableArrayLength;

                switch (((INDEXSUBHEADER*)puchCurrIndexSubTable)->usIndexFormat)
                {
                    case 1:
                    {
                        ushort usArrayLength = unchecked((ushort)(pIndexSubTableArray[i].usLastGlyphIndex - pIndexSubTableArray[i].usFirstGlyphIndex + 1 + 1));
                        INDEXSUBTABLE1* pIndexSubTable1 = (INDEXSUBTABLE1*)puchCurrIndexSubTable;
                        if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)pIndexSubTable1, SIZEOF_INDEXSUBTABLE1, INDEXSUBTABLE1_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                            return errCode;
                        ulOffset += usBytesWritten;
                        if ((errCode = WriteGenericRepeat(pOutputBufferInfo, (byte*)pIndexSubTable1->aulOffsetArray, LONG_CONTROL, ulOffset, &ulBytesWritten, usArrayLength, sizeof(uint))) != NO_ERROR)
                            return errCode;
                        ulOffset += ulBytesWritten;
                        break;
                    }
                    case 2:
                    {
                        INDEXSUBTABLE2* pIndexSubTable2 = (INDEXSUBTABLE2*)puchCurrIndexSubTable;
                        if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)pIndexSubTable2, SIZEOF_INDEXSUBTABLE2, INDEXSUBTABLE2_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                            return errCode;
                        ulOffset += usBytesWritten;
                        break;
                    }
                    case 3:
                    {
                        ushort usArrayLength = unchecked((ushort)(pIndexSubTableArray[i].usLastGlyphIndex - pIndexSubTableArray[i].usFirstGlyphIndex + 1 + 1));
                        INDEXSUBTABLE3* pIndexSubTable3 = (INDEXSUBTABLE3*)puchCurrIndexSubTable;
                        if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)pIndexSubTable3, SIZEOF_INDEXSUBTABLE3, INDEXSUBTABLE3_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                            return errCode;
                        ulOffset += usBytesWritten;
                        if ((errCode = WriteGenericRepeat(pOutputBufferInfo, (byte*)pIndexSubTable3->ausOffsetArray, WORD_CONTROL, ulOffset, &ulBytesWritten, usArrayLength, sizeof(ushort))) != NO_ERROR)
                            return errCode;
                        ulOffset += ulBytesWritten;
                        break;
                    }
                    case 4:
                    {
                        INDEXSUBTABLE4* pIndexSubTable4 = (INDEXSUBTABLE4*)puchCurrIndexSubTable;
                        if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)pIndexSubTable4, SIZEOF_INDEXSUBTABLE4, INDEXSUBTABLE4_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                            return errCode;
                        ulOffset += usBytesWritten;
                        if ((errCode = WriteGenericRepeat(pOutputBufferInfo, (byte*)&pIndexSubTable4->glyphArray, CODEOFFSETPAIR_CONTROL, ulOffset, &ulBytesWritten, (ushort)(pIndexSubTable4->ulNumGlyphs + 1), SIZEOF_CODEOFFSETPAIR)) != NO_ERROR)
                            return errCode;
                        ulOffset += ulBytesWritten;
                        break;
                    }
                    case 5:
                    {
                        INDEXSUBTABLE5* pIndexSubTable5 = (INDEXSUBTABLE5*)puchCurrIndexSubTable;
                        if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)pIndexSubTable5, SIZEOF_INDEXSUBTABLE5, INDEXSUBTABLE5_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                            return errCode;
                        ulOffset += usBytesWritten;
                        if ((errCode = WriteGenericRepeat(pOutputBufferInfo, (byte*)pIndexSubTable5->ausGlyphCodeArray, WORD_CONTROL, ulOffset, &ulBytesWritten, (ushort)pIndexSubTable5->ulNumGlyphs, sizeof(ushort))) != NO_ERROR)
                            return errCode;
                        ulOffset += ulBytesWritten;
                        break;
                    }
                    default:
                        return ERR_INVALID_EBLC;
                }

                if ((errCode = ZeroLongWordAlign(pOutputBufferInfo, ulOffset, &ulOffset)) != NO_ERROR)
                    return errCode;
            }

            *pulBytesWritten = ulOffset - ulStartOffset;
            return NO_ERROR;
        }

        private static void CleanupSubTablePointers(SubTablePointers* pSubTablePointers, uint ulNumSizes)
        {
            if (pSubTablePointers == null)
                return;

            for (uint ulSizeIndex = 0; ulSizeIndex < ulNumSizes; ulSizeIndex++)
            {
                if (pSubTablePointers[ulSizeIndex].puchIndexSubTables != null)
                    Mem.Free(pSubTablePointers[ulSizeIndex].puchIndexSubTables);
                if (pSubTablePointers[ulSizeIndex].pIndexSubTableArray != null)
                    Mem.Free(pSubTablePointers[ulSizeIndex].pIndexSubTableArray);
            }

            Mem.Free(pSubTablePointers);
        }

        internal static short ModSbit(
            TTFACC_FILEBUFFERINFO* pInputBufferInfo,
            TTFACC_FILEBUFFERINFO* pOutputBufferInfo,
            byte* puchKeepGlyphList,
            ushort usGlyphListCount,
            uint* pulNewOutOffset)
        {
            EBLCHEADER eblcHeader;
            uint ulEBLCDestOffset = DIRECTORY_ERROR;
            uint ulEBLCSrcOffset = DIRECTORY_ERROR;
            uint ulEBLCLength = 0;
            uint ulEBDTDestOffset = DIRECTORY_ERROR;
            uint ulEBDTSrcOffset = DIRECTORY_ERROR;
            uint ulEBDTLength = 0;
            uint ulNumSizes = 0;
            SubTablePointers* pSubTablePointers = null;
            byte* puchEBDTDestPtr = null;
            short errCode = NO_ERROR;
            ushort usBytesRead;
            ushort usBytesWritten;
            uint ulBytesWritten;
            uint ulEBDTAllocatedSize = 0;
            GLYPHOFFSETRECORDKEEPER keeper = default;

            for (ushort i = 0; i < 2; ++i)
            {
                ReadOnlySpan<byte> ebdtTag;
                ReadOnlySpan<byte> eblcTag;
                ReadOnlySpan<byte> ebscTag;

                if (i == 0)
                {
                    ebscTag = EBSC_TAG;
                    ebdtTag = EBDT_TAG;
                    eblcTag = EBLC_TAG;

                    ulEBDTSrcOffset = TTTableOffset(pInputBufferInfo, ebdtTag);
                    ulEBLCSrcOffset = TTTableOffset(pInputBufferInfo, eblcTag);
                    if (ulEBLCSrcOffset == DIRECTORY_ERROR || ulEBDTSrcOffset == DIRECTORY_ERROR)
                    {
                        MarkTableForDeletion(pOutputBufferInfo, eblcTag);
                        MarkTableForDeletion(pOutputBufferInfo, ebdtTag);
                        MarkTableForDeletion(pOutputBufferInfo, ebscTag);
                        continue;
                    }
                }
                else
                {
                    CleanupSubTablePointers(pSubTablePointers, ulNumSizes);
                    Mem.Free(keeper.pGlyphOffsetArray);
                    Mem.Free(puchEBDTDestPtr);
                    ulNumSizes = 0;
                    pSubTablePointers = null;
                    keeper.pGlyphOffsetArray = null;
                    puchEBDTDestPtr = null;

                    ebdtTag = BDAT_TAG;
                    ebscTag = BSCA_TAG;
                    eblcTag = BLOC_TAG;

                    uint ulBdatDestOffset = TTTableOffset(pInputBufferInfo, ebdtTag);
                    uint ulBlocDestOffset = TTTableOffset(pInputBufferInfo, eblcTag);
                    if ((ulBlocDestOffset == DIRECTORY_ERROR || ulBdatDestOffset == DIRECTORY_ERROR) ||
                        ((ulBlocDestOffset == ulEBLCSrcOffset || ulBdatDestOffset == ulEBDTSrcOffset) &&
                         (ulEBLCDestOffset == DIRECTORY_ERROR || ulEBDTDestOffset == DIRECTORY_ERROR)))
                    {
                        MarkTableForDeletion(pOutputBufferInfo, eblcTag);
                        MarkTableForDeletion(pOutputBufferInfo, ebdtTag);
                        MarkTableForDeletion(pOutputBufferInfo, ebscTag);
                        break;
                    }

                    if (ulBlocDestOffset == ulEBLCSrcOffset || ulBdatDestOffset == ulEBDTSrcOffset)
                    {
                        UpdateDirEntryAll(pOutputBufferInfo, eblcTag, ulEBLCLength, ulEBLCDestOffset);
                        UpdateDirEntryAll(pOutputBufferInfo, ebdtTag, ulEBDTLength, ulEBDTDestOffset);
                        break;
                    }

                    ulEBDTSrcOffset = ulBdatDestOffset;
                    ulEBLCSrcOffset = ulBlocDestOffset;
                }

                if ((errCode = CopyTableOver(pOutputBufferInfo, pInputBufferInfo, eblcTag, pulNewOutOffset)) != NO_ERROR)
                    break;

                ulEBLCDestOffset = TTTableOffset(pOutputBufferInfo, eblcTag);
                uint ulEBLCEndOffset = ulEBLCDestOffset + TTTableLength(pOutputBufferInfo, eblcTag);
                uint ulNewNumSizes = 0;

                keeper.pGlyphOffsetArray = null;
                keeper.ulOffsetArrayLen = 0;
                keeper.ulNextArrayIndex = 0;

                if (TTF_SAFE_CHECKS_ENABLED())
                {
                    ulEBDTAllocatedSize = TTTableLength(pInputBufferInfo, ebdtTag);
                    if (ulEBDTAllocatedSize < SIZEOF_EBDTHEADER)
                    {
                        errCode = ERR_INVALID_EBLC;
                        break;
                    }
                    puchEBDTDestPtr = (byte*)Mem.Alloc(ulEBDTAllocatedSize);
                }
                else
                {
                    puchEBDTDestPtr = (byte*)Mem.Alloc(TTTableLength(pInputBufferInfo, ebdtTag));
                }

                if (puchEBDTDestPtr == null)
                {
                    errCode = ERR_MEM;
                    break;
                }

                if ((errCode = ReadGeneric(pInputBufferInfo, puchEBDTDestPtr, SIZEOF_EBDTHEADER, EBDTHEADERNOXLATENOPAD_CONTROL, ulEBDTSrcOffset, &usBytesRead)) != NO_ERROR)
                    break;

                uint ulNewImageDataOffset = usBytesRead;
                uint ulOffset = ulEBLCDestOffset;

                if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&eblcHeader, SIZEOF_EBLCHEADER, EBLCHEADER_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                    break;

                ulOffset += usBytesRead;
                ulNumSizes = eblcHeader.ulNumSizes;
                ushort usIndexSubTableArraySize = GetGenericSize(INDEXSUBTABLEARRAY_CONTROL);

                if (ULongMult32(ulNumSizes, (uint)sizeof(SubTablePointers), out uint ulSubtablePointersArraySize) != S_OK)
                {
                    errCode = ERR_FORMAT;
                    break;
                }

                pSubTablePointers = (SubTablePointers*)Mem.Alloc(ulSubtablePointersArraySize);
                if (pSubTablePointers == null)
                {
                    errCode = ERR_MEM;
                    break;
                }

                for (uint ulSizeIndex = 0; ulSizeIndex < ulNumSizes; ulSizeIndex++)
                {
                    if ((errCode = ReadGeneric(pOutputBufferInfo, (byte*)&pSubTablePointers[ulSizeIndex].bmSizeTable, SIZEOF_BITMAPSIZETABLE, BITMAPSIZETABLE_CONTROL, ulOffset, &usBytesRead)) != NO_ERROR)
                        break;

                    ulOffset += usBytesRead;

                    ushort usStartIndex = pSubTablePointers[ulSizeIndex].bmSizeTable.usStartGlyphIndex;
                    ushort usEndIndex = pSubTablePointers[ulSizeIndex].bmSizeTable.usEndGlyphIndex;
                    if (usStartIndex >= usGlyphListCount)
                    {
                        pSubTablePointers[ulSizeIndex].bmSizeTable.usStartGlyphIndex = 0;
                        pSubTablePointers[ulSizeIndex].bmSizeTable.usEndGlyphIndex = 0;
                        pSubTablePointers[ulSizeIndex].puchIndexSubTables = null;
                        pSubTablePointers[ulSizeIndex].pIndexSubTableArray = null;
                        continue;
                    }

                    if (usEndIndex >= usGlyphListCount)
                        usEndIndex = (ushort)(usGlyphListCount - 1);

                    while (puchKeepGlyphList[usStartIndex] == 0 && usStartIndex < usEndIndex)
                        ++usStartIndex;

                    while (puchKeepGlyphList[usEndIndex] == 0 && usEndIndex > usStartIndex)
                        --usEndIndex;

                    if (usStartIndex == usEndIndex && puchKeepGlyphList[usEndIndex] == 0)
                    {
                        pSubTablePointers[ulSizeIndex].bmSizeTable.usStartGlyphIndex = 0;
                        pSubTablePointers[ulSizeIndex].bmSizeTable.usEndGlyphIndex = 0;
                        pSubTablePointers[ulSizeIndex].puchIndexSubTables = null;
                        pSubTablePointers[ulSizeIndex].pIndexSubTableArray = null;
                        continue;
                    }

                    pSubTablePointers[ulSizeIndex].bmSizeTable.usStartGlyphIndex = usStartIndex;
                    pSubTablePointers[ulSizeIndex].bmSizeTable.usEndGlyphIndex = usEndIndex;

                    uint ulNumberOfIndexSubTables = pSubTablePointers[ulSizeIndex].bmSizeTable.ulNumberOfIndexSubTables;
                    uint ulIndexTablesSize = pSubTablePointers[ulSizeIndex].bmSizeTable.ulIndexTablesSize;
                    uint ulSubTableOffset = pSubTablePointers[ulSizeIndex].bmSizeTable.ulIndexSubTableArrayOffset;

                    if (ULongMult32(ulNumberOfIndexSubTables, usIndexSubTableArraySize, out uint ulIndexSubTableArrayLength) != S_OK ||
                        ULongMult32(ulIndexTablesSize, 2u, out uint ulIndexSubTablesDataSize) != S_OK ||
                        ULongSub32(ulIndexSubTablesDataSize, ulIndexSubTableArrayLength, out ulIndexSubTablesDataSize) != S_OK ||
                        ULongMult32(ulIndexSubTablesDataSize, PORTABILITY_FACTOR, out ulIndexSubTablesDataSize) != S_OK)
                    {
                        errCode = ERR_MEM;
                        break;
                    }

                    pSubTablePointers[ulSizeIndex].nIndexSubTablesLen = ulIndexSubTablesDataSize;
                    pSubTablePointers[ulSizeIndex].puchIndexSubTables = (byte*)Mem.Alloc(ulIndexSubTablesDataSize);
                    if (pSubTablePointers[ulSizeIndex].puchIndexSubTables == null)
                    {
                        errCode = ERR_MEM;
                        break;
                    }

                    pSubTablePointers[ulSizeIndex].ulNumSubTables = ulNumberOfIndexSubTables;
                    pSubTablePointers[ulSizeIndex].pIndexSubTableArray = (INDEXSUBTABLEARRAY*)Mem.Alloc(ulIndexSubTableArrayLength);
                    if (pSubTablePointers[ulSizeIndex].pIndexSubTableArray == null)
                    {
                        Mem.Free(pSubTablePointers[ulSizeIndex].puchIndexSubTables);
                        pSubTablePointers[ulSizeIndex].puchIndexSubTables = null;
                        errCode = ERR_MEM;
                        break;
                    }

                    if (FixSbitSubTableArray(
                            pInputBufferInfo,
                            pOutputBufferInfo,
                            ulEBLCDestOffset + ulSubTableOffset,
                            &pSubTablePointers[ulSizeIndex],
                            puchKeepGlyphList,
                            usGlyphListCount,
                            &ulNewImageDataOffset,
                            puchEBDTDestPtr,
                            ulEBDTSrcOffset,
                            ulEBDTAllocatedSize,
                            &keeper,
                            ulEBLCEndOffset) == NO_ERROR &&
                        pSubTablePointers[ulSizeIndex].ulNumSubTables != 0)
                    {
                        ++ulNewNumSizes;
                    }
                    else
                    {
                        pSubTablePointers[ulSizeIndex].bmSizeTable.usStartGlyphIndex = 0;
                        pSubTablePointers[ulSizeIndex].bmSizeTable.usEndGlyphIndex = 0;
                    }
                }

                if (errCode != NO_ERROR)
                    break;

                if (ulNewNumSizes == 0)
                {
                    MarkTableForDeletion(pOutputBufferInfo, eblcTag);
                    MarkTableForDeletion(pOutputBufferInfo, ebdtTag);
                    MarkTableForDeletion(pOutputBufferInfo, ebscTag);
                    ulEBLCDestOffset = DIRECTORY_ERROR;
                    ulEBDTDestOffset = DIRECTORY_ERROR;
                    continue;
                }

                eblcHeader.ulNumSizes = ulNewNumSizes;
                ulOffset = ulEBLCDestOffset;
                if ((errCode = WriteGeneric(pOutputBufferInfo, (byte*)&eblcHeader, SIZEOF_EBLCHEADER, EBLCHEADER_CONTROL, ulOffset, &usBytesWritten)) != NO_ERROR)
                    break;

                ulOffset += usBytesWritten;
                ushort usBitmapSizeTableSize = GetGenericSize(BITMAPSIZETABLE_CONTROL);
                Debug.Assert(usBitmapSizeTableSize != 0);
                ulEBLCLength = usBytesWritten + usBitmapSizeTableSize * ulNewNumSizes;

                for (uint ulSizeIndex = 0; ulSizeIndex < ulNumSizes; ulSizeIndex++)
                {
                    if (pSubTablePointers[ulSizeIndex].bmSizeTable.usEndGlyphIndex != 0)
                    {
                        uint ulIndexSubTableArrayOffset = ulEBLCLength;
                        pSubTablePointers[ulSizeIndex].bmSizeTable.ulIndexSubTableArrayOffset = ulIndexSubTableArrayOffset;
                        uint ulNumberOfIndexSubTables = pSubTablePointers[ulSizeIndex].bmSizeTable.ulNumberOfIndexSubTables;
                        uint ulIndexSubTableArrayLength = usIndexSubTableArraySize * ulNumberOfIndexSubTables;

                        if ((errCode = WriteIndexSubTables(
                            pOutputBufferInfo,
                            pSubTablePointers[ulSizeIndex].pIndexSubTableArray,
                            pSubTablePointers[ulSizeIndex].puchIndexSubTables,
                            (ushort)pSubTablePointers[ulSizeIndex].ulNumSubTables,
                            ulEBLCDestOffset + ulIndexSubTableArrayOffset + ulIndexSubTableArrayLength,
                            ulIndexSubTableArrayLength,
                            &ulBytesWritten)) != NO_ERROR)
                        {
                            break;
                        }

                        ulEBLCLength += ulBytesWritten;
                        pSubTablePointers[ulSizeIndex].bmSizeTable.ulIndexTablesSize = ulBytesWritten;

                        if ((errCode = WriteGenericRepeat(
                            pOutputBufferInfo,
                            (byte*)pSubTablePointers[ulSizeIndex].pIndexSubTableArray,
                            INDEXSUBTABLEARRAY_CONTROL,
                            ulEBLCDestOffset + ulIndexSubTableArrayOffset,
                            &ulBytesWritten,
                            (ushort)ulNumberOfIndexSubTables,
                            SIZEOF_INDEXSUBTABLEARRAY)) != NO_ERROR)
                        {
                            break;
                        }

                        ulEBLCLength += ulBytesWritten;
                        pSubTablePointers[ulSizeIndex].bmSizeTable.ulIndexTablesSize += ulBytesWritten;

                        if ((errCode = WriteGeneric(
                            pOutputBufferInfo,
                            (byte*)&pSubTablePointers[ulSizeIndex].bmSizeTable,
                            SIZEOF_BITMAPSIZETABLE,
                            BITMAPSIZETABLE_CONTROL,
                            ulOffset,
                            &usBytesWritten)) != NO_ERROR)
                        {
                            break;
                        }

                        ulOffset += usBytesWritten;
                    }
                }

                if (errCode == NO_ERROR)
                {
                    *pulNewOutOffset = ulEBLCDestOffset + ulEBLCLength;
                    if ((errCode = ZeroLongWordAlign(pOutputBufferInfo, *pulNewOutOffset, &ulEBDTDestOffset)) != NO_ERROR)
                        break;

                    if ((errCode = WriteBytes(pOutputBufferInfo, puchEBDTDestPtr, ulEBDTDestOffset, ulNewImageDataOffset)) == NO_ERROR)
                    {
                        ulEBDTLength = ulNewImageDataOffset;
                        *pulNewOutOffset = ulEBDTDestOffset + ulEBDTLength;
                        if ((errCode = UpdateDirEntryAll(pOutputBufferInfo, ebdtTag, ulEBDTLength, ulEBDTDestOffset)) == NO_ERROR)
                        {
                            errCode = UpdateDirEntry(pOutputBufferInfo, eblcTag, ulEBLCLength);
                        }
                    }
                }
                else
                {
                    break;
                }
            }

            CleanupSubTablePointers(pSubTablePointers, ulNumSizes);
            Mem.Free(keeper.pGlyphOffsetArray);
            Mem.Free(puchEBDTDestPtr);

            return errCode;
        }
    }
}
