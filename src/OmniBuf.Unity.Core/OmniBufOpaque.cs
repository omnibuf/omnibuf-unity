using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace OmniBuf;

/// <summary>
/// Pinned-pointer O(1) header-hop field locators and zero-decode binary field splicing for Opaque views.
/// </summary>
public static unsafe class OmniBufOpaque
{
    public delegate T ElemReader<out T>(ReadOnlySpan<byte> data, ref int pos);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadVarintPtr(byte* cur, byte* end, out ulong value, out int bytesRead)
    {
        long rem = end - cur;
        if (rem <= 0)
        {
            value = 0;
            bytesRead = 0;
            return false;
        }

        byte b0 = *cur;
        if ((b0 & 1) != 0)
        {
            value = (ulong)(b0 >> 1);
            bytesRead = 1;
            return true;
        }

        if ((b0 & 2) != 0)
        {
            if (rem < 2)
            {
                value = 0;
                bytesRead = 0;
                return false;
            }

            ushort u16 = *(ushort*)cur;
            if (!BitConverter.IsLittleEndian) u16 = BinaryPrimitives.ReverseEndianness(u16);
            value = (ulong)(u16 >> 2);
            bytesRead = 2;
            return true;
        }

        if ((b0 & 4) != 0)
        {
            if (rem < 4)
            {
                value = 0;
                bytesRead = 0;
                return false;
            }

            uint u32 = *(uint*)cur;
            if (!BitConverter.IsLittleEndian) u32 = BinaryPrimitives.ReverseEndianness(u32);
            value = (ulong)(u32 >> 3);
            bytesRead = 4;
            return true;
        }

        if (b0 != 0 || rem < 9)
        {
            value = 0;
            bytesRead = 0;
            return false;
        }

        ulong u64 = *(ulong*)(cur + 1);
        if (!BitConverter.IsLittleEndian) u64 = BinaryPrimitives.ReverseEndianness(u64);
        value = u64;
        bytesRead = 9;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryFastSkipPtr(ref byte* cur, byte* end, OmniBufWireType wt)
    {
        byte* p = cur;
        long rem = end - p;
        switch (wt)
        {
            case OmniBufWireType.Uint:
            case OmniBufWireType.Sint:
                {
                    if (rem <= 0) return false;
                    byte b0 = *p;
                    if ((b0 & 1) != 0) { cur = p + 1; return true; }
                    if ((b0 & 2) != 0) { if (rem < 2) return false; cur = p + 2; return true; }
                    if ((b0 & 4) != 0) { if (rem < 4) return false; cur = p + 4; return true; }
                    if (b0 != 0 || rem < 9) return false;
                    cur = p + 9;
                    return true;
                }

            case OmniBufWireType.BoolFalse:
            case OmniBufWireType.BoolTrue:
                return true;

            case OmniBufWireType.Fixed32:
            case OmniBufWireType.Sfixed32:
            case OmniBufWireType.Float32:
                if (rem < 4) return false;
                cur = p + 4;
                return true;

            case OmniBufWireType.Fixed64:
            case OmniBufWireType.Sfixed64:
            case OmniBufWireType.Float64:
                if (rem < 8) return false;
                cur = p + 8;
                return true;

            case OmniBufWireType.String:
            case OmniBufWireType.Bytes:
            case OmniBufWireType.SubMsg:
                {
                    if (rem <= 0) return false;
                    byte b0 = *p;
                    ulong len;
                    if ((b0 & 1) != 0)
                    {
                        len = (ulong)(b0 >> 1);
                        p++;
                    }
                    else if ((b0 & 2) != 0 && rem >= 2)
                    {
                        ushort u16 = *(ushort*)p;
                        if (!BitConverter.IsLittleEndian) u16 = BinaryPrimitives.ReverseEndianness(u16);
                        len = (ulong)(u16 >> 2);
                        p += 2;
                    }
                    else
                    {
                        if (!TryReadVarintPtr(p, end, out len, out int ln)) return false;
                        p += ln;
                    }

                    if (len > (ulong)(end - p)) return false;
                    cur = p + (int)len;
                    return true;
                }

            case OmniBufWireType.Array:
            case OmniBufWireType.Map:
            case OmniBufWireType.Extended:
                {
                    if (!TryReadVarintPtr(p, end, out ulong len, out int ln)) return false;
                    p += ln;
                    int minBody = wt == OmniBufWireType.Array ? 2 : (wt == OmniBufWireType.Map ? 3 : 1);
                    if (len < (ulong)minBody || len > (ulong)(end - p)) return false;
                    var body = new ReadOnlySpan<byte>(p, (int)len);
                    if (wt == OmniBufWireType.Array && !OmniBufDecoder.TryParseArrayHeader(body, out _, out _, out _)) return false;
                    if (wt == OmniBufWireType.Map && !OmniBufDecoder.TryParseMapHeader(body, out _, out _, out _, out _)) return false;
                    cur = p + (int)len;
                    return true;
                }

            default:
                return false;
        }
    }

    public static bool LocateField(
        ReadOnlySpan<byte> packet,
        uint targetField,
        out ReadOnlySpan<byte> valueSlice,
        out OmniBufWireType wireType)
    {
        return LocateFieldMask(packet, targetField, 0xFFFF, out valueSlice, out wireType);
    }

    public static bool LocateFieldMask(
        ReadOnlySpan<byte> packet,
        uint targetField,
        ushort expectedMask,
        out ReadOnlySpan<byte> valueSlice,
        out OmniBufWireType wireType,
        int depth = 0,
        int maxDepth = OmniBufConstants.MaxNestingDepth)
    {
        int foundStart = -1;
        int foundLen = 0;
        OmniBufWireType foundWt = default;

        fixed (byte* basePtr = &MemoryMarshal.GetReference(packet))
        {
            byte* cur = basePtr;
            byte* end = basePtr + packet.Length;
            while (cur < end)
            {
                if (!TryReadVarintPtr(cur, end, out ulong tag, out int tn) || (tag >> 4) > OmniBufConstants.MaxFieldNumber)
                {
                    ThrowCorruptPacket("invalid tag in Opaque packet", (int)(cur - basePtr));
                }

                cur += tn;
                uint fnum = (uint)(tag >> 4);
                var wt = (OmniBufWireType)(tag & 0x0Fu);
                if (fnum == 0)
                {
                    int pos = (int)(cur - basePtr);
                    SchemaMeta.ValidateField0(packet, ref pos, wt, depth, maxDepth);
                    cur = basePtr + pos;
                    continue;
                }

                byte* valStart = cur;
                if (!TryFastSkipPtr(ref cur, end, wt))
                {
                    ThrowCorruptPacket("truncated or malformed field payload in Opaque packet", (int)(valStart - basePtr));
                }

                if (fnum == targetField && ((expectedMask & (1u << (byte)wt)) != 0))
                {
                    foundStart = (int)(valStart - basePtr);
                    foundLen = (int)(cur - valStart);
                    foundWt = wt;
                }
            }
        }

        if (foundStart >= 0)
        {
            valueSlice = packet.Slice(foundStart, foundLen);
            wireType = foundWt;
            return true;
        }

        valueSlice = default;
        wireType = default;
        return false;
    }

    public static bool TryReadUint(ReadOnlySpan<byte> packet, uint fieldNum, out ulong value)
    {
        if (LocateFieldMask(packet, fieldNum, 1 << (byte)OmniBufWireType.Uint, out ReadOnlySpan<byte> val, out _))
        {
            int p = 0;
            value = OmniBufDecoder.ReadVarint(val, ref p);
            if (p != val.Length)
            {
                ThrowCorruptPacket("trailing bytes in Uint field", p);
            }

            return true;
        }

        value = 0;
        return false;
    }

    public static bool TryReadSint(ReadOnlySpan<byte> packet, uint fieldNum, out long value)
    {
        if (LocateFieldMask(packet, fieldNum, 1 << (byte)OmniBufWireType.Sint, out ReadOnlySpan<byte> val, out _))
        {
            int p = 0;
            ulong u = OmniBufDecoder.ReadVarint(val, ref p);
            if (p != val.Length)
            {
                ThrowCorruptPacket("trailing bytes in Sint field", p);
            }

            value = OmniBufConstants.ZigZagDecode64(u);
            return true;
        }

        value = 0;
        return false;
    }

    public static bool TryReadBool(ReadOnlySpan<byte> packet, uint fieldNum, out bool value)
    {
        const ushort mask = (1 << (byte)OmniBufWireType.BoolFalse) | (1 << (byte)OmniBufWireType.BoolTrue);
        if (LocateFieldMask(packet, fieldNum, mask, out _, out OmniBufWireType wt))
        {
            value = wt == OmniBufWireType.BoolTrue;
            return true;
        }

        value = false;
        return false;
    }

    public static bool TryReadFixed32(ReadOnlySpan<byte> packet, uint fieldNum, OmniBufWireType expectedWt, out uint bits)
    {
        if (LocateFieldMask(packet, fieldNum, (ushort)(1u << (byte)expectedWt), out ReadOnlySpan<byte> val, out _))
        {
            int p = 0;
            bits = OmniBufDecoder.ReadFixed32(val, ref p);
            return true;
        }

        bits = 0;
        return false;
    }

    public static bool TryReadFixed64(ReadOnlySpan<byte> packet, uint fieldNum, OmniBufWireType expectedWt, out ulong bits)
    {
        if (LocateFieldMask(packet, fieldNum, (ushort)(1u << (byte)expectedWt), out ReadOnlySpan<byte> val, out _))
        {
            int p = 0;
            bits = OmniBufDecoder.ReadFixed64(val, ref p);
            return true;
        }

        bits = 0;
        return false;
    }

    public static bool TryReadString(ReadOnlySpan<byte> packet, uint fieldNum, out string value)
    {
        if (LocateFieldMask(packet, fieldNum, 1 << (byte)OmniBufWireType.String, out ReadOnlySpan<byte> val, out _))
        {
            int p = 0;
            value = OmniBufDecoder.ReadString(val, ref p);
            if (p != val.Length)
            {
                ThrowCorruptPacket("trailing bytes in String field", p);
            }

            return true;
        }

        value = string.Empty;
        return false;
    }

    public static bool TryReadStringSpan(ReadOnlySpan<byte> packet, uint fieldNum, out ReadOnlySpan<byte> utf8Bytes)
    {
        if (LocateFieldMask(packet, fieldNum, 1 << (byte)OmniBufWireType.String, out ReadOnlySpan<byte> val, out _))
        {
            int p = 0;
            utf8Bytes = OmniBufDecoder.ReadLenSlice(val, ref p, 0);
            if (p != val.Length)
            {
                ThrowCorruptPacket("trailing bytes in String field", p);
            }

            if (!OmniBufConstants.IsValidUtf8(utf8Bytes))
            {
                throw new OmniBufException("omnibuf: invalid UTF-8 string payload");
            }

            return true;
        }

        utf8Bytes = ReadOnlySpan<byte>.Empty;
        return false;
    }

    public static bool TryReadBytes(ReadOnlySpan<byte> packet, uint fieldNum, out byte[] value)
    {
        if (TryReadBytesSpan(packet, fieldNum, out ReadOnlySpan<byte> slice))
        {
            value = slice.ToArray();
            return true;
        }

        value = Array.Empty<byte>();
        return false;
    }

    public static bool TryReadBytesSpan(ReadOnlySpan<byte> packet, uint fieldNum, out ReadOnlySpan<byte> value)
    {
        if (LocateFieldMask(packet, fieldNum, 1 << (byte)OmniBufWireType.Bytes, out ReadOnlySpan<byte> val, out _))
        {
            int p = 0;
            value = OmniBufDecoder.ReadLenSlice(val, ref p, 0);
            if (p != val.Length)
            {
                ThrowCorruptPacket("trailing bytes in Bytes field", p);
            }

            return true;
        }

        value = ReadOnlySpan<byte>.Empty;
        return false;
    }

    /// <summary>
    /// Reads a nested string (for example, peer.location.city) in a single pinned pointer pass
    /// without decoding unrelated fields or allocating intermediate slices or message objects.
    /// </summary>
    public static bool TryReadNestedString(ReadOnlySpan<byte> packet, uint subMsgField, uint targetField, out string value)
    {
        byte* foundStrPtr = null;
        int foundStrLen = -1;

        fixed (byte* basePtr = &MemoryMarshal.GetReference(packet))
        {
            byte* cur = basePtr;
            byte* end = basePtr + packet.Length;
            while (cur < end)
            {
                ulong tag;
                byte b0 = *cur;
                if ((b0 & 1) != 0)
                {
                    tag = (ulong)(b0 >> 1);
                    cur++;
                }
                else if (!TryReadVarintPtr(cur, end, out tag, out int tn))
                {
                    ThrowCorruptPacket("invalid outer tag in TryReadNestedString", (int)(cur - basePtr));
                    value = string.Empty;
                    return false;
                }
                else
                {
                    cur += tn;
                }

                ulong fnum64 = tag >> 4;
                if (fnum64 > OmniBufConstants.MaxFieldNumber)
                {
                    ThrowCorruptPacket("invalid outer tag in TryReadNestedString", (int)(cur - basePtr));
                }

                uint fnum = (uint)fnum64;
                var wt = (OmniBufWireType)(tag & 0x0Fu);
                if (fnum == 0)
                {
                    int pos = (int)(cur - basePtr);
                    SchemaMeta.ValidateField0(packet, ref pos, wt, 0, OmniBufConstants.MaxNestingDepth);
                    cur = basePtr + pos;
                    continue;
                }

                if (fnum == subMsgField && wt == OmniBufWireType.SubMsg)
                {
                    if (!TryReadVarintPtr(cur, end, out ulong subLenU, out int sln) || subLenU > (ulong)(end - cur - sln))
                    {
                        ThrowCorruptPacket("truncated SubMsg payload in TryReadNestedString", (int)(cur - basePtr));
                    }

                    byte* subBodyStart = cur + sln;
                    int subLen = (int)subLenU;
                    byte* subCur = subBodyStart;
                    byte* subEnd = subBodyStart + subLen;
                    cur = subEnd;

                    while (subCur < subEnd)
                    {
                        ulong innerTag;
                        byte ib0 = *subCur;
                        if ((ib0 & 1) != 0)
                        {
                            innerTag = (ulong)(ib0 >> 1);
                            subCur++;
                        }
                        else if (!TryReadVarintPtr(subCur, subEnd, out innerTag, out int itn))
                        {
                            ThrowCorruptPacket("invalid inner tag in TryReadNestedString", (int)(subCur - basePtr));
                            value = string.Empty;
                            return false;
                        }
                        else
                        {
                            subCur += itn;
                        }

                        ulong ifnum64 = innerTag >> 4;
                        if (ifnum64 > OmniBufConstants.MaxFieldNumber)
                        {
                            ThrowCorruptPacket("invalid inner tag in TryReadNestedString", (int)(subCur - basePtr));
                        }

                        uint ifnum = (uint)ifnum64;
                        var iwt = (OmniBufWireType)(innerTag & 0x0Fu);
                        if (ifnum == 0)
                        {
                            ReadOnlySpan<byte> subSpan = packet.Slice((int)(subBodyStart - basePtr), subLen);
                            int ipos = (int)(subCur - subBodyStart);
                            SchemaMeta.ValidateField0(subSpan, ref ipos, iwt, 1, OmniBufConstants.MaxNestingDepth);
                            subCur = subBodyStart + ipos;
                            continue;
                        }

                        if (ifnum == targetField && iwt == OmniBufWireType.String)
                        {
                            if (!TryReadVarintPtr(subCur, subEnd, out ulong sLenU, out int sLenN) || sLenU > (ulong)(subEnd - subCur - sLenN))
                            {
                                ThrowCorruptPacket("truncated nested String field", (int)(subCur - basePtr));
                            }

                            foundStrPtr = subCur + sLenN;
                            foundStrLen = (int)sLenU;
                            subCur = foundStrPtr + foundStrLen;
                            continue;
                        }

                        if (!TryFastSkipPtr(ref subCur, subEnd, iwt))
                        {
                            ThrowCorruptPacket("truncated inner payload in TryReadNestedString", (int)(subCur - basePtr));
                        }
                    }

                    continue;
                }

                if (!TryFastSkipPtr(ref cur, end, wt))
                {
                    ThrowCorruptPacket("truncated field payload in TryReadNestedString", (int)(cur - basePtr));
                }
            }

            if (foundStrLen < 0)
            {
                value = string.Empty;
                return false;
            }

            if (foundStrLen == 0)
            {
                value = string.Empty;
                return true;
            }

#if NET8_0_OR_GREATER
            value = OmniBufSimd.DecodeUtf8StrictPinned(foundStrPtr, foundStrLen);
#else
            value = OmniBufConstants.DecodeUtf8Strict(new ReadOnlySpan<byte>(foundStrPtr, foundStrLen));
#endif
            return true;
        }
    }

    /// <summary>
    /// Zero-allocation fast path for reading a single-segment SubMsg field slice directly from <paramref name="packet"/>.
    /// Falls back to allocating a concatenated buffer only when the SubMsg field repeats across multiple segments.
    /// </summary>
    public static bool TryReadSubMsgSpan(ReadOnlySpan<byte> packet, uint fieldNum, out ReadOnlySpan<byte> subMsgSpan)
    {
        int singleStart = -1;
        int singleLen = 0;
        byte[]? merged = null;
        int mergedLen = 0;
        int matchCount = 0;

        fixed (byte* basePtr = &MemoryMarshal.GetReference(packet))
        {
            byte* cur = basePtr;
            byte* end = basePtr + packet.Length;
            while (cur < end)
            {
                if (!TryReadVarintPtr(cur, end, out ulong tag, out int tn) || (tag >> 4) > OmniBufConstants.MaxFieldNumber)
                {
                    ThrowCorruptPacket("invalid tag in TryReadSubMsgSpan", (int)(cur - basePtr));
                }

                cur += tn;
                uint fnum = (uint)(tag >> 4);
                var wt = (OmniBufWireType)(tag & 0x0Fu);
                if (fnum == 0)
                {
                    int pos = (int)(cur - basePtr);
                    SchemaMeta.ValidateField0(packet, ref pos, wt, 0, OmniBufConstants.MaxNestingDepth);
                    cur = basePtr + pos;
                    continue;
                }

                if (fnum == fieldNum && wt == OmniBufWireType.SubMsg)
                {
                    if (!TryReadVarintPtr(cur, end, out ulong lenU, out int ln) || lenU > (ulong)(end - cur - ln))
                    {
                        ThrowCorruptPacket("truncated SubMsg in TryReadSubMsgSpan", (int)(cur - basePtr));
                    }

                    int bodyStart = (int)(cur + ln - basePtr);
                    int bodyLen = (int)lenU;
                    cur += ln + bodyLen;

                    matchCount++;
                    if (matchCount == 1)
                    {
                        singleStart = bodyStart;
                        singleLen = bodyLen;
                    }
                    else
                    {
                        ReadOnlySpan<byte> body = packet.Slice(bodyStart, bodyLen);
                        if (merged is null)
                        {
                            ReadOnlySpan<byte> first = packet.Slice(singleStart, singleLen);
                            OmniBufDecoder.ValidateMessage(first, 1, OmniBufConstants.MaxNestingDepth);
                            OmniBufDecoder.ValidateMessage(body, 1, OmniBufConstants.MaxNestingDepth);
                            merged = new byte[Math.Max(16, singleLen + bodyLen)];
                            first.CopyTo(merged);
                            body.CopyTo(merged.AsSpan(singleLen));
                            mergedLen = singleLen + bodyLen;
                        }
                        else
                        {
                            OmniBufDecoder.ValidateMessage(body, 1, OmniBufConstants.MaxNestingDepth);
                            int needed = mergedLen + bodyLen;
                            if (needed > merged.Length)
                            {
                                var grown = new byte[Math.Max(merged.Length * 2, needed)];
                                Buffer.BlockCopy(merged, 0, grown, 0, mergedLen);
                                merged = grown;
                            }

                            body.CopyTo(merged.AsSpan(mergedLen));
                            mergedLen = needed;
                        }
                    }

                    continue;
                }

                if (!TryFastSkipPtr(ref cur, end, wt))
                {
                    ThrowCorruptPacket("truncated field payload in TryReadSubMsgSpan", (int)(cur - basePtr));
                }
            }
        }

        if (matchCount == 0)
        {
            subMsgSpan = ReadOnlySpan<byte>.Empty;
            return false;
        }

        subMsgSpan = matchCount == 1 ? packet.Slice(singleStart, singleLen) : merged.AsSpan(0, mergedLen);
        return true;
    }

    public static bool TryReadSubMsgBytes(ReadOnlySpan<byte> packet, uint fieldNum, out byte[] subMsgBytes)
    {
        if (!TryReadSubMsgSpan(packet, fieldNum, out ReadOnlySpan<byte> span))
        {
            subMsgBytes = Array.Empty<byte>();
            return false;
        }

        subMsgBytes = span.ToArray();
        return true;
    }

    public static List<T> ReadArray<T>(
        ReadOnlySpan<byte> packet,
        uint fieldNum,
        OmniBufWireType expectedElemWt,
        ElemReader<T> reader) =>
        ReadArray(packet, fieldNum, expectedElemWt, reader, UnmarshalOptions.Default);

    public static List<T> ReadArray<T>(
        ReadOnlySpan<byte> packet,
        uint fieldNum,
        OmniBufWireType expectedElemWt,
        ElemReader<T> reader,
        UnmarshalOptions options)
    {
        if (reader is null)
        {
            throw new ArgumentNullException(nameof(reader));
        }

        int maxDepth = options.MaxNestingDepth;
        var result = new List<T>();
        int pos = 0;
        while (pos < packet.Length)
        {
            if (!OmniBufDecoder.TryDecodeVarint(packet.Slice(pos), out ulong tag, out int tn)
                || (tag >> 4) > OmniBufConstants.MaxFieldNumber)
            {
                ThrowCorruptPacket("invalid tag in ReadArray", pos);
            }

            pos += tn;
            uint fnum = (uint)(tag >> 4);
            var wt = (OmniBufWireType)(tag & 0x0Fu);
            if (fnum == 0)
            {
                SchemaMeta.ValidateField0(packet, ref pos, wt, 0, maxDepth);
                continue;
            }

            if (fnum == fieldNum && wt == OmniBufWireType.Array)
            {
                ReadOnlySpan<byte> body = OmniBufDecoder.ReadLenSlice(packet, ref pos, 2);
                if (!OmniBufDecoder.TryParseArrayHeader(body, out OmniBufWireType elemWt, out int count, out int p)
                    || elemWt != expectedElemWt)
                {
                    ThrowCorruptPacket($"invalid WireArray header on field #{fieldNum}", pos);
                }

                options.ValidateCollectionCount((long)result.Count + count);
                for (int i = 0; i < count; i++)
                {
                    result.Add(reader(body, ref p));
                }

                if (p != body.Length)
                {
                    ThrowCorruptPacket($"trailing bytes in WireArray on field #{fieldNum}", p);
                }

                continue;
            }

            if (!OmniBufDecoder.TryFastSkipValue(packet, ref pos, wt))
            {
                ThrowCorruptPacket("truncated field payload in ReadArray", pos);
            }
        }

        return result;
    }

    public static Dictionary<TKey, TVal> ReadMap<TKey, TVal>(
        ReadOnlySpan<byte> packet,
        uint fieldNum,
        OmniBufWireType expectedKeyWt,
        OmniBufWireType expectedValWt,
        ElemReader<TKey> keyReader,
        ElemReader<TVal> valReader,
        IEqualityComparer<TKey>? comparer = null)
        where TKey : notnull =>
        ReadMap(packet, fieldNum, expectedKeyWt, expectedValWt, keyReader, valReader, comparer, UnmarshalOptions.Default);

    public static Dictionary<TKey, TVal> ReadMap<TKey, TVal>(
        ReadOnlySpan<byte> packet,
        uint fieldNum,
        OmniBufWireType expectedKeyWt,
        OmniBufWireType expectedValWt,
        ElemReader<TKey> keyReader,
        ElemReader<TVal> valReader,
        UnmarshalOptions options)
        where TKey : notnull =>
        ReadMap(packet, fieldNum, expectedKeyWt, expectedValWt, keyReader, valReader, null, options);

    public static Dictionary<TKey, TVal> ReadMap<TKey, TVal>(
        ReadOnlySpan<byte> packet,
        uint fieldNum,
        OmniBufWireType expectedKeyWt,
        OmniBufWireType expectedValWt,
        ElemReader<TKey> keyReader,
        ElemReader<TVal> valReader,
        IEqualityComparer<TKey>? comparer,
        UnmarshalOptions options)
        where TKey : notnull
    {
        if (keyReader is null)
        {
            throw new ArgumentNullException(nameof(keyReader));
        }

        if (valReader is null)
        {
            throw new ArgumentNullException(nameof(valReader));
        }

        int maxDepth = options.MaxNestingDepth;
        var result = new Dictionary<TKey, TVal>(comparer);
        int pos = 0;
        while (pos < packet.Length)
        {
            if (!OmniBufDecoder.TryDecodeVarint(packet.Slice(pos), out ulong tag, out int tn)
                || (tag >> 4) > OmniBufConstants.MaxFieldNumber)
            {
                ThrowCorruptPacket("invalid tag in ReadMap", pos);
            }

            pos += tn;
            uint fnum = (uint)(tag >> 4);
            var wt = (OmniBufWireType)(tag & 0x0Fu);
            if (fnum == 0)
            {
                SchemaMeta.ValidateField0(packet, ref pos, wt, 0, maxDepth);
                continue;
            }

            if (fnum == fieldNum && wt == OmniBufWireType.Map)
            {
                ReadOnlySpan<byte> body = OmniBufDecoder.ReadLenSlice(packet, ref pos, 3);
                if (!OmniBufDecoder.TryParseMapHeader(body, out OmniBufWireType kWt, out OmniBufWireType vWt, out int count, out int p)
                    || kWt != expectedKeyWt
                    || vWt != expectedValWt)
                {
                    ThrowCorruptPacket($"invalid WireMap header on field #{fieldNum}", pos);
                }

                options.ValidateCollectionCount(count);
                for (int i = 0; i < count; i++)
                {
                    TKey k = keyReader(body, ref p);
                    TVal v = valReader(body, ref p);
                    result[k] = v;
                    options.ValidateCollectionCount(result.Count);
                }

                if (p != body.Length)
                {
                    ThrowCorruptPacket($"trailing bytes in WireMap on field #{fieldNum}", p);
                }

                continue;
            }

            if (!OmniBufDecoder.TryFastSkipValue(packet, ref pos, wt))
            {
                ThrowCorruptPacket("truncated field payload in ReadMap", pos);
            }
        }

        return result;
    }

    public static uint ReadElemUint32(ReadOnlySpan<byte> data, ref int pos) => (uint)OmniBufDecoder.ReadVarint(data, ref pos);

    public static ulong ReadElemUint64(ReadOnlySpan<byte> data, ref int pos) => OmniBufDecoder.ReadVarint(data, ref pos);

    public static int ReadElemSint32(ReadOnlySpan<byte> data, ref int pos) => (int)OmniBufConstants.ZigZagDecode64(OmniBufDecoder.ReadVarint(data, ref pos));

    public static long ReadElemSint64(ReadOnlySpan<byte> data, ref int pos) => OmniBufConstants.ZigZagDecode64(OmniBufDecoder.ReadVarint(data, ref pos));

    public static bool ReadElemBool(ReadOnlySpan<byte> data, ref int pos) => OmniBufDecoder.ReadBoolElement(data, ref pos);

    public static uint ReadElemFixed32(ReadOnlySpan<byte> data, ref int pos) => OmniBufDecoder.ReadFixed32(data, ref pos);

    public static ulong ReadElemFixed64(ReadOnlySpan<byte> data, ref int pos) => OmniBufDecoder.ReadFixed64(data, ref pos);

    public static int ReadElemSfixed32(ReadOnlySpan<byte> data, ref int pos) => unchecked((int)OmniBufDecoder.ReadFixed32(data, ref pos));

    public static long ReadElemSfixed64(ReadOnlySpan<byte> data, ref int pos) => unchecked((long)OmniBufDecoder.ReadFixed64(data, ref pos));

    public static float ReadElemFloat32(ReadOnlySpan<byte> data, ref int pos) => OmniBufConstants.UInt32BitsToSingle(OmniBufDecoder.ReadFixed32(data, ref pos));

    public static double ReadElemFloat64(ReadOnlySpan<byte> data, ref int pos) => OmniBufConstants.UInt64BitsToDouble(OmniBufDecoder.ReadFixed64(data, ref pos));

    public static string ReadElemString(ReadOnlySpan<byte> data, ref int pos) => OmniBufDecoder.ReadString(data, ref pos);

    public static byte[] ReadElemBytes(ReadOnlySpan<byte> data, ref int pos) => OmniBufDecoder.ReadLenSlice(data, ref pos, 0).ToArray();

    /// <summary>
    /// Splices modified fields into an OmniBuf packet without decoding untouched fields.
    /// </summary>
    public static byte[] SpliceFields(
        ReadOnlySpan<byte> packet,
        ulong dirtyMaskLow,
        HashSet<uint>? dirtyOverflow,
        Action<OmniBufEncoder, uint> appendDirtyField)
    {
        return SpliceFieldsWithPrefix(ReadOnlySpan<byte>.Empty, packet, dirtyMaskLow, dirtyOverflow, appendDirtyField);
    }

    public static byte[] SpliceFieldsStruct<TWriter>(
        ReadOnlySpan<byte> packet,
        ulong dirtyMaskLow,
        HashSet<uint>? dirtyOverflow,
        in TWriter writer,
        bool stripField0 = false)
        where TWriter : struct, IOmniBufDirtyFieldWriter
    {
        if (!stripField0 && dirtyMaskLow == 0 && (dirtyOverflow is null || dirtyOverflow.Count == 0))
        {
            return packet.ToArray();
        }

        OmniBufEncoder enc = OmniBufEncoder.RentThreadLocal(out bool rented);
        try
        {
            SpliceFieldsStructTo(enc, packet, dirtyMaskLow, dirtyOverflow, in writer, stripField0);
            return enc.ToArray();
        }
        finally
        {
            OmniBufEncoder.ReturnThreadLocal(enc, rented);
        }
    }

    public static void SpliceFieldsStructTo<TWriter>(
        OmniBufEncoder enc,
        ReadOnlySpan<byte> packet,
        ulong dirtyMaskLow,
        HashSet<uint>? dirtyOverflow,
        in TWriter writer,
        bool stripField0 = false,
        int depth = 0,
        int maxDepth = OmniBufConstants.MaxNestingDepth)
        where TWriter : struct, IOmniBufDirtyFieldWriter
    {
        if (enc is null)
        {
            throw new ArgumentNullException(nameof(enc));
        }

        if (!stripField0 && dirtyMaskLow == 0 && (dirtyOverflow is null || dirtyOverflow.Count == 0))
        {
            enc.WriteRawBytes(packet);
            return;
        }

        fixed (byte* basePtr = &MemoryMarshal.GetReference(packet))
        {
            byte* runStart = basePtr;
            byte* cur = basePtr;
            byte* end = basePtr + packet.Length;
            while (cur < end)
            {
                byte* fieldStart = cur;
                ulong tag;
                byte b0 = *cur;
                if ((b0 & 1) != 0)
                {
                    tag = (ulong)(b0 >> 1);
                    cur++;
                }
                else if (!TryReadVarintPtr(cur, end, out tag, out int tn))
                {
                    throw new OmniBufException($"omnibuf: invalid tag during SpliceFields at {(int)(cur - basePtr)}");
                }
                else
                {
                    cur += tn;
                }

                ulong fnum64 = tag >> 4;
                if (fnum64 > OmniBufConstants.MaxFieldNumber)
                {
                    throw new OmniBufException($"omnibuf: invalid tag during SpliceFields at {(int)(fieldStart - basePtr)}");
                }

                uint fnum = (uint)fnum64;
                var wt = (OmniBufWireType)(tag & 0x0Fu);
                if (fnum == 0)
                {
                    int pos = (int)(cur - basePtr);
                    SchemaMeta.ValidateField0(packet, ref pos, wt, depth, maxDepth);
                    cur = basePtr + pos;
                }
                else if (!TryFastSkipPtr(ref cur, end, wt))
                {
                    throw new OmniBufException($"omnibuf: truncated field #{fnum} during SpliceFields");
                }

                bool skipExisting = (fnum == 0 && stripField0) || IsFieldDirty(fnum, dirtyMaskLow, dirtyOverflow);
                if (skipExisting)
                {
                    if (fieldStart > runStart)
                    {
                        enc.WriteRawBytesPtr(runStart, (int)(fieldStart - runStart));
                    }

                    runStart = cur;
                }
            }

            if (end > runStart)
            {
                enc.WriteRawBytesPtr(runStart, (int)(end - runStart));
            }
        }

        ulong mask = dirtyMaskLow & ~1UL;
        while (mask != 0)
        {
            int bit = OmniBufConstants.TrailingZeroCount(mask);
            writer.WriteDirtyField(enc, (uint)bit);
            mask &= mask - 1;
        }

        if (dirtyOverflow is { Count: > 0 })
        {
            var sorted = new List<uint>(dirtyOverflow);
            sorted.Sort();
            foreach (uint fnum in sorted)
            {
                if (fnum >= 64)
                {
                    writer.WriteDirtyField(enc, fnum);
                }
            }
        }
    }

    public static bool TrySpliceFieldsStruct<TWriter>(
        ReadOnlySpan<byte> packet,
        ulong dirtyMaskLow,
        HashSet<uint>? dirtyOverflow,
        in TWriter writer,
        out byte[] result,
        out string? error,
        bool stripField0 = false)
        where TWriter : struct, IOmniBufDirtyFieldWriter
    {
        try
        {
            if (!stripField0 && dirtyMaskLow == 0 && (dirtyOverflow is null || dirtyOverflow.Count == 0))
            {
                OmniBufDecoder.ValidateMessage(packet, 0, OmniBufConstants.MaxNestingDepth);
                result = packet.ToArray();
                error = null;
                return true;
            }

            OmniBufEncoder enc = OmniBufEncoder.RentThreadLocal(out bool rented);
            try
            {
                int runStart = 0;
                int pos = 0;
                while (pos < packet.Length)
                {
                    int fieldStart = pos;
                    (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(packet, ref pos);
                    if (fnum == 0)
                    {
                        SchemaMeta.ValidateField0(packet, ref pos, wt, 0, OmniBufConstants.MaxNestingDepth);
                    }
                    else
                    {
                        OmniBufDecoder.ValidateValue(packet, ref pos, wt, 0, OmniBufConstants.MaxNestingDepth);
                    }

                    bool skipExisting = (fnum == 0 && stripField0) || IsFieldDirty(fnum, dirtyMaskLow, dirtyOverflow);
                    if (skipExisting)
                    {
                        if (fieldStart > runStart)
                        {
                            enc.WriteRawBytes(packet.Slice(runStart, fieldStart - runStart));
                        }

                        runStart = pos;
                    }
                }

                if (packet.Length > runStart)
                {
                    enc.WriteRawBytes(packet.Slice(runStart, packet.Length - runStart));
                }

                ulong mask = dirtyMaskLow & ~1UL;
                while (mask != 0)
                {
                    int bit = OmniBufConstants.TrailingZeroCount(mask);
                    writer.WriteDirtyField(enc, (uint)bit);
                    mask &= mask - 1;
                }

                if (dirtyOverflow is { Count: > 0 })
                {
                    var sorted = new List<uint>(dirtyOverflow);
                    sorted.Sort();
                    foreach (uint fnum in sorted)
                    {
                        if (fnum >= 64)
                        {
                            writer.WriteDirtyField(enc, fnum);
                        }
                    }
                }

                result = enc.ToArray();
                error = null;
                return true;
            }
            finally
            {
                OmniBufEncoder.ReturnThreadLocal(enc, rented);
            }
        }
        catch (OmniBufException ex)
        {
            result = Array.Empty<byte>();
            error = ex.Message;
            return false;
        }
    }

    public static byte[] SpliceFields<TState>(
        ReadOnlySpan<byte> packet,
        ulong dirtyMaskLow,
        HashSet<uint>? dirtyOverflow,
        TState state,
        Action<TState, OmniBufEncoder, uint> appendDirtyField,
        bool stripField0 = false)
    {
        if (appendDirtyField is null)
        {
            throw new ArgumentNullException(nameof(appendDirtyField));
        }

        if (!stripField0 && dirtyMaskLow == 0 && (dirtyOverflow is null || dirtyOverflow.Count == 0))
        {
            return packet.ToArray();
        }

        OmniBufEncoder enc = OmniBufEncoder.RentThreadLocal(out bool rented);
        try
        {
            SpliceFieldsTo(enc, packet, dirtyMaskLow, dirtyOverflow, state, appendDirtyField, stripField0);
            return enc.ToArray();
        }
        finally
        {
            OmniBufEncoder.ReturnThreadLocal(enc, rented);
        }
    }

    public static void SpliceFieldsTo<TState>(
        OmniBufEncoder enc,
        ReadOnlySpan<byte> packet,
        ulong dirtyMaskLow,
        HashSet<uint>? dirtyOverflow,
        TState state,
        Action<TState, OmniBufEncoder, uint> appendDirtyField,
        bool stripField0 = false,
        int depth = 0,
        int maxDepth = OmniBufConstants.MaxNestingDepth)
    {
        if (enc is null)
        {
            throw new ArgumentNullException(nameof(enc));
        }

        if (appendDirtyField is null)
        {
            throw new ArgumentNullException(nameof(appendDirtyField));
        }

        if (!stripField0 && dirtyMaskLow == 0 && (dirtyOverflow is null || dirtyOverflow.Count == 0))
        {
            enc.WriteRawBytes(packet);
            return;
        }

        fixed (byte* basePtr = &MemoryMarshal.GetReference(packet))
        {
            byte* runStart = basePtr;
            byte* cur = basePtr;
            byte* end = basePtr + packet.Length;
            while (cur < end)
            {
                byte* fieldStart = cur;
                ulong tag;
                byte b0 = *cur;
                if ((b0 & 1) != 0)
                {
                    tag = (ulong)(b0 >> 1);
                    cur++;
                }
                else if (!TryReadVarintPtr(cur, end, out tag, out int tn))
                {
                    throw new OmniBufException($"omnibuf: invalid tag during SpliceFields at {(int)(cur - basePtr)}");
                }
                else
                {
                    cur += tn;
                }

                ulong fnum64 = tag >> 4;
                if (fnum64 > OmniBufConstants.MaxFieldNumber)
                {
                    throw new OmniBufException($"omnibuf: invalid tag during SpliceFields at {(int)(fieldStart - basePtr)}");
                }

                uint fnum = (uint)fnum64;
                var wt = (OmniBufWireType)(tag & 0x0Fu);
                if (fnum == 0)
                {
                    int pos = (int)(cur - basePtr);
                    SchemaMeta.ValidateField0(packet, ref pos, wt, depth, maxDepth);
                    cur = basePtr + pos;
                }
                else if (!TryFastSkipPtr(ref cur, end, wt))
                {
                    throw new OmniBufException($"omnibuf: truncated field #{fnum} during SpliceFields");
                }

                bool skipExisting = (fnum == 0 && stripField0) || IsFieldDirty(fnum, dirtyMaskLow, dirtyOverflow);
                if (skipExisting)
                {
                    if (fieldStart > runStart)
                    {
                        enc.WriteRawBytesPtr(runStart, (int)(fieldStart - runStart));
                    }

                    runStart = cur;
                }
            }

            if (end > runStart)
            {
                enc.WriteRawBytesPtr(runStart, (int)(end - runStart));
            }
        }

        ulong mask = dirtyMaskLow & ~1UL;
        while (mask != 0)
        {
            int bit = OmniBufConstants.TrailingZeroCount(mask);
            appendDirtyField(state, enc, (uint)bit);
            mask &= mask - 1;
        }

        if (dirtyOverflow is { Count: > 0 })
        {
            var sorted = new List<uint>(dirtyOverflow);
            sorted.Sort();
            foreach (uint fnum in sorted)
            {
                if (fnum >= 64)
                {
                    appendDirtyField(state, enc, fnum);
                }
            }
        }
    }

    public static void SpliceFieldsValidatedTo<TState>(
        OmniBufEncoder enc,
        ReadOnlySpan<byte> packet,
        ulong dirtyMaskLow,
        HashSet<uint>? dirtyOverflow,
        TState state,
        Action<TState, OmniBufEncoder, uint> appendDirtyField,
        bool stripField0 = false,
        int depth = 0,
        int maxDepth = OmniBufConstants.MaxNestingDepth)
    {
        if (enc is null)
        {
            throw new ArgumentNullException(nameof(enc));
        }

        if (appendDirtyField is null)
        {
            throw new ArgumentNullException(nameof(appendDirtyField));
        }

        if (!stripField0 && dirtyMaskLow == 0 && (dirtyOverflow is null || dirtyOverflow.Count == 0))
        {
            OmniBufDecoder.ValidateMessage(packet, depth, maxDepth);
            enc.WriteRawBytes(packet);
            return;
        }

        int runStart = 0;
        int pos = 0;
        while (pos < packet.Length)
        {
            int fieldStart = pos;
            (uint fnum, OmniBufWireType wt) = OmniBufDecoder.ReadTag(packet, ref pos);
            if (fnum == 0)
            {
                SchemaMeta.ValidateField0(packet, ref pos, wt, depth, maxDepth);
            }
            else
            {
                OmniBufDecoder.ValidateValue(packet, ref pos, wt, depth, maxDepth);
            }

            bool skipExisting = (fnum == 0 && stripField0) || IsFieldDirty(fnum, dirtyMaskLow, dirtyOverflow);
            if (skipExisting)
            {
                if (fieldStart > runStart)
                {
                    enc.WriteRawBytes(packet.Slice(runStart, fieldStart - runStart));
                }

                runStart = pos;
            }
        }

        if (packet.Length > runStart)
        {
            enc.WriteRawBytes(packet.Slice(runStart, packet.Length - runStart));
        }

        ulong mask = dirtyMaskLow & ~1UL;
        while (mask != 0)
        {
            int bit = OmniBufConstants.TrailingZeroCount(mask);
            appendDirtyField(state, enc, (uint)bit);
            mask &= mask - 1;
        }

        if (dirtyOverflow is { Count: > 0 })
        {
            var sorted = new List<uint>(dirtyOverflow);
            sorted.Sort();
            foreach (uint fnum in sorted)
            {
                if (fnum >= 64)
                {
                    appendDirtyField(state, enc, fnum);
                }
            }
        }
    }

    public static byte[] SpliceFieldsValidated<TState>(
        ReadOnlySpan<byte> packet,
        ulong dirtyMaskLow,
        HashSet<uint>? dirtyOverflow,
        TState state,
        Action<TState, OmniBufEncoder, uint> appendDirtyField,
        bool stripField0 = false)
    {
        if (appendDirtyField is null)
        {
            throw new ArgumentNullException(nameof(appendDirtyField));
        }

        if (!stripField0 && dirtyMaskLow == 0 && (dirtyOverflow is null || dirtyOverflow.Count == 0))
        {
            OmniBufDecoder.ValidateMessage(packet, 0, OmniBufConstants.MaxNestingDepth);
            return packet.ToArray();
        }

        OmniBufEncoder enc = OmniBufEncoder.RentThreadLocal(out bool rented);
        try
        {
            SpliceFieldsValidatedTo(enc, packet, dirtyMaskLow, dirtyOverflow, state, appendDirtyField, stripField0);
            return enc.ToArray();
        }
        finally
        {
            OmniBufEncoder.ReturnThreadLocal(enc, rented);
        }
    }

    public static bool TrySpliceFields<TState>(
        ReadOnlySpan<byte> packet,
        ulong dirtyMaskLow,
        HashSet<uint>? dirtyOverflow,
        TState state,
        Action<TState, OmniBufEncoder, uint> appendDirtyField,
        out byte[] result,
        out string? error,
        bool stripField0 = false)
    {
        try
        {
            result = SpliceFieldsValidated(packet, dirtyMaskLow, dirtyOverflow, state, appendDirtyField, stripField0);
            error = null;
            return true;
        }
        catch (OmniBufException ex)
        {
            result = Array.Empty<byte>();
            error = ex.Message;
            return false;
        }
    }

    public static byte[] SpliceFieldsWithPrefix(
        ReadOnlySpan<byte> prefix,
        ReadOnlySpan<byte> packet,
        ulong dirtyMaskLow,
        HashSet<uint>? dirtyOverflow,
        Action<OmniBufEncoder, uint> appendDirtyField,
        bool stripField0 = false)
    {
        if (appendDirtyField is null)
        {
            throw new ArgumentNullException(nameof(appendDirtyField));
        }

        if (!stripField0 && dirtyMaskLow == 0 && (dirtyOverflow is null || dirtyOverflow.Count == 0))
        {
            var copyOnly = new byte[prefix.Length + packet.Length];
            prefix.CopyTo(copyOnly);
            packet.CopyTo(copyOnly.AsSpan(prefix.Length));
            return copyOnly;
        }

        OmniBufEncoder enc = OmniBufEncoder.RentThreadLocal(out bool rented);
        try
        {
            if (!prefix.IsEmpty)
            {
                enc.WriteRawBytes(prefix);
            }

            SpliceFieldsTo(
                enc,
                packet,
                dirtyMaskLow,
                dirtyOverflow,
                appendDirtyField,
                static (cb, encoder, fnum) => cb(encoder, fnum),
                stripField0);

            return enc.ToArray();
        }
        finally
        {
            OmniBufEncoder.ReturnThreadLocal(enc, rented);
        }
    }

    public static byte[] SpliceFields(
        ArraySegment<byte> dstPrefix,
        ArraySegment<byte> packetSegment,
        ulong dirtyMaskLow,
        HashSet<uint>? dirtyOverflow,
        Action<OmniBufEncoder, uint> appendDirtyField)
    {
        ReadOnlySpan<byte> prefix = dstPrefix.Array is null ? ReadOnlySpan<byte>.Empty : dstPrefix.AsSpan();
        ReadOnlySpan<byte> packet = packetSegment.Array is null ? ReadOnlySpan<byte>.Empty : packetSegment.AsSpan();
        return SpliceFieldsWithPrefix(prefix, packet, dirtyMaskLow, dirtyOverflow, appendDirtyField);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsFieldDirty(uint fnum, ulong dirtyMaskLow, HashSet<uint>? dirtyOverflow)
    {
        if (fnum == 0)
        {
            return false;
        }

        if (fnum < 64)
        {
            return (dirtyMaskLow & (1UL << (int)fnum)) != 0;
        }

        return dirtyOverflow is not null && dirtyOverflow.Contains(fnum);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowCorruptPacket(string message, int position) =>
        throw new OmniBufException($"omnibuf: {message} at {position}");
}

/// <summary>
/// Value-type dirty-field writer implemented by source-generated Opaque view structs for zero-allocation splicing.
/// </summary>
public interface IOmniBufDirtyFieldWriter
{
    void WriteDirtyField(OmniBufEncoder encoder, uint fieldNum);
}
