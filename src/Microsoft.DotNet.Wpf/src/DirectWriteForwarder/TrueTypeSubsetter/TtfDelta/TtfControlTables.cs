// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using static MS.Internal.TtfDelta.TtfConst;

namespace MS.Internal.TtfDelta
{
    internal static class TtfControlTables
    {
        private const byte B = TTFACC_BYTE;
        private const byte W = TTFACC_WORD;
        private const byte L = TTFACC_LONG;
        private const byte WP = TTFACC_WORD | TTFACC_PAD;
        private const byte LNX = TTFACC_LONG | TTFACC_NO_XLATE;

        internal static readonly byte[] BYTE_CONTROL = [1, B];
        internal static readonly byte[] WORD_CONTROL = [1, W];
        internal static readonly byte[] LONG_CONTROL = [1, L];

        internal static readonly byte[] TTC_HEADER_CONTROL = [3, L, L, L];
        internal static readonly byte[] OFFSET_TABLE_CONTROL = [5, L, W, W, W, W];
        internal static readonly byte[] DIRECTORY_CONTROL = [4, L, L, L, L];
        internal static readonly byte[] DIRECTORY_NO_XLATE_CONTROL = [4, LNX, LNX, LNX, LNX];

        internal static readonly byte[] CMAP_HEADER_CONTROL = [2, W, W];
        internal static readonly byte[] CMAP_TABLELOC_CONTROL = [3, W, W, L];
        internal static readonly byte[] CMAP_SUBHEADER_CONTROL = [3, W, W, W];
        internal static readonly byte[] CMAP_FORMAT0_CONTROL = [3, W, W, W];
        internal static readonly byte[] CMAP_FORMAT6_CONTROL = [5, W, W, W, W, W];
        internal static readonly byte[] CMAP_FORMAT4_CONTROL = [7, W, W, W, W, W, W, W];
        internal static readonly byte[] FORMAT4_SEGMENTS_CONTROL = [4, W, W, W, W];
        internal static readonly byte[] CMAP_FORMAT12_CONTROL = [5, W, W, L, L, L];
        internal static readonly byte[] FORMAT12_GROUPS_CONTROL = [3, L, L, L];

        internal static readonly byte[] POST_CONTROL = [9, L, L, W, W, L, L, L, L, L];
        internal static readonly byte[] GLYF_HEADER_CONTROL = [5, W, W, W, W, W];
        internal static readonly byte[] SIMPLE_GLYPH_CONTROL = [5, W, W, B, B, B];
        internal static readonly byte[] COMPOSITE_GLYPH_CONTROL = [1, B];

        internal static readonly byte[] HEAD_CONTROL = [19, L, L, L, L, W, W, L, L, L, L, W, W, W, W, W, W, W, W, W];
        internal static readonly byte[] HHEA_CONTROL = [17, L, W, W, W, W, W, W, W, W, W, W, W, W, W, W, W, W];
        internal static readonly byte[] LONGHORMETRIC_CONTROL = [2, W, W];
        internal static readonly byte[] LSB_CONTROL = [1, W];
        internal static readonly byte[] VHEA_CONTROL = [17, L, W, W, W, W, W, W, W, W, W, W, W, W, W, W, W, W];
        internal static readonly byte[] LONGVERMETRIC_CONTROL = [2, W, W];
        internal static readonly byte[] XHEA_CONTROL = [17, L, W, W, W, W, W, W, W, W, W, W, W, W, W, W, W, W];
        internal static readonly byte[] LONGXMETRIC_CONTROL = [2, W, W];
        internal static readonly byte[] XSB_CONTROL = [1, W];
        internal static readonly byte[] TSB_CONTROL = [1, W];
        internal static readonly byte[] LTSH_CONTROL = [2, W, W];
        internal static readonly byte[] MAXP_CONTROL = [15, L, W, W, W, W, W, W, W, W, W, W, W, W, W, W];

        internal static readonly byte[] NAME_RECORD_CONTROL = [6, W, W, W, W, W, W];
        internal static readonly byte[] NAME_HEADER_CONTROL = [3, W, W, W];

        internal static readonly byte[] HDMX_DEVICE_REC_CONTROL = [2, B, B];
        internal static readonly byte[] HDMX_CONTROL = [3, W, W, L];

        internal static readonly byte[] VDMXVTABLE_CONTROL = [4, W, W, W, WP];
        internal static readonly byte[] VDMXGROUP_CONTROL = [3, W, B, B];
        internal static readonly byte[] VDMXRATIO_CONTROL = [4, B, B, B, B];
        internal static readonly byte[] VDMX_CONTROL = [3, W, W, W];

