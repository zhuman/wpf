// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Globalization;
using System.Runtime.InteropServices;
using MS.Internal.Text.TextInterface.Generics;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    internal sealed unsafe class ItemProps
    {
        private CultureInfo _digitCulture;
        private bool _hasCombiningMark;
        private bool _needsCaretInfo;
        private bool _hasExtendedCharacter;
        private bool _isIndic;
        private bool _isLatin;
        private NativeIUnknownWrapper<IDWriteNumberSubstitution> _numberSubstitution;
        private NativePointerWrapper<DWRITE_SCRIPT_ANALYSIS> _scriptAnalysis;

        public void* NumberSubstitutionNoAddRef => _numberSubstitution != null ? _numberSubstitution.Value : null;

        public void* ScriptAnalysis => _scriptAnalysis != null ? _scriptAnalysis.Value : null;

        public CultureInfo DigitCulture => _digitCulture;

        public bool HasExtendedCharacter => _hasExtendedCharacter;

        public bool NeedsCaretInfo => _needsCaretInfo;

        public bool IsIndic => _isIndic;

        public bool IsLatin => _isLatin;

        public bool HasCombiningMark => _hasCombiningMark;

        public ItemProps()
        {
            _digitCulture = null;
            _hasCombiningMark = false;
            _needsCaretInfo = false;
            _hasExtendedCharacter = false;
            _isIndic = false;
            _isLatin = false;
            _numberSubstitution = null;
            _scriptAnalysis = null;
        }

        public bool CanShapeTogether(ItemProps other)
        {
            bool canShapeTogether =
                (_scriptAnalysis != null && other._scriptAnalysis != null &&
                 _scriptAnalysis.Value->script == other._scriptAnalysis.Value->script &&
                 _scriptAnalysis.Value->shapes == other._scriptAnalysis.Value->shapes) ||
                (_scriptAnalysis == null && other._scriptAnalysis == null);

            canShapeTogether = canShapeTogether &&
                ((_numberSubstitution == null && other._numberSubstitution == null) ||
                 (_numberSubstitution != null && other._numberSubstitution != null &&
                  _numberSubstitution.Value == other._numberSubstitution.Value));

            GC.KeepAlive(this);
            GC.KeepAlive(other);
            return canShapeTogether;
        }

        public static ItemProps Create(
            void* scriptAnalysis,
            void* numberSubstitution,
            CultureInfo digitCulture,
            bool hasCombiningMark,
            bool needsCaretInfo,
            bool hasExtendedCharacter,
            bool isIndic,
            bool isLatin)
        {
            ItemProps result = new ItemProps
            {
                _digitCulture = digitCulture,
                _hasCombiningMark = hasCombiningMark,
                _needsCaretInfo = needsCaretInfo,
                _hasExtendedCharacter = hasExtendedCharacter,
                _isIndic = isIndic,
                _isLatin = isLatin
            };

            if (scriptAnalysis != null)
            {
                DWRITE_SCRIPT_ANALYSIS* pScriptAnalysis = (DWRITE_SCRIPT_ANALYSIS*)NativeMemory.Alloc((nuint)sizeof(DWRITE_SCRIPT_ANALYSIS));
                *pScriptAnalysis = *(DWRITE_SCRIPT_ANALYSIS*)scriptAnalysis;
                result._scriptAnalysis = new NativePointerWrapper<DWRITE_SCRIPT_ANALYSIS>(pScriptAnalysis);
            }

            if (numberSubstitution != null)
            {
                ((IDWriteNumberSubstitution*)numberSubstitution)->AddRef();
                result._numberSubstitution = new NativeIUnknownWrapper<IDWriteNumberSubstitution>(numberSubstitution);
            }

            return result;
        }
    }
}
