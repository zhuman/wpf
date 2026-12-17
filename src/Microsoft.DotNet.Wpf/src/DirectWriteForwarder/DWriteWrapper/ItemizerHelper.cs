// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace MS.Internal.Text.TextInterface
{
    internal static class ItemizerHelper
    {
        internal static bool IsExtendedCharacter(char ch)
        {
            return ch >= 0xD800 && ch <= 0xDFFF;
        }
    }
}
