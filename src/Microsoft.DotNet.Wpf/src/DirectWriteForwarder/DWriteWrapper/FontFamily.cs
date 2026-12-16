// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.CompilerServices;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    internal sealed unsafe class FontFamily : FontList
    {
        private Font _regularFont;

        internal FontFamily(IDWriteFontFamily* fontFamily)
            : base((IDWriteFontList*)fontFamily)
        {
        }

        internal LocalizedStrings FamilyNames
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                IDWriteLocalizedStrings* dwriteFamilyNames = null;
                int hr = ((IDWriteFontFamily*)FontListObject.Value)->GetFamilyNames(&dwriteFamilyNames);
                GC.KeepAlive(FontListObject);
                Util.ConvertHresultToException(hr);
                return new LocalizedStrings(dwriteFamilyNames);
            }
        }

        internal bool IsPhysical => true;

        internal bool IsComposite => false;

        internal string OrdinalName
        {
            get
            {
                Invariant.Assert(FamilyNames.StringsCount > 0);
                return FamilyNames.GetString(0);
            }
        }

        internal FontMetrics Metrics
        {
            get
            {
                _regularFont ??= GetFirstMatchingFont(FontWeight.Normal, FontStretch.Normal, FontStyle.Normal);
                return _regularFont.Metrics;
            }
        }

        internal FontMetrics DisplayMetrics(float emSize, float pixelsPerDip)
        {
            _regularFont ??= GetFirstMatchingFont(FontWeight.Normal, FontStretch.Normal, FontStyle.Normal);
            return _regularFont.DisplayMetrics(emSize, pixelsPerDip);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal Font GetFirstMatchingFont(
            FontWeight weight,
            FontStretch stretch,
            FontStyle style)
        {
            IDWriteFont* dwriteFont = null;
            int hr = ((IDWriteFontFamily*)FontListObject.Value)->GetFirstMatchingFont(
                DWriteTypeConverter.Convert(weight),
                DWriteTypeConverter.Convert(stretch),
                DWriteTypeConverter.Convert(style),
                &dwriteFont);
            GC.KeepAlive(FontListObject);
            Util.ConvertHresultToException(hr);
            return new Font(dwriteFont);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal FontList GetMatchingFonts(
            FontWeight weight,
            FontStretch stretch,
            FontStyle style)
        {
            IDWriteFontList* dwriteFontList = null;
            int hr = ((IDWriteFontFamily*)FontListObject.Value)->GetMatchingFonts(
                DWriteTypeConverter.Convert(weight),
                DWriteTypeConverter.Convert(stretch),
                DWriteTypeConverter.Convert(style),
                &dwriteFontList);
            GC.KeepAlive(FontListObject);
            Util.ConvertHresultToException(hr);
            return new FontList(dwriteFontList);
        }
    }
}
