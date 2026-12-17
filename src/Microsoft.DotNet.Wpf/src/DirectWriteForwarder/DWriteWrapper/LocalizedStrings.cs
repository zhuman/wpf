// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MS.Internal.Text.TextInterface.Generics;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    internal sealed unsafe class LocalizedStrings : IDictionary<CultureInfo, string>
    {
        private readonly NativeIUnknownWrapper<IDWriteLocalizedStrings> _localizedStrings;
        private CultureInfo[] _keys;
        private string[] _values;

        internal LocalizedStrings()
        {
            _localizedStrings = null;
            _keys = null;
            _values = null;
        }

        internal LocalizedStrings(IDWriteLocalizedStrings* localizedStrings)
        {
            _localizedStrings = localizedStrings != null
                ? new NativeIUnknownWrapper<IDWriteLocalizedStrings>(localizedStrings)
                : null;
            _keys = null;
            _values = null;
        }

        internal uint StringsCount
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                if (_localizedStrings != null)
                {
                    uint count = _localizedStrings.Value->GetCount();
                    GC.KeepAlive(_localizedStrings);
                    return count;
                }
                return 0;
            }
        }

        public int Count
        {
            get
            {
                uint count = StringsCount;
                if (count > int.MaxValue)
                {
                    throw new OverflowException("The number of elements is greater than System.Int32.MaxValue");
                }
                return (int)count;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal bool FindLocaleName(string localeName, out uint index)
        {
            if (_localizedStrings == null)
            {
                index = 0;
                return false;
            }

            int exists = 0;
            uint localeIndex = 0;
            fixed (char* pLocaleName = localeName)
            {
                int hr = _localizedStrings.Value->FindLocaleName(pLocaleName, &localeIndex, &exists);
                GC.KeepAlive(_localizedStrings);
                Util.ConvertHresultToException(hr);
            }

            index = localeIndex;
            return exists != 0;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private uint GetLocaleNameLength(uint index)
        {
            if (_localizedStrings == null)
            {
                return 0;
            }

            uint length = 0;
            int hr = _localizedStrings.Value->GetLocaleNameLength(index, &length);
            GC.KeepAlive(_localizedStrings);
            Util.ConvertHresultToException(hr);
            return length;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal string GetLocaleName(uint index)
        {
            if (_localizedStrings == null)
            {
                return string.Empty;
            }

            uint length = GetLocaleNameLength(index);
            if (length >= uint.MaxValue)
            {
                Util.ConvertHresultToException(HResults.E_FAIL);
            }

            char* buffer = (char*)NativeMemory.Alloc(checked((nuint)(length + 1) * sizeof(char)));
            try
            {
                int hr = _localizedStrings.Value->GetLocaleName(index, buffer, length + 1);
                GC.KeepAlive(_localizedStrings);
                Util.ConvertHresultToException(hr);
                return new string(buffer);
            }
            finally
            {
                NativeMemory.Free(buffer);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private uint GetStringLength(uint index)
        {
            if (_localizedStrings == null)
            {
                return 0;
            }

            uint length = 0;
            int hr = _localizedStrings.Value->GetStringLength(index, &length);
            GC.KeepAlive(_localizedStrings);
            Util.ConvertHresultToException(hr);
            return length;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal string GetString(uint index)
        {
            if (_localizedStrings == null)
            {
                return string.Empty;
            }

            uint length = GetStringLength(index);
            if (length >= uint.MaxValue)
            {
                Util.ConvertHresultToException(HResults.E_FAIL);
            }

            char* buffer = (char*)NativeMemory.Alloc(checked((nuint)(length + 1) * sizeof(char)));
            try
            {
                int hr = _localizedStrings.Value->GetString(index, buffer, length + 1);
                GC.KeepAlive(_localizedStrings);
                Util.ConvertHresultToException(hr);
                return new string(buffer);
            }
            finally
            {
                NativeMemory.Free(buffer);
            }
        }

        private CultureInfo[] KeysArray
        {
            get
            {
                if (_keys == null)
                {
                    int count = Count;
                    _keys = new CultureInfo[count];
                    for (uint i = 0; i < (uint)count; i++)
                    {
                        _keys[i] = new CultureInfo(GetLocaleName(i));
                    }
                }
                return _keys;
            }
        }

        private string[] ValuesArray
        {
            get
            {
                if (_values == null)
                {
                    int count = Count;
                    _values = new string[count];
                    for (uint i = 0; i < (uint)count; i++)
                    {
                        _values[i] = GetString(i);
                    }
                }
                return _values;
            }
        }

        public void Add(CultureInfo key, string value)
        {
            throw new NotSupportedException();
        }

        public bool ContainsKey(CultureInfo key)
        {
            return FindLocaleName(key.Name, out _);
        }

        public ICollection<CultureInfo> Keys => KeysArray;

        public bool Remove(CultureInfo key)
        {
            throw new NotSupportedException();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public bool TryGetValue(CultureInfo key, out string value)
        {
            Invariant.Assert(key != null);

            if (FindLocaleName(key.Name, out uint index))
            {
                value = GetString(index);
                return true;
            }

            value = null;
            return false;
        }

        public ICollection<string> Values => ValuesArray;

        public string this[CultureInfo key]
        {
            get
            {
                if (TryGetValue(key, out string value))
                {
                    return value;
                }
                return null;
            }
            set
            {
                throw new NotSupportedException();
            }
        }

        public void Add(KeyValuePair<CultureInfo, string> item)
        {
            throw new NotSupportedException();
        }

        public void Clear()
        {
            throw new NotSupportedException();
        }

        public bool Contains(KeyValuePair<CultureInfo, string> item)
        {
            throw new NotImplementedException();
        }

        public void CopyTo(KeyValuePair<CultureInfo, string>[] arrayObj, int arrayIndex)
        {
            int index = arrayIndex;
            foreach (KeyValuePair<CultureInfo, string> pair in this)
            {
                arrayObj[index] = pair;
                ++index;
            }
        }

        public bool IsReadOnly => true;

        public bool Remove(KeyValuePair<CultureInfo, string> item)
        {
            throw new NotSupportedException();
        }

        public sealed class LocalizedStringsEnumerator : IEnumerator<KeyValuePair<CultureInfo, string>>
        {
            private readonly LocalizedStrings _localizedStrings;
            private long _currentIndex;

            public LocalizedStringsEnumerator(LocalizedStrings localizedStrings)
            {
                _localizedStrings = localizedStrings;
                _currentIndex = -1;
            }

            public bool MoveNext()
            {
                if (_currentIndex >= _localizedStrings.StringsCount)
                {
                    return false;
                }
                _currentIndex++;
                return _currentIndex < _localizedStrings.StringsCount;
            }

            public KeyValuePair<CultureInfo, string> Current
            {
                get
                {
                    if (_currentIndex >= _localizedStrings.StringsCount)
                    {
                        throw new InvalidOperationException(LocalizedErrorMsgs.EnumeratorReachedEnd);
                    }
                    else if (_currentIndex == -1)
                    {
                        throw new InvalidOperationException(LocalizedErrorMsgs.EnumeratorNotStarted);
                    }

                    uint idx = (uint)_currentIndex;
                    return new KeyValuePair<CultureInfo, string>(
                        new CultureInfo(_localizedStrings.GetLocaleName(idx)),
                        _localizedStrings.GetString(idx));
                }
            }

            object IEnumerator.Current => Current;

            public void Reset()
            {
                _currentIndex = -1;
            }

            public void Dispose()
            {
            }
        }

        public IEnumerator<KeyValuePair<CultureInfo, string>> GetEnumerator()
        {
            return new LocalizedStringsEnumerator(this);
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }
}
