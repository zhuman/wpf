// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.CompilerServices;
using MS.Internal.DirectWriteForwarder;

[assembly: Dependency("System,", LoadHint.Always)]
[assembly: Dependency("WindowsBase,", LoadHint.Always)]
[assembly: InternalsVisibleTo(BuildInfo.PresentationCore)]
[assembly: TypeForwardedTo(typeof(System.Windows.Media.TextFormattingMode))]
