// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace MS.Internal.FontCache
{
    internal sealed partial class Util2
    {
        private static readonly nint HKEY_LOCAL_MACHINE = unchecked((nint)(int)0x80000002);
        private const uint KEY_QUERY_VALUE = 0x0001;
        private const int ERROR_SUCCESS = 0;

        [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int RegOpenKeyExW(
            nint hKey,
            string lpSubKey,
            uint ulOptions,
            uint samDesired,
            out nint phkResult);

        [LibraryImport("advapi32.dll")]
        private static unsafe partial int RegQueryInfoKeyW(
            nint hKey,
            char* lpClass,
            uint* lpcchClass,
            uint* lpReserved,
            uint* lpcSubKeys,
            uint* lpcbMaxSubKeyLen,
            uint* lpcbMaxClassLen,
            uint* lpcValues,
            uint* lpcbMaxValueNameLen,
            uint* lpcbMaxValueLen,
            uint* lpcbSecurityDescriptor,
            FILETIME* lpftLastWriteTime);

        [LibraryImport("advapi32.dll")]
        private static partial int RegCloseKey(nint hKey);

        internal static unsafe bool GetRegistryKeyLastWriteTimeUtc(string registryKey, out long lastWriteTime)
        {
            if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, registryKey, 0, KEY_QUERY_VALUE, out nint hKey) == ERROR_SUCCESS)
            {
                FILETIME ft;
                int result = RegQueryInfoKeyW(
                    hKey,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    &ft);

                RegCloseKey(hKey);

                if (result == ERROR_SUCCESS)
                {
                    lastWriteTime = ((long)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;
                    return true;
                }
            }

            lastWriteTime = 0;
            return false;
        }
    }
}
