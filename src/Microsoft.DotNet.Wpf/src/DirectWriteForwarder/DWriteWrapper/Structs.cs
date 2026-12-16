// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;

namespace MS.Internal.Text.TextInterface
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct DWriteFontFeature
    {
        public DWriteFontFeatureTag nameTag;
        public uint parameter;

        public DWriteFontFeature(DWriteFontFeatureTag dwriteNameTag, uint dwriteParameter)
        {
            nameTag = dwriteNameTag;
            parameter = dwriteParameter;
        }
    }

    internal struct DWriteGlyphOffset
    {
        public float AdvanceOffset;
        public float AscenderOffset;
    }

    internal struct DWriteMatrix
    {
        public float M11;
        public float M12;
        public float M21;
        public float M22;
        public float Dx;
        public float Dy;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct GlyphMetrics
    {
        [FieldOffset(0)]
        public int LeftSideBearing;

        [FieldOffset(4)]
        public uint AdvanceWidth;

        [FieldOffset(8)]
        public int RightSideBearing;

        [FieldOffset(12)]
        public int TopSideBearing;

        [FieldOffset(16)]
        public uint AdvanceHeight;

        [FieldOffset(20)]
        public int BottomSideBearing;

        [FieldOffset(24)]
        public int VerticalOriginY;
    }

    internal struct GlyphOffset
    {
        public int du;
        public int dv;
    }

    internal sealed class FontMetrics
    {
        public ushort DesignUnitsPerEm;
        public ushort Ascent;
        public ushort Descent;
        public short LineGap;
        public ushort CapHeight;
        public ushort XHeight;
        public short UnderlinePosition;
        public ushort UnderlineThickness;
        public short StrikethroughPosition;
        public ushort StrikethroughThickness;

        public double Baseline
            => (double)(Ascent + (LineGap / 2.0)) / DesignUnitsPerEm;

        public double LineSpacing
            => (double)(Ascent + Descent + LineGap) / DesignUnitsPerEm;
    }
}
