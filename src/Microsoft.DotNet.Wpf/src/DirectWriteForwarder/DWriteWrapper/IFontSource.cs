// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;

namespace MS.Internal.Text.TextInterface
{
    internal interface IFontSource
    {
        void TestFileOpenable();
        UnmanagedMemoryStream GetUnmanagedStream();
        DateTime GetLastWriteTimeUtc();
        Uri Uri { get; }
        bool IsComposite { get; }
    }

    internal interface IFontSourceFactory
    {
        IFontSource Create(string uri);
    }
}
