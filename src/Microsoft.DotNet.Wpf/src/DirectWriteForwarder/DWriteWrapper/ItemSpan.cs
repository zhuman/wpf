// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace MS.Internal
{
    internal sealed class Span
    {
        public object element;
        public int length;

        public Span(object element, int length)
        {
            this.element = element;
            this.length = length;
        }
    }
}
