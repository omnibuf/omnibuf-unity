using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

#if NET8_0_OR_GREATER
using System.Buffers;
#endif

namespace OmniBuf;

/// <summary>
/// Single-pass forward binary encoder for OmniBuf packets with dynamic container stack growth,
/// SIMD/SWAR ASCII string narrowing, bulk varint list encoding, and size-hinted container framing.
/// Zero-dependency and 100% IL2CPP/AOT-safe on .NET Standard 2.1 and .NET 8.
/// </summary>
public sealed unsafe class OmniBufEncoder
{
    private const int InitialBufferCapacity = 512;
    private const int InitialStackCapacity = 64;
    internal const int MaxRetainedBufferCapacity = 65_536;
    private const int MaxRetainedStackCapacity = 256;

    [ThreadStatic]
    private static OmniBufEncoder? t_shared;

    private byte[] _buf;
    private int _pos;
    private int[] _containerStack;
    private int _depth;
    private readonly int _maxDepth;
    private bool _inUse;

    public static OmniBufEncoder RentThreadLocal(out bool rented)
    {
        OmniBufEncoder enc = t_shared ??= new OmniBufEncoder(InitialBufferCapacity);
        if (!enc._inUse)
        {
            enc._inUse = true;
            enc.Reset();
            rented = true;
            return enc;
        }

        rented = false;
        return new OmniBufEncoder(InitialBufferCapacity);
    }

    public static void ReturnThreadLocal(OmniBufEncoder encoder, bool rented)
    {
        if (rented && encoder is not null)
        {
            try
            {
                encoder.Reset();
                if (encoder._buf.Length > MaxRetainedBufferCapacity)
                {
                    encoder._buf = new byte[InitialBufferCapacity];
                }

                if (encoder._containerStack.Length > MaxRetainedStackCapacity)
                {
                    encoder._containerStack = new int[InitialStackCapacity];
                }
            }
            finally
            {
                encoder._inUse = false;
            }
        }
    }

    public OmniBufEncoder(int initialCapacity = InitialBufferCapacity, int maxDepth = OmniBufConstants.MaxNestingDepth)
    {
        if (initialCapacity < 16)
        {
            initialCapacity = 16;
        }

        if (maxDepth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDepth));
        }

        _buf = new byte[initialCapacity];
        _containerStack = new int[InitialStackCapacity];
        _maxDepth = maxDepth;
    }

    public int Length => _pos;

    public int Capacity => _buf.Length;

    public int ContainerDepth => _depth;

    public int MaxDepth => _maxDepth;

    public ReadOnlySpan<byte> WrittenSpan => _buf.AsSpan(0, _pos);

    public void Reset()
    {
        _pos = 0;
        _depth = 0;
    }

    public byte[] ToArray()
    {
        if (_depth != 0)
        {
            throw new OmniBufException($"omnibuf: unclosed container scopes remaining ({_depth})");
        }

        if (_pos == 0)
        {
            return Array.Empty<byte>();
        }

        var result = new byte[_pos];
        Buffer.BlockCopy(_buf, 0, result, 0, _pos);
        return result;
    }

    public int CopyTo(Span<byte> destination)
    {
        if (_depth != 0)
        {
            throw new OmniBufException($"omnibuf: unclosed container scopes remaining ({_depth})");
        }

        if (_pos == 0)
        {
            return 0;
        }

        _buf.AsSpan(0, _pos).CopyTo(destination);
        return _pos;
    }

    public void WriteTo(Stream stream)
    {
        if (stream is null)
        {
            throw new ArgumentNullException(nameof(stream));
        }

        if (_depth != 0)
        {
            throw new OmniBufException($"omnibuf: unclosed container scopes remaining ({_depth})");
        }

        if (_pos > 0)
        {
            stream.Write(_buf, 0, _pos);
        }
    }

