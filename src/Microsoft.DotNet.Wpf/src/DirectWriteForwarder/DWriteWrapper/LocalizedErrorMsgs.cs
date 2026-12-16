// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace MS.Internal.Text.TextInterface
{
    internal sealed class LocalizedErrorMsgs
    {
        private static readonly object _staticLockForLocalizedExceptionMsgs = new object();
        private static string _localizedExceptionMsgEnumeratorNotStarted;
        private static string _localizedExceptionMsgEnumeratorReachedEnd;

        internal static string EnumeratorNotStarted
        {
            get
            {
                lock (_staticLockForLocalizedExceptionMsgs)
                {
                    return _localizedExceptionMsgEnumeratorNotStarted;
                }
            }
            set
            {
                lock (_staticLockForLocalizedExceptionMsgs)
                {
                    _localizedExceptionMsgEnumeratorNotStarted = value;
                }
            }
        }

        internal static string EnumeratorReachedEnd
        {
            get
            {
                lock (_staticLockForLocalizedExceptionMsgs)
                {
                    return _localizedExceptionMsgEnumeratorReachedEnd;
                }
            }
            set
            {
                lock (_staticLockForLocalizedExceptionMsgs)
                {
                    _localizedExceptionMsgEnumeratorReachedEnd = value;
                }
            }
        }
    }
}
