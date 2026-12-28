using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace OmniBuf;

/// <summary>
/// Pinned pointer cursor for canonical ascending-order fast-path decoding in source-generated codecs.
/// Exposes a safe public API (no unsafe code required in generated files or user assemblies) while
/// eliminating bounds checks across sequential field reads.
/// </summary>
#if NET8_0_OR_GREATER
[SkipLocalsInit]
#endif
public unsafe ref struct OmniBufSpanReader
{
    private byte* _cur;
    private byte* _end;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal OmniBufSpanReader(byte* start, int length)
    {
        _cur = start;
        _end = start + length;
    }

    public readonly bool IsAtEnd
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _cur >= _end;
    }

    public readonly int Remaining
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (int)(_end - _cur);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool MatchTag1(byte encodedTag)
    {
        byte* cur = _cur;
        if (cur < _end && *cur == encodedTag)
        {
            _cur = cur + 1;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool MatchTag2(ushort encodedTagLE)
    {
        byte* cur = _cur;
        if (_end - cur >= 2)
        {
            ushort v = *(ushort*)cur;
            if (!BitConverter.IsLittleEndian)
            {
                v = BinaryPrimitives.ReverseEndianness(v);
            }

            if (v == encodedTagLE)
            {
                _cur = cur + 2;
                return true;
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryMatchBoolTag1(byte encodedFalseTag, out bool value)
    {
        byte* cur = _cur;
        if (cur < _end)
        {
            byte b = *cur;
            if ((b & ~2) == encodedFalseTag)
            {
                value = (b & 2) != 0;
                _cur = cur + 1;
                return true;
            }
        }

        value = false;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryMatchBoolTag2(ushort encodedFalseTagLE, out bool value)
    {
        byte* cur = _cur;
        if (_end - cur >= 2)
        {
            ushort v = *(ushort*)cur;
            if (!BitConverter.IsLittleEndian)
            {
                v = BinaryPrimitives.ReverseEndianness(v);
            }

            if ((v & ~4) == encodedFalseTagLE)
            {
                value = (v & 4) != 0;
                _cur = cur + 2;
                return true;
            }
        }

        value = false;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadVarint(out ulong value)
    {
        byte* cur = _cur;
        long rem = _end - cur;
        if (rem > 0)
        {
            byte b0 = *cur;
            if ((b0 & 1) != 0)
            {
                _cur = cur + 1;
                value = (ulong)(b0 >> 1);
                return true;
            }

            if ((b0 & 2) != 0 && rem >= 2)
            {
                ushort u16 = *(ushort*)cur;
                if (!BitConverter.IsLittleEndian)
                {
                    u16 = BinaryPrimitives.ReverseEndianness(u16);
                }

                _cur = cur + 2;
                value = (ulong)(u16 >> 2);
                return true;
            }

            return TryReadVarintSlow(cur, rem, out value);
        }

        value = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryReadVarintSlow(byte* cur, long rem, out ulong value)
    {
        byte b0 = *cur;
        if ((b0 & 4) != 0 && rem >= 4)
        {
            uint u32 = *(uint*)cur;
            if (!BitConverter.IsLittleEndian)
            {
                u32 = BinaryPrimitives.ReverseEndianness(u32);
            }

            _cur = cur + 4;
            value = (ulong)(u32 >> 3);
            return true;
        }

        if (b0 == 0 && rem >= 9)
        {
            ulong u64 = *(ulong*)(cur + 1);
            if (!BitConverter.IsLittleEndian)
            {
                u64 = BinaryPrimitives.ReverseEndianness(u64);
            }

            _cur = cur + 9;
            value = u64;
            return true;
        }

        value = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadFixed32(out uint value)
    {
        byte* cur = _cur;
        if (_end - cur < 4)
        {
            value = 0;
            return false;
        }

        uint v = *(uint*)cur;
        if (!BitConverter.IsLittleEndian)
        {
            v = BinaryPrimitives.ReverseEndianness(v);
        }

        _cur = cur + 4;
        value = v;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadFixed64(out ulong value)
    {
        byte* cur = _cur;
        if (_end - cur < 8)
        {
            value = 0;
            return false;
        }

        ulong v = *(ulong*)cur;
        if (!BitConverter.IsLittleEndian)
        {
            v = BinaryPrimitives.ReverseEndianness(v);
        }

        _cur = cur + 8;
        value = v;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadString(out string value)
    {
        byte* cur = _cur;
        long rem = _end - cur;
        if (rem > 0)
        {
            byte b0 = *cur;
            if ((b0 & 1) != 0)
            {
                int len = b0 >> 1;
                byte* strPtr = cur + 1;
                if (len < rem)
                {
                    _cur = strPtr + len;
                    value = DecodePinnedString(strPtr, len);
                    return true;
                }

                value = string.Empty;
                return false;
            }
        }

        if (!TryReadVarint(out ulong lenU) || lenU > (ulong)(_end - _cur))
        {
            value = string.Empty;
            return false;
        }

        int slen = (int)lenU;
        byte* ptr = _cur;
        _cur = ptr + slen;
        value = DecodePinnedString(ptr, slen);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string DecodePinnedString(byte* ptr, int len)
    {
        if (len == 0)
        {
            return string.Empty;
        }

#if NET8_0_OR_GREATER
        return len <= 512
            ? OmniBufSimd.DecodeUtf8StrictPinnedShort(ptr, len)
            : OmniBufSimd.DecodeUtf8StrictPinned(ptr, len);
#else
        return OmniBufConstants.DecodeUtf8Strict(new ReadOnlySpan<byte>(ptr, len));
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadBytes(out byte[] value)
    {
        if (!TryReadVarint(out ulong lenU) || lenU > (ulong)(_end - _cur))
        {
            value = Array.Empty<byte>();
            return false;
        }

        int len = (int)lenU;
        if (len == 0)
        {
            value = Array.Empty<byte>();
            return true;
        }

        var arr = new byte[len];
        new ReadOnlySpan<byte>(_cur, len).CopyTo(arr);
        _cur += len;
        value = arr;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadSubReader(out OmniBufSpanReader subReader)
    {
        byte* cur = _cur;
        long rem = _end - cur;
        if (rem > 0)
        {
            byte b0 = *cur;
            if ((b0 & 1) != 0)
            {
                int len = b0 >> 1;
                if (len < rem)
                {
                    subReader = new OmniBufSpanReader(cur + 1, len);
                    _cur = cur + 1 + len;
                    return true;
                }

                subReader = default;
                return false;
            }

            if ((b0 & 2) != 0 && rem >= 2)
            {
                ushort u16 = *(ushort*)cur;
                if (!BitConverter.IsLittleEndian)
                {
                    u16 = BinaryPrimitives.ReverseEndianness(u16);
                }

                int len = u16 >> 2;
                if (len <= rem - 2)
                {
                    subReader = new OmniBufSpanReader(cur + 2, len);
                    _cur = cur + 2 + len;
                    return true;
                }

                subReader = default;
                return false;
            }
        }

        if (!TryReadVarint(out ulong lenU) || lenU > (ulong)(_end - _cur))
        {
            subReader = default;
            return false;
        }

        int slen = (int)lenU;
        subReader = new OmniBufSpanReader(_cur, slen);
        _cur += slen;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryEnterTypedArray(
        OmniBufWireType expectedElemType,
        in UnmarshalOptions options,
        out OmniBufSpanReader elemReader,
        out int count)
    {
        if (!TryReadSubReader(out OmniBufSpanReader body))
        {
            elemReader = default;
            count = 0;
            return false;
        }

        int bodyLen = body.Remaining;
        if (bodyLen < 2 || *body._cur != (byte)expectedElemType)
        {
            elemReader = default;
            count = 0;
            return false;
        }

        body._cur++;
        if (!body.TryReadVarint(out ulong countU))
        {
            elemReader = default;
            count = 0;
            return false;
        }

        int remaining = body.Remaining;
        int width = OmniBufConstants.FixedElementWidth(expectedElemType);
        if (width == 1)
        {
            if (countU != (ulong)remaining)
            {
                elemReader = default;
                count = 0;
                return false;
            }
        }
        else if (width == 4)
        {
            if ((remaining & 3) != 0 || countU != (ulong)(remaining >> 2))
            {
                elemReader = default;
                count = 0;
                return false;
            }
        }
        else if (width == 8)
        {
            if ((remaining & 7) != 0 || countU != (ulong)(remaining >> 3))
            {
                elemReader = default;
                count = 0;
                return false;
            }
        }
        else if (countU == 0 ? remaining != 0 : countU > (ulong)remaining)
        {
            elemReader = default;
            count = 0;
            return false;
        }

        options.ValidateCollectionCount((long)countU);
        elemReader = body;
        count = (int)countU;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadStringList(in UnmarshalOptions options, ref List<string>? target)
    {
        if (!TryEnterTypedArray(OmniBufWireType.String, in options, out OmniBufSpanReader body, out int count))
        {
            return false;
        }

        List<string> list;
        if (target is null)
        {
            list = new List<string>(count <= 4096 ? count : 4096);
            target = list;
        }
        else
        {
            list = target;
            list.Clear();
            if (list.Capacity < count && count <= 4096)
            {
                list.Capacity = count;
            }
        }

        for (int i = 0; i < count; i++)
        {
            if (!body.TryReadString(out string s))
            {
                return false;
            }

            list.Add(s);
        }

        return body.IsAtEnd;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadUint32List(in UnmarshalOptions options, ref List<uint>? target)
    {
        if (!TryEnterTypedArray(OmniBufWireType.Uint, in options, out OmniBufSpanReader body, out int count))
        {
            return false;
        }

        List<uint> list;
        if (target is null)
        {
            list = new List<uint>(count <= 4096 ? count : 4096);
            target = list;
        }
        else
        {
            list = target;
            list.Clear();
            if (list.Capacity < count && count <= 4096)
            {
                list.Capacity = count;
            }
        }

#if NET8_0_OR_GREATER
        if (count > 0 && count <= 4096)
        {
            CollectionsMarshal.SetCount(list, count);
            Span<uint> dst = CollectionsMarshal.AsSpan(list);
            int i = 0;
            if (count >= 8)
            {
                fixed (uint* dPtr = &MemoryMarshal.GetReference(dst))
                {
                    int simdCount = OmniBufSimd.Decode1ByteVarintsU32Simd(body._cur, dPtr, Math.Min(count, body.Remaining));
                    i = simdCount;
                    body._cur += simdCount;
                }
            }

            for (; i < count; i++)
            {
                if (!body.TryReadVarint(out ulong v))
                {
                    list.Clear();
                    return false;
                }

                dst[i] = (uint)v;
            }

            if (!body.IsAtEnd)
            {
                list.Clear();
                return false;
            }

            return true;
        }
#endif
        for (int i = 0; i < count; i++)
        {
            if (!body.TryReadVarint(out ulong v))
            {
                return false;
            }

            list.Add((uint)v);
        }

        return body.IsAtEnd;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadUint64List(in UnmarshalOptions options, ref List<ulong>? target)
    {
        if (!TryEnterTypedArray(OmniBufWireType.Uint, in options, out OmniBufSpanReader body, out int count))
        {
            return false;
        }

        List<ulong> list;
        if (target is null)
        {
            list = new List<ulong>(count <= 4096 ? count : 4096);
            target = list;
        }
        else
        {
            list = target;
            list.Clear();
        }

        for (int i = 0; i < count; i++)
        {
            if (!body.TryReadVarint(out ulong v))
            {
                return false;
            }

            list.Add(v);
        }

        return body.IsAtEnd;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadSint32List(in UnmarshalOptions options, ref List<int>? target)
    {
        if (!TryEnterTypedArray(OmniBufWireType.Sint, in options, out OmniBufSpanReader body, out int count))
        {
            return false;
        }

        List<int> list;
        if (target is null)
        {
            list = new List<int>(count <= 4096 ? count : 4096);
            target = list;
        }
        else
        {
            list = target;
            list.Clear();
        }

#if NET8_0_OR_GREATER
        if (count > 0 && count <= 4096)
        {
            CollectionsMarshal.SetCount(list, count);
            Span<int> dst = CollectionsMarshal.AsSpan(list);
            int i = 0;
            if (count >= 8)
            {
                fixed (int* dPtr = &MemoryMarshal.GetReference(dst))
                {
                    int simdCount = OmniBufSimd.Decode1ByteVarintsI32Simd(body._cur, dPtr, Math.Min(count, body.Remaining));
                    i = simdCount;
                    body._cur += simdCount;
                }
            }

            for (; i < count; i++)
            {
                if (!body.TryReadVarint(out ulong v))
                {
                    list.Clear();
                    return false;
                }

                dst[i] = (int)OmniBufConstants.ZigZagDecode64(v);
            }

            if (!body.IsAtEnd)
            {
                list.Clear();
                return false;
            }

            return true;
        }
#endif
        for (int i = 0; i < count; i++)
        {
            if (!body.TryReadVarint(out ulong v))
            {
                return false;
            }

            list.Add((int)OmniBufConstants.ZigZagDecode64(v));
        }

        return body.IsAtEnd;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryRunPinned<T, TDecoder>(
        ReadOnlySpan<byte> data,
        ref T target,
        int depth,
        in UnmarshalOptions options)
        where TDecoder : struct, IOmniBufCanonicalDecoder<T>
    {
        fixed (byte* ptr = &MemoryMarshal.GetReference(data))
        {
            var reader = new OmniBufSpanReader(ptr, data.Length);
            return default(TDecoder).TryDecode(ref reader, ref target, depth, in options) && reader.IsAtEnd;
        }
    }
}

/// <summary>
/// Value-type decoder adapter implemented by source-generated codecs for zero-overhead monomorphized single-pin decoding.
/// </summary>
public interface IOmniBufCanonicalDecoder<T>
{
    bool TryDecode(ref OmniBufSpanReader reader, ref T target, int depth, in UnmarshalOptions options);
}