        internal static readonly byte[] DTTF_HEADER_CONTROL = [7, L, L, W, W, W, W, W];

        internal static readonly byte[] KERN_HEADER_CONTROL = [2, W, W];
        internal static readonly byte[] KERN_SUB_HEADER_CONTROL = [4, W, W, W, WP];
        internal static readonly byte[] KERN_FORMAT_0_CONTROL = [4, W, W, W, W];
        internal static readonly byte[] KERN_PAIR_CONTROL = [4, W, W, W, WP];
        internal static readonly byte[] SEARCH_PAIRS_CONTROL = [3, L, W, WP];

        internal static readonly byte[] OS2_PANOSE_CONTROL = [10, B, B, B, B, B, B, B, B, B, B];

        internal static readonly byte[] OS2_CONTROL =
        [
            43,
            W, W, W, W, W, W, W, W, W, W, W, W, W, W, W, W,
            B, B, B, B, B, B, B, B, B, B,
            WP,
            L, L, L, L,
            B, B, B, B,
            W, W, W, W, W, W, W, W
        ];

        internal static readonly byte[] NEWOS2_CONTROL =
        [
            45,
            W, W, W, W, W, W, W, W, W, W, W, W, W, W, W, W,
            B, B, B, B, B, B, B, B, B, B,
            WP,
            L, L, L, L,
            B, B, B, B,
            W, W, W, W, W, W, W, W,
            L, L
        ];

        internal static readonly byte[] VERSION2OS2_CONTROL =
        [
            50,
            W, W, W, W, W, W, W, W, W, W, W, W, W, W, W, W,
            B, B, B, B, B, B, B, B, B, B,
            WP,
            L, L, L, L,
            B, B, B, B,
            W, W, W, W, W, W, W, W,
            L, L,
            W, W, W, W, W
        ];

        internal static readonly byte[] EBLCHEADER_CONTROL = [2, L, L];
        internal static readonly byte[] SBITLINEMETRICS_CONTROL = [12, B, B, B, B, B, B, B, B, B, B, B, B];
        internal static readonly byte[] BITMAPSIZETABLE_CONTROL =
        [
            34,
            L, L, L, L,
            B, B, B, B, B, B, B, B, B, B, B, B,
            B, B, B, B, B, B, B, B, B, B, B, B,
            W, W, B, B, B, B
        ];

        internal static readonly byte[] BIGGLYPHMETRICS_CONTROL = [8, B, B, B, B, B, B, B, B];
        internal static readonly byte[] SMALLGLYPHMETRICS_CONTROL = [5, B, B, B, B, B];
        internal static readonly byte[] INDEXSUBTABLEARRAY_CONTROL = [3, W, W, L];
        internal static readonly byte[] INDEXSUBHEADER_CONTROL = [3, W, W, L];
        internal static readonly byte[] INDEXSUBTABLE1_CONTROL = [3, W, W, L];
        internal static readonly byte[] INDEXSUBTABLE2_CONTROL = [12, W, W, L, L, B, B, B, B, B, B, B, B];
        internal static readonly byte[] INDEXSUBTABLE3_CONTROL = [3, W, W, L];
        internal static readonly byte[] CODEOFFSETPAIR_CONTROL = [2, W, W];
        internal static readonly byte[] INDEXSUBTABLE4_CONTROL = [4, W, W, L, L];
        internal static readonly byte[] INDEXSUBTABLE5_CONTROL = [13, W, W, L, L, B, B, B, B, B, B, B, B, L];

        internal static readonly byte[] EBDTHEADER_CONTROL = [1, L];
        internal static readonly byte[] EBDTHEADERNOXLATENOPAD_CONTROL = [1, LNX];
        internal static readonly byte[] EBDTCOMPONENT_CONTROL = [3, W, B, B];
        internal static readonly byte[] EBDTFORMAT8SIZE_CONTROL = [7, B, B, B, B, B, B, W];
        internal static readonly byte[] EBDTFORMAT9_CONTROL = [10, B, B, B, B, B, B, B, B, W, WP];

