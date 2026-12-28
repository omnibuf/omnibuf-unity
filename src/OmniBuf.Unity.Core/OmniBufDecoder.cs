using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace OmniBuf;

/// <summary>
/// Span-based reader, O(1) header-hop locator, and structural validator for OmniBuf binary packets.
/// Zero-dependency and 100% IL2CPP/AOT-safe on .NET Standard 2.1 and .NET 8.
/// </summary>
public ref struct OmniBufDecoder
{
    private readonly ReadOnlySpan<byte> _data;
    private int _pos;
    private readonly UnmarshalOptions _options;

    public OmniBufDecoder(ReadOnlySpan<byte> data, int maxDepth = OmniBufConstants.MaxNestingDepth)
        : this(data, new UnmarshalOptions(maxNestingDepth: maxDepth))
    {
    }

    public OmniBufDecoder(ReadOnlySpan<byte> data, UnmarshalOptions options)
    {
        options.ValidateMessageLength(data.Length);
        _data = data;
        _pos = 0;
        _options = options;
    }

    public ReadOnlySpan<byte> Data => _data;

    public int Position
    {
        readonly get => _pos;
        set
        {
            if ((uint)value > (uint)_data.Length)
            {
                throw new OmniBufException($"omnibuf: position {value} out of bounds ({_data.Length})");
            }

            _pos = value;
        }
    }

    public readonly int Remaining => _data.Length - _pos;

    public readonly bool IsAtEnd => _pos >= _data.Length;

    public readonly int MaxDepth => _options.MaxNestingDepth;

    public readonly UnmarshalOptions Options => _options;

    public ulong ReadVarint() => ReadVarint(_data, ref _pos);

    public (uint FieldNum, OmniBufWireType WireType) ReadTag() => ReadTag(_data, ref _pos);

    public ulong ReadUint() => ReadVarint(_data, ref _pos);

    public uint ReadUint32() => (uint)ReadVarint(_data, ref _pos);

    public uint ReadUint32Checked()
    {
        ulong v = ReadVarint(_data, ref _pos);
        if (v > uint.MaxValue)
        {
            throw new OmniBufException($"omnibuf: uint32 overflow ({v})");
        }

        return (uint)v;
    }

    public long ReadSint64() => OmniBufConstants.ZigZagDecode64(ReadVarint(_data, ref _pos));

    public int ReadSint32() => (int)OmniBufConstants.ZigZagDecode64(ReadVarint(_data, ref _pos));

    public int ReadSint32Checked()
    {
        long v = OmniBufConstants.ZigZagDecode64(ReadVarint(_data, ref _pos));
        if (v < int.MinValue || v > int.MaxValue)
        {
            throw new OmniBufException($"omnibuf: sint32 overflow ({v})");
        }

        return (int)v;
    }

    public bool ReadBoolElement() => ReadBoolElement(_data, ref _pos);

    public uint ReadFixed32() => ReadFixed32(_data, ref _pos);

    public int ReadSfixed32() => unchecked((int)ReadFixed32(_data, ref _pos));

    public float ReadFloat32() => OmniBufConstants.UInt32BitsToSingle(ReadFixed32(_data, ref _pos));

    public ulong ReadFixed64() => ReadFixed64(_data, ref _pos);

    public long ReadSfixed64() => unchecked((long)ReadFixed64(_data, ref _pos));

    public double ReadFloat64() => OmniBufConstants.UInt64BitsToDouble(ReadFixed64(_data, ref _pos));

    public string ReadString() => ReadString(_data, ref _pos);

    public ReadOnlySpan<byte> ReadBytesSpan() => ReadLenSlice(_data, ref _pos, 0);

    public byte[] ReadBytes() => ReadLenSlice(_data, ref _pos, 0).ToArray();

    public void SkipValue(OmniBufWireType wt, int depth = 0) =>
        ValidateValue(_data, ref _pos, wt, depth, _options);

    /// <summary>
    /// Decodes a TZCNT Prefix-Varint without throwing. Returns false on truncation or reserved markers.
    /// Rejects non-zero prefix bytes whose low 3 bits are zero: (b &amp; 0x07) == 0 &amp;&amp; b != 0.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryDecodeVarint(ReadOnlySpan<byte> data, out ulong value, out int bytesRead)
    {
        int len = data.Length;
        if (len == 0)
        {
            value = 0;
            bytesRead = 0;
            return false;
        }

        byte b0 = data[0];
        if ((b0 & 1) != 0)
        {
            value = (ulong)(b0 >> 1);
            bytesRead = 1;
            return true;
        }

        if ((b0 & 2) != 0)
        {
            if (len < 2)
            {
                value = 0;
                bytesRead = 0;
                return false;
            }

            value = (ulong)(BinaryPrimitives.ReadUInt16LittleEndian(data) >> 2);
            bytesRead = 2;
            return true;
        }

        if ((b0 & 4) != 0)
        {
            if (len < 4)
            {
                value = 0;
                bytesRead = 0;
                return false;
            }

            value = (ulong)(BinaryPrimitives.ReadUInt32LittleEndian(data) >> 3);
            bytesRead = 4;
            return true;
        }

        if (b0 != 0 || len < 9)
        {
            value = 0;
            bytesRead = 0;
            return false;
        }

        value = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(1));
        bytesRead = 9;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ReadVarint(ReadOnlySpan<byte> data, ref int pos)
    {
        int p = pos;
        int len = data.Length;
        if ((uint)p < (uint)len)
        {
            byte b0 = data[p];
            if ((b0 & 1) != 0)
            {
                pos = p + 1;
                return (ulong)(b0 >> 1);
            }

            int rem = len - p;
            if ((b0 & 2) != 0)
            {
                if (rem >= 2)
                {
                    pos = p + 2;
                    return (ulong)(BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(p, 2)) >> 2);
                }
            }
            else if ((b0 & 4) != 0)
            {
                if (rem >= 4)
                {
                    pos = p + 4;
                    return (ulong)(BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(p, 4)) >> 3);
                }
            }
            else if (b0 == 0 && rem >= 9)
            {
                pos = p + 9;
                return BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(p + 1, 8));
            }
        }

        ThrowInvalidVarint(p);
        return 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (uint FieldNum, OmniBufWireType WireType) ReadTag(ReadOnlySpan<byte> data, ref int pos)
    {
        ulong tag = ReadVarint(data, ref pos);
        ulong fieldNum64 = tag >> 4;
        if (fieldNum64 > OmniBufConstants.MaxFieldNumber)
        {
            ThrowFieldNumExceedsMax(fieldNum64);
        }

        uint fieldNum = (uint)fieldNum64;
        var wt = (OmniBufWireType)(tag & 0x0Fu);
        if (fieldNum == 0 && wt != OmniBufWireType.SubMsg)
        {
            ThrowInvalidField0WireType(wt);
        }

        return (fieldNum, wt);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SkipUnknownOrField0Tag(
        ReadOnlySpan<byte> data,
        ref int pos,
        ulong tag,
        int depth,
        UnmarshalOptions options)
    {
        ulong fieldNum64 = tag >> 4;
        if (fieldNum64 > OmniBufConstants.MaxFieldNumber)
        {
            ThrowFieldNumExceedsMax(fieldNum64);
        }

        var wt = (OmniBufWireType)(tag & 0x0Fu);
        if (fieldNum64 == 0)
        {
            if (wt != OmniBufWireType.SubMsg)
            {
                ThrowInvalidField0WireType(wt);
            }

            SchemaMeta.ValidateField0(data, ref pos, wt, depth, options);
            return;
        }

        ValidateValue(data, ref pos, wt, depth, options);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlySpan<byte> ReadLenSlice(ReadOnlySpan<byte> data, scoped ref int pos, int minBodyLen = 0)
    {
        int p = pos;
        ulong byteLen = ReadVarint(data, ref p);
        int remaining = data.Length - p;
        if (byteLen < (ulong)minBodyLen || byteLen > (ulong)remaining)
        {
            ThrowLenOutOfBounds(byteLen, p);
        }

        int len = (int)byteLen;
        pos = p + len;
        return data.Slice(p, len);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool ReadBoolElement(ReadOnlySpan<byte> data, ref int pos)
    {
        int p = pos;
        if ((uint)p >= (uint)data.Length)
        {
            ThrowTruncatedBool(p);
        }

        byte b = data[p];
        pos = p + 1;
        if (b > 1)
        {
            ThrowInvalidBoolPadding(b, p);
        }

        return b == 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ReadFixed32(ReadOnlySpan<byte> data, ref int pos)
    {
        int p = pos;
        if ((uint)p > (uint)data.Length || data.Length - p < 4)
        {
            ThrowTruncatedFixed32(p);
        }

        uint v = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(p, 4));
        pos = p + 4;
        return v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ReadFixed64(ReadOnlySpan<byte> data, ref int pos)
    {
        int p = pos;
        if ((uint)p > (uint)data.Length || data.Length - p < 8)
        {
            ThrowTruncatedFixed64(p);
        }

        ulong v = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(p, 8));
        pos = p + 8;
        return v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string ReadString(ReadOnlySpan<byte> data, ref int pos)
    {
        ReadOnlySpan<byte> strBytes = ReadLenSlice(data, ref pos, 0);
        return OmniBufConstants.DecodeUtf8Strict(strBytes);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseTypedArrayHeader(
        ReadOnlySpan<byte> body,
        OmniBufWireType expectedElemType,
        out int count,
        out int payloadOffset)
    {
        int bodyLen = body.Length;
        if (bodyLen < 2 || (OmniBufWireType)body[0] != expectedElemType)
        {
            count = 0;
            payloadOffset = 0;
            return false;
        }

        if (!TryDecodeVarint(body.Slice(1), out ulong countU, out int cn))
        {
            count = 0;
            payloadOffset = 0;
            return false;
        }

        payloadOffset = 1 + cn;
        int remaining = bodyLen - payloadOffset;
        if (remaining < 0)
        {
            count = 0;
            return false;
        }

        int width = OmniBufConstants.FixedElementWidth(expectedElemType);
        if (width == 1)
        {
            if (countU != (ulong)remaining)
            {
                count = 0;
                return false;
            }
        }
        else if (width == 4)
        {
            if ((remaining & 3) != 0 || countU != (ulong)(remaining >> 2))
            {
                count = 0;
                return false;
            }
        }
        else if (width == 8)
        {
            if ((remaining & 7) != 0 || countU != (ulong)(remaining >> 3))
            {
                count = 0;
                return false;
            }
        }
        else
        {
            if (countU == 0)
            {
                if (remaining != 0)
                {
                    count = 0;
                    return false;
                }
            }
            else if (countU > (ulong)remaining)
            {
                count = 0;
                return false;
            }
        }

        count = (int)countU;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseTypedMapHeader(
        ReadOnlySpan<byte> body,
        OmniBufWireType expectedKeyType,
        OmniBufWireType expectedValType,
        out int count,
        out int payloadOffset)
    {
        int bodyLen = body.Length;
        if (bodyLen < 3
            || (OmniBufWireType)body[0] != expectedKeyType
            || (OmniBufWireType)body[1] != expectedValType)
        {
            count = 0;
            payloadOffset = 0;
            return false;
        }

        if (!TryDecodeVarint(body.Slice(2), out ulong countU, out int cn))
        {
            count = 0;
            payloadOffset = 0;
            return false;
        }

        payloadOffset = 2 + cn;
        int remaining = bodyLen - payloadOffset;
        if (remaining < 0)
        {
            count = 0;
            return false;
        }

        if (countU == 0)
        {
            if (remaining != 0)
            {
                count = 0;
                return false;
            }
        }
        else if (countU > (ulong)(remaining >> 1))
        {
            count = 0;
            return false;
        }

        count = (int)countU;
        return true;
    }

    public static bool TryParseArrayHeader(
        ReadOnlySpan<byte> body,
        out OmniBufWireType elemType,
        out int count,
        out int payloadOffset)
    {
        elemType = default;
        count = 0;
        payloadOffset = 0;

        if (body.Length < 2)
        {
            return false;
        }

        elemType = (OmniBufWireType)body[0];
        if (!OmniBufConstants.IsValidContainerElemType(elemType))
        {
            return false;
        }

        return TryParseTypedArrayHeader(body, elemType, out count, out payloadOffset);
    }

    public static bool TryParseMapHeader(
        ReadOnlySpan<byte> body,
        out OmniBufWireType keyType,
        out OmniBufWireType valType,
        out int count,
        out int payloadOffset)
    {
        keyType = default;
        valType = default;
        count = 0;
        payloadOffset = 0;

        if (body.Length < 3)
        {
            return false;
        }

        keyType = (OmniBufWireType)body[0];
        valType = (OmniBufWireType)body[1];
        if (!OmniBufConstants.IsValidMapKeyType(keyType) || !OmniBufConstants.IsValidContainerElemType(valType))
        {
            return false;
        }

        return TryParseTypedMapHeader(body, keyType, valType, out count, out payloadOffset);
    }

    /// <summary>
    /// Fast header-level skip for O(1) field hopping (validates varint prefixes and bounds without deep recursion).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryFastSkipValue(ReadOnlySpan<byte> data, ref int pos, OmniBufWireType wt)
    {
        int n = data.Length;
        switch (wt)
        {
            case OmniBufWireType.Uint:
            case OmniBufWireType.Sint:
                {
                    int p = pos;
                    if ((uint)p >= (uint)n)
                    {
                        return false;
                    }

                    byte b0 = data[p];
                    if ((b0 & 1) != 0)
                    {
                        pos = p + 1;
                        return true;
                    }

                    if ((b0 & 2) != 0)
                    {
                        if (n - p < 2)
                        {
                            return false;
                        }

                        pos = p + 2;
                        return true;
                    }

                    if ((b0 & 4) != 0)
                    {
                        if (n - p < 4)
                        {
                            return false;
                        }

                        pos = p + 4;
                        return true;
                    }

                    if (b0 != 0 || n - p < 9)
                    {
                        return false;
                    }

                    pos = p + 9;
                    return true;
                }

            case OmniBufWireType.BoolFalse:
            case OmniBufWireType.BoolTrue:
                return (uint)pos <= (uint)n;

            case OmniBufWireType.Fixed32:
            case OmniBufWireType.Sfixed32:
            case OmniBufWireType.Float32:
                if ((uint)pos > (uint)n || n - pos < 4)
                {
                    return false;
                }

                pos += 4;
                return true;

            case OmniBufWireType.Fixed64:
            case OmniBufWireType.Sfixed64:
            case OmniBufWireType.Float64:
                if ((uint)pos > (uint)n || n - pos < 8)
                {
                    return false;
                }

                pos += 8;
                return true;

            case OmniBufWireType.String:
            case OmniBufWireType.Bytes:
            case OmniBufWireType.SubMsg:
                {
                    int p = pos;
                    if ((uint)p >= (uint)n || !TryDecodeVarint(data.Slice(p), out ulong len, out int ln))
                    {
                        return false;
                    }

                    p += ln;
                    if (len > (ulong)(n - p))
                    {
                        return false;
                    }

                    pos = p + (int)len;
                    return true;
                }

            case OmniBufWireType.Array:
            case OmniBufWireType.Map:
            case OmniBufWireType.Extended:
                {
                    int minBody = wt switch
                    {
                        OmniBufWireType.Array => 2,
                        OmniBufWireType.Map => 3,
                        _ => 1, // Extended requires >= 1 byte (1B ExtType subtype header)
                    };

                    if ((uint)pos >= (uint)n || !TryDecodeVarint(data.Slice(pos), out ulong len, out int ln))
                    {
                        return false;
                    }

                    pos += ln;
                    if (len < (ulong)minBody || len > (ulong)(n - pos))
                    {
                        return false;
                    }

                    ReadOnlySpan<byte> body = data.Slice(pos, (int)len);
                    if (wt == OmniBufWireType.Array && !TryParseArrayHeader(body, out _, out _, out _))
                    {
                        return false;
                    }

                    if (wt == OmniBufWireType.Map && !TryParseMapHeader(body, out _, out _, out _, out _))
                    {
                        return false;
                    }

                    pos += (int)len;
                    return true;
                }

            default:
                return false;
        }
    }

    public static void ValidateValue(
        ReadOnlySpan<byte> data,
        ref int pos,
        OmniBufWireType wt,
        int depth = 0,
        int maxDepth = OmniBufConstants.MaxNestingDepth) =>
        ValidateValue(data, ref pos, wt, depth, new UnmarshalOptions(maxNestingDepth: maxDepth));

    public static void ValidateValue(
        ReadOnlySpan<byte> data,
        ref int pos,
        OmniBufWireType wt,
        int depth,
        UnmarshalOptions options)
    {
        int maxDepth = options.MaxNestingDepth;
        if (depth > maxDepth)
        {
            ThrowMaxDepthExceeded(depth, maxDepth);
        }

        switch (wt)
        {
            case OmniBufWireType.Uint:
            case OmniBufWireType.Sint:
                _ = ReadVarint(data, ref pos);
                return;

            case OmniBufWireType.BoolFalse:
            case OmniBufWireType.BoolTrue:
                if ((uint)pos > (uint)data.Length)
                {
                    throw new OmniBufException("omnibuf: position out of bounds");
                }

                return;

            case OmniBufWireType.Fixed32:
            case OmniBufWireType.Sfixed32:
            case OmniBufWireType.Float32:
                _ = ReadFixed32(data, ref pos);
                return;

            case OmniBufWireType.Fixed64:
            case OmniBufWireType.Sfixed64:
            case OmniBufWireType.Float64:
                _ = ReadFixed64(data, ref pos);
                return;

            case OmniBufWireType.String:
                {
                    ReadOnlySpan<byte> strBytes = ReadLenSlice(data, ref pos, 0);
                    if (!OmniBufConstants.IsValidUtf8(strBytes))
                    {
                        throw new OmniBufException("omnibuf: invalid UTF-8 string payload");
                    }

                    return;
                }

            case OmniBufWireType.Bytes:
                _ = ReadLenSlice(data, ref pos, 0);
                return;

            case OmniBufWireType.SubMsg:
                {
                    ReadOnlySpan<byte> sub = ReadLenSlice(data, ref pos, 0);
                    ValidateMessage(sub, options, depth + 1);
                    return;
                }

            case OmniBufWireType.Array:
                {
                    if (depth + 1 > maxDepth)
                    {
                        ThrowMaxDepthExceeded(depth + 1, maxDepth);
                    }

                    ReadOnlySpan<byte> body = ReadLenSlice(data, ref pos, 2);
                    if (!TryParseArrayHeader(body, out OmniBufWireType elemType, out int count, out int p))
                    {
                        throw new OmniBufException("omnibuf: invalid WireArray header");
                    }

                    options.ValidateCollectionCount(count);
                    ValidateArrayBody(body, p, elemType, count, depth + 1, options);
                    return;
                }

            case OmniBufWireType.Map:
                {
                    if (depth + 1 > maxDepth)
                    {
                        ThrowMaxDepthExceeded(depth + 1, maxDepth);
                    }

                    ReadOnlySpan<byte> body = ReadLenSlice(data, ref pos, 3);
                    if (!TryParseMapHeader(body, out OmniBufWireType keyType, out OmniBufWireType valType, out int count, out int p))
                    {
                        throw new OmniBufException("omnibuf: invalid WireMap header");
                    }

                    options.ValidateCollectionCount(count);
                    for (int i = 0; i < count; i++)
                    {
                        ValidateContainerEntry(body, ref p, keyType, depth + 1, options);
                        ValidateContainerEntry(body, ref p, valType, depth + 1, options);
                    }

                    if (p != body.Length)
                    {
                        ThrowTrailingMapBytes();
                    }

                    return;
                }

            case OmniBufWireType.Extended:
                _ = ReadLenSlice(data, ref pos, 1);
                return;

            default:
                throw new OmniBufException($"omnibuf: unknown wire type {(byte)wt}");
        }
    }

    private static void ValidateArrayBody(
        ReadOnlySpan<byte> body,
        int p,
        OmniBufWireType elemType,
        int count,
        int depth,
        UnmarshalOptions options)
    {
        switch (elemType)
        {
            case OmniBufWireType.BoolFalse:
                if (body.Length - p != count)
                {
                    throw new OmniBufException("omnibuf: invalid bool array byte length");
                }

                if (!OmniBufSimd.AllValidBoolBytesSimd(body.Slice(p, count)))
                {
                    throw new OmniBufException("omnibuf: invalid bool byte in WireArray");
                }

                return;

            case OmniBufWireType.Uint:
            case OmniBufWireType.Sint:
                {
                    int fast = OmniBufSimd.Validate1ByteVarintsSimd(body.Slice(p), count);
                    p += fast;
                    for (int i = fast; i < count; i++)
                    {
                        _ = ReadVarint(body, ref p);
                    }

                    if (p != body.Length)
                    {
                        ThrowTrailingArrayBytes();
                    }

                    return;
                }

            case OmniBufWireType.Fixed32:
            case OmniBufWireType.Sfixed32:
            case OmniBufWireType.Float32:
                if (body.Length - p != count * 4)
                {
                    throw new OmniBufException("omnibuf: invalid 32-bit array byte length");
                }

                return;

            case OmniBufWireType.Fixed64:
            case OmniBufWireType.Sfixed64:
            case OmniBufWireType.Float64:
                if (body.Length - p != count * 8)
                {
                    throw new OmniBufException("omnibuf: invalid 64-bit array byte length");
                }

                return;
        }

        for (int i = 0; i < count; i++)
        {
            ValidateContainerEntry(body, ref p, elemType, depth, options);
        }

        if (p != body.Length)
        {
            ThrowTrailingArrayBytes();
        }
    }

    private static void ValidateContainerEntry(
        ReadOnlySpan<byte> body,
        ref int p,
        OmniBufWireType wt,
        int depth,
        UnmarshalOptions options)
    {
        if (wt == OmniBufWireType.BoolFalse)
        {
            _ = ReadBoolElement(body, ref p);
            return;
        }

        ValidateValue(body, ref p, wt, depth, options);
    }

    public static void ValidateMessage(
        ReadOnlySpan<byte> data,
        int depth = 0,
        int maxDepth = OmniBufConstants.MaxNestingDepth) =>
        ValidateMessage(data, new UnmarshalOptions(maxNestingDepth: maxDepth), depth);

    public static void ValidateMessage(
        ReadOnlySpan<byte> data,
        UnmarshalOptions options,
        int depth = 0)
    {
        if (depth == 0)
        {
            options.ValidateMessageLength(data.Length);
        }

        int maxDepth = options.MaxNestingDepth;
        if (depth > maxDepth)
        {
            ThrowMaxDepthExceeded(depth, maxDepth);
        }

        int pos = 0;
        while (pos < data.Length)
        {
            (uint fieldNum, OmniBufWireType wt) = ReadTag(data, ref pos);
            if (fieldNum == 0)
            {
                SchemaMeta.ValidateField0(data, ref pos, wt, depth, options);
            }
            else
            {
                ValidateValue(data, ref pos, wt, depth, options);
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowMaxDepthExceeded(int depth, int maxDepth) =>
        throw new OmniBufException($"omnibuf: nesting depth {depth} exceeds maximum {maxDepth}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowInvalidArrayHeader(string fieldDesc) =>
        throw new OmniBufException($"omnibuf: invalid WireArray header on {fieldDesc}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowInvalidMapHeader(string fieldDesc) =>
        throw new OmniBufException($"omnibuf: invalid WireMap header on {fieldDesc}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowTrailingArrayBytes() =>
        throw new OmniBufException("omnibuf: trailing bytes in WireArray");

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowTrailingMapBytes() =>
        throw new OmniBufException("omnibuf: trailing bytes in WireMap");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidVarint(int pos) =>
        throw new OmniBufException($"omnibuf: invalid or truncated Prefix-Varint at byte {pos}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowFieldNumExceedsMax(ulong fieldNum64) =>
        throw new OmniBufException($"omnibuf: field number {fieldNum64} exceeds maximum {OmniBufConstants.MaxFieldNumber}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidField0WireType(OmniBufWireType wt) =>
        throw new OmniBufException($"omnibuf: Field #0 requires SubMsg wire type, got {wt}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowLenOutOfBounds(ulong byteLen, int pos) =>
        throw new OmniBufException($"omnibuf: length-prefixed payload ({byteLen}B) out of bounds at {pos}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowTruncatedBool(int pos) =>
        throw new OmniBufException($"omnibuf: truncated bool element at {pos}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidBoolPadding(byte b, int pos) =>
        throw new OmniBufException($"omnibuf: invalid bool padding bits (0x{b:x2}) at {pos}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowTruncatedFixed32(int pos) =>
        throw new OmniBufException($"omnibuf: truncated 32-bit fixed value at {pos}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowTruncatedFixed64(int pos) =>
        throw new OmniBufException($"omnibuf: truncated 64-bit fixed value at {pos}");
}
