// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows;
using System.Windows.Media;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    internal sealed class DWriteTypeConverter
    {
        internal static DWRITE_FACTORY_TYPE Convert(FactoryType factoryType)
        {
            switch (factoryType)
            {
                case FactoryType.Shared:
                    return DWRITE_FACTORY_TYPE.DWRITE_FACTORY_TYPE_SHARED;
                case FactoryType.Isolated:
                    return DWRITE_FACTORY_TYPE.DWRITE_FACTORY_TYPE_ISOLATED;
                default:
                    Invariant.Assert(false);
                    return DWRITE_FACTORY_TYPE.DWRITE_FACTORY_TYPE_SHARED;
            }
        }

        internal static FontWeight Convert(DWRITE_FONT_WEIGHT fontWeight)
        {
            return (FontWeight)fontWeight;
        }

        internal static DWRITE_FONT_WEIGHT Convert(FontWeight fontWeight)
        {
            return (DWRITE_FONT_WEIGHT)fontWeight;
        }

        internal static FontFileType Convert(DWRITE_FONT_FILE_TYPE dwriteFontFileType)
        {
            switch (dwriteFontFileType)
            {
                case DWRITE_FONT_FILE_TYPE.DWRITE_FONT_FILE_TYPE_UNKNOWN:
                    return FontFileType.Unknown;
                case DWRITE_FONT_FILE_TYPE.DWRITE_FONT_FILE_TYPE_CFF:
                    return FontFileType.CFF;
                case DWRITE_FONT_FILE_TYPE.DWRITE_FONT_FILE_TYPE_TRUETYPE:
                    return FontFileType.TrueType;
                case DWRITE_FONT_FILE_TYPE.DWRITE_FONT_FILE_TYPE_OPENTYPE_COLLECTION:
                    return FontFileType.TrueTypeCollection;
                case DWRITE_FONT_FILE_TYPE.DWRITE_FONT_FILE_TYPE_TYPE1_PFM:
                    return FontFileType.Type1PFM;
                case DWRITE_FONT_FILE_TYPE.DWRITE_FONT_FILE_TYPE_TYPE1_PFB:
                    return FontFileType.Type1PFB;
                case DWRITE_FONT_FILE_TYPE.DWRITE_FONT_FILE_TYPE_VECTOR:
                    return FontFileType.Vector;
                case DWRITE_FONT_FILE_TYPE.DWRITE_FONT_FILE_TYPE_BITMAP:
                    return FontFileType.Bitmap;
                default:
                    Invariant.Assert(false);
                    return FontFileType.Unknown;
            }
        }

        internal static FontSimulations Convert(DWRITE_FONT_SIMULATIONS fontSimulations)
        {
            FontSimulations fontSimulationsResult = FontSimulations.None;
            if ((fontSimulations & DWRITE_FONT_SIMULATIONS.DWRITE_FONT_SIMULATIONS_BOLD) != 0)
            {
                fontSimulationsResult |= FontSimulations.Bold;
            }
            if ((fontSimulations & DWRITE_FONT_SIMULATIONS.DWRITE_FONT_SIMULATIONS_OBLIQUE) != 0)
            {
                fontSimulationsResult |= FontSimulations.Oblique;
            }
            return fontSimulationsResult;
        }

        internal static byte Convert(FontSimulations fontSimulations)
        {
            byte dwriteFontSimulations = (byte)DWRITE_FONT_SIMULATIONS.DWRITE_FONT_SIMULATIONS_NONE;
            if ((fontSimulations & FontSimulations.Bold) != 0)
            {
                dwriteFontSimulations |= (byte)DWRITE_FONT_SIMULATIONS.DWRITE_FONT_SIMULATIONS_BOLD;
            }
            if ((fontSimulations & FontSimulations.Oblique) != 0)
            {
                dwriteFontSimulations |= (byte)DWRITE_FONT_SIMULATIONS.DWRITE_FONT_SIMULATIONS_OBLIQUE;
            }
            return dwriteFontSimulations;
        }

        internal static DWRITE_FONT_FACE_TYPE Convert(FontFaceType fontFaceType)
        {
            switch (fontFaceType)
            {
                case FontFaceType.CFF:
                    return DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_CFF;
                case FontFaceType.TrueType:
                    return DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_TRUETYPE;
                case FontFaceType.TrueTypeCollection:
                    return DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_OPENTYPE_COLLECTION;
                case FontFaceType.Type1:
                    return DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_TYPE1;
                case FontFaceType.Vector:
                    return DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_VECTOR;
                case FontFaceType.Bitmap:
                    return DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_BITMAP;
                case FontFaceType.Unknown:
                    return DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_UNKNOWN;
                default:
                    Invariant.Assert(false);
                    return DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_UNKNOWN;
            }
        }

        internal static FontFaceType Convert(DWRITE_FONT_FACE_TYPE fontFaceType)
        {
            switch (fontFaceType)
            {
                case DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_CFF:
                    return FontFaceType.CFF;
                case DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_TRUETYPE:
                    return FontFaceType.TrueType;
                case DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_OPENTYPE_COLLECTION:
                    return FontFaceType.TrueTypeCollection;
                case DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_TYPE1:
                    return FontFaceType.Type1;
                case DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_VECTOR:
                    return FontFaceType.Vector;
                case DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_BITMAP:
                    return FontFaceType.Bitmap;
                case DWRITE_FONT_FACE_TYPE.DWRITE_FONT_FACE_TYPE_UNKNOWN:
                    return FontFaceType.Unknown;
                default:
                    Invariant.Assert(false);
                    return FontFaceType.Unknown;
            }
        }

        internal static FontStretch Convert(DWRITE_FONT_STRETCH fontStretch)
        {
            return (FontStretch)fontStretch;
        }

        internal static DWRITE_FONT_STRETCH Convert(FontStretch fontStretch)
        {
            return (DWRITE_FONT_STRETCH)fontStretch;
        }

        internal static FontStyle Convert(DWRITE_FONT_STYLE fontStyle)
        {
            switch (fontStyle)
            {
                case DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_NORMAL:
                    return FontStyle.Normal;
                case DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_OBLIQUE:
                    return FontStyle.Oblique;
                case DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_ITALIC:
                    return FontStyle.Italic;
                default:
                    Invariant.Assert(false);
                    return FontStyle.Normal;
            }
        }

        internal static DWRITE_FONT_STYLE Convert(FontStyle fontStyle)
        {
            switch (fontStyle)
            {
                case FontStyle.Normal:
                    return DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_NORMAL;
                case FontStyle.Oblique:
                    return DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_OBLIQUE;
                case FontStyle.Italic:
                    return DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_ITALIC;
                default:
                    Invariant.Assert(false);
                    return DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_NORMAL;
            }
        }

        internal static DWRITE_FONT_METRICS Convert(FontMetrics fontMetrics)
        {
            DWRITE_FONT_METRICS dwriteFontMetrics;
            dwriteFontMetrics.ascent = fontMetrics.Ascent;
            dwriteFontMetrics.capHeight = fontMetrics.CapHeight;
            dwriteFontMetrics.descent = fontMetrics.Descent;
            dwriteFontMetrics.designUnitsPerEm = fontMetrics.DesignUnitsPerEm;
            dwriteFontMetrics.lineGap = fontMetrics.LineGap;
            dwriteFontMetrics.strikethroughPosition = fontMetrics.StrikethroughPosition;
            dwriteFontMetrics.strikethroughThickness = fontMetrics.StrikethroughThickness;
            dwriteFontMetrics.underlinePosition = fontMetrics.UnderlinePosition;
            dwriteFontMetrics.underlineThickness = fontMetrics.UnderlineThickness;
            dwriteFontMetrics.xHeight = fontMetrics.XHeight;
            return dwriteFontMetrics;
        }

        internal static FontMetrics Convert(DWRITE_FONT_METRICS dwriteFontMetrics)
        {
            return new FontMetrics
            {
                Ascent = dwriteFontMetrics.ascent,
                CapHeight = dwriteFontMetrics.capHeight,
                Descent = dwriteFontMetrics.descent,
                DesignUnitsPerEm = dwriteFontMetrics.designUnitsPerEm,
                LineGap = dwriteFontMetrics.lineGap,
                StrikethroughPosition = dwriteFontMetrics.strikethroughPosition,
                StrikethroughThickness = dwriteFontMetrics.strikethroughThickness,
                UnderlinePosition = dwriteFontMetrics.underlinePosition,
                UnderlineThickness = dwriteFontMetrics.underlineThickness,
                XHeight = dwriteFontMetrics.xHeight
            };
        }

        internal static DWRITE_MATRIX Convert(DWriteMatrix matrix)
        {
            DWRITE_MATRIX dwriteMatrix;
            dwriteMatrix.m11 = matrix.M11;
            dwriteMatrix.m12 = matrix.M12;
            dwriteMatrix.m21 = matrix.M21;
            dwriteMatrix.m22 = matrix.M22;
            dwriteMatrix.dx = matrix.Dx;
            dwriteMatrix.dy = matrix.Dy;
            return dwriteMatrix;
        }

        internal static DWriteMatrix Convert(DWRITE_MATRIX dwriteMatrix)
        {
            DWriteMatrix matrix;
            matrix.M11 = dwriteMatrix.m11;
            matrix.M12 = dwriteMatrix.m12;
            matrix.M21 = dwriteMatrix.m21;
            matrix.M22 = dwriteMatrix.m22;
            matrix.Dx = dwriteMatrix.dx;
            matrix.Dy = dwriteMatrix.dy;
            return matrix;
        }

        internal static Point Convert(DWRITE_GLYPH_OFFSET dwriteGlyphOffset)
        {
            return new Point(dwriteGlyphOffset.advanceOffset, dwriteGlyphOffset.ascenderOffset);
        }

        internal static DWRITE_INFORMATIONAL_STRING_ID Convert(InformationalStringID informationalStringID)
        {
            switch (informationalStringID)
            {
                case InformationalStringID.None:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_NONE;
                case InformationalStringID.CopyrightNotice:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_COPYRIGHT_NOTICE;
                case InformationalStringID.VersionStrings:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_VERSION_STRINGS;
                case InformationalStringID.Trademark:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_TRADEMARK;
                case InformationalStringID.Manufacturer:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_MANUFACTURER;
                case InformationalStringID.Designer:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_DESIGNER;
                case InformationalStringID.DesignerURL:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_DESIGNER_URL;
                case InformationalStringID.Description:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_DESCRIPTION;
                case InformationalStringID.FontVendorURL:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_FONT_VENDOR_URL;
                case InformationalStringID.LicenseDescription:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_LICENSE_DESCRIPTION;
                case InformationalStringID.LicenseInfoURL:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_LICENSE_INFO_URL;
                case InformationalStringID.WIN32FamilyNames:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_WIN32_FAMILY_NAMES;
                case InformationalStringID.Win32SubFamilyNames:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_WIN32_SUBFAMILY_NAMES;
                case InformationalStringID.PreferredFamilyNames:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_PREFERRED_FAMILY_NAMES;
                case InformationalStringID.PreferredSubFamilyNames:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_PREFERRED_SUBFAMILY_NAMES;
                case InformationalStringID.SampleText:
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_SAMPLE_TEXT;
                default:
                    Invariant.Assert(false);
                    return DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_NONE;
            }
        }

        internal static InformationalStringID Convert(DWRITE_INFORMATIONAL_STRING_ID dwriteInformationalStringID)
        {
            switch (dwriteInformationalStringID)
            {
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_NONE:
                    return InformationalStringID.None;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_COPYRIGHT_NOTICE:
                    return InformationalStringID.CopyrightNotice;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_VERSION_STRINGS:
                    return InformationalStringID.VersionStrings;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_TRADEMARK:
                    return InformationalStringID.Trademark;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_MANUFACTURER:
                    return InformationalStringID.Manufacturer;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_DESIGNER:
                    return InformationalStringID.Designer;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_DESIGNER_URL:
                    return InformationalStringID.DesignerURL;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_DESCRIPTION:
                    return InformationalStringID.Description;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_FONT_VENDOR_URL:
                    return InformationalStringID.FontVendorURL;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_LICENSE_DESCRIPTION:
                    return InformationalStringID.LicenseDescription;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_LICENSE_INFO_URL:
                    return InformationalStringID.LicenseInfoURL;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_WIN32_FAMILY_NAMES:
                    return InformationalStringID.WIN32FamilyNames;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_WIN32_SUBFAMILY_NAMES:
                    return InformationalStringID.Win32SubFamilyNames;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_PREFERRED_FAMILY_NAMES:
                    return InformationalStringID.PreferredFamilyNames;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_PREFERRED_SUBFAMILY_NAMES:
                    return InformationalStringID.PreferredSubFamilyNames;
                case DWRITE_INFORMATIONAL_STRING_ID.DWRITE_INFORMATIONAL_STRING_SAMPLE_TEXT:
                    return InformationalStringID.SampleText;
                default:
                    Invariant.Assert(false);
                    return InformationalStringID.None;
            }
        }

        internal static DWRITE_MEASURING_MODE Convert(TextFormattingMode measuringMode)
        {
            switch (measuringMode)
            {
                case TextFormattingMode.Ideal:
                    return DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL;
                case TextFormattingMode.Display:
                    return DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_GDI_CLASSIC;
                default:
                    Invariant.Assert(false);
                    return DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL;
            }
        }

        internal static TextFormattingMode Convert(DWRITE_MEASURING_MODE dwriteMeasuringMode)
        {
            switch (dwriteMeasuringMode)
            {
                case DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL:
                    return TextFormattingMode.Ideal;
                case DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_GDI_CLASSIC:
                case DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_GDI_NATURAL:
                    return TextFormattingMode.Display;
                default:
                    Invariant.Assert(false);
                    return TextFormattingMode.Ideal;
            }
        }
    }
}