#if NET8_0_OR_GREATER
    public void CopyTo(IBufferWriter<byte> writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (_depth != 0)
        {
            throw new OmniBufException($"omnibuf: unclosed container scopes remaining ({_depth})");
        }

        if (_pos == 0)
        {
            return;
        }

        Span<byte> dest = writer.GetSpan(_pos);
        _buf.AsSpan(0, _pos).CopyTo(dest);
        writer.Advance(_pos);
    }
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnsureSpace(int needed)
    {
        if ((uint)(_buf.Length - _pos) < (uint)needed)
        {
            GrowBuffer(needed < 0 ? -1L : (long)_pos + needed);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowBuffer(long minCapacity)
    {
        if (minCapacity < 0 || minCapacity > OmniBufConstants.MaxArrayLength)
        {
            throw new OmniBufException("omnibuf: encoder buffer exceeds maximum array length");
        }

        long next = Math.Max((long)_buf.Length * 2, minCapacity);
        if (next > OmniBufConstants.MaxArrayLength)
        {
            next = OmniBufConstants.MaxArrayLength;
        }

        var nextBuf = new byte[(int)next];
        Buffer.BlockCopy(_buf, 0, nextBuf, 0, _pos);
        _buf = nextBuf;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteU16At(int offset, ushort value)
    {
        ushort enc = BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value);
#if NET8_0_OR_GREATER
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buf), offset), enc);
#else
        BinaryPrimitives.WriteUInt16LittleEndian(_buf.AsSpan(offset, 2), value);
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteU32At(int offset, uint value)
    {
        uint enc = BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value);
#if NET8_0_OR_GREATER
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buf), offset), enc);
#else
        BinaryPrimitives.WriteUInt32LittleEndian(_buf.AsSpan(offset, 4), value);
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteU64At(int offset, ulong value)
    {
        ulong enc = BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value);
#if NET8_0_OR_GREATER
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buf), offset), enc);
#else
        BinaryPrimitives.WriteUInt64LittleEndian(_buf.AsSpan(offset, 8), value);
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteRawByte(byte b)
    {
        EnsureSpace(1);
#if NET8_0_OR_GREATER
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buf), _pos++) = b;
#else
        _buf[_pos++] = b;
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteRawBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return;
        }

        EnsureSpace(bytes.Length);
        bytes.CopyTo(_buf.AsSpan(_pos));
        _pos += bytes.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void WriteRawBytesPtr(byte* src, int len)
    {
        if (len <= 0)
        {
            return;
        }

        EnsureSpace(len);
        fixed (byte* dst = _buf)
        {
            Buffer.MemoryCopy(src, dst + _pos, len, len);
        }

        _pos += len;
    }

    /// <summary>
    /// Encodes a 64-bit unsigned integer using TZCNT Prefix-Varint encoding (1, 2, 4, or 9 bytes).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteVarint(ulong v)
    {
        if (v <= 127)
        {
            EnsureSpace(1);
#if NET8_0_OR_GREATER
            Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buf), _pos++) = (byte)((v << 1) | 1);
#else
            _buf[_pos++] = (byte)((v << 1) | 1);
