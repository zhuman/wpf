// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using MS.Internal.TtfDelta;

namespace MS.Internal
{
    /*
        Note that this class is declared public in order to stop the compiler from optimizing it out during release builds.
        The functions themselves are declared internal so as to stop non-WPF callers from utilizing it. The reference
        assembly contains a correspondingly blank type as WPF callers directly ProjectReference this assembly.
     */
    public static unsafe class TrueTypeSubsetter
    {
        private static bool s_switchInitialized;

        internal static byte[] ComputeSubset(void* fontData, int fileSize, Uri sourceUri, int directoryOffset, ushort[] glyphArray)
        {
            // Initialize the bounds check switches from AppContext (once).
            if (!s_switchInitialized)
            {
                s_switchInitialized = true;
                bool switchValue = false;
                AppContext.TryGetSwitch(
                    "Switch.MS.Internal.TtfDelta.DisableDirectWriteForwarderBoundsCheckProtection",
                    out switchValue);
                TtfSafeChecks.g_fDWFBoundsCheckEnabled = switchValue ? 0 : 1;

                switchValue = false;
                AppContext.TryGetSwitch(
                    "Switch.MS.Internal.TtfDelta.DisableCmapAndSbitOverflowProtection",
                    out switchValue);
                TtfSafeChecks.g_fCmapAndSbitOverflowProtectionEnabled = switchValue ? 0 : 1;

                switchValue = false;
                AppContext.TryGetSwitch(
                    "Switch.MS.Internal.TtfDelta.DisableFontSecurityProtection",
                    out switchValue);
                TtfSafeChecks.g_fFontSecurityProtectionEnabled = switchValue ? 0 : 1;
            }

            byte* puchDestBuffer = null;
            uint ulDestBufferSize = 0;
            uint ulBytesWritten = 0;

            Debug.Assert(glyphArray != null && glyphArray.Length > 0 && glyphArray.Length <= ushort.MaxValue);

            if (TtfSafeChecks.g_fDWFBoundsCheckEnabled != 0)
            {
                if (fileSize <= 0)
                {
                    throw new FileFormatException(sourceUri);
                }
            }

            short errCode;
            fixed (ushort* pinnedGlyphArray = &glyphArray[0])
            {
                errCode = TtfDelta.TtfDelta.CreateDeltaTTF(
                    (byte*)fontData,
                    (uint)fileSize,
                    &puchDestBuffer,
                    &ulDestBufferSize,
                    &ulBytesWritten,
                    0, // format of the subset font to create. 0 = Subset
                    0, // all languages in the Name table should be retained
                    0, // Ignored for usListType = 1
                    0, // Ignored for usListType = 1
                    1, // usListType, 1 means the KeepCharCodeList represents raw Glyph indices from the font
                    pinnedGlyphArray,
                    (ushort)glyphArray.Length,
                    &Mem.ReAlloc,
                    &Mem.Free,
                    (uint)directoryOffset,
                    null);
            }

            byte[] retArray = null;

            try
            {
                if (TtfSafeChecks.g_fDWFBoundsCheckEnabled != 0)
                {
                    if (errCode == TtfError.NO_ERROR && ulBytesWritten <= int.MaxValue)
                    {
                        retArray = new byte[ulBytesWritten];
                        Marshal.Copy((nint)puchDestBuffer, retArray, 0, (int)ulBytesWritten);
                    }
                    else if (errCode == TtfError.NO_ERROR)
                    {
                        errCode = TtfError.ERR_GENERIC;
                    }
                }
                else
                {
                    if (errCode == TtfError.NO_ERROR)
                    {
                        retArray = new byte[ulBytesWritten];
                        Marshal.Copy((nint)puchDestBuffer, retArray, 0, (int)ulBytesWritten);
                    }
                }
            }
            finally
            {
                Mem.Free(puchDestBuffer);
            }

            // If subsetting would grow the font, just use the original one as it's the best we can do.
            if (errCode == TtfError.ERR_WOULD_GROW)
            {
                retArray = new byte[fileSize];
                Marshal.Copy((nint)fontData, retArray, 0, fileSize);
            }
            else if (errCode != TtfError.NO_ERROR)
            {
                throw new FileFormatException(sourceUri);
            }

            return retArray;
        }
    }
}
