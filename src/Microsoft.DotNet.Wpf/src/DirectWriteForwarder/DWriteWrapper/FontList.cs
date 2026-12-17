// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using MS.Internal.Text.TextInterface.Generics;
using MS.Internal.Text.TextInterface.Native;

namespace MS.Internal.Text.TextInterface
{
    internal unsafe class FontList : IEnumerable<Font>
    {
        private readonly NativeIUnknownWrapper<IDWriteFontList> _fontList;

        protected NativeIUnknownWrapper<IDWriteFontList> FontListObject => _fontList;

        internal FontList(IDWriteFontList* fontList)
        {
            _fontList = new NativeIUnknownWrapper<IDWriteFontList>(fontList);
        }

        internal Font this[uint index]
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                IDWriteFont* dwriteFont = null;
                int hr = _fontList.Value->GetFont(index, &dwriteFont);
                GC.KeepAlive(_fontList);
                Util.ConvertHresultToException(hr);
                return new Font(dwriteFont);
            }
        }

        internal uint Count
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                uint count = _fontList.Value->GetFontCount();
                GC.KeepAlive(_fontList);
                return count;
            }
        }

        internal FontCollection FontsCollection
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                IDWriteFontCollection* dwriteFontCollection = null;
                int hr = _fontList.Value->GetFontCollection(&dwriteFontCollection);
                GC.KeepAlive(_fontList);
                Util.ConvertHresultToException(hr);
                return new FontCollection(dwriteFontCollection);
            }
        }

        public sealed class FontsEnumerator : IEnumerator<Font>
        {
            private readonly FontList _fontList;
            private long _currentIndex;

            public FontsEnumerator(FontList fontList)
            {
                _fontList = fontList;
                _currentIndex = -1;
            }

            public bool MoveNext()
            {
                if (_currentIndex >= _fontList.Count)
                {
                    return false;
                }
                _currentIndex++;
                return _currentIndex < _fontList.Count;
            }

            public Font Current
            {
                get
                {
                    if (_currentIndex >= _fontList.Count)
                    {
                        throw new InvalidOperationException(LocalizedErrorMsgs.EnumeratorReachedEnd);
                    }
                    else if (_currentIndex == -1)
                    {
                        throw new InvalidOperationException(LocalizedErrorMsgs.EnumeratorNotStarted);
                    }
                    return _fontList[(uint)_currentIndex];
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

        public IEnumerator<Font> GetEnumerator()
        {
            return new FontsEnumerator(this);
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return new FontsEnumerator(this);
        }
    }
}
