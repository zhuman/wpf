// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DWriteScriptAnalysisNode
    {
        public DWRITE_SCRIPT_ANALYSIS Value;
        public uint Range0;
        public uint Range1;
        public DWriteScriptAnalysisNode* Next;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint GetRange(uint index) => index == 0 ? Range0 : Range1;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DWriteNumberSubstitutionNode
    {
        public IDWriteNumberSubstitution* Value;
        public uint Range0;
        public uint Range1;
        public DWriteNumberSubstitutionNode* Next;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint GetRange(uint index) => index == 0 ? Range0 : Range1;
    }

    [ClassInterface(ClassInterfaceType.None)]
    [ComVisible(true)]
    internal sealed unsafe class TextItemizer
    {
        private readonly DWriteScriptAnalysisNode* _pScriptAnalysisListHead;
        private readonly DWriteNumberSubstitutionNode* _pNumberSubstitutionListHead;
        private readonly List<bool> _isDigitList;
        private readonly List<uint[]> _isDigitListRanges;

        public TextItemizer(
            DWriteScriptAnalysisNode* pScriptAnalysisListHead,
            DWriteNumberSubstitutionNode* pNumberSubstitutionListHead)
        {
            _pScriptAnalysisListHead = pScriptAnalysisListHead;
            _pNumberSubstitutionListHead = pNumberSubstitutionListHead;
            _isDigitList = new List<bool>();
            _isDigitListRanges = new List<uint[]>();
        }

        private uint GetNextSmallestPos(
            ref DWriteScriptAnalysisNode* pScriptAnalysisCurrent,
            ref uint scriptAnalysisRangeIndex,
            ref DWriteNumberSubstitutionNode* pNumberSubstitutionCurrent,
            ref uint numberSubstitutionRangeIndex,
            ref uint isDigitIndex,
            ref uint isDigitRangeIndex)
        {
            uint scriptAnalysisPos = pScriptAnalysisCurrent != null
                ? pScriptAnalysisCurrent->GetRange(scriptAnalysisRangeIndex)
                : uint.MaxValue;
            uint numberSubPos = pNumberSubstitutionCurrent != null
                ? pNumberSubstitutionCurrent->GetRange(numberSubstitutionRangeIndex)
                : uint.MaxValue;
            uint isDigitPos = isDigitIndex < (uint)_isDigitListRanges.Count
                ? _isDigitListRanges[(int)isDigitIndex][isDigitRangeIndex]
                : uint.MaxValue;

            uint smallestPos = Math.Min(scriptAnalysisPos, numberSubPos);
            smallestPos = Math.Min(smallestPos, isDigitPos);

            if (smallestPos == scriptAnalysisPos)
            {
                if ((scriptAnalysisRangeIndex + 1) / 2 == 1)
                {
                    pScriptAnalysisCurrent = pScriptAnalysisCurrent->Next;
                }
                scriptAnalysisRangeIndex = (scriptAnalysisRangeIndex + 1) % 2;
            }
            else if (smallestPos == numberSubPos)
            {
                if ((numberSubstitutionRangeIndex + 1) / 2 == 1)
                {
                    pNumberSubstitutionCurrent = pNumberSubstitutionCurrent->Next;
                }
                numberSubstitutionRangeIndex = (numberSubstitutionRangeIndex + 1) % 2;
            }
            else
            {
                isDigitIndex += (isDigitRangeIndex + 1) / 2;
                isDigitRangeIndex = (isDigitRangeIndex + 1) % 2;
            }

            return smallestPos;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public IList<Span> Itemize(CultureInfo numberCulture, byte* pCharAttribute, uint textLength)
        {
            DWriteScriptAnalysisNode* pScriptAnalysisListPrevious = _pScriptAnalysisListHead;
            DWriteScriptAnalysisNode* pScriptAnalysisListCurrent = _pScriptAnalysisListHead;
            uint scriptAnalysisRangeIndex = 0;

            DWriteNumberSubstitutionNode* pNumberSubstitutionListPrevious = _pNumberSubstitutionListHead;
            DWriteNumberSubstitutionNode* pNumberSubstitutionListCurrent = _pNumberSubstitutionListHead;
            uint numberSubstitutionRangeIndex = 0;

            uint isDigitIndex = 0;
            uint isDigitIndexOld = 0;
            uint isDigitRangeIndex = 0;

            uint rangeStart;
            uint rangeEnd = GetNextSmallestPos(
                ref pScriptAnalysisListCurrent, ref scriptAnalysisRangeIndex,
                ref pNumberSubstitutionListCurrent, ref numberSubstitutionRangeIndex,
                ref isDigitIndex, ref isDigitRangeIndex);

            List<Span> spanVector = new List<Span>();
            while (rangeEnd != textLength &&
                   (pScriptAnalysisListCurrent != null ||
                    pNumberSubstitutionListCurrent != null ||
                    isDigitIndex < (uint)_isDigitList.Count))
            {
                rangeStart = rangeEnd;
                while (rangeEnd == rangeStart)
                {
                    pScriptAnalysisListPrevious = pScriptAnalysisListCurrent;
                    pNumberSubstitutionListPrevious = pNumberSubstitutionListCurrent;
                    isDigitIndexOld = isDigitIndex;

                    rangeEnd = GetNextSmallestPos(
                        ref pScriptAnalysisListCurrent, ref scriptAnalysisRangeIndex,
                        ref pNumberSubstitutionListCurrent, ref numberSubstitutionRangeIndex,
                        ref isDigitIndex, ref isDigitRangeIndex);
                }

                IDWriteNumberSubstitution* pNumberSubstitution = null;
                if (pNumberSubstitutionListPrevious != null &&
                    rangeEnd > pNumberSubstitutionListPrevious->Range0 &&
                    rangeEnd <= pNumberSubstitutionListPrevious->Range1)
                {
                    pNumberSubstitution = pNumberSubstitutionListPrevious->Value;
                }

                bool hasCombiningMark = false;
                for (uint i = rangeStart; i < rangeEnd; ++i)
                {
                    if ((pCharAttribute[i] & (byte)CharAttribute.Enum.IsCombining) != 0)
                    {
                        hasCombiningMark = true;
                        break;
                    }
                }

                bool needsCaretInfo = true;
                for (uint i = rangeStart; i < rangeEnd; ++i)
                {
                    if (((pCharAttribute[i] & (byte)CharAttribute.Enum.IsStrong) != 0) &&
                        ((pCharAttribute[i] & (byte)CharAttribute.Enum.NeedsCaretInfo) == 0))
                    {
                        needsCaretInfo = false;
                        break;
                    }
                }

                int strongCharCount = 0;
                int latinCount = 0;
                int indicCount = 0;
                bool hasExtended = false;
                for (uint i = rangeStart; i < rangeEnd; ++i)
                {
                    if ((pCharAttribute[i] & (byte)CharAttribute.Enum.IsExtended) != 0)
                    {
                        hasExtended = true;
                    }

                    if ((pCharAttribute[i] & (byte)CharAttribute.Enum.IsStrong) != 0)
                    {
                        strongCharCount++;

                        if ((pCharAttribute[i] & (byte)CharAttribute.Enum.IsLatin) != 0)
                        {
                            latinCount++;
                        }
                        else if ((pCharAttribute[i] & (byte)CharAttribute.Enum.IsIndic) != 0)
                        {
                            indicCount++;
                        }
                    }
                }

                bool isIndic = indicCount > 0;
                bool isLatin = (strongCharCount > 0) && (latinCount == strongCharCount);

                ItemProps itemProps = ItemProps.Create(
                    &pScriptAnalysisListPrevious->Value,
                    pNumberSubstitution,
                    _isDigitList[(int)isDigitIndexOld] ? numberCulture : null,
                    hasCombiningMark,
                    needsCaretInfo,
                    hasExtended,
                    isIndic,
                    isLatin);

                spanVector.Add(new Span(itemProps, (int)(rangeEnd - rangeStart)));
            }

            return spanVector;
        }

        public void SetIsDigit(uint textPosition, uint textLength, bool isDigit)
        {
            _isDigitList.Add(isDigit);
            uint[] range = new uint[2];
            range[0] = textPosition;
            range[1] = textPosition + textLength;
            _isDigitListRanges.Add(range);
        }
    }
}
