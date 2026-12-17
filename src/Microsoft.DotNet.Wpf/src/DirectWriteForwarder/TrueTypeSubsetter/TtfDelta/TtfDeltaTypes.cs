// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MS.Internal.TtfDelta
{
    internal static class TtfSafeChecks
    {
        internal static int g_fDWFBoundsCheckEnabled = 1;
        internal static int g_fCmapAndSbitOverflowProtectionEnabled = 1;
        internal static int g_fFontSecurityProtectionEnabled = 1;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool TTF_SAFE_CHECKS_ENABLED() => g_fDWFBoundsCheckEnabled != 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool CMAP_SAFE_CHECKS_ENABLED() => g_fCmapAndSbitOverflowProtectionEnabled != 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool FONT_SECURITY_CHECKS_ENABLED() => g_fFontSecurityProtectionEnabled != 0;
    }

    internal static class IntSafe
    {
        internal const int S_OK = 0;
        internal const int INTSAFE_E_ARITHMETIC_OVERFLOW = unchecked((int)0x80070216);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int UShortAdd(ushort usAugend, ushort usAddend, out ushort pusResult)
        {
            ushort result = (ushort)(usAugend + usAddend);
            if (result >= usAugend)
            {
                pusResult = result;
                return S_OK;
            }

            pusResult = ushort.MaxValue;
            return INTSAFE_E_ARITHMETIC_OVERFLOW;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int UIntAdd(uint uAugend, uint uAddend, out uint puResult)
        {
            uint result = unchecked(uAugend + uAddend);
            if (result >= uAugend)
            {
                puResult = result;
                return S_OK;
            }

            puResult = uint.MaxValue;
            return INTSAFE_E_ARITHMETIC_OVERFLOW;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int UIntSub(uint uMinuend, uint uSubtrahend, out uint puResult)
        {
            if (uMinuend >= uSubtrahend)
            {
                puResult = uMinuend - uSubtrahend;
                return S_OK;
            }

            puResult = uint.MaxValue;
            return INTSAFE_E_ARITHMETIC_OVERFLOW;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int UIntMult(uint uMultiplicand, uint uMultiplier, out uint puResult)
        {
            ulong ull = (ulong)uMultiplicand * uMultiplier;
            if (ull <= uint.MaxValue)
            {
                puResult = (uint)ull;
                return S_OK;
            }

            puResult = uint.MaxValue;
            return INTSAFE_E_ARITHMETIC_OVERFLOW;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int UIntAdd32(uint uAugend, uint uAddend, out uint puResult)
            => UIntAdd(uAugend, uAddend, out puResult);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int ULongAdd32(uint ulAugend, uint ulAddend, out uint pulResult)
            => UIntAdd(ulAugend, ulAddend, out pulResult);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int ULongSub32(uint ulMinuend, uint ulSubtrahend, out uint pulResult)
            => UIntSub(ulMinuend, ulSubtrahend, out pulResult);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int ULongMult32(uint ulMultiplicand, uint ulMultiplier, out uint pulResult)
            => UIntMult(ulMultiplicand, ulMultiplier, out pulResult);
    }

    internal static unsafe class Mem
    {
        internal static short Init() => 0;

        internal static void End() { }

        internal static void* Alloc(nuint size)
        {
            try
            {
                return NativeMemory.AllocZeroed(size == 0 ? 1 : size);
            }
            catch (OutOfMemoryException)
            {
                return null;
            }
        }

        internal static void* ReAlloc(void* @base, nuint size)
        {
            if (size == 0)
            {
                if (@base != null)
                {
                    NativeMemory.Free(@base);
                }

                return null;
            }

            try
            {
                return NativeMemory.Realloc(@base, size);
            }
            catch (OutOfMemoryException)
            {
                return null;
            }
        }

        internal static void Free(void* @base)
        {
            if (@base != null)
            {
                NativeMemory.Free(@base);
            }
        }
    }

    internal static class TtfUtil
    {
        internal static short LgFloor(int a)
        {
            if (a == 0)
            {
                return 0;
            }

            int mask = 0x4000;
            short i = 14;
            while ((mask & a) == 0 && i > 0)
            {
                i--;
                mask >>= 1;
            }

            return i;
        }

        internal static ushort Log2(ushort a)
        {
            if (a == 0)
            {
                return 0;
            }

            ushort mask = 0x8000;
            ushort i = 15;
            while ((mask & a) == 0 && i > 0)
            {
                i--;
                mask >>= 1;
            }

            return i;
        }
    }

    internal static class TtfError
    {
        internal const short NO_ERROR = 0;

        internal const short ERR_GENERIC = 1000;
        internal const short ERR_READOUTOFBOUNDS = 1001;
        internal const short ERR_WRITEOUTOFBOUNDS = 1002;
        internal const short ERR_READCONTROL = 1003;
        internal const short ERR_WRITECONTROL = 1004;
        internal const short ERR_MEM = 1005;
        internal const short ERR_FORMAT = 1006;

        internal const short ERR_WOULD_GROW = 1007;
        internal const short ERR_VERSION = 1008;
        internal const short ERR_NO_GLYPHS = 1009;
        internal const short ERR_INVALID_MERGE_FORMATS = 1010;
        internal const short ERR_INVALID_MERGE_CHECKSUMS = 1011;
        internal const short ERR_INVALID_MERGE_NUMGLYPHS = 1012;
        internal const short ERR_INVALID_DELTA_FORMAT = 1013;
        internal const short ERR_NOT_TTC = 1014;
        internal const short ERR_INVALID_TTC_INDEX = 1015;

        internal const short ERR_MISSING_CMAP = 1030;
        internal const short ERR_MISSING_GLYF = 1031;
        internal const short ERR_MISSING_HEAD = 1032;
        internal const short ERR_MISSING_HHEA = 1033;
        internal const short ERR_MISSING_HMTX = 1034;
        internal const short ERR_MISSING_LOCA = 1035;
        internal const short ERR_MISSING_MAXP = 1036;
        internal const short ERR_MISSING_NAME = 1037;
        internal const short ERR_MISSING_POST = 1038;
        internal const short ERR_MISSING_OS2 = 1039;
        internal const short ERR_MISSING_VHEA = 1040;
        internal const short ERR_MISSING_VMTX = 1041;
        internal const short ERR_MISSING_HHEA_OR_VHEA = 1042;
        internal const short ERR_MISSING_HMTX_OR_VMTX = 1043;
        internal const short ERR_MISSING_EBDT = 1044;

        internal const short ERR_INVALID_CMAP = 1060;
        internal const short ERR_INVALID_GLYF = 1061;
        internal const short ERR_INVALID_HEAD = 1062;
        internal const short ERR_INVALID_HHEA = 1063;
        internal const short ERR_INVALID_HMTX = 1064;
        internal const short ERR_INVALID_LOCA = 1065;
        internal const short ERR_INVALID_MAXP = 1066;
        internal const short ERR_INVALID_NAME = 1067;
        internal const short ERR_INVALID_POST = 1068;
        internal const short ERR_INVALID_OS2 = 1069;
        internal const short ERR_INVALID_VHEA = 1070;
        internal const short ERR_INVALID_VMTX = 1071;
        internal const short ERR_INVALID_HHEA_OR_VHEA = 1072;
        internal const short ERR_INVALID_HMTX_OR_VMTX = 1073;

        internal const short ERR_INVALID_TTO = 1080;
        internal const short ERR_INVALID_GSUB = 1081;
        internal const short ERR_INVALID_GPOS = 1082;
        internal const short ERR_INVALID_GDEF = 1083;
        internal const short ERR_INVALID_JSTF = 1084;
        internal const short ERR_INVALID_BASE = 1085;
        internal const short ERR_INVALID_EBLC = 1086;
        internal const short ERR_INVALID_LTSH = 1087;
        internal const short ERR_INVALID_VDMX = 1088;
        internal const short ERR_INVALID_HDMX = 1089;

        internal const short ERR_PARAMETER0 = 1100;
        internal const short ERR_PARAMETER1 = 1101;
        internal const short ERR_PARAMETER2 = 1102;
        internal const short ERR_PARAMETER3 = 1103;
        internal const short ERR_PARAMETER4 = 1104;
        internal const short ERR_PARAMETER5 = 1105;
        internal const short ERR_PARAMETER6 = 1106;
        internal const short ERR_PARAMETER7 = 1107;
        internal const short ERR_PARAMETER8 = 1108;
        internal const short ERR_PARAMETER9 = 1109;
        internal const short ERR_PARAMETER10 = 1110;
        internal const short ERR_PARAMETER11 = 1111;
        internal const short ERR_PARAMETER12 = 1112;
        internal const short ERR_PARAMETER13 = 1113;
        internal const short ERR_PARAMETER14 = 1114;
        internal const short ERR_PARAMETER15 = 1115;
        internal const short ERR_PARAMETER16 = 1116;
    }

    internal static class TtfConst
    {
        internal const byte TTFACC_BYTE = 0x01;
        internal const byte TTFACC_WORD = 0x02;
        internal const byte TTFACC_LONG = 0x04;
        internal const byte TTFACC_DATA = 0x07;
        internal const byte TTFACC_PAD = 0x10;
        internal const byte TTFACC_NO_XLATE = 0x20;

        internal const uint DIRECTORY_ERROR = 0;
        internal const uint DIRECTORY_ENTRY_OFFSET_ERR = 0xFFFFFFFF;

        internal const ushort INVALID_GLYPH_INDEX = 0xFFFF;
        internal const uint INVALID_GLYPH_INDEX_LONG = 0xFFFFFFFF;
        internal const ushort INVALID_CHAR_CODE = 0xFFFF;
        internal const uint DELETETABLETAG = 0x01010101;
        internal const ushort INVALID_NAME_STRING_LENGTH = 0;

        internal const ushort TTFDELTA_SUBSET = 0;
        internal const ushort TTFDELTA_SUBSET1 = 1;
        internal const ushort TTFDELTA_DELTA = 2;
        internal const ushort TTFDELTA_WORKING = 3;
        internal const ushort TTFDELTA_MERGE = 3;

        internal const ushort TTFSUB_LANG_KEEP_ALL = 0;
        internal const ushort TTFDELTA_CHARLIST = 0;
        internal const ushort TTFDELTA_GLYPHLIST = 1;

        internal const ushort TTFSUB_STD_MAC_CHAR_SET = 0;
        internal const ushort TTFSUB_SYMBOL_CHAR_SET = 0;
        internal const ushort TTFSUB_UNICODE_CHAR_SET = 1;
        internal const ushort TTFSUB_SURROGATE_CHAR_SET = 10;
        internal const ushort TTFSUB_DONT_CARE = 0xFFFF;

        internal const ushort TTFSUB_UNICODE_PLATFORMID = 0;
        internal const ushort TTFSUB_APPLE_PLATFORMID = 1;
        internal const ushort TTFSUB_ISO_PLATFORMID = 2;
        internal const ushort TTFSUB_MS_PLATFORMID = 3;
        internal const ushort TTFSUB_NUM_PLATFORMS = 4;

        internal const uint SFNT_OS2_USFIRSTCHAR = 64;

        internal const ushort UNICODE_PLATFORMID = 0;
        internal const ushort APPLE_PLATFORMID = 1;
        internal const ushort ISO_PLATFORMID = 2;
        internal const ushort MS_PLATFORMID = 3;
        internal const ushort NUM_PLATFORMS = 4;

        internal const ushort FORMAT0_CMAP_FORMAT = 0;
        internal const ushort FORMAT4_CMAP_FORMAT = 4;
        internal const ushort FORMAT6_CMAP_FORMAT = 6;
        internal const ushort FORMAT12_CMAP_FORMAT = 12;

        internal const int CMAP_FORMAT0_ARRAYCOUNT = 256;

        internal const int PORTABILITY_FACTOR = 2;

        // Glyf flags
        internal const byte ON_CURVE = 0x01;
        internal const byte X_SHORT = 0x02;
        internal const byte Y_SHORT = 0x04;
        internal const byte REPEAT_FLAG = 0x08;
        internal const byte X_SAME = 0x10;
        internal const byte X_SIGN = 0x10;
        internal const byte Y_SAME = 0x20;
        internal const byte Y_SIGN = 0x20;
        internal const byte GLYF_UNDEF_FLAGS = 0xC0;

        // Composite glyph flags
        internal const ushort ARG_1_AND_2_ARE_WORDS = 0x0001;
        internal const ushort ARGS_ARE_XY_VALUES = 0x0002;
        internal const ushort ROUND_XY_TO_GRID = 0x0004;
        internal const ushort WE_HAVE_A_SCALE = 0x0008;
        internal const ushort NON_OVERLAPPING = 0x0010;
        internal const ushort MORE_COMPONENTS = 0x0020;
        internal const ushort WE_HAVE_AN_X_AND_Y_SCALE = 0x0040;
        internal const ushort WE_HAVE_A_TWO_BY_TWO = 0x0080;
        internal const ushort WE_HAVE_INSTRUCTIONS = 0x0100;
        internal const ushort USE_MY_METRICS = 0x0200;

        internal const short SHORT_OFFSETS = 0;
        internal const short LONG_OFFSETS = 1;

        internal const ushort UNDEF_CHAR_SET = 0;
        internal const ushort STD_MAC_CHAR_SET = 0;
        internal const ushort UGL_CHAR_SET = 1;
        internal const ushort DONT_CARE = 0xFFFF;
        internal const ushort MAC_ENGLISH = 0;
        internal const ushort MS_USENGLISH = 0x0409;

        internal const uint CURRENT_DTTF_VERSION = 0x00010000;
        internal const ushort MS_KERN_FORMAT = 0;

        internal const byte BITMAP_FLAGS_HORIZONTAL = 0x01;
        internal const byte BITMAP_FLAGS_VERTICAL = 0x02;

        // GSUB lookup types
        internal const ushort GSUBSingleLookupType = 1;
        internal const ushort GSUBMultipleLookupType = 2;
        internal const ushort GSUBAlternateLookupType = 3;
        internal const ushort GSUBLigatureLookupType = 4;
        internal const ushort GSUBContextLookupType = 5;

        // Tag strings (4 ASCII bytes)
        internal static ReadOnlySpan<byte> HEAD_TAG => "head"u8;
        internal static ReadOnlySpan<byte> CMAP_TAG => "cmap"u8;
        internal static ReadOnlySpan<byte> GLYF_TAG => "glyf"u8;
        internal static ReadOnlySpan<byte> HHEA_TAG => "hhea"u8;
        internal static ReadOnlySpan<byte> VHEA_TAG => "vhea"u8;
        internal static ReadOnlySpan<byte> HMTX_TAG => "hmtx"u8;
        internal static ReadOnlySpan<byte> VMTX_TAG => "vmtx"u8;
        internal static ReadOnlySpan<byte> LOCA_TAG => "loca"u8;
        internal static ReadOnlySpan<byte> MAXP_TAG => "maxp"u8;
        internal static ReadOnlySpan<byte> NAME_TAG => "name"u8;
        internal static ReadOnlySpan<byte> POST_TAG => "post"u8;
        internal static ReadOnlySpan<byte> OS2_TAG => "OS/2"u8;
        internal static ReadOnlySpan<byte> CVT_TAG => "cvt "u8;
        internal static ReadOnlySpan<byte> FPGM_TAG => "fpgm"u8;
        internal static ReadOnlySpan<byte> HDMX_TAG => "hdmx"u8;
        internal static ReadOnlySpan<byte> KERN_TAG => "kern"u8;
        internal static ReadOnlySpan<byte> LTSH_TAG => "LTSH"u8;
        internal static ReadOnlySpan<byte> PREP_TAG => "prep"u8;
        internal static ReadOnlySpan<byte> PCLT_TAG => "PCLT"u8;
        internal static ReadOnlySpan<byte> VDMX_TAG => "VDMX"u8;
        internal static ReadOnlySpan<byte> GASP_TAG => "gasp"u8;
        internal static ReadOnlySpan<byte> EBLC_TAG => "EBLC"u8;
        internal static ReadOnlySpan<byte> EBDT_TAG => "EBDT"u8;
        internal static ReadOnlySpan<byte> EBSC_TAG => "EBSC"u8;
        internal static ReadOnlySpan<byte> BLOC_TAG => "bloc"u8;
        internal static ReadOnlySpan<byte> BDAT_TAG => "bdat"u8;
        internal static ReadOnlySpan<byte> BSCA_TAG => "bsca"u8;
        internal static ReadOnlySpan<byte> GPOS_TAG => "GPOS"u8;
        internal static ReadOnlySpan<byte> GDEF_TAG => "GDEF"u8;
        internal static ReadOnlySpan<byte> GSUB_TAG => "GSUB"u8;
        internal static ReadOnlySpan<byte> JSTF_TAG => "JSTF"u8;
        internal static ReadOnlySpan<byte> BASE_TAG => "BASE"u8;
        internal static ReadOnlySpan<byte> MORT_TAG => "mort"u8;
        internal static ReadOnlySpan<byte> DTTF_TAG => "dttf"u8;

        // Long tags (big-endian interpreted as uint32)
        internal const uint DTTF_LONG_TAG = 0x64747466;
        internal const uint HHEA_LONG_TAG = 0x68686561;
        internal const uint VHEA_LONG_TAG = 0x76686561;
        internal const uint HMTX_LONG_TAG = 0x686d7478;
        internal const uint VMTX_LONG_TAG = 0x766d7478;
        internal const uint LTSH_LONG_TAG = 0x4c545348;
        internal const uint HDMX_LONG_TAG = 0x68646d78;
        internal const uint LOCA_LONG_TAG = 0x6c6f6361;
        internal const uint MAXP_LONG_TAG = 0x6d617870;
        internal const uint GLYF_LONG_TAG = 0x676c7966;
        internal const uint CMAP_LONG_TAG = 0x636d6170;
        internal const uint EBLC_LONG_TAG = 0x45424c43;
        internal const uint EBDT_LONG_TAG = 0x45424454;
        internal const uint EBSC_LONG_TAG = 0x45425343;
        internal const uint BLOC_LONG_TAG = 0x626c6f63;
        internal const uint BDAT_LONG_TAG = 0x62646174;
        internal const uint BSCA_LONG_TAG = 0x62736361;
        internal const uint HEAD_LONG_TAG = 0x68656164;
        internal const uint OS2_LONG_TAG = 0x4f532f32;
        internal const uint VDMX_LONG_TAG = 0x56444d58;
        internal const uint FPGM_LONG_TAG = 0x6670676d;
        internal const uint PREP_LONG_TAG = 0x70726570;
        internal const uint CVT_LONG_TAG = 0x63767420;
        internal const uint KERN_LONG_TAG = 0x6b65726e;
        internal const uint NAME_LONG_TAG = 0x6e616d65;
        internal const uint POST_LONG_TAG = 0x706f7374;
        internal const uint GASP_LONG_TAG = 0x67617370;
        internal const uint PCLT_LONG_TAG = 0x50434c54;
        internal const uint GPOS_LONG_TAG = 0x47504f53;
        internal const uint GSUB_LONG_TAG = 0x47535542;
        internal const uint GDEF_LONG_TAG = 0x47444546;
        internal const uint JSTF_LONG_TAG = 0x4a535446;
        internal const uint BASE_LONG_TAG = 0x42415345;
        internal const uint COLR_LONG_TAG = 0x434f4c52;
        internal const uint CPAL_LONG_TAG = 0x4350414c;
        internal const uint SVG_LONG_TAG  = 0x53564720;
        internal const uint CBDT_LONG_TAG = 0x43424454;
        internal const uint CBLC_LONG_TAG = 0x43424c43;
        internal const uint SBIX_LONG_TAG = 0x73626978;
        internal const uint TTC_LONG_TAG = 0x74746366;

        // SIZEOF_* constants matching ttff.h (TESTPORT is not defined)
        internal const ushort SIZEOF_TTC_HEADER = 12;
        internal const ushort SIZEOF_OFFSET_TABLE = 12;
        internal const ushort SIZEOF_DIRECTORY = 16;
        internal const ushort SIZEOF_CMAP_HEADER = 4;
        internal const ushort SIZEOF_CMAP_TABLELOC = 8;
        internal const ushort SIZEOF_CMAP_SUBHEADER = 6;
        internal const ushort SIZEOF_CMAP_FORMAT0 = 6;
        internal const ushort SIZEOF_CMAP_FORMAT6 = 10;
        internal const ushort SIZEOF_CMAP_FORMAT4 = 14;
        internal const ushort SIZEOF_FORMAT4_SEGMENTS = 8;
        internal const ushort SIZEOF_CMAP_FORMAT12 = 16;
        internal const ushort SIZEOF_FORMAT12_GROUPS = 12;
        internal const ushort SIZEOF_GLYPH_ID = 2;
        internal const ushort SIZEOF_POST = 32;
        internal const ushort SIZEOF_GLYF_HEADER = 10;
        internal const ushort SIZEOF_COMPOSITE_GLYPH = 1;
        internal const ushort SIZEOF_HEAD = 54;
        internal const ushort SIZEOF_HHEA = 36;
        internal const ushort SIZEOF_LONGHORMETRIC = 4;
        internal const ushort SIZEOF_VHEA = 36;
        internal const ushort SIZEOF_LONGVERMETRIC = 4;
        internal const ushort SIZEOF_XHEA = 36;
        internal const ushort SIZEOF_LONGXMETRIC = 4;
        internal const ushort SIZEOF_LTSH = 4;
        internal const ushort SIZEOF_LTSH_YPELS = 1;
        internal const ushort SIZEOF_MAXP = 32;
        internal const ushort SIZEOF_NAME_RECORD = 12;
        internal const ushort SIZEOF_NAME_HEADER = 6;
        internal const ushort SIZEOF_HDMX_DEVICE_REC = 2;
        internal const ushort SIZEOF_HDMX = 8;
        internal const ushort SIZEOF_VDMXVTABLE = 8;
        internal const ushort SIZEOF_VDMXGROUP = 4;
        internal const ushort SIZEOF_VDMXRATIO = 4;
        internal const ushort SIZEOF_VDMX = 6;
        internal const ushort SIZEOF_DTTF_HEADER = 18;
        internal const ushort SIZEOF_KERN_HEADER = 4;
        internal const ushort SIZEOF_KERN_SUB_HEADER = 8;
        internal const ushort SIZEOF_KERN_FORMAT_0 = 8;
        internal const ushort SIZEOF_KERN_PAIR = 8;
        internal const ushort SIZEOF_SEARCH_PAIRS = 8;
        internal const ushort SIZEOF_OS2_PANOSE = 10;
        internal const ushort SIZEOF_OS2 = 70 + SIZEOF_OS2_PANOSE;
        internal const ushort SIZEOF_NEWOS2 = 78 + SIZEOF_OS2_PANOSE;
        internal const ushort SIZEOF_VERSION2OS2 = 88 + SIZEOF_OS2_PANOSE;
        internal const ushort SIZEOF_MAINOS2 = SIZEOF_VERSION2OS2;
        internal const ushort SIZEOF_EBLCHEADER = 8;
        internal const ushort SIZEOF_SBITLINEMETRICS = 12;
        internal const ushort SIZEOF_BITMAPSIZETABLE = 24 + SIZEOF_SBITLINEMETRICS + SIZEOF_SBITLINEMETRICS;
        internal const ushort SIZEOF_BIGGLYPHMETRICS = 8;
        internal const ushort SIZEOF_SMALLGLYPHMETRICS = 5;
        internal const ushort SIZEOF_INDEXSUBTABLEARRAY = 8;
        internal const ushort SIZEOF_INDEXSUBHEADER = 8;
        internal const ushort SIZEOF_INDEXSUBTABLE1 = SIZEOF_INDEXSUBHEADER;
        internal const ushort SIZEOF_INDEXSUBTABLE2 = 4 + SIZEOF_INDEXSUBHEADER + SIZEOF_BIGGLYPHMETRICS;
        internal const ushort SIZEOF_INDEXSUBTABLE3 = SIZEOF_INDEXSUBHEADER;
        internal const ushort SIZEOF_CODEOFFSETPAIR = 4;
        internal const ushort SIZEOF_INDEXSUBTABLE4 = SIZEOF_INDEXSUBHEADER + 4;
        internal const ushort SIZEOF_INDEXSUBTABLE5 = SIZEOF_INDEXSUBHEADER + 8 + SIZEOF_BIGGLYPHMETRICS;
        internal const ushort SIZEOF_EBDTHEADER = 4;
        internal const ushort SIZEOF_EBDTCOMPONENT = 4;
        internal const ushort SIZEOF_EBDTFORMAT8 = 8;
        internal const ushort SIZEOF_EBDTFORMAT9 = SIZEOF_BIGGLYPHMETRICS + 4;
        internal const ushort SIZEOF_GSUBFEATURE = 4;
        internal const ushort SIZEOF_GSUBFEATURERECORD = 8;
        internal const ushort SIZEOF_GSUBFEATURELIST = 4;
        internal const ushort SIZEOF_GSUBLOOKUP = 6;
        internal const ushort SIZEOF_GSUBLOOKUPLIST = 2;
        internal const ushort SIZEOF_GSUBCOVERAGEFORMAT1 = 4;
        internal const ushort SIZEOF_GSUBRANGERECORD = 8;
        internal const ushort SIZEOF_GSUBCOVERAGEFORMAT2 = 4;
        internal const ushort SIZEOF_GSUBHEADER = 10;
        internal const ushort SIZEOF_GSUBSINGLESUBSTFORMAT1 = 6;
        internal const ushort SIZEOF_GSUBSINGLESUBSTFORMAT2 = 6;
        internal const ushort SIZEOF_GSUBSEQUENCE = 2;
        internal const ushort SIZEOF_GSUBMULTIPLESUBSTFORMAT1 = 6;
        internal const ushort SIZEOF_GSUBALTERNATESET = 2;
        internal const ushort SIZEOF_GSUBALTERNATESUBSTFORMAT1 = 6;
        internal const ushort SIZEOF_GSUBLIGATURE = 4;
        internal const ushort SIZEOF_GSUBLIGATURESET = 2;
        internal const ushort SIZEOF_GSUBLIGATURESUBSTFORMAT1 = 6;
        internal const ushort SIZEOF_GSUBSUBSTLOOKUPRECORD = 4;
        internal const ushort SIZEOF_GSUBSUBRULE = 4;
        internal const ushort SIZEOF_GSUBSUBRULESET = 2;
        internal const ushort SIZEOF_GSUBCONTEXTSUBSTFORMAT1 = 6;
        internal const ushort SIZEOF_GSUBSUBCLASSRULE = 4;
        internal const ushort SIZEOF_GSUBSUBCLASSSET = 2;
        internal const ushort SIZEOF_GSUBCONTEXTSUBSTFORMAT2 = 8;
        internal const ushort SIZEOF_GSUBCONTEXTSUBSTFORMAT3 = 6;
        internal const ushort SIZEOF_JSTFSCRIPTRECORD = 8;
        internal const ushort SIZEOF_JSTFHEADER = 8;
        internal const ushort SIZEOF_JSTFLANGSYSRECORD = 8;
        internal const ushort SIZEOF_JSTFSCRIPT = 8;
        internal const ushort SIZEOF_JSTFEXTENDERGLYPH = 2;
        internal const ushort SIZEOF_BASEHEADER = 8;
        internal const ushort SIZEOF_BASEAXIS = 4;
        internal const ushort SIZEOF_BASESCRIPTRECORD = 8;
        internal const ushort SIZEOF_BASESCRIPTLIST = 4;
        internal const ushort SIZEOF_BASELANGSYSRECORD = 8;
        internal const ushort SIZEOF_BASESCRIPT = 8;
        internal const ushort SIZEOF_BASEVALUES = 4;
        internal const ushort SIZEOF_BASEFEATMINMAXRECORD = 8;
        internal const ushort SIZEOF_BASEMINMAX = 8;
        internal const ushort SIZEOF_BASECOORDFORMAT2 = 8;
        internal const ushort SIZEOF_MORTBINSRCHHEADER = 10;
        internal const ushort SIZEOF_MORTLOOKUPSINGLE = 4;
        internal const ushort SIZEOF_MORTHEADER = 66;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct TTFACC_FILEBUFFERINFO
    {
        public byte* puchBuffer;
        public uint ulBufferSize;
        public uint ulOffsetTableOffset;
        public delegate*<void*, nuint, void*> lpfnReAllocate;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TTC_HEADER
    {
        public uint TTCTag;
        public uint version;
        public uint DirectoryCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OFFSET_TABLE
    {
        public uint version;
        public ushort numTables;
        public ushort searchRange;
        public ushort entrySelector;
        public ushort rangeShift;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DIRECTORY
    {
        public uint tag;
        public uint checkSum;
        public uint offset;
        public uint length;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CMAP_HEADER
    {
        public ushort versionNumber;
        public ushort numTables;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CMAP_TABLELOC
    {
        public ushort platformID;
        public ushort encodingID;
        public uint offset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CMAP_SUBHEADER_GEN
    {
        public ushort format;
        public uint length;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CMAP_SUBHEADER
    {
        public ushort format;
        public ushort length;
        public ushort revision;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct CMAP_FORMAT0
    {
        public ushort format;
        public ushort length;
        public ushort revision;
        public fixed byte glyphIndexArray[TtfConst.CMAP_FORMAT0_ARRAYCOUNT];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CMAP_FORMAT6
    {
        public ushort format;
        public ushort length;
        public ushort revision;
        public ushort firstCode;
        public ushort entryCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CMAP_FORMAT4
    {
        public ushort format;
        public ushort length;
        public ushort revision;
        public ushort segCountX2;
        public ushort searchRange;
        public ushort entrySelector;
        public ushort rangeShift;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FORMAT4_SEGMENTS
    {
        public ushort endCount;
        public ushort startCount;
        public short idDelta;
        public ushort idRangeOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CMAP_FORMAT12
    {
        public ushort format;
        public ushort revision;
        public uint length;
        public uint language;
        public uint nGroups;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FORMAT12_GROUPS
    {
        public uint startCharCode;
        public uint endCharCode;
        public uint startGlyphCode;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct POST
    {
        public uint formatType;
        public uint italicAngle;
        public short underlinePos;
        public short underlineThickness;
        public uint isFixedPitch;
        public uint minMemType42;
        public uint maxMemType42;
        public uint minMemType1;
        public uint maxMemType1;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GLYF_HEADER
    {
        public short numberOfContours;
        public short xMin;
        public short yMin;
        public short xMax;
        public short yMax;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct HEAD
    {
        public uint version;
        public uint fontRevision;
        public uint checkSumAdjustment;
        public uint magicNumber;
        public ushort flags;
        public ushort unitsPerEm;
        public fixed int created[2];
        public fixed int modified[2];
        public short xMin;
        public short yMin;
        public short xMax;
        public short yMax;
        public ushort macStyle;
        public ushort lowestRecPPEM;
        public short fontDirectionHint;
        public short indexToLocFormat;
        public short glyphDataFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct HHEA
    {
        public uint version;
        public short Ascender;
        public short Descender;
        public short LineGap;
        public ushort advanceWidthMax;
        public short minLeftSideBearing;
        public short minRightSideBearing;
        public short xMaxExtent;
        public short caretSlopeRise;
        public short caretSlopeRun;
        public short reserved1;
        public short reserved2;
        public short reserved3;
        public short reserved4;
        public short reserved5;
        public short metricDataFormat;
        public ushort numLongMetrics;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LONGHORMETRIC
    {
        public ushort advanceWidth;
        public short lsb;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct VHEA
    {
        public uint version;
        public short Ascender;
        public short Descender;
        public short LineGap;
        public ushort advanceHeightMax;
        public short minTopSideBearing;
        public short minBottomSideBearing;
        public short yMaxExtent;
        public short caretSlopeRise;
        public short caretSlopeRun;
        public short caretOffset;
        public short reserved2;
        public short reserved3;
        public short reserved4;
        public short reserved5;
        public short metricDataFormat;
        public ushort numLongMetrics;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LONGVERMETRIC
    {
        public ushort advanceHeight;
        public short tsb;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct XHEA
    {
        public uint version;
        public short Ascender;
        public short Descender;
        public short LineGap;
        public ushort advanceXMax;
        public short minLeftTopSideBearing;
        public short minRightBottomSideBearing;
        public short xyMaxExtent;
        public short caretSlopeRise;
        public short caretSlopeRun;
        public short caretOffset;
        public short reserved2;
        public short reserved3;
        public short reserved4;
        public short reserved5;
        public short metricDataFormat;
        public ushort numLongMetrics;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LONGXMETRIC
    {
        public ushort advanceX;
        public short xsb;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LTSH
    {
        public ushort version;
        public ushort numGlyphs;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MAXP
    {
        public uint version;
        public ushort numGlyphs;
        public ushort maxPoints;
        public ushort maxContours;
        public ushort maxCompositePoints;
        public ushort maxCompositeContours;
        public ushort maxElements;
        public ushort maxTwilightPoints;
        public ushort maxStorage;
        public ushort maxFunctionDefs;
        public ushort maxInstructionDefs;
        public ushort maxStackElements;
        public ushort maxSizeOfInstructions;
        public ushort maxComponentElements;
        public ushort maxComponentDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NAME_RECORD
    {
        public ushort platformID;
        public ushort encodingID;
        public ushort languageID;
        public ushort nameID;
        public ushort stringLength;
        public ushort stringOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct NAMERECORD
    {
        // First 6 fields MUST match NAME_RECORD layout exactly for ReadGeneric/WriteGeneric.
        public ushort platformID;
        public ushort encodingID;
        public ushort languageID;
        public ushort nameID;
        public ushort stringLength;
        public ushort stringOffset;
        public ushort bStringWritten;
        public byte* pNameString;
        public byte* pNewNameString;
        public int bDeleteString;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NAME_HEADER
    {
        public ushort formatSelector;
        public ushort numNameRecords;
        public ushort offsetToStringStorage;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct HDMX_DEVICE_REC
    {
        public byte pixelSize;
        public byte maxWidth;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct HDMX
    {
        public ushort formatVersion;
        public short numDeviceRecords;
        public int sizeDeviceRecord;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct VDMXvTable
    {
        public ushort yPelHeight;
        public short yMax;
        public short yMin;
        public short PadForRISC;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct VDMXGroup
    {
        public ushort recs;
        public byte startSize;
        public byte endSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct VDMXRatio
    {
        public byte bCharSet;
        public byte xRatio;
        public byte yStartRatio;
        public byte yEndRatio;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct VDMX
    {
        public ushort version;
        public ushort numRecs;
        public ushort numRatios;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DTTF_HEADER
    {
        public uint version;
        public uint checkSum;
        public ushort originalNumGlyphs;
        public ushort maxGlyphIndexUsed;
        public ushort format;
        public ushort fflags;
        public ushort glyphCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KERN_HEADER
    {
        public ushort format;
        public ushort nTables;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KERN_SUB_HEADER
    {
        public ushort format;
        public ushort length;
        public ushort coverage;
        public short PadForRISC;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KERN_FORMAT_0
    {
        public ushort nPairs;
        public ushort searchRange;
        public ushort entrySelector;
        public ushort rangeShift;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KERN_PAIR
    {
        public ushort left;
        public ushort right;
        public short value;
        public short PadForRISC;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SEARCH_PAIRS
    {
        public uint leftAndRight;
        public short value;
        public short PadForRISC;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct OS2
    {
        public ushort usVersion;
        public short xAvgCharWidth;
        public ushort usWeightClass;
        public ushort usWidthClass;
        public short fsTypeFlags;
        public short ySubscriptXSize;
        public short ySubscriptYSize;
        public short ySubscriptXOffset;
        public short ySubscriptYOffset;
        public short ySuperscriptXSize;
        public short ySuperscriptYSize;
        public short ySuperscriptXOffset;
        public short ySuperscriptYOffset;
        public short yStrikeoutSize;
        public short yStrikeoutPosition;
        public short sFamilyClass;
        public fixed byte panose[10];
        public short PadForRISC;
        public fixed uint ulCharRange[4];
        public fixed sbyte achVendID[4];
        public ushort fsSelection;
        public ushort usFirstCharIndex;
        public ushort usLastCharIndex;
        public short sTypoAscender;
        public short sTypoDescender;
        public short sTypoLineGap;
        public ushort usWinAscent;
        public ushort usWinDescent;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct NEWOS2
    {
        public ushort usVersion;
        public short xAvgCharWidth;
        public ushort usWeightClass;
        public ushort usWidthClass;
        public short fsTypeFlags;
        public short ySubscriptXSize;
        public short ySubscriptYSize;
        public short ySubscriptXOffset;
        public short ySubscriptYOffset;
        public short ySuperscriptXSize;
        public short ySuperscriptYSize;
        public short ySuperscriptXOffset;
        public short ySuperscriptYOffset;
        public short yStrikeoutSize;
        public short yStrikeoutPosition;
        public short sFamilyClass;
        public fixed byte panose[10];
        public short PadForRISC;
        public uint ulUnicodeRange1;
        public uint ulUnicodeRange2;
        public uint ulUnicodeRange3;
        public uint ulUnicodeRange4;
        public fixed sbyte achVendID[4];
        public ushort fsSelection;
        public ushort usFirstCharIndex;
        public ushort usLastCharIndex;
        public short sTypoAscender;
        public short sTypoDescender;
        public short sTypoLineGap;
        public ushort usWinAscent;
        public ushort usWinDescent;
        public uint ulCodePageRange1;
        public uint ulCodePageRange2;
    }

    // MAINOS2 == VERSION2OS2
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct VERSION2OS2
    {
        public ushort usVersion;
        public short xAvgCharWidth;
        public ushort usWeightClass;
        public ushort usWidthClass;
        public short fsTypeFlags;
        public short ySubscriptXSize;
        public short ySubscriptYSize;
        public short ySubscriptXOffset;
        public short ySubscriptYOffset;
        public short ySuperscriptXSize;
        public short ySuperscriptYSize;
        public short ySuperscriptXOffset;
        public short ySuperscriptYOffset;
        public short yStrikeoutSize;
        public short yStrikeoutPosition;
        public short sFamilyClass;
        public fixed byte panose[10];
        public short PadForRISC;
        public uint ulUnicodeRange1;
        public uint ulUnicodeRange2;
        public uint ulUnicodeRange3;
        public uint ulUnicodeRange4;
        public fixed sbyte achVendID[4];
        public ushort fsSelection;
        public ushort usFirstCharIndex;
        public ushort usLastCharIndex;
        public short sTypoAscender;
        public short sTypoDescender;
        public short sTypoLineGap;
        public ushort usWinAscent;
        public ushort usWinDescent;
        public uint ulCodePageRange1;
        public uint ulCodePageRange2;
        public short sxHeight;
        public short sCapHeight;
        public ushort usDefaultChar;
        public ushort usBreakChar;
        public ushort usMaxLookups;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EBLCHEADER
    {
        public uint fxVersion;
        public uint ulNumSizes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SBITLINEMETRICS
    {
        public sbyte cAscender;
        public sbyte cDescender;
        public byte byWidthMax;
        public sbyte cCaretSlopeNumerator;
        public sbyte cCaretSlopeDenominator;
        public sbyte cCaretOffset;
        public sbyte cMinOriginSB;
        public sbyte cMinAdvanceSB;
        public sbyte cMaxBeforeBL;
        public sbyte cMinAfterBL;
        public sbyte cPad1;
        public sbyte cPad2;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BITMAPSIZETABLE
    {
        public uint ulIndexSubTableArrayOffset;
        public uint ulIndexTablesSize;
        public uint ulNumberOfIndexSubTables;
        public uint ulColorRef;
        public SBITLINEMETRICS hori;
        public SBITLINEMETRICS vert;
        public ushort usStartGlyphIndex;
        public ushort usEndGlyphIndex;
        public byte byPpemX;
        public byte byPpemY;
        public byte byBitDepth;
        public sbyte fFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BIGGLYPHMETRICS
    {
        public byte byHeight;
        public byte byWidth;
        public sbyte cHoriBearingX;
        public sbyte cHoriBearingY;
        public byte byHoriAdvance;
        public sbyte cVertBearingX;
        public sbyte cVertBearingY;
        public byte byVertAdvance;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SMALLGLYPHMETRICS
    {
        public byte byHeight;
        public byte byWidth;
        public sbyte cBearingX;
        public sbyte cBearingY;
        public byte byAdvance;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct INDEXSUBTABLEARRAY
    {
        public ushort usFirstGlyphIndex;
        public ushort usLastGlyphIndex;
        public uint ulAdditionalOffsetToIndexSubtable;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct INDEXSUBHEADER
    {
        public ushort usIndexFormat;
        public ushort usImageFormat;
        public uint ulImageDataOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct INDEXSUBTABLE1
    {
        public INDEXSUBHEADER header;
        public fixed uint aulOffsetArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct INDEXSUBTABLE2
    {
        public INDEXSUBHEADER header;
        public uint ulImageSize;
        public BIGGLYPHMETRICS bigMetrics;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct INDEXSUBTABLE3
    {
        public INDEXSUBHEADER header;
        public fixed ushort ausOffsetArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CODEOFFSETPAIR
    {
        public ushort usGlyphCode;
        public ushort usOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct INDEXSUBTABLE4
    {
        public INDEXSUBHEADER header;
        public uint ulNumGlyphs;
        public CODEOFFSETPAIR glyphArray;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct INDEXSUBTABLE5
    {
        public INDEXSUBHEADER header;
        public uint ulImageSize;
        public BIGGLYPHMETRICS bigMetrics;
        public uint ulNumGlyphs;
        public fixed ushort ausGlyphCodeArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EBDTHEADER
    {
        public uint fxVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EBDTCOMPONENT
    {
        public ushort glyphCode;
        public sbyte xOffset;
        public sbyte yOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EBDTFORMAT8
    {
        public byte byHeight;
        public byte byWidth;
        public sbyte cBearingX;
        public sbyte cBearingY;
        public byte byAdvance;
        public byte pad;
        public ushort numComponents;
        public EBDTCOMPONENT componentArray;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EBDTFORMAT9
    {
        public BIGGLYPHMETRICS bigMetrics;
        public ushort numComponents;
        public short PadForRISC;
        public EBDTCOMPONENT componentArray;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBFEATURE
    {
        public ushort FeatureParamsOffset;
        public ushort FeatureLookupCount;
        public fixed ushort LookupListIndexArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GSUBFEATURERECORD
    {
        public uint Tag;
        public ushort FeatureOffset;
        public short PadForRISC;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GSUBFEATURELIST
    {
        public ushort FeatureCount;
        public short PadForRISC;
        public GSUBFEATURERECORD FeatureRecordArray;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBLOOKUP
    {
        public ushort LookupType;
        public ushort LookupFlag;
        public ushort SubTableCount;
        public fixed ushort SubstTableOffsetArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBLOOKUPLIST
    {
        public ushort LookupCount;
        public fixed ushort LookupTableOffsetArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBCOVERAGEFORMAT1
    {
        public ushort Format;
        public ushort GlyphCount;
        public fixed ushort GlyphIDArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GSUBRANGERECORD
    {
        public ushort RangeStart;
        public ushort RangeEnd;
        public ushort StartCoverageIndex;
        public short PadForRISC;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GSUBCOVERAGEFORMAT2
    {
        public ushort Format;
        public ushort CoverageRangeCount;
        public GSUBRANGERECORD RangeRecordArray;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GSUBHEADER
    {
        public uint Version;
        public ushort ScriptListOffset;
        public ushort FeatureListOffset;
        public ushort LookupListOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GSUBSINGLESUBSTFORMAT1
    {
        public ushort Format;
        public ushort CoverageOffset;
        public short DeltaGlyphID;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBSINGLESUBSTFORMAT2
    {
        public ushort Format;
        public ushort CoverageOffset;
        public ushort GlyphCount;
        public fixed ushort GlyphIDArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBSEQUENCE
    {
        public ushort SequenceGlyphCount;
        public fixed ushort GlyphIDArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBMULTIPLESUBSTFORMAT1
    {
        public ushort Format;
        public ushort CoverageOffset;
        public ushort SequenceCount;
        public fixed ushort SequenceOffsetArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBALTERNATESET
    {
        public ushort GlyphCount;
        public fixed ushort GlyphIDArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBALTERNATESUBSTFORMAT1
    {
        public ushort Format;
        public ushort CoverageOffset;
        public ushort AlternateSetCount;
        public fixed ushort AlternateSetOffsetArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBLIGATURE
    {
        public ushort GlyphID;
        public ushort LigatureCompCount;
        public fixed ushort GlyphIDArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBLIGATURESET
    {
        public ushort LigatureCount;
        public fixed ushort LigatureOffsetArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBLIGATURESUBSTFORMAT1
    {
        public ushort Format;
        public ushort CoverageOffset;
        public ushort LigatureSetCount;
        public fixed ushort LigatureSetOffsetArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GSUBSUBSTLOOKUPRECORD
    {
        public ushort SequenceIndex;
        public ushort LookupListIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBSUBRULE
    {
        public ushort SubRuleGlyphCount;
        public ushort SubRuleSubstCount;
        public fixed ushort GlyphIDArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBSUBRULESET
    {
        public ushort SubRuleCount;
        public fixed ushort SubRuleOffsetArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBCONTEXTSUBSTFORMAT1
    {
        public ushort Format;
        public ushort CoverageOffset;
        public ushort SubRuleSetCount;
        public fixed ushort SubRuleSetOffsetArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBSUBCLASSRULE
    {
        public ushort SubClassRuleGlyphCount;
        public ushort SubClassRuleSubstCount;
        public fixed ushort ClassArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBSUBCLASSSET
    {
        public ushort SubClassRuleCount;
        public fixed ushort SubClassRuleOffsetArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBCONTEXTSUBSTFORMAT2
    {
        public ushort Format;
        public ushort CoverageOffset;
        public ushort ClassDefOffset;
        public ushort SubClassSetCount;
        public fixed ushort SubClassSetOffsetArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GSUBCONTEXTSUBSTFORMAT3
    {
        public ushort Format;
        public ushort GlyphCount;
        public ushort SubstCount;
        public fixed ushort CoverageOffsetArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct JSTFSCRIPTRECORD
    {
        public uint Tag;
        public ushort JstfScriptOffset;
        public short PadForRISC;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct JSTFHEADER
    {
        public uint Version;
        public ushort ScriptCount;
        public short PadForRISC;
        public JSTFSCRIPTRECORD ScriptRecordArray;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct JSTFLANGSYSRECORD
    {
        public uint Tag;
        public ushort LangSysOffset;
        public short PadForRISC;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct JSTFSCRIPT
    {
        public ushort ExtenderGlyphOffset;
        public ushort LangSysOffset;
        public ushort LangSysCount;
        public short PadForRISC;
        public JSTFLANGSYSRECORD LangSysRecordArray;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct JSTFEXTENDERGLYPH
    {
        public ushort ExtenderGlyphCount;
        public fixed ushort GlyphIDArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BASEHEADER
    {
        public uint version;
        public ushort HorizAxisOffset;
        public ushort VertAxisOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BASEAXIS
    {
        public ushort BaseTagListOffset;
        public ushort BaseScriptListOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BASESCRIPTRECORD
    {
        public uint Tag;
        public ushort BaseScriptOffset;
        public short PadForRISC;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BASESCRIPTLIST
    {
        public ushort BaseScriptCount;
        public short PadForRISC;
        public BASESCRIPTRECORD BaseScriptRecordArray;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BASELANGSYSRECORD
    {
        public uint Tag;
        public ushort MinMaxOffset;
        public short PadForRISC;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BASESCRIPT
    {
        public ushort BaseValuesOffset;
        public ushort MinMaxOffset;
        public ushort BaseLangSysCount;
        public short PadForRISC;
        public BASELANGSYSRECORD BaseLangSysRecordArray;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct BASEVALUES
    {
        public ushort DefaultIndex;
        public ushort BaseCoordCount;
        public fixed ushort BaseCoordOffsetArray[1];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BASEFEATMINMAXRECORD
    {
        public uint Tag;
        public ushort MinCoordOffset;
        public ushort MaxCoordOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BASEMINMAX
    {
        public ushort MinCoordOffset;
        public ushort MaxCoordOffset;
        public ushort FeatMinMaxCount;
        public short PadForRISC;
        public BASEFEATMINMAXRECORD FeatMinMaxRecordArray;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BASECOORDFORMAT2
    {
        public ushort Format;
        public ushort Coord;
        public ushort GlyphID;
        public ushort BaseCoordPoint;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MORTBINSRCHHEADER
    {
        public ushort entrySize;
        public ushort nEntries;
        public ushort searchRange;
        public ushort entrySelector;
        public ushort rangeShift;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MORTLOOKUPSINGLE
    {
        public ushort glyphid1;
        public ushort glyphid2;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct MORTHEADER
    {
        public fixed byte constants1[12];
        public uint length1;
        public fixed byte constants2[16];
        public fixed byte constants3[16];
        public fixed byte constants4[8];
        public ushort length2;
        public fixed byte constants5[8];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CHAR_GLYPH_MAP_LIST
    {
        public ushort usCharCode;
        public ushort usGlyphIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CHAR_GLYPH_MAP_LIST_EX
    {
        public uint ulCharCode;
        public uint ulGlyphIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GLYF_HEAD_BBOX
    {
        public short xMin;
        public short yMin;
        public short xMax;
        public short yMax;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GLYF_L_X_BBOX
    {
        public short xMin;
        public short xMax;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GLYF_L_Y_BBOX
    {
        public short yMin;
        public short yMax;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GLYF_T_BBOX
    {
        public short xMin;
        public short yMin;
        public short xMax;
        public short yMax;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GLYF_STATS
    {
        public ushort usnPoints;
        public ushort usnContours;
        public ushort usnCompositePoints;
        public ushort usnCompositeContours;
        public ushort usnSizeOfInstructions;
        public ushort usnComponentElements;
        public ushort usnComponentDepth;
        public GLYF_T_BBOX BBox;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GLYPHBBOX
    {
        public uint ulLocaOffset;
        public uint ulGlyfOffset;
        public ushort usIdxToLocFmt;
        public uint* aulLoca;
        public ushort usnMaxGlyphs;
        public GLYF_T_BBOX* aGlyphBBox;
    }
}
