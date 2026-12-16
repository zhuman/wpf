// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using MS.Internal.Text.TextInterface.Generics;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    internal sealed unsafe class FontFace : IDisposable
    {
        private NativeIUnknownWrapper<IDWriteFontFace> _fontFace;
        private FontMetrics _fontMetrics;
        private int _refCount;

        internal FontFace(IDWriteFontFace* fontFace)
        {
            _fontFace = new NativeIUnknownWrapper<IDWriteFontFace>(fontFace);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Dispose()
        {
            Interlocked.Exchange(ref _fontFace, null)?.Dispose();
        }

        internal void AddRef()
        {
            Interlocked.Increment(ref _refCount);
        }

        internal void Release()
        {
            if (-1 == Interlocked.Decrement(ref _refCount))
            {
                Dispose();
            }
        }

        internal IntPtr DWriteFontFaceAddRef
        {
            get
            {
                NativeIUnknownWrapper<IDWriteFontFace> fontFace = _fontFace;
                IDWriteFontFace* ptr = fontFace.Value;
                ptr->AddRef();
                GC.KeepAlive(fontFace);
                return (IntPtr)ptr;
            }
        }

        internal IDWriteFontFace* DWriteFontFaceNoAddRef => _fontFace.Value;

        internal FontFaceType Type
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                NativeIUnknownWrapper<IDWriteFontFace> fontFace = _fontFace;
                DWRITE_FONT_FACE_TYPE dwriteFontFaceType = fontFace.Value->GetType();
                GC.KeepAlive(fontFace);
                return DWriteTypeConverter.Convert(dwriteFontFaceType);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal FontFile GetFileZero()
        {
            NativeIUnknownWrapper<IDWriteFontFace> fontFaceWrapper = _fontFace;
            IDWriteFontFace* fontFace = fontFaceWrapper.Value;
            uint numberOfFiles = 0;
            int hr = fontFace->GetFiles(&numberOfFiles, null);
            Util.ConvertHresultToException(hr);

            if (numberOfFiles > 0)
            {
                IDWriteFontFile** dwriteFontFiles = (IDWriteFontFile**)NativeMemory.Alloc(checked((nuint)numberOfFiles * (nuint)sizeof(IDWriteFontFile*)));
                try
                {
                    hr = fontFace->GetFiles(&numberOfFiles, dwriteFontFiles);
                    Util.ConvertHresultToException(hr);

                    for (uint i = 1; i < numberOfFiles; i++)
                    {
                        dwriteFontFiles[i]->Release();
                        dwriteFontFiles[i] = null;
                    }

                    return new FontFile(dwriteFontFiles[0]);
                }
                finally
                {
                    NativeMemory.Free(dwriteFontFiles);
                    GC.KeepAlive(fontFaceWrapper);
                }
            }

            GC.KeepAlive(fontFaceWrapper);
            return null;
        }

        internal uint Index
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                NativeIUnknownWrapper<IDWriteFontFace> fontFace = _fontFace;
                uint index = fontFace.Value->GetIndex();
                GC.KeepAlive(fontFace);
                return index;
            }
        }

        internal FontSimulations SimulationFlags
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                NativeIUnknownWrapper<IDWriteFontFace> fontFace = _fontFace;
                DWRITE_FONT_SIMULATIONS simulations = fontFace.Value->GetSimulations();
                GC.KeepAlive(fontFace);
                return DWriteTypeConverter.Convert(simulations);
            }
        }

        internal bool IsSymbolFont
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                NativeIUnknownWrapper<IDWriteFontFace> fontFace = _fontFace;
                bool isSymbol = fontFace.Value->IsSymbolFont() != 0;
                GC.KeepAlive(fontFace);
                return isSymbol;
            }
        }

        internal FontMetrics Metrics
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                if (_fontMetrics == null)
                {
                    NativeIUnknownWrapper<IDWriteFontFace> fontFace = _fontFace;
                    DWRITE_FONT_METRICS fontMetrics;
                    fontFace.Value->GetMetrics(&fontMetrics);
                    GC.KeepAlive(fontFace);
                    _fontMetrics = DWriteTypeConverter.Convert(fontMetrics);
                }
                return _fontMetrics;
            }
        }

        internal ushort GlyphCount
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                NativeIUnknownWrapper<IDWriteFontFace> fontFace = _fontFace;
                ushort count = fontFace.Value->GetGlyphCount();
                GC.KeepAlive(fontFace);
                return count;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void GetDesignGlyphMetrics(
            ushort* pGlyphIndices,
            uint glyphCount,
            GlyphMetrics* pGlyphMetrics)
        {
            NativeIUnknownWrapper<IDWriteFontFace> fontFace = _fontFace;
            int hr = fontFace.Value->GetDesignGlyphMetrics(
                pGlyphIndices,
                glyphCount,
                (DWRITE_GLYPH_METRICS*)pGlyphMetrics,
                0);
            GC.KeepAlive(fontFace);
            Util.ConvertHresultToException(hr);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void GetDisplayGlyphMetrics(
            ushort* pGlyphIndices,
            uint glyphCount,
            GlyphMetrics* pGlyphMetrics,
            float emSize,
            bool useDisplayNatural,
            bool isSideways,
            float pixelsPerDip)
        {
            NativeIUnknownWrapper<IDWriteFontFace> fontFace = _fontFace;
            int hr = fontFace.Value->GetGdiCompatibleGlyphMetrics(
                emSize,
                pixelsPerDip,
                null,
                useDisplayNatural ? 1 : 0,
                pGlyphIndices,
                glyphCount,
                (DWRITE_GLYPH_METRICS*)pGlyphMetrics,
                isSideways ? 1 : 0);
            GC.KeepAlive(fontFace);
            Util.ConvertHresultToException(hr);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void GetArrayOfGlyphIndices(
            uint* pCodePoints,
            uint glyphCount,
            ushort* pGlyphIndices)
        {
            NativeIUnknownWrapper<IDWriteFontFace> fontFace = _fontFace;
            int hr = fontFace.Value->GetGlyphIndices(pCodePoints, glyphCount, pGlyphIndices);
            GC.KeepAlive(fontFace);
            Util.ConvertHresultToException(hr);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal bool TryGetFontTable(
            OpenTypeTableTag openTypeTableTag,
            out byte[] tableData)
        {
            NativeIUnknownWrapper<IDWriteFontFace> fontFaceWrapper = _fontFace;
            IDWriteFontFace* fontFace = fontFaceWrapper.Value;
            void* tableDataDWrite = null;
            uint tableSizeDWrite = 0;
            void* tableContext = null;
            int exists = 0;

            int hr = fontFace->TryGetFontTable(
                (uint)openTypeTableTag,
                &tableDataDWrite,
                &tableSizeDWrite,
                &tableContext,
                &exists);
            Util.ConvertHresultToException(hr);

            tableData = null;

            if (exists != 0)
            {
                try
                {
                    tableData = new byte[tableSizeDWrite];
                    new ReadOnlySpan<byte>(tableDataDWrite, checked((int)tableSizeDWrite)).CopyTo(tableData);
                }
                finally
                {
                    fontFace->ReleaseFontTable(tableContext);
                }
            }

            GC.KeepAlive(fontFaceWrapper);
            return exists != 0;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal bool ReadFontEmbeddingRights(out ushort fsType)
        {
            const uint OFFSET_OS2_fsType = 8;

            NativeIUnknownWrapper<IDWriteFontFace> fontFaceWrapper = _fontFace;
            IDWriteFontFace* fontFace = fontFaceWrapper.Value;
            void* tableDataDWrite = null;
            uint tableSizeDWrite = 0;
            void* tableContext = null;
            int exists = 0;

            int hr = fontFace->TryGetFontTable(
                (uint)OpenTypeTableTag.OS_2,
                &tableDataDWrite,
                &tableSizeDWrite,
                &tableContext,
                &exists);
            Util.ConvertHresultToException(hr);

            fsType = 0;
            bool result = false;

            if (exists != 0)
            {
                try
                {
                    if (tableSizeDWrite >= OFFSET_OS2_fsType + 2)
                    {
                        byte* readBuffer = (byte*)tableDataDWrite + OFFSET_OS2_fsType;
                        fsType = (ushort)((readBuffer[0] << 8) + readBuffer[1]);
                        result = true;
                    }
                }
                finally
                {
                    fontFace->ReleaseFontTable(tableContext);
                }
            }

            GC.KeepAlive(fontFaceWrapper);
            return result;
        }
    }
}