#endif
        }
        else if (v <= 16_383)
        {
            EnsureSpace(2);
            WriteU16At(_pos, (ushort)((v << 2) | 2));
            _pos += 2;
        }
        else if (v <= 536_870_911)
        {
            EnsureSpace(4);
            WriteU32At(_pos, (uint)((v << 3) | 4));
            _pos += 4;
        }
        else
        {
            EnsureSpace(9);
            _buf[_pos] = 0;
            WriteU64At(_pos + 1, v);
            _pos += 9;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteFixedWidthVarintAt(int offset, ulong v, int width)
    {
        if (width == 1)
        {
            _buf[offset] = (byte)((v << 1) | 1);
        }
        else if (width == 2)
        {
            WriteU16At(offset, (ushort)((v << 2) | 2));
        }
        else if (width == 4)
        {
            WriteU32At(offset, (uint)((v << 3) | 4));
        }
        else
        {
            _buf[offset] = 0;
            WriteU64At(offset + 1, v);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteTag(uint fieldNum, OmniBufWireType wireType)
    {
        if (fieldNum == 0 || fieldNum > OmniBufConstants.MaxFieldNumber)
        {
            ThrowInvalidFieldNumber(fieldNum);
        }

        ulong tag = ((ulong)fieldNum << 4) | ((byte)wireType & 0x0Fu);
        WriteVarint(tag);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidFieldNumber(uint fieldNum) =>
        throw new OmniBufException($"omnibuf: invalid field number {fieldNum}");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void WriteField0Tag()
    {
        WriteRawByte(OmniBufConstants.Field0SubMsgTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUintValue(ulong v) => WriteVarint(v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteSintValue(long v) => WriteVarint(OmniBufConstants.ZigZagEncode64(v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBoolElement(bool v) => WriteRawByte(v ? (byte)1 : (byte)0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFixed32Value(uint v)
    {
        EnsureSpace(4);
        WriteU32At(_pos, v);
        _pos += 4;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteSfixed32Value(int v) => WriteFixed32Value(unchecked((uint)v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFloat32Value(float v) => WriteFixed32Value(OmniBufConstants.SingleToUInt32Bits(v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFixed64Value(ulong v)
    {
        EnsureSpace(8);
        WriteU64At(_pos, v);
        _pos += 8;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteSfixed64Value(long v) => WriteFixed64Value(unchecked((ulong)v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFloat64Value(double v) => WriteFixed64Value(OmniBufConstants.DoubleToUInt64Bits(v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteStringValue(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            WriteRawByte(1);
            return;
        }

        string s = value!;
        int charLen = s.Length;
        if (charLen <= 127)
        {
            EnsureSpace(1 + charLen);
            int p = _pos;
#if NET8_0_OR_GREATER
            ref byte dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buf), p);
            dst = (byte)((charLen << 1) | 1);
            if (OmniBufSimd.TryNarrowAsciiRef(ref MemoryMarshal.GetReference(s.AsSpan()), ref Unsafe.Add(ref dst, 1), charLen))
            {
                _pos = p + 1 + charLen;
                return;
            }
#else
            fixed (char* src = s)
            fixed (byte* dst = _buf)
            {
                dst[p] = (byte)((charLen << 1) | 1);
                if (OmniBufSimd.TryNarrowAscii(src, dst + p + 1, charLen))
                {
                    _pos = p + 1 + charLen;
                    return;
                }
            }
#endif
        }

        WriteStringValueSlow(s);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteStringValueSlow(string s)
    {
        int charLen = s.Length;
        int headerLen = charLen <= 127 ? 1 : (charLen <= 16_383 ? 2 : (charLen <= 536_870_911 ? 4 : 9));
        long minNeeded = (long)headerLen + charLen;
        if (minNeeded > OmniBufConstants.MaxArrayLength)
        {
            throw new OmniBufException("omnibuf: encoder buffer exceeds maximum array length");
        }

        EnsureSpace((int)minNeeded);
        int p = _pos;
#if NET8_0_OR_GREATER
        if (OmniBufSimd.TryNarrowAsciiRef(
            ref MemoryMarshal.GetReference(s.AsSpan()),
            ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buf), p + headerLen),
            charLen))
        {
            WriteFixedWidthVarintAt(p, (ulong)charLen, headerLen);
            _pos = p + headerLen + charLen;
            return;
        }
#else
        fixed (char* src = s)
        fixed (byte* dst = _buf)
        {
            if (OmniBufSimd.TryNarrowAscii(src, dst + p + headerLen, charLen))
            {
                WriteFixedWidthVarintAt(p, (ulong)charLen, headerLen);
                _pos = p + headerLen + charLen;
                return;
            }
        }
#endif

        int exactByteCount = OmniBufConstants.GetUtf8ByteCountStrict(s);
        int actualHeaderLen = exactByteCount <= 127 ? 1 : (exactByteCount <= 16_383 ? 2 : (exactByteCount <= 536_870_911 ? 4 : 9));
        long totalNeeded = (long)actualHeaderLen + exactByteCount;
        if ((long)_pos + totalNeeded > OmniBufConstants.MaxArrayLength)
        {
            throw new OmniBufException("omnibuf: encoder buffer exceeds maximum array length");
        }

        EnsureSpace((int)totalNeeded);
        WriteFixedWidthVarintAt(_pos, (ulong)exactByteCount, actualHeaderLen);
        int written = OmniBufConstants.EncodeUtf8Strict(s.AsSpan(), _buf.AsSpan(_pos + actualHeaderLen, exactByteCount));
        _pos += actualHeaderLen + written;
    }

    public void WriteBytesValue(ReadOnlySpan<byte> value)
    {
        WriteVarint((ulong)value.Length);
        WriteRawBytes(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUintField(uint fieldNum, ulong v)
    {
        WriteTag(fieldNum, OmniBufWireType.Uint);
        WriteVarint(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteSintField(uint fieldNum, long v)
    {
        WriteTag(fieldNum, OmniBufWireType.Sint);
        WriteVarint(OmniBufConstants.ZigZagEncode64(v));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBoolField(uint fieldNum, bool v)
    {
        WriteTag(fieldNum, v ? OmniBufWireType.BoolTrue : OmniBufWireType.BoolFalse);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFixed32Field(uint fieldNum, uint v)
    {
        WriteTag(fieldNum, OmniBufWireType.Fixed32);
        WriteFixed32Value(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteSfixed32Field(uint fieldNum, int v)
    {
        WriteTag(fieldNum, OmniBufWireType.Sfixed32);
        WriteSfixed32Value(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFloat32Field(uint fieldNum, float v)
    {
        WriteTag(fieldNum, OmniBufWireType.Float32);
        WriteFloat32Value(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFixed64Field(uint fieldNum, ulong v)
    {
        WriteTag(fieldNum, OmniBufWireType.Fixed64);
        WriteFixed64Value(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteSfixed64Field(uint fieldNum, long v)
    {
        WriteTag(fieldNum, OmniBufWireType.Sfixed64);
        WriteSfixed64Value(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFloat64Field(uint fieldNum, double v)
    {
        WriteTag(fieldNum, OmniBufWireType.Float64);
        WriteFloat64Value(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteStringField(uint fieldNum, string? value)
    {
        WriteTag(fieldNum, OmniBufWireType.String);
        WriteStringValue(value);
    }

    public void WriteBytesField(uint fieldNum, ReadOnlySpan<byte> value)
    {
        WriteTag(fieldNum, OmniBufWireType.Bytes);
        WriteBytesValue(value);
    }

    public void WriteExtendedField(uint fieldNum, byte extType, ReadOnlySpan<byte> payload)
    {
        WriteTag(fieldNum, OmniBufWireType.Extended);
        WriteVarint((ulong)payload.Length + 1);
        WriteRawByte(extType);
        WriteRawBytes(payload);
    }

    // Precomputed 1-byte and 2-byte tag fast paths for source-generated codecs.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteTag1(byte encodedTag)
    {
        EnsureSpace(1);
#if NET8_0_OR_GREATER
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buf), _pos++) = encodedTag;
#else
        _buf[_pos++] = encodedTag;
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteTag2(ushort encodedTagLE)
    {
        EnsureSpace(2);
        WriteU16At(_pos, encodedTagLE);
        _pos += 2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBoolFieldTag1(byte encodedFalseTag, bool v)
    {
        EnsureSpace(1);
#if NET8_0_OR_GREATER
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buf), _pos++) = (byte)(encodedFalseTag + (v ? 2 : 0));
#else
        _buf[_pos++] = (byte)(encodedFalseTag + (v ? 2 : 0));
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBoolFieldTag2(ushort encodedFalseTagLE, bool v)
    {
        EnsureSpace(2);
        WriteU16At(_pos, (ushort)(encodedFalseTagLE + (v ? 4 : 0)));
        _pos += 2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUintFieldTag1(byte encodedTag, ulong v)
    {
        if (v <= 127)
        {
            EnsureSpace(2);
            int p = _pos;
            _buf[p] = encodedTag;
            _buf[p + 1] = (byte)((v << 1) | 1);
            _pos = p + 2;
        }
        else if (v <= 16_383)
        {
            EnsureSpace(3);
            int p = _pos;
            _buf[p] = encodedTag;
            WriteU16At(p + 1, (ushort)((v << 2) | 2));
            _pos = p + 3;
        }
        else if (v <= 536_870_911)
        {
            EnsureSpace(5);
            int p = _pos;
            _buf[p] = encodedTag;
            WriteU32At(p + 1, (uint)((v << 3) | 4));
            _pos = p + 5;
        }
        else
        {
            EnsureSpace(10);
            int p = _pos;
            _buf[p] = encodedTag;
            _buf[p + 1] = 0;
            WriteU64At(p + 2, v);
            _pos = p + 10;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUintFieldTag2(ushort encodedTagLE, ulong v)
    {
        WriteTag2(encodedTagLE);
        WriteVarint(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteSintFieldTag1(byte encodedTag, long v) =>
        WriteUintFieldTag1(encodedTag, OmniBufConstants.ZigZagEncode64(v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteSintFieldTag2(ushort encodedTagLE, long v)
    {
        WriteTag2(encodedTagLE);
        WriteVarint(OmniBufConstants.ZigZagEncode64(v));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFixed32FieldTag1(byte encodedTag, uint v)
    {
        EnsureSpace(5);
        int p = _pos;
        _buf[p] = encodedTag;
        WriteU32At(p + 1, v);
        _pos = p + 5;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFixed32FieldTag2(ushort encodedTagLE, uint v)
    {
        EnsureSpace(6);
        int p = _pos;
        WriteU16At(p, encodedTagLE);
        WriteU32At(p + 2, v);
        _pos = p + 6;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteSfixed32FieldTag1(byte encodedTag, int v) => WriteFixed32FieldTag1(encodedTag, unchecked((uint)v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteSfixed32FieldTag2(ushort encodedTagLE, int v) => WriteFixed32FieldTag2(encodedTagLE, unchecked((uint)v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFloat32FieldTag1(byte encodedTag, float v) => WriteFixed32FieldTag1(encodedTag, OmniBufConstants.SingleToUInt32Bits(v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFloat32FieldTag2(ushort encodedTagLE, float v) => WriteFixed32FieldTag2(encodedTagLE, OmniBufConstants.SingleToUInt32Bits(v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFixed64FieldTag1(byte encodedTag, ulong v)
    {
        EnsureSpace(9);
        int p = _pos;
        _buf[p] = encodedTag;
        WriteU64At(p + 1, v);
        _pos = p + 9;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFixed64FieldTag2(ushort encodedTagLE, ulong v)
    {
        EnsureSpace(10);
        int p = _pos;
        WriteU16At(p, encodedTagLE);
        WriteU64At(p + 2, v);
        _pos = p + 10;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteSfixed64FieldTag1(byte encodedTag, long v) => WriteFixed64FieldTag1(encodedTag, unchecked((ulong)v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteSfixed64FieldTag2(ushort encodedTagLE, long v) => WriteFixed64FieldTag2(encodedTagLE, unchecked((ulong)v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFloat64FieldTag1(byte encodedTag, double v) => WriteFixed64FieldTag1(encodedTag, OmniBufConstants.DoubleToUInt64Bits(v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFloat64FieldTag2(ushort encodedTagLE, double v) => WriteFixed64FieldTag2(encodedTagLE, OmniBufConstants.DoubleToUInt64Bits(v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteStringFieldTag1(byte encodedTag, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            EnsureSpace(2);
            int p = _pos;
            _buf[p] = encodedTag;
            _buf[p + 1] = 1;
            _pos = p + 2;
            return;
        }

        string s = value!;
        int charLen = s.Length;
        if (charLen <= 127)
        {
            EnsureSpace(2 + charLen);
            int p = _pos;
#if NET8_0_OR_GREATER
            ref byte dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buf), p);
            dst = encodedTag;
            Unsafe.Add(ref dst, 1) = (byte)((charLen << 1) | 1);
            if (OmniBufSimd.TryNarrowAsciiRef(ref MemoryMarshal.GetReference(s.AsSpan()), ref Unsafe.Add(ref dst, 2), charLen))
            {
                _pos = p + 2 + charLen;
                return;
            }
#else
            fixed (char* src = s)
            fixed (byte* dst = _buf)
            {
                dst[p] = encodedTag;
                dst[p + 1] = (byte)((charLen << 1) | 1);
                if (OmniBufSimd.TryNarrowAscii(src, dst + p + 2, charLen))
                {
                    _pos = p + 2 + charLen;
                    return;
                }
            }
#endif
        }

        WriteTag1(encodedTag);
        WriteStringValueSlow(s);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteStringFieldTag2(ushort encodedTagLE, string? value)
    {
        WriteTag2(encodedTagLE);
        WriteStringValue(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBytesFieldTag1(byte encodedTag, ReadOnlySpan<byte> value)
    {
        WriteTag1(encodedTag);
        WriteBytesValue(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBytesFieldTag2(ushort encodedTagLE, ReadOnlySpan<byte> value)
    {
        WriteTag2(encodedTagLE);
        WriteBytesValue(value);
    }

    // Bulk list encoders for common repeated field types.

    public void WriteStringListFieldTag1(byte encodedTag, List<string>? values)
    {
        int count = values is null ? 0 : values.Count;
        BeginArrayFieldTag1(encodedTag, OmniBufWireType.String, count);
        if (values is not null && count > 0)
        {
            for (int i = 0; i < count; i++)
            {
                WriteStringValue(values[i]);
            }
        }

        EndContainer();
    }

    public void WriteUint32ListFieldTag1(byte encodedTag, List<uint>? values)
    {
        int count = values is null ? 0 : values.Count;
        BeginArrayFieldTag1(encodedTag, OmniBufWireType.Uint, count);
        if (values is not null && count > 0)
        {
#if NET8_0_OR_GREATER
            ReadOnlySpan<uint> span = CollectionsMarshal.AsSpan(values);
            int i = 0;
            if (count >= 4)
            {
                EnsureSpace(count);
                fixed (uint* sPtr = &MemoryMarshal.GetReference(span))
                fixed (byte* dPtr = _buf)
                {
                    int encoded = OmniBufSimd.Encode1ByteVarintsU32Simd(sPtr, dPtr + _pos, count);
                    _pos += encoded;
                    i = encoded;
                }
            }

            for (; i < count; i++)
            {
                WriteVarint(span[i]);
            }
#else
            for (int i = 0; i < count; i++)
            {
                WriteVarint(values[i]);
            }
#endif
        }

        EndContainer();
    }

    /// <summary>
    /// Reserves a 2-byte Prefix-Varint length slot on the container stack for single-pass encoding.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BeginContainer()
    {
        if (_depth >= _maxDepth)
        {
            ThrowMaxDepthExceeded(_depth + 1, _maxDepth);
        }

        if (_depth == _containerStack.Length)
        {
            GrowContainerStack();
        }

        EnsureSpace(2);
        _containerStack[_depth++] = _pos;
        _pos += 2;
    }

    /// <summary>
    /// Reserves a 2-byte or 4-byte Prefix-Varint length slot based on a body byte size hint.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BeginContainer(int sizeHint)
    {
        if (sizeHint > 16_383)
        {
            BeginContainerLarge();
            return;
        }

        BeginContainer();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void BeginContainerLarge()
    {
        if (_depth >= _maxDepth)
        {
            ThrowMaxDepthExceeded(_depth + 1, _maxDepth);
        }

        if (_depth == _containerStack.Length)
        {
            GrowContainerStack();
        }

        EnsureSpace(4);
        _containerStack[_depth++] = _pos | int.MinValue;
        _pos += 4;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowMaxDepthExceeded(int depth, int maxDepth = OmniBufConstants.MaxNestingDepth) =>
        throw new OmniBufException($"omnibuf: encode nesting depth {depth} exceeds maximum {maxDepth}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowContainerUnderflow() =>
        throw new OmniBufException("omnibuf: container stack underflow");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowContainerStack()
    {
        var next = new int[_containerStack.Length * 2];
        Array.Copy(_containerStack, next, _containerStack.Length);
        _containerStack = next;
    }

    /// <summary>
    /// Closes the active container scope and backpatches its Prefix-Varint byte length.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EndContainer()
    {
        if (_depth <= 0)
        {
            ThrowContainerUnderflow();
        }

        int rawEntry = _containerStack[--_depth];
        if (rawEntry < 0)
        {
            EndContainerLarge(rawEntry & int.MaxValue);
            return;
        }

        int lenPos = rawEntry;
        int bodyLen = _pos - (lenPos + 2);
        if (bodyLen <= 16_383)
        {
            WriteU16At(lenPos, (ushort)(((uint)bodyLen << 2) | 2u));
            return;
        }

        EndContainerOverflow(lenPos, bodyLen);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void EndContainerOverflow(int lenPos, int bodyLen)
    {
        int bodyStart = lenPos + 2;
        if (bodyLen <= 536_870_911)
        {
            EnsureSpace(2);
            _buf.AsSpan(bodyStart, bodyLen).CopyTo(_buf.AsSpan(lenPos + 4, bodyLen));
            WriteU32At(lenPos, ((uint)bodyLen << 3) | 4u);
            _pos += 2;
        }
        else
        {
            EnsureSpace(7);
            _buf.AsSpan(bodyStart, bodyLen).CopyTo(_buf.AsSpan(lenPos + 9, bodyLen));
            _buf[lenPos] = 0;
            WriteU64At(lenPos + 1, (ulong)bodyLen);
            _pos += 7;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void EndContainerLarge(int lenPos)
    {
        int bodyStart = lenPos + 4;
        int bodyLen = _pos - bodyStart;
        if (bodyLen <= 16_383)
        {
            if (bodyLen > 0)
            {
                _buf.AsSpan(bodyStart, bodyLen).CopyTo(_buf.AsSpan(lenPos + 2, bodyLen));
            }

            WriteU16At(lenPos, (ushort)(((uint)bodyLen << 2) | 2u));
            _pos -= 2;
        }
        else if (bodyLen <= 536_870_911)
        {
            WriteU32At(lenPos, ((uint)bodyLen << 3) | 4u);
        }
        else
        {
            EnsureSpace(5);
            _buf.AsSpan(bodyStart, bodyLen).CopyTo(_buf.AsSpan(lenPos + 9, bodyLen));
            _buf[lenPos] = 0;
            WriteU64At(lenPos + 1, (ulong)bodyLen);
            _pos += 5;
        }
    }

    public void BeginSubMsgField(uint fieldNum)
    {
        WriteTag(fieldNum, OmniBufWireType.SubMsg);
        BeginContainer();
    }

    public void BeginSubMsgField(uint fieldNum, int sizeHint)
    {
        WriteTag(fieldNum, OmniBufWireType.SubMsg);
        BeginContainer(sizeHint);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BeginSubMsgFieldTag1(byte encodedTag)
    {
        if (_depth >= _maxDepth)
        {
            ThrowMaxDepthExceeded(_depth + 1, _maxDepth);
        }

        if (_depth == _containerStack.Length)
        {
            GrowContainerStack();
        }

        EnsureSpace(3);
        int p = _pos;
        _buf[p] = encodedTag;
        _containerStack[_depth++] = p + 1;
        _pos = p + 3;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BeginSubMsgFieldTag1(byte encodedTag, int sizeHint)
    {
        if (sizeHint > 16_383)
        {
            WriteTag1(encodedTag);
            BeginContainerLarge();
            return;
        }

        BeginSubMsgFieldTag1(encodedTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BeginSubMsgFieldTag2(ushort encodedTagLE)
    {
        WriteTag2(encodedTagLE);
        BeginContainer();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BeginSubMsgFieldTag2(ushort encodedTagLE, int sizeHint)
    {
        WriteTag2(encodedTagLE);
        BeginContainer(sizeHint);
    }

    internal void BeginField0SubMsg()
    {
        WriteField0Tag();
        BeginContainer();
    }

    public void EndSubMsg() => EndContainer();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BeginArrayFieldTag1(byte encodedTag, OmniBufWireType elemType, int count, int minBodyHint = 0)
    {
        if ((uint)count <= 127u && minBodyHint <= 16_383)
        {
            int fixedW = OmniBufConstants.FixedElementWidth(elemType);
            if (fixedW == 0 || 2 + count * fixedW <= 16_383)
            {
                if (_depth >= _maxDepth)
                {
                    ThrowMaxDepthExceeded(_depth + 1, _maxDepth);
                }

                if (_depth == _containerStack.Length)
                {
                    GrowContainerStack();
                }

                EnsureSpace(5);
                int p = _pos;
                _buf[p] = encodedTag;
                _containerStack[_depth++] = p + 1;
                _buf[p + 3] = (byte)elemType;
                _buf[p + 4] = (byte)((count << 1) | 1);
                _pos = p + 5;
                return;
            }
        }

        BeginArrayFieldTag1Slow(encodedTag, elemType, count, minBodyHint);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void BeginArrayFieldTag1Slow(byte encodedTag, OmniBufWireType elemType, int count, int minBodyHint)
    {
        if (!OmniBufConstants.IsValidContainerElemType(elemType) || count < 0)
        {
            throw new OmniBufException($"omnibuf: invalid WireArray header ({elemType}, count={count})");
        }

        WriteTag1(encodedTag);
        long minElemWidth = Math.Max(1, OmniBufConstants.FixedElementWidth(elemType));
        long minBody = Math.Max(minBodyHint, 2L + (long)count * minElemWidth);
        if (minBody > 16_383)
        {
            BeginContainerLarge();
        }
        else
        {
            BeginContainer();
        }

        WriteRawByte((byte)elemType);
        WriteVarint((ulong)count);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BeginArrayFieldTag2(ushort encodedTagLE, OmniBufWireType elemType, int count, int minBodyHint = 0)
    {
        if (!OmniBufConstants.IsValidContainerElemType(elemType) || count < 0)
        {
            throw new OmniBufException($"omnibuf: invalid WireArray header ({elemType}, count={count})");
        }

        WriteTag2(encodedTagLE);
        long minElemWidth = Math.Max(1, OmniBufConstants.FixedElementWidth(elemType));
        long minBody = Math.Max(minBodyHint, 2L + (long)count * minElemWidth);
        if (minBody > 16_383)
        {
            BeginContainerLarge();
        }
        else
        {
            BeginContainer();
        }

        WriteRawByte((byte)elemType);
        WriteVarint((ulong)count);
    }

    public void BeginArrayField(uint fieldNum, OmniBufWireType elemType, int count, int minBodyHint = 0)
    {
        if (!OmniBufConstants.IsValidContainerElemType(elemType) || count < 0)
        {
            throw new OmniBufException($"omnibuf: invalid WireArray header ({elemType}, count={count})");
        }

        WriteTag(fieldNum, OmniBufWireType.Array);
        long minElemWidth = Math.Max(1, OmniBufConstants.FixedElementWidth(elemType));
        long minBody = Math.Max(minBodyHint, 2L + (long)count * minElemWidth);
        if (minBody > 16_383)
        {
            BeginContainerLarge();
        }
        else
        {
            BeginContainer();
        }

        WriteRawByte((byte)elemType);
        WriteVarint((ulong)count);
    }

    public void BeginArrayElement(OmniBufWireType elemType, int count)
    {
        if (!OmniBufConstants.IsValidContainerElemType(elemType) || count < 0)
        {
            throw new OmniBufException($"omnibuf: invalid WireArray header ({elemType}, count={count})");
        }

        long minElemWidth = Math.Max(1, OmniBufConstants.FixedElementWidth(elemType));
        long minBody = 2L + (long)count * minElemWidth;
        if (minBody > 16_383)
        {
            BeginContainerLarge();
        }
        else
        {
            BeginContainer();
        }

        WriteRawByte((byte)elemType);
        WriteVarint((ulong)count);
    }

    public void EndArray() => EndContainer();

    public void BeginMapField(uint fieldNum, OmniBufWireType keyType, OmniBufWireType valType, int count)
    {
        if (!OmniBufConstants.IsValidMapKeyType(keyType)
            || !OmniBufConstants.IsValidContainerElemType(valType)
            || count < 0)
        {
            throw new OmniBufException($"omnibuf: invalid WireMap header ({keyType}, {valType}, count={count})");
        }

        WriteTag(fieldNum, OmniBufWireType.Map);
        long minEntryWidth = Math.Max(1, OmniBufConstants.FixedElementWidth(keyType))
            + Math.Max(1, OmniBufConstants.FixedElementWidth(valType));
        long minBody = 3L + (long)count * minEntryWidth;
        if (minBody > 16_383)
        {
            BeginContainerLarge();
        }
        else
        {
            BeginContainer();
        }

        WriteRawByte((byte)keyType);
        WriteRawByte((byte)valType);
        WriteVarint((ulong)count);
    }

    public void BeginMapElement(OmniBufWireType keyType, OmniBufWireType valType, int count)
    {
        if (!OmniBufConstants.IsValidMapKeyType(keyType)
            || !OmniBufConstants.IsValidContainerElemType(valType)
            || count < 0)
        {
            throw new OmniBufException($"omnibuf: invalid WireMap header ({keyType}, {valType}, count={count})");
        }

        long minEntryWidth = Math.Max(1, OmniBufConstants.FixedElementWidth(keyType))
            + Math.Max(1, OmniBufConstants.FixedElementWidth(valType));
        long minBody = 3L + (long)count * minEntryWidth;
        if (minBody > 16_383)
        {
            BeginContainerLarge();
        }
        else
        {
            BeginContainer();
        }

        WriteRawByte((byte)keyType);
        WriteRawByte((byte)valType);
        WriteVarint((ulong)count);
    }

    public void EndMap() => EndContainer();
}
