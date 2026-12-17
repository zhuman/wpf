// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace MS.Internal.Text.TextInterface.Native
{
    internal static class HResults
    {
        internal const int S_OK = 0;
        internal const int S_FALSE = 1;
        internal const int E_FAIL = unchecked((int)0x80004005);
        internal const int E_INVALIDARG = unchecked((int)0x80070057);
        internal const int E_OUTOFMEMORY = unchecked((int)0x8007000E);
        internal const int E_POINTER = unchecked((int)0x80004003);
        internal const int E_NOINTERFACE = unchecked((int)0x80004002);
        internal const int HRESULT_ERROR_INSUFFICIENT_BUFFER = unchecked((int)0x8007007A);

        internal const int DWRITE_E_FILEFORMAT = unchecked((int)0x88985000);
        internal const int DWRITE_E_NOFONT = unchecked((int)0x88985002);
        internal const int DWRITE_E_FILENOTFOUND = unchecked((int)0x88985003);
        internal const int DWRITE_E_FILEACCESS = unchecked((int)0x88985004);
        internal const int COR_E_INVALIDOPERATION = unchecked((int)0x80131509);
    }

    internal static class Util
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ConvertHresultToException(int hr)
        {
            if (hr < 0)
            {
                if (hr == HResults.DWRITE_E_FILENOTFOUND)
                {
                    throw new FileNotFoundException();
                }
                else if (hr == HResults.DWRITE_E_FILEACCESS)
                {
                    throw new UnauthorizedAccessException();
                }
                else if (hr == HResults.DWRITE_E_FILEFORMAT)
                {
                    throw new FileFormatException();
                }
                else
                {
                    SanitizeAndThrowIfKnownException(hr);

                    // ThrowExceptionForHR returns an exception based on the IErrorInfo of
                    // the current thread if one is set, ignoring errorCode.
                    // Passing IntPtr(-1) causes ThrowExceptionForHR to ignore thread IErrorInfo.
                    Marshal.ThrowExceptionForHR(hr, new IntPtr(-1));
                }
            }
        }

        private static void SanitizeAndThrowIfKnownException(int hr)
        {
            if (hr == HResults.COR_E_INVALIDOPERATION)
            {
                Exception e = Marshal.GetExceptionForHR(hr);
                if (e is WebException)
                {
                    throw e;
                }
            }
        }

        internal static void ConvertHresultToException(int hr, string methodName)
        {
            ConvertHresultToException(hr);
        }
    }

    internal enum DWRITE_FACTORY_TYPE
    {
        DWRITE_FACTORY_TYPE_SHARED = 0,
        DWRITE_FACTORY_TYPE_ISOLATED = 1,
    }

    internal enum DWRITE_FONT_FILE_TYPE
    {
        DWRITE_FONT_FILE_TYPE_UNKNOWN = 0,
        DWRITE_FONT_FILE_TYPE_CFF = 1,
        DWRITE_FONT_FILE_TYPE_TRUETYPE = 2,
        DWRITE_FONT_FILE_TYPE_OPENTYPE_COLLECTION = 3,
        DWRITE_FONT_FILE_TYPE_TRUETYPE_COLLECTION = DWRITE_FONT_FILE_TYPE_OPENTYPE_COLLECTION,
        DWRITE_FONT_FILE_TYPE_TYPE1_PFM = 4,
        DWRITE_FONT_FILE_TYPE_TYPE1_PFB = 5,
        DWRITE_FONT_FILE_TYPE_VECTOR = 6,
        DWRITE_FONT_FILE_TYPE_BITMAP = 7,
    }

    internal enum DWRITE_FONT_FACE_TYPE
    {
        DWRITE_FONT_FACE_TYPE_CFF = 0,
        DWRITE_FONT_FACE_TYPE_TRUETYPE = 1,
        DWRITE_FONT_FACE_TYPE_OPENTYPE_COLLECTION = 2,
        DWRITE_FONT_FACE_TYPE_TRUETYPE_COLLECTION = DWRITE_FONT_FACE_TYPE_OPENTYPE_COLLECTION,
        DWRITE_FONT_FACE_TYPE_TYPE1 = 3,
        DWRITE_FONT_FACE_TYPE_VECTOR = 4,
        DWRITE_FONT_FACE_TYPE_BITMAP = 5,
        DWRITE_FONT_FACE_TYPE_UNKNOWN = 6,
    }

    [Flags]
    internal enum DWRITE_FONT_SIMULATIONS
    {
        DWRITE_FONT_SIMULATIONS_NONE = 0x0000,
        DWRITE_FONT_SIMULATIONS_BOLD = 0x0001,
        DWRITE_FONT_SIMULATIONS_OBLIQUE = 0x0002,
    }

    internal enum DWRITE_FONT_WEIGHT
    {
        DWRITE_FONT_WEIGHT_THIN = 100,
        DWRITE_FONT_WEIGHT_EXTRA_LIGHT = 200,
        DWRITE_FONT_WEIGHT_ULTRA_LIGHT = 200,
        DWRITE_FONT_WEIGHT_LIGHT = 300,
        DWRITE_FONT_WEIGHT_NORMAL = 400,
        DWRITE_FONT_WEIGHT_REGULAR = 400,
        DWRITE_FONT_WEIGHT_MEDIUM = 500,
        DWRITE_FONT_WEIGHT_DEMI_BOLD = 600,
        DWRITE_FONT_WEIGHT_SEMI_BOLD = 600,
        DWRITE_FONT_WEIGHT_BOLD = 700,
        DWRITE_FONT_WEIGHT_EXTRA_BOLD = 800,
        DWRITE_FONT_WEIGHT_ULTRA_BOLD = 800,
        DWRITE_FONT_WEIGHT_BLACK = 900,
        DWRITE_FONT_WEIGHT_HEAVY = 900,
        DWRITE_FONT_WEIGHT_EXTRA_BLACK = 950,
        DWRITE_FONT_WEIGHT_ULTRA_BLACK = 950,
    }

    internal enum DWRITE_FONT_STRETCH
    {
        DWRITE_FONT_STRETCH_UNDEFINED = 0,
        DWRITE_FONT_STRETCH_ULTRA_CONDENSED = 1,
        DWRITE_FONT_STRETCH_EXTRA_CONDENSED = 2,
        DWRITE_FONT_STRETCH_CONDENSED = 3,
        DWRITE_FONT_STRETCH_SEMI_CONDENSED = 4,
        DWRITE_FONT_STRETCH_NORMAL = 5,
        DWRITE_FONT_STRETCH_MEDIUM = 5,
        DWRITE_FONT_STRETCH_SEMI_EXPANDED = 6,
        DWRITE_FONT_STRETCH_EXPANDED = 7,
        DWRITE_FONT_STRETCH_EXTRA_EXPANDED = 8,
        DWRITE_FONT_STRETCH_ULTRA_EXPANDED = 9,
    }

    internal enum DWRITE_FONT_STYLE
    {
        DWRITE_FONT_STYLE_NORMAL = 0,
        DWRITE_FONT_STYLE_OBLIQUE = 1,
        DWRITE_FONT_STYLE_ITALIC = 2,
    }

    internal enum DWRITE_INFORMATIONAL_STRING_ID
    {
        DWRITE_INFORMATIONAL_STRING_NONE = 0,
        DWRITE_INFORMATIONAL_STRING_COPYRIGHT_NOTICE = 1,
        DWRITE_INFORMATIONAL_STRING_VERSION_STRINGS = 2,
        DWRITE_INFORMATIONAL_STRING_TRADEMARK = 3,
        DWRITE_INFORMATIONAL_STRING_MANUFACTURER = 4,
        DWRITE_INFORMATIONAL_STRING_DESIGNER = 5,
        DWRITE_INFORMATIONAL_STRING_DESIGNER_URL = 6,
        DWRITE_INFORMATIONAL_STRING_DESCRIPTION = 7,
        DWRITE_INFORMATIONAL_STRING_FONT_VENDOR_URL = 8,
        DWRITE_INFORMATIONAL_STRING_LICENSE_DESCRIPTION = 9,
        DWRITE_INFORMATIONAL_STRING_LICENSE_INFO_URL = 10,
        DWRITE_INFORMATIONAL_STRING_WIN32_FAMILY_NAMES = 11,
        DWRITE_INFORMATIONAL_STRING_WIN32_SUBFAMILY_NAMES = 12,
        DWRITE_INFORMATIONAL_STRING_PREFERRED_FAMILY_NAMES = 13,
        DWRITE_INFORMATIONAL_STRING_PREFERRED_SUBFAMILY_NAMES = 14,
        DWRITE_INFORMATIONAL_STRING_SAMPLE_TEXT = 15,
    }

    internal enum DWRITE_MEASURING_MODE
    {
        DWRITE_MEASURING_MODE_NATURAL = 0,
        DWRITE_MEASURING_MODE_GDI_CLASSIC = 1,
        DWRITE_MEASURING_MODE_GDI_NATURAL = 2,
    }

    [Flags]
    internal enum DWRITE_SCRIPT_SHAPES
    {
        DWRITE_SCRIPT_SHAPES_DEFAULT = 0,
        DWRITE_SCRIPT_SHAPES_NO_VISUAL = 1,
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DWRITE_MATRIX
    {
        public float m11;
        public float m12;
        public float m21;
        public float m22;
        public float dx;
        public float dy;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DWRITE_FONT_METRICS
    {
        public ushort designUnitsPerEm;
        public ushort ascent;
        public ushort descent;
        public short lineGap;
        public ushort capHeight;
        public ushort xHeight;
        public short underlinePosition;
        public ushort underlineThickness;
        public short strikethroughPosition;
        public ushort strikethroughThickness;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DWRITE_GLYPH_METRICS
    {
        public int leftSideBearing;
        public uint advanceWidth;
        public int rightSideBearing;
        public int topSideBearing;
        public uint advanceHeight;
        public int bottomSideBearing;
        public int verticalOriginY;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DWRITE_GLYPH_OFFSET
    {
        public float advanceOffset;
        public float ascenderOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DWRITE_SCRIPT_ANALYSIS
    {
        public ushort script;
        public DWRITE_SCRIPT_SHAPES shapes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DWRITE_SHAPING_TEXT_PROPERTIES
    {
        private ushort _bitfield;

        public ushort isShapedAlone => (ushort)(_bitfield & 0x1);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DWRITE_SHAPING_GLYPH_PROPERTIES
    {
        private ushort _bitfield;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DWRITE_FONT_FEATURE
    {
        public uint nameTag;
        public uint parameter;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DWRITE_TYPOGRAPHIC_FEATURES
    {
        public DWRITE_FONT_FEATURE* features;
        public uint featureCount;
    }

    internal unsafe struct IUnknown
    {
        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int QueryInterface(Guid* riid, void** ppvObject)
            => ((delegate* unmanaged[Stdcall]<IUnknown*, Guid*, void**, int>)lpVtbl[0])((IUnknown*)Unsafe.AsPointer(ref this), riid, ppvObject);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint AddRef()
            => ((delegate* unmanaged[Stdcall]<IUnknown*, uint>)lpVtbl[1])((IUnknown*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IUnknown*, uint>)lpVtbl[2])((IUnknown*)Unsafe.AsPointer(ref this));
    }

    internal unsafe struct IDWriteFactory
    {
        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint AddRef()
            => ((delegate* unmanaged[Stdcall]<IDWriteFactory*, uint>)lpVtbl[1])((IDWriteFactory*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IDWriteFactory*, uint>)lpVtbl[2])((IDWriteFactory*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int CreateFontFileReference(char* filePath, FILETIME* lastWriteTime, IDWriteFontFile** fontFile)
            => ((delegate* unmanaged[Stdcall]<IDWriteFactory*, char*, FILETIME*, IDWriteFontFile**, int>)lpVtbl[7])(
                (IDWriteFactory*)Unsafe.AsPointer(ref this), filePath, lastWriteTime, fontFile);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int CreateCustomFontFileReference(void* fontFileReferenceKey, uint fontFileReferenceKeySize, IDWriteFontFileLoader* fontFileLoader, IDWriteFontFile** fontFile)
            => ((delegate* unmanaged[Stdcall]<IDWriteFactory*, void*, uint, IDWriteFontFileLoader*, IDWriteFontFile**, int>)lpVtbl[8])(
                (IDWriteFactory*)Unsafe.AsPointer(ref this), fontFileReferenceKey, fontFileReferenceKeySize, fontFileLoader, fontFile);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int CreateTextAnalyzer(IDWriteTextAnalyzer** textAnalyzer)
            => ((delegate* unmanaged[Stdcall]<IDWriteFactory*, IDWriteTextAnalyzer**, int>)lpVtbl[21])(
                (IDWriteFactory*)Unsafe.AsPointer(ref this), textAnalyzer);
    }

    internal unsafe struct IDWriteFontFileLoader
    {
        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int QueryInterface(Guid* riid, void** ppvObject)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFileLoader*, Guid*, void**, int>)lpVtbl[0])(
                (IDWriteFontFileLoader*)Unsafe.AsPointer(ref this), riid, ppvObject);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFileLoader*, uint>)lpVtbl[2])(
                (IDWriteFontFileLoader*)Unsafe.AsPointer(ref this));
    }

    internal unsafe struct IDWriteLocalFontFileLoader
    {
        public static readonly Guid IID = new Guid(0xb2d9f3ec, 0xc9fe, 0x4a11, 0xa2, 0xec, 0xd8, 0x62, 0x08, 0xf7, 0xc0, 0xa2);

        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IDWriteLocalFontFileLoader*, uint>)lpVtbl[2])(
                (IDWriteLocalFontFileLoader*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetFilePathLengthFromKey(void* fontFileReferenceKey, uint fontFileReferenceKeySize, uint* filePathLength)
            => ((delegate* unmanaged[Stdcall]<IDWriteLocalFontFileLoader*, void*, uint, uint*, int>)lpVtbl[4])(
                (IDWriteLocalFontFileLoader*)Unsafe.AsPointer(ref this), fontFileReferenceKey, fontFileReferenceKeySize, filePathLength);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetFilePathFromKey(void* fontFileReferenceKey, uint fontFileReferenceKeySize, char* filePath, uint filePathSize)
            => ((delegate* unmanaged[Stdcall]<IDWriteLocalFontFileLoader*, void*, uint, char*, uint, int>)lpVtbl[5])(
                (IDWriteLocalFontFileLoader*)Unsafe.AsPointer(ref this), fontFileReferenceKey, fontFileReferenceKeySize, filePath, filePathSize);
    }

    internal unsafe struct IDWriteFontFile
    {
        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint AddRef()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFile*, uint>)lpVtbl[1])((IDWriteFontFile*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFile*, uint>)lpVtbl[2])((IDWriteFontFile*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetReferenceKey(void** fontFileReferenceKey, uint* fontFileReferenceKeySize)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFile*, void**, uint*, int>)lpVtbl[3])(
                (IDWriteFontFile*)Unsafe.AsPointer(ref this), fontFileReferenceKey, fontFileReferenceKeySize);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetLoader(IDWriteFontFileLoader** fontFileLoader)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFile*, IDWriteFontFileLoader**, int>)lpVtbl[4])(
                (IDWriteFontFile*)Unsafe.AsPointer(ref this), fontFileLoader);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Analyze(int* isSupportedFontType, DWRITE_FONT_FILE_TYPE* fontFileType, DWRITE_FONT_FACE_TYPE* fontFaceType, uint* numberOfFaces)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFile*, int*, DWRITE_FONT_FILE_TYPE*, DWRITE_FONT_FACE_TYPE*, uint*, int>)lpVtbl[5])(
                (IDWriteFontFile*)Unsafe.AsPointer(ref this), isSupportedFontType, fontFileType, fontFaceType, numberOfFaces);
    }

    internal unsafe struct IDWriteFontFace
    {
        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint AddRef()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, uint>)lpVtbl[1])((IDWriteFontFace*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, uint>)lpVtbl[2])((IDWriteFontFace*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public new DWRITE_FONT_FACE_TYPE GetType()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, DWRITE_FONT_FACE_TYPE>)lpVtbl[3])((IDWriteFontFace*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetFiles(uint* numberOfFiles, IDWriteFontFile** fontFiles)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, uint*, IDWriteFontFile**, int>)lpVtbl[4])(
                (IDWriteFontFace*)Unsafe.AsPointer(ref this), numberOfFiles, fontFiles);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint GetIndex()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, uint>)lpVtbl[5])((IDWriteFontFace*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public DWRITE_FONT_SIMULATIONS GetSimulations()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, DWRITE_FONT_SIMULATIONS>)lpVtbl[6])((IDWriteFontFace*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int IsSymbolFont()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, int>)lpVtbl[7])((IDWriteFontFace*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void GetMetrics(DWRITE_FONT_METRICS* fontFaceMetrics)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, DWRITE_FONT_METRICS*, void>)lpVtbl[8])(
                (IDWriteFontFace*)Unsafe.AsPointer(ref this), fontFaceMetrics);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ushort GetGlyphCount()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, ushort>)lpVtbl[9])((IDWriteFontFace*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetDesignGlyphMetrics(ushort* glyphIndices, uint glyphCount, DWRITE_GLYPH_METRICS* glyphMetrics, int isSideways = 0)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, ushort*, uint, DWRITE_GLYPH_METRICS*, int, int>)lpVtbl[10])(
                (IDWriteFontFace*)Unsafe.AsPointer(ref this), glyphIndices, glyphCount, glyphMetrics, isSideways);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetGlyphIndices(uint* codePoints, uint codePointCount, ushort* glyphIndices)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, uint*, uint, ushort*, int>)lpVtbl[11])(
                (IDWriteFontFace*)Unsafe.AsPointer(ref this), codePoints, codePointCount, glyphIndices);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int TryGetFontTable(uint openTypeTableTag, void** tableData, uint* tableSize, void** tableContext, int* exists)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, uint, void**, uint*, void**, int*, int>)lpVtbl[12])(
                (IDWriteFontFace*)Unsafe.AsPointer(ref this), openTypeTableTag, tableData, tableSize, tableContext, exists);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ReleaseFontTable(void* tableContext)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, void*, void>)lpVtbl[13])(
                (IDWriteFontFace*)Unsafe.AsPointer(ref this), tableContext);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetGdiCompatibleMetrics(float emSize, float pixelsPerDip, DWRITE_MATRIX* transform, DWRITE_FONT_METRICS* fontFaceMetrics)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, float, float, DWRITE_MATRIX*, DWRITE_FONT_METRICS*, int>)lpVtbl[16])(
                (IDWriteFontFace*)Unsafe.AsPointer(ref this), emSize, pixelsPerDip, transform, fontFaceMetrics);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetGdiCompatibleGlyphMetrics(
            float emSize,
            float pixelsPerDip,
            DWRITE_MATRIX* transform,
            int useGdiNatural,
            ushort* glyphIndices,
            uint glyphCount,
            DWRITE_GLYPH_METRICS* glyphMetrics,
            int isSideways = 0)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFace*, float, float, DWRITE_MATRIX*, int, ushort*, uint, DWRITE_GLYPH_METRICS*, int, int>)lpVtbl[17])(
                (IDWriteFontFace*)Unsafe.AsPointer(ref this), emSize, pixelsPerDip, transform, useGdiNatural, glyphIndices, glyphCount, glyphMetrics, isSideways);
    }

    internal unsafe struct IDWriteFont
    {
        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint AddRef()
            => ((delegate* unmanaged[Stdcall]<IDWriteFont*, uint>)lpVtbl[1])((IDWriteFont*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IDWriteFont*, uint>)lpVtbl[2])((IDWriteFont*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetFontFamily(IDWriteFontFamily** fontFamily)
            => ((delegate* unmanaged[Stdcall]<IDWriteFont*, IDWriteFontFamily**, int>)lpVtbl[3])(
                (IDWriteFont*)Unsafe.AsPointer(ref this), fontFamily);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public DWRITE_FONT_WEIGHT GetWeight()
            => ((delegate* unmanaged[Stdcall]<IDWriteFont*, DWRITE_FONT_WEIGHT>)lpVtbl[4])((IDWriteFont*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public DWRITE_FONT_STRETCH GetStretch()
            => ((delegate* unmanaged[Stdcall]<IDWriteFont*, DWRITE_FONT_STRETCH>)lpVtbl[5])((IDWriteFont*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public DWRITE_FONT_STYLE GetStyle()
            => ((delegate* unmanaged[Stdcall]<IDWriteFont*, DWRITE_FONT_STYLE>)lpVtbl[6])((IDWriteFont*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int IsSymbolFont()
            => ((delegate* unmanaged[Stdcall]<IDWriteFont*, int>)lpVtbl[7])((IDWriteFont*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetFaceNames(IDWriteLocalizedStrings** names)
            => ((delegate* unmanaged[Stdcall]<IDWriteFont*, IDWriteLocalizedStrings**, int>)lpVtbl[8])(
                (IDWriteFont*)Unsafe.AsPointer(ref this), names);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetInformationalStrings(DWRITE_INFORMATIONAL_STRING_ID informationalStringID, IDWriteLocalizedStrings** informationalStrings, int* exists)
            => ((delegate* unmanaged[Stdcall]<IDWriteFont*, DWRITE_INFORMATIONAL_STRING_ID, IDWriteLocalizedStrings**, int*, int>)lpVtbl[9])(
                (IDWriteFont*)Unsafe.AsPointer(ref this), informationalStringID, informationalStrings, exists);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public DWRITE_FONT_SIMULATIONS GetSimulations()
            => ((delegate* unmanaged[Stdcall]<IDWriteFont*, DWRITE_FONT_SIMULATIONS>)lpVtbl[10])((IDWriteFont*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void GetMetrics(DWRITE_FONT_METRICS* fontMetrics)
            => ((delegate* unmanaged[Stdcall]<IDWriteFont*, DWRITE_FONT_METRICS*, void>)lpVtbl[11])(
                (IDWriteFont*)Unsafe.AsPointer(ref this), fontMetrics);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int HasCharacter(uint unicodeValue, int* exists)
            => ((delegate* unmanaged[Stdcall]<IDWriteFont*, uint, int*, int>)lpVtbl[12])(
                (IDWriteFont*)Unsafe.AsPointer(ref this), unicodeValue, exists);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int CreateFontFace(IDWriteFontFace** fontFace)
            => ((delegate* unmanaged[Stdcall]<IDWriteFont*, IDWriteFontFace**, int>)lpVtbl[13])(
                (IDWriteFont*)Unsafe.AsPointer(ref this), fontFace);
    }

    internal unsafe struct IDWriteFontList
    {
        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontList*, uint>)lpVtbl[2])((IDWriteFontList*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetFontCollection(IDWriteFontCollection** fontCollection)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontList*, IDWriteFontCollection**, int>)lpVtbl[3])(
                (IDWriteFontList*)Unsafe.AsPointer(ref this), fontCollection);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint GetFontCount()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontList*, uint>)lpVtbl[4])((IDWriteFontList*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetFont(uint index, IDWriteFont** font)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontList*, uint, IDWriteFont**, int>)lpVtbl[5])(
                (IDWriteFontList*)Unsafe.AsPointer(ref this), index, font);
    }

    internal unsafe struct IDWriteFontFamily
    {
        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFamily*, uint>)lpVtbl[2])((IDWriteFontFamily*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetFamilyNames(IDWriteLocalizedStrings** names)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFamily*, IDWriteLocalizedStrings**, int>)lpVtbl[6])(
                (IDWriteFontFamily*)Unsafe.AsPointer(ref this), names);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetFirstMatchingFont(DWRITE_FONT_WEIGHT weight, DWRITE_FONT_STRETCH stretch, DWRITE_FONT_STYLE style, IDWriteFont** matchingFont)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFamily*, DWRITE_FONT_WEIGHT, DWRITE_FONT_STRETCH, DWRITE_FONT_STYLE, IDWriteFont**, int>)lpVtbl[7])(
                (IDWriteFontFamily*)Unsafe.AsPointer(ref this), weight, stretch, style, matchingFont);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetMatchingFonts(DWRITE_FONT_WEIGHT weight, DWRITE_FONT_STRETCH stretch, DWRITE_FONT_STYLE style, IDWriteFontList** matchingFonts)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontFamily*, DWRITE_FONT_WEIGHT, DWRITE_FONT_STRETCH, DWRITE_FONT_STYLE, IDWriteFontList**, int>)lpVtbl[8])(
                (IDWriteFontFamily*)Unsafe.AsPointer(ref this), weight, stretch, style, matchingFonts);
    }

    internal unsafe struct IDWriteFontCollection
    {
        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontCollection*, uint>)lpVtbl[2])((IDWriteFontCollection*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint GetFontFamilyCount()
            => ((delegate* unmanaged[Stdcall]<IDWriteFontCollection*, uint>)lpVtbl[3])((IDWriteFontCollection*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetFontFamily(uint index, IDWriteFontFamily** fontFamily)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontCollection*, uint, IDWriteFontFamily**, int>)lpVtbl[4])(
                (IDWriteFontCollection*)Unsafe.AsPointer(ref this), index, fontFamily);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int FindFamilyName(char* familyName, uint* index, int* exists)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontCollection*, char*, uint*, int*, int>)lpVtbl[5])(
                (IDWriteFontCollection*)Unsafe.AsPointer(ref this), familyName, index, exists);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetFontFromFontFace(IDWriteFontFace* fontFace, IDWriteFont** font)
            => ((delegate* unmanaged[Stdcall]<IDWriteFontCollection*, IDWriteFontFace*, IDWriteFont**, int>)lpVtbl[6])(
                (IDWriteFontCollection*)Unsafe.AsPointer(ref this), fontFace, font);
    }

    internal unsafe struct IDWriteLocalizedStrings
    {
        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IDWriteLocalizedStrings*, uint>)lpVtbl[2])((IDWriteLocalizedStrings*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint GetCount()
            => ((delegate* unmanaged[Stdcall]<IDWriteLocalizedStrings*, uint>)lpVtbl[3])((IDWriteLocalizedStrings*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int FindLocaleName(char* localeName, uint* index, int* exists)
            => ((delegate* unmanaged[Stdcall]<IDWriteLocalizedStrings*, char*, uint*, int*, int>)lpVtbl[4])(
                (IDWriteLocalizedStrings*)Unsafe.AsPointer(ref this), localeName, index, exists);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetLocaleNameLength(uint index, uint* length)
            => ((delegate* unmanaged[Stdcall]<IDWriteLocalizedStrings*, uint, uint*, int>)lpVtbl[5])(
                (IDWriteLocalizedStrings*)Unsafe.AsPointer(ref this), index, length);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetLocaleName(uint index, char* localeName, uint size)
            => ((delegate* unmanaged[Stdcall]<IDWriteLocalizedStrings*, uint, char*, uint, int>)lpVtbl[6])(
                (IDWriteLocalizedStrings*)Unsafe.AsPointer(ref this), index, localeName, size);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetStringLength(uint index, uint* length)
            => ((delegate* unmanaged[Stdcall]<IDWriteLocalizedStrings*, uint, uint*, int>)lpVtbl[7])(
                (IDWriteLocalizedStrings*)Unsafe.AsPointer(ref this), index, length);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetString(uint index, char* stringBuffer, uint size)
            => ((delegate* unmanaged[Stdcall]<IDWriteLocalizedStrings*, uint, char*, uint, int>)lpVtbl[8])(
                (IDWriteLocalizedStrings*)Unsafe.AsPointer(ref this), index, stringBuffer, size);
    }

    internal unsafe struct IDWriteNumberSubstitution
    {
        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint AddRef()
            => ((delegate* unmanaged[Stdcall]<IDWriteNumberSubstitution*, uint>)lpVtbl[1])((IDWriteNumberSubstitution*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IDWriteNumberSubstitution*, uint>)lpVtbl[2])((IDWriteNumberSubstitution*)Unsafe.AsPointer(ref this));
    }

    internal unsafe struct IDWriteTextAnalysisSource
    {
        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IDWriteTextAnalysisSource*, uint>)lpVtbl[2])((IDWriteTextAnalysisSource*)Unsafe.AsPointer(ref this));
    }

    internal unsafe struct IDWriteTextAnalysisSink
    {
        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IDWriteTextAnalysisSink*, uint>)lpVtbl[2])((IDWriteTextAnalysisSink*)Unsafe.AsPointer(ref this));
    }

    internal unsafe struct IDWriteTextAnalyzer
    {
        public void** lpVtbl;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Release()
            => ((delegate* unmanaged[Stdcall]<IDWriteTextAnalyzer*, uint>)lpVtbl[2])((IDWriteTextAnalyzer*)Unsafe.AsPointer(ref this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int AnalyzeScript(IDWriteTextAnalysisSource* analysisSource, uint textPosition, uint textLength, IDWriteTextAnalysisSink* analysisSink)
            => ((delegate* unmanaged[Stdcall]<IDWriteTextAnalyzer*, IDWriteTextAnalysisSource*, uint, uint, IDWriteTextAnalysisSink*, int>)lpVtbl[3])(
                (IDWriteTextAnalyzer*)Unsafe.AsPointer(ref this), analysisSource, textPosition, textLength, analysisSink);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int AnalyzeNumberSubstitution(IDWriteTextAnalysisSource* analysisSource, uint textPosition, uint textLength, IDWriteTextAnalysisSink* analysisSink)
            => ((delegate* unmanaged[Stdcall]<IDWriteTextAnalyzer*, IDWriteTextAnalysisSource*, uint, uint, IDWriteTextAnalysisSink*, int>)lpVtbl[5])(
                (IDWriteTextAnalyzer*)Unsafe.AsPointer(ref this), analysisSource, textPosition, textLength, analysisSink);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetGlyphs(
            char* textString,
            uint textLength,
            IDWriteFontFace* fontFace,
            int isSideways,
            int isRightToLeft,
            DWRITE_SCRIPT_ANALYSIS* scriptAnalysis,
            char* localeName,
            IDWriteNumberSubstitution* numberSubstitution,
            DWRITE_TYPOGRAPHIC_FEATURES** features,
            uint* featureRangeLengths,
            uint featureRanges,
            uint maxGlyphCount,
            ushort* clusterMap,
            DWRITE_SHAPING_TEXT_PROPERTIES* textProps,
            ushort* glyphIndices,
            DWRITE_SHAPING_GLYPH_PROPERTIES* glyphProps,
            uint* actualGlyphCount)
            => ((delegate* unmanaged[Stdcall]<
                IDWriteTextAnalyzer*, char*, uint, IDWriteFontFace*, int, int,
                DWRITE_SCRIPT_ANALYSIS*, char*, IDWriteNumberSubstitution*,
                DWRITE_TYPOGRAPHIC_FEATURES**, uint*, uint, uint,
                ushort*, DWRITE_SHAPING_TEXT_PROPERTIES*, ushort*, DWRITE_SHAPING_GLYPH_PROPERTIES*, uint*, int>)lpVtbl[7])(
                    (IDWriteTextAnalyzer*)Unsafe.AsPointer(ref this),
                    textString, textLength, fontFace, isSideways, isRightToLeft,
                    scriptAnalysis, localeName, numberSubstitution,
                    features, featureRangeLengths, featureRanges, maxGlyphCount,
                    clusterMap, textProps, glyphIndices, glyphProps, actualGlyphCount);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetGlyphPlacements(
            char* textString,
            ushort* clusterMap,
            DWRITE_SHAPING_TEXT_PROPERTIES* textProps,
            uint textLength,
            ushort* glyphIndices,
            DWRITE_SHAPING_GLYPH_PROPERTIES* glyphProps,
            uint glyphCount,
            IDWriteFontFace* fontFace,
            float fontEmSize,
            int isSideways,
            int isRightToLeft,
            DWRITE_SCRIPT_ANALYSIS* scriptAnalysis,
            char* localeName,
            DWRITE_TYPOGRAPHIC_FEATURES** features,
            uint* featureRangeLengths,
            uint featureRanges,
            float* glyphAdvances,
            DWRITE_GLYPH_OFFSET* glyphOffsets)
            => ((delegate* unmanaged[Stdcall]<
                IDWriteTextAnalyzer*, char*, ushort*, DWRITE_SHAPING_TEXT_PROPERTIES*, uint,
                ushort*, DWRITE_SHAPING_GLYPH_PROPERTIES*, uint, IDWriteFontFace*,
                float, int, int, DWRITE_SCRIPT_ANALYSIS*, char*,
                DWRITE_TYPOGRAPHIC_FEATURES**, uint*, uint, float*, DWRITE_GLYPH_OFFSET*, int>)lpVtbl[8])(
                    (IDWriteTextAnalyzer*)Unsafe.AsPointer(ref this),
                    textString, clusterMap, textProps, textLength,
                    glyphIndices, glyphProps, glyphCount, fontFace,
                    fontEmSize, isSideways, isRightToLeft, scriptAnalysis, localeName,
                    features, featureRangeLengths, featureRanges, glyphAdvances, glyphOffsets);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetGdiCompatibleGlyphPlacements(
            char* textString,
            ushort* clusterMap,
            DWRITE_SHAPING_TEXT_PROPERTIES* textProps,
            uint textLength,
            ushort* glyphIndices,
            DWRITE_SHAPING_GLYPH_PROPERTIES* glyphProps,
            uint glyphCount,
            IDWriteFontFace* fontFace,
            float fontEmSize,
            float pixelsPerDip,
            DWRITE_MATRIX* transform,
            int useGdiNatural,
            int isSideways,
            int isRightToLeft,
            DWRITE_SCRIPT_ANALYSIS* scriptAnalysis,
            char* localeName,
            DWRITE_TYPOGRAPHIC_FEATURES** features,
            uint* featureRangeLengths,
            uint featureRanges,
            float* glyphAdvances,
            DWRITE_GLYPH_OFFSET* glyphOffsets)
            => ((delegate* unmanaged[Stdcall]<
                IDWriteTextAnalyzer*, char*, ushort*, DWRITE_SHAPING_TEXT_PROPERTIES*, uint,
                ushort*, DWRITE_SHAPING_GLYPH_PROPERTIES*, uint, IDWriteFontFace*,
                float, float, DWRITE_MATRIX*, int, int, int, DWRITE_SCRIPT_ANALYSIS*, char*,
                DWRITE_TYPOGRAPHIC_FEATURES**, uint*, uint, float*, DWRITE_GLYPH_OFFSET*, int>)lpVtbl[9])(
                    (IDWriteTextAnalyzer*)Unsafe.AsPointer(ref this),
                    textString, clusterMap, textProps, textLength,
                    glyphIndices, glyphProps, glyphCount, fontFace,
                    fontEmSize, pixelsPerDip, transform, useGdiNatural, isSideways, isRightToLeft, scriptAnalysis, localeName,
                    features, featureRangeLengths, featureRanges, glyphAdvances, glyphOffsets);
    }
}