        internal static readonly byte[] GSUBFEATURE_CONTROL = [3, W, W, W];
        internal static readonly byte[] GSUBFEATURERECORD_CONTROL = [3, L, W, WP];
        internal static readonly byte[] GSUBFEATURELIST_CONTROL = [2, W, WP];
        internal static readonly byte[] GSUBLOOKUP_CONTROL = [3, W, W, W];
        internal static readonly byte[] GSUBLOOKUPLIST_CONTROL = [1, W];
        internal static readonly byte[] GSUBCOVERAGEFORMAT1_CONTROL = [2, W, W];
        internal static readonly byte[] GSUBRANGERECORD_CONTROL = [4, W, W, W, WP];
        internal static readonly byte[] GSUBCOVERAGEFORMAT2_CONTROL = [2, W, W];
        internal static readonly byte[] GSUBHEADER_CONTROL = [4, L, W, W, W];
        internal static readonly byte[] GSUBSINGLESUBSTFORMAT1_CONTROL = [3, W, W, W];
        internal static readonly byte[] GSUBSINGLESUBSTFORMAT2_CONTROL = [3, W, W, W];
        internal static readonly byte[] GSUBSEQUENCE_CONTROL = [1, W];
        internal static readonly byte[] GSUBMULTIPLESUBSTFORMAT1_CONTROL = [3, W, W, W];
        internal static readonly byte[] GSUBALTERNATESET_CONTROL = [1, W];
        internal static readonly byte[] GSUBALTERNATESUBSTFORMAT1_CONTROL = [3, W, W, W];
        internal static readonly byte[] GSUBLIGATURE_CONTROL = [2, W, W];
        internal static readonly byte[] GSUBLIGATURESET_CONTROL = [1, W];
        internal static readonly byte[] GSUBLIGATURESUBSTFORMAT1_CONTROL = [3, W, W, W];
        internal static readonly byte[] GSUBSUBSTLOOKUPRECORD_CONTROL = [2, W, W];
        internal static readonly byte[] GSUBSUBRULE_CONTROL = [2, W, W];
        internal static readonly byte[] GSUBSUBRULESET_CONTROL = [1, W];
        internal static readonly byte[] GSUBCONTEXTSUBSTFORMAT1_CONTROL = [3, W, W, W];
        internal static readonly byte[] GSUBSUBCLASSRULE_CONTROL = [2, W, W];
        internal static readonly byte[] GSUBSUBCLASSSET_CONTROL = [1, W];
        internal static readonly byte[] GSUBCONTEXTSUBSTFORMAT2_CONTROL = [4, W, W, W, W];
        internal static readonly byte[] GSUBCONTEXTSUBSTFORMAT3_CONTROL = [3, W, W, W];

        internal static readonly byte[] JSTFSCRIPTRECORD_CONTROL = [3, L, W, WP];
        internal static readonly byte[] JSTFHEADER_CONTROL = [3, L, W, WP];
        internal static readonly byte[] JSTFLANGSYSRECORD_CONTROL = [3, L, W, WP];
        internal static readonly byte[] JSTFSCRIPT_CONTROL = [4, W, W, W, WP];
        internal static readonly byte[] JSTFEXTENDERGLYPH_CONTROL = [1, W];

        internal static readonly byte[] BASEHEADER_CONTROL = [3, L, W, W];
        internal static readonly byte[] BASEAXIS_CONTROL = [2, W, W];
        internal static readonly byte[] BASESCRIPTRECORD_CONTROL = [3, L, W, WP];
        internal static readonly byte[] BASESCRIPTLIST_CONTROL = [2, W, WP];
        internal static readonly byte[] BASELANGSYSRECORD_CONTROL = [3, L, W, WP];
        internal static readonly byte[] BASESCRIPT_CONTROL = [4, W, W, W, WP];
        internal static readonly byte[] BASEVALUES_CONTROL = [2, W, W];
        internal static readonly byte[] BASEFEATMINMAXRECORD_CONTROL = [3, L, W, W];
        internal static readonly byte[] BASEMINMAX_CONTROL = [4, W, W, W, WP];
        internal static readonly byte[] BASECOORDFORMAT2_CONTROL = [4, W, W, W, W];

        internal static readonly byte[] MORTBINSRCHHEADER_CONTROL = [5, W, W, W, W, W];
        internal static readonly byte[] MORTLOOKUPSINGLE_CONTROL = [2, W, W];
        internal static readonly byte[] MORTHEADER_CONTROL =
        [
            62,
            B, B, B, B, B, B, B, B, B, B, B, B,
            L,
            B, B, B, B, B, B, B, B, B, B, B, B, B, B, B, B,
            B, B, B, B, B, B, B, B, B, B, B, B, B, B, B, B,
            B, B, B, B, B, B, B, B,
            W,
            B, B, B, B, B, B, B, B
        ];
    }
}
